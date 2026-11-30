using System.Diagnostics;
using FluentAssertions;
using PowerX.Core.Diagnostics;
using PowerX.Core.Processes;
using PowerX.Core.Transactions;
using PowerX.Core.Tweaks;
using Xunit;

namespace PowerX.Core.Tests;

/// <summary>
/// Junction-based regressions for the elevated cleanup and data-folder writes. Everything lives
/// under a fresh folder in %TEMP%: the junctions point from one temp folder to another, and the
/// "victim" files they point at must survive.
/// </summary>
public sealed class JunctionSafetyTests : IDisposable
{
    private readonly string _base;
    private readonly string _outside;
    private readonly List<string> _links = [];

    public JunctionSafetyTests()
    {
        _base = Path.Combine(Path.GetTempPath(), "px-sweep3-" + Guid.NewGuid().ToString("N"));
        _outside = Path.Combine(_base, "outside");
        Directory.CreateDirectory(_outside);
    }

    public void Dispose()
    {
        // Remove the links first, so the recursive delete below cannot reach through them.
        foreach (var l in _links)
            try { if (Directory.Exists(l) || File.Exists(l)) Directory.Delete(l); } catch (Exception) { }
        try { Directory.Delete(_base, recursive: true); } catch (Exception) { }
    }

    private string Junction(string name, string target)
    {
        string link = Path.Combine(_base, name);
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            $"/c mklink /J \"{link}\" \"{target}\"")
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        using var p = Process.Start(psi)!;
        p.WaitForExit(10_000);
        p.ExitCode.Should().Be(0, "mklink /J should be able to create a junction in %TEMP%");
        _links.Add(link);
        new DirectoryInfo(link).Attributes.HasFlag(FileAttributes.ReparsePoint).Should().BeTrue();
        return link;
    }

    private string Victim(string folder, string name = "victim.txt")
    {
        Directory.CreateDirectory(folder);
        string f = Path.Combine(folder, name);
        File.WriteAllText(f, "must survive");
        return f;
    }

    private static CleanupTarget Target(params string[] paths) =>
        new() { Id = "test", Name = "test", Description = "test", Paths = paths };

    [Fact]
    public void Clean_refuses_a_root_that_is_a_junction()
    {
        string victim = Victim(_outside);
        string root = Junction("DXCache", _outside);
        var t = Target(root);

        var (freed, deleted, failed) = CleanupScanner.Clean(t);

        File.Exists(victim).Should().BeTrue();
        (freed, deleted, failed).Should().Be((0L, 0, 0));
        t.Skipped.Should().BeTrue();
        t.SkipReason.Should().Contain(SafeFolder.IsLink).And.Contain(root);
    }

    [Fact]
    public void Measure_reports_a_junction_root_as_skipped_and_counts_nothing()
    {
        Victim(_outside);
        var t = Target(Junction("DXCache", _outside));

        CleanupScanner.Measure(t);

        t.FileCount.Should().Be(0);
        t.SizeBytes.Should().Be(0);
        t.SkipReason.Should().Contain(SafeFolder.IsLink);
    }

    [Fact]
    public void Clean_refuses_a_root_below_a_junction()
    {
        string victim = Victim(Path.Combine(_outside, "DXCache"));
        string nvidia = Junction("NVIDIA", _outside);
        var t = Target(Path.Combine(nvidia, "DXCache"));

        CleanupScanner.Clean(t).Deleted.Should().Be(0);

        File.Exists(victim).Should().BeTrue();
        t.SkipReason.Should().Contain(SafeFolder.ParentIsLink);
    }

    [Fact]
    public void A_single_file_target_under_a_junction_is_left_alone()
    {
        string victim = Victim(_outside, "MEMORY.DMP");
        string win = Junction("Windows", _outside);
        var t = Target(Path.Combine(win, "MEMORY.DMP"));

        CleanupScanner.Measure(t);
        t.FileCount.Should().Be(0);
        CleanupScanner.Clean(t).Deleted.Should().Be(0);

        File.Exists(victim).Should().BeTrue();
        t.SkipReason.Should().Contain(SafeFolder.IsLink);
    }

    [Fact]
    public void A_real_root_is_still_cleaned_and_kept()
    {
        string real = Path.Combine(_base, "real");
        Victim(real, "a.tmp");
        Victim(Path.Combine(real, "sub"), "b.tmp");
        var t = Target(real);

        CleanupScanner.Measure(t);
        t.FileCount.Should().Be(2);
        t.Skipped.Should().BeFalse();

        CleanupScanner.Clean(t).Deleted.Should().Be(2);
        Directory.Exists(real).Should().BeTrue();
        Directory.EnumerateFileSystemEntries(real).Should().BeEmpty();
        t.Skipped.Should().BeFalse();
    }

    [Fact]
    public void A_junction_inside_a_real_root_is_removed_as_a_link_not_followed()
    {
        string victim = Victim(_outside);
        string real = Path.Combine(_base, "real2");
        Directory.CreateDirectory(real);
        string inner = Path.Combine(real, "inner");
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            $"/c mklink /J \"{inner}\" \"{_outside}\"") { UseShellExecute = false, CreateNoWindow = true };
        using (var p = Process.Start(psi)!) p.WaitForExit(10_000);
        _links.Add(inner);

        CleanupScanner.Clean(Target(real));

        File.Exists(victim).Should().BeTrue();
    }

    [Fact]
    public void SafeFolder_rejects_a_junction_and_will_not_create_beneath_one()
    {
        string link = Junction("LocalAppData", _outside);

        SafeFolder.CheckDirectory(link).Should().Be(SafeFolder.IsLink);
        SafeFolder.EnsureDirectory(Path.Combine(link, "PowerX")).Should().BeFalse();
        Directory.Exists(Path.Combine(_outside, "PowerX")).Should().BeFalse("nothing may be created through the link");
    }

    [Fact]
    public void SafeFolder_accepts_and_creates_a_real_folder()
    {
        string dir = Path.Combine(_base, "data", "PowerX");
        SafeFolder.EnsureDirectory(dir).Should().BeTrue();
        Directory.Exists(dir).Should().BeTrue();
        SafeFolder.CheckDirectory(dir).Should().BeNull();
    }

    [Fact]
    public void ProtectedFolder_refuses_a_junction_without_touching_its_target()
    {
        string link = Junction("PowerX", _outside);
        var before = new DirectoryInfo(_outside).GetAccessControl().GetSecurityDescriptorSddlForm(
            System.Security.AccessControl.AccessControlSections.Access);

        ProtectedFolder.Ensure(_base, ["PowerX", "update"], readerOnLast: null).Should().BeNull();

        Directory.Exists(Path.Combine(_outside, "update")).Should().BeFalse();
        new DirectoryInfo(_outside).GetAccessControl().GetSecurityDescriptorSddlForm(
            System.Security.AccessControl.AccessControlSections.Access).Should().Be(before);
        _ = link;
    }

    [Fact]
    public void ChangeLog_skips_writes_when_its_folder_is_a_junction()
    {
        string link = Junction("PowerXData", _outside);
        var log = new ChangeLog(Path.Combine(link, "change-history.jsonl"));

        log.Append(new ChangeRecord
        {
            TweakId = "x", TweakName = "x", Action = ChangeAction.Apply, PreviousState = "Default",
            ResultingState = "Applied", Success = true, Timestamp = DateTimeOffset.Now,
        });

        File.Exists(Path.Combine(_outside, "change-history.jsonl")).Should().BeFalse();
        log.ReadAll().Should().BeEmpty();
    }
}

