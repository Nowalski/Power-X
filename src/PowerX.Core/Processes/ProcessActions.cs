using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using PowerX.Core.Interop;

namespace PowerX.Core.Processes;

public enum ProcessPriority
{
    Idle,
    BelowNormal,
    Normal,
    AboveNormal,
    High,
    Realtime,
}

public sealed record ActionResult(bool Success, string? Message = null)
{
    public static readonly ActionResult Ok = new(true);
    public static ActionResult Fail(string m) => new(false, m);
}

/// <summary>
/// Structured, whitelisted process operations. Every call opens the minimum handle it needs,
/// acts, and closes it — nothing is cached. Denials surface as <see cref="ActionResult"/>,
/// never exceptions across the boundary.
/// </summary>
public static class ProcessActions
{
    private static readonly Dictionary<ProcessPriority, uint> PriorityClass = new()
    {
        [ProcessPriority.Idle] = 0x00000040,
        [ProcessPriority.BelowNormal] = 0x00004000,
        [ProcessPriority.Normal] = 0x00000020,
        [ProcessPriority.AboveNormal] = 0x00008000,
        [ProcessPriority.High] = 0x00000080,
        [ProcessPriority.Realtime] = 0x00000100,
    };

    public static ActionResult EndTask(int pid) =>
        WithHandle(pid, ProcessNative.PROCESS_TERMINATE | ProcessNative.PROCESS_QUERY_LIMITED_INFORMATION, Terminate);

    /// <summary>
    /// End the process behind the handle. While any program still holds a handle to a process that
    /// has ended (its parent usually does), it can still be opened, and TerminateProcess answers
    /// "access denied". That was reported as a process that could not be ended.
    /// </summary>
    private static ActionResult Terminate(nint h)
    {
        if (ProcessNative.TerminateProcess(h, 0)) return ActionResult.Ok;
        string failure = Win32("End task");
        return ActionResult.Fail(ProcessNative.GetExitCodeProcess(h, out uint code) && code != ProcessInspection.STILL_ACTIVE
            ? AlreadyEnded : failure);
    }

