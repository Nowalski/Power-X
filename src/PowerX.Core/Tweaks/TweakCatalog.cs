using Microsoft.Win32;

namespace PowerX.Core.Tweaks;

/// <summary>
/// The verified tweak set. Every entry is fully reversible, states the privilege it needs, and
/// carries at least one citation. Additions must follow docs/CONTRIBUTING.md ("Adding a tweak")
/// and be listed in docs/TWEAK_CATALOG.md. No undocumented registry constants.
/// </summary>
public static class TweakCatalog
{
    private const string Advanced = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";

    public static IReadOnlyList<TweakDefinition> Default { get; } =
    [
        new TweakDefinition
        {
            Id = "explorer.show-file-extensions",
            Name = "Show file name extensions",
            Category = "File Explorer",
            Tags = ["explorer", "extensions", "safety"],
            WhatItDoes = "Shows the file type (.exe, .pdf, .txt) on every file in Explorer.",
            WhyYouMightWant = "With extensions hidden it is easy to mistake invoice.pdf.exe for a PDF. Showing them is a basic safety win.",
            Downside = "File names look a little busier. Nothing stops working.",
            Risk = TweakRisk.Low,
            Restart = RestartScope.Explorer,
            Recommended = true,
            Sources = [new Evidence("Windows shell HideFileExt value", "https://learn.microsoft.com/windows/win32/shell/how-to-customize-the-file-icon-overlay")],
            Operation = new RegistryTweakOperation(
                new RegistryValueSpec(RegistryHive2.CurrentUser, Advanced, "HideFileExt", RegistryValueKind.DWord, 0, 1)),
        },

        new TweakDefinition
        {
            Id = "explorer.show-hidden-files",
            Name = "Show hidden files and folders",
            Category = "File Explorer",
            Tags = ["explorer", "hidden", "advanced"],
            WhatItDoes = "Shows files and folders that have the Hidden attribute. Protected operating-system files stay hidden.",
            WhyYouMightWant = "Handy when you are troubleshooting or clearing out per-user app data.",
            Downside = "More clutter in day-to-day browsing, and it is easier to move or delete something by accident.",
            Risk = TweakRisk.Moderate,
            Restart = RestartScope.Explorer,
            Recommended = false,
            Sources = [new Evidence("Explorer Advanced\\Hidden: 1 = show, 2 = don't show")],
            Operation = new RegistryTweakOperation(
                new RegistryValueSpec(RegistryHive2.CurrentUser, Advanced, "Hidden", RegistryValueKind.DWord, 1, 2)),
        },

        new TweakDefinition
        {
            Id = "explorer.launch-to-this-pc",
            Name = "Open File Explorer to This PC",
            Category = "File Explorer",
            Tags = ["explorer", "navigation"],
            WhatItDoes = "Makes Explorer open on \"This PC\" instead of \"Home\".",
            WhyYouMightWant = "Quicker access to your drives, and it skips the Home page's recent and recommended files.",
            Downside = "You lose the quick recent-files view on the Home page.",
            Risk = TweakRisk.Low,
            Restart = RestartScope.Explorer,
            Recommended = false,
            Sources = [new Evidence("Explorer Advanced\\LaunchTo: 1 = This PC, 2 = Home, 3 = Downloads")],
            Operation = new RegistryTweakOperation(
                new RegistryValueSpec(RegistryHive2.CurrentUser, Advanced, "LaunchTo", RegistryValueKind.DWord, 1, 2)),
        },

        new TweakDefinition
        {
            Id = "privacy.advertising-id",
            Name = "Disable the advertising ID",
            Category = "Privacy",
            Tags = ["privacy", "advertising", "tracking"],
            WhatItDoes = "Turns off the per-user advertising identifier that apps use to build an ad profile of you.",
            WhyYouMightWant = "Cuts down cross-app ad tracking. Same as the \"Let apps show me personalised ads\" switch in Settings, under Privacy & security > General.",
            Downside = "The ads you see get less targeted. Nothing else changes.",
            Risk = TweakRisk.Low,
            Recommended = true,
            Sources = [new Evidence("AdvertisingInfo\\Enabled", "https://learn.microsoft.com/windows/privacy/manage-connections-from-windows-operating-system-components-to-microsoft-services#7-advertising-id")],
            Operation = new RegistryTweakOperation(
                new RegistryValueSpec(RegistryHive2.CurrentUser,
                    @"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo", "Enabled",
                    RegistryValueKind.DWord, 0, null)),
        },

        new TweakDefinition
        {
            Id = "start.disable-recommendations",
            Name = "Reduce Start menu recommendations",
            Category = "Start",
            Tags = ["start", "privacy", "suggestions"],
            WhatItDoes = "Stops the Start menu showing tips, app promotions and recommended website shortcuts.",
            WhyYouMightWant = "A quieter Start menu with less advertising in it.",
            Downside = "The recommended area no longer shows suggested content. Your recent files still appear there.",
            Risk = TweakRisk.Low,
            MinBuild = 22621,
            Recommended = true,
            Sources = [new Evidence("Start_IrisRecommendations under Explorer\\Advanced")],
            Operation = new RegistryTweakOperation(
                new RegistryValueSpec(RegistryHive2.CurrentUser, Advanced, "Start_IrisRecommendations", RegistryValueKind.DWord, 0, 1)),
        },

        new TweakDefinition
        {
            Id = "taskbar.hide-widgets",
            Name = "Hide the Widgets button",
            Category = "Taskbar",
            Tags = ["taskbar", "widgets"],
            WhatItDoes = "Removes the Widgets (weather and news) button from the taskbar.",
            WhyYouMightWant = "Frees up taskbar space and stops the panel opening when you brush past it. A little less background activity if you never use it.",
            Downside = "The Widgets board is no longer one click away. Win+W still opens it unless you also remove the package.",
            Risk = TweakRisk.Low,
            Restart = RestartScope.Explorer,
            MinBuild = 22000,
            Recommended = false,
            Sources = [new Evidence("Explorer Advanced\\TaskbarDa: 0 = hidden, 1 = shown")],
            Operation = new RegistryTweakOperation(
                new RegistryValueSpec(RegistryHive2.CurrentUser, Advanced, "TaskbarDa", RegistryValueKind.DWord, 0, 1)),
        },

        new TweakDefinition
        {
            Id = "gaming.disable-game-dvr",
            Name = "Disable background game recording (Game DVR)",
            Category = "Gaming",
            Tags = ["gaming", "gamebar", "capture"],
            WhatItDoes = "Turns off the background capture path that Xbox Game Bar uses to keep recording your gameplay.",
            WhyYouMightWant = "That background recording costs a bit of performance in some games. If you never grab clips, this stops the work.",
            Downside = "\"Record the last 30 seconds\" and background clips stop working. Manual capture in Game Bar may also stop.",
            Risk = TweakRisk.Moderate,
            Restart = RestartScope.SignOut,
            Recommended = false,
            Sources =
            [
                new Evidence("GameConfigStore\\GameDVR_Enabled and CurrentVersion\\GameDVR\\AppCaptureEnabled"),
                new Evidence("Independent benchmarks put the effect at roughly 1 to 3 percent average FPS, and it varies by game. Not the big gains often claimed."),
            ],
            Operation = new RegistryTweakOperation(
                new RegistryValueSpec(RegistryHive2.CurrentUser, @"System\GameConfigStore", "GameDVR_Enabled", RegistryValueKind.DWord, 0, 1),
                new RegistryValueSpec(RegistryHive2.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", RegistryValueKind.DWord, 0, 1)),
        },

        // ---------------------------------------------------------------- Privacy

        new TweakDefinition
        {
            Id = "privacy.tailored-experiences",
            Name = "Turn off tailored experiences",
            Category = "Privacy",
            Tags = ["privacy", "telemetry", "suggestions"],
            WhatItDoes = "Stops Windows using your diagnostic data to personalise tips, ads and recommendations.",
            WhyYouMightWant = "Less profiling of how you use your PC. Matches the \"Tailored experiences\" switch in Settings, under Privacy & security > Diagnostics & feedback.",
            Downside = "Suggestions in Settings and on the lock screen become generic.",
            Risk = TweakRisk.Low,
            Recommended = true,
            Sources = [new Evidence("Privacy\\TailoredExperiencesWithDiagnosticDataEnabled", "https://learn.microsoft.com/windows/privacy/manage-connections-from-windows-operating-system-components-to-microsoft-services")],
            Operation = new RegistryTweakOperation(
                new RegistryValueSpec(RegistryHive2.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Privacy", "TailoredExperiencesWithDiagnosticDataEnabled", RegistryValueKind.DWord, 0, 1)),
        },

        new TweakDefinition
        {
            Id = "privacy.disable-suggested-content",
            Name = "Stop suggested content in Settings and Start",
            Category = "Privacy",
            Tags = ["privacy", "ads", "suggestions", "start"],
            WhatItDoes = "Turns off the Content Delivery Manager feeds that push app promotions, suggested content and tips into Settings, Start and notifications.",
            WhyYouMightWant = "A cleaner OS with less advertising baked in. None of this content does anything useful.",
            Downside = "You no longer see Microsoft's suggested apps or feature tips.",
            Risk = TweakRisk.Low,
            Recommended = true,
            Sources = [new Evidence("ContentDeliveryManager SubscribedContent-* and SystemPaneSuggestionsEnabled, the values Settings flips")],
            Operation = new RegistryTweakOperation(
                Cdm("SystemPaneSuggestionsEnabled"),
                Cdm("SubscribedContent-338393Enabled"),
                Cdm("SubscribedContent-353694Enabled"),
                Cdm("SubscribedContent-353696Enabled"),
                Cdm("SubscribedContent-338388Enabled")),
        },

        new TweakDefinition
        {
            Id = "privacy.disable-lockscreen-facts",
            Name = "Hide lock screen tips and fun facts",
            Category = "Privacy",
            Tags = ["privacy", "lockscreen", "spotlight"],
            WhatItDoes = "Stops Windows Spotlight overlaying tips, ads and trivia on the lock screen.",
            WhyYouMightWant = "A clean lock screen image with no text or promotions on top of it.",
            Downside = "You lose the like and dislike buttons for the Spotlight picture, and the daily fact.",
            Risk = TweakRisk.Low,
            Recommended = false,
            Sources = [new Evidence("ContentDeliveryManager RotatingLockScreenOverlayEnabled / SubscribedContent-338387Enabled")],
            Operation = new RegistryTweakOperation(
                Cdm("RotatingLockScreenOverlayEnabled"),
                Cdm("SubscribedContent-338387Enabled")),
        },

        new TweakDefinition
        {
            Id = "privacy.disable-pointer-suggestions",
            Name = "Disable \"Enhance pointer precision\" (mouse acceleration)",
            Category = "Input",
            Tags = ["mouse", "input", "gaming"],
            WhatItDoes = "Turns off the Windows mouse acceleration curve, so pointer movement tracks your hand 1:1.",
            WhyYouMightWant = "Consistent aim in games and a cursor that always moves the same distance for the same flick. Matches the \"Enhance pointer precision\" checkbox in Settings > Mouse.",
            Downside = "If you are used to acceleration, slow precise movements feel different at first.",
            Risk = TweakRisk.Low,
            Restart = RestartScope.SignOut,
            Recommended = false,
            Sources = [new Evidence("Control Panel\\Mouse MouseSpeed / MouseThreshold1 / MouseThreshold2, the \"Enhance pointer precision\" checkbox")],
            Operation = new RegistryTweakOperation(
                new RegistryValueSpec(RegistryHive2.CurrentUser, @"Control Panel\Mouse", "MouseSpeed", RegistryValueKind.String, "0", "1"),
                new RegistryValueSpec(RegistryHive2.CurrentUser, @"Control Panel\Mouse", "MouseThreshold1", RegistryValueKind.String, "0", "6"),
                new RegistryValueSpec(RegistryHive2.CurrentUser, @"Control Panel\Mouse", "MouseThreshold2", RegistryValueKind.String, "0", "10")),
        },

        // ---------------------------------------------------------------- File Explorer

        new TweakDefinition
        {
            Id = "explorer.disable-sync-provider-ads",
            Name = "Hide OneDrive and sync provider ads in Explorer",
            Category = "File Explorer",
            Tags = ["explorer", "onedrive", "ads"],
            WhatItDoes = "Turns off the \"sync provider notifications\" that show OneDrive promotions and prompts inside the Explorer window.",
            WhyYouMightWant = "Takes the advertising out of the file manager. OneDrive sync itself is not affected.",
            Downside = "You will not see OneDrive storage prompts in Explorer.",
            Risk = TweakRisk.Low,
            Restart = RestartScope.Explorer,
            Recommended = true,
            Sources = [new Evidence("Explorer Advanced\\ShowSyncProviderNotifications")],
            Operation = new RegistryTweakOperation(
                new RegistryValueSpec(RegistryHive2.CurrentUser, Advanced, "ShowSyncProviderNotifications", RegistryValueKind.DWord, 0, 1)),
        },

        new TweakDefinition
        {
            Id = "explorer.classic-context-menu",
            Name = "Restore the classic right-click menu",
            Category = "File Explorer",
            Tags = ["explorer", "context-menu"],
            WhatItDoes = "Brings back the full Windows 10 style right-click menu, so there is no \"Show more options\" step.",
            WhyYouMightWant = "Every shell extension shows up straight away, with no extra click to reach common items.",
            Downside = "You lose the compact Windows 11 menu and its icon row. A few apps only design for the new one.",
            Risk = TweakRisk.Moderate,
            Restart = RestartScope.Explorer,
            MinBuild = 22000,
            Recommended = false,
            Sources = [new Evidence("Empty InprocServer32 under CLSID {86ca1aa0-34aa-4e8b-a509-50c905bae2a2}, the shim used widely and reversibly")],
            Operation = new RegistryTweakOperation(
                new RegistryValueSpec(RegistryHive2.CurrentUser,
                    @"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}\InprocServer32", "",
                    RegistryValueKind.String, "", null) { DeleteKeyTreeOnRevert = true }),
        },

        new TweakDefinition
        {
            Id = "explorer.compact-mode",
            Name = "Use compact spacing in File Explorer",
            Category = "File Explorer",
            Tags = ["explorer", "density"],
            WhatItDoes = "Tightens the row spacing in Explorer lists (the \"Use compact mode\" folder option).",
            WhyYouMightWant = "More items on screen at once, closer to the Windows 10 density.",
            Downside = "Smaller targets for touch.",
            Risk = TweakRisk.Low,
            Restart = RestartScope.Explorer,
            MinBuild = 22000,
            Recommended = false,
            Sources = [new Evidence("Explorer Advanced\\UseCompactMode")],
            Operation = new RegistryTweakOperation(
                new RegistryValueSpec(RegistryHive2.CurrentUser, Advanced, "UseCompactMode", RegistryValueKind.DWord, 1, 0)),
        },

        // ---------------------------------------------------------------- Taskbar (Windows 11)

        new TweakDefinition
        {
            Id = "taskbar.align-left",
            Name = "Align the taskbar to the left",
            Category = "Taskbar",
            Tags = ["taskbar", "layout"],
            WhatItDoes = "Moves the taskbar icons and the Start button to the left, like Windows 10.",
            WhyYouMightWant = "Start stays in the same corner every time, which suits muscle memory from older Windows.",
            Downside = "None.",
            Risk = TweakRisk.Low,
            Restart = RestartScope.Explorer,
            MinBuild = 22000,
            Recommended = false,
            Sources = [new Evidence("Explorer Advanced\\TaskbarAl: 0 = left, 1 = centre")],
            Operation = new RegistryTweakOperation(
                new RegistryValueSpec(RegistryHive2.CurrentUser, Advanced, "TaskbarAl", RegistryValueKind.DWord, 0, 1)),
        },

        new TweakDefinition
        {
            Id = "taskbar.hide-task-view",
            Name = "Hide the Task View button",
            Category = "Taskbar",
            Tags = ["taskbar", "taskview"],
            WhatItDoes = "Removes the Task View button from the taskbar. Win+Tab still works.",
            WhyYouMightWant = "Taskbar space, if you use the keyboard shortcut or do not use virtual desktops.",
            Downside = "No one-click access to Task View or virtual desktops.",
            Risk = TweakRisk.Low,
            Restart = RestartScope.Explorer,
            Recommended = false,
            Sources = [new Evidence("Explorer Advanced\\ShowTaskViewButton")],
            Operation = new RegistryTweakOperation(
                new RegistryValueSpec(RegistryHive2.CurrentUser, Advanced, "ShowTaskViewButton", RegistryValueKind.DWord, 0, 1)),
        },

        new TweakDefinition
        {
            Id = "taskbar.hide-chat",
            Name = "Hide the Chat / Teams button",
            Category = "Taskbar",
            Tags = ["taskbar", "teams", "chat"],
            WhatItDoes = "Removes the Microsoft Teams (Chat) button from the taskbar.",
            WhyYouMightWant = "You use a different chat app, or none, and want the space back.",
            Downside = "No one-click consumer Teams chat.",
            Risk = TweakRisk.Low,
            Restart = RestartScope.Explorer,
            MinBuild = 22000,
            Recommended = false,
            Sources = [new Evidence("Explorer Advanced\\TaskbarMn")],
            Operation = new RegistryTweakOperation(
                new RegistryValueSpec(RegistryHive2.CurrentUser, Advanced, "TaskbarMn", RegistryValueKind.DWord, 0, 1)),
        },

        new TweakDefinition
        {
            Id = "taskbar.collapse-search",
            Name = "Shrink taskbar search to an icon",
            Category = "Taskbar",
            Tags = ["taskbar", "search"],
            WhatItDoes = "Swaps the wide taskbar search box for a small icon. (You can also hide search entirely; this sets it to the icon.)",
            WhyYouMightWant = "Gets back a big chunk of taskbar width.",
            Downside = "One extra click before you can start typing a search.",
            Risk = TweakRisk.Low,
            Restart = RestartScope.Explorer,
            Recommended = false,
            Sources = [new Evidence(@"Search\SearchboxTaskbarMode: 0 hidden, 1 icon, 2 box")],
            Operation = new RegistryTweakOperation(
                new RegistryValueSpec(RegistryHive2.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Search", "SearchboxTaskbarMode", RegistryValueKind.DWord, 1, 2)),
        },

        // ---------------------------------------------------------------- Search

        new TweakDefinition
        {
            Id = "search.disable-web-results",
            Name = "Remove web results from Start search",
            Category = "Search",
            Tags = ["search", "bing", "privacy"],
            WhatItDoes = "Stops the Start menu search box sending your queries to Bing and showing web results.",
            WhyYouMightWant = "Faster search that stays local, and your keystrokes in Start no longer go to a search engine.",
            Downside = "No inline web answers from the Start search box. Open a browser instead.",
            Risk = TweakRisk.Low,
            Restart = RestartScope.Explorer,
            Recommended = true,
            Sources = [new Evidence(@"Search\BingSearchEnabled = 0 (per-user)")],
            Operation = new RegistryTweakOperation(
                new RegistryValueSpec(RegistryHive2.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Search", "BingSearchEnabled", RegistryValueKind.DWord, 0, null)),
        },

        // ---------------------------------------------------------------- Multitasking

        new TweakDefinition
        {
            Id = "multitasking.disable-snap-assist",
            Name = "Disable Snap Assist suggestions",
            Category = "Multitasking",
            Tags = ["snap", "multitasking"],
            WhatItDoes = "After you snap a window, Windows stops offering a grid of your other windows to fill the rest of the screen.",
            WhyYouMightWant = "Snapping feels quicker with no follow-up prompt.",
            Downside = "You place the second window yourself.",
            Risk = TweakRisk.Low,
            Recommended = false,
            Sources = [new Evidence("Explorer Advanced\\SnapAssist")],
            Operation = new RegistryTweakOperation(
                new RegistryValueSpec(RegistryHive2.CurrentUser, Advanced, "SnapAssist", RegistryValueKind.DWord, 0, 1)),
        },

        // ---------------------------------------------------------------- Desktop

        new TweakDefinition
        {
            Id = "desktop.show-seconds-in-clock",
            Name = "Show seconds in the taskbar clock",
            Category = "Taskbar",
            Tags = ["clock", "taskbar"],
            WhatItDoes = "Adds a seconds field to the taskbar clock.",
            WhyYouMightWant = "You want the time to the second at a glance.",
            Downside = "A tiny bit of extra work redrawing the clock every second. You will not notice it on modern hardware.",
            Risk = TweakRisk.Low,
            Restart = RestartScope.Explorer,
            MinBuild = 22621,
            Recommended = false,
            Sources = [new Evidence("Explorer Advanced\\ShowSecondsInSystemClock")],
            Operation = new RegistryTweakOperation(
                new RegistryValueSpec(RegistryHive2.CurrentUser, Advanced, "ShowSecondsInSystemClock", RegistryValueKind.DWord, 1, 0)),
        },

        // ---------------------------------------------------------------- Windows Update

        new TweakDefinition
        {
            Id = "update.pin-feature-version",
            Name = "Pause feature updates (pin to the current version)",
            Category = "Windows Update",
            Tags = ["update", "feature-update", "defer"],
            WhatItDoes = "Pins Windows to the feature-update version you are on now. New feature updates (say 24H2 to 25H2) are held back. Monthly security and quality updates keep installing.",
            WhyYouMightWant = "Stay patched but move to a big version on your own schedule. Turning this off lets the next feature update through.",
            Downside = "No new Windows features until you remove the pin. Microsoft eventually forces the update when your version nears end of servicing.",
            Risk = TweakRisk.Advanced,
            Privilege = PrivilegeLevel.Administrator,
            Recommended = false,
            Sources = [new Evidence("Group Policy \"Select the target Feature Update version\": TargetReleaseVersion / TargetReleaseVersionInfo", "https://learn.microsoft.com/windows/deployment/update/waas-configure-wufb")],
            Operation = new TargetReleaseOperation(),
        },

        new TweakDefinition
        {
            Id = "update.defer-quality-updates",
            Name = "Delay monthly quality updates by 30 days",
            Category = "Windows Update",
            Tags = ["update", "quality-update", "defer"],
            WhatItDoes = "Holds each monthly cumulative (security) update for 30 days after release before offering it to you.",
            WhyYouMightWant = "Gives a bad patch time to be pulled or fixed before it reaches your machine.",
            Downside = "You run up to 30 days behind on security fixes. Not a good idea on a machine that faces the internet with nothing else protecting it.",
            Risk = TweakRisk.SecurityTradeoff,
            Privilege = PrivilegeLevel.Administrator,
            Recommended = false,
            Sources = [new Evidence("Group Policy \"Select when Quality Updates are received\": DeferQualityUpdates / DeferQualityUpdatesPeriodInDays")],
            Operation = new RegistryTweakOperation(
                new RegistryValueSpec(RegistryHive2.LocalMachine, WuPolicy, "DeferQualityUpdates", RegistryValueKind.DWord, 1, null),
                new RegistryValueSpec(RegistryHive2.LocalMachine, WuPolicy, "DeferQualityUpdatesPeriodInDays", RegistryValueKind.DWord, 30, null)),
        },

        new TweakDefinition
        {
            Id = "update.no-auto-restart",
            Name = "Never auto-restart while I'm signed in",
            Category = "Windows Update",
            Tags = ["update", "restart"],
            WhatItDoes = "Windows will not reboot on its own to finish an update while someone is logged on. It waits for you to restart.",
            WhyYouMightWant = "No more losing work to a surprise reboot in the middle of the night or mid-session.",
            Downside = "Updates that need a restart sit pending until you reboot, so you have to remember to do it.",
            Risk = TweakRisk.Low,
            Privilege = PrivilegeLevel.Administrator,
            Recommended = true,
            Sources = [new Evidence("Group Policy \"No auto-restart with logged on users\": AU\\NoAutoRebootWithLoggedOnUsers")],
            Operation = new RegistryTweakOperation(
                new RegistryValueSpec(RegistryHive2.LocalMachine, WuPolicy + @"\AU", "NoAutoRebootWithLoggedOnUsers", RegistryValueKind.DWord, 1, null)),
        },

        new TweakDefinition
        {
            Id = "update.exclude-drivers",
            Name = "Don't get drivers from Windows Update",
            Category = "Windows Update",
            Tags = ["update", "drivers"],
            WhatItDoes = "Stops Windows Update handing you driver updates alongside quality updates. You still install drivers from the vendor or Device Manager.",
            WhyYouMightWant = "Keeps a Windows-pushed driver from overwriting a working vendor driver. This bites people most often with GPUs and audio.",
            Downside = "Keeping drivers current is now on you.",
            Risk = TweakRisk.Moderate,
            Privilege = PrivilegeLevel.Administrator,
            Recommended = false,
            Sources = [new Evidence("Group Policy \"Do not include drivers with Windows Updates\": ExcludeWUDriversInQualityUpdate")],
            Operation = new RegistryTweakOperation(
                new RegistryValueSpec(RegistryHive2.LocalMachine, WuPolicy, "ExcludeWUDriversInQualityUpdate", RegistryValueKind.DWord, 1, null)),
        },

        new TweakDefinition
        {
            Id = "update.no-p2p-sharing",
            Name = "Don't share updates with other PCs (Delivery Optimization)",
            Category = "Windows Update",
            Tags = ["update", "network", "bandwidth", "delivery-optimization"],
            WhatItDoes = "Sets Delivery Optimization to download only from Microsoft, so this PC no longer downloads update pieces from, or uploads them to, other PCs.",
            WhyYouMightWant = "Stops upload traffic you didn't ask for, which matters on a metered or slow connection.",
            Downside = "On a home network with several Windows PCs, each one downloads its updates in full from Microsoft.",
            Risk = TweakRisk.Low,
            Privilege = PrivilegeLevel.Administrator,
            Recommended = false,
            Sources = [new Evidence("Policy DeliveryOptimization\\DODownloadMode = 0 (HTTP only, no peering)", "https://learn.microsoft.com/windows/deployment/do/waas-delivery-optimization-reference#download-mode")],
            Operation = new RegistryTweakOperation(
                new RegistryValueSpec(RegistryHive2.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\DeliveryOptimization", "DODownloadMode", RegistryValueKind.DWord, 0, null)),
        },

        new TweakDefinition
        {
            Id = "update.no-device-companion-apps",
            Name = "Don't auto-install apps for new devices",
            Category = "Windows Update",
            Tags = ["update", "drivers", "bloat", "oem"],
            WhatItDoes = "Sets the policy that stops Windows downloading device metadata and the companion apps that come with it when you plug in a monitor, mouse or laptop dock.",
            WhyYouMightWant = "No surprise vendor apps (monitor tools, RGB centres, OEM hubs) after you connect hardware.",
            Downside = "Devices fall back to generic names and icons in Settings, and you install a vendor's app yourself if you want it. Drivers still install.",
            Risk = TweakRisk.Low,
            Privilege = PrivilegeLevel.Administrator,
            Recommended = false,
            Sources = [new Evidence("Policy Device Metadata\\PreventDeviceMetadataFromNetwork", "https://learn.microsoft.com/windows/client-management/mdm/policy-csp-deviceinstallation")],
            Operation = new RegistryTweakOperation(
                new RegistryValueSpec(RegistryHive2.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\Device Metadata", "PreventDeviceMetadataFromNetwork", RegistryValueKind.DWord, 1, null)),
        },

        // ---------------------------------------------------------------- Privacy and suggestions (added 0.1.27)

        new TweakDefinition
        {
            Id = "privacy.no-silent-app-installs",
            Name = "Stop Windows installing suggested apps on its own",
            Category = "Privacy",
            Tags = ["privacy", "ads", "bloat", "suggestions"],
            WhatItDoes = "Turns off the Content Delivery Manager feed that quietly installs promoted apps and games (the ones that turn up in Start after an update).",
            WhyYouMightWant = "Apps you removed on the Debloat page stay gone, and new promoted ones don't appear.",
            Downside = "None worth noting. Apps you install yourself are not affected.",
            Risk = TweakRisk.Low,
            Recommended = true,
            Sources = [new Evidence("ContentDeliveryManager\\SilentInstalledAppsEnabled")],
            Operation = new RegistryTweakOperation(Cdm("SilentInstalledAppsEnabled")),
        },

        new TweakDefinition
        {
            Id = "privacy.disable-tips-and-welcome",
            Name = "Stop tips and the \"finish setting up\" screens",
            Category = "Privacy",
            Tags = ["privacy", "suggestions", "tips", "oobe"],
            WhatItDoes = "Turns off the tips-and-tricks notifications, the \"what's new\" welcome page after updates, and the full-screen \"let's finish setting up your device\" prompt.",
            WhyYouMightWant = "Those screens mostly push Microsoft 365, OneDrive backup and Game Pass.",
            Downside = "You miss Microsoft's own pointers to new features after an update.",
            Risk = TweakRisk.Low,
            Recommended = false,
            Sources = [new Evidence("ContentDeliveryManager SubscribedContent-310093Enabled, SubscribedContent-338389Enabled, SoftLandingEnabled; UserProfileEngagement\\ScoobeSystemSettingEnabled, the switches in Settings > System > Notifications > Additional settings")],
            Operation = new RegistryTweakOperation(
                Cdm("SubscribedContent-310093Enabled"),
                Cdm("SubscribedContent-338389Enabled"),
                Cdm("SoftLandingEnabled"),
                new RegistryValueSpec(RegistryHive2.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\UserProfileEngagement", "ScoobeSystemSettingEnabled", RegistryValueKind.DWord, 0, null)),
        },

        new TweakDefinition
        {
            Id = "privacy.disable-app-launch-tracking",
            Name = "Stop tracking which apps you open",
            Category = "Privacy",
            Tags = ["privacy", "start", "tracking"],
            WhatItDoes = "Turns off \"Let Windows improve Start and search results by tracking app launches\".",
            WhyYouMightWant = "Windows stops keeping a usage history of the programs you start.",
            Downside = "Start's \"Most used\" list and some search ranking stop reflecting what you use.",
            Risk = TweakRisk.Low,
            Recommended = false,
            Sources = [new Evidence("Explorer Advanced\\Start_TrackProgs, the switch in Settings > Privacy & security > General")],
            Operation = new RegistryTweakOperation(
                new RegistryValueSpec(RegistryHive2.CurrentUser, Advanced, "Start_TrackProgs", RegistryValueKind.DWord, 0, 1)),
        },

        new TweakDefinition
        {
            Id = "privacy.disable-activity-history",
            Name = "Turn off activity history",
            Category = "Privacy",
            Tags = ["privacy", "timeline", "tracking"],
            WhatItDoes = "Sets the policies that stop Windows recording and uploading your activity history (which files, sites and apps you used, and when).",
            WhyYouMightWant = "Less local and cloud history of what you do on this PC.",
            Downside = "Features that resume your work on another device lose that history.",
            Risk = TweakRisk.Low,
            Privilege = PrivilegeLevel.Administrator,
            Recommended = false,
            Sources = [new Evidence("Policy Windows\\System\\PublishUserActivities and UploadUserActivities", "https://learn.microsoft.com/windows/client-management/mdm/policy-csp-privacy#enableactivityfeed")],
            Operation = new RegistryTweakOperation(
                new RegistryValueSpec(RegistryHive2.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\System", "PublishUserActivities", RegistryValueKind.DWord, 0, null),
                new RegistryValueSpec(RegistryHive2.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\System", "UploadUserActivities", RegistryValueKind.DWord, 0, null)),
        },

        new TweakDefinition
        {
            Id = "privacy.no-feedback-prompts",
            Name = "Never ask me for feedback",
            Category = "Privacy",
            Tags = ["privacy", "feedback", "notifications"],
            WhatItDoes = "Sets \"Feedback frequency\" to Never, so Windows stops popping up surveys about how it is doing.",
            WhyYouMightWant = "Fewer interruptions.",
            Downside = "None. You can still send feedback from Feedback Hub whenever you like.",
            Risk = TweakRisk.Low,
            Recommended = false,
            Sources = [new Evidence("Siuf\\Rules\\NumberOfSIUFInPeriod = 0, what Settings > Privacy & security > Diagnostics & feedback writes for Never")],
            Operation = new RegistryTweakOperation(
                new RegistryValueSpec(RegistryHive2.CurrentUser, @"Software\Microsoft\Siuf\Rules", "NumberOfSIUFInPeriod", RegistryValueKind.DWord, 0, null)),
        },

        new TweakDefinition
        {
            Id = "privacy.hide-settings-365-ads",
            Name = "Hide Microsoft 365 and account ads in Settings",
            Category = "Privacy",
            Tags = ["privacy", "ads", "settings", "microsoft-365"],
            WhatItDoes = "Sets the policy that removes the Microsoft 365, OneDrive and Game Pass promotion cards from the Settings Home page and the account pages.",
            WhyYouMightWant = "Settings shows your settings, not subscriptions.",
            Downside = "Real account warnings, such as a password problem, may also stop appearing there.",
            Risk = TweakRisk.Low,
            Privilege = PrivilegeLevel.Administrator,
            MinBuild = 22621,
            Recommended = false,
            Sources = [new Evidence("Policy CloudContent\\DisableConsumerAccountStateContent", "https://learn.microsoft.com/windows/client-management/mdm/policy-csp-experience#disableconsumeraccountstatecontent")],
            Operation = new RegistryTweakOperation(
                new RegistryValueSpec(RegistryHive2.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\CloudContent", "DisableConsumerAccountStateContent", RegistryValueKind.DWord, 1, null)),
        },

        // ---------------------------------------------------------------- Privacy (machine-wide)

        new TweakDefinition
        {
            Id = "privacy.reduce-telemetry",
            Name = "Set diagnostic data to the minimum for this edition",
            Category = "Privacy",
            Tags = ["telemetry", "privacy", "diagtrack"],
            WhatItDoes = "Drops the system diagnostic-data level to the lowest Windows allows on this edition. That is Security on Enterprise and Education, and \"Required only\" everywhere else.",
            WhyYouMightWant = "Sends less data to Microsoft. Matches \"Required diagnostic data\" in Settings, under Privacy > Diagnostics & feedback.",
            Downside = "Home and Pro cannot go below Required. Some Insider and feedback features expect more.",
            Risk = TweakRisk.Low,
            Privilege = PrivilegeLevel.Administrator,
            Recommended = true,
            Sources = [new Evidence("Policy DataCollection\\AllowTelemetry (0 Security, 1 Required)", "https://learn.microsoft.com/windows/privacy/configure-windows-diagnostic-data-in-your-organization")],
            Operation = new RegistryTweakOperation(
                new RegistryValueSpec(RegistryHive2.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\DataCollection", "AllowTelemetry", RegistryValueKind.DWord, 1, null),
                // Stock Windows often already has MaxTelemetryAllowed = 3 (no cap) here, and some
                // installs have no value at all: both are Default, and revert puts back whichever was there.
                new RegistryValueSpec(RegistryHive2.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\DataCollection", "MaxTelemetryAllowed", RegistryValueKind.DWord, 1, null) { OtherDefaults = [3] }),
        },

        // ---------------------------------------------------------------- Taskbar, Start, Explorer (added 0.1.27)

        new TweakDefinition
        {
            Id = "taskbar.end-task",
            Name = "Add \"End task\" to the taskbar right-click menu",
            Category = "Taskbar",
            Tags = ["taskbar", "kill", "hung"],
            WhatItDoes = "Adds an \"End task\" item when you right-click an app on the taskbar. It closes the app straight away, the same as ending it in Task Manager.",
            WhyYouMightWant = "A frozen app is gone in two clicks, without opening Task Manager or PowerX.",
            Downside = "Easy to hit by mistake, and unsaved work in that app is lost.",
            Risk = TweakRisk.Low,
            MinBuild = 22631,
            Recommended = false,
            Sources = [new Evidence("Explorer Advanced\\TaskbarDeveloperSettings\\TaskbarEndTask, the switch in Settings > System > For developers")],
            Operation = new RegistryTweakOperation(
                new RegistryValueSpec(RegistryHive2.CurrentUser, Advanced + @"\TaskbarDeveloperSettings", "TaskbarEndTask", RegistryValueKind.DWord, 1, null)),
        },

        new TweakDefinition
        {
            Id = "taskbar.last-active-click",
            Name = "Clicking a grouped taskbar app goes to its last window",
            Category = "Taskbar",
            Tags = ["taskbar", "windows", "focus"],
            WhatItDoes = "When an app has several windows open, one click on its taskbar button brings back the window you used last instead of showing the thumbnails. Click again to cycle through the others.",
            WhyYouMightWant = "Faster switching back to the window you were just in.",
            Downside = "To pick a window from the thumbnails you hover instead of clicking.",
            Risk = TweakRisk.Low,
            Restart = RestartScope.Explorer,
            Recommended = false,
            Sources = [new Evidence("Explorer Advanced\\LastActiveClick")],
            Operation = new RegistryTweakOperation(
                new RegistryValueSpec(RegistryHive2.CurrentUser, Advanced, "LastActiveClick", RegistryValueKind.DWord, 1, null)),
        },

        new TweakDefinition
        {
            Id = "start.hide-phone-link",
            Name = "Hide the phone panel in Start",
            Category = "Start",
            Tags = ["start", "phone-link", "mobile"],
            WhatItDoes = "Removes the Phone Link \"mobile device\" panel from the side of the Start menu.",
            WhyYouMightWant = "A smaller Start menu if you don't pair a phone with this PC.",
            Downside = "Your phone's texts and calls are no longer one click away in Start. Phone Link itself still works.",
            Risk = TweakRisk.Low,
            MinBuild = 22631,
            Recommended = false,
            Sources = [new Evidence("Start\\Companions\\Microsoft.YourPhone_8wekyb3d8bbwe\\IsEnabled, the \"Show mobile device in Start\" switch")],
            Operation = new RegistryTweakOperation(
                new RegistryValueSpec(RegistryHive2.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Start\Companions\Microsoft.YourPhone_8wekyb3d8bbwe", "IsEnabled", RegistryValueKind.DWord, 0, 1)),
        },

        new TweakDefinition
        {
            Id = "explorer.hide-home",
            Name = "Hide Home in the File Explorer sidebar",
            Category = "File Explorer",
            Tags = ["explorer", "navigation", "home"],
            WhatItDoes = "Removes the Home entry (recent and recommended files) from the navigation pane in File Explorer.",
            WhyYouMightWant = "A shorter sidebar. Pairs well with \"Open File Explorer to This PC\".",
            Downside = "The recent-files view is gone from the sidebar. Turn on \"Open File Explorer to This PC\" too, or Explorer may still open on Home.",
            Risk = TweakRisk.Low,
            Restart = RestartScope.Explorer,
            MinBuild = 22621,
            Recommended = false,
            Sources = [new Evidence("Per-user CLSID {f874310e-b6b7-47dc-bc84-b9e6b38f5903}\\System.IsPinnedToNameSpaceTree = 0; revert removes the per-user override")],
            Operation = new RegistryTweakOperation(
                new RegistryValueSpec(RegistryHive2.CurrentUser, HomeClsid, "", RegistryValueKind.String, "CLSID_MSGraphHomeFolder", null) { DeleteKeyTreeOnRevert = true },
                new RegistryValueSpec(RegistryHive2.CurrentUser, HomeClsid, "System.IsPinnedToNameSpaceTree", RegistryValueKind.DWord, 0, null) { DeleteKeyTreeOnRevert = true }),
        },

        new TweakDefinition
        {
            Id = "explorer.hide-gallery",
            Name = "Hide Gallery in the File Explorer sidebar",
            Category = "File Explorer",
            Tags = ["explorer", "navigation", "gallery", "photos"],
            WhatItDoes = "Removes the Gallery entry (a photo timeline) from the navigation pane in File Explorer.",
            WhyYouMightWant = "A shorter sidebar if you keep photos in folders or another app.",
            Downside = "The photo timeline is no longer in Explorer. Your pictures are not affected.",
            Risk = TweakRisk.Low,
            Restart = RestartScope.Explorer,
            MinBuild = 22621,
            Recommended = false,
            Sources = [new Evidence("Per-user CLSID {e88865ea-0e1c-4e20-9aa6-edcd0212c87c}\\System.IsPinnedToNameSpaceTree = 0; revert removes the per-user override")],
            Operation = new RegistryTweakOperation(
                new RegistryValueSpec(RegistryHive2.CurrentUser, GalleryClsid, "System.IsPinnedToNameSpaceTree", RegistryValueKind.DWord, 0, null) { DeleteKeyTreeOnRevert = true }),
        },

        // ---------------------------------------------------------------- Input, appearance, power

        new TweakDefinition
        {
            Id = "input.disable-sticky-keys-shortcut",
            Name = "Stop Shift x5 turning on Sticky Keys",
            Category = "Input",
            Tags = ["input", "keyboard", "accessibility", "gaming"],
            WhatItDoes = "Turns off the shortcut where pressing Shift five times asks to turn on Sticky Keys. Sticky Keys itself still works from Settings.",
            WhyYouMightWant = "The prompt pops up in the middle of games and typing.",
            Downside = "If you rely on that shortcut to turn Sticky Keys on, use Settings > Accessibility > Keyboard instead.",
            Risk = TweakRisk.Low,
            Restart = RestartScope.SignOut,
            Recommended = false,
            Sources = [new Evidence("Control Panel\\Accessibility\\StickyKeys\\Flags: 506 = hotkey off, 510 = Windows default (SKF_HOTKEYACTIVE)", "https://learn.microsoft.com/windows/win32/api/winuser/ns-winuser-stickykeys")],
            Operation = new RegistryTweakOperation(
                new RegistryValueSpec(RegistryHive2.CurrentUser, @"Control Panel\Accessibility\StickyKeys", "Flags", RegistryValueKind.String, "506", "510")),
        },

        new TweakDefinition
        {
            Id = "appearance.dark-mode",
            Name = "Use dark mode for Windows and apps",
            Category = "Appearance",
            Tags = ["appearance", "theme", "dark"],
            WhatItDoes = "Switches both the Windows mode (taskbar, Start) and the default app mode to dark, the same as choosing Dark in Settings > Personalisation > Colours.",
            WhyYouMightWant = "Easier on the eyes at night, and one click instead of a trip through Settings.",
            Downside = "Undoing it goes back to Light, Windows' default, even if you had a mixed setting before.",
            Risk = TweakRisk.Low,
            Recommended = false,
            Sources = [new Evidence("Themes\\Personalize\\AppsUseLightTheme and SystemUsesLightTheme")],
            Operation = new RegistryTweakOperation(
                new RegistryValueSpec(RegistryHive2.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", RegistryValueKind.DWord, 0, 1),
                new RegistryValueSpec(RegistryHive2.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "SystemUsesLightTheme", RegistryValueKind.DWord, 0, 1)),
        },

        new TweakDefinition
        {
            Id = "power.disable-fast-startup",
            Name = "Turn off Fast Startup (full shutdowns)",
            Category = "Power",
            Tags = ["power", "boot", "shutdown", "dual-boot"],
            WhatItDoes = "Makes Shut down a real shutdown instead of a partial hibernate of the Windows kernel.",
            WhyYouMightWant = "Fixes the classic Fast Startup problems: drivers and updates that only settle after a restart, uptime that never resets, and a locked disk when you dual-boot Linux.",
            Downside = "Cold boots take a few seconds longer, mostly noticeable on a hard drive.",
            Risk = TweakRisk.Low,
            Privilege = PrivilegeLevel.Administrator,
            Restart = RestartScope.Reboot,
            Recommended = false,
            Sources = [new Evidence("Session Manager\\Power\\HiberbootEnabled (1 = Fast Startup on)", "https://learn.microsoft.com/troubleshoot/windows-client/setup-upgrade-and-drivers/fast-startup-causes-hibernation-shutdown-fail")],
            Operation = new RegistryTweakOperation(
                new RegistryValueSpec(RegistryHive2.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Session Manager\Power", "HiberbootEnabled", RegistryValueKind.DWord, 0, 1)),
        },

        // ---------------------------------------------------------------- Windows AI

        new TweakDefinition
        {
            Id = "ai.disable-copilot",
            Name = "Turn off Windows Copilot",
            Category = "Windows AI",
            Tags = ["ai", "copilot", "taskbar", "privacy"],
            WhatItDoes = "Hides the Copilot taskbar button and sets the \"Turn off Windows Copilot\" policy for your account and for the machine.",
            WhyYouMightWant = "You don't use Copilot and want it out of the taskbar and the Win+C shortcut.",
            Downside = "Newer builds ship Copilot as a normal Store app that ignores this policy. To get rid of that one, remove \"Copilot\" on the Debloat page as well.",
            Risk = TweakRisk.Low,
            Privilege = PrivilegeLevel.Administrator,
            Restart = RestartScope.Explorer,
            MinBuild = 22621,
            Recommended = false,
            Sources = [new Evidence("Policy WindowsCopilot\\TurnOffWindowsCopilot", "https://learn.microsoft.com/windows/client-management/mdm/policy-csp-windowsai#turnoffwindowscopilot")],
            Operation = new RegistryTweakOperation(
                new RegistryValueSpec(RegistryHive2.CurrentUser, Advanced, "ShowCopilotButton", RegistryValueKind.DWord, 0, null),
                new RegistryValueSpec(RegistryHive2.CurrentUser, @"Software\Policies\Microsoft\Windows\WindowsCopilot", "TurnOffWindowsCopilot", RegistryValueKind.DWord, 1, null),
                new RegistryValueSpec(RegistryHive2.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\WindowsCopilot", "TurnOffWindowsCopilot", RegistryValueKind.DWord, 1, null)),
        },

        new TweakDefinition
        {
            Id = "ai.disable-recall",
            Name = "Turn off Recall snapshots",
            Category = "Windows AI",
            Tags = ["ai", "recall", "privacy", "snapshots"],
            WhatItDoes = "Sets the policies that stop Recall saving screen snapshots and keep it from being turned on, for your account and for the machine.",
            WhyYouMightWant = "Recall keeps a searchable record of everything on your screen. If you don't want that history on the disk at all, this keeps it off.",
            Downside = "Only matters on Copilot+ PCs that have Recall. You can't search your screen history. Snapshots already saved are not deleted by this; clear them in Settings first.",
            Risk = TweakRisk.Low,
            Privilege = PrivilegeLevel.Administrator,
            Restart = RestartScope.SignOut,
            MinBuild = 26100,
            Recommended = false,
            Sources = [new Evidence("Policy WindowsAI\\DisableAIDataAnalysis, AllowRecallEnablement, TurnOffSavingSnapshots", "https://learn.microsoft.com/windows/client-management/manage-recall")],
            Operation = new RegistryTweakOperation(
                new RegistryValueSpec(RegistryHive2.CurrentUser, WindowsAiUserPolicy, "DisableAIDataAnalysis", RegistryValueKind.DWord, 1, null),
                new RegistryValueSpec(RegistryHive2.LocalMachine, WindowsAiPolicy, "DisableAIDataAnalysis", RegistryValueKind.DWord, 1, null),
                new RegistryValueSpec(RegistryHive2.LocalMachine, WindowsAiPolicy, "AllowRecallEnablement", RegistryValueKind.DWord, 0, null),
                new RegistryValueSpec(RegistryHive2.LocalMachine, WindowsAiPolicy, "TurnOffSavingSnapshots", RegistryValueKind.DWord, 1, null)),
        },

        new TweakDefinition
        {
            Id = "ai.disable-click-to-do",
            Name = "Turn off Click to Do",
            Category = "Windows AI",
            Tags = ["ai", "click-to-do", "privacy"],
            WhatItDoes = "Sets the policy that turns off Click to Do, the Win+click overlay that analyses whatever is on screen and offers AI actions on it.",
            WhyYouMightWant = "You don't use it and don't want on-screen content analysed.",
            Downside = "The Win+click and Win+Q actions on text and images go away.",
            Risk = TweakRisk.Low,
            Privilege = PrivilegeLevel.Administrator,
            Restart = RestartScope.SignOut,
            MinBuild = 26100,
            Recommended = false,
            Sources = [new Evidence("Policy WindowsAI\\DisableClickToDo", "https://learn.microsoft.com/windows/client-management/mdm/policy-csp-windowsai#disableclicktodo")],
            Operation = new RegistryTweakOperation(
                new RegistryValueSpec(RegistryHive2.CurrentUser, WindowsAiUserPolicy, "DisableClickToDo", RegistryValueKind.DWord, 1, null),
                new RegistryValueSpec(RegistryHive2.LocalMachine, WindowsAiPolicy, "DisableClickToDo", RegistryValueKind.DWord, 1, null)),
        },

        new TweakDefinition
        {
            Id = "ai.disable-notepad-paint-ai",
            Name = "Turn off AI features in Notepad and Paint",
            Category = "Windows AI",
            Tags = ["ai", "notepad", "paint", "copilot"],
            WhatItDoes = "Sets the policies that remove Rewrite, Summarise and the other AI tools from Notepad, and Cocreator, Image Creator, generative fill and erase, and background removal from Paint.",
            WhyYouMightWant = "Plain, offline Notepad and Paint with no AI buttons or sign-in prompts for them.",
            Downside = "Those AI tools are gone until you undo this. Paint's normal tools are unaffected.",
            Risk = TweakRisk.Low,
            Privilege = PrivilegeLevel.Administrator,
            Restart = RestartScope.Application,
            MinBuild = 22621,
            Recommended = false,
            Sources =
            [
                new Evidence("Policy WindowsNotepad\\DisableAIFeatures", "https://learn.microsoft.com/windows/client-management/mdm/policy-csp-windowsnotepad"),
                new Evidence("Policy Paint\\DisableCocreator, DisableImageCreator, DisableGenerativeFill, DisableGenerativeErase, DisableRemoveBackground", "https://learn.microsoft.com/windows/client-management/mdm/policy-csp-paint"),
            ],
            Operation = new RegistryTweakOperation(
                new RegistryValueSpec(RegistryHive2.LocalMachine, @"SOFTWARE\Policies\WindowsNotepad", "DisableAIFeatures", RegistryValueKind.DWord, 1, null),
                Paint("DisableCocreator"),
                Paint("DisableImageCreator"),
                Paint("DisableGenerativeFill"),
                Paint("DisableGenerativeErase"),
                Paint("DisableRemoveBackground")),
        },

        // ---------------------------------------------------------------- Microsoft Edge

        new TweakDefinition
        {
            Id = "edge.disable-ads-and-suggestions",
            Name = "Quiet Microsoft Edge: no shopping, rewards or recommendations",
            Category = "Microsoft Edge",
            Tags = ["edge", "ads", "suggestions", "browser"],
            WhatItDoes = "Uses Edge policies to turn off the shopping assistant, Microsoft Rewards, feature recommendations and Spotlight promotions, the news feed on the new-tab page, and the first-run setup screens.",
            WhyYouMightWant = "A browser that stops promoting things to you. Your bookmarks, passwords and extensions are not touched.",
            Downside = "Edge shows \"Your browser is managed by your organisation\" in its menu while any Edge policy is set. That only means a policy is in place.",
            Risk = TweakRisk.Low,
            Privilege = PrivilegeLevel.Administrator,
            Restart = RestartScope.Application,
            Recommended = false,
            Sources = [new Evidence("Microsoft Edge browser policies", "https://learn.microsoft.com/deployedge/microsoft-edge-policies")],
            Operation = new RegistryTweakOperation(
                Edge("EdgeShoppingAssistantEnabled", 0),
                Edge("ShowMicrosoftRewards", 0),
                Edge("ShowRecommendationsEnabled", 0),
                Edge("SpotlightExperiencesAndRecommendationsEnabled", 0),
                Edge("NewTabPageContentEnabled", 0),
                Edge("HideFirstRunExperience", 1)),
        },

        new TweakDefinition
        {
            Id = "edge.disable-copilot-sidebar",
            Name = "Remove Copilot and the sidebar from Microsoft Edge",
            Category = "Microsoft Edge",
            Tags = ["edge", "ai", "copilot", "sidebar", "browser"],
            WhatItDoes = "Uses Edge policies to turn off the sidebar and the inline \"Rewrite with Copilot\" in text boxes. For work and school accounts it also stops Copilot reading the page you are on.",
            WhyYouMightWant = "You don't use the sidebar or Copilot in Edge and want them out of the way.",
            Downside = "The sidebar apps go too. Edge 141 and newer may still show its Copilot button. Edge shows \"managed by your organisation\" while a policy is set.",
            Risk = TweakRisk.Low,
            Privilege = PrivilegeLevel.Administrator,
            Restart = RestartScope.Application,
            Recommended = false,
            Sources = [new Evidence("Edge policies HubsSidebarEnabled, CopilotPageContext, ComposeInlineEnabled", "https://learn.microsoft.com/deployedge/microsoft-edge-policies")],
            Operation = new RegistryTweakOperation(
                Edge("HubsSidebarEnabled", 0),
                Edge("CopilotPageContext", 0),
                Edge("ComposeInlineEnabled", 0)),
        },

        // ---------------------------------------------------------------- Performance

        new TweakDefinition
        {
            Id = "performance.best-appearance-for-speed",
            Name = "Adjust visual effects for best performance",
            Category = "Performance",
            Tags = ["performance", "visual-effects", "low-spec", "animations"],
            WhatItDoes = "Turns off the minimise, maximise and taskbar animations, the shadows and see-through selection box on the desktop, and Aero Peek, and shows only an outline while you drag a window. Menu fades and font smoothing stay as they are; \"Adjust for best performance\" in System Properties turns those off too.",
            WhyYouMightWant = "On a slow CPU or GPU, or an old laptop, the desktop feels a lot snappier. Font smoothing stays on so text still looks right.",
            Downside = "Windows open and close abruptly, and you no longer see a window's contents while you drag it.",
            Risk = TweakRisk.Low,
            Restart = RestartScope.SignOut,
            Recommended = false,
            Sources = [new Evidence("Explorer\\VisualEffects\\VisualFXSetting = 2 plus the documented per-effect values")],
            Operation = new RegistryTweakOperation(
                new RegistryValueSpec(RegistryHive2.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Explorer\VisualEffects", "VisualFXSetting", RegistryValueKind.DWord, 2, 0),
                new RegistryValueSpec(RegistryHive2.CurrentUser, Advanced, "TaskbarAnimations", RegistryValueKind.DWord, 0, 1),
                new RegistryValueSpec(RegistryHive2.CurrentUser, Advanced, "ListviewShadow", RegistryValueKind.DWord, 0, 1),
                new RegistryValueSpec(RegistryHive2.CurrentUser, Advanced, "ListviewAlphaSelect", RegistryValueKind.DWord, 0, 1),
                new RegistryValueSpec(RegistryHive2.CurrentUser, @"Control Panel\Desktop", "DragFullWindows", RegistryValueKind.String, "0", "1"),
                new RegistryValueSpec(RegistryHive2.CurrentUser, @"Control Panel\Desktop\WindowMetrics", "MinAnimate", RegistryValueKind.String, "0", "1"),
                new RegistryValueSpec(RegistryHive2.CurrentUser, @"Software\Microsoft\Windows\DWM", "EnableAeroPeek", RegistryValueKind.DWord, 0, 1)),
        },

        new TweakDefinition
        {
            Id = "performance.disable-transparency",
            Name = "Turn off transparency effects",
            Category = "Performance",
            Tags = ["performance", "transparency", "low-spec"],
            WhatItDoes = "Turns off the acrylic blur on the Start menu, taskbar and other surfaces.",
            WhyYouMightWant = "The GPU recomputes that blur constantly, so turning it off helps weak integrated graphics. Matches \"Transparency effects\" in Settings, under Personalisation > Colours.",
            Downside = "Those surfaces go solid. Purely a look.",
            Risk = TweakRisk.Low,
            Recommended = false,
            Sources = [new Evidence("Themes\\Personalize\\EnableTransparency")],
            Operation = new RegistryTweakOperation(
                new RegistryValueSpec(RegistryHive2.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency", RegistryValueKind.DWord, 0, 1)),
        },

        new TweakDefinition
        {
            Id = "performance.instant-menus",
            Name = "Remove the menu-open delay",
            Category = "Performance",
            Tags = ["performance", "responsiveness"],
            WhatItDoes = "Sets the menu-show delay to 0 ms. The default is 400 ms.",
            WhyYouMightWant = "Menus and Start feel instant instead of laggy.",
            Downside = "Menus can feel twitchy if you sweep the mouse across them fast.",
            Risk = TweakRisk.Low,
            Restart = RestartScope.SignOut,
            Recommended = false,
            Sources = [new Evidence("Control Panel\\Desktop\\MenuShowDelay")],
            Operation = new RegistryTweakOperation(
                new RegistryValueSpec(RegistryHive2.CurrentUser, @"Control Panel\Desktop", "MenuShowDelay", RegistryValueKind.String, "0", "400")),
        },

        new TweakDefinition
        {
            Id = "performance.no-startup-delay",
            Name = "Remove the startup-app delay",
            Category = "Performance",
            Tags = ["performance", "startup", "boot"],
            WhatItDoes = "Removes the roughly 10-second wait Windows adds before it launches your startup apps after you sign in.",
            WhyYouMightWant = "Your startup apps are ready sooner. Windows adds that wait to make the desktop paint faster first, which you often do not need on a fast disk.",
            Downside = "The desktop may feel a bit busier in the first few seconds after login.",
            Risk = TweakRisk.Low,
            Recommended = false,
            Sources = [new Evidence("Explorer\\Serialize\\StartupDelayInMSec")],
            Operation = new RegistryTweakOperation(
                new RegistryValueSpec(RegistryHive2.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Explorer\Serialize", "StartupDelayInMSec", RegistryValueKind.DWord, 0, null)),
        },

        new TweakDefinition
        {
            Id = "performance.disable-search-indexing",
            Name = "Turn off Windows Search indexing",
            Category = "Performance",
            Tags = ["performance", "search", "disk", "low-spec"],
            WhatItDoes = "Disables the Windows Search service, so it stops indexing your files in the background.",
            WhyYouMightWant = "On a hard drive or a low-RAM machine the indexer is a constant, real load. On a spinning disk this is the biggest Potato mode win there is.",
            Downside = "Search inside File Explorer and Outlook gets much slower, because it falls back to scanning. Start-menu app search is not affected.",
            Risk = TweakRisk.Advanced,
            Privilege = PrivilegeLevel.Administrator,
            Restart = RestartScope.Reboot,
            Recommended = false,
            Sources = [new Evidence("Services\\WSearch\\Start = 4 (disabled)")],
            Operation = new RegistryTweakOperation(
                new RegistryValueSpec(RegistryHive2.LocalMachine, @"SYSTEM\CurrentControlSet\Services\WSearch", "Start", RegistryValueKind.DWord, 4, 2)),
        },

        // ---------------------------------------------------------------- Security (advanced, trade-offs)
        // These reduce a real Windows protection. They are never Recommended and never part of a
        // built-in profile. Each needs an explicit confirmation and is fully reversible here.

        new TweakDefinition
        {
            Id = "security.disable-smartscreen",
            Name = "Turn off SmartScreen (apps and files, Store)",
            Category = "Security (advanced)",
            Tags = ["security", "smartscreen", "reputation"],
            WhatItDoes = "Uses policy to turn off the Microsoft Defender SmartScreen reputation check for downloaded programs and for Store apps. Microsoft Edge has its own SmartScreen switch, which stays as it is.",
            WhyYouMightWant = "Stops the \"Windows protected your PC\" prompt and the reputation lookup on every new executable. Some developers and privacy-focused users would rather rely on their own judgement plus Defender's on-access scan.",
            Downside = "You lose an early warning against malware that is new. Only sensible if you are careful about what you run and keep another layer, such as Defender real-time or a DNS filter.",
            Risk = TweakRisk.SecurityTradeoff,
            Privilege = PrivilegeLevel.Administrator,
            Restart = RestartScope.SignOut,
            Recommended = false,
            Sources = [new Evidence("Policy System\\EnableSmartScreen = 0; Explorer\\SmartScreenEnabled = Off", "https://learn.microsoft.com/windows/security/operating-system-security/virus-and-threat-protection/microsoft-defender-smartscreen/")],
            Operation = new RegistryTweakOperation(
                new RegistryValueSpec(RegistryHive2.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows\System", "EnableSmartScreen", RegistryValueKind.DWord, 0, null),
                new RegistryValueSpec(RegistryHive2.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer", "SmartScreenEnabled", RegistryValueKind.String, "Off", "RequireAdmin")
                {
                    // "Warn" is what current Windows holds while the check is on; as an unknown value
                    // it made an untouched PC read as "Partly set", and undoing wrote RequireAdmin.
                    OtherDefaults = ["Warn", "Prompt"],
                },
                new RegistryValueSpec(RegistryHive2.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\AppHost", "EnableWebContentEvaluation", RegistryValueKind.DWord, 0, 1)),
        },

        new TweakDefinition
        {
            Id = "security.disable-firewall",
            Name = "Turn off the Windows Firewall (all profiles)",
            Category = "Security (advanced)",
            Tags = ["security", "firewall", "network"],
            WhatItDoes = "Sets the Domain, Private and Public firewall profiles to off in the Windows Firewall service config.",
            WhyYouMightWant = "Chasing down a blocked app or game server, or you run a separate hardware or third-party firewall. Turning it back on is one click.",
            Downside = "Every listening service on this PC is now reachable from the local network. Do not do this on public Wi-Fi or any network you do not trust.",
            Risk = TweakRisk.SecurityTradeoff,
            Privilege = PrivilegeLevel.Administrator,
            Recommended = false,
            Sources = [new Evidence("Services\\SharedAccess\\...\\FirewallPolicy\\{Standard,Public,Domain}Profile\\EnableFirewall", "https://learn.microsoft.com/windows/security/operating-system-security/network-security/windows-firewall/")],
            Operation = new RegistryTweakOperation(
                new RegistryValueSpec(RegistryHive2.LocalMachine, @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\StandardProfile", "EnableFirewall", RegistryValueKind.DWord, 0, 1),
                new RegistryValueSpec(RegistryHive2.LocalMachine, @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\PublicProfile", "EnableFirewall", RegistryValueKind.DWord, 0, 1),
                new RegistryValueSpec(RegistryHive2.LocalMachine, @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\DomainProfile", "EnableFirewall", RegistryValueKind.DWord, 0, 1)),
        },

        new TweakDefinition
        {
            Id = "security.disable-defender-realtime",
            Name = "Turn off Microsoft Defender real-time protection (policy)",
            Category = "Security (advanced)",
            Tags = ["security", "defender", "antivirus"],
            WhatItDoes = "Writes the Group Policy values that disable Microsoft Defender Antivirus and its real-time monitoring. Meant for machines running a different, active antivirus.",
            WhyYouMightWant = "You installed a third-party AV and want Defender fully out of the way, or you are doing malware analysis in an isolated VM.",
            Downside = "If nothing else is protecting the machine, it is now open to file-based malware. On Windows 10 and 11 with Tamper Protection on (the default) these values are ignored until you turn Tamper Protection off by hand in Windows Security. PowerX will not touch that setting for you.",
            Risk = TweakRisk.SecurityTradeoff,
            Privilege = PrivilegeLevel.Administrator,
            Restart = RestartScope.Reboot,
            Recommended = false,
            Sources = [new Evidence("Policy Windows Defender\\DisableAntiSpyware; Real-Time Protection\\DisableRealtimeMonitoring", "https://learn.microsoft.com/microsoft-365/security/defender-endpoint/microsoft-defender-antivirus-windows")],
            Operation = new RegistryTweakOperation(
                new RegistryValueSpec(RegistryHive2.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows Defender", "DisableAntiSpyware", RegistryValueKind.DWord, 1, null),
                new RegistryValueSpec(RegistryHive2.LocalMachine, @"SOFTWARE\Policies\Microsoft\Windows Defender\Real-Time Protection", "DisableRealtimeMonitoring", RegistryValueKind.DWord, 1, null)),
        },

        new TweakDefinition
        {
            Id = "security.disable-uac",
            Name = "Turn off User Account Control (UAC)",
            Category = "Security (advanced)",
            Tags = ["security", "uac", "elevation"],
            WhatItDoes = "Sets EnableLUA to 0, which turns UAC off completely. No consent or credential prompts, and every process for an admin account runs with full admin rights.",
            WhyYouMightWant = "A single-user machine where the prompts get in the way, or a legacy line-of-business app that misbehaves under UAC virtualization.",
            Downside = "A big drop in security. Malware that reaches your account runs elevated with no prompt, and file and registry virtualization stop. It also breaks most Store and packaged apps, including parts of Windows, because they need UAC on. Needs a reboot.",
            Risk = TweakRisk.SecurityTradeoff,
            Privilege = PrivilegeLevel.Administrator,
            Restart = RestartScope.Reboot,
            Recommended = false,
            Sources = [new Evidence("Policies\\System\\EnableLUA (1 = on, 0 = off)", "https://learn.microsoft.com/windows/security/application-security/application-control/user-account-control/settings-and-configuration")],
            Operation = new RegistryTweakOperation(
                new RegistryValueSpec(RegistryHive2.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", "EnableLUA", RegistryValueKind.DWord, 0, 1)),
        },
    ];

    private const string WindowsAiPolicy = @"SOFTWARE\Policies\Microsoft\Windows\WindowsAI";
    private const string WindowsAiUserPolicy = @"Software\Policies\Microsoft\Windows\WindowsAI";
    private const string HomeClsid = @"Software\Classes\CLSID\{f874310e-b6b7-47dc-bc84-b9e6b38f5903}";
    private const string GalleryClsid = @"Software\Classes\CLSID\{e88865ea-0e1c-4e20-9aa6-edcd0212c87c}";

    private static RegistryValueSpec Paint(string name) => new(
        RegistryHive2.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\Paint",
        name, RegistryValueKind.DWord, 1, null);

    private static RegistryValueSpec Edge(string name, int applied) => new(
        RegistryHive2.LocalMachine, @"SOFTWARE\Policies\Microsoft\Edge",
        name, RegistryValueKind.DWord, applied, null);

    private const string WuPolicy = @"SOFTWARE\Policies\Microsoft\Windows\WindowsUpdate";

    private static RegistryValueSpec Cdm(string name) => new(
        RegistryHive2.CurrentUser,
        @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager",
        name, RegistryValueKind.DWord, 0, 1);
}
