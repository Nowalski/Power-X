using System.Runtime.Versioning;
using Microsoft.Win32;
using PowerX.Core.Diagnostics;

namespace PowerX.Core.Startup;

public enum AutostartHijackKind
{
    /// <summary>Winlogon "Shell" is not Explorer, or starts something next to it.</summary>
    WinlogonShell,
    /// <summary>Winlogon "Userinit" starts something besides userinit.exe.</summary>
    WinlogonUserinit,
    /// <summary>An Image File Execution Options "Debugger": Windows runs that instead of the program.</summary>
    ImageFileDebugger,
    /// <summary>AppInit_DLLs: DLLs loaded into every program that uses user32.dll.</summary>
    AppInitDlls,
    /// <summary>AppCertDlls: DLLs loaded into every program that starts another program.</summary>
    AppCertDlls,
    /// <summary>The legacy "load" / "run" values under HKCU\...\Windows NT\CurrentVersion\Windows.</summary>
    LegacyLoad,
}

/// <summary>One autostart location that holds something other than the Windows default.</summary>
public sealed record AutostartHijack
{
    public required AutostartHijackKind Kind { get; init; }
    public required RecommendationImpact Severity { get; init; }
    /// <summary>The registry key, e.g. <c>HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon</c>.</summary>
    public required string Location { get; init; }
    public required string ValueName { get; init; }
    /// <summary>The value as stored.</summary>
    public required string Value { get; init; }
    /// <summary>For an IFEO entry, the program it hijacks ("sethc.exe"); otherwise null.</summary>
    public string? Target { get; init; }
    public required string Title { get; init; }
    /// <summary>What it means and what to do, in plain English.</summary>
    public required string Explanation { get; init; }
}

public sealed record AutostartHijackReport
{
    public IReadOnlyList<AutostartHijack> Findings { get; init; } = [];
    /// <summary>The keys that were read (and the ones that could not be, with the reason).</summary>
    public IReadOnlyList<string> Checked { get; init; } = [];
    public IReadOnlyList<string> Errors { get; init; } = [];
}

/// <summary>
/// The autostart locations Autoruns looks at that the Startup page does not: Winlogon Shell and
/// Userinit, Image File Execution Options debuggers, AppInit_DLLs and AppCertDlls, and the legacy
/// "load"/"run" values. Malware uses them because few tools show them; on a normal PC they hold
/// the Windows default and nothing is reported. Read-only: PowerX never changes these keys.
/// The checks are pure functions over the values (testable anywhere); <see cref="Read"/> is the
/// only part that touches the registry.
/// </summary>
public static class AutostartHijacks
{
    public const string WinlogonKey = @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon";
    public const string UserWinlogonKey = @"HKCU\Software\Microsoft\Windows NT\CurrentVersion\Winlogon";
    public const string IfeoKey = @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options";
    public const string IfeoKey32 = @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows NT\CurrentVersion\Image File Execution Options";
    public const string WindowsKey = @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Windows";
    public const string WindowsKey32 = @"HKLM\SOFTWARE\WOW6432Node\Microsoft\Windows NT\CurrentVersion\Windows";
    public const string AppCertKey = @"HKLM\SYSTEM\CurrentControlSet\Control\Session Manager\AppCertDlls";
    public const string UserWindowsKey = @"HKCU\Software\Microsoft\Windows NT\CurrentVersion\Windows";

    // Programs an IFEO debugger on which is a known attack: the accessibility tools reachable
    // from the sign-in screen (the "sticky keys" backdoor gives a SYSTEM prompt there), and the
    // security and repair tools malware stops from opening.
    private static readonly HashSet<string> SensitiveTargets = new(StringComparer.OrdinalIgnoreCase)
    {
        "sethc.exe", "utilman.exe", "osk.exe", "magnify.exe", "narrator.exe", "displayswitch.exe",
        "atbroker.exe", "voiceaccess.exe",
        "taskmgr.exe", "regedit.exe", "msconfig.exe", "cmd.exe", "powershell.exe", "pwsh.exe",
        "mmc.exe", "rstrui.exe", "explorer.exe", "userinit.exe", "winlogon.exe", "lsass.exe",
        "msmpeng.exe", "mpcmdrun.exe", "msascui.exe", "securityhealthsystray.exe", "securityhealthservice.exe",
        "sechealthui.exe", "smartscreen.exe", "mrt.exe", "mbam.exe", "mbamtray.exe", "malwarebytes.exe",
        "procexp.exe", "procexp64.exe", "autoruns.exe", "autoruns64.exe", "tcpview.exe",
    };

