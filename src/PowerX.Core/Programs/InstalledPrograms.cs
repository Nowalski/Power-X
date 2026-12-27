using System.Diagnostics;
using System.Globalization;
using Microsoft.Win32;
using PowerX.Core.Processes;

namespace PowerX.Core.Programs;

public sealed record InstalledProgram
{
    public required string Name { get; init; }
    public string Version { get; init; } = "";
    public string Publisher { get; init; } = "";
    public DateTimeOffset? InstalledOn { get; init; }
    public long EstimatedSizeBytes { get; init; }
    public required string UninstallCommand { get; init; }
    public string? QuietUninstallCommand { get; init; }
    public bool IsMsi { get; init; }
    public string Scope { get; init; } = "";   // "machine" / "machine (32-bit)" / "user"

    /// <summary>The name of its key under <c>Uninstall</c>, which its uninstaller removes.</summary>
    public string KeyName { get; init; } = "";

    /// <summary>
    /// True for an entry under HKCU. Any program the user runs can write those, so its
    /// uninstall command is not trusted with PowerX's administrator rights.
    /// </summary>
    public bool IsPerUser => Scope == "user";
}

/// <summary>
/// Classic (Win32/MSI) installed programs from the <c>Uninstall</c> registry keys —
/// the same source as Settings > Apps > Installed apps. Uninstall launches the program's
/// own uninstaller; PowerX does not delete anything itself.
/// </summary>
public static class InstalledPrograms
{
    private const string UninstallSub = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string UninstallSub32 = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall";

    public static IReadOnlyList<InstalledProgram> Enumerate()
    {
        var result = new List<InstalledProgram>();
        Read(Registry.LocalMachine, UninstallSub, "machine", result);
        Read(Registry.LocalMachine, UninstallSub32, "machine (32-bit)", result);
        Read(Registry.CurrentUser, UninstallSub, "user", result);

        return Dedupe(result);
    }

    /// <summary>One row per program: the 64-bit and 32-bit machine keys can both list it. A copy
    /// installed for this user only is its own install with its own uninstaller, so it is kept
    /// beside an all-users one of the same version; it used to be dropped from the list.</summary>
    internal static IReadOnlyList<InstalledProgram> Dedupe(IEnumerable<InstalledProgram> programs) => programs
        .GroupBy(p => (p.Name, p.Version, p.IsPerUser))
        .Select(g => g.First())
        .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
        .ToList();

    /// <summary>
    /// Whether the program's own registry entry is still there. Its uninstaller takes the entry
    /// away when it is done, often after starting a copy of itself and ending, so waiting for the
    /// started process says little. True when it cannot be told.
    /// </summary>
    public static bool IsListed(InstalledProgram program)
    {
        if (program.KeyName.Length == 0) return true;
        var (hive, sub) = program.Scope switch
        {
            "user" => (Registry.CurrentUser, UninstallSub),
            "machine (32-bit)" => (Registry.LocalMachine, UninstallSub32),
            _ => (Registry.LocalMachine, UninstallSub),
        };
        return IsListed(hive, sub, program.KeyName);
    }

    internal static bool IsListed(RegistryKey hive, string sub, string keyName)
    {
        try
        {
            using var key = hive.OpenSubKey(sub + "\\" + keyName);
            return key is not null;
        }
        catch (Exception ex) when (IsUnreadable(ex)) { return true; }
    }

