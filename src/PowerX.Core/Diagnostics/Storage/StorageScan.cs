using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Enumeration;
using System.Runtime.InteropServices;

namespace PowerX.Core.Diagnostics.Storage;

public sealed record StorageScanOptions
{
    /// <summary>Folders listed at the same time. Eight saturates an NVMe drive; more only adds
    /// contention, and a spinning disk does not get faster past two or three.</summary>
    public int MaxParallelism { get; init; } = Math.Clamp(Environment.ProcessorCount, 2, 8);

    /// <summary>Cluster size for the size-on-disk estimate; 0 asks the volume (4096 if it cannot).</summary>
    public int ClusterSize { get; init; }

    /// <summary><see cref="StorageScanMethod.Auto"/>: the fast MFT scan for the root of a local
    /// NTFS drive when elevated, else folder by folder. <see cref="StorageScanMethod.Mft"/> also
    /// uses it for a folder (the whole drive is read and the folder shown).
    /// <see cref="StorageScanMethod.Walk"/> never uses it. Any failure falls back to the walk.</summary>
    public StorageScanMethod Method { get; init; } = StorageScanMethod.Auto;
}

/// <summary>A progress report: how far the scan has got. Sent a few times a second, not per file.
/// A fast (MFT) scan also tells how many of the drive's file records it has read
/// (<paramref name="RecordsDone"/> of <paramref name="RecordsTotal"/>); a walk leaves them 0.
/// <paramref name="Live"/> has the top-level folders' totals so far, when the scan can tell.</summary>
public sealed record StorageScanProgress(long Files, long Folders, long Bytes, string CurrentFolder, TimeSpan Elapsed,
                                         long RecordsDone = 0, long RecordsTotal = 0, StorageLiveTotals? Live = null)
{
    /// <summary>0 to 1 when the scan knows how far it is (a fast scan), otherwise null.</summary>
    public double? Fraction => RecordsTotal > 0 ? Math.Clamp((double)RecordsDone / RecordsTotal, 0, 1) : null;
}

/// <summary>
/// The Storage explorer's scan: lists every folder under a root exactly once, in parallel, into a
/// <see cref="StorageTree"/> held in memory. Drill-down, Up, sorting and every view are then read
/// from the tree, so nothing is rescanned until the user asks.
/// <para>
/// <b>Fast.</b> Each folder is listed with one <see cref="FileSystemEnumerable{T}"/> pass (on
/// Windows, <c>NtQueryDirectoryFile</c> with a 64 KB buffer): the name, size, attributes and
/// modified time of every entry come from the directory listing itself, so no file is opened or
/// stat'ed. Entries are copied straight from the listing buffer into the tree's struct arrays;
/// nothing is allocated per file. Folders are handed out to a bounded set of workers, depth first.
/// </para>
/// <para>
/// <b>Safe.</b> Read-only. Junctions and symbolic links to folders are never followed (counted in
/// <see cref="StorageTree.SkippedLinks"/>), so nothing is measured twice or forever; a OneDrive
/// folder is a reparse point as well, and is recognised by its tag and followed. Cloud files
/// whose content is not on this PC (OneDrive "online-only": the Offline, RecallOnOpen or
/// RecallOnDataAccess attribute) are never opened, which would download them; their size is kept
/// apart as <see cref="StorageItem.OnlineOnly"/> and they count as nothing on disk.
/// </para>
/// <para>
/// <b>Size on disk</b> is estimated from the cluster size (a file takes whole clusters); for a
/// compressed or sparse file Windows is asked for the real figure (<c>GetCompressedFileSize</c>,
/// rare enough to be cheap). Very small files that NTFS keeps inside the MFT read one cluster
/// high. <b>Hard links</b> are counted once per name, as Explorer does: telling them apart needs
/// a handle per file (or the MFT), which would make the scan several times slower. That mostly
/// shows inside C:\Windows (WinSxS), where the folder total reads higher than its real cost.
/// </para>
/// </summary>
public static partial class StorageScan
{
    private const int RecallOnOpen = 0x40000, RecallOnDataAccess = 0x400000;
    private const FileAttributes CloudOffline = FileAttributes.Offline | (FileAttributes)RecallOnOpen | (FileAttributes)RecallOnDataAccess;

