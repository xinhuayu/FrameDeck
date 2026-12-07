using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

internal static class Conversion
{
    private const string PngOutput = "-fps_mode passthrough -noautoscale "
        + "-c:v png -compression_level 3 -threads:v 2 -f image2pipe pipe:1";
    private static readonly Regex FrameTimeBase = new Regex(
        @"^\[Parsed_showinfo_\d+ @ [^\]]+\]\s+(?:\[info\]\s+)?config in time_base:\s*(\d+)/(\d+)\s*,");
    private static readonly Regex FrameProperties = new Regex(
        @"^\[Parsed_showinfo_\d+ @ [^\]]+\]\s+(?:\[info\]\s+)?n:\s*(\d+)\s+pts:\s*(\S+) .*?\bfmt:(\S+) .*?\bsar:(\S+)\s+s:(\d+)x(\d+)");

    public static ExportResult Run(string video, string destination, bool replace, decimal? minutes, long? maximumBytes,
        int? maximumSlides, decimal? start, decimal? end, string picturePrefix, CancellationToken cancellation, Action<int> reportProgress,
        FrameSelection selection = null)
    {
        if (minutes.HasValue && minutes.Value <= 0)
            throw new ArgumentOutOfRangeException("minutes", "Minutes per file must be greater than zero.");
        if (maximumBytes.HasValue && maximumBytes.Value <= 0)
            throw new ArgumentOutOfRangeException("maximumBytes", "Maximum file size must be greater than zero.");
        if (maximumSlides.HasValue && maximumSlides.Value <= 0)
            throw new ArgumentOutOfRangeException("maximumSlides", "Maximum slides per file must be greater than zero.");
        if (start < 0 || (end.HasValue && end.Value <= (start ?? 0)))
            throw new ArgumentOutOfRangeException("end", "The end time must be later than the start time, and the start time must be zero or greater.");
        if (selection != null && picturePrefix == null)
            picturePrefix = "xx";
        if (picturePrefix != null && !DeckOutput.IsPicturePrefixValid(picturePrefix))
            throw new ArgumentException("Enter a valid Windows filename prefix for the PNGs.", "picturePrefix");
        cancellation.ThrowIfCancellationRequested();
        bool split = minutes.HasValue || maximumBytes.HasValue || maximumSlides.HasValue;
        using (var sourceLock = selection == null ? null : selection.OpenSource(video))
        using (var engine = new VideoEngine())
        using (var output = new DeckOutput(destination, split, maximumBytes, maximumSlides, picturePrefix, cancellation))
        {
            engine.Extract(cancellation);
            SourceVideo source = ScanSourceFrames(engine.Executable, video, start, end, cancellation, selection);
            bool clipped = start.HasValue || end.HasValue || selection != null;
            int count;
            try
            {
                count = WriteDecks(output, engine.Executable, video, minutes, source, clipped, false, cancellation, reportProgress);
            }
            catch (FrameFormatChangedException)
            {
                reportProgress(-2);
                output.Reset();
                count = WriteDecks(output, engine.Executable, video, minutes, source, true, true, cancellation, reportProgress);
            }
            reportProgress(-3);
            ResolutionReport resolution = output.VerifyResolution(source.Ranges, source.Timestamps,
                selection == null ? null : source.FrameIndexes);
            return output.Save(video, count, replace, resolution);
        }
    }

