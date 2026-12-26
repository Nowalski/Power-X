using System.IO.Enumeration;
using ManagementObject = System.Management.ManagementObject;
using ManagementObjectSearcher = System.Management.ManagementObjectSearcher;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PowerX.Core.Diagnostics;

/// <summary>What a report-only location offers instead of deleting: a Settings page, a folder,
/// a Windows tool (started by full path), the component-store card, or a command to copy.</summary>
public enum CleanupActionKind { Settings, Folder, Tool, ComponentStore, CopyCommand }

/// <summary>A button next to a location: the right tool for something PowerX does not delete itself.</summary>
public sealed record CleanupAction(string Label, CleanupActionKind Kind, string Target, string? Arguments = null);

public sealed record CleanupTarget
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Description { get; init; }
    public required IReadOnlyList<string> Paths { get; init; }

    /// <summary>Part of the "Recommended" selection, and ticked on the first scan.</summary>
    public bool RecommendedDefault { get; init; }

    /// <summary>Special-cased: emptied via the shell API rather than file deletion.</summary>
    public bool IsRecycleBin { get; init; }

    /// <summary>Sized from the Volume Shadow Copy storage (System Restore), never deleted here.</summary>
    public bool IsShadowStorage { get; internal init; }

    /// <summary>
    /// Shown with its size and an explanation, but never deleted by PowerX: Windows.old, the
    /// hibernation and page files, System Restore, old downloads. <see cref="Action"/> opens the
    /// tool that handles it properly.
    /// </summary>
    public bool ReportOnly { get; init; }

    /// <summary>The button for a report-only location (or extra help for a normal one).</summary>
    public CleanupAction? Action { get; init; }

    /// <summary>Only an administrator can delete (most of) these files. PowerX runs elevated; the
    /// CLI says so when it does not.</summary>
    public bool NeedsAdmin { get; init; }

    /// <summary>
    /// Files changed (or created) more recently than this are left alone, by Measure and Clean
    /// alike, so a program that is installing or running right now keeps its scratch files.
    /// Zero means every file. For the old-downloads report it is the age a file must reach.
    /// </summary>
    public TimeSpan MinAge { get; init; }

    /// <summary>
    /// Which files under <see cref="Paths"/> belong to this target. "*" (everything) for a
    /// folder that is all cache; a narrower pattern where the folder holds other things too.
    /// Folders are only pruned when the pattern is "*".
    /// </summary>
    public string FilePattern { get; init; } = "*";

    public CleanupGroup Group => CleanupInsights.GroupOf(Id);
    public CleanupSafety Safety => CleanupInsights.SafetyOf(Id);

    public long SizeBytes { get; set; }
    public int FileCount { get; set; }

    /// <summary>Files younger than <see cref="MinAge"/> that the last measure left out.</summary>
    public int RecentKept { get; set; }

    /// <summary>True once <see cref="CleanupScanner.Measure(CleanupTarget, CancellationToken)"/> finished for this target.</summary>
    public bool Measured { get; set; }

    /// <summary>Extra facts from the measure, e.g. the Recycle Bin per drive. Null when none.</summary>
    public string? Detail { get; set; }

    /// <summary>
    /// Why some or all of this target was left alone, e.g. "Skipped C:\...\DXCache: folder is a
    /// link". Null when nothing was refused. Set by <see cref="CleanupScanner.Measure(CleanupTarget, CancellationToken)"/> and
    /// <see cref="CleanupScanner.Clean"/>; the refused folders count as neither freed nor failed.
    /// </summary>
    public string? SkipReason { get; set; }

    public bool Skipped => SkipReason is not null;

    /// <summary>Set when the target could not even be built safely (per-user folders whose
    /// AppData points outside the profile); its Paths are then empty.</summary>
    internal string? PresetSkipReason { get; init; }
}

/// <summary>What one target's cleanup did. Deconstructs to (Freed, Deleted, Failed) as before.</summary>
public sealed record CleanupOutcome(long Freed, int Deleted, int Failed)
{
    /// <summary>Of <see cref="Failed"/>: files another program had open (sharing or lock violation).</summary>
    public int InUse { get; init; }

    /// <summary>Files left alone because they were younger than the target's <see cref="CleanupTarget.MinAge"/>. Not failures.</summary>
    public int KeptRecent { get; init; }

    /// <summary>The first <see cref="CleanupScanner.MaxProblemsPerTarget"/> files that could not be
    /// deleted, with the reason, for the page's "details" list. <see cref="Failed"/> has the full count.</summary>
    public IReadOnlyList<CleanupProblem> Problems { get; init; } = [];
}

