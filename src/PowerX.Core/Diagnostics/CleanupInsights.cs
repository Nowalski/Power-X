using System.Text.Json;

namespace PowerX.Core.Diagnostics;

/// <summary>Where a cleanup target belongs on the Cleanup page, in display order.</summary>
public enum CleanupGroup { Temporary, WindowsCaches, Apps, Browsers, Developer, DiagnosticData, Review }

/// <summary>How safe a target is to clear, in the words the Cleanup page shows next to it.</summary>
public enum CleanupSafety
{
    /// <summary>Nothing anyone needs: temporary files and the Recycle Bin (which is the user's call).</summary>
    Safe,
    /// <summary>A cache that rebuilds itself; the cost is a slower first use afterwards.</summary>
    Rebuilds,
    /// <summary>Evidence Crash insights and Microsoft support read; keep it until a problem is understood.</summary>
    KeepUntilDiagnosed,
    /// <summary>A download cache: the tool fetches the files again (developer caches, Spotify).</summary>
    Redownloads,
    /// <summary>Safe only at the right moment (no upgrade in progress); read the description first.</summary>
    CheckFirst,
    /// <summary>PowerX shows the size and opens the right tool; it deletes nothing itself.</summary>
    ReviewOnly,
}

/// <summary>One file in a target's preview.</summary>
public sealed record CleanupPreviewItem(string Path, long SizeBytes, DateTime LastWriteUtc);

/// <summary>One location within one cleanup run.</summary>
public sealed record CleanupRunItem
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public long EstimatedBytes { get; init; }
    public long FreedBytes { get; init; }
    public int Deleted { get; init; }
    public int Failed { get; init; }
    /// <summary>Of <see cref="Failed"/>: files another program had open.</summary>
    public int InUse { get; init; }
    /// <summary>Files left alone because they were changed too recently (temp folders).</summary>
    public int KeptRecent { get; init; }
    public string? SkipReason { get; init; }
    /// <summary>The first few files that could not be deleted, with the reason (older history lines have none).</summary>
    public IReadOnlyList<CleanupProblem>? Problems { get; init; }

    /// <summary>The history entry for one cleaned target: <paramref name="estimate"/> is its size
    /// when it was measured (taken before the clean, which re-measures nothing).</summary>
    public static CleanupRunItem From(CleanupTarget t, long estimate, CleanupOutcome r) => new()
    {
        Id = t.Id, Name = t.Name, EstimatedBytes = estimate, FreedBytes = r.Freed, Deleted = r.Deleted,
        Failed = r.Failed, InUse = r.InUse, KeptRecent = r.KeptRecent, SkipReason = t.SkipReason,
        Problems = r.Problems.Count > 0 ? r.Problems : null,
    };
}

/// <summary>A drive's size and free space, in bytes.</summary>
public sealed record DriveSpace(string Root, long TotalBytes, long FreeBytes)
{
    public long UsedBytes => Math.Max(0, TotalBytes - FreeBytes);
}

/// <summary>All recorded cleanups together: how many, what they freed, and since when.</summary>
public sealed record CleanupHistoryTotals(int Runs, long FreedBytes, DateTimeOffset? Since);

/// <summary>One cleanup run, as kept in the cleanup history.</summary>
public sealed record CleanupRun
{
    public required DateTimeOffset When { get; init; }
    public bool Cancelled { get; init; }
    public IReadOnlyList<CleanupRunItem> Items { get; init; } = [];
    /// <summary>Free space on the system drive just before and just after the run (null when unknown).</summary>
    public long? FreeBefore { get; init; }
    public long? FreeAfter { get; init; }

    public long EstimatedBytes => Items.Sum(i => i.EstimatedBytes);
    public long FreedBytes => Items.Sum(i => i.FreedBytes);
    public int Deleted => Items.Sum(i => i.Deleted);
    public int Failed => Items.Sum(i => i.Failed);
    public int InUse => Items.Sum(i => i.InUse);
    public int KeptRecent => Items.Sum(i => i.KeptRecent);

