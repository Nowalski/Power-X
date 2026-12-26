using System.Runtime.InteropServices;
using System.Security.Principal;
using PowerX.Core.Interop;

namespace PowerX.Core.Processes;

/// <summary>How much of a process Windows lets PowerX read.</summary>
public enum ProcessAccess
{
    /// <summary>Everything: path, token, command line and the module list.</summary>
    Full,
    /// <summary>The basics (path, command line), but not its memory, so no module list.</summary>
    Limited,
    /// <summary>Nothing beyond what the system-wide snapshot already shows.</summary>
    Denied,
    /// <summary>The process has ended (or its ID now belongs to another process).</summary>
    Exited,
}

/// <summary>
/// The read-only per-process queries behind the Details dialog: whether the process can be read
/// at all, its command line, the account it runs as, its priority class, and its place in the
/// process tree. Every call opens its own short-lived handle and never throws.
/// </summary>
public static partial class ProcessInspection
{
    private const int ERROR_ACCESS_DENIED = 5;
    private const int ERROR_INVALID_PARAMETER = 87;
    private const uint STILL_ACTIVE = 259;

    /// <summary>Follow a process across refreshes. An empty list means the sample failed.
    /// Only keep waiting across a gap if a start time identifies the process on its return.</summary>
    public static (ProcessInfo? Info, bool Exited) Live(ProcessSnapshot? snapshot, int pid, long? startedAt)
    {
        if (snapshot is null || snapshot.Processes.Count == 0) return (null, startedAt is not > 0);
        var info = snapshot.Processes.FirstOrDefault(p => p.Pid == pid);
        if (info is null) return (null, true);
        if (startedAt is { } then)
        {
            if (info.StartTime is not { } now) return (null, false);
            if (now.ToFileTime() != then) return (null, true);
        }
        return (info, false);
    }

    /// <summary>
    /// What PowerX can read of <paramref name="pid"/>. With <paramref name="startedAt"/> (a
    /// FILETIME from <see cref="ProcessActions.StartTimeOf"/>), a process whose ID has since been
    /// given to another program counts as exited.
    /// </summary>
    public static ProcessAccess Probe(int pid, long? startedAt = null)
    {
        if (pid <= 0) return ProcessAccess.Denied;
        nint h = ProcessNative.OpenProcess(ProcessNative.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
        if (h == 0)
        {
            int err = Marshal.GetLastPInvokeError();
            return err == ERROR_INVALID_PARAMETER ? ProcessAccess.Exited : ProcessAccess.Denied;
        }
        try
        {
            if (GetExitCodeProcess(h, out uint code) && code != STILL_ACTIVE) return ProcessAccess.Exited;
            if (startedAt is { } then && GetProcessTimes(h, out long created, out _, out _, out _) && created != then)
                return ProcessAccess.Exited;
        }
        finally
        {
            ProcessNative.CloseHandle(h);
        }

        nint full = ProcessNative.OpenProcess(
            ProcessNative.PROCESS_QUERY_INFORMATION | ProcessNative.PROCESS_VM_READ, false, (uint)pid);
        if (full == 0) return ProcessAccess.Limited;
        ProcessNative.CloseHandle(full);
        return ProcessAccess.Full;
    }

    // ---- command line ---------------------------------------------------

    private const int ProcessCommandLineInformation = 60;
    private const int STATUS_INFO_LENGTH_MISMATCH = unchecked((int)0xC0000004);
    private const int STATUS_BUFFER_TOO_SMALL = unchecked((int)0xC0000023);
    private const int STATUS_BUFFER_OVERFLOW = unchecked((int)0x80000005);

    /// <summary>
    /// The command line the process was started with, or null when Windows will not tell
    /// (protected processes, System, a process that has ended). Needs only limited query
    /// rights, so it works for most processes of the same user without elevation.
    /// </summary>
    public static string? CommandLine(int pid) => CommandLine(pid, null);

    /// <summary>Read arguments only if the same handle still identifies the selected process.</summary>
    public static string? CommandLine(int pid, long? startedAt)
    {
        if (pid <= 4) return null;
        nint h = ProcessNative.OpenProcess(ProcessNative.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
        if (h == 0) return null;
        try
        {
            if (startedAt is { } then &&
                (!GetProcessTimes(h, out long created, out _, out _, out _) || created != then)) return null;
            int size = 1024;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                nint buf = Marshal.AllocHGlobal(size);
                try
                {
                    int status = NtQueryInformationProcess(h, ProcessCommandLineInformation, buf, (uint)size, out uint needed);
                    if (status is STATUS_INFO_LENGTH_MISMATCH or STATUS_BUFFER_TOO_SMALL or STATUS_BUFFER_OVERFLOW)
                    {
                        size = (int)Math.Max(needed, (uint)size * 2);
                        if (size > 1 << 20) return null;
                        continue;
                    }
                    if (status < 0) return null;
                    // UNICODE_STRING { USHORT Length; USHORT MaximumLength; PWSTR Buffer } at the start.
                    int bytes = (ushort)Marshal.ReadInt16(buf);
                    nint text = Marshal.ReadIntPtr(buf, nint.Size);
                    if (bytes == 0 || text == 0) return "";
                    return Marshal.PtrToStringUni(text, bytes / 2);
                }
                finally
                {
                    Marshal.FreeHGlobal(buf);
                }
            }
            return null;
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            ProcessNative.CloseHandle(h);
        }
    }

    /// <summary>
    /// The arguments of a command line without the program in front, whitespace collapsed and
    /// cut to <paramref name="max"/> characters: what tells apart the processes of one group
    /// ("--type=renderer", "-k netsvcs -p -s Schedule"). Empty when there are none.
    /// </summary>
    public static string ArgumentsOf(string? commandLine, int max = 80)
    {
        if (string.IsNullOrWhiteSpace(commandLine)) return "";
        string s = commandLine.TrimStart();
        int end;
        if (s.StartsWith('"'))
        {
            end = s.IndexOf('"', 1);
            end = end < 0 ? s.Length : end + 1;
        }
        else
        {
            end = s.IndexOfAny([' ', '\t']);
            if (end < 0) end = s.Length;
        }
        string args = string.Join(' ', s[end..].Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries));
        return args.Length <= max ? args : args[..(max - 1)].TrimEnd() + "…";
    }

