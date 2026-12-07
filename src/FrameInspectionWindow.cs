using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class FrameInspectionWindow : Form
{
    private readonly Func<CancellationToken, byte[]> readFrame;
    private readonly CancellationTokenSource cancellation = new CancellationTokenSource();
    private readonly PictureBox picture;
    private readonly Panel canvas;
    private readonly Label details;
    private readonly Label message;
    private readonly CheckBox actualSize;
    private readonly CheckBox include;
    private bool loading;

    public FrameInspectionWindow(string frame, bool included, Action<bool> setIncluded, Func<CancellationToken, byte[]> readFrame)
    {
        this.readFrame = readFrame;
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "Inspect frame";
        ClientSize = new Size(960, 620);
        MinimumSize = new Size(540, 360);
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        Font = new Font("Segoe UI", 9.5f);
        BackColor = Color.White;

        details = new Label
        {
            Text = frame,
            Bounds = new Rectangle(12, 7, 936, 27),
            Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top,
            TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true
        };
        Controls.Add(details);

        canvas = new Panel
        {
            Bounds = new Rectangle(12, 40, 936, 526),
            Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
            BackColor = Color.FromArgb(21, 27, 42),
            AutoScroll = true
        };
        picture = new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, AccessibleName = "Full resolution frame" };
        message = new Label
        {
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleCenter,
            ForeColor = Color.White,
            Text = "Loading full-resolution frame…"
        };
        canvas.Controls.Add(picture);
        canvas.Controls.Add(message);
        message.BringToFront();
        Controls.Add(canvas);

        actualSize = new CheckBox
        {
            Text = "Actual size (100%)",
            Bounds = new Rectangle(12, 574, 166, 32),
            Anchor = AnchorStyles.Left | AnchorStyles.Bottom,
            Enabled = false
        };
        actualSize.CheckedChanged += (sender, args) =>
        {
            canvas.AutoScrollPosition = Point.Empty;
            picture.Dock = actualSize.Checked ? DockStyle.None : DockStyle.Fill;
            picture.Location = Point.Empty;
            picture.SizeMode = actualSize.Checked ? PictureBoxSizeMode.AutoSize : PictureBoxSizeMode.Zoom;
        };
        Controls.Add(actualSize);

        include = new CheckBox
        {
            Text = "Include this frame",
            Bounds = new Rectangle(191, 574, 170, 32),
            Anchor = AnchorStyles.Left | AnchorStyles.Bottom,
            Checked = included,
            Enabled = false
        };
        include.CheckedChanged += (sender, args) => setIncluded(include.Checked);
        Controls.Add(include);

        var close = new Button
        {
            Text = "Close",
            Bounds = new Rectangle(863, 574, 85, 32),
            Anchor = AnchorStyles.Right | AnchorStyles.Bottom
        };
        close.Click += (sender, args) => Close();
        Controls.Add(close);
        CancelButton = close;
        ResumeLayout(false);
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
        loading = true;
        try
        {
            byte[] png = await Task.Run(() => readFrame(cancellation.Token));
            if (cancellation.IsCancellationRequested)
                return;
            using (var stream = new MemoryStream(png))
            using (Image image = Image.FromStream(stream))
                picture.Image = new Bitmap(image);
            details.Text += string.Format("   ·   {0:N0} × {1:N0} px", picture.Image.Width, picture.Image.Height);
            message.Visible = false;
            actualSize.Enabled = include.Enabled = true;
        }
        catch (OperationCanceledException) { }
        catch (Exception error)
        {
            message.Text = error.Message;
        }
        finally
        {
            loading = false;
            if (cancellation.IsCancellationRequested)
                Close();
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs args)
    {
        if (loading)
        {
            args.Cancel = true;
            cancellation.Cancel();
        }
        base.OnFormClosing(args);
    }

    protected override void OnFormClosed(FormClosedEventArgs args)
    {
        if (picture.Image != null)
            picture.Image.Dispose();
        cancellation.Dispose();
        base.OnFormClosed(args);
    }
}