    private static int WriteDecks(DeckOutput output, string engine, string video, decimal? minutes, SourceVideo source,
        bool selectRanges, bool preserveMixedFormats, CancellationToken cancellation, Action<int> reportProgress)
    {
        var frameReader = new PngFrameReader();
        var progressClock = Stopwatch.StartNew();
        int count = 0;
        decimal partition = 0;
        FrameTimestamp first = source.Timestamps[0];
        Action<Stream> write = input =>
        {
            while (frameReader.Begin(input, cancellation))
            {
                if (count >= source.Timestamps.Count)
                    throw new InvalidDataException("The video produced more frames than expected during extraction.");
                if (minutes.HasValue)
                {
                    decimal nextPartition = Math.Floor(source.Timestamps[count].SecondsSince(first) / (minutes.Value * 60));
                    if (nextPartition > partition)
                    {
                        output.FinishPart();
                        partition = nextPartition;
                    }
                }
                output.AddFrame(frameReader, input);
                count++;
                if (count == 1 || progressClock.ElapsedMilliseconds >= 175)
                {
                    reportProgress(count);
                    progressClock.Restart();
                }
            }
        };

        if (!selectRanges)
        {
            RunEngine(engine, video, "", PngOutput, cancellation, write, null);
        }
        else
        {
            foreach (SourceFrameRange range in source.Ranges)
            {
                // Keep the selection counter across input changes. Evaluate the image size
                // after selection so the encoder starts with the current range's dimensions.
                string pixelFormat = preserveMixedFormats || range.Format != source.FirstFormat ? "-pix_fmt rgba64be " : "";
                string filter = Path.Combine(Path.GetDirectoryName(engine), "selection.txt");
                try
                {
                    File.WriteAllText(filter, "select='" + BuildSelection(source.FrameIndexes, range.Start, range.End)
                        + "',scale=w=iw:h=ih:eval=frame", new UTF8Encoding(false));
                    string command = string.Format(CultureInfo.InvariantCulture, "-/filter:v \"{0}\" -frames:v {1} ",
                        filter, range.End - range.Start + 1);
                    RunEngine(engine, video, "-reinit_filter 0 ", command + pixelFormat + PngOutput, cancellation, write, null);
                }
                finally
                {
                    File.Delete(filter);
                }
                if (count != range.End + 1)
                    throw new InvalidDataException("The frame count changed while reading the video. Check that the source file is complete.");
            }
        }

        if (count != source.Timestamps.Count)
            throw new InvalidDataException("The video produced fewer frames than expected during extraction.");
        reportProgress(-1);
        output.FinishPart();
        return count;
    }

    public static FrameIndex ReadFrameIndex(string engine, string video, CancellationToken cancellation)
    {
        return new FrameIndex(ScanSourceFrames(engine, video, null, null, cancellation).Timestamps.AsReadOnly());
    }

    public static IList<byte[]> ReadPreview(string engine, string video, FrameIndex index, int first, int count,
        CancellationToken cancellation, bool fullResolution = false)
    {
        // Try a container seek for later frames. The output timestamps must match the index.
        if (first > 0 && index.StrictlyIncreasing)
        {
            decimal previous = index[first - 1].Seconds;
            decimal position = Math.Floor((previous + index[first].Seconds) * 500000m) / 1000000m;
            if (position >= 0 && position > previous && position < index[first].Seconds)
            {
                var times = new List<FrameTimestamp>();
                int numerator = 0, denominator = 0;
                try
                {
                    IList<byte[]> frames = DecodePreview(engine, video, "-ss " + position.ToString(CultureInfo.InvariantCulture) + " ",
                        "showinfo=checksum=0", count, fullResolution, cancellation, line =>
                        {
                            Match timeBase = FrameTimeBase.Match(line);
                            if (timeBase.Success)
                            {
                                int.TryParse(timeBase.Groups[1].Value, out numerator);
                                int.TryParse(timeBase.Groups[2].Value, out denominator);
                            }
                            Match frame = FrameProperties.Match(line);
                            long pts;
                            if (times.Count < count && frame.Success && numerator > 0 && denominator > 0 &&
                                long.TryParse(frame.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out pts))
                                times.Add(new FrameTimestamp(pts, numerator, denominator));
                        });
                    bool exact = times.Count == count;
                    for (int i = 0; exact && i < count; i++)
                        exact = times[i].SecondsSince(index[first + i]) == 0;
                    if (exact)
                        return frames;
                }
                catch (InvalidDataException)
                {
                    cancellation.ThrowIfCancellationRequested();
                }
            }
        }

        string select = string.Format(CultureInfo.InvariantCulture, "select='between(n,{0},{1})'", first, first + count - 1);
        return DecodePreview(engine, video, "", select, count, fullResolution, cancellation, null);
    }

