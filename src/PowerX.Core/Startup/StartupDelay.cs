using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Xml.Linq;
using PowerX.Core.Processes;

namespace PowerX.Core.Startup;

/// <summary>
/// Delays a registry <c>Run</c> startup entry: PowerX creates a scheduled task under
/// <c>\PowerX\</c> that launches the same program a chosen number of seconds after sign-in, and
/// disables the original entry the reversible way (<c>StartupApproved</c>). Undo deletes the task
/// and re-enables the entry. Useful for a High-impact entry from the boot-performance data:
/// the program still starts, just after the desktop is usable. An all-users (HKLM) entry gets a
/// task that runs for every user who signs in; a per-user (HKCU) one, for the current user only.
/// </summary>
[SupportedOSPlatform("windows")]
public static class StartupDelay
{
    private const string TaskFolder = "PowerX";
    private const int TASK_CREATE_OR_UPDATE = 6;
    private const int TASK_LOGON_INTERACTIVE_TOKEN = 3;
    private const int TASK_LOGON_GROUP = 4;
    internal const string UsersGroupSid = "S-1-5-32-545";   // BUILTIN\Users, whatever the UI language
    internal const string TaskNamespace = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    public static bool CanDelay(StartupEntry e) =>
        e.IsRun
        && !string.IsNullOrEmpty(e.ExecutablePath)
        && File.Exists(e.ExecutablePath);

    public static string TaskPathFor(StartupEntry e) => $@"\{TaskFolder}\{TaskNameFor(e)}";

    public static bool IsDelayed(StartupEntry e) => DelayTaskNames(e).Count > 0;

    /// <summary>
    /// The delay tasks in <c>\PowerX</c> that belong to this entry: the one under its own name,
    /// and a task from an earlier version that named every entry's task after the entry alone
    /// (see <see cref="LegacyTaskBelongsTo"/>).
    /// </summary>
    private static List<string> DelayTaskNames(StartupEntry e)
    {
        var names = new List<string>();
        string current = TaskNameFor(e), legacy = LegacyTaskNameFor(e);
        if (current != legacy && ScheduledTasks.GetEnabled($@"\{TaskFolder}\{current}") is not null)
            names.Add(current);
        if (ScheduledTasks.GetXml($@"\{TaskFolder}\{legacy}") is { } xml
            && LegacyTaskBelongsTo(e, xml, UserRunHasValue(e.Name))
            && (!IsAllUsers(e) || LegacyTaskFitsView(e.Source, e.Command, OtherViewCommand(e), xml)))
            names.Add(legacy);
        return names;
    }