    /// <summary>One or two plain sentences for the end of a run: freed against the estimate, files
    /// in use, protected files, recent files kept. Shared by the app and the CLI.</summary>
    public string Summary()
    {
        static string S(int n) => n == 1 ? "" : "s";
        var parts = new List<string>
        {
            $"Freed {CleanupScanner.FormatBytes(FreedBytes)} of the estimated {CleanupScanner.FormatBytes(EstimatedBytes)}, {Deleted:N0} file{S(Deleted)} deleted.",
        };
        int protectedFiles = Failed - InUse;
        if (InUse > 0) parts.Add($"{InUse:N0} file{S(InUse)} in use were skipped; closing the program that holds them and cleaning again usually frees them.");
        if (protectedFiles > 0) parts.Add($"{protectedFiles:N0} protected file{S(protectedFiles)} could not be deleted.");
        if (KeptRecent > 0) parts.Add($"{KeptRecent:N0} recent temp file{S(KeptRecent)} kept on purpose.");
        return string.Join(" ", parts);
    }
}

/// <summary>
/// The parts of the Cleanup page that are not deletion: grouping and safety labels for each
/// target, a read-only preview of the biggest files in it, and the history of past cleanups
/// (estimated against actually freed). Nothing here deletes anything.
/// </summary>
public static class CleanupInsights
{
    public static CleanupGroup GroupOf(string id) => id switch
    {
        "recycle-bin" or "user-temp" or "windows-temp" => CleanupGroup.Temporary,
        "edge-cache" or "chrome-cache" or "inet-cache" or "firefox-cache" or "brave-cache"
            or "vivaldi-cache" or "opera-cache" or "opera-gx-cache" => CleanupGroup.Browsers,
        "teams-cache" or "discord-cache" or "slack-cache" or "spotify-cache" or "zoom-cache" or "vscode-cache"
            or "steam-cache" or "steam-library-cache" or "epic-cache" or "gpu-installers" => CleanupGroup.Apps,
        "npm-cache" or "yarn-cache" or "pip-cache" or "nuget-cache" or "gradle-cache" or "cargo-cache"
            or "go-cache" or "pnpm-store" => CleanupGroup.Developer,
        "crash-dumps" or "kernel-dumps" or "setup-logs" => CleanupGroup.DiagnosticData,
        "windows-old" or "hibernation" or "pagefile" or "system-restore" or "winsxs" or "old-downloads" => CleanupGroup.Review,
        _ => CleanupGroup.WindowsCaches,
    };

    public static CleanupSafety SafetyOf(string id) => id switch
    {
        "recycle-bin" or "user-temp" or "windows-temp" or "wu-cache" or "delivery-opt" or "gpu-installers"
            or "wu-reset-backups" => CleanupSafety.Safe,
        "crash-dumps" or "kernel-dumps" or "setup-logs" => CleanupSafety.KeepUntilDiagnosed,
        "npm-cache" or "yarn-cache" or "pip-cache" or "nuget-cache" or "gradle-cache" or "cargo-cache"
            or "spotify-cache" or "steam-cache" => CleanupSafety.Redownloads,
        "upgrade-leftovers" => CleanupSafety.CheckFirst,
        "windows-old" or "hibernation" or "pagefile" or "system-restore" or "winsxs" or "old-downloads" or "pnpm-store" => CleanupSafety.ReviewOnly,
        _ => CleanupSafety.Rebuilds,
    };

    public static string GroupName(CleanupGroup g) => g switch
    {
        CleanupGroup.Temporary => "Temporary files",
        CleanupGroup.WindowsCaches => "Windows",
        CleanupGroup.Apps => "Apps and games",
        CleanupGroup.Browsers => "Browser caches",
        CleanupGroup.Developer => "Developer tools",
        CleanupGroup.DiagnosticData => "Diagnostic data",
        _ => "Large items to review",
    };