public class SecuritySweep3Tests
{
    [Theory]
    [InlineData(@"\\?\C:\Users\a\AppData\Local", @"C:\Users\a\AppData\Local")]
    [InlineData(@"\\?\c:\users\A\AppData\Local\", @"C:\Users\a\AppData\Local")]
    [InlineData(@"\\?\UNC\srv\share\x", @"\\srv\share\x")]
    public void Final_paths_compare_equal_after_dropping_the_device_prefix(string final, string expected)
        => SafeFolder.SamePath(final, expected).Should().BeTrue();

    [Fact]
    public void A_different_final_path_does_not_compare_equal()
        => SafeFolder.SamePath(@"\\?\C:\ProgramData", @"C:\Users\a\AppData\Local\NVIDIA\DXCache").Should().BeFalse();

    [Theory]
    [InlineData(@"C:\Users\a\AppData\Local", @"C:\Users\a", true)]
    [InlineData(@"C:\Users\a", @"C:\Users\a", false)]
    [InlineData(@"C:\Users\ab\AppData\Local", @"C:\Users\a", false)]
    [InlineData(@"C:\Windows\System32", @"C:\Users\a", false)]
    public void LocalAppData_must_be_strictly_inside_the_profile(string path, string profile, bool inside)
        => SafeFolder.IsStrictlyInside(path, profile).Should().Be(inside);

    [Fact]
    public void Per_user_cleanup_roots_come_from_LocalAppData_not_the_TEMP_variable()
    {
        string? local = SafeFolder.UserLocalAppData();
        local.Should().NotBeNull();
        var temp = CleanupScanner.BuildTargets().Single(t => t.Id == "user-temp");
        temp.Paths.Should().Equal(Path.Combine(local!, "Temp"));
    }

    [Theory]
    [InlineData("https://github.com/Nowalski/Power-X/releases")]
    [InlineData("https://github.com/Nowalski/Power-X/releases/tag/v0.2.0")]
    [InlineData("https://github.com/nowalski/power-x")]
    public void Release_page_links_to_the_project_are_kept(string url)
        => UpdateChecker.SafeReleasePage(url).Should().Be(new Uri(url).AbsoluteUri);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("file:///C:/Windows/System32/cmd.exe")]
    [InlineData("C:\\Windows\\System32\\cmd.exe")]
    [InlineData("http://github.com/Nowalski/Power-X/releases")]
    [InlineData("https://github.com/Nowalski/Power-X-evil/releases")]
    [InlineData("https://github.com/Nowalski/Power-X/../../evil/x")]
    [InlineData("https://evil.example/Nowalski/Power-X/releases")]
    [InlineData("https://user@github.com/Nowalski/Power-X/releases")]
    [InlineData("https://github.com:444/Nowalski/Power-X/releases")]
    [InlineData("ms-settings:windowsupdate")]
    public void Anything_else_in_the_manifest_falls_back_to_the_releases_page(string? url)
        => UpdateChecker.SafeReleasePage(url).Should().Be(UpdateChecker.ReleasesUrl);

    [Theory]
    [InlineData("https://github.com/Nowalski/Power-X", true)]
    [InlineData("http://example.com/", true)]
    [InlineData("ms-settings:windowsupdate", true)]
    [InlineData(@"C:\ProgramData\PowerX\reports\x\report.html", false)]
    [InlineData(@"\\server\share\x.md", false)]
    [InlineData("file:///C:/x.html", false)]
    [InlineData("mailto:a@b.c", false)]
    [InlineData("search-ms:query=x", false)]
    public void Only_web_and_settings_links_may_fall_back_to_an_elevated_open(string target, bool allowed)
        => ShellLauncher.MayOpenElevated(target).Should().Be(allowed);

    [Theory]
    [InlineData("PowerX-Setup-0.2.0.msi", true)]
    [InlineData("PowerX-Setup-0.2.0.msi.partial", true)]
    [InlineData("notes.txt", false)]
    [InlineData("PowerX.App.exe", false)]
    [InlineData("other.msi", false)]
    public void The_update_cache_only_deletes_its_own_file_names(string name, bool ours)
        => UpdateInstaller.IsCacheFileName(name).Should().Be(ours);

    [Fact]
    public void System_tools_run_from_System32_by_full_path()
    {
        CommandRunner.SystemTool("sfc.exe").Should().Be(Path.Combine(Environment.SystemDirectory, "sfc.exe"));
        CommandRunner.SystemTool(@"C:\x\y.exe").Should().Be(@"C:\x\y.exe");
    }

    [Fact]
    public void Built_in_report_jobs_no_longer_write_to_TEMP()
    {
        foreach (var job in CommandRunner.Jobs.Where(j => j.OpenReportPath is not null))
        {
            job.OpenReportPath.Should().StartWith(DataFolder.ReportsRoot);
            job.OpenReportPath.Should().NotStartWith(Path.GetTempPath());
        }
    }
}

public class ConfigImportOptInTests
{
    [Fact]
    public void Security_tradeoff_and_destructive_tweaks_are_never_in_the_default_apply_list()
    {
        var risky = TweakCatalog.Default.Where(d => ConfigBundleService.NeedsOptIn(d.Risk)).Select(d => d.Id).ToList();
        risky.Should().NotBeEmpty("the catalog has tweaks that turn off UAC, Defender, the firewall...");
        var ordinary = TweakCatalog.Default.Where(d => d.Risk == TweakRisk.Low).Select(d => d.Id).Take(3).ToList();

        var plan = ConfigBundleService.Plan(
            new ConfigBundle { Schema = ConfigBundle.CurrentSchema, AppliedTweaks = [.. risky, .. ordinary] }, []);

        plan.TweaksToApply.Select(t => t.Id).Should().NotIntersectWith(risky);
        plan.RiskyTweaks.Select(t => t.Id).Should().OnlyContain(id => risky.Contains(id));
        ConfigBundleService.IdsToApply(plan, includeRiskyTweaks: false).Should().NotIntersectWith(risky);
        ConfigBundleService.IdsToApply(plan, includeRiskyTweaks: true)
            .Should().Contain(plan.RiskyTweaks.Select(t => t.Id));
    }

    [Theory]
    [InlineData(TweakRisk.SecurityTradeoff, true)]
    [InlineData(TweakRisk.Destructive, true)]
    [InlineData(TweakRisk.Advanced, false)]
    [InlineData(TweakRisk.Moderate, false)]
    [InlineData(TweakRisk.Low, false)]
    public void Only_security_tradeoffs_and_destructive_tweaks_need_an_opt_in(TweakRisk risk, bool optIn)
        => ConfigBundleService.NeedsOptIn(risk).Should().Be(optIn);

    [Fact]
    public void Opting_in_adds_exactly_the_risky_tweaks()
    {
        var plan = new BundlePlan(
            [new("low", "Low", "", true)], [], [], [], [])
        { RiskyTweaks = [new("uac", "Disable UAC", "", true)] };

        ConfigBundleService.IdsToApply(plan, false).Should().Equal("low");
        ConfigBundleService.IdsToApply(plan, true).Should().Equal("low", "uac");
        plan.AnyAction.Should().BeTrue();
    }
}