    /// <summary>
    /// Scan <paramref name="root"/>. Stopping (<paramref name="ct"/>) does not throw: the tree
    /// comes back with what was measured so far and <see cref="StorageTree.Complete"/> false.
    /// </summary>
    public static Task<StorageTree> RunAsync(string root, IProgress<StorageScanProgress>? progress = null,
                                             StorageScanOptions? options = null, CancellationToken ct = default)
    {
        options ??= new StorageScanOptions();
        return Task.Run(() => Run(root, progress, options, ct), CancellationToken.None);
    }

    private sealed class Shared
    {
        public required StorageTree Tree;
        public required int Cluster;
        public required CancellationToken Ct;
        public readonly Lock Gate = new();
        public readonly ConcurrentStack<(int Dir, string Path)> Work = new();
        public readonly SemaphoreSlim Available = new(0);
        public int Pending;
        public long Files, Folders, Bytes;
        public int Links;
        public volatile string Current = "";
        public volatile bool Done;
        public required CountdownEvent Exited;
    }

    private static StorageTree Run(string root, IProgress<StorageScanProgress>? progress, StorageScanOptions options, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        string full = System.IO.Path.GetFullPath(root);
        string? fallback = null;
        if (options.Method != StorageScanMethod.Walk)
        {
            fallback = MftScan.WhyNot(full, wholeDriveOnly: options.Method == StorageScanMethod.Auto, out string volume);
            if (fallback is null && Directory.Exists(full))
            {
                try
                {
                    var fast = MftScan.Run(full, volume, progress, sw, ct);
                    fast.Method = StorageScanMethod.Mft;
                    fast.ScannedAt = DateTimeOffset.Now;
                    fast.Elapsed = sw.Elapsed;
                    return fast;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    // Anything at all (a locked or odd volume, a record layout this parser does not
                    // know): the walk below still gives an answer.
                    if (ct.IsCancellationRequested) fallback = "Stopped.";
                    else fallback = "The fast scan failed: " + ex.Message;
                    sw.Restart();
                }
            }
        }
        var walked = Walk(full, progress, options, sw, ct);
        walked.FallbackReason = fallback;
        return walked;
    }

    private static StorageTree Walk(string full, IProgress<StorageScanProgress>? progress, StorageScanOptions options, Stopwatch sw, CancellationToken ct)
    {
        var tree = new StorageTree(full) { ScannedAt = DateTimeOffset.Now };
        int cluster = options.ClusterSize > 0 ? options.ClusterSize : ClusterSizeOf(full);
        tree.ClusterSize = cluster;
        int workers = Math.Clamp(options.MaxParallelism, 1, 64);
        using var exited = new CountdownEvent(workers);
        var s = new Shared { Tree = tree, Cluster = cluster, Ct = ct, Pending = 1, Exited = exited };
        if (!Directory.Exists(full))
        {
            tree.Commit(StorageTree.Root, [], [], [], denied: true);
            tree.Elapsed = sw.Elapsed;
            return tree;
        }
        s.Work.Push((StorageTree.Root, full));
        s.Available.Release();

        var threads = new Thread[workers];
        for (int i = 0; i < workers; i++)
        {
            threads[i] = new Thread(() => Worker(s)) { IsBackground = true, Name = "PowerX storage scan", Priority = ThreadPriority.BelowNormal };
            threads[i].Start();
        }

        // Progress on a timer, from here, so workers never wait on whoever listens.
        bool finished;
        do
        {
            finished = exited.Wait(200, CancellationToken.None);
            if (progress is null) continue;
            StorageLiveTotals? live;
            lock (s.Gate) live = tree.SnapshotLive();
            progress.Report(new StorageScanProgress(Interlocked.Read(ref s.Files), Interlocked.Read(ref s.Folders),
                Interlocked.Read(ref s.Bytes), s.Current, sw.Elapsed, Live: live));
        } while (!finished);

        tree.SkippedLinks = s.Links;
        tree.Complete = !ct.IsCancellationRequested;
        tree.Aggregate();
        tree.Elapsed = sw.Elapsed;
        s.Available.Dispose();
        return tree;
    }

    private static void Worker(Shared s)
    {
        try { WorkLoop(s); }
        finally { s.Exited.Signal(); }
    }

