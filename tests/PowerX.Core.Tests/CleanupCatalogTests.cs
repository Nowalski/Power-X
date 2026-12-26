using System.Diagnostics;
using FluentAssertions;
using PowerX.Core.Diagnostics;
using Xunit;
using Xunit.Abstractions;

namespace PowerX.Core.Tests;

/// <summary>
/// A cleanup file system for tests on any OS: refuses a root that is (or sits under) a symbolic
/// link, deletes only paths inside the root, and reports chosen file names as "in use". The
/// product uses the Windows implementation (handle-based, final-path checked); this one lets the
/// walk, the age filter, the counting and the scheduling be tested where that cannot run.
/// </summary>
internal sealed class PortableCleanupFs : ICleanupFileSystem
{
    public HashSet<string> Locked { get; } = new(StringComparer.OrdinalIgnoreCase);
    public int Deletes;

    public string? RefuseRoot(string root, out string? containmentRoot)
    {
        containmentRoot = null;
        bool isFile = File.Exists(root);
        if (!isFile && !Directory.Exists(root)) return null;
        string dir = isFile ? Path.GetDirectoryName(Path.GetFullPath(root))! : Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        for (var p = new DirectoryInfo(dir); p is not null; p = p.Parent)
            if (p.LinkTarget is not null)
                return p.FullName == dir ? SafeFolder.IsLink : SafeFolder.ParentIsLink;
        containmentRoot = dir + Path.DirectorySeparatorChar;
        return null;
    }

    public DeleteStatus Delete(string path, bool isDirectory, string containmentRoot, out long length)
    {
        length = 0;
        string full = Path.GetFullPath(path);
        if (!CleanupScanner.IsContained(full, containmentRoot)) return DeleteStatus.Failed;
        if (Locked.Contains(Path.GetFileName(full))) return DeleteStatus.InUse;
        try
        {
            if (isDirectory) { Directory.Delete(full); return DeleteStatus.Deleted; }
            length = new FileInfo(full).Length;
            File.Delete(full);
            Interlocked.Increment(ref Deletes);
            return DeleteStatus.Deleted;
        }
        catch (Exception) { length = 0; return DeleteStatus.Failed; }
    }
}

/// <summary>A fake user profile and system drive under a fresh temp folder.</summary>
internal sealed class FakeMachine : IDisposable
{
    public string Base { get; }
    public string Profile => Path.Combine(Base, "Users", "me");
    public string Local => Path.Combine(Profile, "AppData", "Local");
    public string Roaming => Path.Combine(Profile, "AppData", "Roaming");
    public string LocalLow => Path.Combine(Profile, "AppData", "LocalLow");
    public string Windows => Path.Combine(Base, "Windows");
    public string ProgramData => Path.Combine(Base, "ProgramData");
    public string Drive => Path.Combine(Base, "drive");
    public Dictionary<string, string> Vars { get; } = new(StringComparer.OrdinalIgnoreCase);

    public FakeMachine()
    {
        Base = Path.Combine(Path.GetTempPath(), "px-cleancat-" + Guid.NewGuid().ToString("N"));
        foreach (var d in new[] { Local, Roaming, LocalLow, Windows, ProgramData, Drive }) Directory.CreateDirectory(d);
    }

    /// <summary>Create a folder from a root and backslash-separated relative path; returns its full path.</summary>
    public string Dir(string root, string relative)
    {
        string p = Path.Combine([root, .. relative.Split('\\', StringSplitOptions.RemoveEmptyEntries)]);
        Directory.CreateDirectory(p);
        return p;
    }

    public static string P(string root, string relative) =>
        Path.Combine([root, .. relative.Split('\\', StringSplitOptions.RemoveEmptyEntries)]);

    public CleanupEnvironment Env(string? steam = null, string? downloads = null) => new()
    {
        Profile = Profile, Local = Local, Roaming = Roaming, LocalLow = LocalLow, Downloads = downloads,
        Windows = Windows, ProgramData = ProgramData,
        // Everything here lives on the same (Linux) root, so it counts as the system drive and
        // environment folders must be inside the profile. The leftovers are looked up under Drive.
        SystemDrive = Path.GetPathRoot(Base)!,
        SteamPath = steam,
        Env = name => Vars.TryGetValue(name, out var v) ? v : null,
    };

    /// <summary>Like <see cref="Env"/> but with the system-drive folders (C:\NVIDIA, Windows.old,
    /// hiberfil.sys) looked up under <see cref="Drive"/>.</summary>
    public CleanupEnvironment DriveEnv() => Env() with { SystemDrive = Drive + Path.DirectorySeparatorChar };

    public void Dispose()
    {
        try { Directory.Delete(Base, recursive: true); } catch (Exception) { }
    }
}

public sealed class CleanupCatalogTests : IDisposable
{
    private readonly FakeMachine _m = new();
    public void Dispose() => _m.Dispose();

    private CleanupTarget? Find(string id, CleanupEnvironment? env = null) =>
        CleanupScanner.BuildTargets(env ?? _m.Env()).SingleOrDefault(t => t.Id == id);

    [Fact]
    public void App_targets_are_absent_when_the_app_is_not_installed()
    {
        var ids = CleanupScanner.BuildTargets(_m.DriveEnv()).Select(t => t.Id).ToList();
        ids.Should().NotContain(["teams-cache", "discord-cache", "slack-cache", "spotify-cache", "zoom-cache", "vscode-cache",
            "steam-cache", "epic-cache", "gpu-installers", "npm-cache", "yarn-cache", "pip-cache", "nuget-cache", "gradle-cache",
            "cargo-cache", "go-cache", "pnpm-store", "upgrade-leftovers", "windows-old", "old-downloads"]);
        ids.Should().NotContain(["hibernation", "pagefile"]);
        ids.Should().Contain(["user-temp", "windows-temp", "recycle-bin", "system-restore", "winsxs"]);
    }

