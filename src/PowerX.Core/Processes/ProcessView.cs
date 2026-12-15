namespace PowerX.Core.Processes;

/// <summary>Which part of the Processes list a process is shown in.</summary>
public enum ProcessSection
{
    /// <summary>Has a window on the desktop that the user can switch to.</summary>
    Apps,
    /// <summary>Everything else that isn't part of Windows itself: services, helpers, tray tools.</summary>
    Background,
    /// <summary>Windows' own processes.</summary>
    Windows,
}

public enum ProcessViewKind
{
    /// <summary>A section heading ("Apps (4)").</summary>
    Section,
    /// <summary>One top-level entry: a single process, or several processes with the same name.</summary>
    Item,
    /// <summary>One process inside an expanded group.</summary>
    Child,
}

/// <summary>
/// One line of the Processes list. A group's figures are the sums of its processes; for a
/// section heading only <see cref="Count"/> and <see cref="Name"/> mean anything.
/// </summary>
public sealed record ProcessViewItem
{
    public required ProcessViewKind Kind { get; init; }

    /// <summary>Stable identity across refreshes: "s:Apps", "n:chrome.exe" for a top-level entry
    /// (single or grouped, so it keeps its place when a second copy starts), "p:1234" for a
    /// process inside a group or for any process when grouping is off.</summary>
    public required string Key { get; init; }

    public required string Name { get; init; }
    public required ProcessSection Section { get; init; }

    /// <summary>Processes this line stands for (1 for a single process, the group size for a
    /// group, the number of entries for a section).</summary>
    public int Count { get; init; } = 1;

    /// <summary>The process's PID for a single process or a child; for a group, its lowest PID
    /// (usually the first one started); 0 for a section.</summary>
    public int Pid { get; init; }

    /// <summary>Every PID this line stands for (empty for a section).</summary>
    public IReadOnlyList<int> Pids { get; init; } = [];

    public bool IsGroup => Kind == ProcessViewKind.Item && Count > 1;
    public bool IsExpanded { get; init; }

    public double CpuPercent { get; init; }
    public ulong WorkingSetBytes { get; init; }
    public ulong PrivateBytes { get; init; }
    public double IoBytesPerSec { get; init; }
    public int ThreadCount { get; init; }
}

/// <summary>Options for <see cref="ProcessView.Build"/>.</summary>
public sealed record ProcessViewOptions
{
    /// <summary>Text to match against the name, or the start of the PID when it is all digits.</summary>
    public string Filter { get; init; } = "";

    /// <summary>Put processes with the same name under one expandable line.</summary>
    public bool Group { get; init; } = true;

    /// <summary>Split the list into Apps, Background and Windows sections.</summary>
    public bool Sections { get; init; } = true;

    /// <summary>Column key: name, pid, cpu, mem, io, thr.</summary>
    public string SortKey { get; init; } = "cpu";
    public bool SortDescending { get; init; } = true;

    /// <summary>Top-level names whose processes are listed under them.</summary>
    public IReadOnlySet<string> Expanded { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Sections whose entries are hidden.</summary>
    public IReadOnlySet<ProcessSection> Collapsed { get; init; } = new HashSet<ProcessSection>();

    /// <summary>PIDs that own a visible top-level window.</summary>
    public IReadOnlySet<int> Windowed { get; init; } = new HashSet<int>();

    /// <summary>
    /// When set, the list keeps this order (keys mapped to their position last time) instead of
    /// sorting: lines already on screen stay where they are while their figures keep updating,
    /// and anything new goes after them in sort order. The Processes page holds the order while
    /// the pointer is over the list, so a row never moves out from under the cursor.
    /// </summary>
    public IReadOnlyDictionary<string, int>? HeldOrder { get; init; }
}

/// <summary>
/// Turns a process snapshot into the lines the Processes page shows: filtered, split into
/// sections, grouped by name and sorted. Pure and UI-free, so it is tested on its own.
/// </summary>
public static class ProcessView
{
    // Windows' own user-mode processes, by image name. The Windows section is for these only:
    // a third-party service in session 0 is still Background, as in Task Manager.
    private static readonly HashSet<string> WindowsNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "System", "System Idle Process", "Idle", "Registry", "Secure System", "Memory Compression",
        "smss.exe", "csrss.exe", "wininit.exe", "winlogon.exe", "services.exe", "lsass.exe", "lsaiso.exe",
        "svchost.exe", "dwm.exe", "fontdrvhost.exe", "explorer.exe", "sihost.exe", "ctfmon.exe",
        "taskhostw.exe", "RuntimeBroker.exe", "dllhost.exe", "conhost.exe", "spoolsv.exe",
        "SearchIndexer.exe", "SearchHost.exe", "SearchProtocolHost.exe", "SearchFilterHost.exe",
        "StartMenuExperienceHost.exe", "ShellExperienceHost.exe", "ShellHost.exe", "TextInputHost.exe",
        "ApplicationFrameHost.exe", "SystemSettingsBroker.exe", "WmiPrvSE.exe", "WUDFHost.exe",
        "audiodg.exe", "MsMpEng.exe", "NisSrv.exe", "SecurityHealthService.exe", "SecurityHealthSystray.exe",
        "smartscreen.exe", "LsaIso.exe", "MpDefenderCoreService.exe", "wlanext.exe", "dasHost.exe",
        "unsecapp.exe", "WidgetService.exe", "Widgets.exe", "PhoneExperienceHost.exe", "backgroundTaskHost.exe",
        "UserOOBEBroker.exe", "LockApp.exe", "CompPkgSrv.exe", "TiWorker.exe", "TrustedInstaller.exe",
        "MoUsoCoreWorker.exe", "usocoreworker.exe", "sppsvc.exe", "VSSVC.exe", "msdtc.exe",
        "SgrmBroker.exe", "WerFault.exe", "wermgr.exe", "CrossDeviceService.exe", "AggregatorHost.exe",
    };