    /// <summary>
    /// The arguments that make Windows Installer uninstall. Many MSI entries register
    /// "MsiExec.exe /I{product}", which opens the setup again (change or repair, or its files
    /// installed once more). Settings ignores that switch for an MSI and asks for a removal, which
    /// is /X. Only the bare "/I{product}" is changed; anything with more to it runs as written.
    /// </summary>
    internal static string UninstallArguments(string file, string args)
    {
        string name = file[(file.LastIndexOfAny(['\\', '/']) + 1)..];
        if (!name.Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase) && !name.Equals("msiexec", StringComparison.OrdinalIgnoreCase))
            return args;
        string a = args.Trim();
        return a.StartsWith("/I", StringComparison.OrdinalIgnoreCase) && Guid.TryParseExact(a[2..].Trim(), "B", out _)
            ? "/X" + a[2..].Trim() : args;
    }

    public static ActionResult Uninstall(InstalledProgram program, bool quiet)
    {
        string command = (quiet ? program.QuietUninstallCommand : null) ?? program.UninstallCommand;
        if (string.IsNullOrWhiteSpace(command)) return ActionResult.Fail("This program has no uninstall command.");

        try
        {
            var (file, args) = SplitCommand(command);
            args = UninstallArguments(file, args);

            // A per-user entry runs with the user's own rights, like Settings does it. If the
            // uninstaller needs elevation it asks through the normal UAC prompt.
            if (program.IsPerUser) return ShellLauncher.StartUnelevated(file, args);

            Process.Start(new ProcessStartInfo(ResolveSystemTool(file, Environment.SystemDirectory), args) { UseShellExecute = true });
            return ActionResult.Ok;
        }
        catch (Exception ex)
        {
            return ActionResult.Fail(ex.Message);
        }
    }

    /// <summary>
    /// The System32 copy of a program named without a folder, when there is one. Every MSI entry
    /// says "MsiExec.exe /X{...}", and the shell resolves a bare name through the user's own App
    /// Paths (HKCU), which any program of the user can point at itself to be started elevated here.
    /// </summary>
    internal static string ResolveSystemTool(string file, string systemDirectory)
    {
        if (file.Length == 0 || file.IndexOfAny(['\\', '/', ':']) >= 0) return file;
        string full = Path.Combine(systemDirectory, Path.HasExtension(file) ? file : file + ".exe");
        return File.Exists(full) ? full : file;
    }

    private static void Read(RegistryKey hive, string sub, string scope, List<InstalledProgram> into)
    {
        using var root = hive.OpenSubKey(sub);
        if (root is null) return;

        foreach (var name in root.GetSubKeyNames())
        {
            try { ReadOne(root, name, scope, into); }
            catch (Exception ex) when (IsUnreadable(ex))
            {
                // One entry locked down by its installer (some security products deny reading
                // their own Uninstall key) used to throw out of Enumerate, and the Programs page
                // showed "Could not read installed programs" instead of every other program.
            }
        }
    }

    /// <summary>A registry or file read that failed because of its permissions or because the
    /// key or file went away meanwhile: skip that one item, keep the rest of the list.</summary>
    internal static bool IsUnreadable(Exception ex) =>
        ex is System.Security.SecurityException or UnauthorizedAccessException or IOException;

    private static void ReadOne(RegistryKey root, string name, string scope, List<InstalledProgram> into)
    {
        using var key = root.OpenSubKey(name);
        if (key is null) return;

        string? display = key.GetValue("DisplayName") as string;
        if (string.IsNullOrWhiteSpace(display)) return;
        if (key.GetValue("SystemComponent") is 1) return;
        if (key.GetValue("ParentKeyName") is string) return;             // component of another product
        string releaseType = key.GetValue("ReleaseType") as string ?? "";
        if (releaseType is "Update" or "Hotfix" or "Security Update") return;
        if (display.StartsWith("KB", StringComparison.OrdinalIgnoreCase) &&
            display.Length > 2 && char.IsDigit(display[2])) return;
        if (display.StartsWith("Update for ", StringComparison.OrdinalIgnoreCase)) return;

        string uninstall = key.GetValue("UninstallString") as string ?? "";
        string quiet = key.GetValue("QuietUninstallString") as string ?? "";
        if (uninstall.Length == 0 && quiet.Length == 0) return;


        into.Add(new InstalledProgram
        {
            Name = display.Trim(),
            Version = (key.GetValue("DisplayVersion") as string ?? "").Trim(),
            Publisher = (key.GetValue("Publisher") as string ?? "").Trim(),
            InstalledOn = ParseInstallDate(key.GetValue("InstallDate") as string),
            EstimatedSizeBytes = SizeBytes(key.GetValue("EstimatedSize")),
            UninstallCommand = uninstall.Length > 0 ? uninstall : quiet,
            QuietUninstallCommand = quiet.Length > 0 ? quiet : null,
            IsMsi = uninstall.Contains("msiexec", StringComparison.OrdinalIgnoreCase),
            Scope = scope,
            KeyName = name,
        });
    }

    /// <summary>
    /// EstimatedSize (KB) in bytes. Some installers write a junk DWORD such as 0xFFFFFFFF, which
    /// reads back as a negative int; that went into the Programs page's total as a negative size,
    /// and the total, cast to unsigned for display, came out as billions of terabytes. A size that
    /// is negative or of another type counts as unknown (0).
    /// </summary>
    internal static long SizeBytes(object? estimatedSizeKb) => estimatedSizeKb switch
    {
        int kb when kb > 0 => kb * 1024L,
        long kb when kb > 0 && kb < long.MaxValue / 1024 => kb * 1024L,
        _ => 0,
    };

    private static DateTimeOffset? ParseInstallDate(string? s) =>
        DateTimeOffset.TryParseExact(s, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d
            : null;

    private static readonly string[] ExeExtensions = [".exe", ".msi", ".cmd", ".bat", ".com"];

    /// <summary>Split a registry UninstallString into an executable path and its arguments.</summary>
    public static (string File, string Args) SplitCommand(string command)
    {
        command = command.Trim();

        // Quoted executable: "…path with spaces…" trailing args
        if (command.StartsWith('"'))
        {
            int end = command.IndexOf('"', 1);
            if (end > 1) return (command[1..end], command[(end + 1)..].Trim());
        }

        // Unquoted: the path itself can contain spaces (e.g. C:\Program Files\App\unins.exe /S).
        // Split at the first executable-extension boundary, not the first space. "First" is
        // across every extension: checking one extension at a time (and the end of the string
        // before anything else) took "cmd.exe /c start C:\Tools\app.exe" as one file name,
        // because it ends in ".exe", and "C:\run.bat --app x.exe --y" as "C:\run.bat --app x.exe".
        // The Startup page then flagged such working Run entries as broken and offered to delete them.
        int best = -1;
        foreach (var ext in ExeExtensions)
        {
            for (int from = 0; from < command.Length;)
            {
                int i = command.IndexOf(ext, from, StringComparison.OrdinalIgnoreCase);
                if (i < 0) break;
                int cut = i + ext.Length;
                if (cut == command.Length || command[cut] == ' ')
                {
                    if (best < 0 || cut < best) best = cut;
                    break;
                }
                from = i + 1;
            }
        }
        if (best > 0)
            return (command[..best], command[best..].Trim());

        // No recognisable extension — fall back to the first space.
        int space = command.IndexOf(' ');
        return space < 0 ? (command, "") : (command[..space], command[(space + 1)..]);
    }
}
