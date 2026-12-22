/* Sample data for the playground (see site/README.md). Nothing here describes a real PC.
   tweaks: id, group, name, what it does, downside, risk, recommended, restart. Copied from docs/TWEAK_CATALOG.md. */
window.PX_DATA = {
  tweaks: [
    ["appearance.dark-mode", "Appearance", "Use dark mode for Windows and apps", "Switches both the Windows mode (taskbar, Start) and the default app mode to dark, the same as choosing Dark in Settings > Personalisation > Colours.", "Undoing it goes back to Light, Windows' default, even if you had a mixed setting before.", "Low", 0, "none"],
    ["explorer.classic-context-menu", "File Explorer", "Restore the classic right-click menu", "Brings back the full Windows 10 style right-click menu, so there is no \"Show more options\" step.", "You lose the compact Windows 11 menu and its icon row. A few apps only design for the new one.", "Moderate", 0, "Explorer"],
    ["explorer.compact-mode", "File Explorer", "Use compact spacing in File Explorer", "Tightens the row spacing in Explorer lists (the \"Use compact mode\" folder option).", "Smaller targets for touch.", "Low", 0, "Explorer"],
    ["explorer.disable-sync-provider-ads", "File Explorer", "Hide OneDrive and sync provider ads in Explorer", "Turns off the \"sync provider notifications\" that show OneDrive promotions and prompts inside the Explorer window.", "You will not see OneDrive storage prompts in Explorer.", "Low", 1, "Explorer"],
    ["explorer.hide-gallery", "File Explorer", "Hide Gallery in the File Explorer sidebar", "Removes the Gallery entry (a photo timeline) from the navigation pane in File Explorer.", "The photo timeline is no longer in Explorer. Your pictures are not affected.", "Low", 0, "Explorer"],
    ["explorer.hide-home", "File Explorer", "Hide Home in the File Explorer sidebar", "Removes the Home entry (recent and recommended files) from the navigation pane in File Explorer.", "The recent-files view is gone from the sidebar. Turn on \"Open File Explorer to This PC\" too, or Explorer may still open on Home.", "Low", 0, "Explorer"],
    ["explorer.launch-to-this-pc", "File Explorer", "Open File Explorer to This PC", "Makes Explorer open on \"This PC\" instead of \"Home\".", "You lose the quick recent-files view on the Home page.", "Low", 0, "Explorer"],
    ["explorer.show-file-extensions", "File Explorer", "Show file name extensions", "Shows the file type (.exe, .pdf, .txt) on every file in Explorer.", "File names look a little busier. Nothing stops working.", "Low", 1, "Explorer"],
    ["explorer.show-hidden-files", "File Explorer", "Show hidden files and folders", "Shows files and folders that have the Hidden attribute. Protected operating-system files stay hidden.", "More clutter in day-to-day browsing, and it is easier to move or delete something by accident.", "Moderate", 0, "Explorer"],
    ["gaming.disable-game-dvr", "Gaming", "Disable background game recording (Game DVR)", "Turns off the background capture path that Xbox Game Bar uses to keep recording your gameplay.", "\"Record the last 30 seconds\" and background clips stop working. Manual capture in Game Bar may also stop.", "Moderate", 0, "SignOut"],
    ["input.disable-sticky-keys-shortcut", "Input", "Stop Shift x5 turning on Sticky Keys", "Turns off the shortcut where pressing Shift five times asks to turn on Sticky Keys. Sticky Keys itself still works from Settings.", "If you rely on that shortcut to turn Sticky Keys on, use Settings > Accessibility > Keyboard instead.", "Low", 0, "SignOut"],
    ["privacy.disable-pointer-suggestions", "Input", "Disable \"Enhance pointer precision\" (mouse acceleration)", "Turns off the Windows mouse acceleration curve, so pointer movement tracks your hand 1:1.", "If you are used to acceleration, slow precise movements feel different at first.", "Low", 0, "SignOut"],
    ["edge.disable-ads-and-suggestions", "Microsoft Edge", "Quiet Microsoft Edge: no shopping, rewards or recommendations", "Uses Edge policies to turn off the shopping assistant, Microsoft Rewards, feature recommendations and Spotlight promotions, the news feed on the new-tab page, and the first-run setup screens.", "Edge shows \"Your browser is managed by your organisation\" in its menu while any Edge policy is set. That only means a policy is in place.", "Low", 0, "Application"],
    ["edge.disable-copilot-sidebar", "Microsoft Edge", "Remove Copilot and the sidebar from Microsoft Edge", "Uses Edge policies to turn off the sidebar with its Copilot button, Copilot reading the page you are on, and the inline \"Rewrite with Copilot\" in text boxes.", "The sidebar apps go too. Edge shows \"managed by your organisation\" while a policy is set.", "Low", 0, "Application"],
    ["multitasking.disable-snap-assist", "Multitasking", "Disable Snap Assist suggestions", "After you snap a window, Windows stops offering a grid of your other windows to fill the rest of the screen.", "You place the second window yourself.", "Low", 0, "none"],
    ["performance.best-appearance-for-speed", "Performance", "Adjust visual effects for best performance", "Turns off window and menu animations, fade and slide effects, drag-full-window, listview shadows and Aero Peek. This is the same set as \"Adjust for best performance\" in System Properties > Performance, but it leaves font smoothing on.", "The UI is flat and abrupt, with no smooth transitions.", "Low", 0, "SignOut"],
    ["performance.disable-search-indexing", "Performance", "Turn off Windows Search indexing", "Disables the Windows Search service, so it stops indexing your files in the background.", "Search inside File Explorer and Outlook gets much slower, because it falls back to scanning. Start-menu app search is not affected.", "Advanced", 0, "Reboot"],
    ["performance.disable-transparency", "Performance", "Turn off transparency effects", "Turns off the acrylic blur on the Start menu, taskbar and other surfaces.", "Those surfaces go solid. Purely a look.", "Low", 0, "none"],
    ["performance.instant-menus", "Performance", "Remove the menu-open delay", "Sets the menu-show delay to 0 ms. The default is 400 ms.", "Menus can feel twitchy if you sweep the mouse across them fast.", "Low", 0, "SignOut"],
    ["performance.no-startup-delay", "Performance", "Remove the startup-app delay", "Removes the roughly 10-second wait Windows adds before it launches your startup apps after you sign in.", "The desktop may feel a bit busier in the first few seconds after login.", "Low", 0, "none"],
    ["power.disable-fast-startup", "Power", "Turn off Fast Startup (full shutdowns)", "Makes Shut down a real shutdown instead of a partial hibernate of the Windows kernel.", "Cold boots take a few seconds longer, mostly noticeable on a hard drive.", "Low", 0, "Reboot"],
    ["privacy.advertising-id", "Privacy", "Disable the advertising ID", "Turns off the per-user advertising identifier that apps use to build an ad profile of you.", "The ads you see get less targeted. Nothing else changes.", "Low", 1, "none"],
    ["privacy.disable-activity-history", "Privacy", "Turn off activity history", "Sets the policies that stop Windows recording and uploading your activity history (which files, sites and apps you used, and when).", "Features that resume your work on another device lose that history.", "Low", 0, "none"],
    ["privacy.disable-app-launch-tracking", "Privacy", "Stop tracking which apps you open", "Turns off \"Let Windows improve Start and search results by tracking app launches\".", "Start's \"Most used\" list and some search ranking stop reflecting what you use.", "Low", 0, "none"],
    ["privacy.disable-lockscreen-facts", "Privacy", "Hide lock screen tips and fun facts", "Stops Windows Spotlight overlaying tips, ads and trivia on the lock screen.", "You lose the like and dislike buttons for the Spotlight picture, and the daily fact.", "Low", 0, "none"],
    ["privacy.disable-suggested-content", "Privacy", "Stop suggested content in Settings and Start", "Turns off the Content Delivery Manager feeds that push app promotions, suggested content and tips into Settings, Start and notifications.", "You no longer see Microsoft's suggested apps or feature tips.", "Low", 1, "none"],
    ["privacy.disable-tips-and-welcome", "Privacy", "Stop tips and the \"finish setting up\" screens", "Turns off the tips-and-tricks notifications, the \"what's new\" welcome page after updates, and the full-screen \"let's finish setting up your device\" prompt.", "You miss Microsoft's own pointers to new features after an update.", "Low", 0, "none"],
    ["privacy.hide-settings-365-ads", "Privacy", "Hide Microsoft 365 and account ads in Settings", "Sets the policy that removes the Microsoft 365, OneDrive and Game Pass promotion cards from the Settings Home page and the account pages.", "Real account warnings, such as a password problem, may also stop appearing there.", "Low", 0, "none"],
    ["privacy.no-feedback-prompts", "Privacy", "Never ask me for feedback", "Sets \"Feedback frequency\" to Never, so Windows stops popping up surveys about how it is doing.", "None. You can still send feedback from Feedback Hub whenever you like.", "Low", 0, "none"],
    ["privacy.no-silent-app-installs", "Privacy", "Stop Windows installing suggested apps on its own", "Turns off the Content Delivery Manager feed that quietly installs promoted apps and games (the ones that turn up in Start after an update).", "None worth noting. Apps you install yourself are not affected.", "Low", 1, "none"],
    ["privacy.reduce-telemetry", "Privacy", "Set diagnostic data to the minimum for this edition", "Drops the system diagnostic-data level to the lowest Windows allows on this edition. That is Security on Enterprise and Education, and \"Required only\" everywhere else.", "Home and Pro cannot go below Required. Some Insider and feedback features expect more.", "Low", 1, "none"],
    ["privacy.tailored-experiences", "Privacy", "Turn off tailored experiences", "Stops Windows using your diagnostic data to personalise tips, ads and recommendations.", "Suggestions in Settings and on the lock screen become generic.", "Low", 1, "none"],
    ["search.disable-web-results", "Search", "Remove web results from Start search", "Stops the Start menu search box sending your queries to Bing and showing web results.", "No inline web answers from the Start search box. Open a browser instead.", "Low", 1, "Explorer"],
    ["security.disable-defender-realtime", "Security (advanced)", "Turn off Microsoft Defender real-time protection (policy)", "Writes the Group Policy values that disable Microsoft Defender Antivirus and its real-time monitoring. Meant for machines running a different, active antivirus.", "If nothing else is protecting the machine, it is now open to file-based malware. On Windows 10 and 11 with Tamper Protection on (the default) these values are ignored until you turn Tamper Protection off by hand in Windows Security. PowerX will not touch that setting for you.", "SecurityTradeoff", 0, "Reboot"],
    ["security.disable-firewall", "Security (advanced)", "Turn off the Windows Firewall (all profiles)", "Sets the Domain, Private and Public firewall profiles to off in the Windows Firewall service config.", "Every listening service on this PC is now reachable from the local network. Do not do this on public Wi-Fi or any network you do not trust.", "SecurityTradeoff", 0, "none"],
    ["security.disable-smartscreen", "Security (advanced)", "Turn off SmartScreen (apps and files, Edge, Store)", "Uses policy to turn off the Microsoft Defender SmartScreen reputation check for downloaded programs, for Edge and for Store apps.", "You lose an early warning against malware and phishing sites that are new. Only sensible if you are careful about what you run and keep another layer, such as Defender real-time or a DNS filter.", "SecurityTradeoff", 0, "SignOut"],
    ["security.disable-uac", "Security (advanced)", "Turn off User Account Control (UAC)", "Sets EnableLUA to 0, which turns UAC off completely. No consent or credential prompts, and every process for an admin account runs with full admin rights.", "A big drop in security. Malware that reaches your account runs elevated with no prompt, and file and registry virtualization stop. It also breaks most Store and packaged apps, including parts of Windows, because they need UAC on. Needs a reboot.", "SecurityTradeoff", 0, "Reboot"],
    ["start.disable-recommendations", "Start", "Reduce Start menu recommendations", "Stops the Start menu showing tips, app promotions and recommended website shortcuts.", "The recommended area no longer shows suggested content. Your recent files still appear there.", "Low", 1, "none"],
    ["start.hide-phone-link", "Start", "Hide the phone panel in Start", "Removes the Phone Link \"mobile device\" panel from the side of the Start menu.", "Your phone's texts and calls are no longer one click away in Start. Phone Link itself still works.", "Low", 0, "none"],
    ["desktop.show-seconds-in-clock", "Taskbar", "Show seconds in the taskbar clock", "Adds a seconds field to the taskbar clock.", "A tiny bit of extra work redrawing the clock every second. You will not notice it on modern hardware.", "Low", 0, "Explorer"],
    ["taskbar.align-left", "Taskbar", "Align the taskbar to the left", "Moves the taskbar icons and the Start button to the left, like Windows 10.", "None.", "Low", 0, "Explorer"],
    ["taskbar.collapse-search", "Taskbar", "Shrink taskbar search to an icon", "Swaps the wide taskbar search box for a small icon. (You can also hide search entirely; this sets it to the icon.)", "One extra click before you can start typing a search.", "Low", 0, "Explorer"],
    ["taskbar.end-task", "Taskbar", "Add \"End task\" to the taskbar right-click menu", "Adds an \"End task\" item when you right-click an app on the taskbar. It closes the app straight away, the same as ending it in Task Manager.", "Easy to hit by mistake, and unsaved work in that app is lost.", "Low", 0, "none"],
    ["taskbar.hide-chat", "Taskbar", "Hide the Chat / Teams button", "Removes the Microsoft Teams (Chat) button from the taskbar.", "No one-click consumer Teams chat.", "Low", 0, "Explorer"],
    ["taskbar.hide-task-view", "Taskbar", "Hide the Task View button", "Removes the Task View button from the taskbar. Win+Tab still works.", "No one-click access to Task View or virtual desktops.", "Low", 0, "Explorer"],
    ["taskbar.hide-widgets", "Taskbar", "Hide the Widgets button", "Removes the Widgets (weather and news) button from the taskbar.", "The Widgets board is no longer one click away. Win+W still opens it unless you also remove the package.", "Low", 0, "Explorer"],
    ["taskbar.last-active-click", "Taskbar", "Clicking a grouped taskbar app goes to its last window", "When an app has several windows open, one click on its taskbar button brings back the window you used last instead of showing the thumbnails. Click again to cycle through the others.", "To pick a window from the thumbnails you hover instead of clicking.", "Low", 0, "Explorer"],
    ["ai.disable-click-to-do", "Windows AI", "Turn off Click to Do", "Sets the policy that turns off Click to Do, the Win+click overlay that analyses whatever is on screen and offers AI actions on it.", "The Win+click and Win+Q actions on text and images go away.", "Low", 0, "SignOut"],
    ["ai.disable-copilot", "Windows AI", "Turn off Windows Copilot", "Hides the Copilot taskbar button and sets the \"Turn off Windows Copilot\" policy for your account and for the machine.", "Newer builds ship Copilot as a normal Store app that ignores this policy. To get rid of that one, remove \"Copilot\" on the Debloat page as well.", "Low", 0, "Explorer"],
    ["ai.disable-notepad-paint-ai", "Windows AI", "Turn off AI features in Notepad and Paint", "Sets the policies that remove Rewrite, Summarise and the other AI tools from Notepad, and Cocreator, Image Creator, generative fill and erase, and background removal from Paint.", "Those AI tools are gone until you undo this. Paint's normal tools are unaffected.", "Low", 0, "Application"],
    ["ai.disable-recall", "Windows AI", "Turn off Recall snapshots", "Sets the policies that stop Recall saving screen snapshots and keep it from being turned on, for your account and for the machine.", "Only matters on Copilot+ PCs that have Recall. You can't search your screen history. Snapshots already saved are not deleted by this; clear them in Settings first.", "Low", 0, "SignOut"],
    ["update.defer-quality-updates", "Windows Update", "Delay monthly quality updates by 30 days", "Holds each monthly cumulative (security) update for 30 days after release before offering it to you.", "You run up to 30 days behind on security fixes. Not a good idea on a machine that faces the internet with nothing else protecting it.", "SecurityTradeoff", 0, "none"],
    ["update.exclude-drivers", "Windows Update", "Don't get drivers from Windows Update", "Stops Windows Update handing you driver updates alongside quality updates. You still install drivers from the vendor or Device Manager.", "Keeping drivers current is now on you.", "Moderate", 0, "none"],
    ["update.no-auto-restart", "Windows Update", "Never auto-restart while I'm signed in", "Windows will not reboot on its own to finish an update while someone is logged on. It waits for you to restart.", "Updates that need a restart sit pending until you reboot, so you have to remember to do it.", "Low", 1, "none"],
    ["update.no-device-companion-apps", "Windows Update", "Don't auto-install apps for new devices", "Sets the policy that stops Windows downloading device metadata and the companion apps that come with it when you plug in a monitor, mouse or laptop dock.", "Devices fall back to generic names and icons in Settings, and you install a vendor's app yourself if you want it. Drivers still install.", "Low", 0, "none"],
    ["update.no-p2p-sharing", "Windows Update", "Don't share updates with other PCs (Delivery Optimization)", "Sets Delivery Optimization to download only from Microsoft, so this PC no longer downloads update pieces from, or uploads them to, other PCs.", "On a home network with several Windows PCs, each one downloads its updates in full from Microsoft.", "Low", 0, "none"],
    ["update.pin-feature-version", "Windows Update", "Pause feature updates (pin to the current version)", "Pins Windows to the feature-update version you are on now. New feature updates (say 24H2 to 25H2) are held back. Monthly security and quality updates keep installing.", "No new Windows features until you remove the pin. Microsoft eventually forces the update when your version nears end of servicing.", "Advanced", 0, "none"]
  ],
  applied: ["privacy.advertising-id", "explorer.launch-to-this-pc"],
  /* id, name, tone, text, tweak ids: the built-in profiles in OptimizationProfile.cs */
  profiles: [
    ["recommended", "Recommended", "Conservative", "Safe quality-of-life and privacy changes that almost everyone benefits from. Nothing here changes how Windows behaves in a way that would surprise you.",
      ["explorer.show-file-extensions", "explorer.disable-sync-provider-ads", "privacy.advertising-id", "privacy.tailored-experiences", "privacy.disable-suggested-content", "start.disable-recommendations", "search.disable-web-results", "update.no-auto-restart", "privacy.reduce-telemetry", "privacy.no-silent-app-installs"]],
    ["privacy", "Privacy", "Balanced", "Cuts down advertising, tracking and suggested content, and keeps everything compatible. Includes all the privacy items from Recommended plus a few more.",
      ["privacy.advertising-id", "privacy.tailored-experiences", "privacy.disable-suggested-content", "privacy.disable-lockscreen-facts", "privacy.reduce-telemetry", "search.disable-web-results", "start.disable-recommendations", "explorer.disable-sync-provider-ads", "privacy.no-silent-app-installs", "privacy.disable-tips-and-welcome", "privacy.disable-app-launch-tracking", "privacy.disable-activity-history", "privacy.no-feedback-prompts"]],
    ["lowspec", "Potato mode (low-spec)", "Aggressive", "For an old or weak PC. Turns off the visual effects, transparency and background work that cost the most on slow hardware, and trims the taskbar.",
      ["performance.best-appearance-for-speed", "performance.disable-transparency", "performance.instant-menus", "performance.no-startup-delay", "multitasking.disable-snap-assist", "taskbar.hide-widgets", "gaming.disable-game-dvr", "start.disable-recommendations", "privacy.disable-suggested-content", "explorer.disable-sync-provider-ads"]],
    ["gaming", "Gaming", "Balanced", "Evidence-backed changes only. It does not touch Defender, VBS or anything security-related, and it does not promise more FPS. What you get is fewer background interruptions and no constant capture.",
      ["gaming.disable-game-dvr", "performance.best-appearance-for-speed", "performance.no-startup-delay", "multitasking.disable-snap-assist", "taskbar.hide-widgets", "start.disable-recommendations", "privacy.disable-suggested-content", "input.disable-sticky-keys-shortcut"]]
  ],
  /* name, section (0 apps, 1 background, 2 Windows), colour, [exe, cpu %, MB, threads] */
  procs: [
    ["Visual Studio Code", 0, 0, [["Code.exe", 6.4, 512, 28], ["Code.exe", 2.9, 604.2, 46], ["Code.exe", 1.1, 288.5, 22]]],
    ["Google Chrome", 0, 0, [["chrome.exe", 4.8, 388, 32], ["chrome.exe", 1.6, 214.7, 18], ["chrome.exe", 0.6, 176.3, 15], ["chrome.exe", 0.5, 203.5, 16], ["chrome.exe", 0.3, 148.2, 14], ["chrome.exe", 0.2, 132.9, 13], ["chrome.exe", 0.1, 121, 13]]],
    ["OBS Studio", 0, 1, [["obs64.exe", 2.2, 366.1, 38]]],
    ["Microsoft Teams", 0, 2, [["Teams.exe", 1.3, 402.5, 41]]],
    ["Windows Explorer", 0, 2, [["explorer.exe", 0.9, 214.5, 78]]],
    ["PowerX", 0, 3, [["PowerX.App.exe", 0.6, 142, 24]]],
    ["Spotify", 0, 4, [["Spotify.exe", 0.7, 226.8, 40], ["Spotify.exe", 0, 74.1, 14]]],
    ["Steam", 0, 1, [["steam.exe", 0.4, 158, 33]]],
    ["Windows Terminal", 0, 5, [["WindowsTerminal.exe", 0.3, 96.3, 20]]],
    ["Discord", 0, 2, [["Discord.exe", 0.2, 214, 38], ["Discord.exe", 0, 88.6, 20]]],
    ["Epic Games Launcher", 0, 4, [["EpicGamesLauncher.exe", 0.2, 268.4, 44]]],
    ["Steam Client WebHelper", 1, 6, [["steamwebhelper.exe", 0.9, 344.6, 27]]],
    ["Microsoft OneDrive", 1, 1, [["OneDrive.exe", 0.2, 118.7, 29]]],
    ["NVIDIA Container", 1, 7, [["nvcontainer.exe", 0.1, 62.4, 22]]],
    ["PowerShell", 1, 0, [["powershell.exe", 0.1, 74.6, 12]]],
    ["Aura Lighting Service", 1, 7, [["LightingService.exe", 0.1, 46.8, 22]]],
    ["NVIDIA Web Helper Service", 1, 2, [["NVIDIA Web Helper.exe", 0, 41.2, 15]]],
    ["Realtek HD Audio Universal Service", 1, 1, [["RtkAudUService64.exe", 0, 9.4, 7]]],
    ["Phone Link", 1, 6, [["PhoneExperienceHost.exe", 0, 96.4, 27]]],
    ["Widgets", 1, 3, [["Widgets.exe", 0, 120.7, 33], ["WidgetService.exe", 0, 58.2, 20]]],
    ["Java Update Scheduler", 1, 1, [["jusched.exe", 0, 7.3, 5]]],
    ["Desktop Window Manager", 2, 0, [["dwm.exe", 1.6, 168, 24]]],
    ["Antimalware Service Executable", 2, 3, [["MsMpEng.exe", 1.2, 296, 44]]],
    ["Windows Search Indexer", 2, 6, [["SearchIndexer.exe", 0.4, 112.4, 30]]],
    ["Service Host", 2, 6, [["svchost.exe", 0.3, 44.1, 34], ["svchost.exe", 0.2, 40.5, 26], ["svchost.exe", 0.1, 31.6, 19], ["svchost.exe", 0.1, 27.3, 22], ["svchost.exe", 0, 19.4, 14], ["svchost.exe", 0, 18.9, 16], ["svchost.exe", 0, 14.2, 11], ["svchost.exe", 0, 12.1, 9]]],
    ["System", 2, 6, [["System", 0.2, 0.2, 240]]],
    ["Windows Start Experience Host", 2, 0, [["StartMenuExperienceHost.exe", 0, 74.2, 39]]],
    ["Local Security Authority Process", 2, 6, [["lsass.exe", 0.1, 22.7, 13]]],
    ["Services and Controller app", 2, 6, [["services.exe", 0.1, 12.4, 9]]],
    ["Client Server Runtime Process", 2, 6, [["csrss.exe", 0.1, 5.6, 12]]],
    ["Windows Start-Up Application", 2, 6, [["wininit.exe", 0, 6.3, 3]]],
    ["Registry", 2, 6, [["Registry", 0, 96, 4]]]
  ],
  /* program, port, bound to, protocol, others on the network can reach it */
  ports: [["svchost.exe", 135, "0.0.0.0", "TCP", 1], ["System", 445, "0.0.0.0", "TCP", 1], ["Code.exe", 3000, "127.0.0.1", "TCP", 0], ["svchost.exe", 5040, "0.0.0.0", "TCP", 1], ["Spotify.exe", 7768, "127.0.0.1", "TCP", 0], ["steam.exe", 27036, "0.0.0.0", "TCP", 1], ["wininit.exe", 49665, "127.0.0.1", "TCP", 0]],
  /* program, remote address (all from the ranges set aside for documentation) */
  conns: [["chrome.exe", "203.0.113.46:443"], ["chrome.exe", "198.51.100.17:443"], ["Teams.exe", "203.0.113.132:443"], ["Code.exe", "192.0.2.201:443"], ["Spotify.exe", "198.51.100.25:443"], ["Discord.exe", "203.0.113.233:443"], ["steam.exe", "198.51.100.90:27021"]],
  /* name, publisher, command, all users, on, seconds at boot, program is missing */
  startup: [
    ["Adobe GC Invoker Utility", "Adobe Inc.", "\"C:\\Program Files (x86)\\Common Files\\Adobe\\AdobeGCClient\\AGCInvokerUtility.exe\"", 1, 0, 0],
    ["NVIDIA App", "NVIDIA Corporation", "\"C:\\Program Files\\NVIDIA Corporation\\NVIDIA App\\CEF\\NVIDIA app.exe\" --start-minimized", 1, 1, 0],
    ["RtkAudUService", "Realtek Semiconductor", "\"C:\\WINDOWS\\System32\\DriverStore\\FileRepository\\realtekservice\\RtkAudUService64.exe\" -background", 1, 1, 0],
    ["SecurityHealth", "Microsoft Corporation", "C:\\WINDOWS\\system32\\SecurityHealthSystray.exe", 1, 1, 0],
    ["Discord", "Discord Inc.", "C:\\Users\\user\\AppData\\Local\\Discord\\Update.exe --processStart Discord.exe", 0, 1, 1.4],
    ["EpicGamesLauncher", "Epic Games, Inc.", "\"C:\\Program Files (x86)\\Epic Games\\Launcher\\Portal\\Binaries\\Win64\\EpicGamesLauncher.exe\" -silent", 0, 0, 2.6],
    ["OneDrive", "Microsoft Corporation", "\"C:\\Program Files\\Microsoft OneDrive\\OneDrive.exe\" /background", 0, 1, 0.2],
    ["Spotify", "Spotify AB", "C:\\Users\\user\\AppData\\Roaming\\Spotify\\Spotify.exe --autostart --minimized", 0, 1, 0.6],
    ["Steam", "Valve Corporation", "\"C:\\Program Files (x86)\\Steam\\steam.exe\" -silent", 0, 1, 0],
    ["Backup and Sync", "Google LLC", "\"C:\\Program Files\\Google\\Drive File Stream\\launch.bat\"", 0, 1, 0, 1]
  ],
  boots: [31.2, 34.9, 38.1, 32.8, 33.5, 36.4, 30.7, 34.1, 31.9, 35.8, 33.2, 41.6],
  /* name, path, text, what it runs, when, group, on */
  tasks: [
    ["NvTmRep_CrashReport3", "", "NVIDIA telemetry reporting.", "nvtmrep.exe", "daily", 0],
    ["Microsoft Compatibility Appraiser", "\\Microsoft\\Windows\\Application Experience", "Application compatibility telemetry and app-usage inventory sent to Microsoft.", "compattelrunner.exe", "daily, at logon", 0],
    ["Consolidator", "\\Microsoft\\Windows\\Customer Experience Improvement Program", "The Customer Experience Improvement Program (CEIP) uploads usage data to Microsoft.", "wsqmcons.exe", "daily", 0],
    ["Adobe Acrobat Update Task", "", "Adobe Acrobat/Reader updater.", "AdobeARM.exe", "at logon, daily", 1],
    ["GoogleUpdateTaskMachineUA", "", "Google's silent updater (Chrome, Drive). Disable only if you will update Google apps yourself.", "GoogleUpdate.exe /ua", "daily", 1],
    ["MicrosoftEdgeUpdateTaskMachineCore", "", "Microsoft Edge's updater. Edge also updates through Windows Update.", "MicrosoftEdgeUpdate.exe /c", "at logon, daily", 1]
  ],
  /* id, name, bytes, files, recommended, label, group, text, note */
  cleanup: [
    ["recycle-bin", "Recycle Bin", 2310e6, 412, 0, "Safe to remove", 0, "Everything currently in the Recycle Bin, for all drives. Gone for good afterwards.", "Per drive: C: 1.9 GB, D: 410 MB"],
    ["user-temp", "Temporary files (your account)", 3870e6, 18204, 1, "Safe to remove", 0, "The per-user %TEMP% folder. Files changed in the last 24 hours and anything an app still has open are left alone.", "212 files newer than 24 hours left alone"],
    ["windows-temp", "Temporary files (Windows)", 612e6, 1930, 1, "Safe to remove", 0, "C:\\Windows\\Temp, shared scratch space. Files changed in the last 24 hours are left alone."],
    ["wu-cache", "Windows Update download cache", 1420e6, 96, 1, "Safe to remove", 1, "Already-installed update packages. Safe to clear; Windows re-downloads if needed."],
    ["wu-reset-backups", "Old Windows Update caches", 2640e6, 1312, 0, "Safe to remove", 1, "Copies of the Windows Update folders that a Windows Update reset set aside. Windows does not use these."],
    ["delivery-opt", "Delivery Optimization cache", 880e6, 41, 1, "Safe to remove", 1, "Update pieces Windows keeps to share with other PCs. Nothing is lost."],
    ["thumb-cache", "Thumbnail cache", 214e6, 9, 0, "Rebuilds itself", 1, "Explorer's thumbnail database. The first browse of a folder is slower afterwards."],
    ["dx-shader", "DirectX / GPU shader cache", 1060e6, 3320, 0, "Rebuilds itself", 1, "Compiled shaders. They rebuild automatically; the first launch of a game afterwards is slower."],
    ["steam-cache", "Steam caches", 2960e6, 4118, 0, "Rebuilds itself", 2, "Steam's web cache, game shader caches and download manifests. Games, saves and workshop items stay."],
    ["teams-cache", "Microsoft Teams cache", 1150e6, 6402, 0, "Rebuilds itself", 2, "Cached pictures, web content and GPU caches of Teams. Chats, files and settings stay."],
    ["gpu-installers", "Graphics driver installer leftovers", 1270e6, 702, 1, "Safe to remove", 2, "Setup files the NVIDIA driver installer unpacked. The driver is already installed."],
    ["chrome-cache", "Google Chrome cache", 1310e6, 9442, 0, "Rebuilds itself", 2, "Chrome's browser cache (not history, cookies or passwords)."],
    ["npm-cache", "npm cache", 2140e6, 61005, 0, "Downloads again", 2, "Packages npm keeps after downloading them. It downloads what it needs again on the next install."]
  ],
  /* folders are [name, days old, [children]], files are [name, MB, days old] */
  tree: ["C:\\", 0, [
    ["Users", 1, [["user", 1, [
      ["Downloads", 1, [["Old installers", 500, [["VSCodeUserSetup-x64.exe", 98, 500], ["GameLauncherSetup.exe", 260, 640]]], ["Win11_24H2_English_x64.iso", 5820, 420], ["vacation-photos.zip", 3277, 300], ["vacation-photos (1).zip", 3277, 299], ["driver-pack.zip", 1126, 700], ["VSCodeUserSetup-x64.exe", 98, 60], ["report-final.pdf", 4, 15]]],
      ["Videos", 20, [["Captures", 30, [["clip-0412.mp4", 1638, 31], ["shared-video.mp4", 900, 30]]], ["wedding.mov", 12186, 900], ["family-2023.mp4", 7475, 380], ["screen-recording.mkv", 2458, 25]]],
      ["Pictures", 5, [["Camera Roll", 5, [["VID_2040.mp4", 760, 6], ["IMG_2041.heic", 4, 5]]], ["panorama.tif", 640, 500], ["wallpaper.png", 22, 100]]],
      ["Documents", 2, [["scans.pdf", 410, 600], ["thesis.docx", 48, 800], ["budget.xlsx", 3, 10]]],
      ["AppData", 0, [["Local", 0, [["Packages", 4, [["store-cache.bin", 2150, 10]]], ["Google", 0, [["Chrome cache.dat", 1843, 0]]], ["Temp", 0, [["cache.tmp", 1331, 45], ["setup-log.etl", 300, 90]]], ["IconCache.db", 40, 1]]], ["Roaming", 1, [["Code backup.zip", 780, 250]]]]],
      ["source", 3, [["node_modules.tar", 2662, 200], ["build.pdb", 900, 3], ["app.obj", 120, 3]]],
      ["Music", 400, [["album.flac", 1229, 1200], ["podcast.mp3", 180, 700]]]
    ]], ["Public", 200, [["shared-video.mp4", 900, 600]]]]],
    ["Games", 12, [["game-data.pak", 49152, 12], ["shader-cache.bin", 3379, 12]]],
    ["Windows", 3, [["WinSxS", 3, [["components.dll", 9114, 3], ["manifests.cat", 1126, 3]]], ["System32", 3, [["drivers.sys", 3277, 3], ["system.dll", 2765, 3]]], ["Installer", 30, [["office-update.msp", 2970, 400]]], ["SoftwareDistribution", 2, [["windows-update.cab", 1843, 2]]], ["explorer.exe", 5, 30]]],
    ["Program Files", 9, [["assets.pak", 9421, 9], ["big-app.dll", 2150, 9], ["editor.exe", 900, 9]]],
    ["ProgramData", 2, [["Package Cache.cab", 6246, 2]]],
    ["Program Files (x86)", 40, [["legacy.dll", 4506, 40]]],
    ["$Recycle.Bin", 6, [["$R0X1.iso", 2048, 6]]],
    ["hiberfil.sys", 13912, 0], ["pagefile.sys", 10035, 0], ["swapfile.sys", 256, 0]
  ]],
  duplicates: [
    [3277, ["C:\\Users\\user\\Downloads\\vacation-photos.zip", "C:\\Users\\user\\Downloads\\vacation-photos (1).zip"]],
    [900, ["C:\\Users\\Public\\shared-video.mp4", "C:\\Users\\user\\Videos\\Captures\\shared-video.mp4"]],
    [98, ["C:\\Users\\user\\Downloads\\VSCodeUserSetup-x64.exe", "C:\\Users\\user\\Downloads\\Old installers\\VSCodeUserSetup-x64.exe"]]
  ],
  /* name, text, how long, console lines */
  repair: [
    ["Scan & repair system files (SFC)", "Scans every protected Windows file and restores corrupt ones from a local cache. Run DISM RestoreHealth first if SFC can't fix something.", "10 to 20 min", ["> sfc /scannow", "Beginning system scan. This process will take some time.", "Beginning verification phase of system scan.", "%Verification # complete.", "+Windows Resource Protection did not find any integrity violations."]],
    ["Verify system files only (SFC, read-only)", "Checks protected files and reports problems without changing anything.", "5 to 15 min", ["> sfc /verifyonly", "Beginning system scan. This process will take some time.", "%Verification # complete.", "+Windows Resource Protection did not find any integrity violations."]],
    ["Check component store health (DISM, fast)", "A quick flag check of the Windows image. Read-only.", "Under a minute", ["> dism /English /Online /Cleanup-Image /CheckHealth", "Deployment Image Servicing and Management tool", "+No component store corruption detected.", "+The operation completed successfully."]],
    ["Scan component store health (DISM)", "A deeper scan of the Windows component store for corruption. Read-only, a few minutes.", "2 to 10 min", ["> dism /English /Online /Cleanup-Image /ScanHealth", "Deployment Image Servicing and Management tool", "%[==========  #  ==========]", "+No component store corruption detected.", "+The operation completed successfully."]],
    ["Repair Windows image (DISM RestoreHealth)", "Repairs the component store using Windows Update as the source. Needs internet; can take 10 to 30 minutes.", "10 to 30 min", ["> dism /English /Online /Cleanup-Image /RestoreHealth", "Deployment Image Servicing and Management tool", "%[==========  #  ==========]", "+The restore operation completed successfully.", "+The operation completed successfully."]]
  ],
  /* name, vendor and class, year-month, version, label */
  drivers: [
    ["NVIDIA GeForce RTX 4070", "NVIDIA · Graphics · Oct 2026", "32.0.15.6094"],
    ["Realtek PCIe GbE Family Controller", "Realtek · Network · Apr 2026", "10.68.0620.2024"],
    ["Intel Wi-Fi 6E AX211 160MHz", "Intel · Network · Jul 2026", "23.60.1.2"],
    ["Samsung NVMe SSD Controller", "Samsung · Storage controller · Jul 2023", "3.3.0.2003", "3 years old"],
    ["Realtek High Definition Audio", "Realtek Semiconductor Corp. · Sound · May 2025", "6.0.9502.1"],
    ["Logitech G HUB Mouse Filter", "Logitech · Input device · Sep 2021", "1.2.4.0", "unsigned"],
    ["AMD SMBus", "Advanced Micro Devices, Inc · System device · Nov 2023", "5.12.0.38", "3 years old"],
    ["Standard NVM Express Controller", "Microsoft · Storage controller · Jun 2026", "10.0.26100.1"],
    ["USB Composite Device", "Microsoft · USB · Jun 2026", "10.0.26100.1"]
  ],
  /* source, level, explanation, log and count */
  events: [
    ["Microsoft-Windows-Kernel-Power", "critical", "The PC restarted without shutting down cleanly (power loss, a hard lock, or a hold of the power button). If it repeats, suspect the PSU, overheating, RAM, or a driver.", "System log · Event ID 41 · once"],
    ["DCOM", "warning", "A DCOM permission warning. Almost always harmless and safe to ignore; Microsoft has said as much.", "System log · Event ID 10016 · 34 times"],
    ["Application Error", "error", "A desktop program crashed. The Crash insights page has the details.", "Application log · Event ID 1000 · 3 times"],
    ["Service Control Manager", "error", "A service failed to start or timed out. If it names a driver or a feature you use, worth investigating; many are optional services that fail quietly.", "System log · Event ID 7009 · 2 times"],
    ["Microsoft-Windows-DNS-Client", "warning", "A DNS name resolution timed out. Network or DNS server hiccup.", "System log · Event ID 1014 · 11 times"]
  ],
  /* subject, kind, confidence, days ago, facts, cause, what to try, still missing */
  crashes: [
    ["Stop error 0x116 (VIDEO_TDR_FAILURE)", "stop error", "moderate confidence", 2, ["The system stopped with bugcheck 0x116, VIDEO_TDR_FAILURE.", "Parameter 2 points at the display driver dxgkrnl.sys.", "A crash dump was written to C:\\Windows\\MEMORY.DMP (18 MB)."], "The graphics driver stopped responding and Windows could not reset it. This usually means an unstable driver, a GPU overclock, or a hardware fault under load.", ["Do a clean reinstall of the current graphics driver.", "Remove any GPU overclock or undervolt and test again.", "Watch GPU temperatures under load."], "A full analysis needs the kernel dump and symbols, which PowerX does not load."],
    ["PhotoViewer.exe stopped responding", "hang", "low confidence", 1, ["PhotoViewer.exe was reported as not responding for 12 seconds, then closed.", "The hang thread was waiting on a file open on drive D:."], "The app blocked the UI thread while reading from a slow or disconnected drive.", ["Check that drive D: is healthy and connected.", "Update the app to its latest version."], "Only the hang report is available. There is no dump to confirm the stack."],
    ["A .NET app crashed with an unhandled exception", ".NET crash", "high confidence", 0, ["SampleTool.exe raised System.IO.FileNotFoundException and did not handle it.", "The message names a config file under the app folder."], "The app expected a configuration file that was missing or in the wrong place, and had no fallback.", ["Reinstall or repair the app so its files are complete.", "If you moved the app folder, put it back or reinstall."], ""]
  ],
  /* group, name, text, kind */
  changes: [
    ["Startup entries", "Spotify", "now enabled", "added"], ["Startup entries", "EpicGamesLauncher", "enabled → disabled", "changed"],
    ["Scheduled tasks", "\\GoogleUpdateTaskMachineUA", "now enabled", "added"], ["Services", "Razer Chroma SDK Service", "now Automatic", "added"],
    ["Installed programs", "Discord", "1.0.9038 → 1.0.9041", "changed"], ["Installed programs", "Steam", "now installed", "added"], ["Installed programs", "CCleaner", "was 6.21", "removed"],
    ["Drivers", "NVIDIA GeForce RTX 4070 (NVIDIA)", "32.0.15.5599 → 32.0.15.6094", "changed"]
  ],
  /* name, text, direction, label */
  firewall: [
    ["Core Networking - DNS (UDP-Out)", "Any program · UDP · port 53 · all networks", "Allows outbound"],
    ["Remote Desktop - User Mode (TCP-In)", "Any program · TCP · port 3389 · all networks", "Allows inbound", "Off"],
    ["Allow inbound 7777 (game server)", "Any program · TCP · port 7777 · all networks", "Allows inbound", "Worth a look"],
    ["Steam", "steam.exe · any protocol · all networks", "Allows inbound"],
    ["Spotify", "Spotify.exe · any protocol · private network", "Allows outbound"],
    ["Block old-app.exe outbound", "old-app.exe · any protocol · all networks", "Blocks outbound"],
    ["File and Printer Sharing (SMB-In)", "Any program · TCP · port 445 · private network", "Allows inbound"]
  ],
  /* display name, service name, text, running, start type */
  services: [
    ["Connected User Experiences and Telemetry", "DiagTrack", "Collects and sends diagnostic data to Microsoft.", 1, "Automatic"],
    ["Print Spooler", "Spooler", "Spools print jobs and talks to the printer.", 1, "Automatic"],
    ["Windows Audio", "Audiosrv", "Manages audio for Windows programs.", 1, "Automatic"],
    ["Windows Search", "WSearch", "Indexes files, e-mail and other content for search.", 1, "Automatic (delayed)"],
    ["Windows Update", "wuauserv", "Finds, downloads and installs updates.", 0, "Manual"],
    ["Fax", "Fax", "Sends and receives faxes.", 0, "Manual"],
    ["Remote Registry", "RemoteRegistry", "Lets remote users change registry settings on this PC.", 0, "Disabled"]
  ],
  /* name, group, text, recommended: from DebloatCatalog.cs */
  apps: [
    ["Microsoft News", "Microsoft consumer", "News aggregator app and its live-tile feed.", 1],
    ["Weather (MSN)", "Microsoft consumer", "MSN Weather app.", 1],
    ["Feedback Hub", "Microsoft consumer", "Sends feedback to Microsoft. Only useful for Insiders.", 1],
    ["Tips", "Microsoft consumer", "The 'Tips' app and its notifications.", 1],
    ["Solitaire Collection", "Games", "Ad-supported card games bundle.", 1],
    ["Clipchamp", "Media", "Microsoft's video editor.", 0],
    ["Phone Link", "Communication", "Links an Android/iPhone to Windows for texts and photos. Remove if you don't pair a phone.", 0],
    ["Copilot", "Windows AI", "The Windows Copilot app.", 0]
  ],
  /* name, publisher, version, MB */
  programs: [
    ["7-Zip", "Igor Pavlov", "26.01", 6], ["Discord", "Discord Inc.", "1.0.9041", 412], ["Google Chrome", "Google LLC", "143.0.7499.110", 640],
    ["Microsoft Visual Studio Code", "Microsoft Corporation", "1.107.1", 395], ["NVIDIA Graphics Driver", "NVIDIA Corporation", "32.0.15.6094", 1480],
    ["OBS Studio", "OBS Project", "32.0.2", 365], ["Spotify", "Spotify AB", "1.2.78", 310], ["Steam", "Valve Corporation", "2.10.91.91", 940]
  ]
};
