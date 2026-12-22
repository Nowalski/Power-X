using FluentAssertions;
using PowerX.Core.Diagnostics;
using PowerX.Core.Processes;
using Xunit;

namespace PowerX.Core.Tests;

/// <summary>Regressions from the ninth sweep: cleanup, repair jobs, processes and launching.</summary>
public sealed class Sweep9o1Tests : IDisposable
{
    private readonly FakeMachine _m = new();
    public void Dispose() => _m.Dispose();

    private CleanupTarget? Find(string id, CleanupEnvironment? env = null) =>
        CleanupScanner.BuildTargets(env ?? _m.Env()).SingleOrDefault(t => t.Id == id);

    private static string Put(string dir, string name, int bytes = 100)
    {
        Directory.CreateDirectory(dir);
        string p = Path.Combine(dir, name);
        File.WriteAllBytes(p, new byte[bytes]);
        return p;
    }

    [Fact]
    public void The_internet_cache_never_takes_attachments_opened_from_Outlook()
    {
        string inet = _m.Dir(_m.Local, @"Microsoft\Windows\INetCache");
        string edited = Put(Path.Combine(inet, "Content.Outlook", "AB12CD34"), "contract.docx");
        string word = Put(Path.Combine(inet, "Content.Word"), "~WRS{1}.tmp");
        string cached = Put(Path.Combine(inet, "IE", "X1Y2"), "page.htm");
        string low = Put(Path.Combine(inet, "Low", "IE", "X1Y2"), "page.htm");

        var t = Find("inet-cache")!;
        CleanupScanner.Clean(t, new PortableCleanupFs(), null, default).Deleted.Should().Be(2);

        File.Exists(edited).Should().BeTrue("a document edited straight from a mail has its only copy there");
        File.Exists(word).Should().BeTrue();
        File.Exists(cached).Should().BeFalse();
        File.Exists(low).Should().BeFalse();
    }

    [Fact]
    public void Setup_logs_leave_the_Windows_Update_database_alone()
    {
        string log = Put(_m.Dir(_m.Windows, @"SoftwareDistribution\DataStore\Logs"), "edb.log");
        string cbs = Put(_m.Dir(_m.Windows, @"Logs\CBS"), "CBS.log");

        CleanupScanner.Clean(Find("setup-logs")!, new PortableCleanupFs(), null, default);

        File.Exists(log).Should().BeTrue("these are database transaction logs, not text logs");
        File.Exists(cbs).Should().BeFalse();
    }

    [Fact]
    public void A_driver_installer_unpacked_just_now_is_left_alone()
    {
        string dir = _m.Dir(_m.Drive, @"NVIDIA\DisplayDriver\999.99");
        string setup = Put(dir, "setup.exe");

        var t = Find("gpu-installers", _m.DriveEnv())!;
        var r = CleanupScanner.Clean(t, new PortableCleanupFs(), null, default);

        File.Exists(setup).Should().BeTrue();
        r.KeptRecent.Should().Be(1);
        r.Deleted.Should().Be(0);
    }

    [Fact]
    public void Update_caches_a_reset_set_aside_are_offered_and_the_live_ones_are_not()
    {
        string live = Put(_m.Dir(_m.Windows, "SoftwareDistribution"), "ReportingEvents.log");
        string liveCat = Put(_m.Dir(_m.Windows, @"System32\catroot2"), "edb.chk");
        string old = Put(_m.Dir(_m.Windows, @"SoftwareDistribution.old-20260901-101112\Download"), "a.cab", 1000);
        string oldCat = Put(_m.Dir(_m.Windows, @"System32\catroot2.old-20260901-101112-2"), "edb.chk", 500);
        string mine = Put(_m.Dir(_m.Windows, "SoftwareDistribution.old-my-copy"), "keep.txt");

        var t = Find("wu-reset-backups")!;
        t.RecommendedDefault.Should().BeFalse();
        t.Group.Should().Be(CleanupGroup.WindowsCaches);
        CleanupScanner.Measure(t, new PortableCleanupFs(), default);
        t.SizeBytes.Should().Be(1500);
        CleanupScanner.Clean(t, new PortableCleanupFs(), null, default).Deleted.Should().Be(2);

        File.Exists(old).Should().BeFalse();
        File.Exists(oldCat).Should().BeFalse();
        File.Exists(live).Should().BeTrue();
        File.Exists(liveCat).Should().BeTrue();
        File.Exists(mine).Should().BeTrue();
        Find("wu-reset-backups").Should().BeNull("the emptied folders are not worth a row");
    }

    [Theory]
    [InlineData("SoftwareDistribution.old", true)]
    [InlineData("softwaredistribution.old-20260901-101112", true)]
    [InlineData("catroot2.old-20260901-101112-2", true)]
    [InlineData("SoftwareDistribution", false)]
    [InlineData("catroot2", false)]
    [InlineData("catroot.old", false)]
    [InlineData("SoftwareDistribution.older", false)]
    [InlineData("SoftwareDistribution.old\n", false)]
    public void Only_a_renamed_update_cache_counts_as_one(string name, bool expected) =>
        CleanupScanner.IsUpdateCacheAside(name).Should().Be(expected);