    private static IList<byte[]> DecodePreview(string engine, string video, string input, string filter, int count, bool fullResolution,
        CancellationToken cancellation, Action<string> inspect)
    {
        const string fit = "scale=800:450:force_original_aspect_ratio=decrease:reset_sar=1:eval=frame,"
            + "format=rgb24,pad=800:450:(ow-iw)/2:(oh-ih)/2:eval=frame";
        string output = string.Format(CultureInfo.InvariantCulture, "-vf \"{0}{1}\" -frames:v {2} ",
            filter, fullResolution ? "" : "," + fit, count);
        var frames = new List<byte[]>(count);
        var png = new PngFrameReader();
        RunEngine(engine, video, input + "-reinit_filter 0 ", output + PngOutput, cancellation, stream =>
        {
            while (png.Begin(stream, cancellation))
            {
                using (var image = new MemoryStream())
                {
                    png.CopyTo(stream, image, cancellation);
                    frames.Add(image.ToArray());
                }
            }
        }, inspect);
        if (frames.Count != count)
            throw new InvalidDataException("The requested frames could not be previewed.");
        return frames;
    }

    private static SourceVideo ScanSourceFrames(string engine, string video, decimal? start, decimal? end,
        CancellationToken cancellation, FrameSelection selection = null)
    {
        var source = new SourceVideo();
        SourceFrameRange current = null;
        string previousAspect = null;
        int frameNumber = 0;
        int timeNumerator = 0;
        int timeDenominator = 0;
        bool invalidMetadata = false;
        // Read original presentation timestamps and oriented dimensions before PNG conversion.
        // setpts is downstream of showinfo and keeps the scan output sequential.
        RunEngine(engine, video, "-reinit_filter 0 ",
            "-vf showinfo=checksum=0,setpts=N -fps_mode passthrough -enc_time_base filter -c:v wrapped_avframe -f null NUL",
            cancellation, input => input.CopyTo(Stream.Null), line =>
            {
                Match timeBase = FrameTimeBase.Match(line);
                if (timeBase.Success)
                {
                    if (!int.TryParse(timeBase.Groups[1].Value, out timeNumerator)
                        || !int.TryParse(timeBase.Groups[2].Value, out timeDenominator))
                        invalidMetadata = true;
                    return;
                }
                Match match = FrameProperties.Match(line);
                if (!match.Success)
                    return;
                int index;
                long pts;
                uint width, height;
                if (!int.TryParse(match.Groups[1].Value, out index) || index != frameNumber
                    || !long.TryParse(match.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out pts)
                    || !uint.TryParse(match.Groups[5].Value, out width) || !uint.TryParse(match.Groups[6].Value, out height)
                    || pts == long.MinValue || width == 0 || height == 0 || timeNumerator <= 0 || timeDenominator <= 0)
                {
                    invalidMetadata = true;
                    return;
                }
                frameNumber++;
                string format = match.Groups[3].Value;
                if (index == 0)
                    source.FirstFormat = format;
                var timestamp = new FrameTimestamp(pts, timeNumerator, timeDenominator);
                decimal seconds = timestamp.Seconds;
                string aspect = match.Groups[4].Value;
                var size = new PixelSize(width, height);
                if (current != null && (format != current.Format || aspect != previousAspect || !size.Matches(current.Size)))
                    current = null;
                if ((selection != null && !selection.Contains(index))
                    || (start.HasValue && seconds < start.Value) || (end.HasValue && seconds >= end.Value))
                    return;

                if (current == null)
                {
                    current = new SourceFrameRange
                    {
                        Start = source.Timestamps.Count, Size = size, Format = format
                    };
                    source.Ranges.Add(current);
                    previousAspect = aspect;
                }
                current.End = source.Timestamps.Count;
                source.Timestamps.Add(timestamp);
                source.FrameIndexes.Add(index);
            });
        if (invalidMetadata)
            throw new ResolutionVerificationException("The video engine did not provide a complete sequence of source timestamps and frame dimensions.");
        if (frameNumber == 0)
            throw new InvalidDataException("The video contains no decodable frames.");
        if (selection != null && selection.LastFrame >= frameNumber)
            throw new InvalidDataException("The selected frames no longer match this video. Open the frame picker again.");
        if (source.Timestamps.Count == 0)
            throw new InvalidDataException(selection == null ? "No video frames start within the selected time range."
                : "None of the checked frames are in the current time range.");
        return source;
    }

