using System.Runtime.Versioning;
using PowerX.Core.Diagnostics.Crash;
using PowerX.Core.Startup;
using PowerX.Core.Telemetry;
using PowerX.Core.Tweaks;

namespace PowerX.Core.Diagnostics;

public enum RecommendationImpact { High, Medium, Low }

/// <summary>One finding from a health check, pointing at the page that can act on it. PowerX never
/// applies anything from here itself — every recommendation is "go look at this page".</summary>
public sealed record Recommendation
{
    public required string Category { get; init; }
    public required string Title { get; init; }
    public required string Detail { get; init; }
    public required RecommendationImpact Impact { get; init; }
    /// <summary>The nav tag of the page that addresses this, e.g. "tools", "drivers".</summary>
    public string? NavigateTag { get; init; }
    public string? NavigateLabel { get; init; }
}

public sealed record HealthReport
{
    public required DateTimeOffset When { get; init; }
    public required IReadOnlyList<Recommendation> Items { get; init; }
    public required bool Deep { get; init; }
    /// <summary>Checks that could not be run, by name ("firewall", "hosts file"). Nothing is
    /// known about those, so an empty list of items does not mean they passed.</summary>
    public IReadOnlyList<string> NotChecked { get; init; } = [];

    public int High => Items.Count(i => i.Impact == RecommendationImpact.High);
    public int Medium => Items.Count(i => i.Impact == RecommendationImpact.Medium);
    public int Low => Items.Count(i => i.Impact == RecommendationImpact.Low);

    /// <summary>A rough 0-100 sense of how much is outstanding — not a score to chase, just
    /// something to watch trend over time.</summary>
    public int Score => Math.Clamp(100 - High * 14 - Medium * 6 - Low * 2, 0, 100);
}

/// <summary>
/// Runs the checks PowerX already knows how to make (pending restart, driver age, battery wear,
/// boot slowdowns, firewall, event-log errors, disk space and health, crashes, broken startup
/// entries, unapplied recommended tweaks, antivirus status, System Protection, the hosts file, hijacked
/// autostart locations (Winlogon, IFEO debuggers, AppInit_DLLs), low-spec hardware)
/// and turns them into one prioritised
/// list. Every item just points at the existing page that handles it — this page never changes
/// anything by itself. Each check is independent and best-effort: one failing does not blank the
/// rest of the report.
/// </summary>
[SupportedOSPlatform("windows")]
public static class HealthCheck
{
    private static Recommendation R(string category, string title, string detail, RecommendationImpact impact, string? tag = null, string? label = null)
        => new() { Category = category, Title = title, Detail = detail, Impact = impact, NavigateTag = tag, NavigateLabel = label ?? "Go to page" };

