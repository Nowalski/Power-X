using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace PowerX.Core.Diagnostics;

/// <summary>
/// Where the cleanup looks: the user's folders, the Windows folder, the system drive and the
/// environment. <see cref="Current"/> reads them from the shell (never from TEMP or other
/// variables a user process can rewrite, except the developer-cache variables, which are checked
/// by <see cref="CleanupScanner.AcceptEnvRoot"/>). Tests build one from plain folders.
/// </summary>
internal sealed record CleanupEnvironment
{
    /// <summary>The real profile folder (from HKLM's ProfileList through the shell), or null.</summary>
    public string? Profile { get; init; }
    /// <summary>LocalAppData, only when it lies inside <see cref="Profile"/>.</summary>
    public string? Local { get; init; }
    /// <summary>Roaming AppData, only when it lies inside <see cref="Profile"/>.</summary>
    public string? Roaming { get; init; }
    /// <summary>AppData\LocalLow, only when it lies inside <see cref="Profile"/>.</summary>
    public string? LocalLow { get; init; }
    /// <summary>Downloads (report only, may be redirected anywhere; nothing there is deleted).</summary>
    public string? Downloads { get; init; }
    public required string Windows { get; init; }
    public required string ProgramData { get; init; }
    /// <summary>The system drive's root, e.g. "C:\".</summary>
    public required string SystemDrive { get; init; }
    /// <summary>Steam's install folder (validated: it holds steam.exe), or null.</summary>
    public string? SteamPath { get; init; }
    public Func<string, string?> Env { get; init; } = Environment.GetEnvironmentVariable;

    public static CleanupEnvironment Current()
    {
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string? local = SafeFolder.UserLocalAppData();
        string? profile = local is null ? null : SafeFolder.UserProfile();
        string? Inside(Guid id)
        {
            if (profile is null) return null;
            try
            {
                string? p = SafeFolder.KnownFolder(id);
                if (p is null) return null;
                p = SafeFolder.Normalize(p);
                return SafeFolder.IsStrictlyInside(p, profile) ? p : null;
            }
            catch (Exception) { return null; }
        }
        string? downloads = null;
        try { downloads = SafeFolder.KnownFolder(SafeFolder.FolderIdDownloads); } catch (Exception) { }
        string sysDrive = Path.GetPathRoot(win) is { Length: > 0 } r ? r : @"C:\";
        return new CleanupEnvironment
        {
            Profile = profile,
            Local = local,
            Roaming = Inside(SafeFolder.FolderIdRoamingAppData),
            LocalLow = Inside(SafeFolder.FolderIdLocalLowAppData),
            Downloads = downloads,
            Windows = win,
            ProgramData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            SystemDrive = sysDrive,
            SteamPath = FindSteam(sysDrive),
        };
    }

    /// <summary>Steam's folder from HKCU (where Steam records it), else the default under Program
    /// Files (x86). Accepted only when steam.exe is there, so a stray value cannot aim the
    /// cleanup somewhere else; the cleanup only ever touches named cache folders inside it.</summary>
    private static string? FindSteam(string sysDrive)
    {
        var candidates = new List<string>();
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            if (k?.GetValue("SteamPath") is string s && s.Length > 0) candidates.Add(s.Replace('/', '\\'));
        }
        catch (Exception) { }
        string x86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        if (x86.Length > 0) candidates.Add(Path.Combine(x86, "Steam"));
        foreach (var c in candidates)
        {
            try
            {
                // HKCU is the user's to rewrite: only an ordinary drive path (no \\?\ or UNC
                // spelling of another folder), not a drive root and nothing inside Windows.
                if (c.StartsWith(@"\\", StringComparison.Ordinal)) continue;
                string full = SafeFolder.Normalize(c);
                if (!Path.IsPathFullyQualified(full) || !CleanupScanner.IsDriveLetterPath(full)
                    || string.Equals(Path.GetPathRoot(full), full, StringComparison.OrdinalIgnoreCase)) continue;
                string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                if (win.Length > 0 && (CleanupScanner.IsInsideFolder(full, win) || string.Equals(full, win, StringComparison.OrdinalIgnoreCase))) continue;
                if (File.Exists(Path.Combine(full, "steam.exe"))) return full;
            }
            catch (Exception) { }
        }
        return null;
    }
}

public static partial class CleanupScanner
{
    /// <summary>How long a temp file must sit unchanged before the cleanup takes it. An installer or
    /// update that is running (or waiting for a restart) keeps its freshly extracted files.</summary>
    public static readonly TimeSpan TempMinAge = TimeSpan.FromHours(24);

    /// <summary>Downloads older than this are listed in the old-downloads report.</summary>
    public static readonly TimeSpan OldDownloadsAge = TimeSpan.FromDays(90);

    public static IReadOnlyList<CleanupTarget> BuildTargets() => BuildTargets(CleanupEnvironment.Current());