    [Fact]
    public void Teams_classic_and_new_take_only_cache_folders()
    {
        _m.Dir(_m.Roaming, @"Microsoft\Teams");
        string web = _m.Dir(_m.Local, @"Packages\MSTeams_8wekyb3d8bbwe\LocalCache\Microsoft\MSTeams\EBWebView");
        _m.Dir(web, "WV2Profile_tfw");
        _m.Dir(web, "Default");
        _m.Dir(web, "Crashpad");
        var t = Find("teams-cache")!;
        t.Should().NotBeNull();
        t.Paths.Should().Contain(FakeMachine.P(_m.Roaming, @"Microsoft\Teams\Cache"))
            .And.Contain(FakeMachine.P(_m.Roaming, @"Microsoft\Teams\Service Worker\CacheStorage"))
            .And.Contain(Path.Combine(web, "WV2Profile_tfw", "GPUCache"))
            .And.Contain(Path.Combine(web, "Default", "Code Cache"));
        t.Paths.Should().NotContain(p => p.Contains("Crashpad"));
        t.Paths.Should().OnlyContain(p => new[] { "Cache", "Code Cache", "GPUCache", "CacheStorage", "tmp" }.Contains(Path.GetFileName(p)));
        t.Group.Should().Be(CleanupGroup.Apps);
    }

    [Fact]
    public void Discord_slack_zoom_spotify_and_vscode_resolve_their_cache_folders()
    {
        _m.Dir(_m.Roaming, "discord");
        _m.Dir(_m.Roaming, "Slack");
        _m.Dir(_m.Roaming, "Zoom");
        _m.Dir(_m.Local, "Spotify");
        _m.Dir(_m.Roaming, "Code");
        var env = _m.Env();
        Find("discord-cache", env)!.Paths.Should().Equal(
            new[] { "Cache", "Code Cache", "GPUCache", Path.Combine("Service Worker", "CacheStorage") }
                .Select(r => Path.Combine(_m.Roaming, "discord", r)));
        Find("slack-cache", env)!.Paths.Should().HaveCount(4);
        Find("zoom-cache", env)!.Paths.Should().Contain(FakeMachine.P(_m.Roaming, @"Zoom\data\Cache"))
            .And.Contain(FakeMachine.P(_m.Roaming, @"Zoom\logs"))
            .And.NotContain(FakeMachine.P(_m.Roaming, @"Zoom\data"));
        Find("spotify-cache", env)!.Paths.Should().Equal(Path.Combine(_m.Local, "Spotify", "Data"), Path.Combine(_m.Local, "Spotify", "Storage"));
        var code = Find("vscode-cache", env)!;
        code.Paths.Select(Path.GetFileName).Should().Equal("Cache", "CachedData", "CachedExtensionVSIXs", "Code Cache", "GPUCache");
        code.Paths.Should().NotContain(p => p.Contains("workspaceStorage") || p.EndsWith("User"));
    }

    [Fact]
    public void Steam_epic_and_gpu_installer_leftovers()
    {
        string steam = _m.Dir(_m.Base, "Steam");
        string saved = _m.Dir(_m.Local, @"EpicGamesLauncher\Saved");
        _m.Dir(saved, "webcache_4430");
        _m.Dir(saved, "Logs");
        _m.Dir(_m.Drive, @"NVIDIA\DisplayDriver\560.94");
        string amd = _m.Dir(_m.Drive, "AMD");
        _m.Dir(amd, "AMD-Software-Installer");
        _m.Dir(amd, "MyStuff");

        Find("steam-cache", _m.Env(steam: steam))!.Paths.Should().Contain(FakeMachine.P(steam, @"appcache\httpcache"))
            .And.Contain(FakeMachine.P(steam, @"steamapps\shadercache")).And.Contain(Path.Combine(steam, "depotcache"))
            .And.NotContain(FakeMachine.P(steam, "steamapps"));
        Find("epic-cache")!.Paths.Should().Equal(Path.Combine(saved, "webcache_4430"));
        var gpu = Find("gpu-installers", _m.DriveEnv())!;
        gpu.Paths.Should().Equal(FakeMachine.P(_m.Drive, @"NVIDIA\DisplayDriver"), Path.Combine(amd, "AMD-Software-Installer"));
        gpu.NeedsAdmin.Should().BeTrue();
    }

