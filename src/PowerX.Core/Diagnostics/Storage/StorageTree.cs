using System.Runtime.InteropServices;
using System.Text;

namespace PowerX.Core.Diagnostics.Storage;

/// <summary>A folder or file in a <see cref="StorageTree"/>, made on demand for a row on screen.</summary>
/// <param name="Index">The folder's or the file's index in the tree (folders and files are numbered separately).</param>
/// <param name="Size">Logical bytes; for a folder, everything below it that is stored on this PC.</param>
/// <param name="Allocated">Size on disk (whole clusters), estimated; see <see cref="StorageScan"/>.</param>
/// <param name="OnlineOnly">Bytes of cloud files that are not on this PC (OneDrive "online-only").</param>
public sealed record StorageItem(
    bool IsDirectory,
    int Index,
    string Name,
    long Size,
    long Allocated,
    long OnlineOnly,
    long Files,
    long Folders,
    DateTime LastWriteUtc,
    FileCategory Category,
    int ParentDir,
    bool Denied = false)
{
    /// <summary>A cloud file whose content is not on this PC; it takes no local space.</summary>
    public bool IsOnlineOnly => !IsDirectory && OnlineOnly > 0;
}

public sealed record CategoryTotal(FileCategory Category, long Bytes, long Files)
{
    public string Label => FileCategories.Label(Category);
}

/// <summary>A file the duplicate finder should look at: a path and its size from the scan.</summary>
public readonly record struct DuplicateCandidate(string Path, long Size);

public enum StorageSort { Size, Name, Files, Modified }

/// <summary>One folder directly under the scan's root, as far as the scan has got.</summary>
public sealed record StorageLiveFolder(string Name, long Bytes, long Files);

/// <summary>
/// A snapshot of a scan still running: the folders directly under the root with what has been
/// measured below each so far (largest first, at most <see cref="StorageTree.LiveFolderLimit"/>),
/// and the files sitting in the root itself. The figures only ever go up until the scan ends.
/// </summary>
public sealed record StorageLiveTotals(IReadOnlyList<StorageLiveFolder> Folders, int FolderTotal, long RootFileBytes, long RootFiles);

/// <summary>
/// One scan of a folder, held in memory so that drilling down, going back up, re-sorting and every
/// view (largest files, file types, old files) are answered without touching the disk again.
/// <para>
/// Compact by design: a folder is a 72-byte struct, a file a 32-byte struct, and names are stored
/// once as UTF-8 in pooled 1 MB blocks. Nothing is an object until a row is asked for. That is
/// about 64 MB of records plus roughly 25 bytes of name per file: some 115 MB for two million
/// files, where an object and a string per file would take three times that.
/// </para>
/// Reads are safe from any thread once the scan has finished; <see cref="MarkRemoved"/> is meant
/// for the UI thread (after a Send to Recycle Bin) and is not synchronised with readers elsewhere.
/// </summary>
public sealed class StorageTree
{
    internal const byte FlagDenied = 1, FlagRemoved = 2, FlagOnlineOnly = 4, FlagSystem = 8;

    internal readonly ChunkedList<DirRec> Dirs = new();
    internal readonly ChunkedList<FileRec> FileRecs = new();
    internal readonly NamePool Names = new();

    internal StorageTree(string rootPath)
    {
        RootPath = rootPath;
        _separator = rootPath.Contains('\\') ? '\\' : System.IO.Path.DirectorySeparatorChar;
        int name = Names.Add(rootPath, out ushort len);
        Dirs.Add(new DirRec { Parent = -1, Name = name, NameLen = len, FirstChild = -1, FirstFile = -1 });
    }

    public string RootPath { get; }

    /// <summary>The root folder's index; always 0.</summary>
    public const int Root = 0;

    /// <summary>False when the scan was stopped: the figures are what was measured until then.</summary>
    public bool Complete { get; internal set; } = true;
    public DateTimeOffset ScannedAt { get; internal set; } = DateTimeOffset.Now;
    public TimeSpan Elapsed { get; internal set; }

