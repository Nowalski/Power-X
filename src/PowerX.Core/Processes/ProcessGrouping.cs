namespace PowerX.Core.Processes;

/// <summary>The three sections of the grouped process list, in the order they are shown.</summary>
public enum ProcessCategory
{
    /// <summary>Programs with a window on the desktop, and their helper processes.</summary>
    App,

    /// <summary>Everything else that is not part of Windows itself.</summary>
    Background,

    /// <summary>Processes that ship with Windows.</summary>
    Windows,
}

/// <summary>
/// Processes that share an executable name within one section, shown as one expandable line
/// (Chrome's dozen processes, the svchost family). A group of one is shown as a plain row.
/// </summary>
public sealed class ProcessGroup
{
    public required string Key { get; init; }
    public required ProcessCategory Category { get; init; }
    public required string Name { get; init; }
    /// <summary>The group's processes. A group belongs to one snapshot, so its totals are summed
    /// once here, in one pass, rather than with LINQ on every read (the page reads them per sort
    /// comparison and per row each tick).</summary>
    public required IReadOnlyList<ProcessInfo> Members
    {
        get => _members;
        init
        {
            _members = value;
            double cpu = 0, io = 0;
            ulong ws = 0;
            int threads = 0;
            for (int i = 0; i < value.Count; i++)
            {
                var m = value[i];
                cpu += m.CpuPercent;
                ws += m.WorkingSetBytes;
                io += m.IoBytesPerSec;
                threads += m.ThreadCount;
            }
            CpuPercent = cpu;
            WorkingSetBytes = ws;
            IoBytesPerSec = io;
            ThreadCount = threads;
        }
    }

    private readonly IReadOnlyList<ProcessInfo> _members = [];

    public double CpuPercent { get; private init; }
    public ulong WorkingSetBytes { get; private init; }
    public double IoBytesPerSec { get; private init; }
    public int ThreadCount { get; private init; }

    /// <summary>The member that stands for the group when one PID is needed (details, file
    /// location): the one whose parent is not in the group, else the lowest PID.</summary>
    public ProcessInfo Main => _main ??= FindMain();

    private ProcessInfo? _main;

    private ProcessInfo FindMain()
    {
        // Most rows on the Processes page are singletons, rebuilt on each sample.
        if (Members.Count == 1) return Members[0];
        var byPid = new Dictionary<int, ProcessInfo>(Members.Count);
        ProcessInfo lowest = Members[0];
        for (int i = 0; i < Members.Count; i++)
        {
            var m = Members[i];
            byPid.TryAdd(m.Pid, m);
            if (m.Pid < lowest.Pid) lowest = m;
        }
        ProcessInfo? root = null;
        for (int i = 0; i < Members.Count; i++)
        {
            var m = Members[i];
            if (byPid.TryGetValue(m.ParentPid, out var parent) && parent.IsParentOf(m)) continue;
            if (root is null || m.Pid < root.Pid) root = m;
        }
        return root ?? lowest;
    }
}

/// <summary>
/// Sorts processes into Apps, Background processes and Windows processes, the way Task Manager
/// does, and folds processes with the same executable name into one group per section.
/// Pure: the caller supplies which PIDs own a window and the image paths it already knows, so
/// this is testable without a desktop.
/// </summary>
public static class ProcessGrouping
{
    /// <summary>
    /// Executables that are part of Windows, for when the image path is unknown (protected
    /// processes, or a path that has not been read yet). A path under the Windows folder also
    /// counts, so this list only needs the common ones.
    /// </summary>
    public static readonly IReadOnlySet<string> WindowsNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "System", "System Idle Process", "Registry", "Memory Compression", "Secure System",
        "smss.exe", "csrss.exe", "wininit.exe", "winlogon.exe", "services.exe", "lsass.exe", "LsaIso.exe",
        "svchost.exe", "dwm.exe", "fontdrvhost.exe", "sihost.exe", "ctfmon.exe", "taskhostw.exe",
        "RuntimeBroker.exe", "conhost.exe", "dllhost.exe", "spoolsv.exe", "audiodg.exe",
        "SearchIndexer.exe", "SearchHost.exe", "SearchProtocolHost.exe", "SearchFilterHost.exe",
        "StartMenuExperienceHost.exe", "ShellExperienceHost.exe", "TextInputHost.exe",
        "ApplicationFrameHost.exe", "backgroundTaskHost.exe", "WmiPrvSE.exe", "smartscreen.exe",
        "MoUsoCoreWorker.exe", "SgrmBroker.exe", "SecurityHealthService.exe", "SecurityHealthSystray.exe",
        "MsMpEng.exe", "NisSrv.exe", "MpDefenderCoreService.exe", "wlanext.exe", "ChsIME.exe", "TabTip.exe",
        "LockApp.exe", "dasHost.exe", "WUDFHost.exe", "SystemSettings.exe", "SystemSettingsBroker.exe",
        "Widgets.exe", "WidgetService.exe", "PhoneExperienceHost.exe", "uhssvc.exe", "unsecapp.exe",
        "WmiApSrv.exe", "msdtc.exe", "lsm.exe", "UserOOBEBroker.exe", "CompPkgSrv.exe", "AggregatorHost.exe",
    };

    private static readonly string WindowsDir =
        Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\') + "\\";

    /// <summary>True for a process that ships with Windows: a known name, or an image under the
    /// Windows folder.</summary>
    public static bool IsWindowsProcess(ProcessInfo p, string? imagePath) =>
        WindowsNames.Contains(p.Name) ||
        (imagePath is { Length: > 0 } && WindowsDir.Length > 1 &&
         imagePath.StartsWith(WindowsDir, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Group <paramref name="processes"/>. Every process with the same name as one that owns a
    /// window is an app (a browser's tab processes go with its window, as in Task Manager);
    /// otherwise a Windows process, else a background process. Groups come back in section order,
    /// unsorted within a section: the page sorts them by its own column.
    /// </summary>
    public static IReadOnlyList<ProcessGroup> Build(
        IEnumerable<ProcessInfo> processes,
        IReadOnlySet<int> windowedPids,
        Func<int, string?>? imagePathOf = null)
    {
        var byName = new Dictionary<string, List<ProcessInfo>>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in processes)
        {
            if (!byName.TryGetValue(p.Name, out var list))
            {
                byName[p.Name] = list = [];
            }
            list.Add(p);
        }

        var groups = new List<ProcessGroup>(byName.Count);
        foreach (var (name, members) in byName)
        {
            var cat = ProcessCategory.Background;
            foreach (var m in members)
            {
                if (!windowedPids.Contains(m.Pid)) continue;
                cat = ProcessCategory.App;
                break;
            }
            if (cat != ProcessCategory.App)
            {
                foreach (var m in members)
                {
                    if (!IsWindowsProcess(m, imagePathOf?.Invoke(m.Pid))) continue;
                    cat = ProcessCategory.Windows;
                    break;
                }
            }
            groups.Add(new ProcessGroup
            {
                Key = $"{(int)cat}:{name.ToLowerInvariant()}",
                Category = cat,
                Name = members[0].Name,
                Members = members,
            });
        }
        groups.Sort((a, b) => a.Category.CompareTo(b.Category));   // stable enough: the page re-sorts within sections
        return groups;
    }
}
