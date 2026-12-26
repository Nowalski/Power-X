using System.Diagnostics;
using Microsoft.Win32;
using PowerX.Core.Processes;
using PowerX.Core.Programs;

namespace PowerX.Core.Startup;

public enum StartupSource
{
    RunUser,
    RunMachine,
    RunOnceUser,
    RunOnceMachine,
    StartupFolderUser,
    StartupFolderCommon,
    ScheduledTask,

    /// <summary>
    /// HKLM\SOFTWARE\WOW6432Node\...\Run: where 32-bit installers register an all-users startup
    /// entry. A 64-bit process reading HKLM\SOFTWARE\...\Run never sees it, so these used to be
    /// missing from the list even though Task Manager shows them. Added at the end so existing
    /// values keep their numbers.
    /// </summary>
    RunMachine32,

    /// <summary>The 32-bit counterpart of <see cref="RunOnceMachine"/>.</summary>
    RunOnceMachine32,
}

public sealed record StartupEntry
{
    public required string Name { get; init; }
    public required string Command { get; init; }
    public required StartupSource Source { get; init; }
    public required bool Enabled { get; init; }
    public string? ExecutablePath { get; init; }
    public string? Publisher { get; init; }

    /// <summary>The entry names a specific program file (an absolute path was found in the
    /// command), and that file does not exist — almost always a leftover from an app that was
    /// uninstalled without cleaning up after itself. Safe to remove.</summary>
    public bool Broken { get; init; }

    /// <summary>The command names a program on a drive or network share that is not reachable
    /// right now (an unplugged USB drive, a share that is offline), so PowerX could not check
    /// whether the program is still there. Never <see cref="Broken"/> at the same time: the
    /// entry may work fine the next time the drive is connected, so it is not offered for removal.</summary>
    public bool Unavailable { get; init; }

    public string SourceLabel => Source switch
    {
        StartupSource.RunUser => "Registry · this user",
        StartupSource.RunMachine => "Registry · all users",
        StartupSource.RunOnceUser => "Registry · run once (this user)",
        StartupSource.RunOnceMachine => "Registry · run once (all users)",
        StartupSource.RunMachine32 => "Registry · all users (32-bit)",
        StartupSource.RunOnceMachine32 => "Registry · run once (all users, 32-bit)",
        StartupSource.StartupFolderUser => "Startup folder · this user",
        StartupSource.StartupFolderCommon => "Startup folder · all users",
        StartupSource.ScheduledTask => "Scheduled task · at logon or boot",
        _ => Source.ToString(),
    };

    /// <summary>The Task Scheduler path, for scheduled-task entries.</summary>
    public string? TaskPath { get; init; }

    public bool RequiresAdmin => Source is StartupSource.RunMachine or StartupSource.RunOnceMachine
        or StartupSource.RunMachine32 or StartupSource.RunOnceMachine32 or StartupSource.StartupFolderCommon;

    /// <summary>A RunOnce entry, which Windows runs a single time and StartupApproved does not govern.</summary>
    public bool IsRunOnce => Source is StartupSource.RunOnceUser or StartupSource.RunOnceMachine or StartupSource.RunOnceMachine32;

    /// <summary>A regular (not RunOnce) registry Run entry.</summary>
    public bool IsRun => Source is StartupSource.RunUser or StartupSource.RunMachine or StartupSource.RunMachine32;
}

/// <summary>
/// Enumerates the common documented auto-start locations and toggles them the same way
/// Task Manager does — via the <c>StartupApproved</c> keys, so disabling is fully reversible
/// and never deletes the entry.
/// </summary>
public static class StartupProvider
{
    private const string RunKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string RunOnceKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce";
    private const string ApprovedRun = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string ApprovedFolder = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder";

