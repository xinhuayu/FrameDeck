using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

internal sealed class ExportResult
{
    public readonly string Path;
    public readonly string CsvPath;
    public readonly string PicturesZipPath;
    public readonly int Slides;
    public readonly int Decks;
    public readonly bool IsFolder;
    public readonly ResolutionReport Resolution;

    public ExportResult(string path, string csvPath, string picturesZipPath, int slides, int decks, bool isFolder,
        ResolutionReport resolution)
    {
        Path = path;
        CsvPath = csvPath;
        PicturesZipPath = picturesZipPath;
        Slides = slides;
        Decks = decks;
        IsFolder = isFolder;
        Resolution = resolution;
    }
}

internal sealed class DeckOutput : IDisposable
{
    private const string ReportFileName = "Verification.csv";
    private const string PicturesZipName = "Pictures.zip";
    private static readonly Regex ReservedPictureName = new Regex(@"^(CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])\s*\.",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private readonly string destination;
    private readonly bool split;
    private readonly long? maximumBytes;
    private readonly int? maximumSlides;
    private readonly string picturePrefix;
    private readonly CancellationToken cancellation;
    private readonly List<string> parts = new List<string>();
    private readonly List<long> frameOffsets = new List<long>();
    private string staging;
    private FileStream file;
    private Deck deck;
    private FileStream frames;
    private byte[] moveBuffer;
    private int framesSeen;

    public DeckOutput(string destination, bool split, long? maximumBytes, int? maximumSlides, string picturePrefix,
        CancellationToken cancellation)
    {
        this.destination = destination;
        this.split = split;
        this.maximumBytes = maximumBytes;
        this.maximumSlides = maximumSlides;
        this.picturePrefix = picturePrefix;
        this.cancellation = cancellation;
        string directory = split ? destination : Path.GetDirectoryName(destination);
        staging = ExportFiles.CreateTempFolder(directory);
    }

    public static bool IsPicturePrefixValid(string prefix)
    {
        // Reserve space for the underscore, frame number and extension in a Windows filename.
        return !string.IsNullOrWhiteSpace(prefix) && prefix.Length <= 240
            && prefix.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && !ReservedPictureName.IsMatch(prefix);
    }

    public void AddFrame(PngFrameReader frame, Stream input)
    {
        cancellation.ThrowIfCancellationRequested();
        int pendingSlides = deck == null ? frameOffsets.Count : deck.SlideCount;
        if (maximumSlides.HasValue && pendingSlides >= maximumSlides.Value)
            FinishPart();

        if (maximumBytes.HasValue)
        {
            BufferFrame(frame, input);
            return;
        }

        if (deck == null)
        {
            string part = NextPartPath();
            file = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024);
            parts.Add(part);
            deck = new Deck(file);
        }
        deck.AddFrame(frame, input, cancellation);
    }

    public void FinishPart()
    {
        if (frameOffsets.Count > 0)
        {
            WriteSizedRange(0, frameOffsets.Count);
            frames.SetLength(0);
            frames.Position = 0;
            frameOffsets.Clear();
            return;
        }

        if (deck == null)
            return;
        try { deck.Finish(cancellation); }
        finally { ClosePart(); }
    }

    public ResolutionReport VerifyResolution(IList<SourceFrameRange> source, IList<FrameTimestamp> timestamps, IList<int> frameIndexes)
    {
        string singleDeckName = split ? null : Path.GetFileName(destination);
        using (var csv = new StreamWriter(Path.Combine(staging, ReportFileName), false, new UTF8Encoding(true)))
        using (var picturesFile = picturePrefix == null ? null : new FileStream(
            Path.Combine(staging, PicturesZipName), FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024))
        using (var pictures = picturesFile == null ? null : new ZipArchive(picturesFile, ZipArchiveMode.Create, true))
        {
            Action<int, ZipArchiveEntry> savePicture = null;
            if (pictures != null)
            {
                pictures.CreateEntry("Pictures/");
                var buffer = new byte[128 * 1024];
                savePicture = (frame, picture) => SavePicture(pictures, frame, picture, buffer);
            }

            csv.Write("Frame,Original timestamp (s),PowerPoint file,Slide,Original width (px),Original height (px),Exported width (px),Exported height (px)");
            csv.WriteLine(frameIndexes == null ? "" : ",Source frame");
            return ResolutionVerifier.Verify(parts, source, cancellation, (frame, deckName, slide, original, exported) =>
            {
                // Use a relative path so the column identifies the deck even after the folder moves.
                string fileName = (singleDeckName ?? deckName).Replace("\"", "\"\"");
                csv.Write(string.Format(CultureInfo.InvariantCulture, "{0},{1:0.000000000},\".\\{2}\",{3},{4},{5},{6},{7}",
                    frame, timestamps[frame - 1].Seconds, fileName, slide, original.Width, original.Height, exported.Width, exported.Height));
                if (frameIndexes != null)
                    csv.Write("," + (frameIndexes[frame - 1] + 1).ToString(CultureInfo.InvariantCulture));
                csv.WriteLine();
            }, savePicture);
        }
    }

