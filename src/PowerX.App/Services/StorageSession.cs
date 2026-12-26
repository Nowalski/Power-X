using PowerX.Core.Diagnostics.Storage;

namespace PowerX.App.Services;

/// <summary>Which list the Storage explorer shows for the current folder.</summary>
internal enum StorageView { Folders, LargestFiles, FileTypes, OldFiles, Duplicates }

/// <summary>
/// The Storage explorer's scan and duplicate search, owned by the app rather than by the page
/// (see "Work survives navigation" in DECISIONS.md). A scan of a whole drive takes a while; it
/// keeps going when another page is opened, and the tree, the folder you were in and the view you
/// picked are all still there on return. Only one scan and one duplicate search at a time.
/// Everything here is used on the UI thread, and <see cref="Changed"/> is raised there.
/// </summary>
internal static class StorageSession
{
    /// <summary>Raised on the UI thread whenever anything below changes. A page that subscribes
    /// must unsubscribe when it is navigated away from, or this keeps it alive.</summary>
    public static event EventHandler? Changed;

    /// <summary>Progress (and the live top-level totals with it) redraws the page at most this
    /// often: four times a second reads as live without rebuilding rows for nothing.</summary>
    private static readonly TimeSpan ProgressInterval = TimeSpan.FromMilliseconds(250);

    // ---- scan ------------------------------------------------------------------------------

    public static bool Scanning { get; private set; }
    public static string ScanningPath { get; private set; } = "";
    public static DateTimeOffset ScanStartedAt { get; private set; }
    public static StorageScanProgress? Progress { get; private set; }

    /// <summary>The last finished (or stopped) scan.</summary>
    public static StorageTree? Tree { get; private set; }

    /// <summary>A scan failed outright (not stopped, not partly denied): what went wrong.</summary>
    public static string? Error { get; private set; }

    /// <summary>The folder the failed scan was of, for "Try again".</summary>
    public static string? ErrorPath { get; private set; }

    // ---- what the page shows (kept here so it survives navigation) ---------------------------

    public static int CurrentDir { get; set; } = StorageTree.Root;

    private static StorageView _view = Enum.TryParse<StorageView>(AppSettings.Current.StorageView, out var v) ? v : StorageView.Folders;

    /// <summary>The view picked; remembered across launches.</summary>
    public static StorageView View
    {
        get => _view;
        set
        {
            if (_view == value) return;
            _view = value;
            AppSettings.Current.StorageView = value.ToString();
            AppSettings.Current.Save();
        }
    }

    public static int OldDays { get; set; } = 365;
    public static bool ShowMap { get; set; } = true;

    /// <summary>Folders and Largest files: only files of this type (a folder counts its files of
    /// that type below it).</summary>
    public static FileCategory? TypeFilter { get; set; }

    /// <summary>Folders and Largest files: only items at least this big; 0 for any size.</summary>
    public static long MinBytes { get; set; }

    /// <summary>Folders and Largest files: only names containing this (case ignored). Cleared
    /// when another folder is opened, as it is a search of the folder on screen.</summary>
    public static string NameFilter { get; set; } = "";

    /// <summary>The drive or folder last scanned (or picked), remembered across launches.</summary>
    public static string LastRoot => AppSettings.Current.StorageRoot;

    private static CancellationTokenSource? _scanCts;
    private static int _scanRequest;
    private static DateTimeOffset _lastProgressRaise;

    /// <summary>Scan <paramref name="path"/>, replacing the last tree when it finishes. A scan
    /// already running is stopped first. Two requests in quick succession (a drive picked while
    /// the box's text is also submitted) start one scan, of the later path: each request waits
    /// for the running scan to stop and only the newest goes ahead.</summary>
    public static async void Scan(string path)
    {
        int request = ++_scanRequest;
        if (Scanning)
        {
            _scanCts?.Cancel();
            while (Scanning) await Task.Delay(30);
            if (request != _scanRequest) return;   // a newer request is waiting too and wins
        }
        Scanning = true;
        ScanningPath = path;
        ScanStartedAt = DateTimeOffset.Now;
        Progress = null;
        Error = null;
        ErrorPath = null;
        RecycleResult = null;
        _lastProgressRaise = default;
        if (!string.Equals(AppSettings.Current.StorageRoot, path, StringComparison.Ordinal))
        {
            AppSettings.Current.StorageRoot = path;
            AppSettings.Current.Save();
        }
        var cts = _scanCts = new CancellationTokenSource();
        Raise();
        try
        {
            StorageTree tree;
            if (DemoData.Active)
            {
                var demo = DemoData.Storage(path);
                for (int i = 1; i <= 8 && !cts.IsCancellationRequested; i++)
                {
                    await Task.Delay(250);
                    Progress = DemoData.StorageProgress(demo, i / 8.0, DateTimeOffset.Now - ScanStartedAt);
                    Raise();
                }
                tree = demo;
            }
            else
            {
                var progress = new Progress<StorageScanProgress>(p =>
                {
                    if (!Scanning || cts.IsCancellationRequested) return;
                    Progress = p;
                    var now = DateTimeOffset.Now;
                    if (now - _lastProgressRaise < ProgressInterval) return;
                    _lastProgressRaise = now;
                    Raise();
                });
                tree = await StorageScan.RunAsync(path, progress, ct: cts.Token);
            }
            // Rescanning the same root keeps you in the folder you were in, if it is still there.
            int keep = StorageTree.Root;
            if (Tree is { } old && old.RootPath.Equals(tree.RootPath, StringComparison.OrdinalIgnoreCase)
                && CurrentDir > StorageTree.Root && CurrentDir < old.FolderCount)
                keep = tree.FindFolder(old.PathOf(CurrentDir)) ?? StorageTree.Root;
            else
            {
                TypeFilter = null;
                MinBytes = 0;
            }
            Tree = tree;
            CurrentDir = keep;
            NameFilter = "";
            // Duplicates were found in the previous tree's files; they no longer match.
            _dupCts?.Cancel();
            Duplicates = null;
            DuplicateError = null;
            DuplicatesDir = -1;
        }
        catch (Exception ex)
        {
            App.Log("Storage.Scan", ex);
            Error = ex.Message;
            ErrorPath = path;
        }
        finally
        {
            cts.Dispose();
            if (_scanCts == cts) _scanCts = null;
            Scanning = false;
            Raise();
        }
    }

