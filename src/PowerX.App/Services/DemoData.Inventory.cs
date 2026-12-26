using System.ServiceProcess;
using PowerX.Core.Debloat;
using PowerX.Core.Programs;
using PowerX.Core.Services;
using PowerX.Core.Transactions;
using PowerX.Core.Tweaks;

namespace PowerX.App.Services;

/// <summary>Sample services, programs and apps, so that demo mode neither shows what is on this PC
/// nor offers to change it. The pages refuse every action on these rows.</summary>
internal static partial class DemoData
{
    // Keep the sample history and the switches in agreement without reading the user's log.
    public static IReadOnlyList<ChangeRecord> TweakHistory()
    {
        var now = DateTimeOffset.Now;
        ChangeRecord Sample(string id, int minutes, bool restore = false) => new()
        {
            TweakId = id, TweakName = TweakCatalog.Default.First(t => t.Id == id).Name,
            Action = restore ? ChangeAction.Revert : ChangeAction.Apply,
            PreviousState = restore ? nameof(TweakState.Applied) : nameof(TweakState.Default),
            ResultingState = restore ? nameof(TweakState.Default) : nameof(TweakState.Applied),
            Success = true, Timestamp = now.AddMinutes(-minutes), WindowsBuild = 26200,
            SessionId = minutes > 1440 ? "demo01" : "demo02",
        };
        return
        [
            Sample("taskbar.hide-widgets", 1620),
            Sample("privacy.advertising-id", 1619),
            Sample("taskbar.hide-widgets", 25, restore: true),
            Sample("explorer.show-file-extensions", 23),
        ];
    }

    public static IReadOnlyList<TweakStatus> TweakStates()
    {
        var history = TweakHistory();
        return TweakCatalog.Default.Select(t => new TweakStatus(t,
            history.LastOrDefault(r => r.TweakId == t.Id)?.Action == ChangeAction.Apply
                ? TweakState.Applied : TweakState.Default, null)).ToList();
    }

    public static IReadOnlyList<ServiceEntry> ServiceList()
    {
        static ServiceEntry S(string name, string display, bool running, ServiceStartMode2 mode, string description, bool core = false) => new()
        {
            Name = name, DisplayName = display, Description = description,
            Status = running ? ServiceControllerStatus.Running : ServiceControllerStatus.Stopped,
            StartMode = mode, CanStop = running, Account = "LocalSystem",
            ImagePath = @"C:\Windows\System32\svchost.exe", IsCritical = core,
        };
        const ServiceStartMode2 auto = ServiceStartMode2.Automatic, late = ServiceStartMode2.AutomaticDelayed,
            manual = ServiceStartMode2.Manual, off = ServiceStartMode2.Disabled;
        return
        [
            S("BITS", "Background Intelligent Transfer Service", false, manual, "Transfers files in the background using idle network bandwidth."),
            S("BFE", "Base Filtering Engine", true, auto, "Manages firewall and Internet Protocol security policies.", core: true),
            S("bthserv", "Bluetooth Support Service", true, manual, "Supports discovery and association of remote Bluetooth devices."),
            S("DiagTrack", "Connected User Experiences and Telemetry", true, auto, "Collects and sends diagnostic and usage data."),
            S("Dhcp", "DHCP Client", true, auto, "Registers and updates IP addresses and DNS records for this computer.", core: true),
            S("Dnscache", "DNS Client", true, auto, "Caches Domain Name System names.", core: true),
            S("MapsBroker", "Downloaded Maps Manager", false, late, "Gives apps access to downloaded maps."),
            S("Spooler", "Print Spooler", true, auto, "Spools print jobs and handles interaction with the printer."),
            S("WSearch", "Windows Search", true, late, "Indexes content for files, mail and other items."),
            S("RemoteRegistry", "Remote Registry", false, off, "Enables remote users to change registry settings on this computer."),
            S("SysMain", "SysMain", true, auto, "Maintains and improves system performance over time."),
            S("Themes", "Themes", true, auto, "Provides user experience theme management.", core: true),
            S("W32Time", "Windows Time", false, manual, "Keeps date and time synchronised on this computer."),
            S("wuauserv", "Windows Update", false, manual, "Detects, downloads and installs updates for Windows and other programs."),
            S("Audiosrv", "Windows Audio", true, auto, "Manages audio for Windows programs.", core: true),
            S("EventLog", "Windows Event Log", true, auto, "Manages events and event logs.", core: true),
            S("XblAuthManager", "Xbox Live Auth Manager", false, manual, "Provides authentication and authorisation for Xbox Live."),
        ];
    }