    private static string BuildSelection(IList<int> frames, int first, int last)
    {
        if (frames[last] - frames[first] == last - first)
            return string.Format(CultureInfo.InvariantCulture, "between(n,{0},{1})", frames[first], frames[last]);
        var starts = new List<int> { first };
        for (int i = first + 1; i <= last; i++)
        {
            if (frames[i] != frames[i - 1] + 1)
                starts.Add(i);
        }
        starts.Add(last + 1);
        var expression = new StringBuilder();
        AppendSelection(expression, frames, starts, 0, starts.Count - 2);
        return expression.ToString();
    }

    // A balanced expression keeps FFmpeg's parser depth small for sparse selections.
    private static void AppendSelection(StringBuilder expression, IList<int> frames, IList<int> starts, int first, int last)
    {
        if (first == last)
        {
            expression.AppendFormat(CultureInfo.InvariantCulture, "between(n,{0},{1})",
                frames[starts[first]], frames[starts[first + 1] - 1]);
            return;
        }
        int middle = first + (last - first) / 2;
        expression.AppendFormat(CultureInfo.InvariantCulture, "if(lt(n,{0}),", frames[starts[middle + 1]]);
        AppendSelection(expression, frames, starts, first, middle);
        expression.Append(',');
        AppendSelection(expression, frames, starts, middle + 1, last);
        expression.Append(')');
    }

    private static void RunEngine(string engine, string video, string inputOptions, string outputOptions,
        CancellationToken cancellation, Action<Stream> read, Action<string> inspect)
    {
        var errors = new StringBuilder();
        var startInfo = new ProcessStartInfo
        {
            FileName = engine,
            Arguments = "-hide_banner -nostdin -nostats -loglevel " + (inspect == null ? "error" : "repeat+level+info")
                + " -xerror -copyts -start_at_zero -protocol_whitelist file,pipe " + inputOptions + "-i \"" + video + "\" "
                + "-map 0:V:0 " + outputOptions,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardErrorEncoding = Encoding.UTF8
        };

        using (var process = new Process { StartInfo = startInfo })
        {
            process.ErrorDataReceived += (sender, args) =>
            {
                if (args.Data == null)
                    return;
                if (inspect != null)
                    inspect(args.Data);
                if (errors.Length < 4096 && (inspect == null || args.Data.Contains("[error]")))
                    errors.AppendLine(args.Data);
            };
            cancellation.ThrowIfCancellationRequested();
            process.Start();
            try
            {
                process.BeginErrorReadLine();
                using (cancellation.Register(() => Stop(process)))
                using (var input = new BufferedStream(process.StandardOutput.BaseStream, 128 * 1024))
                {
                    read(input);
                    process.WaitForExit();
                    cancellation.ThrowIfCancellationRequested();
                    if (process.ExitCode != 0)
                    {
                        string details = errors.ToString().Trim();
                        if (inspect == null && details.Contains("Frame size or pixel format does not match the encoder"))
                            throw new FrameFormatChangedException();
                        throw new InvalidDataException("FrameDeck could not decode the video."
                            + (details.Length == 0 ? "" : Environment.NewLine + Environment.NewLine + details));
                    }
                }
            }
            catch (Exception)
            {
                cancellation.ThrowIfCancellationRequested();
                throw;
            }
            finally
            {
                Stop(process);
                process.WaitForExit();
            }
        }
    }

    private static void Stop(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill();
        }
        catch (InvalidOperationException) { }
        catch (System.ComponentModel.Win32Exception)
        {
            if (!process.HasExited)
                throw;
        }
    }

    private sealed class FrameFormatChangedException : IOException
    {
        public FrameFormatChangedException() : base("The video engine could not encode frames with the source video’s changing format.") { }
    }

    private sealed class SourceVideo
    {
        public readonly List<SourceFrameRange> Ranges = new List<SourceFrameRange>();
        public readonly List<FrameTimestamp> Timestamps = new List<FrameTimestamp>();
        public readonly List<int> FrameIndexes = new List<int>();
        public string FirstFormat;
    }
}

internal struct FrameTimestamp
{
    private readonly long ticks;
    private readonly int numerator;
    private readonly int denominator;

