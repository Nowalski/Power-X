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

    // ---- scan ------------------------------------------------------------------------------

    public static bool Scanning { get; private set; }
    public static string ScanningPath { get; private set; } = "";
    public static DateTimeOffset ScanStartedAt { get; private set; }
    public static StorageScanProgress? Progress { get; private set; }

    /// <summary>The last finished (or stopped) scan.</summary>
    public static StorageTree? Tree { get; private set; }

    /// <summary>A scan failed outright (not stopped, not partly denied): what went wrong.</summary>
    public static string? Error { get; private set; }

    // ---- what the page shows (kept here so it survives navigation) ---------------------------

    public static int CurrentDir { get; set; } = StorageTree.Root;
    public static StorageView View { get; set; } = StorageView.Folders;
    public static int OldDays { get; set; } = 365;
    public static bool ShowMap { get; set; } = true;
    public static FileCategory? TypeFilter { get; set; }

    private static CancellationTokenSource? _scanCts;

    /// <summary>Scan <paramref name="path"/>, replacing the last tree when it finishes. A scan
    /// already running is stopped first.</summary>
    public static async void Scan(string path)
    {
        if (Scanning)
        {
            _scanCts?.Cancel();
            while (Scanning) await Task.Delay(30);
        }
        Scanning = true;
        ScanningPath = path;
        ScanStartedAt = DateTimeOffset.Now;
        Progress = null;
        Error = null;
        var cts = _scanCts = new CancellationTokenSource();
        Raise();
        try
        {
            StorageTree tree;
            if (DemoData.Active)
            {
                for (int i = 1; i <= 6 && !cts.IsCancellationRequested; i++)
                {
                    await Task.Delay(120);
                    Progress = new StorageScanProgress(i * 41_000, i * 3_900, i * 21_000_000_000L, System.IO.Path.Combine(path, "Users"), DateTimeOffset.Now - ScanStartedAt);
                    Raise();
                }
                tree = DemoData.Storage(path);
            }
            else
            {
                var progress = new Progress<StorageScanProgress>(p =>
                {
                    if (!Scanning || cts.IsCancellationRequested) return;
                    Progress = p;
                    Raise();
                });
                tree = await StorageScan.RunAsync(path, progress, ct: cts.Token);
            }
            Tree = tree;
            CurrentDir = StorageTree.Root;
            TypeFilter = null;
            // Duplicates were found in the previous tree's files; they no longer match.
            _dupCts?.Cancel();
            Duplicates = null;
            DuplicatesDir = -1;
        }
        catch (Exception ex)
        {
            App.Log("Storage.Scan", ex);
            Error = ex.Message;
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
        var cts = _dupCts = new CancellationTokenSource();
        Raise();
        try
        {
            if (DemoData.Active)
            {
                await Task.Delay(600);
                Duplicates = DemoData.Duplicates(tree.RootPath);
            }
            else
            {
                var candidates = await Task.Run(() => tree.DuplicateCandidates(dir));
                var progress = new Progress<DuplicateProgress>(p =>
                {
                    if (!FindingDuplicates || cts.IsCancellationRequested) return;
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
            Duplicates = new DuplicateResult([], false, 0, 0);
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

    /// <summary>A path was sent to the Recycle Bin: take it out of the duplicate groups too.</summary>
    public static void Forget(string path)
    {
        if (Duplicates is not { } d) return;
        var groups = d.Groups
            .Select(g => g with { Paths = g.Paths.Where(p => !p.Equals(path, StringComparison.OrdinalIgnoreCase)).ToList() })
            .Where(g => g.Paths.Count > 1)
            .ToList();
        Duplicates = d with { Groups = groups };
    }

    public static void Raise() => Changed?.Invoke(null, EventArgs.Empty);
}