    internal static IReadOnlyList<CleanupTarget> BuildTargets(CleanupEnvironment env)
    {
        // Per-user folders come from the shell's LocalAppData, accepted only inside the real
        // profile folder (see SafeFolder.UserLocalAppData). Not the TEMP variable or
        // Path.GetTempPath(): HKCU\Environment can point TEMP anywhere, and this cleanup runs
        // elevated. The user's temp folder is LocalAppData\Temp, as Windows sets it up.
        string? local = env.Local;
        string? userSkip = local is null ? $"Skipped: {SafeFolder.OutsideProfile}" : null;
        string[] User(params string[] relative) =>
            local is null ? [] : relative.Select(r => Path.Combine([local, .. Split(r)])).ToArray();

        // The Windows folder comes from GetWindowsDirectory, which no user setting can move.
        string win = env.Windows;
        string W(params string[] parts) => Path.Combine([win, .. parts]);

        List<CleanupTarget> targets =
        [
            new CleanupTarget
            {
                Id = "recycle-bin", Name = "Recycle Bin", RecommendedDefault = false, IsRecycleBin = true,
                Description = "Everything currently in the Recycle Bin, for all drives. Gone for good afterwards.",
                Paths = [],
            },
            new CleanupTarget
            {
                Id = "user-temp", Name = "Temporary files (your account)", RecommendedDefault = true,
                Description = "The per-user %TEMP% folder. Files changed in the last 24 hours and anything an app still has open are left alone.",
                Paths = User("Temp"), PresetSkipReason = userSkip, MinAge = TempMinAge,
            },
            new CleanupTarget
            {
                Id = "windows-temp", Name = "Temporary files (Windows)", RecommendedDefault = true, NeedsAdmin = true,
                Description = "C:\\Windows\\Temp, shared scratch space. Files changed in the last 24 hours are left alone.",
                Paths = [W("Temp")], MinAge = TempMinAge,
            },
            new CleanupTarget
            {
                Id = "wu-cache", Name = "Windows Update download cache", RecommendedDefault = true, NeedsAdmin = true,
                Description = "Already-installed update packages under SoftwareDistribution\\Download. Safe to clear; Windows re-downloads if needed.",
                Paths = [W("SoftwareDistribution", "Download")],
            },
            new CleanupTarget
            {
                Id = "delivery-opt", Name = "Delivery Optimization cache", RecommendedDefault = true, NeedsAdmin = true,
                Description = "Update pieces Windows keeps to share with other PCs, under SoftwareDistribution\\DeliveryOptimization. Nothing is lost.",
                // Delivery Optimization runs as NetworkService; some builds keep its cache in that
                // service profile instead. Only its Cache folder there, not the service's state.
                Paths =
                [
                    W("SoftwareDistribution", "DeliveryOptimization"),
                    W("ServiceProfiles", "NetworkService", "AppData", "Local", "Microsoft", "Windows", "DeliveryOptimization", "Cache"),
                ],
            },
            new CleanupTarget
            {
                Id = "thumb-cache", Name = "Thumbnail cache", RecommendedDefault = false,
                Description = "Explorer's thumbnail database. Rebuilds automatically (first browse of a folder is slower).",
                // Only the thumbcache_*.db files, as Disk Cleanup's Thumbnails item does. The
                // folder also holds the icon cache and Explorer's startup logs.
                Paths = User(@"Microsoft\Windows\Explorer"), PresetSkipReason = userSkip,
                FilePattern = "thumbcache_*.db",
            },
            new CleanupTarget
            {
                // Not ticked by default: these are the evidence Crash insights reads. Clearing
                // them before a crash is understood leaves nothing to diagnose.
                Id = "crash-dumps", Name = "Crash dumps & error reports", RecommendedDefault = false,
                Description = "Windows Error Reporting's queued and archived reports (yours and the system's) and local minidumps. Crash insights reads these, so keep them until a crash is understood.",
                Paths =
                [
                    ..User("CrashDumps", @"Microsoft\Windows\WER"),
                    W("Minidump"),
                    Path.Combine(env.ProgramData, "Microsoft", "Windows", "WER", "ReportArchive"),
                    Path.Combine(env.ProgramData, "Microsoft", "Windows", "WER", "ReportQueue"),
                    Path.Combine(env.ProgramData, "Microsoft", "Windows", "WER", "Temp"),
                ],
                PresetSkipReason = userSkip,
            },
            new CleanupTarget
            {
                Id = "dx-shader", Name = "DirectX / GPU shader cache", RecommendedDefault = false,
                Description = "Compiled shaders from DirectX and the NVIDIA, AMD and Intel drivers. They rebuild automatically; the first launch of a game or app afterwards is slower and may stutter briefly.",
                Paths =
                [
                    ..User("D3DSCache", @"NVIDIA\DXCache", @"NVIDIA\GLCache", @"AMD\DxCache", @"AMD\DxcCache",
                        @"AMD\GLCache", @"AMD\VkCache", @"Intel\ShaderCache"),
                    ..(env.LocalLow is { } low
                        ? new[] { Path.Combine(low, "NVIDIA", "PerDriverVersion", "DXCache"), Path.Combine(low, "NVIDIA", "PerDriverVersion", "GLCache") }
                        : []),
                ],
                PresetSkipReason = userSkip,
            },
            new CleanupTarget
            {
                Id = "setup-logs", Name = "Windows setup & servicing logs", RecommendedDefault = false, NeedsAdmin = true,
                Description = "CBS / DISM / Panther logs left over from updates and feature installs. Support staff read these after a failed update.",
                Paths =
                [
                    W("Logs", "CBS"),
                    W("Logs", "DISM"),
                    W("Panther"),
                    // Not SoftwareDistribution\DataStore\Logs: those are the transaction logs of the
                    // Windows Update database, not text logs. Deleted while the service is stopped
                    // after a crash or power cut, the database cannot be repaired from them and the
                    // update history goes with it.
                ],
            },
            new CleanupTarget
            {
                Id = "kernel-dumps", Name = "Kernel & live dumps", RecommendedDefault = false, NeedsAdmin = true,
                Description = "MEMORY.DMP and LiveKernelReports. Full and kernel crash dumps, often hundreds of MB each. Crash insights reads these.",
                Paths =
                [
                    W("LiveKernelReports"),
                    W("MEMORY.DMP"),
                ],
            },
            new CleanupTarget
            {
                Id = "inet-cache", Name = "Legacy internet cache", RecommendedDefault = true,
                Description = "The old WinINet / Internet Explorer cache still used by some apps and installers. Rebuilds on its own. Attachments opened from Outlook are kept in a folder next to it and are not touched.",
                // Only the web cache itself. INetCache also holds Content.Outlook, where Outlook
                // puts an attachment opened from a mail: whoever edits it there and presses Save
                // has their only copy in that folder. Content.Word and Content.MSO are Office's.
                Paths = User(@"Microsoft\Windows\INetCache\IE", @"Microsoft\Windows\INetCache\Low\IE"), PresetSkipReason = userSkip,
            },
            new CleanupTarget
            {
                Id = "edge-cache", Name = "Microsoft Edge cache", RecommendedDefault = false,
                Description = "Edge's browser cache (not history, cookies or passwords). Close Edge first or locked files are skipped.",
                Paths = ChromiumCache(@"Microsoft\Edge\User Data"),
                PresetSkipReason = userSkip,
            },
            new CleanupTarget
            {
                Id = "chrome-cache", Name = "Google Chrome cache", RecommendedDefault = false,
                Description = "Chrome's browser cache (not history, cookies or passwords). Close Chrome first.",
                Paths = ChromiumCache(@"Google\Chrome\User Data"),
                PresetSkipReason = userSkip,
            },
        ];

        // The other browsers and apps are listed only when they are installed for this user, so
        // the page does not offer empty rows. Only their cache folders, never the profile itself:
        // history, cookies, passwords and bookmarks live next to these and are not touched.
        if (local is not null)
        {
            void Chromium(string id, string name, string userData, string close)
            {
                if (!Directory.Exists(Path.Combine([local, .. Split(userData)]))) return;
                targets.Add(new CleanupTarget
                {
                    Id = id, Name = name, RecommendedDefault = false,
                    Description = $"{close}'s browser cache (not history, cookies or passwords). Close {close} first or locked files are skipped.",
                    Paths = ChromiumCache(userData),
                });
            }
            Chromium("brave-cache", "Brave cache", @"BraveSoftware\Brave-Browser\User Data", "Brave");
            Chromium("vivaldi-cache", "Vivaldi cache", @"Vivaldi\User Data", "Vivaldi");

            // Opera keeps its cache in a folder of its own under LocalAppData (the profile is in
            // Roaming), directly or, in newer versions, under Default.
            foreach (var (id, name, dir) in new[]
            {
                ("opera-cache", "Opera cache", @"Opera Software\Opera Stable"),
                ("opera-gx-cache", "Opera GX cache", @"Opera Software\Opera GX Stable"),
            })
            {
                string root = Path.Combine([local, .. Split(dir)]);
                if (!Directory.Exists(root)) continue;
                targets.Add(new CleanupTarget
                {
                    Id = id, Name = name, RecommendedDefault = false,
                    Description = $"{name[..^6]}'s browser cache (not history, cookies or passwords). Close {name[..^6]} first or locked files are skipped.",
                    Paths = OperaCachePaths(root),
                });
            }

            // Firefox: LocalAppData\Mozilla\Firefox\Profiles\<profile> holds only caches (the
            // profile with history, cookies and logins is under Roaming). Only cache2 and
            // startupCache are cleaned.
            string ffProfiles = Path.Combine(local, "Mozilla", "Firefox", "Profiles");
            var ff = FirefoxCachePaths(ffProfiles, SubfolderNames(ffProfiles));
            if (ff.Length > 0)
                targets.Add(new CleanupTarget
                {
                    Id = "firefox-cache", Name = "Mozilla Firefox cache", RecommendedDefault = false,
                    Description = "Firefox's browser cache (not history, cookies or passwords). Close Firefox first or locked files are skipped.",
                    Paths = ff,
                });
        }

        targets.AddRange(AppTargets(env));
        targets.AddRange(DeveloperTargets(env));
        targets.AddRange(WindowsLeftoverTargets(env));
        targets.AddRange(ReviewTargets(env));
        return targets;

        string[] ChromiumCache(string userData)
        {
            if (local is null) return [];
            string dir = Path.Combine([local, .. Split(userData)]);
            return ChromiumCachePaths(dir, SubfolderNames(dir));
        }
    }