    // ---- user -----------------------------------------------------------

    private const int TokenUser = 1;

    /// <summary>The account the process runs as ("DOMAIN\user"), or null when its token cannot be read.</summary>
    public static string? UserOf(int pid)
    {
        if (pid <= 0) return null;
        nint h = ProcessNative.OpenProcess(ProcessNative.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
        if (h == 0) return null;
        nint token = 0;
        try
        {
            if (!ProcessNative.OpenProcessToken(h, ProcessNative.TOKEN_QUERY, out token)) return null;
            ProcessNative.GetTokenInformation(token, TokenUser, 0, 0, out uint need);
            if (need == 0) return null;
            nint buf = Marshal.AllocHGlobal((int)need);
            try
            {
                if (!ProcessNative.GetTokenInformation(token, TokenUser, buf, need, out _)) return null;
                // TOKEN_USER { SID_AND_ATTRIBUTES User { PSID Sid; DWORD Attributes } }
                nint pSid = Marshal.ReadIntPtr(buf);
                if (pSid == 0) return null;
                var sid = new SecurityIdentifier(pSid);
                try { return sid.Translate(typeof(NTAccount)).Value; }
                catch (Exception) { return sid.Value; }   // an account that no longer resolves
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            if (token != 0) ProcessNative.CloseHandle(token);
            ProcessNative.CloseHandle(h);
        }
    }

    // ---- priority -------------------------------------------------------

    /// <summary>The process's priority class, or null when it cannot be read.</summary>
    public static ProcessPriority? PriorityOf(int pid)
    {
        if (pid <= 0) return null;
        nint h = ProcessNative.OpenProcess(ProcessNative.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
        if (h == 0) return null;
        try { return FromPriorityClass(ProcessNative.GetPriorityClass(h)); }
        finally { ProcessNative.CloseHandle(h); }
    }

    /// <summary>A Win32 priority class value as a <see cref="ProcessPriority"/>; null for 0 or an unknown value.</summary>
    public static ProcessPriority? FromPriorityClass(uint priorityClass) => priorityClass switch
    {
        0x40 => ProcessPriority.Idle,
        0x4000 => ProcessPriority.BelowNormal,
        0x20 => ProcessPriority.Normal,
        0x8000 => ProcessPriority.AboveNormal,
        0x80 => ProcessPriority.High,
        0x100 => ProcessPriority.Realtime,
        _ => null,
    };

    /// <summary>How the priority reads in the UI ("Below normal").</summary>
    public static string Describe(ProcessPriority p) => p switch
    {
        ProcessPriority.BelowNormal => "Below normal",
        ProcessPriority.AboveNormal => "Above normal",
        _ => p.ToString(),
    };

    // ---- tree -----------------------------------------------------------

    /// <summary>
    /// The process that started <paramref name="process"/>, if it is still running. A process
    /// with the parent's ID that started after the child is a later owner of that ID, not the
    /// parent, so it is not returned.
    /// </summary>
    public static ProcessInfo? ParentOf(ProcessInfo process, ProcessSnapshot snapshot)
    {
        if (process.ParentPid <= 0 || process.ParentPid == process.Pid) return null;
        var parent = snapshot.Processes.FirstOrDefault(p => p.Pid == process.ParentPid);
        if (parent is null) return null;
        if (parent.StartTime is { } ps && process.StartTime is { } cs && ps > cs) return null;
        return parent;
    }

    /// <summary>The processes <paramref name="pid"/> started that are still running, oldest first.</summary>
    public static IReadOnlyList<ProcessInfo> ChildrenOf(int pid, ProcessSnapshot snapshot)
    {
        var self = snapshot.Processes.FirstOrDefault(p => p.Pid == pid);
        if (self is null) return [];
        return snapshot.Processes
            .Where(p => p.ParentPid == pid && p.Pid != pid)
            // A process cannot be older than its parent: one that is belongs to an earlier owner of the ID.
            .Where(p => !(self.StartTime is { } ps && p.StartTime is { } cs && cs < ps))
            .OrderBy(p => p.StartTime ?? DateTimeOffset.MaxValue)
            .ThenBy(p => p.Pid)
            .ToList();
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetExitCodeProcess(nint process, out uint exitCode);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetProcessTimes(nint process, out long creation, out long exit, out long kernel, out long user);

    [LibraryImport("ntdll.dll")]
    private static partial int NtQueryInformationProcess(nint process, int infoClass, nint info, uint length, out uint returnLength);
}
