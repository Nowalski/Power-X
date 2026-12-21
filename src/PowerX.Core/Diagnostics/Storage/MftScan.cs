using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PowerX.Core.Diagnostics.Storage;

/// <summary>How a Storage scan reads the disk.</summary>
public enum StorageScanMethod
{
    /// <summary>The fast scan for a whole local NTFS drive when PowerX runs as administrator,
    /// otherwise folder by folder. (Options only; a tree reports what was used.)</summary>
    Auto,
    /// <summary>Folder by folder, from the directory listings.</summary>
    Walk,
    /// <summary>From the drive's NTFS master file table, in one sequential read.</summary>
    Mft,
}

/// <summary>
/// The fast scan of a whole NTFS drive: read the Master File Table (one record per file and
/// folder) straight from the volume in large sequential chunks, the way WizTree does, instead of
/// listing millions of folders one by one. Needs administrator rights (the volume is opened for
/// reading); never writes. See docs/DECISIONS.md D-049.
/// <para>
/// Steps: open <c>\\.\C:</c> read-only with read/write sharing; <c>FSCTL_GET_NTFS_VOLUME_DATA</c>
/// gives the record size, the cluster size, where the MFT starts and how much of it is in use;
/// record 0 (the $MFT's own record) gives the MFT's run list, followed through its attribute list
/// when the MFT is fragmented enough to have one; then the MFT is read 4 MB at a time (the next
/// chunk is read while this one is parsed) and every record goes through
/// <see cref="MftParser"/> into an <see cref="MftIndex"/>, which builds the same
/// <see cref="StorageTree"/> the folder-by-folder scan builds.
/// </para>
/// </summary>
internal static partial class MftScan
{
    private const int ChunkBytes = 4 * 1024 * 1024;

    /// <summary>Why the fast scan cannot be used for <paramref name="fullPath"/>, or null when it
    /// can be tried. <paramref name="volumeRoot"/> is the drive's root ("C:\").</summary>
    public static string? WhyNot(string fullPath, bool wholeDriveOnly, out string volumeRoot)
    {
        volumeRoot = "";
        if (!OperatingSystem.IsWindows()) return "The fast scan reads NTFS drives on Windows only.";
        string? root = Path.GetPathRoot(fullPath);
        if (string.IsNullOrEmpty(root) || root.StartsWith(@"\\", StringComparison.Ordinal) || root.Length < 2 || root[1] != ':')
            return "The fast scan needs a local drive letter.";
        volumeRoot = root.Length == 2 ? root + "\\" : root;
        if (wholeDriveOnly && !fullPath.TrimEnd('\\', '/').Equals(volumeRoot.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            return "The fast scan reads whole drives; this is a folder.";
        try
        {
            var drive = new DriveInfo(volumeRoot);
            if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable))
                return $"The fast scan reads local drives; this one is {drive.DriveType.ToString().ToLowerInvariant()}.";
            if (!drive.IsReady) return "The drive is not ready (locked by BitLocker or removed).";
            string format = drive.DriveFormat;
            if (!format.Equals("NTFS", StringComparison.OrdinalIgnoreCase))
                return $"The fast scan reads NTFS drives; this one is {format}.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return "The drive could not be queried: " + ex.Message;
        }
        if (!PrivilegeCheck.IsElevated()) return "The fast scan needs administrator rights.";
        return null;
    }

