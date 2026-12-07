using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class FramePickerWindow : Form
{
    private const int ThumbnailCount = 11;
    private const int PageStride = 14;
    private const int PageOverlap = ThumbnailCount / 2;
    private const int PageLength = PageStride + 2 * PageOverlap;
    private readonly string video;
    private readonly FrameSelection initialSelection;
    private readonly HashSet<int> checks = new HashSet<int>();
    private readonly VideoEngine engine = new VideoEngine();
    private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
    private readonly System.Windows.Forms.Timer scrubDelay = new System.Windows.Forms.Timer { Interval = 100 };
    private readonly FrameThumbnail[] thumbnails = new FrameThumbnail[ThumbnailCount];
    private readonly PictureBox picture;
    private readonly Label placeholder;
    private readonly Label frameDetail;
    private readonly Label status;
    private readonly CheckBox include;
    private readonly TrackBar timeline;
    private readonly NumericUpDown jump;
    private readonly Button previous;
    private readonly Button next;
    private readonly Button go;
    private readonly Button inspect;
    private readonly Button apply;
    private FileStream sourceHandle;
    private FileInfo sourceInfo;
    private FrameIndex frames;
    private IList<byte[]> previewBytes;
    private Bitmap[] previewImages;
    private int previewStart = -1;
    private int loadingStart = -1;
    private int current = -1;
    private bool updatingInclude;
    private bool closing;
    private Task activeWork;
    private CancellationTokenSource previewCancellation;

    public FrameSelection Selection { get; private set; }

    public FramePickerWindow(string video, FrameSelection initialSelection)
    {
        this.video = video;
        this.initialSelection = initialSelection;
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "Preview and select frames";
        ClientSize = new Size(1000, 670);
        MinimumSize = new Size(690, 485);
        Font = new Font("Segoe UI", 9.5f);
        BackColor = Color.White;
        ForeColor = Color.FromArgb(24, 32, 49);
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;

        const AnchorStyles acrossTop = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        const AnchorStyles acrossBottom = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
        const AnchorStyles bottomLeft = AnchorStyles.Bottom | AnchorStyles.Left;
        const AnchorStyles bottomRight = AnchorStyles.Bottom | AnchorStyles.Right;

        var fileName = MakeText(Path.GetFileName(video));
        fileName.Font = new Font("Segoe UI", 13, FontStyle.Bold);
        Place(fileName, new Rectangle(16, 10, 968, 29), acrossTop);
        frameDetail = MakeText("Frame preview");
        Place(frameDetail, new Rectangle(16, 44, 770, 29), acrossTop);
        include = new CheckBox { Text = "Include this frame" };
        include.CheckedChanged += (sender, args) =>
        {
            if (!updatingInclude && current >= 0)
                SetIncluded(current, include.Checked);
        };
        Place(include, new Rectangle(812, 44, 172, 29), AnchorStyles.Top | AnchorStyles.Right);

        var canvas = new Panel { BackColor = Color.FromArgb(21, 27, 42) };
        picture = new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, AccessibleName = "Current frame preview" };
        placeholder = MakeText("Reading the video…");
        placeholder.Dock = DockStyle.Fill;
        placeholder.TextAlign = ContentAlignment.MiddleCenter;
        placeholder.ForeColor = Color.White;
        canvas.Controls.Add(picture);
        canvas.Controls.Add(placeholder);
        Place(canvas, new Rectangle(16, 79, 968, 367), acrossTop | AnchorStyles.Bottom);

        var strip = new TableLayoutPanel { ColumnCount = ThumbnailCount, RowCount = 1, AccessibleName = "Nearby frames" };
        for (int i = 0; i < thumbnails.Length; i++)
        {
            strip.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / ThumbnailCount));
            var thumb = new FrameThumbnail();
            thumb.Click += (sender, args) => MoveTo(thumb.Frame);
            thumbnails[i] = thumb;
            strip.Controls.Add(thumb, i, 0);
        }
        Place(strip, new Rectangle(16, 453, 968, 86), acrossBottom);

        timeline = new TrackBar
        {
            AutoSize = false,
            Minimum = 0,
            Maximum = 0,
            TickStyle = TickStyle.None,
            SmallChange = 1,
            AccessibleName = "Frame timeline",
            AccessibleDescription = "Drag to scrub the video. Use the arrow keys to move one frame at a time."
        };
        timeline.Scroll += (sender, args) => MoveTo(timeline.Value);
        scrubDelay.Tick += LoadPreview;
        Place(timeline, new Rectangle(12, 542, 976, 31), acrossBottom);

        previous = MakeButton("Previous", () => MoveTo(current - 1));
        next = MakeButton("Next", () => MoveTo(current + 1));
        jump = new NumericUpDown { Minimum = 1, Maximum = 1, AccessibleName = "Frame number", ThousandsSeparator = true };
        jump.KeyDown += (sender, args) =>
        {
            if (args.KeyCode == Keys.Enter)
            {
                MoveTo((int)jump.Value - 1);
                args.SuppressKeyPress = true;
            }
        };
        go = MakeButton("Go to frame", () => MoveTo((int)jump.Value - 1));
        inspect = MakeButton("Inspect full resolution…", InspectFrame);
        Place(previous, new Rectangle(16, 579, 83, 32), bottomLeft);
        Place(next, new Rectangle(106, 579, 63, 32), bottomLeft);
        Place(jump, new Rectangle(185, 582, 99, 28), bottomLeft);
        Place(go, new Rectangle(291, 579, 107, 32), bottomLeft);
        Place(inspect, new Rectangle(797, 579, 187, 32), bottomRight);

        status = MakeText("Reading frame numbers and timestamps…");
        Place(status, new Rectangle(16, 626, 508, 33), acrossBottom);
        var cancel = MakeButton("Cancel", () => DialogResult = DialogResult.Cancel);
        CancelButton = cancel;
        Place(cancel, new Rectangle(602, 626, 80, 33), bottomRight);
        Place(MakeButton("Use all frames", () => DialogResult = DialogResult.OK),
            new Rectangle(691, 626, 120, 33), bottomRight);
        apply = MakeButton("Use selected frames", ApplySelection);
        apply.BackColor = Color.FromArgb(57, 68, 179);
        apply.ForeColor = Color.White;
        apply.UseVisualStyleBackColor = false;
        Place(apply, new Rectangle(820, 626, 164, 33), bottomRight);
        UpdateControls();
        ResumeLayout(false);
    }

    private static Label MakeText(string text)
    {
        return new Label { Text = text, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
    }

    private static Button MakeButton(string text, Action action)
    {
        var button = new Button { Text = text };
        button.Click += (sender, args) => action();
        return button;
    }

    private void Place(Control control, Rectangle bounds, AnchorStyles anchor)
    {
        control.Bounds = bounds;
        control.Anchor = anchor;
        Controls.Add(control);
    }

    protected override void OnLoad(EventArgs args)
    {
        base.OnLoad(args);
        Rectangle available = Screen.FromControl(Owner ?? this).WorkingArea;
        Size = new Size(Math.Min(Width, available.Width), Math.Min(Height, available.Height));
    }

    protected override async void OnShown(EventArgs args)
    {
        base.OnShown(args);
        try
        {
            var work = Task.Run(() =>
            {
                sourceHandle = File.Open(video, FileMode.Open, FileAccess.Read, FileShare.Read);
                sourceInfo = new FileInfo(video);
                engine.Extract(lifetime.Token);
                return Conversion.ReadFrameIndex(engine.Executable, video, lifetime.Token);
            });
            activeWork = work;
            FrameIndex indexed = await work;
            if (closing)
                return;
            activeWork = null;
            frames = indexed;
            if (initialSelection != null)
            {
                try
                {
                    using (initialSelection.OpenSource(video))
                        checks.UnionWith(initialSelection.GetIndexes());
                }
                catch (InvalidDataException) { }
            }
            timeline.Maximum = frames.Count - 1;
            jump.Maximum = frames.Count;
            MoveTo(checks.Count > 0 && initialSelection.FirstFrame < frames.Count ? initialSelection.FirstFrame : 0);
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            if (!closing)
            {
                activeWork = null;
                status.Text = "Unable to open the frame picker.";
                placeholder.Text = error.Message;
            }
        }
    }

    private void SetIncluded(int index, bool value)
    {
        if (value)
            checks.Add(index);
        else
            checks.Remove(index);
        UpdateControls();
        RenderThumbnails();
    }

    private void MoveTo(int index)
    {
        if (closing || frames == null || index < 0 || index >= frames.Count || index == current)
            return;

        current = index;
        timeline.Value = current;
        jump.Value = current + 1;
        frameDetail.Text = string.Format("Frame {0:N0} of {1:N0}   ·   {2:0.000000} s",
            current + 1, frames.Count, frames[current].Seconds);
        RenderPreview();
        int first = PageStart(current);
        scrubDelay.Stop();
        if (first != previewStart && (previewCancellation == null || loadingStart != first))
            scrubDelay.Start();
    }

    private void UpdateControls()
    {
        bool ready = current >= 0;
        previous.Enabled = ready && current > 0;
        next.Enabled = ready && current < frames.Count - 1;
        timeline.Enabled = ready && frames.Count > 1;
        jump.Enabled = go.Enabled = ready;
        include.Enabled = ready && picture.Image != null;
        inspect.Enabled = ready;
        apply.Enabled = ready && checks.Count > 0;
        if (ready)
            status.Text = string.Format("{0:N0} of {1:N0} frames selected", checks.Count, frames.Count);
        updatingInclude = true;
        include.Checked = ready && checks.Contains(current);
        updatingInclude = false;
    }

    private int PageStart(int index)
    {
        return Math.Min(Math.Max(0, index / PageStride * PageStride - PageOverlap),
            Math.Max(0, frames.Count - PageLength));
    }

    private async void LoadPreview(object sender, EventArgs args)
    {
        scrubDelay.Stop();
        int first = PageStart(current);
        if (first == previewStart)
            return;
        if (previewCancellation != null)
        {
            if (first != loadingStart)
                previewCancellation.Cancel();
            return;
        }

        loadingStart = first;
        int count = Math.Min(PageLength, frames.Count - first);
        using (var cancel = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token))
        {
            previewCancellation = cancel;
            try
            {
                var work = Task.Run(() => Conversion.ReadPreview(engine.Executable, video, frames, first, count, cancel.Token));
                activeWork = work;
                IList<byte[]> page = await work;
                if (closing)
                    return;
                if (first == PageStart(current))
                {
                    ClearPreviewImages();
                    previewStart = first;
                    previewBytes = page;
                    previewImages = new Bitmap[page.Count];
                    RenderPreview();
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                if (!closing && first == PageStart(current) && picture.Image == null)
                    placeholder.Text = error.Message;
            }
            finally
            {
                previewCancellation = null;
                activeWork = null;
            }
            if (!closing && PageStart(current) != previewStart
                && (PageStart(current) != first || cancel.IsCancellationRequested) && !scrubDelay.Enabled)
                scrubDelay.Start();
        }
    }

    private Bitmap ImageFor(int index)
    {
        int offset = index - previewStart;
        if (previewImages == null || offset < 0 || offset >= previewImages.Length)
            return null;
        if (previewImages[offset] == null)
        {
            using (var stream = new MemoryStream(previewBytes[offset]))
            using (Image image = Image.FromStream(stream))
                previewImages[offset] = new Bitmap(image);
        }
        return previewImages[offset];
    }

    private void RenderPreview()
    {
        picture.Image = ImageFor(current);
        placeholder.Text = "Loading preview…";
        placeholder.Visible = picture.Image == null;
        if (placeholder.Visible)
            placeholder.BringToFront();
        UpdateControls();
        RenderThumbnails();
    }

    private void RenderThumbnails()
    {
        int first = Math.Min(Math.Max(0, current - ThumbnailCount / 2), Math.Max(0, frames.Count - ThumbnailCount));
        for (int i = 0; i < thumbnails.Length; i++)
        {
            int index = first + i;
            thumbnails[i].Bind(index < frames.Count ? index : -1, ImageFor(index), index == current, checks.Contains(index));
        }
    }

    private void ClearPreviewImages()
    {
        picture.Image = null;
        foreach (FrameThumbnail thumbnail in thumbnails)
            thumbnail.ClearImage();
        if (previewImages != null)
            foreach (Bitmap image in previewImages)
                if (image != null)
                    image.Dispose();
        previewImages = null;
        previewBytes = null;
    }

    private void InspectFrame()
    {
        int index = current;
        using (var inspector = new FrameInspectionWindow(frameDetail.Text, checks.Contains(index),
            value => SetIncluded(index, value),
            token => Conversion.ReadPreview(engine.Executable, video, frames, index, 1, token, true)[0]))
        {
            inspector.Icon = Icon;
            inspector.ShowDialog(this);
        }
    }

    private void ApplySelection()
    {
        if (checks.Count == 0)
            return;
        Selection = new FrameSelection(sourceInfo, sourceHandle, checks);
        DialogResult = DialogResult.OK;
    }

    protected override void OnFormClosed(FormClosedEventArgs args)
    {
        closing = true;
        scrubDelay.Dispose();
        lifetime.Cancel();
        ClearPreviewImages();
        Task work = activeWork;
        if (work == null || work.IsCompleted)
            DisposeWorkerResources();
        else
            work.ContinueWith(completed => DisposeWorkerResources(), TaskScheduler.Default);
        base.OnFormClosed(args);
    }

    private void DisposeWorkerResources()
    {
        engine.Dispose();
        if (sourceHandle != null)
            sourceHandle.Dispose();
        lifetime.Dispose();
    }
}