/// <summary>One file a cleanup could not delete, and why.</summary>
public sealed record CleanupProblem(string Path, CleanupProblemKind Kind)
{
    /// <summary>The reason in plain words.</summary>
    public string Reason => Kind == CleanupProblemKind.InUse
        ? "In use by another program"
        : "Access denied, protected or already gone";
}

public enum CleanupProblemKind { InUse, Denied }

/// <summary>Result of one containment-checked delete.</summary>
internal enum DeleteStatus { Deleted, InUse, Failed }

/// <summary>
/// The two file-system operations the cleanup needs that must be safe against links: checking a
/// root, and deleting one item inside it. The Windows implementation is the only one the product
/// uses; tests on other systems supply a portable one so the walk, the age filter and the
/// counting can be exercised there.
/// </summary>
internal interface ICleanupFileSystem
{
    /// <summary>Why the root must be left alone, or null; <paramref name="containmentRoot"/> is its
    /// final path with a trailing separator, or null when it does not exist.</summary>
    string? RefuseRoot(string root, out string? containmentRoot);

    DeleteStatus Delete(string path, bool isDirectory, string containmentRoot, out long length);
}

/// <summary>
/// Transparent disk cleanup: enumerates well-known cache/temp locations, sizes them, and
/// deletes only what the user picked. No Prefetch deletion, no registry cleaning, nothing under
/// Documents and no "optimizations". The catalogue of locations is in CleanupCatalog.cs.
/// </summary>
public static partial class CleanupScanner
{
    private sealed class WindowsFileSystem : ICleanupFileSystem
    {
        public string? RefuseRoot(string root, out string? containmentRoot) => CleanupScanner.RefuseRoot(root, out containmentRoot);

        public DeleteStatus Delete(string path, bool isDirectory, string containmentRoot, out long length) =>
            TryDeleteContained(path, isDirectory, containmentRoot, out length, out DeleteStatus status) ? DeleteStatus.Deleted : status;
    }

    private static readonly ICleanupFileSystem Native = new WindowsFileSystem();

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHQueryRecycleBinW(string? rootPath, ref SHQUERYRBINFO info);

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHEmptyRecycleBinW(nint hwnd, string? rootPath, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    private struct SHQUERYRBINFO
    {
        public int cbSize;
        public long i64Size;
        public long i64NumItems;
    }

    private static readonly EnumerationOptions Recurse = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,          // don't abort the whole walk on one denied folder
        AttributesToSkip = FileAttributes.ReparsePoint,
    };

    /// <summary>One file found by the walk: its path, size, and newest of created / last written.</summary>
    internal readonly record struct FoundFile(string Path, long Length, DateTime NewestUtc);

    /// <summary>
    /// Every file under <paramref name="root"/> matching <paramref name="pattern"/>, never entering
    /// a link (reparse points are skipped, files and folders alike). The size and times come from
    /// the directory listing itself, so there is no second call per file (the old walk opened a
    /// FileInfo for each one). "Newest" takes the creation time too on Windows: an installer that
    /// extracts an archive into %TEMP% keeps the archive's old write times, but the files are new.
    /// </summary>
    internal static IEnumerable<FoundFile> Walk(string root, string pattern)
    {
        bool all = pattern == "*";
        bool windows = OperatingSystem.IsWindows();
        var e = new FileSystemEnumerable<FoundFile>(root,
            (ref FileSystemEntry en) =>
            {
                return new FoundFile(en.ToFullPath(), en.Length, Newest(ref en, windows));
            }, Recurse)
        {
            ShouldIncludePredicate = (ref FileSystemEntry en) =>
                !en.IsDirectory && (all || FileSystemName.MatchesSimpleExpression(pattern, en.FileName)),
        };
        return e;
    }

    /// <summary>
    /// The newer of an entry's created (Windows only) and last-written times. A time stamp outside
    /// what .NET can hold (a damaged file, or one a driver wrote with a bogus time) throws when it
    /// is read, which ended the whole walk: everything after that one file was neither measured nor
    /// cleaned. Its age is unknown, so it counts as new and an age limit leaves it alone.
    /// </summary>
    private static DateTime Newest(ref FileSystemEntry en, bool windows)
    {
        try
        {
            DateTime w = en.LastWriteTimeUtc.UtcDateTime;
            if (windows)
            {
                DateTime c = en.CreationTimeUtc.UtcDateTime;
                if (c > w) w = c;
            }
            return w;
        }
        catch (ArgumentOutOfRangeException) { return DateTime.MaxValue; }
    }