    /// <summary>Folders that could not be listed (access denied, or gone mid-scan).</summary>
    public int DeniedFolders { get; internal set; }

    /// <summary>Junctions and symbolic links to folders that were seen and not followed.</summary>
    public int SkippedLinks { get; internal set; }

    public int FolderCount => Dirs.Count;
    public int FileCount => FileRecs.Count;

    /// <summary>The cluster size used for the size-on-disk estimate.</summary>
    public int ClusterSize { get; internal set; } = 4096;

    /// <summary>How the scan was made: folder by folder (<see cref="StorageScanMethod.Walk"/>) or
    /// from the drive's NTFS master file table (<see cref="StorageScanMethod.Mft"/>, the fast scan).</summary>
    public StorageScanMethod Method { get; internal set; } = StorageScanMethod.Walk;

    /// <summary>Why the fast (MFT) scan was not used, when it was not; null when it was, or when
    /// the folder-by-folder scan was asked for.</summary>
    public string? FallbackReason { get; internal set; }

    /// <summary>The pseudo-folder holding the NTFS system files ($MFT, $LogFile, the change
    /// journal, folder indexes) in a fast scan of a whole drive, or -1. It is not a real folder:
    /// it cannot be opened or removed.</summary>
    public int MetadataFolder { get; internal set; } = -1;

    /// <summary>The name the fast scan gives its NTFS metadata pseudo-folder.</summary>
    public const string MetadataFolderName = MftIndex.MetadataFolderName;

    /// <summary>Approximate managed memory the tree holds, for the record.</summary>
    public long ApproximateBytes =>
        (long)Dirs.Capacity * Marshal.SizeOf<DirRec>() + (long)FileRecs.Capacity * Marshal.SizeOf<FileRec>() + Names.CapacityBytes;

    // ---- folders --------------------------------------------------------------------------

    public StorageItem Folder(int dir)
    {
        ref readonly DirRec d = ref Dirs[dir];
        return new StorageItem(true, dir, dir == Root ? RootPath : Names.Get(d.Name, d.NameLen), d.Size, d.Allocated,
            d.OnlineOnly, d.Files, d.Folders, FromMinutes(d.LastWrite), FileCategory.Other, d.Parent,
            (d.Flags & FlagDenied) != 0);
    }

    public StorageItem File(int file)
    {
        ref readonly FileRec f = ref FileRecs[file];
        return new StorageItem(false, file, Names.Get(f.Name, f.NameLen), f.Size, f.Allocated,
            (f.Flags & FlagOnlineOnly) != 0 ? f.Size : 0, 1, 0, FromMinutes(f.LastWrite), (FileCategory)f.Category, f.Dir);
    }

    /// <summary>The folder's parent, or -1 for the root.</summary>
    public int Parent(int dir) => Dirs[dir].Parent;

    public bool IsRemoved(int dir) => (Dirs[dir].Flags & FlagRemoved) != 0;

    /// <summary>Full path of a folder.</summary>
    public string PathOf(int dir)
    {
        if (dir == Root) return RootPath;
        var parts = new List<string>();
        for (int d = dir; d > Root; d = Dirs[d].Parent) parts.Add(Names.Get(Dirs[d].Name, Dirs[d].NameLen));
        var sb = new StringBuilder(RootPath);
        for (int i = parts.Count - 1; i >= 0; i--) AppendPart(sb, parts[i]);
        return sb.ToString();
    }

    public string PathOfFile(int file)
    {
        ref readonly FileRec f = ref FileRecs[file];
        var sb = new StringBuilder(PathOf(f.Dir));
        AppendPart(sb, Names.Get(f.Name, f.NameLen));
        return sb.ToString();
    }

    /// <summary>Paths use the root's own separator, so a tree built for "C:" (demo data) reads
    /// the same on any OS.</summary>
    private void AppendPart(StringBuilder sb, string part)
    {
        if (sb.Length > 0 && sb[^1] is not ('\\' or '/')) sb.Append(_separator);
        sb.Append(part);
    }

    private readonly char _separator;

    public string PathOf(StorageItem item) => item.IsDirectory ? PathOf(item.Index) : PathOfFile(item.Index);