    public static string GroupDescription(CleanupGroup g) => g switch
    {
        CleanupGroup.Temporary => "Scratch files programs left behind, and what you already deleted.",
        CleanupGroup.WindowsCaches => "Update downloads, caches and upgrade leftovers Windows rebuilds or no longer needs.",
        CleanupGroup.Apps => "Caches of the apps installed for you. Chats, settings, games and saves are not touched. Close an app before cleaning it.",
        CleanupGroup.Browsers => "Cached web content only. History, cookies, passwords and sign-ins are not touched.",
        CleanupGroup.Developer => "Package and build caches. Not part of Recommended: the tools download everything again, which takes time and bandwidth.",
        CleanupGroup.DiagnosticData => "Crash dumps, error reports and setup logs. Crash insights and support staff read these.",
        _ => "Big files PowerX does not delete itself. Each one explains what it is and opens the right Windows tool.",
    };

    public static string SafetyLabel(CleanupSafety s) => s switch
    {
        CleanupSafety.Safe => "Safe to remove",
        CleanupSafety.Rebuilds => "Rebuilds itself",
        CleanupSafety.Redownloads => "Downloads again",
        CleanupSafety.CheckFirst => "Read first",
        CleanupSafety.ReviewOnly => "Review only",
        _ => "Keep until diagnosed",
    };

    /// <summary>The ids the "Recommended" selection ticks: what is safe for anyone, right now.
    /// Report-only and empty locations are never included.</summary>
    public static IReadOnlyList<string> RecommendedIds(IEnumerable<CleanupTarget> targets) =>
        targets.Where(t => t.RecommendedDefault && !t.ReportOnly && t.SizeBytes > 0).Select(t => t.Id).ToList();

    /// <summary>What a selection such as "recommended" or "user-temp,npm-cache" picks from
    /// <paramref name="targets"/>: the targets, the ids that matched nothing, and the ids that
    /// are report-only (never cleaned). "recommended" picks the Recommended set regardless of size.</summary>
    public static (IReadOnlyList<CleanupTarget> Picked, IReadOnlyList<string> Unknown, IReadOnlyList<string> ReportOnly) Select(
        IReadOnlyList<CleanupTarget> targets, string spec)
    {
        var picked = new List<CleanupTarget>();
        var unknown = new List<string>();
        var reportOnly = new List<string>();
        foreach (var raw in spec.Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (raw.Equals("recommended", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var t in targets.Where(t => t.RecommendedDefault && !t.ReportOnly))
                    if (!picked.Contains(t)) picked.Add(t);
                continue;
            }
            var hit = targets.FirstOrDefault(t => t.Id.Equals(raw, StringComparison.OrdinalIgnoreCase));
            if (hit is null) unknown.Add(raw);
            else if (hit.ReportOnly) reportOnly.Add(hit.Id);
            else if (!picked.Contains(hit)) picked.Add(hit);
        }
        return (picked, unknown, reportOnly);
    }

    /// <summary>Total bytes per group, and how many of them could be selected.</summary>
    public static long GroupTotal(IEnumerable<CleanupTarget> targets, CleanupGroup g, bool includeReportOnly = false) =>
        targets.Where(t => t.Group == g && (includeReportOnly || !t.ReportOnly)).Sum(t => t.SizeBytes);

    /// <summary>The group name in the CLI's --group spelling: temporary, windows, apps, browsers, developer, diagnostics, review.</summary>
    public static string GroupKey(CleanupGroup g) => g switch
    {
        CleanupGroup.Temporary => "temporary",
        CleanupGroup.WindowsCaches => "windows",
        CleanupGroup.Apps => "apps",
        CleanupGroup.Browsers => "browsers",
        CleanupGroup.Developer => "developer",
        CleanupGroup.DiagnosticData => "diagnostics",
        _ => "review",
    };

    public static CleanupGroup? ParseGroup(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        foreach (var g in Enum.GetValues<CleanupGroup>())
            if (string.Equals(GroupKey(g), key.Trim(), StringComparison.OrdinalIgnoreCase)) return g;
        return key.Trim().ToLowerInvariant() switch
        {
            "temp" => CleanupGroup.Temporary,
            "dev" => CleanupGroup.Developer,
            "diagnostic" or "diag" => CleanupGroup.DiagnosticData,
            "browser" => CleanupGroup.Browsers,
            "app" or "games" => CleanupGroup.Apps,
            _ => null,
        };
    }