    /// <summary>The cache folders of a Chromium browser's profiles under <paramref name="userDataDir"/>:
    /// Default (always, so a browser that has not run yet still has its usual path) and every
    /// "Profile N" folder in <paramref name="subfolders"/>. Only Cache and Code Cache.</summary>
    internal static string[] ChromiumCachePaths(string userDataDir, IEnumerable<string> subfolders)
    {
        var profiles = new List<string> { "Default" };
        profiles.AddRange(subfolders
            .Where(IsChromiumProfileFolder)
            .OrderBy(n => n.Length).ThenBy(n => n, StringComparer.OrdinalIgnoreCase));
        return profiles
            .SelectMany(p => new[] { Path.Combine(userDataDir, p, "Cache"), Path.Combine(userDataDir, p, "Code Cache") })
            .ToArray();
    }

    /// <summary>"Profile 1", "Profile 12": the extra profiles Chromium creates. Not "System Profile"
    /// or "Guest Profile", and nothing with a path separator.</summary>
    internal static bool IsChromiumProfileFolder(string name) =>
        name.StartsWith("Profile ", StringComparison.OrdinalIgnoreCase)
        && name.Length > 8 && name[8..].All(char.IsAsciiDigit);

    /// <summary>Opera's cache folders under its LocalAppData folder.</summary>
    internal static string[] OperaCachePaths(string root) =>
    [
        Path.Combine(root, "Cache"), Path.Combine(root, "Code Cache"),
        Path.Combine(root, "Default", "Cache"), Path.Combine(root, "Default", "Code Cache"),
    ];

    /// <summary>The cache2 and startupCache folders of every Firefox profile folder in
    /// <paramref name="subfolders"/> (names like "abcd1234.default-release").</summary>
    internal static string[] FirefoxCachePaths(string profilesDir, IEnumerable<string> subfolders) =>
        subfolders
            .Where(n => n.Length > 0 && n is not "." and not ".." && n.IndexOfAny(['\\', '/']) < 0)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .SelectMany(n => new[] { Path.Combine(profilesDir, n, "cache2"), Path.Combine(profilesDir, n, "startupCache") })
            .ToArray();

    /// <summary>The names of the real folders (not links) directly under <paramref name="dir"/>;
    /// empty when it does not exist or cannot be read.</summary>
    private static List<string> SubfolderNames(string dir)
    {
        try
        {
            if (!Directory.Exists(dir)) return [];
            return Directory.EnumerateDirectories(dir, "*", new EnumerationOptions
            {
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
            }).Select(Path.GetFileName).OfType<string>().ToList();
        }
        catch (Exception) { return []; }
    }

