using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: AssemblyTitle("FrameDeck")]
[assembly: AssemblyDescription("Convert every frame of a video into a PowerPoint slide")]
[assembly: AssemblyProduct("FrameDeck")]
[assembly: AssemblyVersion("1.9.1.0")]

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new FrameDeckWindow());
    }
}

internal sealed class FrameDeckWindow : Form
{
    private static readonly Color Ink = Color.FromArgb(24, 32, 49);
    private static readonly Color Muted = Color.FromArgb(75, 89, 109);
    private static readonly Color Navy = Color.FromArgb(23, 34, 65);
    private static readonly Color Accent = Color.FromArgb(57, 68, 179);
    private static readonly Color Line = Color.FromArgb(214, 222, 237);
    private static readonly Color Light = Color.FromArgb(244, 247, 252);

    private readonly Label videoName;
    private readonly Label videoHint;
    private readonly Label frameScope;
    private readonly Label status;
    private readonly Label statusDetail;
    private readonly Label outputPath;
    private readonly Button browse;
    private readonly Button browseFrames;
    private readonly Button create;
    private readonly Button secondary;
    private readonly Button openCsv;
    private readonly CheckBox extractRange;
    private readonly TextBox startTime;
    private readonly TextBox endTime;
    private readonly CheckBox split;
    private readonly NumericUpDown minutes;
    private readonly CheckBox limitSize;
    private readonly NumericUpDown maximumMegabytes;
    private readonly CheckBox limitSlides;
    private readonly NumericUpDown maximumSlides;
    private readonly CheckBox savePictures;
    private readonly TextBox picturePrefixInput;
    private readonly LinkLabel openPictures;
    private readonly ProgressBar progress;
    private readonly ToolTip tip = new ToolTip();
    private string inputPath;
    private FrameSelection frameSelection;
    private bool saveAllFramePictures;
    private ExportResult lastExport;
    private CancellationTokenSource activeConversion;
    private bool closeAfterCancel;

    public FrameDeckWindow()
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "FrameDeck";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        ClientSize = new Size(676, 572);
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        Font = new Font("Segoe UI", 10);
        BackColor = Color.White;
        ForeColor = Ink;
        AllowDrop = true;
        DragEnter += OnDragEnter;
        DragDrop += OnDrop;

        var header = new Panel { Bounds = new Rectangle(0, 0, 676, 112), BackColor = Navy };
        Controls.Add(header);
        header.Controls.Add(new PictureBox
        {
            Bounds = new Rectangle(28, 32, 48, 48),
            Image = Icon.ToBitmap(),
            SizeMode = PictureBoxSizeMode.Zoom
        });
        header.Controls.Add(MakeLabel("FrameDeck", 93, 19, 536, 44, 25, Color.White, true));
        header.Controls.Add(MakeLabel("Turn every video frame into a PowerPoint slide", 96, 65, 532, 26, 11,
            Color.FromArgb(220, 230, 250), false));

        Controls.Add(MakeLabel("Source video", 28, 125, 436, 24, 11, Ink, true));
        var drop = new Panel
        {
            Bounds = new Rectangle(28, 153, 620, 73),
            BackColor = Light,
            TabIndex = 0,
            AllowDrop = true
        };
        drop.Paint += (sender, args) =>
        {
            using (var pen = new Pen(Line))
                args.Graphics.DrawRectangle(pen, 0, 0, drop.Width - 1, drop.Height - 1);
        };
        drop.DragEnter += OnDragEnter;
        drop.DragDrop += OnDrop;
        Controls.Add(drop);

        videoName = MakeLabel("Drop a video here", 16, 10, 436, 27, 12, Ink, true);
        videoHint = MakeLabel("One lossless, full-resolution PNG per slide", 16, 40, 436, 24, 9.5f, Muted, false);
        drop.Controls.Add(videoName);
        drop.Controls.Add(videoHint);
        browse = MakeButton("Choose video…", 465, 16, 138, false);
        browse.Click += (sender, args) => BrowseForVideo();
        drop.Controls.Add(browse);

        frameScope = MakeLabel("All frames by default", 28, 235, 320, 46, 10, Muted, false);
        Controls.Add(frameScope);
        browseFrames = MakeButton("Preview and select frames (optional)…", 358, 235, 290, false);
        browseFrames.Height = 46;
        browseFrames.TabIndex = 1;
        browseFrames.Enabled = false;
        browseFrames.Click += (sender, args) => PickFrames();
        Controls.Add(browseFrames);

