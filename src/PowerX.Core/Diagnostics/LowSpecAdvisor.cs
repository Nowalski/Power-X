using System.Globalization;
using System.Runtime.InteropServices;
using PowerX.Core.Tweaks;

namespace PowerX.Core.Diagnostics;

/// <summary>The few hardware facts that decide whether a PC counts as low-spec.</summary>
public sealed record HardwareSignals
{
    /// <summary>Physical memory Windows reports (a little under what is installed); 0 when unknown.</summary>
    public required ulong TotalPhysicalBytes { get; init; }
    /// <summary>Logical processors; 0 when unknown.</summary>
    public required int LogicalProcessors { get; init; }
    /// <summary>Every internal disk is a hard drive: no SSD, and none of unknown type.</summary>
    public required bool OnlyHardDrives { get; init; }
}

/// <summary>
/// Suggests (never applies) the Potato mode profile on hardware where it actually helps: a 4 GB
/// machine, a one- or two-thread CPU, or a PC whose only internal storage is a spinning disk. The
/// thresholds are deliberately conservative so a merely mid-range PC is never told it is weak.
/// The suggestion lands in the Health check as a Low item pointing at Tweaks, where the profile
/// shows its full preview before anything changes.
/// </summary>
public static class LowSpecAdvisor
{
    /// <summary>Below this a PC is in the 4 GB class (Windows 11's minimum). Windows reports a bit
    /// less than is installed (firmware and integrated-graphics reservations), so 6 GiB is the
    /// cut-off rather than exactly 4.</summary>
    public const ulong LowMemoryBytes = 6UL * 1024 * 1024 * 1024;

    /// <summary>At or below this many logical processors the CPU counts as weak.</summary>
    public const int FewLogicalProcessors = 2;

    public const string ProfileId = "lowspec";
    public const string SearchIndexingTweakId = "performance.disable-search-indexing";

    /// <summary>The plain-language reasons this PC counts as low-spec; empty when it does not
    /// (or when nothing is known).</summary>
    public static IReadOnlyList<string> Reasons(HardwareSignals s)
    {
        var list = new List<string>();
        if (s.TotalPhysicalBytes > 0 && s.TotalPhysicalBytes < LowMemoryBytes)
            list.Add(string.Create(CultureInfo.InvariantCulture,
                $"{s.TotalPhysicalBytes / (1024.0 * 1024 * 1024):0.#} GB of memory"));
        if (s.LogicalProcessors > 0 && s.LogicalProcessors <= FewLogicalProcessors)
            list.Add($"{s.LogicalProcessors} logical processor{(s.LogicalProcessors == 1 ? "" : "s")}");
        if (s.OnlyHardDrives)
            list.Add("only hard-drive storage");
        return list;
    }

    /// <summary>
    /// True when the PC's internal storage is all spinning disks. USB disks are ignored (they are
    /// not where Windows runs from), and any SSD, SCM or unknown-type disk means false, so an
    /// unreadable media type never produces the suggestion.
    /// </summary>
    public static bool OnlyHardDrives(IEnumerable<PhysicalDiskInfo> disks)
    {
        var internalDisks = disks.Where(d => !string.Equals(d.BusType, "USB", StringComparison.OrdinalIgnoreCase)).ToList();
        return internalDisks.Count > 0 && internalDisks.All(d => d.MediaType == "HDD");
    }

    /// <summary>
    /// The Health check item for this PC, or null when the hardware is not low-spec or every
    /// Potato mode change that applies here is already on. <paramref name="states"/> maps tweak
    /// ids to their current state; ids missing from it are treated as not applicable.
    /// </summary>
    public static Recommendation? Suggest(HardwareSignals signals, IReadOnlyDictionary<string, TweakState> states)
    {
        var reasons = Reasons(signals);
        if (reasons.Count == 0) return null;

        var profile = Profiles.All.FirstOrDefault(p => p.Id == ProfileId);
        if (profile is null) return null;

        var relevant = profile.TweakIds
            .Where(id => states.TryGetValue(id, out var st) && st != TweakState.NotApplicable)
            .ToList();
        int pending = relevant.Count(id => states[id] != TweakState.Applied);

        bool indexingPending = signals.OnlyHardDrives
            && states.TryGetValue(SearchIndexingTweakId, out var idx)
            && idx is not TweakState.Applied and not TweakState.NotApplicable;

        if (pending == 0 && !indexingPending) return null;

        string detail = $"This PC has {Join(reasons)}.";
        if (pending > 0)
            detail += $" Potato mode turns off the visual effects and background work that cost the most on slow hardware; {pending} of its {relevant.Count} changes {(pending == 1 ? "is" : "are")} not applied. It shows every change before applying, and each one can be undone.";
        if (indexingPending)
            detail += " On a hard drive, turning off Windows Search indexing is the biggest single win, at the cost of slower file search in Explorer.";

        return new Recommendation
        {
            Category = "Tweaks",
            Title = pending > 0 ? "This PC looks low-spec: Potato mode could help" : "This PC runs on a hard drive: search indexing is still on",
            Detail = detail,
            Impact = RecommendationImpact.Low,
            NavigateTag = "tweaks",
            NavigateLabel = "Open Tweaks",
        };
    }

    /// <summary>The live signals for this PC. Best-effort: anything unreadable comes back as
    /// unknown, which never triggers a suggestion.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    public static HardwareSignals Detect()
    {
        var mem = new Interop.Kernel32.MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<Interop.Kernel32.MEMORYSTATUSEX>() };
        ulong total = Interop.Kernel32.GlobalMemoryStatusEx(ref mem) ? mem.ullTotalPhys : 0;
        return new HardwareSignals
        {
            TotalPhysicalBytes = total,
            LogicalProcessors = Environment.ProcessorCount,
            OnlyHardDrives = OnlyHardDrives(StorageInfo.PhysicalDisks()),
        };
    }

    private static string Join(IReadOnlyList<string> parts) => parts.Count switch
    {
        1 => parts[0],
        2 => $"{parts[0]} and {parts[1]}",
        _ => string.Join(", ", parts.Take(parts.Count - 1)) + " and " + parts[^1],
    };
}
