using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class FramePickerWindow : Form
{
    private const int PageSize = 8;
    private readonly string video;
    private readonly FrameSelection initialSelection;
    private readonly HashSet<int> checks = new HashSet<int>();
    private readonly VideoEngine engine = new VideoEngine();
    private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
    private readonly DataGridView grid;
    private readonly PictureBox picture;
    private readonly Label placeholder;
    private readonly Label frameDetail;
    private readonly Label status;
    private readonly CheckBox include;
    private readonly NumericUpDown jump;
    private readonly Button previous;
    private readonly Button next;
    private readonly Button go;
    private readonly Button apply;
    private FileStream sourceHandle;
    private FileInfo sourceInfo;
    private FrameIndex frames;
    private IList<byte[]> previewPage;
    private int previewStart = -1;
    private int loadingStart = -1;
    private int displayed = -1;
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
        ClientSize = new Size(950, 560);
        Font = new Font("Segoe UI", 9.5f);
        BackColor = Color.White;
        ForeColor = Color.FromArgb(24, 32, 49);
        StartPosition = FormStartPosition.CenterParent;
        MinimumSize = new Size(725, 440);
        ShowInTaskbar = false;

        const AnchorStyles acrossTop = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        const AnchorStyles acrossBottom = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
        const AnchorStyles bottomLeft = AnchorStyles.Bottom | AnchorStyles.Left;
        const AnchorStyles bottomRight = AnchorStyles.Bottom | AnchorStyles.Right;
        var fileName = MakeText(Path.GetFileName(video));
        fileName.Font = new Font("Segoe UI", 13, FontStyle.Bold);
        Place(fileName, new Rectangle(16, 12, 918, 30), acrossTop);
        Place(MakeText("Check the frames you want to export to PowerPoint and a PNG ZIP."),
            new Rectangle(16, 44, 918, 26), acrossTop);

        grid = new DataGridView
        {
            AccessibleName = "Video frames",
            VirtualMode = true,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false,
            RowHeadersVisible = false,
            MultiSelect = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            EditMode = DataGridViewEditMode.EditOnEnter,
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize,
            AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill,
            BackgroundColor = Color.White
        };
        grid.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "Include", FillWeight = 29, SortMode = DataGridViewColumnSortMode.NotSortable });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Frame", ReadOnly = true, FillWeight = 28, SortMode = DataGridViewColumnSortMode.NotSortable });
        grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Time (s)", ReadOnly = true, FillWeight = 43, SortMode = DataGridViewColumnSortMode.NotSortable });
        grid.CellValueNeeded += GetCellValue;
        grid.CellValuePushed += (sender, args) =>
        {
            if (args.ColumnIndex == 0 && args.RowIndex >= 0)
                SetIncluded(args.RowIndex, args.Value is bool && (bool)args.Value);
        };
        grid.CurrentCellDirtyStateChanged += (sender, args) =>
        {
            if (grid.IsCurrentCellDirty)
                grid.CommitEdit(DataGridViewDataErrorContexts.Commit);
        };
        grid.CurrentCellChanged += (sender, args) => Navigate();
        Place(grid, new Rectangle(16, 80, 268, 416), AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left);

        frameDetail = MakeText("Frame preview");
        Place(frameDetail, new Rectangle(300, 78, 476, 29), acrossTop);
        include = new CheckBox { Text = "Include this frame" };
        include.CheckedChanged += (sender, args) =>
        {
            if (!updatingInclude && ActiveFrame >= 0)
                SetIncluded(ActiveFrame, include.Checked);
        };
        Place(include, new Rectangle(790, 78, 144, 29), AnchorStyles.Top | AnchorStyles.Right);
        var canvas = new Panel { BackColor = Color.FromArgb(21, 27, 42) };
        picture = new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, AccessibleName = "Current frame preview" };
        placeholder = MakeText("Reading the video…");
        placeholder.Dock = DockStyle.Fill;
        placeholder.TextAlign = ContentAlignment.MiddleCenter;
        placeholder.ForeColor = Color.White;
        canvas.Controls.Add(picture);
        canvas.Controls.Add(placeholder);
        Place(canvas, new Rectangle(300, 110, 634, 347),
            AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right);

        previous = MakeButton("Previous", () => MoveTo(ActiveFrame - 1));
        next = MakeButton("Next", () => MoveTo(ActiveFrame + 1));
        jump = new NumericUpDown { Minimum = 1, Maximum = 1, AccessibleName = "Frame number" };
        jump.KeyDown += (sender, args) =>
        {
            if (args.KeyCode == Keys.Enter)
            {
                MoveTo((int)jump.Value - 1);
                args.SuppressKeyPress = true;
            }
        };
        go = MakeButton("Go to frame", () => MoveTo((int)jump.Value - 1));
        Place(previous, new Rectangle(300, 465, 80, 31), bottomLeft);
        Place(next, new Rectangle(388, 465, 62, 31), bottomLeft);
        Place(jump, new Rectangle(464, 468, 78, 28), bottomLeft);
        Place(go, new Rectangle(550, 465, 98, 31), bottomLeft);

        status = MakeText("Reading frame numbers and timestamps…");
        Place(status, new Rectangle(16, 510, 515, 34), acrossBottom);
        var cancel = MakeButton("Cancel", () => DialogResult = DialogResult.Cancel);
        CancelButton = cancel;
        Place(cancel, new Rectangle(551, 510, 81, 34), bottomRight);
        Place(MakeButton("Use all frames", () => DialogResult = DialogResult.OK),
            new Rectangle(641, 510, 120, 34), bottomRight);
        apply = MakeButton("Use selected frames", ApplySelection);
        apply.BackColor = Color.FromArgb(57, 68, 179);
        apply.ForeColor = Color.White;
        apply.UseVisualStyleBackColor = false;
        Place(apply, new Rectangle(770, 510, 164, 34), bottomRight);
        UpdateNavigation();
        ResumeLayout(false);
    }

    private int ActiveFrame { get { return grid.CurrentCell == null ? -1 : grid.CurrentCell.RowIndex; } }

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
            grid.RowCount = frames.Count;
            jump.Maximum = frames.Count;
            UpdateSelectionCount();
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

    private void GetCellValue(object sender, DataGridViewCellValueEventArgs args)
    {
        if (frames == null || args.RowIndex < 0 || args.RowIndex >= frames.Count)
            return;
        if (args.ColumnIndex == 0)
            args.Value = checks.Contains(args.RowIndex);
        else if (args.ColumnIndex == 1)
            args.Value = (args.RowIndex + 1).ToString("N0", CultureInfo.CurrentCulture);
        else
            args.Value = frames[args.RowIndex].Seconds.ToString("0.000000", CultureInfo.CurrentCulture);
    }

    private void SetIncluded(int index, bool value)
    {
        if (value)
            checks.Add(index);
        else
            checks.Remove(index);
        grid.InvalidateCell(0, index);
        UpdateSelectionCount();
        UpdateNavigation();
    }

    private void MoveTo(int index)
    {
        if (frames != null && index >= 0 && index < frames.Count)
        {
            grid.CurrentCell = grid[1, index];
            Navigate();
        }
    }

    private void UpdateSelectionCount()
    {
        status.Text = string.Format("{0:N0} of {1:N0} frames selected", checks.Count, frames.Count);
        apply.Enabled = checks.Count > 0;
    }

    private void UpdateNavigation()
    {
        int index = ActiveFrame;
        bool ready = frames != null && index >= 0;
        previous.Enabled = ready && index > 0;
        next.Enabled = ready && index + 1 < frames.Count;
        jump.Enabled = go.Enabled = include.Enabled = ready;
        apply.Enabled = ready && checks.Count > 0;
        updatingInclude = true;
        include.Checked = ready && checks.Contains(index);
        updatingInclude = false;
    }

    private async void Navigate()
    {
        if (closing)
            return;
        UpdateNavigation();
        if (frames == null || ActiveFrame < 0)
            return;
        int index = ActiveFrame;
        frameDetail.Text = string.Format("Frame {0:N0} of {1:N0}   ·   {2:0.000000} s", index + 1, frames.Count, frames[index].Seconds);
        jump.Value = index + 1;
        if (TryDisplay(index))
            return;
        ClearPreview("Loading preview…");
        if (previewCancellation != null)
        {
            if (loadingStart != index / PageSize * PageSize)
                previewCancellation.Cancel();
            return;
        }

        while (!closing && (index = ActiveFrame) >= 0 && !TryDisplay(index))
        {
            int first = index / PageSize * PageSize;
            int count = Math.Min(PageSize, frames.Count - first);
            loadingStart = first;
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
                    previewPage = page;
                    previewStart = first;
                }
                catch (OperationCanceledException) { }
                catch (Exception error)
                {
                    if (!closing && ActiveFrame / PageSize * PageSize == first)
                    {
                        ClearPreview(error.Message);
                        return;
                    }
                }
                finally
                {
                    previewCancellation = null;
                    activeWork = null;
                }
            }
        }
    }

    private bool TryDisplay(int index)
    {
        if (previewPage == null || index < previewStart || index >= previewStart + previewPage.Count)
            return false;
        if (displayed != index)
        {
            var old = picture.Image;
            using (var stream = new MemoryStream(previewPage[index - previewStart]))
            using (Image image = Image.FromStream(stream))
                picture.Image = new Bitmap(image);
            if (old != null)
                old.Dispose();
            displayed = index;
        }
        placeholder.Visible = false;
        return true;
    }

    private void ClearPreview(string message)
    {
        placeholder.Text = message;
        placeholder.Visible = true;
        placeholder.BringToFront();
        var old = picture.Image;
        picture.Image = null;
        if (old != null)
            old.Dispose();
        displayed = -1;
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
        lifetime.Cancel();
        if (picture.Image != null)
            picture.Image.Dispose();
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