    private static void WorkLoop(Shared s)
    {
        var w = new WorkerState(s);
        while (true)
        {
            try { s.Available.Wait(s.Ct); }
            catch (OperationCanceledException) { return; }
            if (s.Done || s.Ct.IsCancellationRequested) return;
            if (!s.Work.TryPop(out var item)) continue;
            try { w.List(item.Dir, item.Path); }
            catch (OperationCanceledException) { }
            catch (Exception)
            {
                // Anything unexpected from one folder (a name the tree cannot store, an odd
                // file-system error) must still count the folder as done below: a worker that
                // died here would leave Pending above zero and the scan waiting forever.
            }
            if (Interlocked.Decrement(ref s.Pending) == 0)
            {
                s.Done = true;
                s.Available.Release(64);   // wake everyone to see Done
                return;
            }
        }
    }

    private sealed class WorkerState(Shared s)
    {
        private static readonly EnumerationOptions Listing = new()
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible = false,      // so a denied folder is noticed and marked
            AttributesToSkip = 0,            // links are judged in Collect
            ReturnSpecialDirectories = false,
            BufferSize = 64 * 1024,
        };

        private readonly List<StorageTree.RawFile> _files = new(256);
        private char[] _names = new char[8192];   // this folder's file names, back to back
        private int _namesUsed;
        private readonly List<(string Name, int LastWrite)> _dirs = new(64);
        private readonly bool _windows = OperatingSystem.IsWindows();
        private string _path = "";
        private int _tick;
        private long _bytes;

        public void List(int dir, string path)
        {
            _files.Clear();
            _dirs.Clear();
            _namesUsed = 0;
            _path = path;
            _bytes = 0;
            bool denied = false;
            s.Current = path;
            try
            {
                // Literally: a folder named "backup." (Git and WSL make them) would otherwise be read
                // as its neighbour "backup", counting that one twice and the real one not at all.
                var e = new FileSystemEnumerable<byte>(_windows ? CleanupScanner.VerbatimPath(path) : path, static (ref FileSystemEntry _) => 0, Listing)
                {
                    ShouldIncludePredicate = Collect,
                };
                using var en = e.GetEnumerator();
                while (en.MoveNext()) { }   // Collect returns false for everything, so this is one call
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
            {
                denied = true;   // keep whatever was listed before the error
            }
            catch (Exception)
            {
                denied = true;   // unexpected, but what was listed still counts and the gap is shown
            }

            int[] ids;
            lock (s.Gate) ids = s.Tree.Commit(dir, _dirs, _files, _names.AsSpan(0, _namesUsed), denied);
            Interlocked.Add(ref s.Files, _files.Count);
            Interlocked.Add(ref s.Folders, 1);
            Interlocked.Add(ref s.Bytes, _bytes);
            s.Ct.ThrowIfCancellationRequested();
            if (ids.Length == 0) return;
            Interlocked.Add(ref s.Pending, ids.Length);
            // Pushed in reverse so the first sub-folder is listed next: depth first keeps the stack
            // short and the disk reads close together.
            for (int i = ids.Length - 1; i >= 0; i--)
                s.Work.Push((ids[i], System.IO.Path.Join(path, _dirs[i].Name)));
            s.Available.Release(ids.Length);
        }

        private bool Collect(ref FileSystemEntry e)
        {
            if ((++_tick & 0xFFF) == 0) s.Ct.ThrowIfCancellationRequested();
            var attrs = e.Attributes;
            bool link = (attrs & FileAttributes.ReparsePoint) != 0;
            if (e.IsDirectory)
            {
                // A OneDrive folder is a reparse point too (a cloud tag), and is followed; a junction
                // or a symbolic link is not. Telling them apart takes the tag, which the listing
                // does not carry, so it is asked for these few folders only.
                if (link && !(_windows && IsCloudFolder(System.IO.Path.Join(_path, e.FileName))))
                {
                    Interlocked.Increment(ref s.Links);
                    return false;
                }
                _dirs.Add((e.FileName.ToString(), Modified(ref e)));
                return false;
            }
            // On Windows a file with a reparse point is usually a cloud file (OneDrive) and must be
            // counted; a file symbolic link lists as 0 bytes, so counting it costs nothing. On Linux
            // and macOS it is a symbolic link, whose listed size is its target's: skip it.
            if (link && !_windows) { Interlocked.Increment(ref s.Links); return false; }
            bool cloud = (attrs & CloudOffline) != 0;
            long len = e.Length;
            long alloc = cloud ? 0 : StorageTree.RoundUp(len, s.Cluster);
            if (!cloud && _windows && (attrs & (FileAttributes.Compressed | FileAttributes.SparseFile)) != 0)
                alloc = CompressedSize(System.IO.Path.Join(_path, e.FileName), alloc);
            if (!cloud) _bytes += len;
            var name = e.FileName;
            if (_namesUsed + name.Length > _names.Length) Array.Resize(ref _names, Math.Max(_names.Length * 2, _namesUsed + name.Length));
            name.CopyTo(_names.AsSpan(_namesUsed));
            _files.Add(new StorageTree.RawFile(_namesUsed, name.Length, len, alloc, Modified(ref e), cloud));
            _namesUsed += name.Length;
            return false;
        }

        /// <summary>The entry's modified time, or 0 (unknown) for a time stamp .NET cannot hold:
        /// reading one throws, and a single damaged file used to take its whole folder, sub-folders
        /// included, out of the totals without a word.</summary>
        private static int Modified(ref FileSystemEntry e)
        {
            try { return StorageTree.ToMinutes(e.LastWriteTimeUtc.UtcDateTime); }
            catch (ArgumentOutOfRangeException) { return 0; }
        }
    }