    private static IEnumerable<FoundFile> SafeWalk(string root, string pattern)
    {
        IEnumerator<FoundFile> it;
        try { it = Walk(root, pattern).GetEnumerator(); }
        catch (Exception) { yield break; }
        using (it)
        {
            while (true)
            {
                bool next;
                try { next = it.MoveNext(); }
                catch (Exception) { yield break; }   // the root became inaccessible mid-walk
                if (!next) yield break;
                yield return it.Current;
            }
        }
    }

    public static void Measure(CleanupTarget target) => Measure(target, CancellationToken.None);

    /// <summary>Size the target: what <see cref="Clean"/> would delete, with the same refusals and the
    /// same age filter. Read-only. Stops early (leaving a partial size) when cancelled.</summary>
    public static void Measure(CleanupTarget target, CancellationToken ct) => Measure(target, Native, ct);

    internal static void Measure(CleanupTarget target, ICleanupFileSystem fs, CancellationToken ct)
    {
        target.Measured = false;
        target.Detail = null;
        if (target.IsRecycleBin) { MeasureRecycleBin(target); target.Measured = true; return; }
        if (target.IsShadowStorage) { MeasureShadowStorage(target); target.Measured = true; return; }

        long size = 0;
        int count = 0, recent = 0;
        DateTime cutoff = target.MinAge > TimeSpan.Zero ? DateTime.UtcNow - target.MinAge : DateTime.MaxValue;
        target.SkipReason = target.PresetSkipReason;
        foreach (var root in target.Paths)
        {
            if (ct.IsCancellationRequested) break;
            // Same refusal as Clean, so the list shows up front what will be left alone.
            string? why;
            try { why = fs.RefuseRoot(root, out _); }
            catch (Exception) { why = SafeFolder.CannotOpen; }
            if (why is not null)
            {
                Skip(target, root, why);
                continue;
            }

            if (File.Exists(root))
            {
                // A single well-known file (e.g. MEMORY.DMP, hiberfil.sys) rather than a folder.
                try { size += new FileInfo(root).Length; count++; }
                catch (Exception) { /* locked / gone */ }
                continue;
            }
            if (!Directory.Exists(root)) continue;
            int n = 0;
            foreach (var f in SafeWalk(root, target.FilePattern))
            {
                if ((++n & 0x3FF) == 0 && ct.IsCancellationRequested) break;
                if (f.NewestUtc > cutoff) { recent++; continue; }
                size += f.Length;
                count++;
            }
        }
        target.SizeBytes = size;
        target.FileCount = count;
        target.RecentKept = recent;
        if (recent > 0 && !target.ReportOnly)
            target.Detail = $"{recent:N0} file{(recent == 1 ? "" : "s")} newer than {AgeText(target.MinAge)} left alone";
        target.Measured = !ct.IsCancellationRequested;
    }

    internal static string AgeText(TimeSpan age) =>
        age.TotalDays >= 2 ? $"{age.TotalDays:0} days" : age.TotalHours >= 2 ? $"{age.TotalHours:0} hours" : $"{age.TotalMinutes:0} minutes";

    private static void MeasureRecycleBin(CleanupTarget target)
    {
        try
        {
            // Zero when it cannot be read: a second measure must not keep the first one's figures.
            (target.SizeBytes, target.FileCount) = QueryRecycleBin() ?? (0, 0);
            // Per drive, so a full bin on a second disk is visible as such.
            var parts = new List<string>();
            foreach (var d in DriveInfo.GetDrives())
            {
                try
                {
                    if (!d.IsReady || d.DriveType is not (DriveType.Fixed or DriveType.Removable)) continue;
                    var one = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
                    if (SHQueryRecycleBinW(d.RootDirectory.FullName, ref one) == 0 && one.i64Size > 0)
                        parts.Add($"{d.Name.TrimEnd('\\')} {FormatBytes(one.i64Size)}");
                }
                catch (Exception) { /* a drive went away */ }
            }
            if (parts.Count > 1 || (parts.Count == 1 && DriveInfo.GetDrives().Length > 1))
                target.Detail = "Per drive: " + string.Join(", ", parts);
        }
        catch (Exception) { /* shell unavailable */ }
    }