    /// <summary>The chain from the root down to <paramref name="dir"/>, root first.</summary>
    public IReadOnlyList<int> Ancestry(int dir)
    {
        var chain = new List<int>();
        for (int d = dir; d >= 0; d = Dirs[d].Parent) chain.Add(d);
        chain.Reverse();
        return chain;
    }

    /// <summary>The folder at <paramref name="path"/> inside this scan, or null when it is outside
    /// it or was not seen (a later folder, a denied one).</summary>
    public int? FindFolder(string path)
    {
        string root = RootPath.TrimEnd('\\', '/'), want = path.TrimEnd('\\', '/');
        if (want.Equals(root, StringComparison.OrdinalIgnoreCase)) return Root;
        if (want.Length <= root.Length || !want.StartsWith(root, StringComparison.OrdinalIgnoreCase)
            || want[root.Length] is not ('\\' or '/')) return null;
        string rest = want[(root.Length + 1)..];
        int cur = Root;
        foreach (var part in rest.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries))
        {
            ref readonly DirRec d = ref Dirs[cur];
            int next = -1;
            for (int i = 0; i < d.ChildCount; i++)
            {
                int c = d.FirstChild + i;
                if ((Dirs[c].Flags & FlagRemoved) == 0
                    && Names.Get(Dirs[c].Name, Dirs[c].NameLen).Equals(part, StringComparison.OrdinalIgnoreCase)) { next = c; break; }
            }
            if (next < 0) return null;
            cur = next;
        }
        return cur;
    }

    /// <summary>The folder or file at <paramref name="path"/> in this scan, or null.</summary>
    public StorageItem? Find(string path)
    {
        if (FindFolder(path) is { } dir) return Folder(dir);
        string trimmed = path.TrimEnd('\\', '/');
        int cut = trimmed.LastIndexOfAny(['\\', '/']);
        if (cut < 0 || FindFolder(cut == 0 ? trimmed[..1] : trimmed[..cut]) is not { } parent) return null;
        string name = trimmed[(cut + 1)..];
        ref readonly DirRec d = ref Dirs[parent];
        for (int i = 0; i < d.FileCount; i++)
        {
            ref readonly FileRec f = ref FileRecs[d.FirstFile + i];
            if ((f.Flags & FlagRemoved) == 0 && Names.Get(f.Name, f.NameLen).Equals(name, StringComparison.OrdinalIgnoreCase))
                return File(d.FirstFile + i);
        }
        return null;
    }

    // ---- queries --------------------------------------------------------------------------

    /// <summary>The folders and files directly inside <paramref name="dir"/>, largest first by
    /// default. Removed items are left out.</summary>
    public IReadOnlyList<StorageItem> Children(int dir, StorageSort sort = StorageSort.Size)
    {
        ref readonly DirRec d = ref Dirs[dir];
        var list = new List<StorageItem>(d.ChildCount + d.FileCount);
        for (int i = 0; i < d.ChildCount; i++)
            if ((Dirs[d.FirstChild + i].Flags & FlagRemoved) == 0) list.Add(Folder(d.FirstChild + i));
        for (int i = 0; i < d.FileCount; i++)
            if ((FileRecs[d.FirstFile + i].Flags & FlagRemoved) == 0) list.Add(File(d.FirstFile + i));
        Comparison<StorageItem> cmp = sort switch
        {
            StorageSort.Name => (a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name),
            StorageSort.Files => (a, b) => b.Files != a.Files ? b.Files.CompareTo(a.Files) : b.Size.CompareTo(a.Size),
            StorageSort.Modified => (a, b) => b.LastWriteUtc.CompareTo(a.LastWriteUtc),
            _ => (a, b) => b.Size != a.Size ? b.Size.CompareTo(a.Size)
                : b.OnlineOnly != a.OnlineOnly ? b.OnlineOnly.CompareTo(a.OnlineOnly)
                : StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name),
        };
        list.Sort(cmp);
        return list;
    }

    /// <summary>The <paramref name="count"/> largest files anywhere below <paramref name="dir"/>,
    /// largest first. Online-only cloud files are left out: they take no space here.</summary>
    public IReadOnlyList<StorageItem> LargestFiles(int dir, int count = 100) =>
        TopFiles(dir, count, static (in FileRec _) => true);

    /// <summary>Files below <paramref name="dir"/> not modified for <paramref name="days"/> days and
    /// at least <paramref name="minBytes"/> big, largest first.</summary>
    public IReadOnlyList<StorageItem> OldFiles(int dir, int days, long minBytes = 0, int count = 200, DateTime? nowUtc = null)
    {
        int cutoff = ToMinutes((nowUtc ?? DateTime.UtcNow).AddDays(-Math.Max(0, days)));
        return TopFiles(dir, count, (in FileRec f) => f.LastWrite > 0 && f.LastWrite <= cutoff && f.Size >= minBytes && (f.Flags & FlagSystem) == 0);
    }

    /// <summary>Total bytes and files per category below <paramref name="dir"/>, largest first.
    /// Online-only files are counted in their own figure, not here.</summary>
    public IReadOnlyList<CategoryTotal> Categories(int dir)
    {
        var bytes = new long[FileCategories.All.Count + 1];
        var files = new long[bytes.Length];
        ForEachFile(dir, (in FileRec f) =>
        {
            if ((f.Flags & FlagOnlineOnly) != 0) return;
            bytes[f.Category] += f.Size;
            files[f.Category]++;
        });
        var list = new List<CategoryTotal>();
        for (int i = 0; i < bytes.Length; i++)
            if (files[i] > 0) list.Add(new CategoryTotal((FileCategory)i, bytes[i], files[i]));
        list.Sort((a, b) => b.Bytes.CompareTo(a.Bytes));
        return list;
    }

    /// <summary>The largest files of one category below <paramref name="dir"/>.</summary>
    public IReadOnlyList<StorageItem> LargestOfCategory(int dir, FileCategory category, int count = 100) =>
        TopFiles(dir, count, (in FileRec f) => f.Category == (byte)category);

    /// <summary>
    /// The folders and files directly inside <paramref name="dir"/>, counting only files of one
    /// category: a folder's size, size on disk and file count are those of its files of that type
    /// anywhere below it. Folders without any, and files of other types, are left out; online-only
    /// files too (they take no space here). Largest first. Walks the subtree once.
    /// </summary>
    public IReadOnlyList<StorageItem> ChildrenOfCategory(int dir, FileCategory category)
    {
        byte cat = (byte)category;
        int firstChild = Dirs[dir].FirstChild, childCount = Dirs[dir].ChildCount;
        int firstFile = Dirs[dir].FirstFile, fileCount = Dirs[dir].FileCount;
        var list = new List<StorageItem>();
        for (int i = 0; i < childCount; i++)
        {
            int c = firstChild + i;
            if ((Dirs[c].Flags & FlagRemoved) != 0) continue;
            long size = 0, alloc = 0, files = 0;
            ForEachFile(c, (in FileRec f) =>
            {
                if (f.Category != cat || (f.Flags & FlagOnlineOnly) != 0) return;
                size += f.Size; alloc += f.Allocated; files++;
            });
            if (files > 0) list.Add(Folder(c) with { Size = size, Allocated = alloc, Files = files, OnlineOnly = 0 });
        }
        for (int i = 0; i < fileCount; i++)
        {
            ref readonly FileRec f = ref FileRecs[firstFile + i];
            if ((f.Flags & (FlagRemoved | FlagOnlineOnly)) == 0 && f.Category == cat) list.Add(File(firstFile + i));
        }
        list.Sort((a, b) => b.Size != a.Size ? b.Size.CompareTo(a.Size) : StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
        return list;
    }

    /// <summary>
    /// The <paramref name="count"/> largest files below <paramref name="dir"/> that pass every filter
    /// given: of <paramref name="category"/>, at least <paramref name="minBytes"/>, and with
    /// <paramref name="nameContains"/> in their name (case ignored). Online-only files are left out.
    /// The name is only decoded for files that pass the cheaper filters.
    /// </summary>
    public IReadOnlyList<StorageItem> FindFiles(int dir, int count = 100, FileCategory? category = null, long minBytes = 0,
                                                string? nameContains = null)
    {
        int cat = category is { } c ? (byte)c : -1;
        string? needle = string.IsNullOrWhiteSpace(nameContains) ? null : nameContains.Trim();
        return TopFiles(dir, count, (in FileRec f) =>
            (cat < 0 || f.Category == cat) && f.Size >= minBytes
            && (needle is null || Names.Get(f.Name, f.NameLen).Contains(needle, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>Files below <paramref name="dir"/> that are at least <paramref name="minBytes"/> and
    /// share their size with another such file: the input of <see cref="DuplicateFinder"/>.
    /// Online-only files are never offered (reading one would download it).</summary>
    public IReadOnlyList<DuplicateCandidate> DuplicateCandidates(int dir, long minBytes = DuplicateFinder.DefaultMinBytes)
    {
        var bySize = new Dictionary<long, List<int>>();
        ForEachFileIndex(dir, (int i, in FileRec f) =>
        {
            if (f.Size < minBytes || (f.Flags & (FlagOnlineOnly | FlagSystem)) != 0) return;
            if (!bySize.TryGetValue(f.Size, out var l)) bySize[f.Size] = l = [];
            l.Add(i);
        });
        var result = new List<DuplicateCandidate>();
        foreach (var (size, idx) in bySize)
            if (idx.Count > 1)
                foreach (int i in idx) result.Add(new DuplicateCandidate(PathOfFile(i), size));
        return result;
    }

    // ---- changes --------------------------------------------------------------------------

    /// <summary>Take a folder or file out of the tree after it was sent to the Recycle Bin, so the
    /// figures above it go down without a rescan.</summary>
    public void MarkRemoved(StorageItem item)
    {
        // Inside a folder that is already out: its figures left the totals with the folder, and
        // taking them off once more would make every folder above read too low.
        for (int p = item.IsDirectory ? item.Index : FileRecs[item.Index].Dir; p >= 0; p = Dirs[p].Parent)
            if ((Dirs[p].Flags & FlagRemoved) != 0) return;

        long size, alloc, online, files, folders;
        int parent;
        if (item.IsDirectory)
        {
            if (item.Index == Root) return;
            ref DirRec d = ref Dirs[item.Index];
            d.Flags |= FlagRemoved;
            (size, alloc, online, files, folders, parent) = (d.Size, d.Allocated, d.OnlineOnly, d.Files, d.Folders + 1, d.Parent);
        }
        else
        {
            ref FileRec f = ref FileRecs[item.Index];
            if ((f.Flags & FlagRemoved) != 0) return;
            f.Flags |= FlagRemoved;
            bool cloud = (f.Flags & FlagOnlineOnly) != 0;
            (size, alloc, online, files, folders, parent) = (cloud ? 0 : f.Size, f.Allocated, cloud ? f.Size : 0, 1, 0, f.Dir);
        }
        for (int p = parent; p >= 0; p = Dirs[p].Parent)
        {
            ref DirRec d = ref Dirs[p];
            d.Size -= size; d.Allocated -= alloc; d.OnlineOnly -= online; d.Files -= files; d.Folders -= folders;
        }
    }

    // ---- internals ------------------------------------------------------------------------

    /// <summary>Mark every file below <paramref name="dir"/> as the file system's own (NTFS
    /// metadata): never offered as old or duplicate, since they cannot be opened or removed.</summary>
    internal void MarkSystem(int dir) => ForEachFileIndex(dir, (int i, in FileRec _) => FileRecs[i].Flags |= FlagSystem);

    internal delegate bool FilePredicate(in FileRec f);
    internal delegate void FileVisitor(in FileRec f);
    internal delegate void FileIndexVisitor(int index, in FileRec f);

    private List<StorageItem> TopFiles(int dir, int count, FilePredicate keep)
    {
        count = Math.Max(1, count);
        var heap = new PriorityQueue<int, long>(count + 1);
        ForEachFileIndex(dir, (int i, in FileRec f) =>
        {
            if ((f.Flags & FlagOnlineOnly) != 0 || !keep(in f)) return;
            if (heap.Count < count) heap.Enqueue(i, f.Size);
            else if (heap.TryPeek(out _, out long min) && f.Size > min) heap.EnqueueDequeue(i, f.Size);
        });
        var list = new List<StorageItem>(heap.Count);
        while (heap.TryDequeue(out int i, out _)) list.Add(File(i));
        list.Reverse();
        return list;
    }

    internal void ForEachFile(int dir, FileVisitor visit) => ForEachFileIndex(dir, (int _, in FileRec f) => visit(in f));

    /// <summary>Every file below <paramref name="dir"/> (not removed), depth first. Each folder's
    /// files are contiguous, so this touches only the subtree, never the whole scan.</summary>
    internal void ForEachFileIndex(int dir, FileIndexVisitor visit)
    {
        var stack = new Stack<int>();
        stack.Push(dir);
        while (stack.Count > 0)
        {
            int d = stack.Pop();
            ref readonly DirRec rec = ref Dirs[d];
            if ((rec.Flags & FlagRemoved) != 0) continue;
            for (int i = 0; i < rec.FileCount; i++)
            {
                int fi = rec.FirstFile + i;
                ref readonly FileRec f = ref FileRecs[fi];
                if ((f.Flags & FlagRemoved) == 0) visit(fi, in f);
            }
            for (int i = 0; i < rec.ChildCount; i++) stack.Push(rec.FirstChild + i);
        }
    }

    private static readonly long Epoch = new DateTime(1601, 1, 1, 0, 0, 0, DateTimeKind.Utc).Ticks;

    /// <summary>Minutes since 1601 (the FILETIME epoch): fits an int until the year 5684.</summary>
    internal static int ToMinutes(DateTime utc)
    {
        long m = (utc.ToUniversalTime().Ticks - Epoch) / TimeSpan.TicksPerMinute;
        return (int)Math.Clamp(m, 0, int.MaxValue);
    }

    internal static DateTime FromMinutes(int minutes) =>
        minutes <= 0 ? DateTime.MinValue : new DateTime(Epoch + minutes * TimeSpan.TicksPerMinute, DateTimeKind.Utc);

    /// <summary>After the scan: add each folder's totals into its parent. A child is always added
    /// after its parent, so one pass from the end does the whole tree.</summary>
    internal void Aggregate()
    {
        for (int i = Dirs.Count - 1; i > 0; i--)
        {
            ref DirRec d = ref Dirs[i];
            ref DirRec p = ref Dirs[d.Parent];
            p.Size += d.Size; p.Allocated += d.Allocated; p.OnlineOnly += d.OnlineOnly;
            p.Files += d.Files; p.Folders += d.Folders + 1;
        }
    }

    // ---- live totals while scanning -----------------------------------------------------------

    /// <summary>The most folders a <see cref="StorageLiveTotals"/> lists.</summary>
    public const int LiveFolderLimit = 40;

    private string[]? _liveNames;
    private long[]? _liveBytes, _liveFiles;
    private long _liveRootBytes, _liveRootFiles;

    /// <summary>Count one committed folder's files towards the top-level folder it is under, so a
    /// running scan can show its top-level totals filling in without aggregating the tree.
    /// Called from <see cref="Commit"/>, under the scan's lock; costs one walk up the parents per
    /// folder, nothing per file.</summary>
    private void AddLive(int dir, IReadOnlyList<(string Name, int LastWrite)> folders, long bytes, long files)
    {
        if (dir == Root)
        {
            if (_liveNames is null)
            {
                _liveNames = new string[folders.Count];
                for (int i = 0; i < folders.Count; i++) _liveNames[i] = folders[i].Name;
                _liveBytes = new long[folders.Count];
                _liveFiles = new long[folders.Count];
            }
            _liveRootBytes += bytes;
            _liveRootFiles += files;
            return;
        }
        if (_liveBytes is null || _liveFiles is null) return;
        int top = dir;
        while (top > Root && Dirs[top].Parent != Root) top = Dirs[top].Parent;
        int slot = top - Dirs[Root].FirstChild;
        if ((uint)slot >= (uint)_liveBytes.Length) return;
        _liveBytes[slot] += bytes;
        _liveFiles[slot] += files;
    }

    /// <summary>What has been measured so far under each top-level folder. Only for the scanner,
    /// under the same lock as <see cref="Commit"/>; null until the root has been listed.</summary>
    internal StorageLiveTotals? SnapshotLive()
    {
        if (_liveNames is null || _liveBytes is null || _liveFiles is null) return null;
        int n = _liveNames.Length;
        var order = new int[n];
        for (int i = 0; i < n; i++) order[i] = i;
        var bytes = _liveBytes;
        Array.Sort(order, (a, b) => bytes[b].CompareTo(bytes[a]));
        var list = new List<StorageLiveFolder>(Math.Min(n, LiveFolderLimit));
        for (int i = 0; i < n && list.Count < LiveFolderLimit; i++)
            list.Add(new StorageLiveFolder(_liveNames[order[i]], bytes[order[i]], _liveFiles[order[i]]));
        return new StorageLiveTotals(list, n, _liveRootBytes, _liveRootFiles);
    }

    // ---- building (the scanner, demo data and tests) ---------------------------------------

    /// <summary>Build a tree by hand: demo data and tests. The scanner uses the same calls.</summary>
    public sealed class Builder
    {
        private readonly StorageTree _t;
        private readonly HashSet<int> _filled = [];

        public Builder(string rootPath) => _t = new StorageTree(rootPath);

        /// <summary>Set the content of <paramref name="dir"/> in one go (each folder exactly once):
        /// returns the new sub-folders' indices in the order given.</summary>
        public int[] SetContent(int dir, IReadOnlyList<(string Name, DateTime LastWriteUtc)> folders,
                                IReadOnlyList<(string Name, long Size, DateTime LastWriteUtc)> files)
        {
            if (!_filled.Add(dir)) throw new InvalidOperationException("A folder's content is set once.");
            var names = new System.Text.StringBuilder();
            var fs = new List<RawFile>(files.Count);
            foreach (var f in files)
            {
                fs.Add(new RawFile(names.Length, f.Name.Length, f.Size, RoundUp(f.Size, _t.ClusterSize), ToMinutes(f.LastWriteUtc), false));
                names.Append(f.Name);
            }
            var ds = folders.Select(f => (f.Name, ToMinutes(f.LastWriteUtc))).ToList();
            return _t.Commit(dir, ds, fs, names.ToString(), denied: false);
        }

        public StorageTree Build()
        {
            _t.Aggregate();
            return _t;
        }
    }

    /// <summary>One listed file; its name is <c>names[NameStart..+NameLength]</c> of the buffer given to <see cref="Commit"/>.</summary>
    internal readonly record struct RawFile(int NameStart, int NameLength, long Size, long Allocated, int LastWrite, bool OnlineOnly);

    internal static long RoundUp(long size, int cluster) => size <= 0 ? 0 : (size + cluster - 1) / cluster * cluster;

    /// <summary>Store one folder's listing: its files (contiguous) and its sub-folders (contiguous).
    /// The caller holds the scan's lock.</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
    internal int[] Commit(int dir, IReadOnlyList<(string Name, int LastWrite)> folders, IReadOnlyList<RawFile> files,
                          ReadOnlySpan<char> names, bool denied)
    {
        ref DirRec d = ref Dirs[dir];
        if (denied) { d.Flags |= FlagDenied; DeniedFolders++; }
        d.FirstFile = FileRecs.Count;
        d.FileCount = files.Count;
        long liveBytes = 0;
        foreach (var f in files)
        {
            var fileName = names.Slice(f.NameStart, f.NameLength);
            var name = Names.Add(fileName, out ushort len);
            FileRecs.Add(new FileRec
            {
                Size = f.Size, Allocated = f.OnlineOnly ? 0 : f.Allocated, Dir = dir, Name = name, NameLen = len,
                Category = (byte)FileCategories.Of(fileName), Flags = f.OnlineOnly ? FlagOnlineOnly : (byte)0, LastWrite = f.LastWrite,
            });
            if (f.OnlineOnly) d.OnlineOnly += f.Size;
            else { d.Size += f.Size; d.Allocated += f.Allocated; liveBytes += f.Size; }
            d.Files++;
        }
        AddLive(dir, folders, liveBytes, files.Count);
        d.FirstChild = Dirs.Count;
        d.ChildCount = folders.Count;
        var ids = new int[folders.Count];
        for (int i = 0; i < folders.Count; i++)
        {
            var name = Names.Add(folders[i].Name, out ushort len);
            ids[i] = Dirs.Add(new DirRec { Parent = dir, Name = name, NameLen = len, LastWrite = folders[i].LastWrite, FirstChild = -1, FirstFile = -1 });
        }
        return ids;
    }
}

[StructLayout(LayoutKind.Sequential)]
internal struct DirRec
{
    public long Size, Allocated, OnlineOnly, Files, Folders;
    public int Parent, Name, FirstChild, ChildCount, FirstFile, FileCount, LastWrite;
    public ushort NameLen;
    public byte Flags;
}

[StructLayout(LayoutKind.Sequential)]
internal struct FileRec
{
    public long Size, Allocated;
    public int Dir, Name, LastWrite;
    public ushort NameLen;
    public byte Category, Flags;
}

/// <summary>A growable list of structs in fixed 64K-element blocks: no large copy when it grows
/// and a ref to an element stays valid.</summary>
internal sealed class ChunkedList<T> where T : struct
{
    private const int Shift = 16, Mask = (1 << Shift) - 1;
    private readonly List<T[]> _chunks = [];
    public int Count { get; private set; }
    public int Capacity => _chunks.Count << Shift;

    public ref T this[int index]
    {
        get
        {
            if ((uint)index >= (uint)Count) throw new ArgumentOutOfRangeException(nameof(index));
            return ref _chunks[index >> Shift][index & Mask];
        }
    }

    public int Add(in T item)
    {
        int i = Count;
        if ((i & Mask) == 0 && (i >> Shift) == _chunks.Count) _chunks.Add(new T[1 << Shift]);
        _chunks[i >> Shift][i & Mask] = item;
        Count = i + 1;
        return i;
    }
}

/// <summary>Names as UTF-8 in 1 MB blocks. A name's id is its block and offset; its byte length is
/// stored by the caller.</summary>
internal sealed class NamePool
{
    private const int Shift = 20, BlockSize = 1 << Shift;
    private readonly List<byte[]> _blocks = [];
    private int _used = BlockSize;   // forces the first block

    public long CapacityBytes => (long)_blocks.Count * BlockSize;

    public int Add(string name) => Add(name, out _);

    public int Add(ReadOnlySpan<char> name, out ushort length)
    {
        int max = Encoding.UTF8.GetMaxByteCount(name.Length);
        if (max > ushort.MaxValue) { name = name[..(ushort.MaxValue / 3)]; max = Encoding.UTF8.GetMaxByteCount(name.Length); }
        if (_used + max > BlockSize)
        {
            if (max > BlockSize) throw new ArgumentException("Name too long.");
            _blocks.Add(new byte[BlockSize]);
            _used = 0;
        }
        int block = _blocks.Count - 1;
        int n = Encoding.UTF8.GetBytes(name, _blocks[block].AsSpan(_used));
        int id = (block << Shift) | _used;
        _used += n;
        length = (ushort)n;
        return id;
    }

    public string Get(int id, ushort length) =>
        Encoding.UTF8.GetString(_blocks[id >> Shift], id & (BlockSize - 1), length);

    /// <summary>Decode a name into <paramref name="dest"/> (at least <paramref name="length"/>
    /// chars long); returns the chars written.</summary>
    public int CopyChars(int id, ushort length, Span<char> dest) =>
        Encoding.UTF8.GetChars(_blocks[id >> Shift].AsSpan(id & (BlockSize - 1), length), dest);
}