    /// <summary>
    /// Whether Windows marks the process as critical. Ending a critical process stops the whole
    /// PC with a CRITICAL_PROCESS_DIED bugcheck, and PowerX runs elevated, so for some of them
    /// TerminateProcess would actually succeed. This only reports it; the caller decides how
    /// loudly to warn. PIDs 0 (Idle) and 4 (System) count as critical. A process that cannot be
    /// opened, or a query that fails, reports false: query-limited is the weakest access there is,
    /// so a process PowerX cannot open for that is in practice one it cannot terminate either.
    /// </summary>
    public static bool IsCritical(int pid)
    {
        if (pid <= 4) return true;
        nint h = ProcessNative.OpenProcess(ProcessNative.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
        if (h == 0) return false;
        try
        {
            return ProcessNative.IsProcessCritical(h, out bool critical) && critical;
        }
        finally
        {
            ProcessNative.CloseHandle(h);
        }
    }

    /// <summary>
    /// The process and every descendant in <paramref name="snapshot"/>, leaves first: every child
    /// comes before its parent, which is the order <see cref="EndTaskTree"/> ends them in.
    ///
    /// PowerX itself is never in the list, and neither is anything below it. End process tree on
    /// the Explorer that started PowerX would otherwise end PowerX halfway through the list and
    /// leave the rest of the tree running. Anything below PowerX is something PowerX started and
    /// may still be waiting on (a repair job, for one), so it is left alone as well.
    /// </summary>
    public static IReadOnlyList<int> TreePids(int pid, ProcessSnapshot snapshot)
    {
        int self = Environment.ProcessId;
        var order = new List<int>();
        var seen = new HashSet<int>();
        Collect(pid);
        order.Reverse();
        return order;

        void Collect(int parent)
        {
            if (parent == self) return;
            // PIDs are reused, so a stale parent PID can make the "tree" loop back on itself.
            if (!seen.Add(parent)) return;
            order.Add(parent);
            var parentStart = snapshot.Processes.FirstOrDefault(x => x.Pid == parent)?.StartTime;
            foreach (var child in snapshot.Processes.Where(x => x.ParentPid == parent && x.Pid != parent))
            {
                // A process cannot be older than its parent. One that is was started by an
                // earlier process that had this PID, so it is not part of this tree.
                if (parentStart is { } ps && child.StartTime is { } cs && cs < ps) continue;
                Collect(child.Pid);
            }
        }
    }

    /// <summary>
    /// Whether any process <see cref="EndTaskTree"/> would end is critical (see
    /// <see cref="IsCritical"/>), so the caller can warn before the whole PC goes down with it.
    /// </summary>
    public static bool TreeHasCritical(int pid, ProcessSnapshot snapshot) =>
        TreePids(pid, snapshot).Any(IsCritical);

    /// <summary>Terminate the process and every descendant, leaves-first (see <see cref="TreePids"/>).</summary>
    public static ActionResult EndTaskTree(int pid, ProcessSnapshot snapshot)
    {
        var order = TreePids(pid, snapshot);
        if (order.Count == 0)
            return ActionResult.Fail("This is PowerX itself. Close PowerX instead of ending its process tree.");

        // Each one only if it is still the process the snapshot saw: while the user read the
        // confirmation, a child could exit and its ID go to an unrelated program, which was then
        // ended in its place.
        var started = StartTimes(snapshot);
        // An unidentified parent also makes its descendants ambiguous. Check the whole tree
        // before ending any child, rather than falling back to an unchecked PID.
        if (order.Any(p => started.GetValueOrDefault(p) <= 0)) return ActionResult.Fail(UnknownIdentity);
        // Says why when the root cannot be used: ended, access denied, or its ID reused.
        var root = WithSameProcess(pid, started[pid], 0, _ => ActionResult.Ok, Replaced);
        if (!root.Success) return root;
        var failures = 0;
        foreach (var p in order)
        {
            var r = EndTask(p, started[p]);
            if (!Ended(r)) failures++;
        }
        return failures == 0 ? ActionResult.Ok : ActionResult.Fail(failures == 1 ? "1 process could not be ended" : $"{failures} processes could not be ended");
    }

    /// <summary>The process is gone: ended now, or it had already exited by the time PowerX got to
    /// it (a helper that quit with its parent), which is not a failure to end it.</summary>
    public static bool Ended(ActionResult r) => r.Success || r.Message is AlreadyEnded or Replaced;

    /// <summary>Each process's start time in the snapshot, as the FILETIME
    /// <see cref="EndTask(int, long?)"/> compares; processes with none are left out.</summary>
    internal static Dictionary<int, long> StartTimes(ProcessSnapshot snapshot)
    {
        var map = new Dictionary<int, long>();
        foreach (var p in snapshot.Processes)
            if (p.StartTime is { } t) map.TryAdd(p.Pid, t.ToFileTime());
        return map;
    }

    // Each of these has a second form that takes the start time read when the user picked the
    // process, and refuses when the ID now belongs to another one (see EndTask(int, long?)).

    public static ActionResult Suspend(int pid) => WithHandle(pid, ProcessNative.PROCESS_SUSPEND_RESUME, SuspendHandle);

    public static ActionResult Suspend(int pid, long? startedAt) =>
        WithSameProcess(pid, startedAt, ProcessNative.PROCESS_SUSPEND_RESUME, SuspendHandle);

    private static ActionResult SuspendHandle(nint h) =>
        ProcessNative.NtSuspendProcess(h) == 0 ? ActionResult.Ok : ActionResult.Fail("Suspend failed");

    public static ActionResult Resume(int pid) => WithHandle(pid, ProcessNative.PROCESS_SUSPEND_RESUME, ResumeHandle);

    public static ActionResult Resume(int pid, long? startedAt) =>
        WithSameProcess(pid, startedAt, ProcessNative.PROCESS_SUSPEND_RESUME, ResumeHandle);

    private static ActionResult ResumeHandle(nint h) =>
        ProcessNative.NtResumeProcess(h) == 0 ? ActionResult.Ok : ActionResult.Fail("Resume failed");

    public static ActionResult SetPriority(int pid, ProcessPriority priority) =>
        WithHandle(pid, ProcessNative.PROCESS_SET_INFORMATION, h => SetPriorityHandle(h, priority));

    public static ActionResult SetPriority(int pid, ProcessPriority priority, long? startedAt) =>
        WithSameProcess(pid, startedAt, ProcessNative.PROCESS_SET_INFORMATION, h => SetPriorityHandle(h, priority));

    private static ActionResult SetPriorityHandle(nint h, ProcessPriority priority) =>
        ProcessNative.SetPriorityClass(h, PriorityClass[priority])
            ? ActionResult.Ok
            : ActionResult.Fail(Win32("Set priority"));

    // Efficiency mode forces Idle priority (like Task Manager). Remember the class the process
    // was at when it was turned on, so turning it off restores the user's real choice instead of
    // flattening every process to Normal. Keyed by process ID and start time: by ID alone, a
    // process that took over the ID of one that ended with efficiency mode on was given that
    // other program's priority when its own efficiency mode was turned off.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(int Pid, long Started), uint> PriorityBeforeEco = new();

    /// <summary>Remembers the priority class a process had before efficiency mode.</summary>
    internal static void RememberPriority(int pid, long? started, uint priority)
    {
        // Entries for processes that have since ended never match again; drop them for an ID
        // that is now someone else's, so the table does not grow for ever.
        foreach (var key in PriorityBeforeEco.Keys)
            if (key.Pid == pid && key.Started != (started ?? 0)) PriorityBeforeEco.TryRemove(key, out _);
        PriorityBeforeEco[(pid, started ?? 0)] = priority;
    }

    /// <summary>The priority class remembered for this very process (same ID and start time),
    /// removed from the table; null when none was.</summary>
    internal static uint? TakeRememberedPriority(int pid, long? started) =>
        PriorityBeforeEco.TryRemove((pid, started ?? 0), out var saved) && saved != 0 ? saved : null;

    /// <summary>
    /// The priority class to give a process when its efficiency mode is turned off: the one it had
    /// before, Normal when that was never seen. Null (leave it alone) when it is no longer at Idle:
    /// the user, or the program, picked another priority meanwhile, and that choice was overwritten.
    /// </summary>
    internal static uint? PriorityAfterEfficiencyMode(uint current, uint? remembered) =>
        current != 0 && current != PriorityClass[ProcessPriority.Idle] ? null : remembered ?? PriorityClass[ProcessPriority.Normal];

    /// <summary>
    /// The priority class to remember when efficiency mode is turned on, or null for none. A
    /// process at Idle whose efficiency mode is already on (or unknown) says nothing about where
    /// it was before. One at Idle with efficiency mode off was put there by its program or the
    /// user, and turning efficiency mode off again raised it to Normal.
    /// </summary>
    internal static uint? PriorityToRemember(uint current, bool? alreadyOn) =>
        current == 0 || (current == PriorityClass[ProcessPriority.Idle] && alreadyOn != false) ? null : current;

    /// <summary>Whether efficiency mode is on for the process, or null when Windows does not say.</summary>
    public static bool? EfficiencyMode(int pid)
    {
        if (pid <= 4) return null;
        nint h = ProcessNative.OpenProcess(ProcessNative.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
        if (h == 0) return null;
        try { return EfficiencyModeOf(h); }
        finally { ProcessNative.CloseHandle(h); }
    }

    private static bool? EfficiencyModeOf(nint h)
    {
        var state = new ProcessNative.PROCESS_POWER_THROTTLING_STATE { Version = ProcessNative.PROCESS_POWER_THROTTLING_CURRENT_VERSION };
        if (!ProcessNative.GetProcessInformation(h, ProcessNative.ProcessPowerThrottling, ref state, (uint)Marshal.SizeOf(state))) return null;
        return (state.ControlMask & state.StateMask & ProcessNative.PROCESS_POWER_THROTTLING_EXECUTION_SPEED) != 0;
    }

    /// <summary>Toggle EcoQoS (Task Manager's "Efficiency mode").</summary>
    public static ActionResult SetEfficiencyMode(int pid, bool enabled) =>
        WithHandle(pid, ProcessNative.PROCESS_SET_INFORMATION | ProcessNative.PROCESS_QUERY_LIMITED_INFORMATION,
            h => SetEfficiencyHandle(pid, h, enabled));

    public static ActionResult SetEfficiencyMode(int pid, bool enabled, long? startedAt) =>
        WithSameProcess(pid, startedAt, ProcessNative.PROCESS_SET_INFORMATION, h => SetEfficiencyHandle(pid, h, enabled));

    private static ActionResult SetEfficiencyHandle(int pid, nint h, bool enabled)
    {
        uint priorBefore = enabled ? ProcessNative.GetPriorityClass(h) : 0;
        bool? wasOn = enabled ? EfficiencyModeOf(h) : null;
        long? started = CreationTime(h);

        var state = new ProcessNative.PROCESS_POWER_THROTTLING_STATE
        {
            Version = ProcessNative.PROCESS_POWER_THROTTLING_CURRENT_VERSION,
            ControlMask = ProcessNative.PROCESS_POWER_THROTTLING_EXECUTION_SPEED,
            StateMask = enabled ? ProcessNative.PROCESS_POWER_THROTTLING_EXECUTION_SPEED : 0,
        };
        bool ok = ProcessNative.SetProcessInformation(
            h, ProcessNative.ProcessPowerThrottling, ref state, (uint)Marshal.SizeOf(state));
        if (!ok) return ActionResult.Fail(Win32("Efficiency mode"));

        uint idle = PriorityClass[ProcessPriority.Idle];
        if (enabled)
        {
            if (PriorityToRemember(priorBefore, wasOn) is { } prior) RememberPriority(pid, started, prior);
            ProcessNative.SetPriorityClass(h, idle);
        }
        else
        {
            uint? remembered = TakeRememberedPriority(pid, started);
            if (PriorityAfterEfficiencyMode(ProcessNative.GetPriorityClass(h), remembered) is { } restore)
                ProcessNative.SetPriorityClass(h, restore);
        }
        return ActionResult.Ok;
    }

    public static ActionResult OpenFileLocation(string? imagePath)
    {
        if (string.IsNullOrEmpty(imagePath) || !File.Exists(imagePath))
            return ActionResult.Fail("Executable path is not available.");
        return ShellLauncher.ShowInExplorer(imagePath, folder: false);
    }

    /// <summary>Search the web for the process name, in an unelevated browser.</summary>
    public static ActionResult SearchOnline(string name) =>
        ShellLauncher.Open($"https://www.google.com/search?q={Uri.EscapeDataString(name + " process")}");

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(nint process, out long creation, out long exit, out long kernel, out long user);

    internal const string Replaced =
        "That process has already ended, and Windows has given its process ID to another program, so nothing was ended.";

    private static long? CreationTime(nint handle) =>
        GetProcessTimes(handle, out long created, out _, out _, out _) ? created : null;

    /// <summary>
    /// When the process with this ID started (as a FILETIME), or null if it cannot be read.
    /// Together with the ID it names one process: Windows reuses an ID soon after its process
    /// ends, but the new owner has a later start time.
    /// </summary>
    public static long? StartTimeOf(int pid)
    {
        if (pid <= 4) return null;
        nint h = ProcessNative.OpenProcess(ProcessNative.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
        if (h == 0) return null;
        try { return CreationTime(h); }
        finally { ProcessNative.CloseHandle(h); }
    }

    /// <summary>The process is still the one whose start time was read earlier.</summary>
    internal static bool SameProcess(long? startedThen, long? startedNow) =>
        startedThen is > 0 && startedThen == startedNow;

    internal const string UnknownIdentity =
        "PowerX could not verify a process's start time. Nothing was changed.";

    /// <summary>
    /// End the process, but only if it is still the one that started at
    /// <paramref name="startedAt"/> (from <see cref="StartTimeOf"/> when the user picked it).
    /// <para>
    /// Between opening the menu and confirming the dialog the process can exit and its ID go to a
    /// new one; ending "PID 1234" then ended a program the user never chose. The check and the
    /// termination use the same handle, so the process cannot change in between.
    /// </para>
    /// </summary>
    public static ActionResult EndTask(int pid, long? startedAt) =>
        WithSameProcess(pid, startedAt, ProcessNative.PROCESS_TERMINATE, Terminate, Replaced);

    /// <summary>As <see cref="EndTaskTree"/>, after checking the root is still the process the
    /// user picked (see <see cref="EndTask(int, long?)"/>).</summary>
    public static ActionResult EndTaskTree(int pid, ProcessSnapshot snapshot, long? startedAt)
    {
        var root = snapshot.Processes.FirstOrDefault(p => p.Pid == pid)?.StartTime?.ToFileTime();
        if (startedAt is not > 0 || root is not > 0) return ActionResult.Fail(UnknownIdentity);
        return SameProcess(startedAt, root) ? EndTaskTree(pid, snapshot) : ActionResult.Fail(Replaced);
    }

    internal const string ReplacedUnchanged =
        "That process has already ended, and Windows has given its process ID to another program, so nothing was changed.";

    /// <summary><see cref="WithHandle"/>, but only when the process is still the one that started
    /// at <paramref name="startedAt"/>. The check and the action use the same handle.</summary>
    private static ActionResult WithSameProcess(int pid, long? startedAt, uint access, Func<nint, ActionResult> body,
        string replaced = ReplacedUnchanged) =>
        WithHandle(pid, access | ProcessNative.PROCESS_QUERY_LIMITED_INFORMATION, h =>
        {
            long? now = CreationTime(h);
            if (startedAt is not > 0 || now is not > 0) return ActionResult.Fail(UnknownIdentity);
            return SameProcess(startedAt, now) ? body(h) : ActionResult.Fail(replaced);
        });

    private static ActionResult WithHandle(int pid, uint access, Func<nint, ActionResult> body)
    {
        if (pid <= 4) return ActionResult.Fail("This is a protected system process.");
        nint h = ProcessNative.OpenProcess(access, false, (uint)pid);
        if (h == 0)
        {
            return ActionResult.Fail(OpenFailure(Marshal.GetLastPInvokeError()));
        }
        try
        {
            return body(h);
        }
        catch (Exception ex)
        {
            return ActionResult.Fail(ex.Message);
        }
        finally
        {
            ProcessNative.CloseHandle(h);
        }
    }

    /// <summary>
    /// Why a process could not be opened, in words. OpenProcess reports a PID that no longer
    /// exists as ERROR_INVALID_PARAMETER, which used to reach the user as "The parameter is
    /// incorrect." when the process had simply exited before they confirmed the action.
    /// </summary>
    internal const string AlreadyEnded = "That process has already ended.";

    internal static string OpenFailure(int error) => error switch
    {
        5 => "Windows denied access (the process may be protected or require elevation).",
        87 => AlreadyEnded,
        _ => new Win32Exception(error).Message,
    };

    private static string Win32(string what) => $"{what} failed: {new Win32Exception(Marshal.GetLastPInvokeError()).Message}";
}