    /// <summary>A relative path written with backslashes, as segments, so the same catalogue builds
    /// real paths on Windows and in the tests on other systems.</summary>
    private static string[] Split(string relative) => relative.Split('\\', StringSplitOptions.RemoveEmptyEntries);

    private static string Join(string root, string relative) => Path.Combine([root, .. Split(relative)]);

    /// <summary>The <paramref name="relative"/> folders under <paramref name="root"/>, for an app
    /// whose <paramref name="marker"/> folder (relative to root) exists; empty otherwise.</summary>
    private static string[] IfPresent(string? root, string marker, params string[] relative) =>
        root is not null && Directory.Exists(Join(root, marker))
            ? relative.Select(r => Join(Join(root, marker), r)).ToArray()
            : [];

    // ---------------------------------------------------------------- apps

    /// <summary>The cache folders an Electron / Chromium-based app keeps next to its settings.</summary>
    private static readonly string[] ElectronCaches = ["Cache", "Code Cache", "GPUCache", @"Service Worker\CacheStorage"];

    internal static IEnumerable<CleanupTarget> AppTargets(CleanupEnvironment env)
    {
        string? local = env.Local, roaming = env.Roaming;

        // Microsoft Teams. Classic Teams (Roaming\Microsoft\Teams) and new Teams (an MSIX app
        // whose WebView2 profiles live under LocalCache\Microsoft\MSTeams\EBWebView). Microsoft's
        // own advice deletes the whole folder; only the web caches are taken here, so sign-in,
        // settings and the diagnostic logs Teams support asks for stay.
        var teams = new List<string>();
        teams.AddRange(IfPresent(roaming, @"Microsoft\Teams", [.. ElectronCaches, @"Application Cache\Cache", "tmp"]));
        if (local is not null)
        {
            string web = Join(local, @"Packages\MSTeams_8wekyb3d8bbwe\LocalCache\Microsoft\MSTeams\EBWebView");
            teams.AddRange(WebViewCachePaths(web, SubfolderNames(web)));
        }
        if (teams.Count > 0)
            yield return new CleanupTarget
            {
                Id = "teams-cache", Name = "Microsoft Teams cache", Paths = teams,
                Description = "Cached pictures, web content and GPU caches of Teams (classic and new). Chats, files and settings stay; Teams is slower on its next start. Close Teams first or locked files are skipped.",
            };

        var discord = new List<string>();
        foreach (var flavour in new[] { "discord", "discordptb", "discordcanary" })
            discord.AddRange(IfPresent(roaming, flavour, ElectronCaches));
        if (discord.Count > 0)
            yield return new CleanupTarget
            {
                Id = "discord-cache", Name = "Discord cache", Paths = discord,
                Description = "Images, videos and web content Discord cached. Messages and settings are on Discord's servers and stay. Close Discord first.",
            };

        var slack = new List<string>();
        slack.AddRange(IfPresent(roaming, "Slack", ElectronCaches));
        slack.AddRange(IfPresent(local, @"Packages\91750D7E.Slack_8she8kybcnzg4\LocalCache\Roaming\Slack", ElectronCaches));
        if (slack.Count > 0)
            yield return new CleanupTarget
            {
                Id = "slack-cache", Name = "Slack cache", Paths = slack,
                Description = "Cached images and web content of the Slack app. Workspaces, messages and sign-in stay. Close Slack first.",
            };

        // Spotify: Data and Storage. Storage also holds songs downloaded for offline listening
        // when the download location was never changed, so this is not ticked by Recommended.
        var spotify = new List<string>();
        spotify.AddRange(IfPresent(local, "Spotify", "Data", "Storage"));
        spotify.AddRange(IfPresent(local, @"Packages\SpotifyAB.SpotifyMusic_zpdnekdrzrea0\LocalCache\Spotify", "Data", "Storage"));
        if (spotify.Count > 0)
            yield return new CleanupTarget
            {
                Id = "spotify-cache", Name = "Spotify cache", Paths = spotify,
                Description = "Music Spotify cached while streaming. Songs downloaded for offline listening are kept here too and download again. Close Spotify first.",
            };

        var zoom = new List<string>();
        zoom.AddRange(IfPresent(roaming, "Zoom", @"data\Cache", @"data\GPUCache", @"data\logs", "logs"));
        if (zoom.Count > 0)
            yield return new CleanupTarget
            {
                Id = "zoom-cache", Name = "Zoom cache and logs", Paths = zoom,
                Description = "Zoom's web cache, GPU cache and log files. Account, settings, chat history and recordings are not touched.",
            };

        // VS Code (and Insiders): caches only. Not User (settings, workspaceStorage, history) or
        // the extensions folder.
        var code = new List<string>();
        foreach (var flavour in new[] { "Code", "Code - Insiders" })
            code.AddRange(IfPresent(roaming, flavour, "Cache", "CachedData", "CachedExtensionVSIXs", "Code Cache", "GPUCache"));
        if (code.Count > 0)
            yield return new CleanupTarget
            {
                Id = "vscode-cache", Name = "Visual Studio Code caches", Paths = code,
                Description = "VS Code's web and compiled-code caches and the downloaded installers of extensions you already have. Settings, extensions and workspace history stay. Close VS Code first.",
            };

        // Steam: the web cache, the shader cache of installed games, and depot manifests. Not the
        // games, saves or workshop content.
        var steam = new List<string>();
        if (env.SteamPath is { } sp)
        {
            steam.Add(Join(sp, @"appcache\httpcache"));
            steam.Add(Join(sp, "depotcache"));
            steam.Add(Join(sp, @"steamapps\shadercache"));
            steam.Add(Join(sp, @"config\htmlcache"));
        }
        steam.AddRange(IfPresent(local, "Steam", "htmlcache"));
        if (steam.Count > 0)
            yield return new CleanupTarget
            {
                Id = "steam-cache", Name = "Steam caches", Paths = steam,
                Description = "Steam's web cache, game shader caches and download manifests. Games, saves and workshop items stay. Games compile shaders again on their next launch (a short stutter). Close Steam first.",
            };

        // Steam libraries on other drives keep their own shader cache. A location of its own, not
        // more folders of the one above: that one's size counts towards the system drive.
        if (env.SteamPath is { } install)
        {
            var shaders = SteamLibraryShaderFolders(install, env);
            if (shaders.Length > 0)
                yield return new CleanupTarget
                {
                    Id = "steam-library-cache", Name = "Steam shader caches (other libraries)", Paths = shaders,
                    Description = "Shader caches in the Steam libraries you added besides Steam's own folder. Games, saves and workshop items stay. Games compile shaders again on their next launch (a short stutter). Close Steam first.",
                };
        }

        if (local is not null)
        {
            string saved = Join(local, @"EpicGamesLauncher\Saved");
            var epic = SubfolderNames(saved)
                .Where(n => n.StartsWith("webcache", StringComparison.OrdinalIgnoreCase))
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .Select(n => Path.Combine(saved, n)).ToArray();
            if (epic.Length > 0)
                yield return new CleanupTarget
                {
                    Id = "epic-cache", Name = "Epic Games Launcher web cache", Paths = epic,
                    Description = "The launcher's store and library web cache. Games and sign-in stay. Close the launcher first.",
                };
        }

        // Driver installers extract themselves to C:\NVIDIA and C:\AMD and leave the files there
        // once the driver is installed. Only the well-known extraction folders.
        var gpu = new List<string>();
        string nv = Join(env.SystemDrive, @"NVIDIA\DisplayDriver");
        if (Directory.Exists(nv)) gpu.Add(nv);
        gpu.AddRange(AmdInstallerFolders(Join(env.SystemDrive, "AMD"), SubfolderNames(Join(env.SystemDrive, "AMD"))));
        if (gpu.Count > 0)
            yield return new CleanupTarget
            {
                Id = "gpu-installers", Name = "Graphics driver installer leftovers", Paths = gpu, NeedsAdmin = true, RecommendedDefault = true,
                // An installer that has just unpacked and is waiting for the user to click Next
                // holds few of its files open; without an age they were deleted under it.
                MinAge = TempMinAge,
                Description = "Setup files the NVIDIA and AMD driver installers unpacked to C:\\NVIDIA\\DisplayDriver and C:\\AMD. Files unpacked in the last 24 hours are left alone, in case an installer is still open; download a fresh installer if you ever need one again.",
            };
    }