    /// <summary>
    /// Read the MFT of <paramref name="volumeRoot"/> and return the tree for
    /// <paramref name="fullPath"/> (the drive root, or a folder on it). Stopping returns what was
    /// read so far, marked incomplete. Throws on anything unexpected; the caller falls back to
    /// the folder-by-folder scan.
    /// </summary>
    public static StorageTree Run(string fullPath, string volumeRoot, IProgress<StorageScanProgress>? progress,
                                  Stopwatch sw, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        string device = @"\\.\" + volumeRoot.TrimEnd('\\');
        using var h = OpenVolume(device);
        var vol = VolumeData(h);
        var reader = new VolumeReader(h, vol.BytesPerSector);
        var runs = MftRuns(reader, vol);
        long total = vol.MftValidDataLength / vol.RecordSize;
        if (total < MftIndex.FirstUserRecord) throw new InvalidDataException("The MFT is too small.");

        var index = new MftIndex(total);
        var info = new MftRecordInfo();
        int chunk = Math.Max(ChunkBytes / vol.RecordSize * vol.RecordSize, Math.Max(vol.RecordSize, vol.ClusterSize));
        long bytesTotal = total * vol.RecordSize;
        long chunks = (bytesTotal + chunk - 1) / chunk;
        long nextReport = 0, parsedBytes = 0;
        bool cancelled = false;
        var readSw = new Stopwatch();
        var parseSw = new Stopwatch();

        // Several readers, each with its own handle (a synchronous handle does one read at a time),
        // keep a few reads in flight, which is what SSDs and cloud disks need to reach full speed;
        // one thread parses chunks as they arrive. Records can be taken in any order (MftIndex).
        // Each buffer has a cluster of slack: the last chunk is read up to a whole sector.
        int readerCount = (int)Math.Clamp(chunks, 1, Readers);
        var buffers = new List<AlignedBuffer>();
        var handles = new List<SafeFileHandle>();
        using var stop = new CancellationTokenSource();
        var free = new BlockingCollection<AlignedBuffer>();
        var filled = new BlockingCollection<(AlignedBuffer Buf, long Pos, int Len)>();
        Exception? readError = null;
        long next = -1;
        int running = readerCount;
        var threads = new List<Thread>();
        try
        {
            for (int i = 0; i < readerCount * 2; i++) { var buf = new AlignedBuffer(chunk + vol.ClusterSize); buffers.Add(buf); free.Add(buf, CancellationToken.None); }
            for (int i = 0; i < readerCount; i++)
            {
                var rh = i == 0 ? h : OpenVolume(device);
                if (i > 0) handles.Add(rh);
                var r = new VolumeReader(rh, vol.BytesPerSector);
                var t = new Thread(() =>
                {
                    try
                    {
                        while (!stop.IsCancellationRequested)
                        {
                            long c = Interlocked.Increment(ref next);
                            if (c >= chunks) break;
                            var buf = free.Take(stop.Token);
                            long pos = c * chunk;
                            int len = (int)Math.Min(chunk, bytesTotal - pos);
                            r.ReadMft(runs, vol.ClusterSize, pos, buf, len);
                            filled.Add((buf, pos, len), CancellationToken.None);
                        }
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception ex) { Interlocked.CompareExchange(ref readError, ex, null); stop.Cancel(); }
                    finally { if (Interlocked.Decrement(ref running) == 0) filled.CompleteAdding(); }
                }) { IsBackground = true, Name = "PowerX MFT read" };
                threads.Add(t);
                t.Start();
            }

            readSw.Start();
            while (true)
            {
                if (!filled.TryTake(out var item, 100, CancellationToken.None))
                {
                    if (filled.IsCompleted) break;
                    if (ct.IsCancellationRequested) { cancelled = true; break; }
                    continue;
                }
                readSw.Stop();
                parseSw.Start();
                ParseChunk(item.Buf.Span[..item.Len], (uint)(item.Pos / vol.RecordSize), vol.RecordSize, info, index);
                parseSw.Stop();
                free.Add(item.Buf, CancellationToken.None);
                parsedBytes += item.Len;
                if (sw.ElapsedMilliseconds >= nextReport)
                {
                    nextReport = sw.ElapsedMilliseconds + 200;
                    progress?.Report(new StorageScanProgress(index.Files, index.Folders, index.Bytes,
                        $"Reading the drive's file table ({100 * parsedBytes / bytesTotal}%)", sw.Elapsed, parsedBytes / vol.RecordSize, total));
                }
                if (ct.IsCancellationRequested) { cancelled = true; break; }
                readSw.Start();
            }
            readSw.Stop();
        }
        finally
        {
            stop.Cancel();
            foreach (var t in threads) t.Join();
            foreach (var x in handles) x.Dispose();
            foreach (var buf in buffers) buf.Dispose();
            free.Dispose();
            filled.Dispose();
        }
        if (readError is not null && !cancelled) throw new IOException("Reading the MFT failed: " + readError.Message, readError);

        progress?.Report(new StorageScanProgress(index.Files, index.Folders, index.Bytes, "Building the folder tree", sw.Elapsed,
            parsedBytes / vol.RecordSize, total));
        var buildSw = Stopwatch.StartNew();
        string? sub = fullPath.TrimEnd('\\', '/').Length > volumeRoot.TrimEnd('\\').Length
            ? fullPath[volumeRoot.Length..] : null;
        // Not cancellable: everything is in memory by now and this takes under a second. Stopping
        // here used to throw the finished read away and show an empty drive.
        var tree = index.Build(sub is null ? volumeRoot : fullPath, sub, vol.ClusterSize, CancellationToken.None);
        tree.Complete = !cancelled;
        LastStats = $"records {total:N0} ({bytesTotal / 1048576:N0} MB, {vol.RecordSize} B each), readers {readerCount}, " +
                    $"waiting for reads {readSw.Elapsed.TotalSeconds:0.00} s, parsing {parseSw.Elapsed.TotalSeconds:0.00} s, " +
                    $"tree {buildSw.Elapsed.TotalSeconds:0.00} s, orphans {index.Orphans:N0}";
        return tree;
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
    private static void ParseChunk(Span<byte> span, uint first, int recordSize, MftRecordInfo info, MftIndex index)
    {
        for (int off = 0, i = 0; off + recordSize <= span.Length; off += recordSize, i++)
        {
            var rec = span.Slice(off, recordSize);
            if (!MftParser.LooksLikeRecord(rec)) continue;
            if (MftParser.Parse(rec, first + (uint)i, info)) index.Add(info);
        }
    }

    /// <summary>Timings of the last fast scan, for the record (tests print it).</summary>
    internal static string? LastStats { get; private set; }

    private const int Readers = 4;

    private static SafeFileHandle OpenVolume(string device)
    {
        var h = CreateFileW(device, 0x80000000 /* GENERIC_READ */, 3 /* share read | write */, 0, 3 /* OPEN_EXISTING */,
            0x08000000 /* FILE_FLAG_SEQUENTIAL_SCAN */, 0);
        if (h.IsInvalid)
        {
            int err = Marshal.GetLastPInvokeError();
            h.Dispose();
            throw new Win32Exception(err, "Could not open the volume");
        }
        return h;
    }

    /// <summary>Describe one MFT record of a volume, attribute by attribute (diagnostics, tests).</summary>
    internal static string DescribeRecord(string volumeRoot, long record)
    {
        using var h = OpenVolume(@"\\.\" + volumeRoot.TrimEnd('\\'));
        var vol = VolumeData(h);
        var reader = new VolumeReader(h, vol.BytesPerSector);
        var runs = MftRuns(reader, vol);
        long at = record * vol.RecordSize;
        long clusterStart = at / vol.ClusterSize * vol.ClusterSize;
        int readLen = (int)(((at - clusterStart) + vol.RecordSize + vol.ClusterSize - 1) / vol.ClusterSize * vol.ClusterSize);
        using var big = new AlignedBuffer(readLen + vol.ClusterSize);
        reader.ReadMft(runs, vol.ClusterSize, clusterStart, big, readLen);
        return MftParser.Describe(big.Span.Slice((int)(at - clusterStart), vol.RecordSize).ToArray());
    }

    internal readonly record struct NtfsVolume(int BytesPerSector, int ClusterSize, int RecordSize, long MftValidDataLength, long MftStartLcn);

    private static NtfsVolume VolumeData(SafeFileHandle h)
    {
        var buf = new byte[128];
        if (!DeviceIoControl(h, 0x00090064 /* FSCTL_GET_NTFS_VOLUME_DATA */, 0, 0, buf, buf.Length, out int got, 0) || got < 96)
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "Not an NTFS volume");
        var s = buf.AsSpan();
        int sector = BitConverter.ToInt32(s[40..]), cluster = BitConverter.ToInt32(s[44..]), record = BitConverter.ToInt32(s[48..]);
        long valid = BitConverter.ToInt64(s[56..]), start = BitConverter.ToInt64(s[64..]);
        static bool Pow2(int v, int min, int max) => v >= min && v <= max && (v & (v - 1)) == 0;
        if (!Pow2(sector, 512, 65536) || !Pow2(cluster, 512, 2 * 1024 * 1024) || !Pow2(record, 1024, 65536) || valid <= 0 || start <= 0)
            throw new InvalidDataException("Unexpected NTFS volume data.");
        return new NtfsVolume(sector, cluster, record, valid, start);
    }

    /// <summary>The MFT's own run list, from record 0, through its attribute list if it has one.</summary>
    private static List<MftRun> MftRuns(VolumeReader reader, NtfsVolume vol)
    {
        var info = new MftRecordInfo();
        var rec0 = reader.ReadBytes(vol.MftStartLcn * vol.ClusterSize, vol.RecordSize);
        if (!MftParser.Parse(rec0, 0, info, details: true) || !info.InUse || !info.HasData)
            throw new InvalidDataException("The $MFT record could not be read.");
        var pieces = new List<(long StartVcn, List<MftRun> Runs)>(info.DataPieces);
        var list = new List<MftAttrListEntry>(info.AttributeList);
        if (info.AttributeListRuns is { } alRuns)
        {
            var bytes = reader.ReadRuns(alRuns, vol.ClusterSize, info.AttributeListSize);
            if (!MftParser.ReadAttributeList(bytes, list)) throw new InvalidDataException("The $MFT attribute list could not be read.");
        }
        // Extension records holding later pieces of $MFT's $DATA. They sit in the part of the MFT
        // that record 0 already maps (NTFS keeps them low), so read them through what is known.
        var seen = new HashSet<ulong> { 0 };
        foreach (var e in list)
        {
            ulong rec = e.Reference & MftParser.RecordMask;
            if (e.Type != MftParser.Data || e.Named || !seen.Add(rec)) continue;
            var known = Concat(pieces);
            long at = (long)rec * vol.RecordSize;
            long clusterStart = at / vol.ClusterSize * vol.ClusterSize;
            int readLen = (int)(((at - clusterStart) + vol.RecordSize + vol.ClusterSize - 1) / vol.ClusterSize * vol.ClusterSize);
            var bytes = new byte[vol.RecordSize];
            using (var big = new AlignedBuffer(readLen + vol.ClusterSize))
            {
                reader.ReadMft(known, vol.ClusterSize, clusterStart, big, readLen);
                big.Span.Slice((int)(at - clusterStart), vol.RecordSize).CopyTo(bytes);
            }
            var ext = new MftRecordInfo();
            if (!MftParser.Parse(bytes, (uint)rec, ext, details: true) || !ext.InUse)
                throw new InvalidDataException("An $MFT extension record could not be read.");
            pieces.AddRange(ext.DataPieces);
        }
        var runs = Concat(pieces);
        long clusters = 0;
        foreach (var r in runs) clusters += r.Length;
        if (clusters * vol.ClusterSize < vol.MftValidDataLength) throw new InvalidDataException("The $MFT run list is shorter than the MFT.");
        return runs;
    }

    private static List<MftRun> Concat(List<(long StartVcn, List<MftRun> Runs)> pieces)
    {
        var runs = new List<MftRun>();
        foreach (var p in pieces.OrderBy(p => p.StartVcn)) runs.AddRange(p.Runs);
        return runs;
    }

    /// <summary>Sector-aligned native memory (volume reads want aligned offsets and lengths, and
    /// an aligned buffer keeps every driver happy).</summary>
    private sealed unsafe class AlignedBuffer : IDisposable
    {
        public readonly byte* Ptr;
        public readonly int Length;
        public AlignedBuffer(int length)
        {
            Length = length;
            Ptr = (byte*)NativeMemory.AlignedAlloc((nuint)length, 4096);
        }
        public Span<byte> Span => new(Ptr, Length);
        public void Dispose() => NativeMemory.AlignedFree(Ptr);
    }

    private sealed unsafe class VolumeReader(SafeFileHandle h, int sector)
    {
        /// <summary>Read <paramref name="length"/> bytes at a sector-aligned offset.</summary>
        public void Read(long offset, byte* dest, int length)
        {
            int done = 0;
            while (done < length)
            {
                var ov = new NativeOverlapped { OffsetLow = (int)(offset + done), OffsetHigh = (int)((offset + done) >> 32) };
                if (!ReadFile(h, dest + done, (uint)(length - done), out uint got, &ov))
                    throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not read the volume");
                if (got == 0) throw new EndOfStreamException("The volume ended early.");
                done += (int)got;
            }
        }

        public byte[] ReadBytes(long offset, int length)
        {
            long start = offset / sector * sector;
            int len = (int)(((offset - start) + length + sector - 1) / sector * sector);
            using var buf = new AlignedBuffer(len);
            Read(start, buf.Ptr, len);
            return buf.Span.Slice((int)(offset - start), length).ToArray();
        }

        /// <summary>Read <paramref name="length"/> bytes of a non-resident attribute from its runs.</summary>
        public byte[] ReadRuns(List<MftRun> runs, int cluster, long length)
        {
            if (length is < 0 or > 64 * 1024 * 1024) throw new InvalidDataException("Unexpected attribute size.");
            long clusters = 0;
            foreach (var r in runs) clusters += r.Length;
            int all = (int)Math.Min(clusters * cluster, (length + cluster - 1) / cluster * cluster);
            using var buf = new AlignedBuffer(all + cluster);
            ReadMft(runs, cluster, 0, buf, all);
            return buf.Span[..(int)Math.Min(length, all)].ToArray();
        }

        /// <summary>Read the stream mapped by <paramref name="runs"/> from virtual byte
        /// <paramref name="pos"/> (cluster-aligned) into <paramref name="into"/>: a chunk can span
        /// several runs, and a sparse run reads as zeros.</summary>
        public void ReadMft(List<MftRun> runs, int cluster, long pos, AlignedBuffer into, int length)
        {
            int done = 0;
            long vcnStart = 0;
            foreach (var r in runs)
            {
                if (done >= length) break;
                long runBytes = r.Length * cluster, runStart = vcnStart * cluster;
                vcnStart += r.Length;
                long want = pos + done;
                if (want >= runStart + runBytes) continue;
                long inRun = want - runStart;
                int n = (int)Math.Min(length - done, runBytes - inRun);
                if (r.Sparse) into.Span.Slice(done, n).Clear();
                else
                {
                    // Volume reads come in whole sectors; the buffer has room past `length` for that.
                    int whole = (n + sector - 1) / sector * sector;
                    if (whole > into.Length - done) throw new InvalidOperationException("Read buffer too small.");
                    Read(r.Lcn * cluster + inRun, into.Ptr + done, whole);
                }
                done += n;
            }
            if (done < length) throw new InvalidDataException("The MFT is longer than its run list.");
        }

    }

    /// <summary>The MFT record number of a file (diagnostics, tests).</summary>
    internal static long FileRecordOf(string path)
    {
        using var h = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (!GetFileInformationByHandle(h, out var info)) throw new Win32Exception(Marshal.GetLastPInvokeError());
        return (((long)info.IndexHigh << 32) | info.IndexLow) & (long)MftParser.RecordMask;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct ByHandleInfo
    {
        public uint Attributes;
        public long Created, Accessed, Written;   // FILETIMEs: 4-byte aligned, hence Pack = 4
        public uint VolumeSerial, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandle(SafeFileHandle h, out ByHandleInfo info);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeviceIoControl(SafeFileHandle h, uint code, nint inBuf, int inLen, [Out] byte[] outBuf, int outLen, out int returned, nint overlapped);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool ReadFile(SafeFileHandle h, byte* buffer, uint toRead, out uint read, NativeOverlapped* overlapped);
}