    /// <summary>What every drive's Recycle Bin holds, or null when the shell cannot say.</summary>
    private static (long Bytes, int Items)? QueryRecycleBin()
    {
        try
        {
            var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
            if (SHQueryRecycleBinW(null, ref info) != 0) return null;
            return (info.i64Size, (int)Math.Min(int.MaxValue, info.i64NumItems));
        }
        catch (Exception) { return null; }
    }

    /// <summary>
    /// What emptying the Recycle Bin did, from its contents just before and just after. The size
    /// from the scan is only the fallback for a bin that could not be read: the user may have
    /// emptied it (or added to it) since, and reporting the scan's figure claimed space nobody
    /// freed, in the result and in the all-time total.
    /// </summary>
    internal static CleanupOutcome RecycleBinOutcome((long Bytes, int Items) measured, (long Bytes, int Items)? before,
        (long Bytes, int Items)? after, bool emptied)
    {
        var had = before ?? measured;
        var left = after ?? (emptied ? (0L, 0) : had);
        return new CleanupOutcome(Math.Max(0, had.Bytes - left.Bytes), Math.Max(0, had.Items - left.Items),
            emptied ? 0 : left.Items);
    }

    /// <summary>Space the System Restore points (shadow copies) use, from Win32_ShadowStorage.
    /// Needs administrator rights; left at zero otherwise.</summary>
    private static void MeasureShadowStorage(CleanupTarget target)
    {
        target.SizeBytes = 0;
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            using var s = new ManagementObjectSearcher(@"root\cimv2", "SELECT UsedSpace, MaxSpace FROM Win32_ShadowStorage");
            var volumes = new List<(ulong Used, ulong Max)>();
            foreach (ManagementObject o in s.Get())
                using (o)
                    volumes.Add((Convert.ToUInt64(o["UsedSpace"] ?? 0UL, System.Globalization.CultureInfo.InvariantCulture),
                                 Convert.ToUInt64(o["MaxSpace"] ?? 0UL, System.Globalization.CultureInfo.InvariantCulture)));
            (target.SizeBytes, target.Detail) = ShadowStorageSummary(volumes);
            target.FileCount = 0;
        }
        catch (Exception) { /* not elevated, or the service is off */ }
    }

    /// <summary>
    /// The space restore points use on every drive together, and the sentence for it. Storage set
    /// to "no limit" (vssadmin's UNBOUNDED) reports the largest 64-bit number as its maximum: read
    /// as a signed number that threw, and the row said the restore points took no space at all.
    /// </summary>
    internal static (long Used, string? Detail) ShadowStorageSummary(IReadOnlyList<(ulong Used, ulong Max)> volumes)
    {
        if (volumes.Count == 0) return (0, null);
        long used = 0, max = 0;
        bool unlimited = false;
        foreach (var v in volumes)
        {
            used += (long)Math.Min(v.Used, long.MaxValue / 1024);
            if (v.Max > long.MaxValue / 1024) unlimited = true;
            else max += (long)v.Max;
        }
        return (used, $"Restore points use {FormatBytes(used)}"
            + (unlimited ? " with no size limit set" : $" of up to {FormatBytes(max)} reserved")
            + (volumes.Count > 1 ? $" on {volumes.Count} drives" : ""));
    }

    internal static string FormatBytes(long b)
    {
        string[] u = ["B", "KB", "MB", "GB", "TB"];
        double v = b;
        int i = 0;
        while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
        return i == 0 ? $"{b} B" : $"{v:0.#} {u[i]}";
    }

    /// <summary>How many targets are measured at once. Folder walks are I/O-bound but share one
    /// disk, so a few at a time beat both one-by-one and one-per-core on a hard drive.</summary>
    public static int DefaultScanParallelism => Math.Clamp(Environment.ProcessorCount, 2, 6);

    /// <summary>
    /// Measure every target, <paramref name="maxParallel"/> at a time, calling
    /// <paramref name="onMeasured"/> (from a worker thread) as each one finishes, so a list can fill
    /// in row by row instead of waiting for the slowest folder. Report-only items are started
    /// first among equals because Windows.old is usually the longest walk. Cancelling stops the
    /// walks in progress and skips the rest; it does not throw.
    /// </summary>
    public static Task MeasureAllAsync(IReadOnlyList<CleanupTarget> targets, Action<CleanupTarget>? onMeasured = null,
        int maxParallel = 0, CancellationToken ct = default) =>
        MeasureAllAsync(targets, (t, c) => Measure(t, c), onMeasured, maxParallel, ct);

    internal static async Task MeasureAllAsync(IReadOnlyList<CleanupTarget> targets, Action<CleanupTarget, CancellationToken> measure,
        Action<CleanupTarget>? onMeasured, int maxParallel, CancellationToken ct)
    {
        if (maxParallel <= 0) maxParallel = DefaultScanParallelism;
        var order = targets.OrderByDescending(t => t.ReportOnly).ToList();
        try
        {
            await Parallel.ForEachAsync(order, new ParallelOptions { MaxDegreeOfParallelism = maxParallel, CancellationToken = ct },
                (t, c) =>
                {
                    try { measure(t, c); }
                    catch (Exception) { /* one location never fails the scan */ }
                    if (!c.IsCancellationRequested) onMeasured?.Invoke(t);
                    return ValueTask.CompletedTask;
                }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    /// <summary>
    /// Delete the target's contents. Returns (freedBytes, deletedFiles, failedFiles), plus how many
    /// of the failures were files in use and how many young files were left alone on purpose.
    /// <paramref name="progress"/> receives the running freed-bytes total as it goes. A
    /// report-only target is never deleted.
    /// </summary>
    /// <summary>How many undeletable files a target's outcome (and the history) lists by name.</summary>
    public const int MaxProblemsPerTarget = 25;

    public static CleanupOutcome Clean(CleanupTarget target, IProgress<long>? progress = null, CancellationToken ct = default) =>
        Clean(target, Native, progress, ct);

    internal static CleanupOutcome CleanRecycleBin((long Bytes, int Items) measured,
        Func<(long Bytes, int Items)?> query, Func<int> empty, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return new CleanupOutcome(0, 0, 0);
        var before = query();
        // Measuring every drive can take a while. Honour Stop right up to the shell call,
        // which cannot be interrupted once it starts.
        if (ct.IsCancellationRequested) return new CleanupOutcome(0, 0, 0);
        int hr = empty();
        // E_UNEXPECTED is how the shell says the bin was already empty.
        return RecycleBinOutcome(measured, before, query(), emptied: hr is 0 or unchecked((int)0x8000FFFF));
    }

    internal static CleanupOutcome Clean(CleanupTarget target, ICleanupFileSystem fs, IProgress<long>? progress, CancellationToken ct)
    {
        if (target.ReportOnly || target.IsShadowStorage) return new CleanupOutcome(0, 0, 0);
        if (target.IsRecycleBin)
        {
            const uint noConfirm = 0x1, noProgress = 0x2, noSound = 0x4;
            var outcome = CleanRecycleBin((target.SizeBytes, target.FileCount), QueryRecycleBin,
                static () => SHEmptyRecycleBinW(0, null, noConfirm | noProgress | noSound), ct);
            progress?.Report(outcome.Freed);
            return outcome;
        }

        long freed = 0;
        int deleted = 0, failed = 0, inUse = 0, recent = 0;
        long sinceReport = 0;
        var problems = new List<CleanupProblem>();
        DateTime cutoff = target.MinAge > TimeSpan.Zero ? DateTime.UtcNow - target.MinAge : DateTime.MaxValue;
        target.SkipReason = target.PresetSkipReason;
        foreach (var root in target.Paths)
        {
            if (ct.IsCancellationRequested) break;

            // Resolve the root once, and only accept it when it is the real folder it is named
            // as. Everything deleted below must then still resolve to a path inside it at the
            // moment it is deleted (see TryDeleteContained).
            string? why, rootFinal;
            try { why = fs.RefuseRoot(root, out rootFinal); }
            catch (Exception) { why = SafeFolder.CannotOpen; rootFinal = null; }
            if (why is not null)
            {
                Skip(target, root, why);
                continue;
            }
            if (rootFinal is null) continue;   // nothing there

            if (File.Exists(root))
            {
                // A single well-known file (e.g. MEMORY.DMP): rootFinal is its checked parent.
                Count(root, fs.Delete(root, isDirectory: false, rootFinal, out long one), one);
                continue;
            }

            // Folders made or changed too recently to be taken, listed before any file goes:
            // deleting a file sets its folder's modified time to now, and then all look new.
            HashSet<string> young = target.FilePattern == "*" && cutoff != DateTime.MaxValue
                ? [.. SafeDirectories(root, newerThan: cutoff, ct)] : [];

            foreach (var f in SafeWalk(root, target.FilePattern))
            {
                if (ct.IsCancellationRequested) break;
                if (f.NewestUtc > cutoff) { recent++; continue; }
                var status = fs.Delete(f.Path, isDirectory: false, rootFinal, out long len);
                Count(f.Path, status, len);
                // A folder that held old files is one of those left behind, whatever its own date.
                if (status == DeleteStatus.Deleted)
                    for (string? d = Path.GetDirectoryName(f.Path); young.Count > 0 && d is not null && d.Length > root.Length; d = Path.GetDirectoryName(d))
                        young.Remove(d);
                if (progress is not null && sinceReport > 8 * 1024 * 1024)
                {
                    progress.Report(freed);
                    sinceReport = 0;
                }
            }
            // remove now-empty subdirectories (never the root itself). Deleting a directory by
            // handle fails on its own when it is not empty, so there is no emptiness race. Not
            // for a target that owns only some files here: the folders are not its to remove.
            // An empty folder younger than MinAge stays as well: an installer that has just made
            // its scratch folder in %TEMP% and not yet unpacked into it would lose it.
            if (target.FilePattern != "*" || ct.IsCancellationRequested) continue;
            foreach (var dir in SafeDirectories(root, newerThan: null, ct).OrderByDescending(d => d.Length))
            {
                if (ct.IsCancellationRequested) break;
                if (!young.Contains(dir)) fs.Delete(dir, isDirectory: true, rootFinal, out _);
            }
        }
        progress?.Report(freed);
        return new CleanupOutcome(freed, deleted, failed) { InUse = inUse, KeptRecent = recent, Problems = problems };

        void Count(string path, DeleteStatus s, long len)
        {
            switch (s)
            {
                case DeleteStatus.Deleted: freed += len; deleted++; sinceReport += len; return;
                case DeleteStatus.InUse: failed++; inUse++; break;
                default: failed++; break;
            }
            if (problems.Count < MaxProblemsPerTarget)
                problems.Add(new CleanupProblem(path, s == DeleteStatus.InUse ? CleanupProblemKind.InUse : CleanupProblemKind.Denied));
        }
    }

    /// <summary>
    /// Why <paramref name="root"/> must not be measured or cleaned, or null. A planted junction
    /// at a cleanup root (say %LOCALAPPDATA%\NVIDIA\DXCache pointing at C:\ProgramData) would
    /// otherwise become the containment root itself, and the elevated cleanup would empty
    /// whatever it points at. So the root (for a single file, its folder) and every folder above
    /// it must be a real folder, not a link, at exactly the path it is named by.
    /// <paramref name="containmentRoot"/> is its final path with a trailing separator, or null
    /// when the root does not exist.
    /// </summary>
    internal static string? RefuseRoot(string root, out string? containmentRoot)
    {
        containmentRoot = null;
        string dir;
        if (File.Exists(root)) dir = Path.GetDirectoryName(Path.GetFullPath(root)) ?? "";
        else if (Directory.Exists(root)) dir = root;
        else return null;

        if (dir.Length == 0) return SafeFolder.CannotOpen;
        if (SafeFolder.Check(dir, out string? final) is { } why) return why;
        containmentRoot = WithTrailingSeparator(final!);
        return null;
    }

    private static void Skip(CleanupTarget target, string root, string why)
    {
        string line = $"Skipped {root}: {why}";
        target.SkipReason = target.SkipReason is null ? line : target.SkipReason + "\n" + line;
    }

    // ---------------------------------------------------------------- containment-checked delete
    //
    // PowerX runs elevated, and some cleanup roots (C:\Windows\Temp, the user's %TEMP%) are
    // writable by unprivileged processes. A path-based File.Delete is then open to a classic race:
    // after the folder walk, a sub-folder is swapped for a junction pointing somewhere else (e.g.
    // System32), and the elevated delete follows it. So every delete here opens the item first —
    // with FILE_FLAG_OPEN_REPARSE_POINT so a symlink is deleted as a link, never followed — asks
    // Windows where that handle really lives, and only deletes (through the same handle) when the
    // final path is still inside the cleanup root.

    private const uint DELETE = 0x00010000;
    private const uint FILE_READ_ATTRIBUTES = 0x0080;
    private const uint FILE_SHARE_ALL = 0x1 | 0x2 | 0x4;    // read | write | delete
    private const uint OPEN_EXISTING = 3;
    private const uint FILE_FLAG_BACKUP_SEMANTICS = 0x02000000;   // required to open a directory
    private const uint FILE_FLAG_OPEN_REPARSE_POINT = 0x00200000;
    private const int FileDispositionInfo = 4;
    private const int FileDispositionInfoEx = 21;
    private const uint FILE_DISPOSITION_FLAG_DELETE = 0x1;
    private const uint FILE_DISPOSITION_FLAG_POSIX_SEMANTICS = 0x2;
    private const uint FILE_DISPOSITION_FLAG_IGNORE_READONLY_ATTRIBUTE = 0x10;

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial SafeFileHandle CreateFile(string fileName, uint access, uint share, nint security,
        uint disposition, uint flags, nint template);

    [LibraryImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", SetLastError = true)]
    private static unsafe partial uint GetFinalPathNameByHandle(SafeFileHandle file, char* buffer, uint length, uint flags);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetFileInformationByHandle(SafeFileHandle file, int infoClass, ref byte info, uint size);


    private static unsafe string? FinalPath(SafeFileHandle h)
    {
        char[] buf = new char[1024];
        while (true)
        {
            uint n;
            fixed (char* b = buf) n = GetFinalPathNameByHandle(h, b, (uint)buf.Length, 0);
            if (n == 0) return null;
            if (n < buf.Length) return new string(buf, 0, (int)n);
            if (n > 32_768) return null;
            buf = new char[n + 1];
        }
    }

    internal static string WithTrailingSeparator(string p) =>
        p.EndsWith('\\') ? p : p + "\\";

    /// <summary>True when <paramref name="finalPath"/> lies strictly inside <paramref name="rootFinalWithSeparator"/>.</summary>
    internal static bool IsContained(string finalPath, string rootFinalWithSeparator) =>
        finalPath.Length > rootFinalWithSeparator.Length &&
        finalPath.StartsWith(rootFinalWithSeparator, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// <paramref name="path"/> in its \\?\ form when it is too long for a plain Win32 call.
    /// CreateFile is called directly here, not through .NET's file APIs (which add the prefix
    /// themselves), so on a default install (long paths not enabled) every item deeper than
    /// MAX_PATH failed to open: browser caches and leftover node_modules in %TEMP% were counted
    /// as "failed" on every run and never freed. The paths come from the directory walk, so they
    /// are already full and normalised, which the prefix requires.
    /// </summary>
    internal static string ExtendedLengthPath(string path)
    {
        if (path.Length < 248 || path.StartsWith(@"\\?\", StringComparison.Ordinal) ||
            path.StartsWith(@"\\.\", StringComparison.Ordinal) || !Path.IsPathFullyQualified(path))
            return path;
        return path.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;
    }

    /// <summary>
    /// <paramref name="path"/> so that Windows opens exactly the item a directory listing named.
    /// Win32 drops trailing dots and spaces from every part of a plain path and reads names such as
    /// "nul" or "aux.js" as devices, but NTFS allows such names (Git, WSL and archives make them).
    /// Opening "setup." then opened its neighbour "setup": the wrong file was deleted, or a file
    /// that should go was counted as protected on every run. The \\?\ form is taken literally.
    /// Only for full paths from a listing; one with "." or ".." parts is returned as it is.
    /// </summary>
    internal static string VerbatimPath(string path)
    {
        bool unc = path.StartsWith(@"\\", StringComparison.Ordinal);
        if (unc ? path.Length < 5 || path[2] is '?' or '.' : !IsDriveLetterPath(path)) return path;
        if (path.Contains('/')) return ExtendedLengthPath(path);
        bool literal = false;
        foreach (var part in path.Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part is "." or "..") return path;
            literal |= NeedsVerbatim(part);
        }
        if (!literal) return ExtendedLengthPath(path);
        return unc ? @"\\?\UNC\" + path[2..] : @"\\?\" + path;
    }

    /// <summary>A file or folder name that a plain Win32 path cannot address (see <see cref="VerbatimPath"/>).</summary>
    internal static bool NeedsVerbatim(string name)
    {
        if (name.Length == 0) return false;
        if (name[^1] is '.' or ' ') return true;
        int dot = name.IndexOf('.');
        string stem = (dot < 0 ? name : name[..dot]).TrimEnd(' ');
        return stem.Length switch
        {
            3 => stem.Equals("con", StringComparison.OrdinalIgnoreCase) || stem.Equals("prn", StringComparison.OrdinalIgnoreCase)
                 || stem.Equals("aux", StringComparison.OrdinalIgnoreCase) || stem.Equals("nul", StringComparison.OrdinalIgnoreCase),
            4 => (stem.StartsWith("com", StringComparison.OrdinalIgnoreCase) || stem.StartsWith("lpt", StringComparison.OrdinalIgnoreCase))
                 && stem[3] is (>= '1' and <= '9') or '\u00B9' or '\u00B2' or '\u00B3',
            _ => false,
        };
    }

    /// <summary>Delete one item through a handle that never follows a link, only when its final path is inside <paramref name="rootFinal"/>.</summary>
    internal static bool TryDeleteContained(string path, bool isDirectory, string rootFinal, out long length) =>
        TryDeleteContained(path, isDirectory, rootFinal, out length, out _);

    private const int ERROR_SHARING_VIOLATION = 32;
    private const int ERROR_LOCK_VIOLATION = 33;

    /// <summary><see cref="TryDeleteContained(string, bool, string, out long)"/>, also saying why it
    /// failed: <see cref="DeleteStatus.InUse"/> when another program holds the file open without
    /// sharing delete access (the usual reason a temp or cache file survives), otherwise
    /// <see cref="DeleteStatus.Failed"/> (denied, outside the root, gone).</summary>
    internal static bool TryDeleteContained(string path, bool isDirectory, string rootFinal, out long length, out DeleteStatus status)
    {
        length = 0;
        status = DeleteStatus.Failed;
        try
        {
            uint flags = FILE_FLAG_OPEN_REPARSE_POINT | (isDirectory ? FILE_FLAG_BACKUP_SEMANTICS : 0);
            using var h = CreateFile(VerbatimPath(path), DELETE | FILE_READ_ATTRIBUTES, FILE_SHARE_ALL, 0, OPEN_EXISTING, flags, 0);
            if (h.IsInvalid)
            {
                if (Marshal.GetLastWin32Error() is ERROR_SHARING_VIOLATION or ERROR_LOCK_VIOLATION) status = DeleteStatus.InUse;
                return false;
            }

            string? final = FinalPath(h);
            if (final is null || !IsContained(final, rootFinal)) return false;

            if (!isDirectory)
            {
                try { length = RandomAccess.GetLength(h); }
                catch (Exception)
                {
                    try { length = new FileInfo(VerbatimPath(path)).Length; } catch (Exception) { length = 0; }
                }
            }

            // FILE_DISPOSITION_INFO_EX (Windows 10 1809+): delete even when the read-only
            // attribute is set, which the plain call refuses, and unlink the name right away so
            // the empty-folder pass below can remove its parent. Fall back on older builds.
            uint dispositionEx = FILE_DISPOSITION_FLAG_DELETE | FILE_DISPOSITION_FLAG_POSIX_SEMANTICS |
                                 FILE_DISPOSITION_FLAG_IGNORE_READONLY_ATTRIBUTE;
            if (SetFileInformationByHandle(h, FileDispositionInfoEx, ref Unsafe.As<uint, byte>(ref dispositionEx), sizeof(uint)))
            {
                status = DeleteStatus.Deleted;
                return true;
            }

            byte deleteFile = 1;   // FILE_DISPOSITION_INFO { BOOLEAN DeleteFile }
            if (!SetFileInformationByHandle(h, FileDispositionInfo, ref deleteFile, 1))
            {
                if (Marshal.GetLastWin32Error() is ERROR_SHARING_VIOLATION or ERROR_LOCK_VIOLATION) status = DeleteStatus.InUse;
                length = 0;
                return false;
            }
            status = DeleteStatus.Deleted;
            return true;   // the item goes away when the handle closes
        }
        catch (Exception)
        {
            length = 0;
            return false;
        }
    }

    /// <summary>The folders below <paramref name="root"/> (links left out), or only those created
    /// or changed after <paramref name="newerThan"/>. Listed as far as they can be read: an error
    /// part way keeps the ones found.</summary>
    private static List<string> SafeDirectories(string root, DateTime? newerThan, CancellationToken ct)
    {
        var dirs = new List<string>();
        bool windows = OperatingSystem.IsWindows();
        try
        {
            foreach (var d in new FileSystemEnumerable<string>(root, (ref FileSystemEntry en) => en.ToFullPath(), Recurse)
                     {
                         ShouldIncludePredicate = (ref FileSystemEntry en) =>
                             en.IsDirectory && (newerThan is null || Newest(ref en, windows) > newerThan),
                     })
            {
                if (ct.IsCancellationRequested) break;
                dirs.Add(d);
            }
        }
        catch (Exception) { /* the root became unreadable mid-walk */ }
        return dirs;
    }
}