    /// <summary>The command of the same-named entry in the other machine Run key (64-bit for a
    /// 32-bit entry and the other way round), or null when there is none.</summary>
    private static string? OtherViewCommand(StartupEntry e)
    {
        var other = e.Source == StartupSource.RunMachine ? StartupSource.RunMachine32 : StartupSource.RunMachine;
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(StartupProvider.RegistryLocation(other)!.Value.SubKey);
            return key?.GetValue(e.Name)?.ToString();
        }
        catch (Exception) { return null; }
    }

    /// <summary>
    /// Whether an old shared-name task for all users is this entry's, when the 64-bit and the
    /// 32-bit Run key both have an entry by that name. Both used to claim it, so undoing the delay
    /// of one deleted the other's task and left that program switched off for good. The task goes
    /// to the entry whose program it starts; if that does not tell them apart, to the 64-bit one.
    /// </summary>
    internal static bool LegacyTaskFitsView(StartupSource source, string command, string? otherCommand, string taskXml)
    {
        if (otherCommand is null) return true;
        string? program = null;
        try { program = XDocument.Parse(taskXml).Descendants().FirstOrDefault(x => x.Name.LocalName == "Command")?.Value; }
        catch (System.Xml.XmlException) { /* cannot tell: the 64-bit entry's */ }

        bool mine = Starts(command, program), others = Starts(otherCommand, program);
        return mine != others ? mine : source == StartupSource.RunMachine;

        static bool Starts(string command, string? program)
        {
            if (string.IsNullOrWhiteSpace(program)) return false;
            string file = Environment.ExpandEnvironmentVariables(Programs.InstalledPrograms.SplitCommand(command).File);
            return string.Equals(file.Trim('"'), program.Trim().Trim('"'), StringComparison.OrdinalIgnoreCase);
        }
    }

    private static bool UserRunHasValue(string name)
    {
        try
        {
            using var run = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run");
            return run?.GetValue(name) is not null;
        }
        catch (Exception) { return false; }
    }

    public static ActionResult Delay(StartupEntry entry, int seconds)
    {
        if (!CanDelay(entry))
            return ActionResult.Fail("Only registry Run entries with a known program file can be delayed here.");
        if (seconds is < 5 or > 600)
            return ActionResult.Fail("Pick a delay between 5 and 600 seconds.");
        // A switched-off entry does not run at sign-in. Delaying it would start the program
        // again through the task, and undoing the delay would switch the entry on: both are
        // the opposite of what the user had chosen.
        if (!entry.Enabled)
            return ActionResult.Fail("This entry is switched off, so it does not start at sign-in. Switch it on first if you want it to start later.");

        string exe = entry.ExecutablePath!;
        string args = ArgumentsFrom(entry.Command);

        bool allUsers = IsAllUsers(entry);
        string xml = BuildTaskXml(new DelayTaskSpec(
            EntryName: entry.Name,
            Program: exe,
            Arguments: args,
            WorkingDirectory: SafeDirectoryName(exe),
            Seconds: seconds,
            AllUsers: allUsers,
            UserId: allUsers ? null : $"{Environment.UserDomainName}\\{Environment.UserName}"));

        dynamic? svc = null;
        dynamic? root = null;
        dynamic? folder = null;
        dynamic? registered = null;
        try
        {
            var type = Type.GetTypeFromProgID("Schedule.Service");
            if (type is null) return ActionResult.Fail("Task Scheduler is not available.");
            svc = Activator.CreateInstance(type);
            svc!.Connect();

            root = svc.GetFolder("\\");
            try { folder = root.GetFolder(TaskFolder); }
            catch { folder = root.CreateFolder(TaskFolder); }

            // The principal (current user, or the Users group) comes from the XML; userId stays
            // null so the scheduler does not swap in the account that is registering the task.
            // A task an earlier version made for this entry under its old shared name would
            // start the program a second time; the new one replaces it.
            var earlier = DelayTaskNames(entry).Where(n => n != TaskNameFor(entry)).ToList();

            registered = folder.RegisterTask(TaskNameFor(entry), xml, TASK_CREATE_OR_UPDATE,
                null, null, LogonTypeFor(allUsers));

            foreach (var old in earlier)
                try { folder.DeleteTask(old, 0); } catch (Exception) { /* left as it was */ }

            // Disable the original entry (reversible).
            var disabled = StartupProvider.SetEnabled(entry, false);
            if (!disabled.Success)
            {
                // roll the task back so we don't leave a double-launch
                try { folder.DeleteTask(TaskNameFor(entry), 0); } catch { }
                return ActionResult.Fail("Created the delay task but could not disable the original entry: " + disabled.Message);
            }

            return ActionResult.Ok;
        }
        catch (UnauthorizedAccessException) { return ActionResult.Fail("Administrator rights are required for this entry."); }
        catch (Exception ex) { return ActionResult.Fail(ex.Message); }
        finally { Release(registered); Release(folder); Release(root); Release(svc); }
    }

    /// <summary>An entry every user gets at sign-in (HKLM Run, either registry view).</summary>
    internal static bool IsAllUsers(StartupEntry e) => e.Source is StartupSource.RunMachine or StartupSource.RunMachine32;

    /// <summary>
    /// The task's name inside <c>\PowerX</c>. A per-user entry keeps the name earlier versions
    /// gave every task; an all-users entry gets its own, because an HKCU and an HKLM entry (or
    /// the 64-bit and 32-bit HKLM views) with the same name shared one task: delaying the second
    /// overwrote the first's task, and undoing either removed the delay of both.
    /// </summary>
    internal static string TaskNameFor(StartupEntry e) => e.Source switch
    {
        StartupSource.RunMachine => $"{LegacyTaskNameFor(e)} (all users)",
        StartupSource.RunMachine32 => $"{LegacyTaskNameFor(e)} (all users, 32-bit)",
        _ => LegacyTaskNameFor(e),
    };

    /// <summary>The name earlier versions gave the delay task of any entry.</summary>
    internal static string LegacyTaskNameFor(StartupEntry e) => $"Delayed - {Sanitize(e.Name)}";

    /// <summary>
    /// Whether a task under the old shared name (<see cref="LegacyTaskNameFor"/>) delays this
    /// entry, judged from the task itself. A task run for the Users group was only ever made for
    /// an all-users entry. One run for a single user was made for a per-user entry, or (before
    /// all-users tasks ran for the group) for an all-users entry; it is the per-user entry's
    /// when the user has a Run entry by that name, so the two are never both claimed.
    /// </summary>
    internal static bool LegacyTaskBelongsTo(StartupEntry e, string taskXml, bool userRunHasName)
    {
        bool forGroup;
        try { forGroup = XDocument.Parse(taskXml).Descendants().Any(x => x.Name.LocalName == "GroupId"); }
        catch (System.Xml.XmlException) { forGroup = false; }

        if (forGroup) return IsAllUsers(e);
        return IsAllUsers(e) ? !userRunHasName : e.Source == StartupSource.RunUser;
    }

    /// <summary>The logon type to register with: Group for an all-users task (it runs in the
    /// session of each member of BUILTIN\Users who signs in), the caller's interactive token
    /// otherwise.</summary>
    internal static int LogonTypeFor(bool allUsers) => allUsers ? TASK_LOGON_GROUP : TASK_LOGON_INTERACTIVE_TOKEN;

    /// <summary>What a delay task is made from; see <see cref="BuildTaskXml"/>.</summary>
    internal sealed record DelayTaskSpec(
        string EntryName,
        string Program,
        string Arguments,
        string? WorkingDirectory,
        int Seconds,
        bool AllUsers,
        string? UserId);

    /// <summary>
    /// The Task Scheduler definition (schema 1.2) for a delay task. Pure, so the principal and
    /// trigger can be checked without touching the real scheduler.
    /// <list type="bullet">
    /// <item>Per-user (HKCU Run): the logon trigger and the principal name <c>UserId</c>, with an
    /// interactive token, as before: an unscoped trigger would start one user's program for
    /// every user who signs in.</item>
    /// <item>All users (HKLM Run): a logon trigger with no user, and the Users group
    /// (<c>S-1-5-32-545</c>) as principal at least privilege, so the program starts in the
    /// session of whoever signs in, as the Run entry did. Earlier versions registered it for
    /// the admin who added the delay, so it ran for nobody else. Parallel instances, so one
    /// user's copy still running does not stop the next user's from starting.</item>
    /// </list>
    /// </summary>
    internal static string BuildTaskXml(DelayTaskSpec spec)
    {
        if (!spec.AllUsers && string.IsNullOrWhiteSpace(spec.UserId))
            throw new ArgumentException("A per-user delay task needs the user it belongs to.", nameof(spec));

        XNamespace ns = TaskNamespace;
        var trigger = new XElement(ns + "LogonTrigger",
            new XElement(ns + "Enabled", "true"),
            new XElement(ns + "Delay", $"PT{spec.Seconds}S"));
        if (!spec.AllUsers) trigger.Add(new XElement(ns + "UserId", spec.UserId));

        var principal = spec.AllUsers
            ? new XElement(ns + "Principal", new XAttribute("id", "Author"),
                new XElement(ns + "GroupId", UsersGroupSid),
                new XElement(ns + "RunLevel", "LeastPrivilege"))
            : new XElement(ns + "Principal", new XAttribute("id", "Author"),
                new XElement(ns + "UserId", spec.UserId),
                new XElement(ns + "LogonType", "InteractiveToken"),
                new XElement(ns + "RunLevel", "LeastPrivilege"));

        var exec = new XElement(ns + "Exec", new XElement(ns + "Command", spec.Program));
        if (!string.IsNullOrWhiteSpace(spec.Arguments)) exec.Add(new XElement(ns + "Arguments", spec.Arguments));
        if (!string.IsNullOrWhiteSpace(spec.WorkingDirectory)) exec.Add(new XElement(ns + "WorkingDirectory", spec.WorkingDirectory));

        var doc = new XDocument(
            new XElement(ns + "Task", new XAttribute("version", "1.2"),
                new XElement(ns + "RegistrationInfo",
                    new XElement(ns + "Author", "PowerX"),
                    new XElement(ns + "Description",
                        $"Runs \"{spec.EntryName}\" {spec.Seconds}s after sign-in"
                        + (spec.AllUsers ? " for every user" : "")
                        + ". Created by PowerX to reduce boot-time impact. "
                        + "Delete this task (or use PowerX) to restore the original startup entry.")),
                new XElement(ns + "Triggers", trigger),
                new XElement(ns + "Principals", principal),
                new XElement(ns + "Settings",
                    new XElement(ns + "MultipleInstancesPolicy", spec.AllUsers ? "Parallel" : "IgnoreNew"),
                    new XElement(ns + "DisallowStartIfOnBatteries", "false"),
                    new XElement(ns + "StopIfGoingOnBatteries", "false"),
                    new XElement(ns + "StartWhenAvailable", "true"),
                    new XElement(ns + "ExecutionTimeLimit", "PT0S"),   // no time limit
                    new XElement(ns + "Enabled", "true")),
                new XElement(ns + "Actions", new XAttribute("Context", "Author"), exec)));
        return doc.ToString();
    }

    private static string? SafeDirectoryName(string exe)
    {
        try { return Path.GetDirectoryName(exe); } catch { return null; }
    }

    public static ActionResult Undelay(StartupEntry entry)
    {
        dynamic? svc = null;
        dynamic? root = null;
        dynamic? folder = null;
        try
        {
            var type = Type.GetTypeFromProgID("Schedule.Service");
            if (type is null) return ActionResult.Fail("Task Scheduler is not available.");
            svc = Activator.CreateInstance(type);
            svc!.Connect();

            var names = DelayTaskNames(entry);
            if (names.Count == 0) names.Add(TaskNameFor(entry));
            try
            {
                folder = svc.GetFolder($"\\{TaskFolder}");
                foreach (var name in names)
                {
                    try { folder.DeleteTask(name, 0); }
                    catch (Exception ex) when (IsNotFound(ex)) { /* task already gone */ }
                }
            }
            catch (Exception ex) when (IsNotFound(ex)) { /* folder already gone */ }
            catch (Exception ex)
            {
                // The task is still there. Switching the original entry back on now would start
                // the program twice at every sign-in, so leave both as they are.
                return ActionResult.Fail("Could not remove the delay task, so the original entry was left switched off: "
                    + (ex is UnauthorizedAccessException ? "Administrator rights are required." : ex.Message));
            }

            // tidy the folder if it is now empty
            if (folder is not null)
            {
                try
                {
                    dynamic remaining = folder.GetTasks(1);
                    try { if (remaining.Count == 0) { root = svc.GetFolder("\\"); root.DeleteFolder(TaskFolder, 0); } }
                    finally { Release(remaining); }
                }
                catch (Exception) { /* an empty folder left behind is harmless */ }
            }

            var enabled = StartupProvider.SetEnabled(entry, true);
            return enabled.Success ? ActionResult.Ok
                : ActionResult.Fail("Removed the delay task but could not re-enable the original entry: " + enabled.Message);
        }
        catch (Exception ex) { return ActionResult.Fail(ex.Message); }
        finally { Release(folder); Release(root); Release(svc); }
    }

    /// <summary>The Task Scheduler error for a task or folder that does not exist
    /// (ERROR_FILE_NOT_FOUND / ERROR_PATH_NOT_FOUND), whichever exception type it arrives as.</summary>
    internal static bool IsNotFound(Exception ex) =>
        ex is System.Reflection.TargetInvocationException { InnerException: { } inner }
            ? IsNotFound(inner)
            : unchecked((uint)ex.HResult) is 0x80070002 or 0x80070003;

    internal static string ArgumentsFrom(string command)
    {
        command = command.Trim();
        // Strip the leading (possibly quoted) executable, return the rest.
        if (command.StartsWith('"'))
        {
            int end = command.IndexOf('"', 1);
            return end > 0 ? command[(end + 1)..].Trim() : "";
        }
        // Unquoted: split where the program path ends, the same way the entry's program was
        // found (see StartupProvider.ResolveExe). Searching for the program's file name took the
        // first place it appeared, so "C:\Tools\webapp.exe\app.exe --min" gave the task
        // "\app.exe --min" as its arguments.
        return Programs.InstalledPrograms.SplitCommand(command).Args;
    }

    private static string Sanitize(string name)
    {
        Span<char> buf = stackalloc char[name.Length];
        int n = 0;
        foreach (char c in name)
            buf[n++] = char.IsLetterOrDigit(c) || c is ' ' or '-' or '_' or '.' ? c : '_';
        return new string(buf[..n]).Trim();
    }

    private static void Release(object? com)
    {
        if (com is not null && Marshal.IsComObject(com))
        {
            try { Marshal.FinalReleaseComObject(com); } catch (Exception) { }
        }
    }
}