    // The 32-bit view of the machine Run keys. PowerX is a 64-bit process, so the registry
    // redirector never sends it here on its own; the WOW6432Node path has to be named. Windows
    // keeps the on/off state for these entries in a separate StartupApproved\Run32 key (HKLM only:
    // HKCU\SOFTWARE is not split into 32-bit and 64-bit views, so there is no per-user Run32).
    private const string RunKey32 = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    private const string RunOnceKey32 = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\RunOnce";
    private const string ApprovedRun32 = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run32";

    public static IReadOnlyList<StartupEntry> Enumerate()
    {
        var list = new List<StartupEntry>();
        // Each location on its own: one that cannot be read (a Run key or Startup folder whose
        // permissions were tightened by some security tool) used to throw out of Enumerate, and
        // the Startup page showed an error instead of every entry it could read.
        Tolerant(() => ReadRun(list, Registry.CurrentUser, RunKey, StartupSource.RunUser, ApprovedRun, Registry.CurrentUser));
        Tolerant(() => ReadRun(list, Registry.LocalMachine, RunKey, StartupSource.RunMachine, ApprovedRun, Registry.LocalMachine));
        Tolerant(() => ReadRun(list, Registry.LocalMachine, RunKey32, StartupSource.RunMachine32, ApprovedRun32, Registry.LocalMachine));
        Tolerant(() => ReadRun(list, Registry.CurrentUser, RunOnceKey, StartupSource.RunOnceUser, null, null));
        Tolerant(() => ReadRun(list, Registry.LocalMachine, RunOnceKey, StartupSource.RunOnceMachine, null, null));
        Tolerant(() => ReadRun(list, Registry.LocalMachine, RunOnceKey32, StartupSource.RunOnceMachine32, null, null));
        Tolerant(() => ReadFolder(list, UserStartupFolder, StartupSource.StartupFolderUser, Registry.CurrentUser));
        Tolerant(() => ReadFolder(list, CommonStartupFolder, StartupSource.StartupFolderCommon, Registry.LocalMachine));

        foreach (var task in ScheduledTasks.Enumerate())
        {
            list.Add(new StartupEntry
            {
                Name = task.Name,
                Command = task.Action,
                Source = StartupSource.ScheduledTask,
                Enabled = task.Enabled,
                ExecutablePath = null,
                Publisher = string.IsNullOrWhiteSpace(task.Author) ? null : task.Author,
                TaskPath = task.Path,
            });
        }

        return list.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Runs one read; a permission or I/O failure skips that location (see
    /// <see cref="InstalledPrograms.IsUnreadable"/>) instead of failing the whole list.</summary>
    internal static void Tolerant(Action read)
    {
        try { read(); }
        catch (Exception ex) when (InstalledPrograms.IsUnreadable(ex)) { }
    }

    /// <summary>True when <see cref="SetEnabled"/> can actually change this entry's state.</summary>
    public static bool CanToggle(StartupEntry entry) => !entry.IsRunOnce &&
        (entry.Source != StartupSource.ScheduledTask ||
         (!string.IsNullOrWhiteSpace(entry.TaskPath) &&
          ScheduledTaskCatalog.StanceFor(entry.TaskPath, out _) != TaskStance.KeepSystem));

    /// <summary>
    /// True when <see cref="Remove"/> can delete this entry: a RunOnce value (which can't be
    /// disabled any other way), or a regular Run entry that is <see cref="StartupEntry.Broken"/> —
    /// it points at a program that no longer exists, so disabling it would leave dead weight
    /// behind instead of cleaning it up. Folder / task entries are left for the user to handle
    /// at their source.
    /// </summary>
    public static bool CanRemove(StartupEntry entry) =>
        entry.IsRunOnce || (entry.Broken && entry.IsRun);

    /// <summary>
    /// The registry key a Run or RunOnce entry lives in, or null for any other source. Remove has
    /// to delete from the key the entry was read from: a 32-bit entry deleted from the 64-bit key
    /// would report success while the entry stayed exactly where it was.
    /// </summary>
    internal static (bool Machine, string SubKey)? RegistryLocation(StartupSource source) => source switch
    {
        StartupSource.RunUser => (false, RunKey),
        StartupSource.RunOnceUser => (false, RunOnceKey),
        StartupSource.RunMachine => (true, RunKey),
        StartupSource.RunOnceMachine => (true, RunOnceKey),
        StartupSource.RunMachine32 => (true, RunKey32),
        StartupSource.RunOnceMachine32 => (true, RunOnceKey32),
        _ => null,
    };

    /// <summary>
    /// The StartupApproved key that holds the on/off state for an entry from this source, and
    /// whether it is under HKLM. Null for sources StartupApproved does not govern (RunOnce, tasks).
    /// </summary>
    internal static (bool Machine, string SubKey)? ApprovedLocation(StartupSource source) => source switch
    {
        StartupSource.RunUser => (false, ApprovedRun),
        StartupSource.RunMachine => (true, ApprovedRun),
        StartupSource.RunMachine32 => (true, ApprovedRun32),
        StartupSource.StartupFolderUser => (false, ApprovedFolder),
        StartupSource.StartupFolderCommon => (true, ApprovedFolder),
        _ => null,
    };

    private const string RemovedBackup = @"SOFTWARE\PowerX\RemovedRunOnce";

    /// <summary>
    /// Delete a Run or RunOnce value so it won't run again. The name + value + hive are stashed
    /// under HKCU\SOFTWARE\PowerX\RemovedRunOnce first so it can be put back by hand.
    /// </summary>
    public static ActionResult Remove(StartupEntry entry)
        => Remove(entry, Registry.CurrentUser, Registry.LocalMachine);

    internal static ActionResult Remove(StartupEntry entry, RegistryKey user, RegistryKey machineRoot)
    {
        if (!CanRemove(entry) || RegistryLocation(entry.Source) is not { } location)
            return ActionResult.Fail("This entry can't be removed here. Use the On/Off switch instead.");
        var (machine, subKey) = location;
        try
        {
            var root = machine ? machineRoot : user;
            using var key = root.OpenSubKey(subKey, writable: true);
            if (key is null) return ActionResult.Ok;   // key not present, nothing to remove

            // Unexpanded and with its type: a REG_EXPAND_SZ command such as
            // "%ProgramFiles%\App\app.exe" used to be stashed as the expanded REG_SZ text, so the
            // copy put back by hand was not the entry that had been removed.
            object? current = key.GetValue(entry.Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            if (current is null) return ActionResult.Ok;   // already gone
            var kind = key.GetValueKind(entry.Name);

            // A repair or reinstall can replace a broken entry while its confirmation is open.
            // Compare the expanded command the user saw, but back up the original raw value.
            if (key.GetValue(entry.Name) is not string command || command != entry.Command ||
                (entry.IsRun && !ResolveExe(command, entry.Source == StartupSource.RunMachine32).Broken))
                return ActionResult.Fail("This startup entry changed or is no longer missing its program. Rescan and check it again.");

            try
            {
                using var bak = user.CreateSubKey(RemovedBackup, writable: true);
                string hive = machine ? "HKLM" : "HKCU";
                var (backupValue, backupKind) = BackupOf(current, kind);
                bak.SetValue($"{hive}\\{subKey}\\{entry.Name}", backupValue, backupKind);
            }
            catch (Exception ex)
            {
                return ActionResult.Fail("The entry was left in place because its backup could not be saved. " + ex.Message);
            }

            key.DeleteValue(entry.Name, throwOnMissingValue: false);
            return ActionResult.Ok;
        }
        catch (UnauthorizedAccessException) { return ActionResult.Fail("Administrator rights required for this entry."); }
        catch (Exception ex) { return ActionResult.Fail(ex.Message); }
    }

    /// <summary>The value and type to stash a removed Run value as: the original, for the
    /// string types Run keys hold, so it can be copied back exactly; any other type as text.</summary>
    internal static (object Value, RegistryValueKind Kind) BackupOf(object value, RegistryValueKind kind) =>
        kind is RegistryValueKind.String or RegistryValueKind.ExpandString && value is string
            ? (value, kind)
            : (value.ToString() ?? "", RegistryValueKind.String);

    public static ActionResult SetEnabled(StartupEntry entry, bool enabled)
    {
        if (entry.Source == StartupSource.ScheduledTask)
        {
            if (string.IsNullOrWhiteSpace(entry.TaskPath)) return ActionResult.Fail("Missing task path.");
            if (!CanToggle(entry)) return ActionResult.Fail("Windows needs this task. PowerX leaves it unchanged.");
            return ScheduledTasks.SetEnabled(entry.TaskPath, enabled);
        }

        // RunOnce is not governed by StartupApproved — Windows runs the entry once at the next
        // start regardless. Writing a "disabled" marker here would be a silent no-op, so refuse.
        if (entry.IsRunOnce)
            return ActionResult.Fail(
                "RunOnce entries run a single time at the next sign-in and cannot be disabled. " +
                "Use \"Remove entry\" from the … menu if you don't want it to run.");

        if (ApprovedLocation(entry.Source) is not { } approved)
            return ActionResult.Fail("This entry can't be switched on or off here.");

        try
        {
            var root = approved.Machine ? Registry.LocalMachine : Registry.CurrentUser;
            using var key = root.CreateSubKey(approved.SubKey, writable: true);
            // 12-byte value: first byte 0x02 (enabled) or 0x03 (disabled), rest = timestamp (left 0).
            byte[] value = new byte[12];
            value[0] = (byte)(enabled ? 0x02 : 0x03);
            key.SetValue(entry.Name, value, RegistryValueKind.Binary);
            return ActionResult.Ok;
        }
        catch (UnauthorizedAccessException) { return ActionResult.Fail("Administrator rights required for this entry."); }
        catch (Exception ex) { return ActionResult.Fail(ex.Message); }
    }

    public static ActionResult OpenLocation(StartupEntry entry)
    {
        try
        {
            if (entry.Source is StartupSource.StartupFolderUser)
                return PowerX.Core.Processes.ShellLauncher.Open(UserStartupFolder);
            else if (entry.Source is StartupSource.StartupFolderCommon)
                return PowerX.Core.Processes.ShellLauncher.Open(CommonStartupFolder);
            else if (!string.IsNullOrEmpty(entry.ExecutablePath) && File.Exists(entry.ExecutablePath))
                return PowerX.Core.Processes.ShellLauncher.StartUnelevated(
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
                    $"/select,\"{entry.ExecutablePath}\"");
            else
                return ActionResult.Fail("No file location available for this entry.");
        }
        catch (Exception ex) { return ActionResult.Fail(ex.Message); }
    }

    // ---------------------------------------------------------------- internals

    internal static void ReadRun(List<StartupEntry> list, RegistryKey hive, string subKey, StartupSource source,
        string? approvedKey, RegistryKey? approvedHive)
    {
        using var key = hive.OpenSubKey(subKey);
        if (key is null) return;

        using var approved = approvedKey is not null && approvedHive is not null
            ? approvedHive.OpenSubKey(approvedKey)
            : null;

        foreach (var name in key.GetValueNames())
        {
            if (string.IsNullOrEmpty(name)) continue;
            string command = key.GetValue(name)?.ToString() ?? "";
            var (exe, broken, unavailable) = ResolveExe(command, wow32: source is StartupSource.RunMachine32 or StartupSource.RunOnceMachine32);
            list.Add(new StartupEntry
            {
                Name = name,
                Command = command,
                Source = source,
                Enabled = IsApproved(approved, name),
                ExecutablePath = exe,
                Broken = broken,
                Unavailable = unavailable,
                Publisher = exe is not null ? SafeCompany(exe) : null,
            });
        }
    }

    private static void ReadFolder(List<StartupEntry> list, string folder, StartupSource source, RegistryKey approvedHive)
    {
        if (!Directory.Exists(folder)) return;
        using var approved = approvedHive.OpenSubKey(ApprovedFolder);
        foreach (var file in Directory.EnumerateFiles(folder))
        {
            if (file.EndsWith("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
            string name = Path.GetFileName(file);
            string? exe = null;
            bool broken = false, unavailable = false;
            if (file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                exe = file;
            }
            else if (file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
            {
                string? target = Interop.ShellLink.ResolveTarget(file);
                if (target is not null && File.Exists(target)) exe = target;
                // The shortcut resolves, but the target is not there: gone, unless it is on a
                // drive or share that is simply not connected right now.
                else if (target is not null && !RootAvailable(target)) unavailable = true;
                else if (target is not null) broken = true;
            }
            list.Add(new StartupEntry
            {
                Name = name,
                Command = exe is not null && !file.Equals(exe, StringComparison.OrdinalIgnoreCase) ? $"{file}  →  {exe}" : file,
                Source = source,
                Enabled = IsApproved(approved, name),
                ExecutablePath = exe,
                Broken = broken,
                Unavailable = unavailable,
                Publisher = exe is not null ? SafeCompany(exe) : null,
            });
        }
    }

    private static bool IsApproved(RegistryKey? approved, string name)
    {
        if (approved?.GetValue(name) is not byte[] b || b.Length == 0) return true;
        return (b[0] & 0x01) == 0; // bit 0 set => disabled
    }

    /// <summary>Resolves a Run-key command to the program file it points at. When the file cannot
    /// be found, <c>Broken</c> says whether the command actually named a specific path (so it is a
    /// leftover worth flagging) as opposed to a bare command name PowerX did not try to search
    /// PATH for, and <c>Unavailable</c> that the path is on a drive or share that is not
    /// reachable now, so it could not be checked either way.</summary>
    /// <param name="wow32">The entry comes from a WOW6432Node key (see <see cref="Wow32Candidates"/>).</param>
    internal static (string? Exe, bool Broken, bool Unavailable) ResolveExe(string command, bool wow32 = false)
        // Full paths only: a bare name ("helper.exe --tray") is not looked up by Windows in PowerX's
        // current directory, and a file of that name there would be shown, and delayed, in its place.
        => ResolveExe(command, wow32, p => Path.IsPathFullyQualified(p) && File.Exists(p), RootAvailable, Environment.GetEnvironmentVariable);

    /// <summary><see cref="ResolveExe(string, bool)"/> with the file system and environment passed
    /// in, so the decision can be tested without real drives.</summary>
    internal static (string? Exe, bool Broken, bool Unavailable) ResolveExe(string command, bool wow32,
        Func<string, bool> fileExists, Func<string, bool> rootAvailable, Func<string, string?> env)
    {
        command = command.Trim();
        if (command.Length == 0) return (null, false, false);

        // Handles a quoted path, and an unquoted path that itself contains spaces
        // (e.g. C:\Program Files\App\app.exe --flag), by splitting at the .exe boundary.
        string raw = InstalledPrograms.SplitCommand(command).File;

        try
        {
            string path = Expand(raw, env);
            if (fileExists(path)) return (FullPath(path), false, false);

            // A 32-bit installer may have meant its path the way a 32-bit process sees it.
            if (wow32)
                foreach (var alt in Wow32Candidates(raw, env))
                    if (fileExists(alt)) return (FullPath(alt), false, false);

            bool looksLikeASpecificPath = path.Length > 2 && (path[1] == ':' || path.StartsWith(@"\\", StringComparison.Ordinal));
            if (!looksLikeASpecificPath) return (null, false, false);

            // A program on an unplugged USB drive or an offline network share is not missing,
            // it is out of reach: flagging it Broken offered a working entry for removal.
            if (PathRoot(path) is { } root && !rootAvailable(root)) return (null, false, true);
            return (null, true, false);
        }
        catch { return (null, false, false); }
    }

    private static string FullPath(string path)
    {
        try { return Path.GetFullPath(path); } catch { return path; }
    }

    /// <summary>Expands %NAME% references the way ExpandEnvironmentStrings does: a name with no
    /// value is left as written.</summary>
    internal static string Expand(string text, Func<string, string?> env)
    {
        if (text.IndexOf('%') < 0) return text;
        var sb = new System.Text.StringBuilder(text.Length);
        int i = 0;
        while (i < text.Length)
        {
            int open = text.IndexOf('%', i);
            int close = open < 0 ? -1 : text.IndexOf('%', open + 1);
            if (close < 0) { sb.Append(text, i, text.Length - i); break; }
            sb.Append(text, i, open - i);
            string name = text[(open + 1)..close];
            if (name.Length > 0 && env(name) is { } value) { sb.Append(value); i = close + 1; }
            else { sb.Append('%').Append(name); i = close; }   // the closing % may open the next name
        }
        return sb.ToString();
    }

    /// <summary>
    /// The other ways a path from a WOW6432Node Run key can be meant. Explorer, which starts Run
    /// entries, is a 64-bit process, so it runs the path as written with the 64-bit environment
    /// (checked first, in <see cref="ResolveExe(string, bool)"/>). But a 32-bit installer that
    /// wrote <c>%ProgramFiles%</c> or <c>%windir%\System32</c> saw them as
    /// <c>Program Files (x86)</c> and <c>SysWOW64</c>, and <c>Sysnative</c> as the real
    /// System32; where the program is only found that way the entry is not a leftover, so it
    /// must not be flagged Broken and offered for removal.
    /// </summary>
    internal static IEnumerable<string> Wow32Candidates(string rawPath, Func<string, string?> env)
    {
        string? Env32(string name) => name.ToUpperInvariant() switch
        {
            "PROGRAMFILES" => env("ProgramFiles(x86)") ?? env(name),
            "COMMONPROGRAMFILES" => env("CommonProgramFiles(x86)") ?? env(name),
            _ => env(name),
        };

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { Expand(rawPath, env) };
        string as32 = Expand(rawPath, Env32);
        if (seen.Add(as32)) yield return as32;

        string? windir = env("SystemRoot") ?? env("windir");
        if (string.IsNullOrEmpty(windir)) yield break;
        windir = windir.TrimEnd('\\');
        foreach (var (from, to) in new[] { ("System32", "SysWOW64"), ("Sysnative", "System32") })
        {
            string prefix = $@"{windir}\{from}\";
            if (as32.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                string swapped = $@"{windir}\{to}\" + as32[prefix.Length..];
                if (seen.Add(swapped)) yield return swapped;
            }
        }
    }

    /// <summary>The drive (<c>E:\</c>) or share (<c>\\server\share\</c>) a path lives on, or null
    /// for anything else (a relative path, a <c>\\?\</c> device path).</summary>
    internal static string? PathRoot(string path)
    {
        if (path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '\\' or '/')
            return path[..2] + "\\";
        if (!path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith(@"\\?\", StringComparison.Ordinal)
            || path.StartsWith(@"\\.\", StringComparison.Ordinal))
            return null;
        int server = path.IndexOf('\\', 2);
        if (server <= 2) return null;
        int share = path.IndexOf('\\', server + 1);
        if (share < 0) share = path.Length;
        if (share == server + 1) return null;
        return path[..share] + "\\";
    }

    /// <summary>The drive or share the path is on is there (or the path has no such root). Only
    /// asked after the file itself was not found, so a reachable drive costs nothing extra.</summary>
    private static bool RootAvailable(string path)
    {
        try { return PathRoot(path) is not { } root || Directory.Exists(root); }
        catch { return true; }
    }

    private static string? SafeCompany(string exe)
    {
        try { return FileVersionInfo.GetVersionInfo(exe).CompanyName?.Trim() is { Length: > 0 } c ? c : null; }
        catch { return null; }
    }

    private static string UserStartupFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        @"Microsoft\Windows\Start Menu\Programs\Startup");

    private static string CommonStartupFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        @"Microsoft\Windows\Start Menu\Programs\Startup");
}