    [Fact]
    public void Developer_caches_resolve_from_default_locations()
    {
        _m.Dir(_m.Local, @"npm-cache\_cacache");
        _m.Dir(_m.Local, @"Yarn\Cache\v6");
        _m.Dir(_m.Local, @"Yarn\Cache\other");
        _m.Dir(_m.Local, @"pip\Cache\http-v2");
        _m.Dir(_m.Local, @"pip\Cache\wheels");
        _m.Dir(_m.Local, @"NuGet\v3-cache");
        _m.Dir(_m.Local, @"NuGet\plugins-cache");
        _m.Dir(_m.Profile, @".gradle\caches");
        _m.Dir(_m.Profile, @".cargo\registry\cache");
        _m.Dir(_m.Profile, @".cargo\bin");
        string go = _m.Dir(_m.Local, "go-build");
        File.WriteAllText(Path.Combine(go, "trim.txt"), "1");
        _m.Dir(go, "0a");
        _m.Dir(go, "ff");
        _m.Dir(go, "notes");
        _m.Dir(_m.Local, @"pnpm\store\v10");

        var env = _m.Env();
        Find("npm-cache", env)!.Paths.Should().Equal(FakeMachine.P(_m.Local, @"npm-cache\_cacache"));
        Find("yarn-cache", env)!.Paths.Should().Equal(FakeMachine.P(_m.Local, @"Yarn\Cache\v6"));
        Find("pip-cache", env)!.Paths.Should().Equal(FakeMachine.P(_m.Local, @"pip\Cache\http-v2"), FakeMachine.P(_m.Local, @"pip\Cache\wheels"));
        var nuget = Find("nuget-cache", env)!;
        nuget.Paths.Should().HaveCount(2);
        nuget.FilePattern.Should().Be("*.dat");
        Find("gradle-cache", env)!.Paths.Should().Equal(FakeMachine.P(_m.Profile, @".gradle\caches"));
        Find("cargo-cache", env)!.Paths.Should().Equal(FakeMachine.P(_m.Profile, @".cargo\registry\cache"));
        Find("go-cache", env)!.Paths.Should().Equal(Path.Combine(go, "0a"), Path.Combine(go, "ff"));
        var pnpm = Find("pnpm-store", env)!;
        pnpm.ReportOnly.Should().BeTrue();
        pnpm.Action!.Target.Should().Be("pnpm store prune");

        var dev = CleanupScanner.BuildTargets(env).Where(t => t.Group == CleanupGroup.Developer).ToList();
        dev.Should().HaveCount(8);
        dev.Should().OnlyContain(t => !t.RecommendedDefault, "developer caches are never part of Recommended");
    }

    [Fact]
    public void Developer_caches_follow_their_environment_variables_inside_the_profile()
    {
        string npm = _m.Dir(_m.Profile, @"caches\npm");
        _m.Dir(npm, "_cacache");
        string gocache = _m.Dir(_m.Profile, @"caches\go");
        File.WriteAllText(Path.Combine(gocache, "trim.txt"), "1");
        _m.Dir(gocache, "3c");
        string gradle = _m.Dir(_m.Profile, @"gradlehome");
        _m.Dir(gradle, "caches");
        _m.Vars["npm_config_cache"] = npm;
        _m.Vars["GOCACHE"] = gocache;
        _m.Vars["GRADLE_USER_HOME"] = gradle;
        var env = _m.Env();
        Find("npm-cache", env)!.Paths.Should().Equal(Path.Combine(npm, "_cacache"));
        Find("go-cache", env)!.Paths.Should().Equal(Path.Combine(gocache, "3c"));
        Find("gradle-cache", env)!.Paths.Should().Equal(Path.Combine(gradle, "caches"));
    }

    [Fact]
    public void A_refused_environment_variable_disables_the_target_instead_of_falling_back()
    {
        _m.Dir(_m.Local, @"npm-cache\_cacache");
        string outside = _m.Dir(_m.Base, "elsewhere");
        _m.Dir(outside, "_cacache");
        _m.Vars["npm_config_cache"] = outside;   // on the system drive but outside the profile
        Find("npm-cache").Should().BeNull();
    }

    [Fact]
    public void Environment_roots_are_refused_outside_the_profile_on_the_system_drive_and_at_sensitive_places()
    {
        var env = _m.Env();
        CleanupScanner.AcceptEnvRoot(Path.Combine(_m.Profile, "x"), env).Should().Be(Path.Combine(_m.Profile, "x"));
        CleanupScanner.AcceptEnvRoot(Path.Combine(_m.Base, "x"), env).Should().BeNull("outside the profile on the system drive");
        CleanupScanner.AcceptEnvRoot(_m.Windows, env).Should().BeNull();
        CleanupScanner.AcceptEnvRoot(Path.Combine(_m.Windows, "System32"), env).Should().BeNull();
        CleanupScanner.AcceptEnvRoot(_m.Profile, env).Should().BeNull("the profile itself");
        CleanupScanner.AcceptEnvRoot(_m.Local, env).Should().BeNull("an AppData folder itself");
        CleanupScanner.AcceptEnvRoot(Path.GetPathRoot(_m.Base), env).Should().BeNull("a drive root");
        CleanupScanner.AcceptEnvRoot("relative\\path", env).Should().BeNull();
        CleanupScanner.AcceptEnvRoot("", env).Should().BeNull();
        CleanupScanner.AcceptEnvRoot(Path.Combine(_m.Profile, "..", "..", "x"), env).Should().BeNull("dots are resolved first");
    }

    [Fact]
    public void Environment_roots_in_device_or_UNC_form_are_refused()
    {
        var env = _m.Env();
        // Each names a folder under Windows without the text "C:\Windows" at its start.
        CleanupScanner.AcceptEnvRoot(@"\\?\C:\Windows\System32\spool\drivers\color", env).Should().BeNull();
        CleanupScanner.AcceptEnvRoot(@"\\.\C:\Windows\Temp", env).Should().BeNull();
        CleanupScanner.AcceptEnvRoot(@"\\localhost\C$\Windows\Temp", env).Should().BeNull();
        CleanupScanner.AcceptEnvRoot(@"\\?\GLOBALROOT\Device\HarddiskVolume3\Windows", env).Should().BeNull();
        CleanupScanner.AcceptEnvRoot("//server/share/cache", env).Should().BeNull();
    }