    // Processes that host other programs' windows; owning a window does not make them an app.
    private static readonly HashSet<string> HostNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer.exe", "ApplicationFrameHost.exe", "dwm.exe", "csrss.exe", "TextInputHost.exe",
        "ShellExperienceHost.exe", "StartMenuExperienceHost.exe", "SearchHost.exe", "LockApp.exe",
    };

    /// <summary>The section a process goes in by itself. A name group goes in Apps when any of
    /// its processes would (Chrome's window belongs to one of its many processes).</summary>
    public static ProcessSection SectionOf(ProcessInfo p, bool hasWindow)
    {
        if (hasWindow && !HostNames.Contains(p.Name)) return ProcessSection.Apps;
        if (WindowsNames.Contains(p.Name) || p.Pid is 0 or 4) return ProcessSection.Windows;
        return ProcessSection.Background;
    }

    public static IReadOnlyList<ProcessViewItem> Build(ProcessSnapshot snapshot, ProcessViewOptions o)
    {
        string filter = o.Filter.Trim();
        bool digits = filter.Length > 0 && filter.All(char.IsAsciiDigit);

        var matching = new List<ProcessInfo>();
        foreach (var p in snapshot.Processes)
        {
            if (p.Pid <= 0) continue;
            if (filter.Length > 0 &&
                !p.Name.Contains(filter, StringComparison.OrdinalIgnoreCase) &&
                !(digits && p.Pid.ToString(System.Globalization.CultureInfo.InvariantCulture).StartsWith(filter, StringComparison.Ordinal)))
                continue;
            matching.Add(p);
        }

        // Top-level entries: one per name when grouping, else one per process.
        var entries = new List<Entry>();
        if (o.Group)
        {
            foreach (var g in matching.GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
                entries.Add(new Entry("n:" + g.Key, g.First().Name, [.. g]));
        }
        else
        {
            foreach (var p in matching) entries.Add(new Entry("p:" + p.Pid, p.Name, [p]));
        }

        foreach (var e in entries)
        {
            e.Section = o.Sections
                ? e.Members.Select(p => SectionOf(p, o.Windowed.Contains(p.Pid))).Min()   // Apps < Background < Windows
                : ProcessSection.Apps;
            e.Item = Aggregate(e, o.Expanded.Contains(e.Name) && e.Members.Count > 1);
        }

        var entryOrder = ItemOrder(o.SortKey, o.SortDescending, o.HeldOrder);
        var result = new List<ProcessViewItem>(entries.Count + 8);
        ProcessSection[] sections = o.Sections
            ? [ProcessSection.Apps, ProcessSection.Background, ProcessSection.Windows]
            : [ProcessSection.Apps];
        foreach (var section in sections)
        {
            var inSection = entries.Where(e => e.Section == section).ToList();
            if (inSection.Count == 0) continue;
            inSection.Sort((a, b) => entryOrder(a.Item!, b.Item!));

            bool collapsed = o.Sections && o.Collapsed.Contains(section);
            if (o.Sections)
            {
                result.Add(new ProcessViewItem
                {
                    Kind = ProcessViewKind.Section,
                    Key = "s:" + section,
                    Name = SectionTitle(section),
                    Section = section,
                    Count = inSection.Count,
                    IsExpanded = !collapsed,
                });
            }
            if (collapsed) continue;

            foreach (var e in inSection)
            {
                result.Add(e.Item!);
                if (!e.Item!.IsExpanded) continue;
                var children = e.Members.Select(p => ChildItem(p, section)).ToList();
                children.Sort(entryOrder);
                result.AddRange(children);
            }
        }
        return result;
    }

    public static string SectionTitle(ProcessSection s) => s switch
    {
        ProcessSection.Apps => "Apps",
        ProcessSection.Background => "Background processes",
        _ => "Windows processes",
    };

    private sealed class Entry(string key, string name, List<ProcessInfo> members)
    {
        public string Key { get; } = key;
        public string Name { get; } = name;
        public List<ProcessInfo> Members { get; } = members;
        public ProcessSection Section { get; set; }
        public ProcessViewItem? Item { get; set; }
    }

    private static ProcessViewItem Aggregate(Entry e, bool expanded)
    {
        double cpu = 0, io = 0;
        ulong ws = 0, priv = 0;
        int thr = 0;
        foreach (var p in e.Members)
        {
            cpu += p.CpuPercent;
            io += p.IoBytesPerSec;
            ws += p.WorkingSetBytes;
            priv += p.PrivateBytes;
            thr += p.ThreadCount;
        }
        return new ProcessViewItem
        {
            Kind = ProcessViewKind.Item,
            Key = e.Key,
            Name = e.Name,
            Section = e.Section,
            Count = e.Members.Count,
            Pid = e.Members.Min(p => p.Pid),
            Pids = [.. e.Members.Select(p => p.Pid).Order()],
            IsExpanded = expanded,
            CpuPercent = Math.Min(100, cpu),
            WorkingSetBytes = ws,
            PrivateBytes = priv,
            IoBytesPerSec = io,
            ThreadCount = thr,
        };
    }

    private static ProcessViewItem ChildItem(ProcessInfo p, ProcessSection section) => new()
    {
        Kind = ProcessViewKind.Child,
        Key = "p:" + p.Pid,
        Name = p.Name,
        Section = section,
        Pid = p.Pid,
        Pids = [p.Pid],
        CpuPercent = p.CpuPercent,
        WorkingSetBytes = p.WorkingSetBytes,
        PrivateBytes = p.PrivateBytes,
        IoBytesPerSec = p.IoBytesPerSec,
        ThreadCount = p.ThreadCount,
    };

    /// <summary>The CPU figure as shown: one decimal, and anything under 0.05% is idle. Sorting
    /// on it keeps the many idle processes in a steady order instead of shuffling on noise.</summary>
    public static double ShownCpu(double cpu) => cpu < 0.05 ? 0 : Math.Round(cpu, 1);

    /// <summary>
    /// The order for top-level lines. Always a total order (the key breaks ties), since List.Sort
    /// is not stable and equal lines would otherwise swap between refreshes. With a held order,
    /// lines that were on screen keep their positions and new ones follow in sort order.
    /// </summary>
    private static Comparison<ProcessViewItem> ItemOrder(string key, bool desc, IReadOnlyDictionary<string, int>? held)
    {
        int dir = desc ? -1 : 1;
        Comparison<ProcessViewItem> sorted = key switch
        {
            "name" => (a, b) => dir * string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase),
            "pid" => (a, b) => dir * a.Pid.CompareTo(b.Pid),
            "mem" => (a, b) => dir * a.WorkingSetBytes.CompareTo(b.WorkingSetBytes),
            "io" => (a, b) => dir * a.IoBytesPerSec.CompareTo(b.IoBytesPerSec),
            "thr" => (a, b) => dir * a.ThreadCount.CompareTo(b.ThreadCount),
            _ => (a, b) =>
            {
                int c = dir * ShownCpu(a.CpuPercent).CompareTo(ShownCpu(b.CpuPercent));
                return c != 0 ? c : b.WorkingSetBytes.CompareTo(a.WorkingSetBytes);   // then by memory, largest first
            },
        };
        return (a, b) =>
        {
            if (held is not null)
            {
                bool ha = held.TryGetValue(a.Key, out int ia), hb = held.TryGetValue(b.Key, out int ib);
                if (ha && hb) return ia.CompareTo(ib);
                if (ha != hb) return ha ? -1 : 1;
            }
            int c = sorted(a, b);
            return c != 0 ? c : string.CompareOrdinal(a.Key, b.Key);
        };
    }
}