        extractRange = new CheckBox
        {
            Text = "Extract a time range",
            Bounds = new Rectangle(28, 294, 189, 32),
            TabIndex = 2
        };
        Controls.Add(extractRange);
        Controls.Add(MakeLabel("Start", 225, 293, 42, 32, 10, Muted, false));
        startTime = new TextBox
        {
            Text = "00:00:00",
            Bounds = new Rectangle(267, 298, 108, 26),
            AccessibleName = "Start time",
            Enabled = false,
            TabIndex = 3
        };
        Controls.Add(startTime);
        Controls.Add(MakeLabel("End", 394, 293, 34, 32, 10, Muted, false));
        endTime = new TextBox
        {
            Bounds = new Rectangle(429, 298, 108, 26),
            AccessibleName = "End time",
            Enabled = false,
            TabIndex = 4
        };
        Controls.Add(endTime);
        Controls.Add(MakeLabel("optional", 547, 293, 90, 32, 9, Muted, false));
        tip.SetToolTip(startTime, "Use HH:MM:SS or seconds. Frames at the start time are included.");
        tip.SetToolTip(endTime, "Use HH:MM:SS or seconds. Leave blank for the rest of the video. Frames at the end time are excluded.");
        extractRange.CheckedChanged += (sender, args) =>
        {
            startTime.Enabled = extractRange.Checked;
            endTime.Enabled = extractRange.Checked;
            UpdateFrameScope();
        };

        split = new CheckBox
        {
            Text = "Limit duration",
            Bounds = new Rectangle(28, 330, 189, 32),
            TabIndex = 5
        };
        Controls.Add(split);

        minutes = new NumericUpDown
        {
            AccessibleName = "Minutes per file",
            Bounds = new Rectangle(225, 333, 74, 28),
            DecimalPlaces = 1,
            Increment = 0.5m,
            Minimum = 0.1m,
            Maximum = 1440,
            Value = 3,
            Enabled = false,
            TabIndex = 6,
            TextAlign = HorizontalAlignment.Right
        };
        Controls.Add(minutes);
        Controls.Add(MakeLabel("minutes per file", 307, 329, 132, 32, 10, Muted, false));
        split.CheckedChanged += (sender, args) => minutes.Enabled = split.Checked;

        limitSize = new CheckBox
        {
            Text = "Limit file size",
            Bounds = new Rectangle(28, 365, 189, 32),
            TabIndex = 7
        };
        Controls.Add(limitSize);

        maximumMegabytes = new NumericUpDown
        {
            AccessibleName = "Maximum megabytes per file",
            Bounds = new Rectangle(225, 368, 74, 28),
            DecimalPlaces = 1,
            Increment = 10,
            Minimum = 0.1m,
            Maximum = 9999,
            Value = 100,
            Enabled = false,
            TabIndex = 8,
            TextAlign = HorizontalAlignment.Right
        };
        Controls.Add(maximumMegabytes);
        Controls.Add(MakeLabel("MB per file", 307, 364, 132, 32, 10, Muted, false));
        limitSize.CheckedChanged += (sender, args) => maximumMegabytes.Enabled = limitSize.Checked;
        tip.SetToolTip(maximumMegabytes, "1 MB is 1,000,000 bytes. The limit applies to the finished PowerPoint file.");

        limitSlides = new CheckBox
        {
            Text = "Limit slide count",
            Bounds = new Rectangle(28, 400, 189, 32),
            TabIndex = 9
        };
        Controls.Add(limitSlides);

        maximumSlides = new NumericUpDown
        {
            AccessibleName = "Maximum slides per file",
            Bounds = new Rectangle(225, 403, 74, 28),
            Minimum = 1,
            Maximum = int.MaxValue,
            Value = 300,
            Enabled = false,
            TabIndex = 10,
            TextAlign = HorizontalAlignment.Right
        };
        Controls.Add(maximumSlides);
        Controls.Add(MakeLabel("slides per file", 307, 399, 132, 32, 10, Muted, false));
        limitSlides.CheckedChanged += (sender, args) => maximumSlides.Enabled = limitSlides.Checked;