    public static void StopScan() => _scanCts?.Cancel();

    // ---- duplicates ------------------------------------------------------------------------

    public static bool FindingDuplicates { get; private set; }
    public static DuplicateProgress? DuplicateProgress { get; private set; }
    public static DuplicateResult? Duplicates { get; private set; }
    public static string? DuplicateError { get; private set; }

    /// <summary>The folder (in <see cref="Tree"/>) the duplicates were searched in; -1 for none.</summary>
    public static int DuplicatesDir { get; private set; } = -1;

    private static CancellationTokenSource? _dupCts;

    public static async void FindDuplicates(int dir)
    {
        if (FindingDuplicates || Tree is not { } tree) return;
        FindingDuplicates = true;
        DuplicateProgress = null;
        DuplicatesDir = dir;
        Duplicates = null;
        DuplicateError = null;
        var cts = _dupCts = new CancellationTokenSource();
        Raise();
        try
        {
            if (DemoData.Active)
            {
                await Task.Delay(600);
                if (ReferenceEquals(tree, Tree) && !cts.IsCancellationRequested)
                    Duplicates = DemoData.Duplicates(tree.RootPath);
            }
            else
            {
                var candidates = await Task.Run(() => tree.DuplicateCandidates(dir));
                var progress = new Progress<DuplicateProgress>(p =>
                {
                    // DuplicateFinder throttles reports before they reach this queue.
                    if (_dupCts != cts || cts.IsCancellationRequested) return;
                    DuplicateProgress = p;
                    Raise();
                });
                var result = await DuplicateFinder.FindAsync(candidates, progress, ct: cts.Token);
                // A new scan while this ran replaced the tree; this result belongs to the old one.
                if (ReferenceEquals(tree, Tree)) Duplicates = result;
                else DuplicatesDir = -1;
            }
        }
        catch (Exception ex)
        {
            App.Log("Storage.Duplicates", ex);
            if (ReferenceEquals(tree, Tree)) DuplicateError = ex.Message;
        }
        finally
        {
            cts.Dispose();
            if (_dupCts == cts) _dupCts = null;
            FindingDuplicates = false;
            Raise();
        }
    }

    public static void StopDuplicates() => _dupCts?.Cancel();

    /// <summary>A path was sent to the Recycle Bin: take it out of the duplicate groups too, and
    /// everything below it when it was a folder.</summary>
    public static void Forget(string path)
    {
        if (Duplicates is not { } d) return;
        string folder = path.TrimEnd('\\', '/') + "\\";
        var groups = d.Groups
            .Select(g => g with
            {
                Paths = g.Paths.Where(p => !p.Equals(path, StringComparison.OrdinalIgnoreCase)
                                           && !p.StartsWith(folder, StringComparison.OrdinalIgnoreCase)).ToList(),
            })
            .Where(g => g.Paths.Count > 1)
            .ToList();
        Duplicates = d with { Groups = groups };
    }

    // ---- recycle ---------------------------------------------------------------------------

    /// <summary>The path being sent to the Recycle Bin right now, or null. One at a time: the
    /// shell can take a while over a big folder, and a second request meanwhile would race it.</summary>
    public static string? Recycling { get; set; }

    /// <summary>What the last Send to Recycle Bin did, for the bar under the toolbar; null for nothing.</summary>
    public static (string Title, string Message, bool Failed)? RecycleResult { get; set; }

    public static void Raise() => Changed?.Invoke(null, EventArgs.Empty);
}