    [GeneratedRegex("""^[ \t]*"(?:path|\d{1,4})"[ \t]+"((?:[^"\\\r\n]|\\.)+)"[ \t]*\r?$""", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex SteamLibraryPath();

    /// <summary>The library folders listed in Steam's libraryfolders.vdf: "path" lines, or in files
    /// of older clients the numbered lines themselves. (The "apps" list also has numbered lines, of
    /// sizes; they are not paths and <see cref="AcceptEnvRoot"/> refuses them.)</summary>
    internal static IReadOnlyList<string> ParseSteamLibraries(string vdf) =>
        SteamLibraryPath().Matches(vdf)
            .Select(m => m.Groups[1].Value.Replace(@"\\", @"\"))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>
    /// The per-game folders (named by app id) in the shader cache of every other Steam library. The
    /// list is a file any program of the user can rewrite, so each library passes the same checks as
    /// a cache folder from an environment variable, and even then only numbered folders under
    /// steamapps\shadercache are taken, never the library or the shader cache as a whole.
    /// </summary>
    internal static string[] SteamLibraryShaderFolders(string steamPath, CleanupEnvironment env)
    {
        string text;
        try
        {
            var list = new FileInfo(Join(steamPath, @"steamapps\libraryfolders.vdf"));
            if (!list.Exists || list.Length > 1024 * 1024) return [];
            text = File.ReadAllText(list.FullName);
        }
        catch (Exception) { return []; }

        return ParseSteamLibraries(text)
            .Select(p => AcceptEnvRoot(p, env)).OfType<string>()
            .Where(p => !SamePathText(p, steamPath))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(p => Join(p, @"steamapps\shadercache"))
            .SelectMany(dir => SubfolderNames(dir)
                .Where(n => n.Length <= 10 && n.All(char.IsAsciiDigit))
                .OrderBy(n => n, StringComparer.Ordinal)
                .Select(n => Path.Combine(dir, n)))
            .ToArray();
    }

    /// <summary>"Default", "Profile N" and the "WV2Profile_*" folders a WebView2 host (new Teams)
    /// creates, each with its Cache, Code Cache and GPUCache.</summary>
    internal static string[] WebViewCachePaths(string webViewDir, IEnumerable<string> subfolders) =>
        subfolders
            .Where(n => n.Equals("Default", StringComparison.OrdinalIgnoreCase) || IsChromiumProfileFolder(n)
                || (n.StartsWith("WV2Profile_", StringComparison.OrdinalIgnoreCase) && n.Length > 11 && n.IndexOfAny(['\\', '/', '.']) < 0))
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .SelectMany(n => new[] { "Cache", "Code Cache", "GPUCache" }.Select(c => Path.Combine(webViewDir, n, c)))
            .ToArray();

    /// <summary>Names AMD's installers give the folders they unpack into under C:\AMD. Any user may
    /// create folders at the root of C:, so these stay specific: a bare "Radeon" or "Packages"
    /// would also take a folder of the user's own that happens to start that way.</summary>
    private static readonly string[] AmdInstallerPrefixes =
        ["AMD-Software-Installer", "AMD_Software", "AMD-Software", "Chipset_Software", "Chipset_Driver", "Radeon-Software", "Non-WHQL", "WU-CCC2"];

    internal static string[] AmdInstallerFolders(string amdDir, IEnumerable<string> subfolders) =>
        subfolders
            .Where(n => n.IndexOfAny(['\\', '/']) < 0 && n is not "." and not ".."
                && AmdInstallerPrefixes.Any(p => n.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .Select(n => Path.Combine(amdDir, n))
            .ToArray();

    // ---------------------------------------------------------------- developer caches

    /// <summary>
    /// A cache folder named by an environment variable (npm_config_cache, PIP_CACHE_DIR, GOCACHE,
    /// ...), or null when it must not be used. The variables come from HKCU\Environment, which any
    /// program of the user can rewrite, and the cleanup runs elevated, so: a full path, not a
    /// drive root, not the Windows folder or anything under it, not the profile or an AppData
    /// folder itself, and on the system drive only inside the user's profile. Even then only
    /// named sub-folders of it are cleaned, never the folder as a whole.
    /// </summary>
    internal static string? AcceptEnvRoot(string? value, CleanupEnvironment env)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        try
        {
            string v = Environment.ExpandEnvironmentVariables(value.Trim().Trim('"'));
            // Only an ordinary drive path (or, in the tests, a rooted Unix path). A device or
            // UNC form names the same folders under a different root text: \\?\C:\Windows\...,
            // \\localhost\C$\Windows\... or \\?\GLOBALROOT\Device\HarddiskVolume3\... would pass
            // every text check below (not "the system drive", not "inside C:\Windows") and still
            // point the elevated cleanup into Windows.
            if (v.StartsWith(@"\\", StringComparison.Ordinal) || v.StartsWith("//", StringComparison.Ordinal)) return null;
            if (!Path.IsPathFullyQualified(v)) return null;
            string full = SafeFolder.Normalize(v);
            if (OperatingSystem.IsWindows() && !IsDriveLetterPath(full)) return null;
            string? root = Path.GetPathRoot(full);
            if (root is null || full.Length <= Path.TrimEndingDirectorySeparator(root).Length + 1) return null;
            if (SamePathText(full, env.Windows) || IsInsideFolder(full, env.Windows)) return null;
            // Programs, other profiles and the system's own folders on any drive (a second drive
            // may hold a Program Files, a moved WindowsApps or another user's profile).
            string top = full[root.Length..].Split(['\\', '/'], 2)[0];
            if (ProtectedTopFolders.Contains(top, StringComparer.OrdinalIgnoreCase)
                && !(env.Profile is not null && IsInsideFolder(full, env.Profile))) return null;
            foreach (var own in new[] { env.Profile, env.Local, env.Roaming, env.LocalLow, env.ProgramData })
                if (own is not null && SamePathText(full, own)) return null;
            if (string.Equals(root, env.SystemDrive, StringComparison.OrdinalIgnoreCase))
            {
                if (env.Profile is null || !IsInsideFolder(full, env.Profile)) return null;
            }
            return full;
        }
        catch (Exception) { return null; }
    }

    /// <summary>Folders at the root of any drive that an environment variable may not point into
    /// (unless it is inside the user's own profile).</summary>
    private static readonly string[] ProtectedTopFolders =
        ["Windows", "Program Files", "Program Files (x86)", "ProgramData", "WindowsApps", "WpSystem", "Users",
         "System Volume Information", "$Recycle.Bin", "Recovery", "Boot", "Documents and Settings"];

    /// <summary>"X:\..." exactly: a drive letter, a colon and a backslash.</summary>
    internal static bool IsDriveLetterPath(string path) =>
        path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\';

    /// <summary>True when <paramref name="path"/> lies strictly inside <paramref name="folder"/>
    /// (both full paths), with this system's separator.</summary>
    internal static bool IsInsideFolder(string path, string folder)
    {
        string f = Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar;
        return path.Length > f.Length && path.StartsWith(f, StringComparison.OrdinalIgnoreCase);
    }

    private static bool SamePathText(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>The variable's folder when it is set and acceptable, else the default.</summary>
    private static string? EnvOr(CleanupEnvironment env, string? fallback, params string[] variables)
    {
        foreach (var name in variables)
        {
            string? raw = env.Env(name);
            if (string.IsNullOrWhiteSpace(raw)) continue;
            // A set but refused variable means the tool does not use the default either.
            return AcceptEnvRoot(raw, env);
        }
        return fallback;
    }

    internal static IEnumerable<CleanupTarget> DeveloperTargets(CleanupEnvironment env)
    {
        string? local = env.Local, profile = env.Profile;
        const string again = " The tool downloads what it needs again on the next build or install.";

        // npm: the content cache and npx's package cache. Not the global packages (in Roaming\npm).
        string? npm = EnvOr(env, local is null ? null : Join(local, "npm-cache"), "npm_config_cache", "NPM_CONFIG_CACHE");
        var npmPaths = IfPresent(npm, "_cacache", "").Concat(IfPresent(npm, "_npx", "")).Concat(IfPresent(npm, "_logs", "")).ToArray();
        if (npmPaths.Length > 0)
            yield return new CleanupTarget
            {
                Id = "npm-cache", Name = "npm cache", Paths = npmPaths,
                Description = "Packages npm keeps after downloading them (_cacache), npx's cache and npm's logs. Your projects' node_modules are not touched." + again,
            };

        // Yarn 1 (Cache\v6 and friends) and Yarn 2+'s global cache.
        string? yarn = EnvOr(env, local is null ? null : Join(local, @"Yarn\Cache"), "YARN_CACHE_FOLDER");
        var yarnPaths = new List<string>();
        if (yarn is not null)
            yarnPaths.AddRange(SubfolderNames(yarn).Where(IsYarnVersionFolder).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).Select(n => Path.Combine(yarn, n)));
        yarnPaths.AddRange(IfPresent(local, @"Yarn\Berry\cache", ""));
        if (yarnPaths.Count > 0)
            yield return new CleanupTarget
            {
                Id = "yarn-cache", Name = "Yarn cache", Paths = yarnPaths,
                Description = "Package archives Yarn keeps after downloading them. Projects using Plug'n'Play with a global cache need an install again." + again,
            };

        // pip: the HTTP and wheel caches.
        string? pip = EnvOr(env, local is null ? null : Join(local, @"pip\Cache"), "PIP_CACHE_DIR");
        var pipPaths = IfPresent(pip, "http", "").Concat(IfPresent(pip, "http-v2", "")).Concat(IfPresent(pip, "wheels", "")).ToArray();
        if (pipPaths.Length > 0)
            yield return new CleanupTarget
            {
                Id = "pip-cache", Name = "pip cache", Paths = pipPaths,
                Description = "Downloads and built wheels pip keeps. Installed Python packages and virtual environments stay." + again,
            };

        // NuGet: the HTTP cache and the plug-ins cache, not the global packages folder (which
        // every restored project builds against). Only their .dat cache files.
        var nuget = new List<string>();
        string? http = EnvOr(env, local is null ? null : Join(local, @"NuGet\v3-cache"), "NUGET_HTTP_CACHE_PATH");
        string? plugins = EnvOr(env, local is null ? null : Join(local, @"NuGet\plugins-cache"), "NUGET_PLUGINS_CACHE_PATH");
        if (http is not null && Directory.Exists(http)) nuget.Add(http);
        if (plugins is not null && Directory.Exists(plugins)) nuget.Add(plugins);
        if (nuget.Count > 0)
            yield return new CleanupTarget
            {
                Id = "nuget-cache", Name = "NuGet HTTP cache", Paths = nuget, FilePattern = "*.dat",
                Description = "NuGet's cached feed responses (http-cache and plugins-cache). The global packages folder your projects build against is not touched." + again,
            };

        // Gradle: caches only (not the wrapper distributions or daemon logs).
        string? gradle = EnvOr(env, profile is null ? null : Path.Combine(profile, ".gradle"), "GRADLE_USER_HOME");
        var gradlePaths = IfPresent(gradle, "caches", "");
        if (gradlePaths.Length > 0)
            yield return new CleanupTarget
            {
                Id = "gradle-cache", Name = "Gradle caches", Paths = gradlePaths,
                Description = "Dependencies and build outputs Gradle cached. Stop running Gradle daemons first (gradle --stop)." + again,
            };

        // Cargo: the downloaded crate archives and their unpacked sources. Not bin (installed
        // tools) or git checkouts.
        string? cargo = EnvOr(env, profile is null ? null : Path.Combine(profile, ".cargo"), "CARGO_HOME");
        var cargoPaths = IfPresent(cargo, @"registry\cache", "").Concat(IfPresent(cargo, @"registry\src", "")).ToArray();
        if (cargoPaths.Length > 0)
            yield return new CleanupTarget
            {
                Id = "cargo-cache", Name = "Cargo registry cache", Paths = cargoPaths,
                Description = "Crate downloads and their unpacked sources. Tools installed with cargo install stay." + again,
            };

        // Go build cache: recognised by the trim.txt Go keeps in it, and only its 256 "00".."ff"
        // entry folders are cleaned. GOCACHE can name any folder (one trim.txt away from being
        // taken as a cache), so the folder as a whole is never emptied.
        string? go = EnvOr(env, local is null ? null : Join(local, "go-build"), "GOCACHE");
        string[] goPaths = go is not null && File.Exists(Path.Combine(go, "trim.txt"))
            ? SubfolderNames(go).Where(IsGoCacheEntryFolder).OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .Select(n => Path.Combine(go, n)).ToArray()
            : [];
        if (goPaths.Length > 0)
            yield return new CleanupTarget
            {
                Id = "go-cache", Name = "Go build cache", Paths = goPaths,
                Description = "Compiled packages the go command keeps between builds. The next build is slower. (The module cache is left alone; use go clean -modcache for that.)",
            };

        // pnpm's store is content-addressed and hard-linked into every project's node_modules:
        // deleting it frees little and breaks the next install's links. pnpm itself knows which
        // packages no project uses, so this only reports the size and gives the command.
        string? pnpm = local is null ? null : Join(local, @"pnpm\store");
        if (pnpm is not null && Directory.Exists(pnpm))
            yield return new CleanupTarget
            {
                Id = "pnpm-store", Name = "pnpm store", Paths = [pnpm], ReportOnly = true,
                Action = new CleanupAction("Copy command", CleanupActionKind.CopyCommand, "pnpm store prune"),
                Description = "pnpm's shared package store. Its files are hard-linked into your projects, so the size counts space they share. PowerX does not delete it: run \"pnpm store prune\" to remove only packages no project uses.",
            };
    }

    /// <summary>"00" to "ff": the folders the Go build cache keeps its entries in.</summary>
    internal static bool IsGoCacheEntryFolder(string name) =>
        name.Length == 2 && char.IsAsciiHexDigit(name[0]) && char.IsAsciiHexDigit(name[1]);

    internal static bool IsYarnVersionFolder(string name) =>
        name.Length >= 2 && (name[0] is 'v' or 'V') && name[1..].All(char.IsAsciiDigit);

    // ---------------------------------------------------------------- Windows leftovers

    internal static IEnumerable<CleanupTarget> WindowsLeftoverTargets(CleanupEnvironment env)
    {
        // Feature-update and media-creation staging folders at the root of the system drive.
        // Windows deletes them itself some days after an upgrade; while one is downloading or
        // waiting for a restart they are in use, so this is not part of Recommended.
        var upgrade = new[] { "$Windows.~BT", "$Windows.~WS", "$GetCurrent", "$WINDOWS.~Q", "$SysReset" }
            .Select(n => Path.Combine(env.SystemDrive, n))
            .Where(Directory.Exists).ToArray();
        if (upgrade.Length > 0)
            yield return new CleanupTarget
            {
                Id = "upgrade-leftovers", Name = "Windows upgrade leftovers", Paths = upgrade, NeedsAdmin = true,
                Description = "Staging folders a feature update, the Media Creation Tool or a reset left at the root of C: ($Windows.~BT, $Windows.~WS, $GetCurrent, $SysReset). Do not clean while an update is downloading or waiting for a restart; it would start over. If you upgraded recently, cleaning also ends the option to go back to the previous Windows.",
            };

        // "Reset Windows Update components" on the Repair page moves the update caches aside
        // under a new name on every run and nothing ever removed them, so each reset left up to
        // several GB behind for good.
        var aside = new[] { env.Windows, Path.Combine(env.Windows, "System32") }
            .SelectMany(dir => SubfolderNames(dir).Where(IsUpdateCacheAside)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase).Select(n => Path.Combine(dir, n)))
            .Where(HasEntries).ToArray();
        if (aside.Length > 0)
            yield return new CleanupTarget
            {
                Id = "wu-reset-backups", Name = "Old Windows Update caches", Paths = aside, NeedsAdmin = true,
                Description = "Copies of the Windows Update folders that a Windows Update reset set aside (SoftwareDistribution.old and catroot2.old). Windows has built new ones and does not use these. Clean them once updates install normally again.",
            };
    }

    /// <summary>A Windows Update cache folder that a reset renamed: "SoftwareDistribution.old" or
    /// "catroot2.old" (what most guides use), or PowerX's own name with the date and time
    /// (<see cref="CommandRunner.AsideName"/>). Never the live folders.</summary>
    internal static bool IsUpdateCacheAside(string name) => UpdateCacheAside().IsMatch(name);

    [GeneratedRegex(@"\A(?:SoftwareDistribution|catroot2)\.old(?:-[0-9]{8}-[0-9]{6}(?:-[0-9]{1,3})?)?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UpdateCacheAside();

    /// <summary>The folder has something in it: the cleanup leaves an emptied root in place, and an
    /// empty one is not worth a row.</summary>
    private static bool HasEntries(string dir)
    {
        try { return Directory.EnumerateFileSystemEntries(dir).Any(); }
        catch (Exception) { return false; }
    }

    // ---------------------------------------------------------------- report only

    internal static IEnumerable<CleanupTarget> ReviewTargets(CleanupEnvironment env)
    {
        string sys32 = Path.Combine(env.Windows, "System32");

        // Windows.old: the previous installation, kept for ten days so the upgrade can be rolled
        // back. Its files belong to TrustedInstaller; Disk Cleanup's "Previous Windows
        // installation(s)" handler removes it properly, so PowerX sizes it and opens that.
        string old = Path.Combine(env.SystemDrive, "Windows.old");
        if (Directory.Exists(old))
            yield return new CleanupTarget
            {
                Id = "windows-old", Name = "Previous Windows installation (Windows.old)", Paths = [old], ReportOnly = true, NeedsAdmin = true,
                Action = new CleanupAction("Open Disk Cleanup", CleanupActionKind.Tool, Path.Combine(sys32, "cleanmgr.exe"), "/d " + env.SystemDrive.TrimEnd('\\')),
                Description = "The Windows you upgraded from, kept so you can go back (Settings > System > Recovery) for about ten days. Removing it ends that option. Disk Cleanup removes it safely: tick \"Previous Windows installation(s)\".",
            };

        string hiber = Path.Combine(env.SystemDrive, "hiberfil.sys");
        if (File.Exists(hiber))
            yield return new CleanupTarget
            {
                Id = "hibernation", Name = "Hibernation file", Paths = [hiber], ReportOnly = true, NeedsAdmin = true,
                Action = new CleanupAction("Copy command", CleanupActionKind.CopyCommand, "powercfg /hibernate off"),
                Description = "hiberfil.sys holds memory while the PC hibernates, and powers Fast Startup. If you never hibernate, \"powercfg /hibernate off\" in an administrator terminal removes it (Fast Startup goes too); \"powercfg /hibernate on\" brings it back.",
            };

        var paging = new[] { "pagefile.sys", "swapfile.sys" }.Select(n => Path.Combine(env.SystemDrive, n)).Where(File.Exists).ToArray();
        if (paging.Length > 0)
            yield return new CleanupTarget
            {
                Id = "pagefile", Name = "Page file", Paths = paging, ReportOnly = true, NeedsAdmin = true,
                Action = new CleanupAction("Virtual memory settings", CleanupActionKind.Tool, Path.Combine(sys32, "SystemPropertiesPerformance.exe")),
                Description = "pagefile.sys and swapfile.sys extend memory and hold crash dumps. Windows sizes them itself; shrinking them can cause out-of-memory errors and lose crash dumps. Change it under Advanced > Virtual memory only if you know you need to.",
            };

        yield return new CleanupTarget
        {
            Id = "system-restore", Name = "System Restore points", Paths = [], ReportOnly = true, NeedsAdmin = true, IsShadowStorage = true,
            Action = new CleanupAction("System Protection", CleanupActionKind.Tool, Path.Combine(sys32, "SystemPropertiesProtection.exe")),
            Description = "Space the restore points use. They undo bad drivers and updates, so keep a few. System Protection > Configure sets the maximum or deletes all points.",
        };

        yield return new CleanupTarget
        {
            Id = "winsxs", Name = "Component store (WinSxS)", Paths = [], ReportOnly = true, NeedsAdmin = true,
            Action = new CleanupAction("Analyze", CleanupActionKind.ComponentStore, ""),
            Description = "Superseded Windows components. Most of WinSxS's apparent size is shared with Windows itself. Analyze it below and run the Microsoft-recommended cleanup there.",
        };

        if (env.Downloads is { } dl && Directory.Exists(dl))
            yield return new CleanupTarget
            {
                Id = "old-downloads", Name = "Old downloads", Paths = [dl], ReportOnly = true, MinAge = OldDownloadsAge,
                Action = new CleanupAction("Open folder", CleanupActionKind.Folder, dl),
                Description = "Files in Downloads not changed for 90 days or more: often installers and archives you no longer need. PowerX never deletes these; Preview lists the biggest, and you decide in Explorer.",
            };
    }
}