    public static IReadOnlyList<InstalledProgram> Programs()
    {
        static InstalledProgram P(string name, string publisher, string version, int monthsAgo, long megabytes, string scope = "machine") => new()
        {
            Name = name, Publisher = publisher, Version = version, Scope = scope,
            InstalledOn = DateTimeOffset.Now.AddMonths(-monthsAgo).AddDays(-monthsAgo * 3 % 17),
            EstimatedSizeBytes = megabytes * 1024 * 1024, UninstallCommand = "",
        };
        return
        [
            P("7-Zip 24.09 (x64)", "Igor Pavlov", "24.09", 11, 6),
            P("Audacity 3.7", "Audacity Team", "3.7.1", 5, 96),
            P("Blender", "Blender Foundation", "4.3.2", 2, 1240),
            P("Discord", "Discord Inc.", "1.0.9179", 14, 310, "user"),
            P("GIMP 3.0", "The GIMP Team", "3.0.2", 3, 520),
            P("Git", "The Git Development Community", "2.48.1", 1, 360),
            P("Microsoft Visual C++ 2015-2022 Redistributable (x64)", "Microsoft Corporation", "14.42.34433", 8, 21),
            P("Mozilla Firefox (x64 en-US)", "Mozilla", "134.0", 1, 240),
            P("Notepad++ (64-bit x64)", "Notepad++ Team", "8.7.6", 4, 15),
            P("OBS Studio", "OBS Project", "31.0.1", 6, 430),
            P("Spotify", "Spotify AB", "1.2.55", 9, 280, "user"),
            P("Steam", "Valve Corporation", "2.10.91.91", 20, 1810, "machine (32-bit)"),
            P("Visual Studio Code", "Microsoft Corporation", "1.96.2", 2, 380, "user"),
            P("VLC media player", "VideoLAN", "3.0.21", 10, 175),
        ];
    }

    public static IReadOnlyList<InstalledApp> Apps()
    {
        static InstalledApp A(string family, string? name = null, bool kept = false)
        {
            var entry = DebloatCatalog.Match(family);
            return new InstalledApp
            {
                DisplayName = entry?.DisplayName ?? name ?? family, PackageFamilyName = family, PackageFullName = family,
                Publisher = "CN=Microsoft Corporation", Version = "1.0.0.0", IsFramework = false,
                NonRemovable = kept, Catalog = entry,
            };
        }
        return
        [
            A("Microsoft.BingNews_8wekyb3d8bbwe"),
            A("Microsoft.BingWeather_8wekyb3d8bbwe"),
            A("Microsoft.GetHelp_8wekyb3d8bbwe"),
            A("Microsoft.WindowsFeedbackHub_8wekyb3d8bbwe"),
            A("Microsoft.MicrosoftSolitaireCollection_8wekyb3d8bbwe"),
            A("Clipchamp.Clipchamp_yxz26nhyzhsrt"),
            A("Microsoft.YourPhone_8wekyb3d8bbwe"),
            A("Microsoft.Todos_8wekyb3d8bbwe"),
            A("Microsoft.WindowsAlarms_8wekyb3d8bbwe"),
            A("Microsoft.WindowsCalculator_8wekyb3d8bbwe"),
            A("Microsoft.ZuneMusic_8wekyb3d8bbwe"),
            A("Microsoft.SecHealthUI_8wekyb3d8bbwe", "Windows Security", kept: true),
            A("Microsoft.Windows.ShellExperienceHost_cw5n1h2txyewy", "Windows Shell Experience", kept: true),
        ];
    }
}