    [Fact]
    public void The_name_the_repair_job_gives_is_one_the_cleanup_finds()
    {
        string first = CommandRunner.AsideName("SoftwareDistribution", new DateTime(2026, 9, 1, 10, 11, 12), _ => false);
        string second = CommandRunner.AsideName("SoftwareDistribution", new DateTime(2026, 9, 1, 10, 11, 12), p => p == first);
        CleanupScanner.IsUpdateCacheAside(first).Should().BeTrue();
        CleanupScanner.IsUpdateCacheAside(second).Should().BeTrue();
    }

    [Fact]
    public void Restore_points_without_a_size_limit_still_show_what_they_use()
    {
        var (used, detail) = CleanupScanner.ShadowStorageSummary([(5UL << 30, ulong.MaxValue)]);
        used.Should().Be(5L << 30);
        detail.Should().Contain("no size limit");

        var (both, two) = CleanupScanner.ShadowStorageSummary([(1UL << 30, 4UL << 30), (2UL << 30, 4UL << 30)]);
        both.Should().Be(3L << 30);
        two.Should().Contain("8 GB").And.Contain("2 drives");
        CleanupScanner.ShadowStorageSummary([]).Detail.Should().BeNull();
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(3010, true)]
    [InlineData(87, false)]
    [InlineData(-1, false)]
    public void A_component_cleanup_that_needs_a_restart_is_not_a_failure(int code, bool finished)
    {
        ComponentStore.CleanupFinished(code).Should().Be(finished);
        ComponentStore.CleanupResultLine(code).StartsWith("Component cleanup finished", StringComparison.Ordinal).Should().Be(finished);
    }

    [Theory]
    [InlineData("Verification failed: 10 errors found.", ConsoleLineKind.Error)]
    [InlineData("Finished with 0 errors.", ConsoleLineKind.Success)]
    public void Ten_errors_are_not_zero_errors(string line, ConsoleLineKind expected) =>
        ConsoleLines.Classify(line).Should().Be(expected);

    [Fact]
    public void The_scheduled_disk_check_is_confirmed_from_what_Windows_queued()
    {
        CommandRunner.IsCheckScheduled(["autocheck autochk /r \\??\\C:", "autocheck autochk *"], "C:").Should().BeTrue();
        CommandRunner.IsCheckScheduled(["autocheck autochk *"], "C:").Should().BeFalse("that is the standing entry");
        CommandRunner.IsCheckScheduled(["autocheck autochk /r \\??\\D:", "autocheck autochk *"], "C:").Should().BeFalse();
        CommandRunner.IsCheckScheduled(["autocheck autochk /k:C *"], "C:").Should().BeFalse("that one excludes the drive");
        CommandRunner.IsCheckScheduled(null, "C:").Should().BeFalse();
    }

    [Fact]
    public void Scheduling_a_disk_check_is_not_failed_by_chkdsk_reporting_a_drive_in_use()
    {
        var job = CommandRunner.Jobs.Single(j => j.Title.StartsWith("Schedule a full check", StringComparison.Ordinal));
        CommandRunner.Classify(job.Steps[0], 3).Should().Be(CommandRunner.StepOutcome.Ok);
        job.Steps[0].Arguments.Should().Contain("echo Y&echo J&", "German, Dutch and Scandinavian Windows want a J");
        job.Steps[1].InProcess.Should().NotBeNull();
        CommandRunner.Classify(job.Steps[1], 1).Should().Be(CommandRunner.StepOutcome.Warning);
    }

    [Theory]
    [InlineData(unchecked((int)0x80092003), SignatureStatus.VerificationUnavailable)]   // CRYPT_E_FILE_ERROR
    [InlineData(unchecked((int)0x80070020), SignatureStatus.VerificationUnavailable)]   // sharing violation
    [InlineData(unchecked((int)0x80096010), SignatureStatus.Invalid)]                   // bad digest
    [InlineData(unchecked((int)0x800B0109), SignatureStatus.Invalid)]                   // untrusted root
    [InlineData(unchecked((int)0x800B0100), SignatureStatus.Unsigned)]
    public void A_file_that_cannot_be_read_is_not_called_badly_signed(int hr, SignatureStatus expected) =>
        FileSignature.Classify(hr, null).Status.Should().Be(expected);

    [Fact]
    public void Turning_efficiency_mode_off_keeps_a_priority_chosen_meanwhile()
    {
        const uint idle = 0x40, normal = 0x20, aboveNormal = 0x8000, high = 0x80;
        ProcessActions.PriorityAfterEfficiencyMode(idle, aboveNormal).Should().Be(aboveNormal);
        ProcessActions.PriorityAfterEfficiencyMode(idle, null).Should().Be(normal);
        ProcessActions.PriorityAfterEfficiencyMode(high, normal).Should().BeNull();
        ProcessActions.PriorityAfterEfficiencyMode(0, normal).Should().Be(normal);
    }

    [Fact]
    public void Only_a_PC_without_split_tokens_may_lend_an_elevated_desktop()
    {
        ShellLauncher.NoSplitToken(elevated: true, elevationType: 1).Should().BeTrue("UAC is off");
        ShellLauncher.NoSplitToken(elevated: true, elevationType: 2).Should().BeFalse("the usual elevated PowerX");
        ShellLauncher.NoSplitToken(elevated: false, elevationType: 1).Should().BeFalse("a standard user");
        ShellLauncher.NoSplitToken(elevated: false, elevationType: 3).Should().BeFalse();
    }
}