    public FrameTimestamp(long ticks, int numerator, int denominator)
    {
        this.ticks = ticks;
        this.numerator = numerator;
        this.denominator = denominator;
    }

    public decimal Seconds { get { return (decimal)ticks * numerator / denominator; } }

    public decimal SecondsSince(FrameTimestamp previous)
    {
        if (numerator == previous.numerator && denominator == previous.denominator)
            return ((decimal)ticks - previous.ticks) * numerator / denominator;
        return Seconds - previous.Seconds;
    }
}

internal sealed class PngFrameReader
{
    private static readonly byte[] Signature = { 137, 80, 78, 71, 13, 10, 26, 10 };
    private readonly byte[] header = new byte[8];
    private readonly byte[] bytes = new byte[128 * 1024];
    private double pixelAspect;
    public double Aspect { get; private set; }

    public bool Begin(Stream input, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        int first = input.ReadByte();
        if (first == -1)
            return false;
        bytes[0] = (byte)first;
        ReadExactly(input, bytes, 1, Signature.Length - 1);
        for (int i = 0; i < Signature.Length; i++)
        {
            if (bytes[i] != Signature[i])
                throw new InvalidDataException("The video engine returned an invalid PNG frame.");
        }
        return true;
    }

    public PixelSize ReadDimensions(Stream input, CancellationToken cancellation)
    {
        if (!Begin(input, cancellation))
            throw new InvalidDataException("An embedded PNG is empty.");
        ReadExactly(input, header, 0, header.Length);
        if (UInt32At(header, 0) != 13 || Encoding.ASCII.GetString(header, 4, 4) != "IHDR")
            throw new InvalidDataException("An embedded PNG has an invalid header.");
        ReadExactly(input, bytes, 0, 8);
        var size = new PixelSize(UInt32At(bytes, 0), UInt32At(bytes, 4));
        if (size.Width == 0 || size.Height == 0)
            throw new InvalidDataException("An embedded PNG has invalid dimensions.");
        return size;
    }

    public void CopyTo(Stream input, Stream output, CancellationToken cancellation)
    {
        pixelAspect = 1;
        uint width = 0, height = 0;
        output.Write(Signature, 0, Signature.Length);
        while (true)
        {
            cancellation.ThrowIfCancellationRequested();
            ReadExactly(input, header, 0, header.Length);
            output.Write(header, 0, header.Length);
            uint length = UInt32At(header, 0);
            string type = Encoding.ASCII.GetString(header, 4, 4);

            // The PNG chunk length excludes its four-byte checksum.
            long remaining = length + 4L;
            bool firstBlock = true;
            while (remaining > 0)
            {
                cancellation.ThrowIfCancellationRequested();
                int amount = (int)Math.Min(bytes.Length, remaining);
                ReadExactly(input, bytes, 0, amount);
                if (firstBlock && type == "IHDR" && length == 13)
                {
                    width = UInt32At(bytes, 0);
                    height = UInt32At(bytes, 4);
                }
                // FFmpeg's PNG encoder stores the sample aspect ratio in pHYs.
                if (firstBlock && type == "pHYs" && length == 9)
                {
                    uint numerator = UInt32At(bytes, 0);
                    uint denominator = UInt32At(bytes, 4);
                    if (numerator > 0 && denominator > 0)
                        pixelAspect = (double)numerator / denominator;
                }
                output.Write(bytes, 0, amount);
                firstBlock = false;
                remaining -= amount;
            }
            if (type == "IEND")
                break;
        }
        if (width == 0 || height == 0)
            throw new InvalidDataException("A PNG frame has invalid dimensions.");
        Aspect = width * pixelAspect / height;
    }

    private static uint UInt32At(byte[] data, int offset)
    {
        return ((uint)data[offset] << 24) | ((uint)data[offset + 1] << 16)
            | ((uint)data[offset + 2] << 8) | data[offset + 3];
    }

    private static void ReadExactly(Stream input, byte[] data, int offset, int count)
    {
        while (count > 0)
        {
            int read = input.Read(data, offset, count);
            if (read == 0)
                throw new InvalidDataException("The video engine stopped partway through a PNG frame.");
            offset += read;
            count -= read;
        }
    }
}