internal sealed class FrameThumbnail : Button
{
    private Image preview;
    private bool current;
    private bool included;
    public int Frame { get; private set; }

    public FrameThumbnail()
    {
        Frame = -1;
        Dock = DockStyle.Fill;
        FlatStyle = FlatStyle.Flat;
        Margin = new Padding(3);
        Visible = false;
    }

    public void Bind(int frame, Image image, bool isCurrent, bool isIncluded)
    {
        Frame = frame;
        preview = image;
        current = isCurrent;
        included = isIncluded;
        AccessibleName = frame < 0 ? null : string.Format("Preview frame {0:N0}", frame + 1);
        AccessibleDescription = isIncluded ? "Included in the export" : "";
        Visible = frame >= 0;
        Invalidate();
    }

    public void ClearImage()
    {
        preview = null;
    }

    protected override void OnPaint(PaintEventArgs args)
    {
        Graphics graphics = args.Graphics;
        Color accent = Color.FromArgb(57, 68, 179);
        graphics.Clear(current ? Color.FromArgb(229, 233, 254) : Color.FromArgb(244, 247, 252));
        int textHeight = Font.Height + 5;
        var canvas = new Rectangle(4, 4, ClientSize.Width - 8, ClientSize.Height - textHeight - 5);
        graphics.FillRectangle(Brushes.Black, canvas);
        if (preview != null && canvas.Width > 0 && canvas.Height > 0)
        {
            double scale = Math.Min((double)canvas.Width / preview.Width, (double)canvas.Height / preview.Height);
            int width = (int)(preview.Width * scale), height = (int)(preview.Height * scale);
            graphics.DrawImage(preview, canvas.X + (canvas.Width - width) / 2, canvas.Y + (canvas.Height - height) / 2, width, height);
        }
        var caption = new Rectangle(0, ClientSize.Height - textHeight, ClientSize.Width, textHeight);
        string label = (Frame + 1).ToString("N0");
        TextRenderer.DrawText(graphics, included ? "✓  " + label : label, Font, caption,
            included || current ? accent : ForeColor, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        ControlPaint.DrawBorder(graphics, ClientRectangle, current || included ? accent : Color.FromArgb(201, 209, 225), ButtonBorderStyle.Solid);
        if (Focused && ShowFocusCues)
            ControlPaint.DrawFocusRectangle(graphics, Rectangle.Inflate(ClientRectangle, -3, -3));
    }
}