    [Fact]
    public void Environment_roots_are_refused_in_program_and_system_folders_on_any_drive()
    {
        var env = _m.Env() with { SystemDrive = "Q:" + Path.DirectorySeparatorChar };   // _m's drive is "another" drive
        string root = Path.GetPathRoot(_m.Base)!;
        // On Windows the test folder lives under C:\Users\...\Temp, which is itself refused (another user's profile).
        if (!OperatingSystem.IsWindows())
            CleanupScanner.AcceptEnvRoot(Path.Combine(_m.Base, "cache"), env).Should().NotBeNull("an ordinary folder on another drive");
        foreach (var top in new[] { "Program Files", "WindowsApps", "ProgramData", "Users", "System Volume Information" })
            CleanupScanner.AcceptEnvRoot(Path.Combine(root, top, "x"), env).Should().BeNull(top);
        CleanupScanner.AcceptEnvRoot(Path.Combine(_m.Profile, "x"), env).Should().NotBeNull("the own profile is fine");
    }

    [Fact]
    public void Go_cache_cleans_only_its_entry_folders_even_when_GOCACHE_names_a_folder_with_other_things()
    {
        string docs = _m.Dir(_m.Profile, "Documents");
        File.WriteAllText(Path.Combine(docs, "trim.txt"), "1");
        File.WriteAllText(Path.Combine(docs, "thesis.docx"), "x");
        _m.Dir(docs, "Projects");
        _m.Vars["GOCACHE"] = docs;
        Find("go-cache").Should().BeNull("no 00..ff entry folders, so nothing is a Go cache here");
        _m.Dir(docs, "7f");
        Find("go-cache")!.Paths.Should().Equal(Path.Combine(docs, "7f"));
        CleanupScanner.IsGoCacheEntryFolder("0g").Should().BeFalse();
        CleanupScanner.IsGoCacheEntryFolder("abc").Should().BeFalse();
    }

    [Fact]
    public void Windows_leftovers_and_report_only_items_are_found_on_the_system_drive()
    {
        _m.Dir(_m.Drive, "$Windows.~BT");
        _m.Dir(_m.Drive, "Windows.old");
        File.WriteAllText(Path.Combine(_m.Drive, "hiberfil.sys"), "h");
        File.WriteAllText(Path.Combine(_m.Drive, "pagefile.sys"), "p");
        string dl = _m.Dir(_m.Profile, "Downloads");
        var all = CleanupScanner.BuildTargets(_m.DriveEnv() with { Downloads = dl });

        var up = all.Single(t => t.Id == "upgrade-leftovers");
        up.Paths.Should().Equal(Path.Combine(_m.Drive, "$Windows.~BT"));
        up.Safety.Should().Be(CleanupSafety.CheckFirst);
        up.NeedsAdmin.Should().BeTrue();
        up.RecommendedDefault.Should().BeFalse();

        foreach (var id in new[] { "windows-old", "hibernation", "pagefile", "system-restore", "winsxs", "old-downloads" })
        {
            var t = all.Single(x => x.Id == id);
            t.ReportOnly.Should().BeTrue(id);
            t.Action.Should().NotBeNull(id);
            t.Group.Should().Be(CleanupGroup.Review, id);
            t.Safety.Should().Be(CleanupSafety.ReviewOnly, id);
        }
        all.Single(t => t.Id == "old-downloads").MinAge.Should().Be(TimeSpan.FromDays(90));
        all.Single(t => t.Id == "windows-old").Action!.Kind.Should().Be(CleanupActionKind.Tool);
    }

    [Fact]
    public void Delivery_optimization_also_takes_the_network_service_cache_folder_only()
    {
        var t = Find("delivery-opt")!;
        t.Paths.Should().Equal(
            FakeMachine.P(_m.Windows, @"SoftwareDistribution\DeliveryOptimization"),
            FakeMachine.P(_m.Windows, @"ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache"));
        t.Paths.Should().OnlyContain(p => CleanupScanner.IsInsideFolder(p, _m.Windows));
        t.NeedsAdmin.Should().BeTrue();
    }

    [Fact]
    public void Shader_caches_include_the_LocalLow_driver_folders()
    {
        var t = Find("dx-shader")!;
        t.Paths.Should().Contain(FakeMachine.P(_m.LocalLow, @"NVIDIA\PerDriverVersion\DXCache"))
            .And.Contain(FakeMachine.P(_m.Local, @"AMD\VkCache"));
    }

    [Fact]
    public void Every_built_path_stays_inside_a_known_base_folder()
    {
        // Install everything, then check that no target reaches outside the fake machine's
        // profile, Windows, ProgramData, Steam or drive folders, and none is such a base itself.
        _m.Dir(_m.Roaming, @"Microsoft\Teams"); _m.Dir(_m.Roaming, "discord"); _m.Dir(_m.Roaming, "Slack");
        _m.Dir(_m.Roaming, "Zoom"); _m.Dir(_m.Local, "Spotify"); _m.Dir(_m.Roaming, "Code");
        _m.Dir(_m.Local, @"npm-cache\_cacache"); _m.Dir(_m.Local, @"pip\Cache\wheels"); _m.Dir(_m.Profile, @".gradle\caches");
        _m.Dir(_m.Drive, "$GetCurrent"); _m.Dir(_m.Drive, @"NVIDIA\DisplayDriver");
        string steam = _m.Dir(_m.Base, "Steam");
        var env = _m.DriveEnv() with { SteamPath = steam };
        string[] bases = [_m.Profile, _m.Windows, _m.ProgramData, _m.Drive, steam];
        foreach (var t in CleanupScanner.BuildTargets(env))
            foreach (var p in t.Paths)
            {
                bases.Should().Contain(b => CleanupScanner.IsInsideFolder(p, b), $"{t.Id} path {p}");
                bases.Should().NotContain(b => string.Equals(Path.TrimEndingDirectorySeparator(p), b, StringComparison.OrdinalIgnoreCase));
            }
    }