        savePictures = new CheckBox
        {
            Text = "Save frame ZIP",
            Bounds = new Rectangle(450, 330, 198, 32),
            TabIndex = 11
        };
        Controls.Add(savePictures);
        Controls.Add(MakeLabel("Prefix", 450, 364, 58, 32, 10, Muted, false));
        picturePrefixInput = new TextBox
        {
            Text = "xx",
            Bounds = new Rectangle(511, 368, 137, 26),
            AccessibleName = "Picture filename prefix",
            Enabled = false,
            TabIndex = 12
        };
        Controls.Add(picturePrefixInput);
        tip.SetToolTip(savePictures, "Saves the selected PNGs in a Pictures folder inside one ZIP.");
        tip.SetToolTip(picturePrefixInput, "Names start with this prefix, followed by _00001.png and so on.");
        savePictures.CheckedChanged += (sender, args) =>
        {
            if (frameSelection == null)
                saveAllFramePictures = savePictures.Checked;
            picturePrefixInput.Enabled = activeConversion == null && savePictures.Checked;
        };

        create = MakeButton("Create PowerPoint…", 28, 443, 178, true);
        create.TabIndex = 13;
        create.Enabled = false;
        create.Click += ConvertVideo;
        Controls.Add(create);
        AcceptButton = create;

        secondary = MakeButton("Open deck", 218, 443, 128, false);
        secondary.TabIndex = 14;
        secondary.Visible = false;
        secondary.Click += (sender, args) =>
        {
            if (activeConversion != null)
                CancelConversion();
            else
                OpenSavedFile(lastExport.Path);
        };
        Controls.Add(secondary);

        openCsv = MakeButton("Open CSV", 358, 443, 118, false);
        openCsv.TabIndex = 15;
        openCsv.Visible = false;
        openCsv.Click += (sender, args) => OpenSavedFile(lastExport.CsvPath);
        Controls.Add(openCsv);

        openPictures = new LinkLabel
        {
            Text = "Open frame ZIP",
            Bounds = new Rectangle(450, 400, 198, 32),
            TextAlign = ContentAlignment.MiddleLeft,
            LinkColor = Accent,
            Font = new Font("Segoe UI", 10),
            TabIndex = 16,
            Visible = false
        };
        openPictures.LinkClicked += (sender, args) => OpenSavedFile(lastExport.PicturesZipPath);
        Controls.Add(openPictures);

        var engineSource = new LinkLabel
        {
            Text = "FFmpeg source and license",
            Bounds = new Rectangle(487, 450, 161, 29),
            TextAlign = ContentAlignment.MiddleRight,
            LinkColor = Accent,
            Font = new Font("Segoe UI", 9),
            TabIndex = 17
        };
        engineSource.LinkClicked += (sender, args) => SaveEngineSource();
        Controls.Add(engineSource);