    // Tools that legitimately register themselves as Task Manager's replacement this way.
    private static readonly string[] TaskManagerReplacements =
        ["procexp.exe", "procexp64.exe", "procexp64a.exe", "processhacker.exe", "systeminformer.exe"];

    // Debuggers developers set on purpose.
    private static readonly string[] DeveloperDebuggers =
        ["vsjitdebugger.exe", "windbg.exe", "windbgx.exe", "cdb.exe", "ntsd.exe", "devenv.exe"];

    // Telemetry and nag programs that privacy tools block with an IFEO debugger.
    private static readonly HashSet<string> CommonlyBlockedTelemetry = new(StringComparer.OrdinalIgnoreCase)
    {
        "compattelrunner.exe", "devicecensus.exe", "musnotification.exe", "musnotificationux.exe",
        "gamebarpresencewriter.exe", "searchui.exe", "remsh.exe", "sihclient.exe", "wsqmcons.exe",
        "aggregatorhost.exe", "software_reporter_tool.exe",
    };

    /// <summary>The Winlogon Shell value at <paramref name="location"/>. In HKLM the default is
    /// <c>explorer.exe</c>; a per-user value (HKCU) does not exist on a normal PC, so any one is
    /// reported. Null or empty reports nothing.</summary>
    public static AutostartHijack? CheckShell(string? value, string location, string windowsDir)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var parts = SplitList(value, ',');
        bool perUser = location.StartsWith("HKCU", StringComparison.OrdinalIgnoreCase);
        if (!perUser && parts.Count == 1 && IsWindowsProgram(parts[0], "explorer.exe", windowsDir, allowSystem32: false))
            return null;