    private void SavePicture(ZipArchive archive, int frame, ZipArchiveEntry picture, byte[] buffer)
    {
        string name = string.Format(CultureInfo.InvariantCulture, "Pictures/{0}_{1:D5}.png", picturePrefix, frame);
        using (Stream input = picture.Open())
        using (Stream output = archive.CreateEntry(name, CompressionLevel.NoCompression).Open())
        {
            int length;
            while ((length = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                cancellation.ThrowIfCancellationRequested();
                output.Write(buffer, 0, length);
            }
        }
    }

    public ExportResult Save(string video, int count, bool replace, ResolutionReport resolution)
    {
        cancellation.ThrowIfCancellationRequested();
        CloseFrameBuffer();
        if (!split)
        {
            string report = MoveSidecar(ReportFileName, " - verification", ".csv");
            string pictures = null;
            try
            {
                if (picturePrefix != null)
                    pictures = MoveSidecar(PicturesZipName, " - pictures", ".zip");
                cancellation.ThrowIfCancellationRequested();
                if (replace && File.Exists(destination))
                    File.Replace(parts[0], destination, null);
                else
                    File.Move(parts[0], destination);
            }
            catch
            {
                try { if (pictures != null) File.Delete(pictures); }
                finally { File.Delete(report); }
                throw;
            }
            return new ExportResult(destination, report, pictures, count, 1, false, resolution);
        }

        string name = Path.GetFileNameWithoutExtension(video) + " - frames";
        for (int index = 1; ; index++)
        {
            cancellation.ThrowIfCancellationRequested();
            string folder = Path.Combine(destination, index == 1 ? name : string.Format("{0} ({1})", name, index));
            try
            {
                Directory.Move(staging, folder);
                staging = null;
                string pictures = picturePrefix == null ? null : Path.Combine(folder, PicturesZipName);
                return new ExportResult(folder, Path.Combine(folder, ReportFileName), pictures, count, parts.Count, true, resolution);
            }
            catch (IOException)
            {
                if (!Directory.Exists(folder) && !File.Exists(folder))
                    throw;
            }
        }
    }

    private string MoveSidecar(string stagedName, string suffix, string extension)
    {
        string from = Path.Combine(staging, stagedName);
        string baseName = Path.Combine(Path.GetDirectoryName(destination), Path.GetFileNameWithoutExtension(destination) + suffix);
        for (int index = 1; ; index++)
        {
            cancellation.ThrowIfCancellationRequested();
            string target = index == 1 ? baseName + extension : string.Format("{0} ({1}){2}", baseName, index, extension);
            try
            {
                File.Move(from, target);
                return target;
            }
            catch (IOException)
            {
                if (!File.Exists(target) && !Directory.Exists(target))
                    throw;
            }
        }
    }

    private string NextPartPath()
    {
        return Path.Combine(staging, string.Format(CultureInfo.InvariantCulture, "Part {0:D4}.pptx", parts.Count + 1));
    }

    private void BufferFrame(PngFrameReader frame, Stream input)
    {
        if (frames == null)
        {
            frames = new FileStream(Path.Combine(staging, "frames.tmp"), FileMode.CreateNew,
                FileAccess.ReadWrite, FileShare.None, 128 * 1024, FileOptions.DeleteOnClose);
        }
        long frameStart = frames.Position;
        frameOffsets.Add(frameStart);
        frame.CopyTo(input, frames, cancellation);
        framesSeen++;

        long pngBytes = frames.Position;
        // The estimate groups frames. Only the finished file length enforces the limit.
        if (!MightExceedLimit(pngBytes, frameOffsets.Count))
            return;

        if (frameOffsets.Count > 1)
        {
            WriteSizedRange(0, frameOffsets.Count - 1);
            CarryLastFrame(frameStart, pngBytes - frameStart);
        }
        if (MightExceedLimit(frames.Position, 1))
            FinishPart();
    }

    private bool MightExceedLimit(long pngBytes, int count)
    {
        return pngBytes + pngBytes / 2000 + count * 1100L + 7000 > maximumBytes.Value;
    }

    private void CarryLastFrame(long start, long length)
    {
        if (moveBuffer == null)
            moveBuffer = new byte[128 * 1024];
        // Copy forward within the scratch file. Each write stays behind unread bytes.
        long copied = 0;
        while (copied < length)
        {
            cancellation.ThrowIfCancellationRequested();
            frames.Position = start + copied;
            int read = frames.Read(moveBuffer, 0, (int)Math.Min(moveBuffer.Length, length - copied));
            if (read == 0)
                throw new InvalidDataException("A buffered video frame could not be read.");
            frames.Position = copied;
            frames.Write(moveBuffer, 0, read);
            copied += read;
        }
        frames.SetLength(length);
        frameOffsets.Clear();
        frameOffsets.Add(0);
    }

    private void WriteSizedRange(int start, int count)
    {
        cancellation.ThrowIfCancellationRequested();
        string part = NextPartPath();
        long length = WriteCandidate(part, start, count);
        if (length <= maximumBytes.Value)
        {
            parts.Add(part);
            return;
        }

        File.Delete(part);
        if (count == 1)
        {
            int frameNumber = framesSeen - frameOffsets.Count + start + 1;
            decimal requiredMb = Math.Ceiling(length / 100000m) / 10m;
            throw new InvalidDataException(string.Format(
                "Frame {0:N0} needs at least {1:0.0} MB as a single-slide PowerPoint file. Increase the maximum file size to export it at full resolution.",
                frameNumber, requiredMb));
        }

        // Move enough frames from the end to allow for the measured overage, then
        // check both new files. Retrying preserves chronological order.
        int end = start + count;
        long endOffset = end < frameOffsets.Count ? frameOffsets[end] : frames.Length;
        int cut = end - 1;
        while (cut > start + 1 && endOffset - frameOffsets[cut] < length - maximumBytes.Value)
            cut--;
        WriteSizedRange(start, cut - start);
        WriteSizedRange(cut, end - cut);
    }

    private long WriteCandidate(string part, int start, int count)
    {
        var reader = new PngFrameReader();
        bool completed = false;
        try
        {
            frames.Position = frameOffsets[start];
            long length;
            using (var candidate = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024))
            {
                using (var sizedDeck = new Deck(candidate))
                {
                    for (int index = 0; index < count; index++)
                    {
                        if (!reader.Begin(frames, cancellation))
                            throw new InvalidDataException("A buffered video frame could not be read.");
                        sizedDeck.AddFrame(reader, frames, cancellation);
                    }
                    sizedDeck.Finish(cancellation);
                }
                length = candidate.Length;
            }
            completed = true;
            return length;
        }
        finally
        {
            if (!completed)
                File.Delete(part);
        }
    }