    /// <summary><paramref name="deep"/> additionally runs the component-store (WinSxS) analysis,
    /// which calls DISM and can take up to a minute — skipped by default.</summary>
    public static async Task<HealthReport> ScanAsync(bool deep = false, CancellationToken ct = default)
    {
        // Every check is independent Win32/WMI/COM/process-spawn work (the battery check alone
        // shells out to powercfg) that touches nothing another check touches, so they run
        // concurrently on the thread pool instead of one after another — on a machine with a
        // decent-sized driver/task/event-log inventory this is the difference between a scan that
        // takes a couple of seconds and one that takes well under one, since the slowest single
        // check (rather than the sum of all of them) sets the pace. One check failing never blanks
        // the rest: each runs in its own try/catch and contributes nothing on failure.
        // Parts of a check that could not be read while the rest of it could.
        var gaps = new System.Collections.Concurrent.ConcurrentQueue<string>();
        (string Name, Func<List<Recommendation>> Run)[] checks =
        [
            ("pending restart", CheckRestart), ("antivirus", CheckSecurity), ("System Protection", CheckRestoreProtection),
            ("firewall", () => FirewallItems(FirewallRules.ProfileState(), FirewallRules.ReadRules(), gaps)),
            ("disk space and health", () => CheckStorage(gaps)), ("startup entries", CheckStartup),
            ("scheduled tasks", CheckScheduledTasks), ("drivers", () => DriverItems(DriverInventory.ReadWithStatus(), gaps)), ("battery", () => CheckBattery(ct)),
            ("event log", () => EventItems(EventLogBrowser.ReadWithGaps(TimeSpan.FromDays(7), includeWarnings: false), gaps)),
            ("crashes", () => CheckCrashes(gaps)), ("tweaks", () => CheckTweaks(gaps)),
            ("hosts file", () => HostsItems(HostsFile.Read())),
            ("autostart locations", () =>
            {
                var report = AutostartHijacks.Read();
                if (report.Errors.Count > 0) gaps.Enqueue("some autostart locations");
                return AutostartItems(report);
            }),
        ];

        var results = await Task.WhenAll(checks.Select(check => Task.Run(() => Safe(check.Run), ct)));
        var items = results.SelectMany(r => r ?? []).ToList();
        var notChecked = checks.Where((_, i) => results[i] is null).Select(c => c.Name)
            .Concat(gaps.Order(StringComparer.OrdinalIgnoreCase)).ToList();

        if (deep && DismGate.IsBusy)
        {
            // A repair or WinSxS cleanup has DISM. Waiting for it could hold the whole health
            // check for half an hour, and running a second DISM next to it is what the gate is
            // there to prevent, so this one check is left out and the report says so.
            items.Add(R("Storage", "Component store not checked",
                "Another DISM operation (a repair or a WinSxS cleanup) was running. Run the deep scan again when it has finished.",
                RecommendationImpact.Low, "repair", "Open Repair"));
        }
        else if (deep)
        {
            try
            {
                var store = await ComponentStore.AnalyzeAsync(ct);
                if (store.Error is not null) notChecked.Add("component store");
                else if (store.CleanupRecommended)
                    items.Add(R("Storage", $"Component store cleanup recommended ({Bytes((ulong)store.PotentialSavingsBytes)} reclaimable)",
                        "Windows itself flags this as worth doing.", RecommendationImpact.Low, "cleanup", "Open Cleanup"));
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception) { notChecked.Add("component store"); }
        }

        var ordered = items
            .OrderBy(i => i.Impact)
            .ThenBy(i => i.Category, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new HealthReport { When = DateTimeOffset.Now, Items = ordered, Deep = deep, NotChecked = notChecked };
    }

    /// <summary>The check's items, or null when it could not run. Internal for tests.</summary>
    internal static List<Recommendation>? Safe(Func<List<Recommendation>> check)
    {
        try { return check(); }
        catch (Exception) { return null; }
    }

    /// <summary>Thrown by a check whose source answered "could not read" instead of throwing.</summary>
    private static InvalidOperationException Unread() => new("Could not be read.");

    private static List<Recommendation> CheckRestart()
    {
        var list = new List<Recommendation>();
        var pending = PendingReboot.Check();
        if (pending.Pending)
            list.Add(R("Restart", "A restart is pending", pending.Reasons.FirstOrDefault() ?? "Windows is waiting on a restart.",
                RecommendationImpact.High, "tools", "Open Tools"));
        return list;
    }

    private static List<Recommendation> CheckSecurity()
    {
        var list = new List<Recommendation>();
        var status = Defender.Status();
        if (status.Mode == DefenderMode.NotAvailable && status.OtherAntivirus is null) throw Unread();
        if (status.Unprotected)
            list.Add(R("Security", "No active real-time antivirus", "Nothing is watching for malware in real time right now.",
                RecommendationImpact.High, "security", "Open Security"));
        return list;
    }

    private static List<Recommendation> CheckRestoreProtection()
    {
        var list = new List<Recommendation>();
        if (RestoreProtectionItem(SystemRestore.IsConfigured(), SystemRestore.IsEnabled()) is { } item)
            list.Add(item);
        return list;
    }

    /// <summary>The System Protection item, or null. <paramref name="configured"/> false means the
    /// machine has no System Restore configuration at all (Windows Server, some trimmed images),
    /// where "turn it on" is not advice anyone can follow, so nothing is reported.</summary>
    internal static Recommendation? RestoreProtectionItem(bool configured, bool enabled)
        => configured && !enabled
            ? R("Safety", "System Protection is off",
                "Without it Windows keeps no restore points, so there is nothing to roll back to if a driver, an update or a change goes wrong, and \"create a restore point first\" before a profile cannot work. Creating a restore point from Tools turns it on for the system drive.",
                RecommendationImpact.Medium, "tools", "Open Tools")
            : null;

    /// <summary>The hosts-file items: a hijacked well-known site or a blocked security vendor
    /// (High), blocked Windows Update / Defender / activation (Medium). A plain ad- or
    /// telemetry-block list reports nothing. Internal for tests.</summary>
    internal static List<Recommendation> HostsItems(HostsReport hosts)
    {
        if (!hosts.Readable) throw Unread();
        var list = new List<Recommendation>();
        void Add(HostsFindingKind kind, string one, string many, string why, RecommendationImpact impact)
        {
            // One per name: a list that blocks a site for IPv4 and again for IPv6 (0.0.0.0 and ::)
            // counted it as two services.
            var found = hosts.Findings.Where(f => f.Kind == kind)
                .DistinctBy(f => f.Entry.Host, StringComparer.OrdinalIgnoreCase).ToList();
            if (found.Count == 0) return;
            string title = found.Count == 1 ? one : string.Format(System.Globalization.CultureInfo.InvariantCulture, many, found.Count);
            string examples = string.Join(" ", found.Take(3).Select(HostsFile.Describe));
            if (found.Count > 3) examples += $" And {found.Count - 3} more.";
            list.Add(R("Security", title, why + " " + examples, impact, "tools", "Open Tools"));
        }
        Add(HostsFindingKind.Redirect, "The hosts file sends a well-known site elsewhere",
            "The hosts file sends {0} well-known sites elsewhere",
            "Malware and phishing kits do this to fake a login page. If you did not add these lines yourself, remove them (Tools > Hosts file) and run a Defender scan.",
            RecommendationImpact.High);
        Add(HostsFindingKind.SecurityBlocked, "The hosts file blocks a security service",
            "The hosts file blocks {0} security services",
            "Malware blocks antivirus and scanner sites so they cannot update or be downloaded. If you did not add these lines yourself, remove them and run a Defender scan.",
            RecommendationImpact.High);
        Add(HostsFindingKind.UpdatesBlocked, "The hosts file blocks Windows Update",
            "The hosts file blocks {0} Windows Update or activation addresses",
            "Updates, Defender definitions or activation can fail while these lines are there. Some privacy tools add them; remove them if updates are failing.",
            RecommendationImpact.Medium);
        return list;
    }

    /// <summary>The autostart-hijack items: one per finding that is worth acting on (High or
    /// Medium). Low findings (Process Explorer replacing Task Manager, a privacy tool blocking a
    /// telemetry program, a switched-off AppInit list) are left to <c>powerx autoruns</c>.
    /// Internal for tests.</summary>
    internal static List<Recommendation> AutostartItems(AutostartHijackReport report) =>
        report.Findings
            .Where(f => f.Severity != RecommendationImpact.Low)
            .Select(f => R("Security", f.Title, f.Explanation + $" ({f.Location}, value {f.ValueName}: {f.Value})",
                f.Severity, "security", "Open Security"))
            .ToList();

    /// <summary>The firewall items. A half that could not be read is named in
    /// <paramref name="gaps"/>; throws when neither could. Internal for tests.</summary>
    internal static List<Recommendation> FirewallItems(FirewallProfileState state,
        ProviderResult<IReadOnlyList<FirewallRule>> rules, System.Collections.Concurrent.ConcurrentQueue<string> gaps)
    {
        if (!state.Known && !rules.HasValue) throw Unread();
        var list = new List<Recommendation>();
        if (!state.Known) gaps.Enqueue("whether the firewall is on");
        else if (state.AnyOff)
            list.Add(R("Firewall", "Firewall is off for a network profile",
                "At least one Windows Firewall profile (domain, private or public) is turned off.",
                RecommendationImpact.High, "firewall", "Open Firewall"));

        // An unread rule list counted as zero rules to review.
        if (!rules.HasValue) gaps.Enqueue("the firewall rules");
        else if (rules.Quality == ProviderQuality.Approximate) gaps.Enqueue("some firewall rules");

        int review = rules.Value?.Count(r => r.WorthReviewing) ?? 0;
        if (review > 0)
            list.Add(R("Firewall", $"{review} broad inbound rule{(review == 1 ? "" : "s")} worth a look",
                "An enabled rule allows any program in over the public network on a specific port.",
                RecommendationImpact.Medium, "firewall", "Open Firewall"));
        return list;
    }

    private static List<Recommendation> CheckStorage(System.Collections.Concurrent.ConcurrentQueue<string> gaps)
    {
        var list = new List<Recommendation>();
        var volumes = StorageInfo.Volumes();
        // Every PC has both, so an empty answer is a failed read.
        if (volumes.Count == 0) gaps.Enqueue("disk space");
        foreach (var v in volumes)
        {
            if (v.UsedPercent >= 95)
                list.Add(R("Storage", $"Drive {v.Drive} is almost full", $"{v.UsedPercent:0}% used, {Bytes(v.FreeBytes)} free.",
                    RecommendationImpact.High, "storage", "Open Storage explorer"));
            else if (v.UsedPercent >= 90)
                list.Add(R("Storage", $"Drive {v.Drive} is nearly full", $"{v.UsedPercent:0}% used, {Bytes(v.FreeBytes)} free.",
                    RecommendationImpact.Medium, "storage", "Open Storage explorer"));
        }
        var disks = StorageInfo.PhysicalDisks();
        if (disks.Count == 0) gaps.Enqueue("disk health");
        foreach (var d in disks)
            if (d.Health is "Warning" or "Unhealthy")
                list.Add(R("Storage", $"{d.Name} reports {d.Health.ToLowerInvariant()} health",
                    "Back up what matters from this disk and consider replacing it.",
                    RecommendationImpact.High, "tools", "Open Tools"));
        return list;
    }

    private static List<Recommendation> CheckStartup()
    {
        var list = new List<Recommendation>();
        var entries = StartupProvider.Enumerate();
        int broken = entries.Count(e => e.Broken);
        if (broken > 0)
            list.Add(R("Startup", $"{broken} startup entr{(broken == 1 ? "y points" : "ies point")} at missing programs",
                "Left behind by an app that was removed without cleaning up after itself. Safe to remove.",
                RecommendationImpact.Low, "startup", "Open Startup"));

        var (boot, bootItems) = BootPerformance.Read();
        if (boot is { Degraded: true })
            list.Add(R("Startup", "Your last boot was slower than usual", "Windows itself flagged this boot as degraded.",
                RecommendationImpact.Medium, "startup", "Open Startup"));
        int highImpact = bootItems.Count(b => b.Impact == StartupImpact.High);
        if (highImpact > 0)
            list.Add(R("Startup", $"{highImpact} startup app{(highImpact == 1 ? "" : "s")} measured as high boot impact",
                "Consider disabling or delaying the slowest ones.",
                RecommendationImpact.Low, "startup", "Open Startup"));
        return list;
    }

    private static List<Recommendation> CheckScheduledTasks()
    {
        var list = new List<Recommendation>();
        var tasks = TaskInventory.Enumerate();
        if (tasks.Count == 0) throw Unread();   // Windows always has some
        int telemetry = tasks.Count(t => t.Stance == TaskStance.Telemetry && t.Enabled);
        if (telemetry > 0)
            list.Add(R("Scheduled tasks", $"{telemetry} telemetry task{(telemetry == 1 ? "" : "s")} enabled",
                "Reporting tasks you can safely turn off if you would rather they didn't run.",
                RecommendationImpact.Low, "tasks", "Open Scheduled tasks"));
        return list;
    }

    /// <summary>The driver items; throws when the list could not be read. Internal for tests.</summary>
    internal static List<Recommendation> DriverItems(ProviderResult<IReadOnlyList<DriverEntry>> read,
        System.Collections.Concurrent.ConcurrentQueue<string> gaps)
    {
        var drivers = read.Value ?? [];
        if (drivers.Count == 0) throw Unread();   // an empty list means the query failed
        if (read.Quality == ProviderQuality.Approximate) gaps.Enqueue("some drivers");
        var list = new List<Recommendation>();
        int veryOld = drivers.Count(d => d.Age == DriverAge.VeryOld);
        int unsigned = drivers.Count(d => d.Unsigned);
        if (veryOld > 0)
            list.Add(R("Drivers", $"{veryOld} driver{(veryOld == 1 ? " is" : "s are")} five years old or more",
                "Worth checking the vendor for a newer version.", RecommendationImpact.Medium, "drivers", "Open Drivers"));
        if (unsigned > 0)
            list.Add(R("Drivers", $"{unsigned} unsigned driver{(unsigned == 1 ? "" : "s")}",
                "Not necessarily a problem, but worth knowing what they are.",
                RecommendationImpact.Low, "drivers", "Open Drivers"));
        return list;
    }

    private static List<Recommendation> CheckBattery(CancellationToken ct)
    {
        var list = new List<Recommendation>();
        var battery = BatteryHealth.ReadAsync(ct).GetAwaiter().GetResult();
        if (battery.HasBattery && battery.Error is not null) throw Unread();
        if (battery.HasBattery && battery.WearPercent >= 50)
            list.Add(R("Battery", $"Battery health is poor ({battery.WearPercent}% capacity lost)",
                "Runtime on battery will be noticeably shorter than when it was new.",
                RecommendationImpact.Medium, "tools", "Open Tools"));
        else if (battery.HasBattery && battery.WearPercent >= 30)
            list.Add(R("Battery", $"Battery is wearing ({battery.WearPercent}% capacity lost)",
                "Normal for an older laptop, worth knowing about.", RecommendationImpact.Low, "tools", "Open Tools"));
        return list;
    }

    /// <summary>The event-log item. A log that could not be read is named in
    /// <paramref name="gaps"/>; throws when the System log, where critical events land, gave
    /// nothing at all. Internal for tests.</summary>
    internal static List<Recommendation> EventItems(EventReading reading,
        System.Collections.Concurrent.ConcurrentQueue<string> gaps)
    {
        if (reading.Unreadable.Contains("System") && reading.Groups.All(g => g.Log != "System")) throw Unread();
        foreach (var log in reading.Unreadable) gaps.Enqueue($"the {log} event log");
        return CriticalEventsItem(reading.Groups) is { } item ? [item] : [];
    }

    private static List<Recommendation> CheckCrashes(System.Collections.Concurrent.ConcurrentQueue<string> gaps)
    {
        const int max = 20;
        var scan = CrashScanner.ScanWithGaps(new CrashScanner.ScanOptions { Window = TimeSpan.FromDays(7), Max = max });
        return CrashItems(scan, max, gaps);
    }

    /// <summary>The crash item. With a source unread and nothing found, that is "not checked",
    /// not "no crashes". Internal for tests.</summary>
    internal static List<Recommendation> CrashItems(CrashScan scan, int max,
        System.Collections.Concurrent.ConcurrentQueue<string> gaps)
    {
        if (scan.Unreadable.Count > 0)
        {
            if (scan.Insights.Count == 0) throw Unread();
            gaps.Enqueue("part of the crash history");
        }
        return CrashesItem(scan.Insights.Count, max) is { } item ? [item] : [];
    }

    /// <summary>The critical-events item, or null. The groups are one per source and id, so the
    /// number of events is the sum of their counts: counting groups said "1 critical event" for
    /// a week with twelve Kernel-Power 41 restarts.</summary>
    internal static Recommendation? CriticalEventsItem(IEnumerable<EventGroup> groups)
    {
        int critical = groups.Where(g => g.Level == EventLevel2.Critical).Sum(g => g.Count);
        return critical > 0
            ? R("Event log", $"{critical} critical event{(critical == 1 ? "" : "s")} in the last 7 days",
                "Often an unexpected shutdown or a serious driver fault.", RecommendationImpact.Medium, "events", "Open Event log")
            : null;
    }

    /// <summary>The crashes item, or null ("1 crash or hang", "3 crashes or hangs").</summary>
    /// <param name="limit">Where the scan stopped counting: reaching it means "or more".</param>
    internal static Recommendation? CrashesItem(int count, int limit = int.MaxValue)
        => count > 0
            ? R("Crashes", $"{count}{(count >= limit ? " or more" : "")} {(count == 1 ? "crash or hang" : "crashes or hangs")} in the last 7 days",
                "See Crash insights for what Windows recorded about each one.",
                RecommendationImpact.Medium, "crashes", "Open Crash insights")
            : null;

    /// <summary>Whether a recommended tweak in this state is still to do. A value of the user's
    /// own counts (applying would change it); one that could not be read does not. Home and the
    /// health check share this, so they cannot disagree.</summary>
    public static bool IsOutstanding(TweakState state) => state is TweakState.Default or TweakState.Custom;

    private static List<Recommendation> CheckTweaks(System.Collections.Concurrent.ConcurrentQueue<string> gaps)
    {
        var list = new List<Recommendation>();
        var engine = new TweakEngine(TweakCatalog.Default);
        var all = engine.GetAllStatus();
        int missing = all.Count(s => s.Definition.Recommended && IsOutstanding(s.State));
        if (all.Any(s => s.Definition.Recommended && s.State == TweakState.Unknown)) gaps.Enqueue("some recommended tweaks");
        if (missing > 0)
            list.Add(R("Tweaks", $"{missing} recommended tweak{(missing == 1 ? " is" : "s are")} not applied",
                "Conservative, broadly safe changes you have not turned on yet.", RecommendationImpact.Low, "tweaks", "Open Tweaks"));

        // Potato mode is only suggested where the hardware is genuinely weak; see LowSpecAdvisor.
        var states = all.ToDictionary(s => s.Definition.Id, s => s.State, StringComparer.Ordinal);
        if (LowSpecAdvisor.Suggest(LowSpecAdvisor.Detect(), states) is { } lowSpec)
            list.Add(lowSpec);
        return list;
    }

    private static string Bytes(ulong b)
    {
        string[] u = ["B", "KB", "MB", "GB", "TB"];
        double v = b; int k = 0;
        while (v >= 1024 && k < u.Length - 1) { v /= 1024; k++; }
        return k <= 1 ? $"{v:0} {u[k]}" : $"{v:0.0} {u[k]}";
    }
}
