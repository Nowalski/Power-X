using System.Text.Json;

namespace PowerX.Core.Diagnostics;

/// <summary>Where a cleanup target belongs on the Cleanup page.</summary>
public enum CleanupGroup { Temporary, WindowsCaches, Browsers, DiagnosticData }

/// <summary>How safe a target is to clear, in the words the Cleanup page shows next to it.</summary>
public enum CleanupSafety
{
    /// <summary>Nothing anyone needs: temporary files and the Recycle Bin (which is the user's call).</summary>
    Safe,
    /// <summary>A cache that rebuilds itself; the cost is a slower first use afterwards.</summary>
    Rebuilds,
    /// <summary>Evidence Crash insights and Microsoft support read; keep it until a problem is understood.</summary>
    KeepUntilDiagnosed,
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
    public string? SkipReason { get; init; }
}

/// <summary>One cleanup run, as kept in the cleanup history.</summary>
public sealed record CleanupRun
{
    public required DateTimeOffset When { get; init; }
    public bool Cancelled { get; init; }
    public IReadOnlyList<CleanupRunItem> Items { get; init; } = [];

    public long EstimatedBytes => Items.Sum(i => i.EstimatedBytes);
    public long FreedBytes => Items.Sum(i => i.FreedBytes);
    public int Deleted => Items.Sum(i => i.Deleted);
    public int Failed => Items.Sum(i => i.Failed);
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
        "crash-dumps" or "kernel-dumps" or "setup-logs" => CleanupGroup.DiagnosticData,
        _ => CleanupGroup.WindowsCaches,
    };

    public static CleanupSafety SafetyOf(string id) => id switch
    {
        "recycle-bin" or "user-temp" or "windows-temp" or "wu-cache" or "delivery-opt" => CleanupSafety.Safe,
        "crash-dumps" or "kernel-dumps" or "setup-logs" => CleanupSafety.KeepUntilDiagnosed,
        _ => CleanupSafety.Rebuilds,
    };

    public static string GroupName(CleanupGroup g) => g switch
    {
        CleanupGroup.Temporary => "Temporary files",
        CleanupGroup.WindowsCaches => "Windows caches",
        CleanupGroup.Browsers => "Browser caches",
        _ => "Diagnostic data",
    };

    public static string GroupDescription(CleanupGroup g) => g switch
    {
        CleanupGroup.Temporary => "Scratch files programs left behind, and what you already deleted.",
        CleanupGroup.WindowsCaches => "Downloads and caches Windows rebuilds on its own when it needs them.",
        CleanupGroup.Browsers => "Cached web content only. History, cookies, passwords and sign-ins are not touched.",
        _ => "Crash dumps, error reports and setup logs. Crash insights and support staff read these.",
    };

    public static string SafetyLabel(CleanupSafety s) => s switch
    {
        CleanupSafety.Safe => "Safe to remove",
        CleanupSafety.Rebuilds => "Rebuilds itself",
        _ => "Keep until diagnosed",
    };

    /// <summary>
    /// The <paramref name="count"/> largest files under the target's folders, for "what would this
    /// delete?". Read-only. Skips links (never followed, as the cleanup itself does) and anything
    /// it cannot read. Recycle Bin has no preview (the shell owns its layout).
    /// </summary>
    public static IReadOnlyList<CleanupPreviewItem> Preview(CleanupTarget target, int count = 15, CancellationToken ct = default)
    {
        if (target.IsRecycleBin || count <= 0) return [];
        var top = new PriorityQueue<CleanupPreviewItem, long>();
        var opts = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
        };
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

    private static void Offer(PriorityQueue<CleanupPreviewItem, long> top, CleanupPreviewItem item, int count)
    {
        if (top.Count < count) top.Enqueue(item, item.SizeBytes);
        else if (top.TryPeek(out _, out long smallest) && item.SizeBytes > smallest) top.EnqueueDequeue(item, item.SizeBytes);
    }

    // ---------------------------------------------------------------- history

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };
    private const int MaxHistory = 200;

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
            var lines = File.Exists(path) ? File.ReadAllLines(path).ToList() : [];
            lines.Add(JsonSerializer.Serialize(run, Json));
            if (lines.Count > MaxHistory) lines = lines.Skip(lines.Count - MaxHistory).ToList();
            string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllLines(tmp, lines);
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception) { /* history is a convenience */ }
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
                try { if (JsonSerializer.Deserialize<CleanupRun>(line, Json) is { } r) list.Add(r); }
                catch (JsonException) { }
            }
        }
        catch (Exception) { }
        return list;
    }
}