    private void CloseFrameBuffer()
    {
        if (frames != null)
            frames.Dispose();
        frames = null;
    }

    private void ClosePart()
    {
        try
        {
            if (deck != null)
                deck.Dispose();
        }
        finally
        {
            deck = null;
            if (file != null)
                file.Dispose();
            file = null;
        }
    }

    public void Reset()
    {
        try { ClosePart(); }
        finally
        {
            CloseFrameBuffer();
            frameOffsets.Clear();
            framesSeen = 0;
            foreach (string part in parts)
                File.Delete(part);
            parts.Clear();
            File.Delete(Path.Combine(staging, ReportFileName));
            File.Delete(Path.Combine(staging, PicturesZipName));
        }
    }

    public void Dispose()
    {
        if (staging == null)
            return;
        try { Reset(); }
        finally { ExportFiles.TryRemoveFolder(staging); }
    }
}

internal sealed class VideoEngine : IDisposable
{
    private string folder;
    public string Executable { get; private set; }

    public void Extract(CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        folder = ExportFiles.CreateTempFolder(Path.GetTempPath());
        Executable = Path.Combine(folder, "ffmpeg.exe");
        using (Stream blob = Assembly.GetExecutingAssembly().GetManifestResourceStream("FrameDeck.FFmpeg"))
        using (var decoded = new GZipStream(blob, CompressionMode.Decompress))
        using (var target = new FileStream(Executable, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024))
        {
            var buffer = new byte[128 * 1024];
            int length;
            while ((length = decoded.Read(buffer, 0, buffer.Length)) > 0)
            {
                cancellation.ThrowIfCancellationRequested();
                target.Write(buffer, 0, length);
            }
        }
    }

    public static void SaveSourceArchive(string path)
    {
        using (Stream source = Assembly.GetExecutingAssembly().GetManifestResourceStream("FrameDeck.FFmpegSource"))
        using (Stream file = File.Create(path))
            source.CopyTo(file);
    }

    public void Dispose()
    {
        if (folder == null)
            return;
        try { File.Delete(Executable); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        ExportFiles.TryRemoveFolder(folder);
    }
}

internal static class ExportFiles
{
    public static string CreateTempFolder(string parent)
    {
        string folder = Path.Combine(parent, ".FrameDeck-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        return folder;
    }

    public static void TryRemoveFolder(string folder)
    {
        try { Directory.Delete(folder); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