    // ---- Windows helpers ---------------------------------------------------------------------

    private static int ClusterSizeOf(string path)
    {
        if (!OperatingSystem.IsWindows()) return 4096;
        try
        {
            string? root = System.IO.Path.GetPathRoot(path);
            if (root is not null && GetDiskFreeSpaceW(root, out uint spc, out uint bps, out _, out _))
            {
                long c = (long)spc * bps;
                if (c is >= 512 and <= 2 * 1024 * 1024) return (int)c;
            }
        }
        catch { }
        return 4096;
    }

    private static long CompressedSize(string path, long fallback)
    {
        try
        {
            uint low = GetCompressedFileSizeW(CleanupScanner.VerbatimPath(path), out uint high);
            if (low == uint.MaxValue && Marshal.GetLastPInvokeError() != 0) return fallback;
            return ((long)high << 32) | low;
        }
        catch { return fallback; }
    }

    /// <summary>Whether a folder's reparse point is a cloud-files one (OneDrive and other sync
    /// providers: IO_REPARSE_TAG_CLOUD and its 16 variants). Opens the folder itself, not what it
    /// points to, and reads only its attributes, so nothing is downloaded. Through
    /// <see cref="CleanupScanner.VerbatimPath"/>: a plain path past MAX_PATH does not open on a
    /// default install, and a deep OneDrive folder then counted as a link and was left out.</summary>
    private static bool IsCloudFolder(string path)
    {
        try
        {
            using var h = CreateFileW(CleanupScanner.VerbatimPath(path), 0x80 /* FILE_READ_ATTRIBUTES */, 7 /* share all */, 0, 3 /* OPEN_EXISTING */,
                0x02000000 | 0x00200000 /* BACKUP_SEMANTICS | OPEN_REPARSE_POINT */, 0);
            if (h.IsInvalid) return false;
            if (!GetFileInformationByHandleEx(h, 9 /* FileAttributeTagInfo */, out FILE_ATTRIBUTE_TAG_INFO info, (uint)Marshal.SizeOf<FILE_ATTRIBUTE_TAG_INFO>()))
                return false;
            return (info.ReparseTag & 0xFFFF0FFF) == 0x9000001A;
        }
        catch { return false; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FILE_ATTRIBUTE_TAG_INFO
    {
        public uint FileAttributes;
        public uint ReparseTag;
    }

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string name, uint access, uint share, nint security, uint disposition, uint flags, nint template);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandleEx(Microsoft.Win32.SafeHandles.SafeFileHandle handle, int infoClass, out FILE_ATTRIBUTE_TAG_INFO info, uint size);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetDiskFreeSpaceW(string root, out uint sectorsPerCluster, out uint bytesPerSector, out uint freeClusters, out uint totalClusters);

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial uint GetCompressedFileSizeW(string path, out uint high);
}