    [Fact]
    public void Every_target_has_a_group_safety_and_plain_description()
    {
        foreach (var t in CleanupScanner.BuildTargets(_m.Env()))
        {
            CleanupInsights.GroupName(t.Group).Should().NotBeNullOrWhiteSpace();
            CleanupInsights.SafetyLabel(t.Safety).Should().NotBeNullOrWhiteSpace();
            t.Description.Length.Should().BeGreaterThan(30, t.Id);
            (t.ReportOnly == (t.Safety == CleanupSafety.ReviewOnly)).Should().BeTrue(t.Id);
        }
    }

    [Theory]
    [InlineData("windows", CleanupGroup.WindowsCaches)]
    [InlineData("Developer", CleanupGroup.Developer)]
    [InlineData("dev", CleanupGroup.Developer)]
    [InlineData("diagnostics", CleanupGroup.DiagnosticData)]
    [InlineData("review", CleanupGroup.Review)]
    public void Group_keys_parse(string key, CleanupGroup g) => CleanupInsights.ParseGroup(key).Should().Be(g);

    [Fact]
    public void Selection_by_id_and_recommended_refuses_report_only_and_reports_unknown_ids()
    {
        _m.Dir(_m.Local, @"npm-cache\_cacache");
        _m.Dir(_m.Local, @"pnpm\store");
        var all = CleanupScanner.BuildTargets(_m.Env());
        var (picked, unknown, reportOnly) = CleanupInsights.Select(all, "recommended, NPM-CACHE ,pnpm-store,nope,user-temp");
        picked.Select(t => t.Id).Should().Contain(["user-temp", "windows-temp", "wu-cache", "npm-cache"]).And.OnlyHaveUniqueItems();
        picked.Should().OnlyContain(t => !t.ReportOnly);
        unknown.Should().Equal("nope");
        reportOnly.Should().Equal("pnpm-store");
        CleanupInsights.Select(all, "recommended").Picked.Should().OnlyContain(t => t.RecommendedDefault && t.Group != CleanupGroup.Developer);
    }

    [Fact]
    public void Unknown_group_key_is_null() => CleanupInsights.ParseGroup("bogus").Should().BeNull();

    [Fact]
    public void Name_filters_for_webview_amd_and_yarn()
    {
        CleanupScanner.WebViewCachePaths("W", ["WV2Profile_tfw", "WV2Profile_", "Default", "Crashpad", "Profile 2", "WV2Profile_..x"])
            .Select(p => Path.GetFileName(Path.GetDirectoryName(p))).Distinct()
            .Should().Equal("Default", "Profile 2", "WV2Profile_tfw");
        CleanupScanner.AmdInstallerFolders("A", ["Chipset_Software", "Games", "..", "Radeon-Software-Adrenalin", "Radeon photos", "Packages"])
            .Select(Path.GetFileName).Should().Equal("Chipset_Software", "Radeon-Software-Adrenalin");
        CleanupScanner.IsYarnVersionFolder("v6").Should().BeTrue();
        CleanupScanner.IsYarnVersionFolder("v").Should().BeFalse();
        CleanupScanner.IsYarnVersionFolder("vx").Should().BeFalse();
    }
}

public sealed class CleanupEngineTests : IDisposable
{
    private readonly string _root;
    private readonly ITestOutputHelper _out;