        bool hasExplorer = parts.Any(p => IsWindowsProgram(p, "explorer.exe", windowsDir, allowSystem32: false));
        string extra = hasExplorer
            ? "It starts something next to Explorer every time anyone signs in."
            : "Windows starts this instead of the normal desktop (Explorer) when you sign in.";
        return new AutostartHijack
        {
            Kind = AutostartHijackKind.WinlogonShell,
            Severity = RecommendationImpact.High,
            Location = location,
            ValueName = "Shell",
            Value = value,
            Title = perUser ? "A per-user sign-in shell is set" : "The sign-in shell is not the normal Windows desktop",
            Explanation = extra + " Malware uses this to start before anything else. Kiosk and "
                + "custom-shell setups set it on purpose; if this PC is not one of those, run a full Defender "
                + "scan, then set it back to explorer.exe.",
        };
    }

    /// <summary>The Winlogon Userinit value. The default is <c>C:\Windows\system32\userinit.exe,</c>
    /// (the trailing comma is normal); anything else in the list is started at every sign-in.</summary>
    public static AutostartHijack? CheckUserinit(string? value, string windowsDir)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var parts = SplitList(value, ',');
        var extra = parts.Where(p => !IsWindowsProgram(p, "userinit.exe", windowsDir, allowSystem32: true)).ToList();
        bool missing = parts.Count == extra.Count;
        if (extra.Count == 0) return null;
        return new AutostartHijack
        {
            Kind = AutostartHijackKind.WinlogonUserinit,
            Severity = RecommendationImpact.High,
            Location = WinlogonKey,
            ValueName = "Userinit",
            Value = value,
            Title = missing ? "Sign-in does not run Windows' userinit.exe" : "Something extra starts with userinit.exe at sign-in",
            Explanation = $"Windows runs every program in this list at each sign-in: {string.Join(", ", extra)}. "
                + "The default is only userinit.exe, and malware adds itself here because few tools show it. "
                + "If you did not add this, run a full Defender scan; the default value is "
                + windowsDir.TrimEnd('\\') + @"\system32\userinit.exe,",
        };
    }

    /// <summary>The Image File Execution Options entries that have a Debugger value. Windows runs
    /// the debugger instead of the program, so this can hijack a program or stop it starting.</summary>
    public static List<AutostartHijack> CheckDebuggers(IEnumerable<(string Image, string? Debugger)> entries, string location)
    {
        var list = new List<AutostartHijack>();
        foreach (var (image, debugger) in entries)
        {
            if (string.IsNullOrWhiteSpace(debugger) || string.IsNullOrWhiteSpace(image)) continue;
            string tool = ProgramName(debugger);
            RecommendationImpact severity;
            string title, why;
            if (image.Equals("taskmgr.exe", StringComparison.OrdinalIgnoreCase) && TaskManagerReplacements.Contains(tool, StringComparer.OrdinalIgnoreCase))
            {
                severity = RecommendationImpact.Low;
                title = $"{tool} replaces Task Manager";
                why = "Process Explorer, Process Hacker and System Informer offer to replace Task Manager this way. Nothing to do if you chose that.";
            }
            else if (DeveloperDebuggers.Contains(tool, StringComparer.OrdinalIgnoreCase) && !SensitiveTargets.Contains(image))
            {
                severity = RecommendationImpact.Low;
                title = $"{image} always starts under a debugger";
                why = "Developers set this to debug a program from its first instruction. Remove it when you are done; the program runs slower and may not start without the debugger.";
            }
            else if (SensitiveTargets.Contains(image))
            {
                severity = RecommendationImpact.High;
                title = $"{image} is hijacked: Windows runs {tool} instead";
                why = IsAccessibilityTool(image)
                    ? "This is the \"sticky keys\" backdoor: the accessibility tools can be opened from the sign-in screen, so whatever runs instead gets full control of the PC without a password. Unless you set this yourself, treat the PC as compromised: run a full Defender scan and remove the entry."
                    : "Malware does this to stop security and repair tools from opening, or to run itself in their place. Unless you set this yourself, run a full Defender scan and remove the entry.";
            }
            else if (CommonlyBlockedTelemetry.Contains(image))
            {
                severity = RecommendationImpact.Low;
                title = $"{image} is blocked from starting";
                why = "Privacy tools stop telemetry programs this way. Nothing to do if you used one; remove the entry if a Windows feature stops working.";
            }
            else
            {
                severity = RecommendationImpact.Medium;
                title = $"{image} is redirected: Windows runs {tool} instead";
                why = "Every time this program starts, Windows runs the debugger instead. Some tools block programs this way, and malware uses it to run itself. If you do not recognise it, remove the entry and run a Defender scan.";
            }
            list.Add(new AutostartHijack
            {
                Kind = AutostartHijackKind.ImageFileDebugger,
                Severity = severity,
                Location = location + "\\" + image,
                ValueName = "Debugger",
                Value = debugger,
                Target = image,
                Title = title,
                Explanation = why,
            });
        }
        return list;
    }

    /// <summary>AppInit_DLLs at <paramref name="location"/>: loaded into every program that uses
    /// user32.dll when <paramref name="loadAppInit"/> is 1. A list that is switched off is Low.</summary>
    public static AutostartHijack? CheckAppInit(string? dlls, int? loadAppInit, string location)
    {
        var list = SplitList(dlls ?? "", ',', ' ');
        if (list.Count == 0) return null;
        bool on = loadAppInit is 1;
        return new AutostartHijack
        {
            Kind = AutostartHijackKind.AppInitDlls,
            Severity = on ? RecommendationImpact.High : RecommendationImpact.Low,
            Location = location,
            ValueName = "AppInit_DLLs",
            Value = dlls!,
            Title = on ? "A DLL is loaded into every program (AppInit_DLLs)" : "AppInit_DLLs lists a DLL, but loading is switched off",
            Explanation = on
                ? $"Windows loads {string.Join(", ", list)} into every program with a window. Microsoft deprecated this, and Windows skips it while Secure Boot is on; today it is mostly used by malware and old adware. If you do not recognise it, run a full Defender scan."
                : $"{string.Join(", ", list)} is listed but LoadAppInit_DLLs is 0, so Windows does not load it. Probably left behind by an uninstalled program.",
        };
    }

    /// <summary>The values under AppCertDlls. The key does not exist on a normal PC; each DLL in it
    /// is loaded into every program that starts another program.</summary>
    public static List<AutostartHijack> CheckAppCert(IEnumerable<(string Name, string? Value)> values) =>
        values.Where(v => !string.IsNullOrWhiteSpace(v.Value))
            .Select(v => new AutostartHijack
            {
                Kind = AutostartHijackKind.AppCertDlls,
                Severity = RecommendationImpact.High,
                Location = AppCertKey,
                ValueName = v.Name,
                Value = v.Value!,
                Title = "A DLL is loaded into every program that starts another (AppCertDlls)",
                Explanation = $"Windows loads {v.Value} into every program that starts a process. Almost nothing legitimate uses this; if you do not recognise it, run a full Defender scan.",
            }).ToList();

    /// <summary>The legacy "load" and "run" values under the user's Windows key, which Windows
    /// still honours at sign-in. Empty on a normal PC.</summary>
    public static List<AutostartHijack> CheckLegacyLoad(string? load, string? run)
    {
        var list = new List<AutostartHijack>();
        void Add(string name, string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            list.Add(new AutostartHijack
            {
                Kind = AutostartHijackKind.LegacyLoad,
                Severity = RecommendationImpact.Medium,
                Location = UserWindowsKey,
                ValueName = name,
                Value = value,
                Title = $"A program starts from the legacy \"{name}\" value",
                Explanation = $"Windows starts {value} at sign-in from a Windows 3.1-era setting that the Startup page and Task Manager do not show. Modern programs do not use it; malware does. If you do not recognise it, run a full Defender scan.",
            });
        }
        Add("load", load);
        Add("run", run);
        return list;
    }

    /// <summary>All the checks over values already read; <see cref="Read"/> feeds it the registry.</summary>
    public static List<AutostartHijack> Analyze(AutostartValues v)
    {
        var list = new List<AutostartHijack>();
        void Add(AutostartHijack? h) { if (h is not null) list.Add(h); }
        Add(CheckShell(v.Shell, WinlogonKey, v.WindowsDir));
        Add(CheckShell(v.UserShell, UserWinlogonKey, v.WindowsDir));
        Add(CheckUserinit(v.Userinit, v.WindowsDir));
        list.AddRange(CheckDebuggers(v.Debuggers, IfeoKey));
        // Since Windows 7 the 32-bit view of this key is the same key, so every entry was listed
        // twice. Only one that the 64-bit view does not have is worth a second line.
        list.AddRange(CheckDebuggers(v.Debuggers32.Where(e => !v.Debuggers.Any(d =>
            string.Equals(d.Image, e.Image, StringComparison.OrdinalIgnoreCase) && d.Debugger == e.Debugger)), IfeoKey32));
        Add(CheckAppInit(v.AppInitDlls, v.LoadAppInitDlls, WindowsKey));
        Add(CheckAppInit(v.AppInitDlls32, v.LoadAppInitDlls32, WindowsKey32));
        list.AddRange(CheckAppCert(v.AppCertDlls));
        list.AddRange(CheckLegacyLoad(v.LegacyLoad, v.LegacyRun));
        return list.OrderBy(h => h.Severity).ThenBy(h => h.Kind).ThenBy(h => h.Target, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Reads the keys (64-bit and, on 64-bit Windows, 32-bit views) and analyzes them.
    /// A key that cannot be read is listed in <see cref="AutostartHijackReport.Errors"/>; the rest still run.</summary>
    [SupportedOSPlatform("windows")]
    public static AutostartHijackReport Read()
    {
        var errors = new List<string>();
        var checkedKeys = new List<string>();
        T Try<T>(string key, Func<T> read, T fallback)
        {
            try { var r = read(); checkedKeys.Add(key); return r; }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
                errors.Add($"{key}: {ex.Message}");
                return fallback;
            }
        }

        bool is64 = Environment.Is64BitOperatingSystem;
        using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, is64 ? RegistryView.Registry64 : RegistryView.Default);
        using var hklm32 = is64 ? RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32) : null;
        const string winlogon = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon";
        const string ifeo = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options";
        const string windows = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Windows";

        string? shell = null, userinit = null;
        Try(WinlogonKey, () =>
        {
            using var k = hklm.OpenSubKey(winlogon);
            shell = Str(k, "Shell");
            userinit = Str(k, "Userinit");
            return 0;
        }, 0);
        string? userShell = Try(UserWinlogonKey, () => { using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows NT\CurrentVersion\Winlogon"); return Str(k, "Shell"); }, null);

        var debuggers = Try(IfeoKey, () => Debuggers(hklm, ifeo), []);
        var debuggers32 = hklm32 is null ? [] : Try(IfeoKey32, () => Debuggers(hklm32, ifeo), []);

        (string? dlls, int? load) AppInit(RegistryKey root)
        {
            using var k = root.OpenSubKey(windows);
            return (Str(k, "AppInit_DLLs"), k?.GetValue("LoadAppInit_DLLs") is int i ? i : null);
        }
        var appInit = Try(WindowsKey, () => AppInit(hklm), (null, null));
        var appInit32 = hklm32 is null ? (null, null) : Try(WindowsKey32, () => AppInit(hklm32), (null, null));

        var appCert = Try(AppCertKey, () =>
        {
            using var k = hklm.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\AppCertDlls");
            return k is null ? [] : k.GetValueNames().Select(n => (n, Str(k, n))).ToList();
        }, new List<(string, string?)>());

        var legacy = Try(UserWindowsKey, () =>
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows NT\CurrentVersion\Windows");
            return (Str(k, "load"), Str(k, "run"));
        }, ((string?)null, (string?)null));

        var values = new AutostartValues
        {
            WindowsDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows) is { Length: > 0 } w ? w : @"C:\Windows",
            Shell = shell,
            UserShell = userShell,
            Userinit = userinit,
            Debuggers = debuggers,
            Debuggers32 = debuggers32,
            AppInitDlls = appInit.dlls,
            LoadAppInitDlls = appInit.load,
            AppInitDlls32 = appInit32.dlls,
            LoadAppInitDlls32 = appInit32.load,
            AppCertDlls = appCert,
            LegacyLoad = legacy.Item1,
            LegacyRun = legacy.Item2,
        };
        return new AutostartHijackReport { Findings = Analyze(values), Checked = checkedKeys, Errors = errors };
    }

    [SupportedOSPlatform("windows")]
    private static List<(string, string?)> Debuggers(RegistryKey root, string path)
    {
        var list = new List<(string, string?)>();
        using var ifeo = root.OpenSubKey(path);
        if (ifeo is null) return list;
        foreach (var name in ifeo.GetSubKeyNames())
        {
            try
            {
                using var sub = ifeo.OpenSubKey(name);
                if (Str(sub, "Debugger") is { Length: > 0 } d) list.Add((name, d));
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        }
        return list;
    }

    [SupportedOSPlatform("windows")]
    private static string? Str(RegistryKey? key, string name) => key?.GetValue(name) switch
    {
        string s => s,
        string[] multi => string.Join(",", multi),
        _ => null,
    };

    /// <summary>The entries of a list value, trimmed and unquoted, empty ones dropped.</summary>
    internal static List<string> SplitList(string value, params char[] separators) =>
        value.Split(separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.Trim('"').Trim())
            .Where(p => p.Length > 0)
            .ToList();

    /// <summary>The file name of the program a command line starts ("C:\x\procexp64.exe /e" → "procexp64.exe").</summary>
    internal static string ProgramName(string command)
    {
        string c = command.Trim();
        string exe;
        if (c.StartsWith('"'))
        {
            int end = c.IndexOf('"', 1);
            exe = end > 0 ? c[1..end] : c.Trim('"');
        }
        else
        {
            int dot = c.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            exe = dot >= 0 ? c[..(dot + 4)] : c.Split(' ', 2)[0];
        }
        int slash = exe.LastIndexOfAny(['\\', '/']);
        return slash >= 0 ? exe[(slash + 1)..] : exe;
    }

    /// <summary><paramref name="entry"/> names Windows' own <paramref name="file"/>: bare, or in the
    /// Windows folder (or system32 when <paramref name="allowSystem32"/>), with %SystemRoot% or %windir%.</summary>
    internal static bool IsWindowsProgram(string entry, string file, string windowsDir, bool allowSystem32)
    {
        string e = entry.Trim().Trim('"');
        e = ReplaceIgnoreCase(e, "%SystemRoot%", windowsDir);
        e = ReplaceIgnoreCase(e, "%windir%", windowsDir);
        e = e.Replace('/', '\\');
        if (e.Equals(file, StringComparison.OrdinalIgnoreCase)) return true;
        string win = windowsDir.TrimEnd('\\', '/').Replace('/', '\\');
        if (e.Equals(win + "\\" + file, StringComparison.OrdinalIgnoreCase)) return true;
        if (allowSystem32 && (e.Equals(win + "\\system32\\" + file, StringComparison.OrdinalIgnoreCase)
            || e.Equals("system32\\" + file, StringComparison.OrdinalIgnoreCase)))
            return true;
        return false;
    }

    private static string ReplaceIgnoreCase(string s, string what, string with) =>
        s.Replace(what, with, StringComparison.OrdinalIgnoreCase);

    private static bool IsAccessibilityTool(string image) => image.ToLowerInvariant() is
        "sethc.exe" or "utilman.exe" or "osk.exe" or "magnify.exe" or "narrator.exe" or "displayswitch.exe" or "atbroker.exe" or "voiceaccess.exe";
}

/// <summary>The raw registry values <see cref="AutostartHijacks.Analyze"/> looks at.</summary>
public sealed record AutostartValues
{
    public string WindowsDir { get; init; } = @"C:\Windows";
    public string? Shell { get; init; }
    public string? UserShell { get; init; }
    public string? Userinit { get; init; }
    public IReadOnlyList<(string Image, string? Debugger)> Debuggers { get; init; } = [];
    public IReadOnlyList<(string Image, string? Debugger)> Debuggers32 { get; init; } = [];
    public string? AppInitDlls { get; init; }
    public int? LoadAppInitDlls { get; init; }
    public string? AppInitDlls32 { get; init; }
    public int? LoadAppInitDlls32 { get; init; }
    public IReadOnlyList<(string Name, string? Value)> AppCertDlls { get; init; } = [];
    public string? LegacyLoad { get; init; }
    public string? LegacyRun { get; init; }
}