        status = MakeLabel("Choose a video to get started.", 28, 495, 620, 24, 10, Ink, true);
        status.AccessibleName = "Conversion status";
        Controls.Add(status);
        statusDetail = MakeLabel("Long videos can produce very large PowerPoint files.", 28, 521, 620, 23, 9, Muted, false);
        Controls.Add(statusDetail);
        outputPath = MakeLabel("", 28, 544, 620, 21, 9, Muted, false);
        outputPath.Visible = false;
        Controls.Add(outputPath);
        progress = new ProgressBar
        {
            Bounds = new Rectangle(28, 534, 620, 6),
            Style = ProgressBarStyle.Marquee,
            MarqueeAnimationSpeed = 28,
            Visible = false,
            AccessibleName = "Conversion in progress"
        };
        Controls.Add(progress);
        FormClosing += StopBeforeClosing;
        ResumeLayout(false);
    }

    protected override void OnLoad(EventArgs args)
    {
        base.OnLoad(args);
        int availableHeight = Screen.FromControl(this).WorkingArea.Height;
        if (Height > availableHeight)
        {
            AutoScroll = true;
            Height = availableHeight;
        }
    }

    private static Label MakeLabel(string text, int x, int y, int width, int height, float size, Color color, bool bold)
    {
        return new Label
        {
            Text = text,
            Bounds = new Rectangle(x, y, width, height),
            Font = new Font("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular),
            ForeColor = color,
            TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true,
            UseMnemonic = false,
            BackColor = Color.Transparent
        };
    }

    private static Button MakeButton(string text, int x, int y, int width, bool primary)
    {
        var button = new Button
        {
            Text = text,
            Bounds = new Rectangle(x, y, width, 40),
            FlatStyle = FlatStyle.Flat,
            BackColor = primary ? Accent : Color.White,
            ForeColor = primary ? Color.White : Ink,
            Font = new Font("Segoe UI", 10, FontStyle.Bold),
            UseVisualStyleBackColor = false
        };
        button.FlatAppearance.BorderColor = primary ? Accent : Line;
        button.FlatAppearance.MouseOverBackColor = primary ? Color.FromArgb(46, 55, 150) : Color.FromArgb(232, 238, 250);
        button.FlatAppearance.MouseDownBackColor = primary ? Color.FromArgb(33, 42, 127) : Color.FromArgb(222, 231, 246);
        if (primary)
        {
            button.EnabledChanged += (sender, args) =>
            {
                button.BackColor = button.Enabled ? Accent : Light;
                button.FlatAppearance.BorderColor = button.Enabled ? Accent : Line;
            };
        }
        return button;
    }

    private void BrowseForVideo()
    {
        using (var dialog = new OpenFileDialog
        {
            Title = "Choose a video",
            Filter = "Video files|*.mp4;*.mov;*.mkv;*.webm;*.avi;*.m4v;*.mpg;*.mpeg;*.wmv;*.ts;*.mts;*.m2ts;*.flv;*.3gp;*.ogv;*.mxf;*.gif|All files|*.*",
            CheckFileExists = true
        })
        {
            if (dialog.ShowDialog(this) == DialogResult.OK)
                SelectVideo(dialog.FileName);
        }
    }

    private void OnDragEnter(object sender, DragEventArgs args)
    {
        var paths = args.Data.GetData(DataFormats.FileDrop) as string[];
        args.Effect = activeConversion == null && paths != null && paths.Length == 1 && File.Exists(paths[0])
            ? DragDropEffects.Copy : DragDropEffects.None;
    }

    private void OnDrop(object sender, DragEventArgs args)
    {
        var paths = args.Data.GetData(DataFormats.FileDrop) as string[];
        if (activeConversion == null && paths != null && paths.Length == 1 && File.Exists(paths[0]))
            SelectVideo(paths[0]);
    }

    private void SelectVideo(string path)
    {
        inputPath = path;
        videoName.Text = Path.GetFileName(path);
        videoHint.Text = Path.GetDirectoryName(path);
        tip.SetToolTip(videoName, path);
        tip.SetToolTip(videoHint, path);
        browseFrames.Enabled = true;
        ApplyFrameSelection(null);
    }

    private void PickFrames()
    {
        if (inputPath == null || activeConversion != null)
            return;

        using (var picker = new FramePickerWindow(inputPath, frameSelection) { Icon = Icon })
        {
            if (picker.ShowDialog(this) == DialogResult.OK)
                ApplyFrameSelection(picker.Selection);
        }
    }

    private void ApplyFrameSelection(FrameSelection selection)
    {
        frameSelection = selection;
        lastExport = null;
        UpdateFrameScope();
        secondary.Visible = false;
        openCsv.Visible = false;
        openPictures.Visible = false;
        create.Enabled = true;
        UpdatePictureControls();
        SetStatus("Ready to create a deck.", selection == null ? "Long videos can produce very large PowerPoint files."
            : "If enabled, the time range also applies to the checked frames.");
    }

    private void UpdateFrameScope()
    {
        frameScope.Text = frameSelection == null
            ? (extractRange.Checked ? "All frames in the time range" : "All frames by default")
            : string.Format("{0:N0} {1} selected for PowerPoint and ZIP", frameSelection.Count,
                frameSelection.Count == 1 ? "frame" : "frames");
    }

    private void UpdatePictureControls()
    {
        savePictures.Checked = frameSelection != null || saveAllFramePictures;
        savePictures.Enabled = frameSelection == null && activeConversion == null;
        picturePrefixInput.Enabled = savePictures.Checked && activeConversion == null;
    }

    private async void ConvertVideo(object sender, EventArgs args)
    {
        string video = inputPath;
        if (video == null || activeConversion != null)
            return;

        decimal? start, end;
        if (!TryReadTimeRange(out start, out end))
            return;
        FrameSelection selection = frameSelection;

        string picturePrefix = savePictures.Checked ? picturePrefixInput.Text.Trim() : null;
        if (picturePrefix != null && !DeckOutput.IsPicturePrefixValid(picturePrefix))
        {
            MessageBox.Show(this, "Enter a valid Windows filename prefix for the PNGs.",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            picturePrefixInput.Focus();
            return;
        }

        decimal? splitMinutes = split.Checked ? (decimal?)minutes.Value : null;
        long? cap = limitSize.Checked ? (long?)(maximumMegabytes.Value * 1000000m) : null;
        int? slideCap = limitSlides.Checked
            ? (int?)decimal.Round(maximumSlides.Value, 0, MidpointRounding.AwayFromZero)
            : null;
        bool exportParts = splitMinutes.HasValue || cap.HasValue || slideCap.HasValue;
        string destination = exportParts ? ChooseFolder(video) : ChooseFile(video);
        if (destination == null)
            return;

        bool replace = !exportParts && File.Exists(destination);
        var cancellation = new CancellationTokenSource();
        activeConversion = cancellation;
        lastExport = null;
        browse.Enabled = false;
        browseFrames.Enabled = false;
        create.Enabled = false;
        extractRange.Enabled = false;
        startTime.Enabled = false;
        endTime.Enabled = false;
        split.Enabled = false;
        minutes.Enabled = false;
        limitSize.Enabled = false;
        maximumMegabytes.Enabled = false;
        limitSlides.Enabled = false;
        maximumSlides.Enabled = false;
        savePictures.Enabled = false;
        picturePrefixInput.Enabled = false;
        secondary.Text = "Cancel";
        secondary.Visible = true;
        openCsv.Visible = false;
        openPictures.Visible = false;
        SetStatus("Reading source frame timestamps and dimensions…", "");
        progress.Visible = true;
        var updates = new Progress<int>(number =>
        {
            if (activeConversion != cancellation || cancellation.IsCancellationRequested)
                return;
            if (number == -3)
                status.Text = picturePrefix == null
                    ? "Verifying the resolution of each embedded frame…"
                    : "Verifying frames and writing the PNG ZIP…";
            else if (number == -2)
                status.Text = "Reading frames with different sizes or formats…";
            else if (number == -1)
                status.Text = "Finishing export…";
            else
                status.Text = string.Format("Writing slides…  {0:N0} frames", number);
        });

        try
        {
            lastExport = await Task.Run(() => Conversion.Run(video, destination, replace, splitMinutes, cap, slideCap,
                start, end, picturePrefix, cancellation.Token,
                number => ((IProgress<int>)updates).Report(number), selection));
            string message = string.Format("Saved {0:N0} {1}.", lastExport.Slides, lastExport.Slides == 1 ? "slide" : "slides");
            if (lastExport.IsFolder)
                message = string.Format("Saved {0:N0} slides across {1:N0} {2}.", lastExport.Slides, lastExport.Decks,
                    lastExport.Decks == 1 ? "deck" : "decks");
            if (lastExport.PicturesZipPath != null)
                message += " Frame ZIP saved.";
            ResolutionReport result = lastExport.Resolution;
            string frameSizes = result.UniformSize.HasValue
                ? result.UniformSize.Value + " pixels"
                : "mixed source resolutions";
            SetStatus(message, string.Format("Resolution verified for {0:N0} of {1:N0} frames ({2}).",
                result.VerifiedFrames, lastExport.Slides, frameSizes));
            outputPath.Text = lastExport.Path;
            tip.SetToolTip(outputPath, lastExport.Path);
            outputPath.Visible = true;
        }
        catch (OperationCanceledException)
        {
            SetStatus("Conversion canceled.", "You can create a new export when you’re ready.");
        }
        catch (ResolutionVerificationException error)
        {
            SetStatus("Resolution verification failed.", error.Message);
            if (!closeAfterCancel)
                MessageBox.Show(this, error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        catch (Exception error)
        {
            SetStatus("Conversion failed.", "Check the video and the destination, then try again.");
            if (!closeAfterCancel)
                MessageBox.Show(this, error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            activeConversion = null;
            cancellation.Dispose();
            progress.Visible = false;
            browse.Enabled = true;
            browseFrames.Enabled = true;
            create.Enabled = true;
            extractRange.Enabled = true;
            startTime.Enabled = extractRange.Checked;
            endTime.Enabled = extractRange.Checked;
            split.Enabled = true;
            minutes.Enabled = split.Checked;
            limitSize.Enabled = true;
            maximumMegabytes.Enabled = limitSize.Checked;
            limitSlides.Enabled = true;
            maximumSlides.Enabled = limitSlides.Checked;
            UpdatePictureControls();
            secondary.Enabled = true;
            secondary.Text = lastExport != null && lastExport.IsFolder ? "Open folder" : "Open deck";
            secondary.Visible = lastExport != null;
            openCsv.Visible = lastExport != null;
            openPictures.Visible = lastExport != null && lastExport.PicturesZipPath != null;
            if (closeAfterCancel)
                Close();
        }
    }

    private bool TryReadTimeRange(out decimal? start, out decimal? end)
    {
        start = end = null;
        if (!extractRange.Checked)
            return true;

        decimal from = 0;
        if (!string.IsNullOrWhiteSpace(startTime.Text) && !TryParseTime(startTime.Text, out from))
        {
            MessageBox.Show(this, "Enter a start time in HH:MM:SS or seconds.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            startTime.Focus();
            return false;
        }
        start = from;

        if (string.IsNullOrWhiteSpace(endTime.Text))
            return true;
        decimal to;
        if (!TryParseTime(endTime.Text, out to) || to <= from)
        {
            MessageBox.Show(this, "Enter an end time later than the start time. Use HH:MM:SS or seconds.",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            endTime.Focus();
            return false;
        }
        end = to;
        return true;
    }

    private static bool TryParseTime(string text, out decimal result)
    {
        result = 0;
        string[] parts = text.Trim().Split(':');
        decimal seconds;
        if (!decimal.TryParse(parts[parts.Length - 1], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out seconds)
            && !decimal.TryParse(parts[parts.Length - 1], NumberStyles.AllowDecimalPoint, CultureInfo.CurrentCulture, out seconds))
            return false;
        if (parts.Length == 1)
        {
            result = seconds;
            return true;
        }

        int minutes, hours = 0;
        if (parts.Length > 3 || seconds >= 60
            || !int.TryParse(parts[parts.Length - 2], NumberStyles.None, CultureInfo.InvariantCulture, out minutes)
            || (parts.Length == 3 && (minutes >= 60
                || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out hours))))
            return false;
        result = hours * 3600m + minutes * 60m + seconds;
        return true;
    }

    private string ChooseFolder(string video)
    {
        using (var dialog = new FolderBrowserDialog
        {
            Description = "Choose where to save the folder of numbered PowerPoint decks.",
            SelectedPath = Path.GetDirectoryName(video),
            ShowNewFolderButton = true
        })
        {
            return dialog.ShowDialog(this) == DialogResult.OK ? dialog.SelectedPath : null;
        }
    }

    private string ChooseFile(string video)
    {
        string destination;
        using (var dialog = new SaveFileDialog
        {
            Title = "Save PowerPoint deck",
            DefaultExt = "pptx",
            Filter = "PowerPoint deck|*.pptx",
            FileName = Path.GetFileNameWithoutExtension(video) + " - frames.pptx",
            InitialDirectory = Path.GetDirectoryName(video),
            AddExtension = true,
            OverwritePrompt = true
        })
        {
            if (dialog.ShowDialog(this) != DialogResult.OK)
                return null;
            destination = dialog.FileName;
        }
        if (string.Equals(Path.GetFullPath(video), Path.GetFullPath(destination), StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, "Choose a different path for the PowerPoint deck.", Text,
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return null;
        }
        if (!string.Equals(Path.GetExtension(destination), ".pptx", StringComparison.OrdinalIgnoreCase))
        {
            MessageBox.Show(this, "Save the deck with the .pptx extension.", Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return null;
        }
        return destination;
    }

    private void SetStatus(string message, string detail)
    {
        status.Text = message;
        statusDetail.Text = detail;
        tip.SetToolTip(statusDetail, detail);
        outputPath.Visible = false;
    }

    private void CancelConversion()
    {
        secondary.Enabled = false;
        status.Text = "Canceling conversion…";
        activeConversion.Cancel();
    }

    private void StopBeforeClosing(object sender, FormClosingEventArgs args)
    {
        if (activeConversion == null)
            return;
        args.Cancel = true;
        closeAfterCancel = true;
        CancelConversion();
    }

    private void OpenSavedFile(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Win32Exception error)
        {
            MessageBox.Show(this, "The file is saved at " + path + Environment.NewLine + Environment.NewLine + error.Message,
                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    private void SaveEngineSource()
    {
        using (var dialog = new SaveFileDialog
        {
            Title = "Save FFmpeg source and license",
            Filter = "ZIP archive|*.zip",
            FileName = "FFmpeg-9.1-source-and-license.zip",
            OverwritePrompt = true
        })
        {
            if (dialog.ShowDialog(this) != DialogResult.OK)
                return;
            try { VideoEngine.SaveSourceArchive(dialog.FileName); }
            catch (IOException error)
            {
                MessageBox.Show(this, error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            catch (UnauthorizedAccessException error)
            {
                MessageBox.Show(this, error.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }
}