    /// <summary>
    /// The <paramref name="count"/> largest files under the target's folders, for "what would this
    /// delete?". Read-only. Skips links (never followed, as the cleanup itself does) and anything
    /// it cannot read. Recycle Bin has no preview (the shell owns its layout).
    /// </summary>
    public static IReadOnlyList<CleanupPreviewItem> Preview(CleanupTarget target, int count = 15, CancellationToken ct = default)
    {
        if (target.IsRecycleBin || target.IsShadowStorage || count <= 0) return [];
        var top = new PriorityQueue<CleanupPreviewItem, long>();
        var opts = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
        };
        DateTime cutoff = target.MinAge > TimeSpan.Zero ? DateTime.UtcNow - target.MinAge : DateTime.MaxValue;
        foreach (var root in target.Paths)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (File.Exists(root))
                {
                    // The same refusal the cleanup applies (a link at or above the folder), so the
                    // preview never lists what Clean would skip.
                    if (Path.GetDirectoryName(root) is not { } parent || CleanupScanner.RefuseRoot(parent, out _) is not null) continue;
                    var fi = new FileInfo(root);
                    if ((fi.Attributes & FileAttributes.ReparsePoint) == 0)
                        Offer(top, new CleanupPreviewItem(fi.FullName, fi.Length, fi.LastWriteTimeUtc), count);
                    continue;
                }
                if (!Directory.Exists(root)) continue;
                var di = new DirectoryInfo(root);
                if (CleanupScanner.RefuseRoot(root, out _) is not null) continue;   // the cleanup refuses it too
                int n = 0;
                foreach (var f in di.EnumerateFiles(target.FilePattern, opts))
                {
                    if ((++n & 0x3FF) == 0) ct.ThrowIfCancellationRequested();
                    // The same age rule the cleanup applies: a young temp file is not listed as
                    // something it would delete, and the old-downloads report lists only old ones.
                    if (cutoff != DateTime.MaxValue && Newest(f) > cutoff) continue;
                    try { Offer(top, new CleanupPreviewItem(f.FullName, f.Length, f.LastWriteTimeUtc), count); }
                    catch (Exception) { /* vanished or denied */ }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception) { /* root unreadable */ }
        }
        var list = new List<CleanupPreviewItem>(top.Count);
        while (top.Count > 0) list.Add(top.Dequeue());
        list.Reverse();   // largest first
        return list;
    }

    /// <summary>A time stamp .NET cannot hold throws, and ended the list for the whole folder.
    /// As in the cleanup, such a file counts as new.</summary>
    private static DateTime Newest(FileInfo f)
    {
        try
        {
            DateTime w = f.LastWriteTimeUtc;
            if (OperatingSystem.IsWindows() && f.CreationTimeUtc > w) w = f.CreationTimeUtc;
            return w;
        }
        catch (ArgumentOutOfRangeException) { return DateTime.MaxValue; }
    }

    private static void Offer(PriorityQueue<CleanupPreviewItem, long> top, CleanupPreviewItem item, int count)
    {
        if (top.Count < count) top.Enqueue(item, item.SizeBytes);
        else if (top.TryPeek(out _, out long smallest) && item.SizeBytes > smallest) top.EnqueueDequeue(item, item.SizeBytes);
    }

    // ---------------------------------------------------------------- drive

    /// <summary>The system drive's size and free space, or null when it cannot be read.</summary>
    public static DriveSpace? SystemDriveSpace()
    {
        try
        {
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string root = Path.GetPathRoot(win) is { Length: > 0 } r ? r : Path.GetPathRoot(Environment.SystemDirectory) ?? "/";
            var d = new DriveInfo(root);
            return d.IsReady ? new DriveSpace(d.RootDirectory.FullName, d.TotalSize, d.AvailableFreeSpace) : null;
        }
        catch (Exception) { return null; }
    }

    /// <summary>True when <paramref name="path"/> is on the drive whose root is <paramref name="driveRoot"/>
    /// ("C:\"), by its text: no I/O, so it also works for folders that do not exist.</summary>
    public static bool IsOnDrive(string path, string driveRoot)
    {
        if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(driveRoot)) return false;
        string root = driveRoot.TrimEnd('\\', '/');
        if (root.Length == 0) return path[0] is '/' or '\\';   // a Unix root
        if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return false;
        return path.Length == root.Length || path[root.Length] is '\\' or '/';
    }

    /// <summary>
    /// How much of the selected targets' size is on <paramref name="driveRoot"/>: a target counts
    /// in full when all its folders are there, or when it has none of its own (Recycle Bin,
    /// restore points), which is mostly the system drive. A target on another drive (a Steam
    /// library on D:) does not add to C:'s free space.
    /// </summary>
    public static long BytesOnDrive(IEnumerable<CleanupTarget> targets, string driveRoot) =>
        targets.Where(t => !t.ReportOnly && (t.Paths.Count == 0 || t.Paths.All(p => IsOnDrive(p, driveRoot)))).Sum(t => t.SizeBytes);

    // ---------------------------------------------------------------- history

    /// <summary>All the runs together. "Since" is the oldest run's date.</summary>
    public static CleanupHistoryTotals Totals(IEnumerable<CleanupRun> runs)
    {
        int n = 0;
        long freed = 0;
        DateTimeOffset? since = null;
        foreach (var r in runs)
        {
            n++;
            freed += r.FreedBytes;
            if (since is null || r.When < since) since = r.When;
        }
        return new CleanupHistoryTotals(n, freed, since);
    }

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };
    /// <summary>How many runs the history file keeps.</summary>
    public const int MaxHistory = 200;

    /// <summary>Default history file, in the checked PowerX data folder (null when it cannot be trusted).</summary>
    public static string? DefaultHistoryPath(bool forWrite) => forWrite
        ? DataFolder.Writable() is { } dir ? Path.Combine(dir, "cleanup-history.jsonl") : null
        : Path.Combine(DataFolder.ReadPath, "cleanup-history.jsonl");

    /// <summary>Append a run. Best effort: a failure to write the history never fails the cleanup.
    /// Keeps the file to the last <see cref="MaxHistory"/> runs.</summary>
    public static void Record(CleanupRun run, string? path = null)
    {
        path ??= DefaultHistoryPath(forWrite: true);
        if (path is null) return;
        try
        {
            // Only lines that are runs are carried over. The file is the user's: a link put in its
            // place would otherwise have this elevated copy hand them the text of a file they may
            // not read, and a damaged line would push a real run out of the last MaxHistory.
            var lines = File.Exists(path) ? File.ReadLines(path).Where(l => ParseRun(l) is not null).ToList() : [];
            lines.Add(JsonSerializer.Serialize(run, Json));
            if (lines.Count > MaxHistory) lines = lines.Skip(lines.Count - MaxHistory).ToList();
            string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllLines(tmp, lines);
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception) { /* history is a convenience */ }
    }

    /// <summary>One history line, or null when it is not a complete run: "Items": null and null
    /// entries deserialize without a word and then throw in every total made from them.</summary>
    private static CleanupRun? ParseRun(string line)
    {
        try
        {
            return JsonSerializer.Deserialize<CleanupRun>(line, Json) is { Items: not null } r && r.Items.All(i => i is not null) ? r : null;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>Past runs, newest first. Unreadable lines are skipped.</summary>
    public static IReadOnlyList<CleanupRun> History(string? path = null, int max = 50)
    {
        path ??= DefaultHistoryPath(forWrite: false);
        var list = new List<CleanupRun>();
        try
        {
            if (path is null || !File.Exists(path)) return list;
            foreach (var line in File.ReadAllLines(path).Reverse())
            {
                if (list.Count >= max) break;
                if (ParseRun(line) is { } r) list.Add(r);
            }
        }
        catch (Exception) { }
        return list;
    }
}