    public CleanupEngineTests(ITestOutputHelper output)
    {
        _out = output;
        _root = Path.Combine(Path.GetTempPath(), "px-cleaneng-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (Exception) { }
    }

    private string File1(string relative, int bytes, TimeSpan? age = null)
    {
        string p = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllBytes(p, new byte[bytes]);
        if (age is { } a)
        {
            File.SetLastWriteTimeUtc(p, DateTime.UtcNow - a);
            // The age filter uses the newer of created and modified; Windows records a real creation time.
            if (OperatingSystem.IsWindows()) File.SetCreationTimeUtc(p, DateTime.UtcNow - a);
        }
        return p;
    }

    private static CleanupTarget T(string id, params string[] paths) => new() { Id = id, Name = id, Description = id, Paths = paths };

    [Fact]
    public void Young_files_are_kept_and_counted_by_measure_and_clean_alike()
    {
        File1(@"temp/old.tmp", 100, TimeSpan.FromDays(3));
        File1(@"temp/sub/old2.tmp", 50, TimeSpan.FromDays(2));
        File1(@"temp/fresh.tmp", 1000);
        var t = T("user-temp", Path.Combine(_root, "temp")) with { MinAge = TimeSpan.FromHours(24) };
        var fs = new PortableCleanupFs();

        CleanupScanner.Measure(t, fs, CancellationToken.None);
        t.SizeBytes.Should().Be(150);
        t.FileCount.Should().Be(2);
        t.RecentKept.Should().Be(1);
        t.Detail.Should().Contain("1 file newer than 24 hours");

        var r = CleanupScanner.Clean(t, fs, null, CancellationToken.None);
        r.Freed.Should().Be(150);
        r.Deleted.Should().Be(2);
        r.KeptRecent.Should().Be(1);
        r.Failed.Should().Be(0);
        File.Exists(Path.Combine(_root, "temp", "fresh.tmp")).Should().BeTrue();
        Directory.Exists(Path.Combine(_root, "temp", "sub")).Should().BeFalse("the emptied folder is pruned");
    }

    [Fact]
    public void Files_in_use_are_skipped_counted_and_reported()
    {
        File1(@"c/a.bin", 10);
        File1(@"c/locked.bin", 20);
        File1(@"c/locked2.bin", 30);
        var fs = new PortableCleanupFs();
        fs.Locked.Add("locked.bin");
        fs.Locked.Add("locked2.bin");
        var t = T("x", Path.Combine(_root, "c"));
        CleanupScanner.Measure(t, fs, CancellationToken.None);
        var r = CleanupScanner.Clean(t, fs, null, CancellationToken.None);
        r.Deleted.Should().Be(1);
        r.Failed.Should().Be(2);
        r.InUse.Should().Be(2);

        var (freed, deleted, failed) = r;   // the old tuple shape still deconstructs
        (freed, deleted, failed).Should().Be((10L, 1, 2));

        var run = new CleanupRun
        {
            When = DateTimeOffset.Now,
            Items = [new CleanupRunItem { Id = "x", Name = "x", EstimatedBytes = t.SizeBytes, FreedBytes = r.Freed, Deleted = r.Deleted, Failed = r.Failed, InUse = r.InUse, KeptRecent = 3 }],
        };
        run.Summary().Should().Contain("2 files in use were skipped").And.Contain("3 recent temp files kept").And.NotContain("protected");

        r.Problems.Should().HaveCount(2);
        r.Problems.Should().OnlyContain(p => p.Kind == CleanupProblemKind.InUse && p.Reason.Contains("In use"));
        r.Problems.Select(p => Path.GetFileName(p.Path)).Should().BeEquivalentTo(["locked.bin", "locked2.bin"]);
        CleanupRunItem.From(t, 60, r).Problems.Should().HaveCount(2);
    }

    [Fact]
    public void Undeletable_files_are_listed_up_to_the_cap_and_counted_in_full()
    {
        var fs = new PortableCleanupFs();
        int n = CleanupScanner.MaxProblemsPerTarget + 5;
        for (int i = 0; i < n; i++)
        {
            File1($"cap/f{i}.bin", 1);
            fs.Locked.Add($"f{i}.bin");
        }
        var t = T("x", Path.Combine(_root, "cap"));
        var r = CleanupScanner.Clean(t, fs, null, CancellationToken.None);
        r.Failed.Should().Be(n);
        r.Problems.Should().HaveCount(CleanupScanner.MaxProblemsPerTarget);

        var ok = CleanupScanner.Clean(T("y", Path.Combine(_root, "nothing-here")), fs, null, CancellationToken.None);
        CleanupRunItem.From(T("y"), 0, ok).Problems.Should().BeNull("a clean run stores no empty list");
    }

    [Fact]
    public void History_keeps_problems_and_free_space_and_totals_add_up()
    {
        string path = Path.Combine(_root, "history.jsonl");
        var older = new CleanupRun
        {
            When = DateTimeOffset.Now.AddDays(-3),
            Items = [new CleanupRunItem { Id = "a", Name = "A", EstimatedBytes = 100, FreedBytes = 90 }],
        };
        var newer = new CleanupRun
        {
            When = DateTimeOffset.Now, FreeBefore = 1_000, FreeAfter = 1_400,
            Items =
            [
                new CleanupRunItem
                {
                    Id = "b", Name = "B", EstimatedBytes = 500, FreedBytes = 400, Failed = 1, InUse = 1,
                    Problems = [new CleanupProblem(@"C:\x\locked.db", CleanupProblemKind.InUse)],
                },
            ],
        };
        CleanupInsights.Record(older, path);
        CleanupInsights.Record(newer, path);

        var runs = CleanupInsights.History(path);
        runs.Should().HaveCount(2);
        runs[0].FreeBefore.Should().Be(1_000);
        runs[0].FreeAfter.Should().Be(1_400);
        runs[0].Items[0].Problems.Should().ContainSingle().Which.Should().Be(new CleanupProblem(@"C:\x\locked.db", CleanupProblemKind.InUse));
        runs[1].Items[0].Problems.Should().BeNull();
        runs[1].FreeBefore.Should().BeNull();

        var totals = CleanupInsights.Totals(runs);
        totals.Runs.Should().Be(2);
        totals.FreedBytes.Should().Be(490);
        totals.Since.Should().Be(older.When);
        CleanupInsights.Totals([]).Should().Be(new CleanupHistoryTotals(0, 0, null));
    }

    [Fact]
    public void Old_history_lines_without_the_new_fields_still_read()
    {
        string path = Path.Combine(_root, "old.jsonl");
        File.WriteAllText(path, "{\"When\":\"2026-11-01T10:00:00+01:00\",\"Cancelled\":false,\"Items\":[{\"Id\":\"user-temp\",\"Name\":\"Temp\",\"EstimatedBytes\":10,\"FreedBytes\":8}]}\n");
        var run = CleanupInsights.History(path).Should().ContainSingle().Subject;
        run.FreedBytes.Should().Be(8);
        run.FreeBefore.Should().BeNull();
        run.Items[0].Problems.Should().BeNull();
    }

    [Theory]
    [InlineData(@"C:\Users\me\AppData\Local\Temp", @"C:\", true)]
    [InlineData(@"c:\Windows\Temp", @"C:\", true)]
    [InlineData(@"C:", @"C:\", true)]
    [InlineData(@"D:\SteamLibrary\steamapps\shadercache", @"C:\", false)]
    [InlineData(@"CC:\x", @"C:\", false)]
    [InlineData(@"C:\x", "", false)]
    [InlineData("/home/me/.cache", "/", true)]
    public void Paths_are_placed_on_a_drive_by_their_text(string path, string root, bool expected) =>
        CleanupInsights.IsOnDrive(path, root).Should().Be(expected);

    [Fact]
    public void Bytes_on_the_system_drive_leave_out_other_drives_and_report_only_items()
    {
        var c = T("c", @"C:\Temp") with { SizeBytes = 100 };
        var d = T("d", @"D:\Steam\steamapps\shadercache") with { SizeBytes = 1_000 };
        var mixed = T("m", @"C:\a", @"D:\b") with { SizeBytes = 10 };
        var bin = new CleanupTarget { Id = "recycle-bin", Name = "Bin", Description = "", Paths = [], IsRecycleBin = true, SizeBytes = 7 };
        var report = T("windows-old", @"C:\Windows.old") with { ReportOnly = true, SizeBytes = 50_000 };
        CleanupInsights.BytesOnDrive([c, d, mixed, bin, report], @"C:\").Should().Be(107);
        CleanupInsights.BytesOnDrive([c, d, mixed, bin, report], @"D:\").Should().Be(1_007);
    }

    [Fact]
    public void Stopping_while_measuring_the_recycle_bin_prevents_emptying_it()
    {
        using var cts = new CancellationTokenSource();
        bool emptied = false;
        var result = CleanupScanner.CleanRecycleBin((100, 2),
            query: () => { cts.Cancel(); return (100, 2); },
            empty: () => { emptied = true; return 0; }, ct: cts.Token);
        emptied.Should().BeFalse();
        result.Should().Be(new CleanupOutcome(0, 0, 0));
    }

    [Fact]
    public void Report_only_targets_are_never_deleted()
    {
        string f = File1(@"dl/old.zip", 10, TimeSpan.FromDays(200));
        var t = T("old-downloads", Path.Combine(_root, "dl")) with { ReportOnly = true, MinAge = TimeSpan.FromDays(90) };
        var fs = new PortableCleanupFs();
        CleanupScanner.Measure(t, fs, CancellationToken.None);
        t.SizeBytes.Should().Be(10);
        CleanupScanner.Clean(t, fs, null, CancellationToken.None).Should().Be(new CleanupOutcome(0, 0, 0));
        File.Exists(f).Should().BeTrue();
        fs.Deletes.Should().Be(0);
    }

    [Fact]
    public void Old_downloads_preview_lists_only_old_files()
    {
        File1(@"dl2/old.iso", 500, TimeSpan.FromDays(120));
        File1(@"dl2/new.iso", 900);
        var t = T("old-downloads", Path.Combine(_root, "dl2")) with { ReportOnly = true, MinAge = TimeSpan.FromDays(90) };
        // Preview uses the real root check, which needs Windows.
        if (!OperatingSystem.IsWindows()) return;
        CleanupInsights.Preview(t).Select(p => Path.GetFileName(p.Path)).Should().Equal("old.iso");
    }

    [Fact]
    public void A_symlinked_folder_inside_a_root_is_not_followed()
    {
        string victim = File1(@"outside/victim.txt", 7);
        File1(@"cache/own.bin", 5);
        string link = Path.Combine(_root, "cache", "escape");
        try { Directory.CreateSymbolicLink(link, Path.Combine(_root, "outside")); }
        catch (Exception) { return; }   // no symlink rights on this machine
        var fs = new PortableCleanupFs();
        var t = T("x", Path.Combine(_root, "cache"));
        CleanupScanner.Measure(t, fs, CancellationToken.None);
        t.SizeBytes.Should().Be(5, "the link's target is not counted");
        var r = CleanupScanner.Clean(t, fs, null, CancellationToken.None);
        r.Deleted.Should().Be(1);
        File.Exists(victim).Should().BeTrue();
    }

    [Fact]
    public void A_symlinked_file_is_not_followed_either()
    {
        string victim = File1(@"outside2/victim.txt", 7);
        Directory.CreateDirectory(Path.Combine(_root, "cache2"));
        string link = Path.Combine(_root, "cache2", "victim-link.txt");
        try { File.CreateSymbolicLink(link, victim); }
        catch (Exception) { return; }
        var fs = new PortableCleanupFs();
        var t = T("x", Path.Combine(_root, "cache2"));
        CleanupScanner.Measure(t, fs, CancellationToken.None);
        t.FileCount.Should().Be(0);
        CleanupScanner.Clean(t, fs, null, CancellationToken.None);
        File.Exists(victim).Should().BeTrue();
    }

    [Fact]
    public void A_root_that_is_a_link_or_under_one_is_refused_and_reported()
    {
        string victim = File1(@"real/victim.txt", 7);
        string link = Path.Combine(_root, "linkroot");
        try { Directory.CreateSymbolicLink(link, Path.Combine(_root, "real")); }
        catch (Exception) { return; }
        var fs = new PortableCleanupFs();
        var t = T("x", link, Path.Combine(link, "sub"));
        Directory.CreateDirectory(Path.Combine(_root, "real", "sub"));
        CleanupScanner.Measure(t, fs, CancellationToken.None);
        t.SkipReason.Should().Contain(SafeFolder.IsLink).And.Contain(SafeFolder.ParentIsLink);
        CleanupScanner.Clean(t, fs, null, CancellationToken.None).Deleted.Should().Be(0);
        File.Exists(victim).Should().BeTrue();
    }

    [Fact]
    public void A_path_outside_the_root_is_never_deleted()
    {
        string victim = File1(@"other/victim.txt", 7);
        new PortableCleanupFs().Delete(victim, false, Path.Combine(_root, "cache") + Path.DirectorySeparatorChar, out _)
            .Should().Be(DeleteStatus.Failed);
        CleanupScanner.IsContained(@"C:\cache-evil\x", @"C:\cache\").Should().BeFalse();
        CleanupScanner.IsContained(@"C:\cache\", @"C:\cache\").Should().BeFalse("the root itself is never deleted");
        CleanupScanner.IsContained(@"C:\Cache\x", @"C:\cache\").Should().BeTrue();
        File.Exists(victim).Should().BeTrue();
    }

    [Fact]
    public void A_throwing_root_check_counts_as_a_refusal_not_a_crash()
    {
        File1(@"boom/a.bin", 1);
        var t = T("x", Path.Combine(_root, "boom"));
        var act = () => CleanupScanner.Measure(t, new ThrowingFs(), CancellationToken.None);
        act.Should().NotThrow();
        t.SkipReason.Should().Contain(SafeFolder.CannotOpen);
        CleanupScanner.Clean(t, new ThrowingFs(), null, CancellationToken.None).Deleted.Should().Be(0);
    }

    private sealed class ThrowingFs : ICleanupFileSystem
    {
        public string? RefuseRoot(string root, out string? containmentRoot) => throw new IOException("no");
        public DeleteStatus Delete(string path, bool isDirectory, string containmentRoot, out long length) => throw new IOException("no");
    }

    [Fact]
    public void Patterned_targets_keep_other_files_and_folders()
    {
        File1(@"nuget/a$feed/list.dat", 10);
        File1(@"nuget/a$feed/keep.json", 10);
        var t = T("nuget-cache", Path.Combine(_root, "nuget")) with { FilePattern = "*.dat" };
        var r = CleanupScanner.Clean(t, new PortableCleanupFs(), null, CancellationToken.None);
        r.Deleted.Should().Be(1);
        File.Exists(Path.Combine(_root, "nuget", "a$feed", "keep.json")).Should().BeTrue();
    }

    [Fact]
    public async Task Parallel_scan_reports_each_target_as_it_finishes_and_respects_the_bound()
    {
        var targets = Enumerable.Range(0, 10).Select(i => T("t" + i, Path.Combine(_root, "t" + i))).ToList();
        int running = 0, peak = 0;
        var seen = new System.Collections.Concurrent.ConcurrentQueue<string>();
        await CleanupScanner.MeasureAllAsync(targets, (t, c) =>
        {
            int now = Interlocked.Increment(ref running);
            int p;
            while ((p = Volatile.Read(ref peak)) < now && Interlocked.CompareExchange(ref peak, now, p) != p) { }
            Thread.Sleep(30);
            t.SizeBytes = 1;
            Interlocked.Decrement(ref running);
        }, t => seen.Enqueue(t.Id), maxParallel: 3, CancellationToken.None);
        seen.Should().HaveCount(10).And.OnlyHaveUniqueItems();
        peak.Should().BeLessThanOrEqualTo(3).And.BeGreaterThan(1);
    }

    [Fact]
    public async Task Parallel_scan_can_be_cancelled_without_throwing()
    {
        var targets = Enumerable.Range(0, 20).Select(i => T("t" + i, _root)).ToList();
        using var cts = new CancellationTokenSource();
        int reported = 0;
        var act = async () => await CleanupScanner.MeasureAllAsync(targets, (t, c) =>
        {
            Thread.Sleep(20);
            if (t.Id == "t2") cts.Cancel();
        }, _ => Interlocked.Increment(ref reported), maxParallel: 2, cts.Token);
        await act.Should().NotThrowAsync();
        reported.Should().BeLessThan(20);
    }

    [Fact]
    public async Task One_failing_target_does_not_stop_the_scan()
    {
        var targets = Enumerable.Range(0, 4).Select(i => T("t" + i, _root)).ToList();
        int reported = 0;
        await CleanupScanner.MeasureAllAsync(targets, (t, c) => { if (t.Id == "t1") throw new IOException("x"); },
            _ => Interlocked.Increment(ref reported), 2, CancellationToken.None);
        reported.Should().Be(4);
    }

    [Fact]
    public async Task Scan_speed_on_a_generated_tree_old_sequential_walk_against_parallel_listing_walk()
    {
        // 12 locations x 1,500 files in nested folders. "Before" is the walk the page used to run
        // per target (EnumerateFiles, then a FileInfo per file), one target after another; "after"
        // is MeasureAllAsync: sizes from the listing itself, several targets at once.
        const int targetsCount = 12, perTarget = 1500;
        var targets = new List<CleanupTarget>();
        for (int i = 0; i < targetsCount; i++)
        {
            string dir = Path.Combine(_root, "gen" + i);
            for (int f = 0; f < perTarget; f++)
            {
                string sub = Path.Combine(dir, "d" + (f % 25), "e" + (f % 3));
                Directory.CreateDirectory(sub);
                File.WriteAllBytes(Path.Combine(sub, f + ".bin"), new byte[f % 97]);
            }
            targets.Add(T("gen" + i, dir));
        }
        var fs = new PortableCleanupFs();
        var opts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        long OldWalk()
        {
            long total = 0;
            foreach (var t in targets)
                foreach (var file in Directory.EnumerateFiles(t.Paths[0], "*", opts))
                    total += new FileInfo(file).Length;
            return total;
        }
        OldWalk();   // warm the file-system cache for both
        var sw = Stopwatch.StartNew();
        long oldTotal = 0;
        for (int k = 0; k < 3; k++) oldTotal = OldWalk();
        double before = sw.Elapsed.TotalMilliseconds / 3;

        sw.Restart();
        for (int k = 0; k < 3; k++)
            await CleanupScanner.MeasureAllAsync(targets, (t, c) => CleanupScanner.Measure(t, fs, c), null, 0, CancellationToken.None);
        double after = sw.Elapsed.TotalMilliseconds / 3;

        targets.Sum(t => t.SizeBytes).Should().Be(oldTotal);
        targets.Sum(t => t.FileCount).Should().Be(targetsCount * perTarget);
        _out.WriteLine($"{targetsCount * perTarget:N0} files: before {before:0} ms, after {after:0} ms ({before / Math.Max(after, 0.1):0.0}x), {Environment.ProcessorCount} cores");
    }
}
