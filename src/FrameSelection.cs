using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

internal sealed class FrameSelection
{
    private readonly string sourcePath;
    private readonly long sourceLength;
    private readonly DateTime sourceModified;
    private readonly FileIdentity? sourceIdentity;
    private readonly HashSet<int> indexes;
    public int Count { get { return indexes.Count; } }
    public int FirstFrame { get; private set; }
    public int LastFrame { get; private set; }

    public FrameSelection(FileInfo source, FileStream openedSource, IEnumerable<int> frames)
    {
        sourcePath = source.FullName;
        sourceLength = source.Length;
        sourceModified = source.LastWriteTimeUtc;
        sourceIdentity = GetIdentity(openedSource);
        indexes = new HashSet<int>(frames);
        if (indexes.Count == 0)
            throw new ArgumentException("Check at least one video frame.", "frames");
        FirstFrame = indexes.Min();
        LastFrame = indexes.Max();
        if (FirstFrame < 0)
            throw new ArgumentException("Frame numbers must be positive.", "frames");
    }

    public bool Contains(int index)
    {
        return indexes.Contains(index);
    }

    public IEnumerable<int> GetIndexes()
    {
        return indexes.ToArray();
    }

    public FileStream OpenSource(string path)
    {
        var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            var current = new FileInfo(path);
            if (!string.Equals(sourcePath, current.FullName, StringComparison.OrdinalIgnoreCase)
                || sourceLength != current.Length || sourceModified != current.LastWriteTimeUtc
                || (sourceIdentity.HasValue && !sourceIdentity.Equals(GetIdentity(file))))
                throw new InvalidDataException("The source video changed after you picked frames. Open the frame picker again.");
            return file;
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    // Network file systems can decline to provide a file ID. Use the metadata checks in that case.
    private static FileIdentity? GetIdentity(FileStream file)
    {
        const int fileIdInfo = 18;
        FileIdentity identity;
        return GetFileInformationByHandleEx(file.SafeFileHandle, fileIdInfo, out identity, Marshal.SizeOf(typeof(FileIdentity)))
            ? (FileIdentity?)identity : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileIdentity
    {
        public ulong VolumeSerialNumber;
        public ulong FileIdLow;
        public ulong FileIdHigh;
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int informationClass,
        out FileIdentity information, int informationSize);
}

internal sealed class FrameIndex
{
    private readonly IList<FrameTimestamp> timestamps;
    public int Count { get { return timestamps.Count; } }
    public FrameTimestamp this[int index] { get { return timestamps[index]; } }
    public bool StrictlyIncreasing { get; private set; }

    public FrameIndex(IList<FrameTimestamp> timestamps)
    {
        this.timestamps = timestamps;
        StrictlyIncreasing = true;
        for (int i = 1; i < timestamps.Count; i++)
        {
            if (timestamps[i].SecondsSince(timestamps[i - 1]) <= 0)
            {
                StrictlyIncreasing = false;
                break;
            }
        }
    }
}
