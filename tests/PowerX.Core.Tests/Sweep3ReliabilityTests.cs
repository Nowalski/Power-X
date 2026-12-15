using System.Diagnostics;
using System.Text;
using FluentAssertions;
using PowerX.Core.Diagnostics;
using PowerX.Core.Processes;
using PowerX.Core.Telemetry;
using Xunit;
using Step = PowerX.Core.Diagnostics.CommandRunner.Step;

namespace PowerX.Core.Tests;

/// <summary>
/// How a repair step's exit code is read. Any non-zero code used to be a failed job, so a DISM
/// repair that asked for a restart, or "net stop" on a service that was already stopped, showed
/// as an error.
/// </summary>
public class ExitCodeClassificationTests
{
    private static readonly Step Plain = new("tool.exe", "");

    [Fact]
    public void Zero_is_success() => CommandRunner.Classify(Plain, 0).Should().Be(CommandRunner.StepOutcome.Ok);

    [Theory]
    [InlineData(3010)]
    [InlineData(1641)]
    public void Restart_required_codes_are_success_with_a_restart(int code) =>
        CommandRunner.Classify(Plain, code).Should().Be(CommandRunner.StepOutcome.RestartNeeded);

    [Fact]
    public void Other_codes_fail() => CommandRunner.Classify(Plain, 5).Should().Be(CommandRunner.StepOutcome.Failed);

    [Fact]
    public void A_step_can_name_more_success_and_warning_codes()
    {
        var step = new Step("tool.exe", "") { OkCodes = [2], WarningCodes = [1] };
        CommandRunner.Classify(step, 2).Should().Be(CommandRunner.StepOutcome.Ok);
        CommandRunner.Classify(step, 1).Should().Be(CommandRunner.StepOutcome.Warning);
        CommandRunner.Classify(step, 3).Should().Be(CommandRunner.StepOutcome.Failed);
    }

    [Fact]
    public void Cancelled_wins_over_the_code() =>
        CommandRunner.Classify(Plain, 0, cancelled: true).Should().Be(CommandRunner.StepOutcome.Cancelled);

    [Fact]
    public void A_self_driving_job_result_reads_its_outcome_from_the_exit_code()
    {
        new CommandRunner.JobRun(0, null).Outcome.Should().Be(CommandRunner.JobOutcome.Succeeded);
        new CommandRunner.JobRun(-1, null).Outcome.Should().Be(CommandRunner.JobOutcome.Failed);
        new CommandRunner.JobRun(0, null) { Outcome = CommandRunner.JobOutcome.RestartRecommended }.Succeeded.Should().BeTrue();
    }

    [Fact]
    public void Services_are_stopped_through_the_scm_and_every_restore_step_always_runs()
    {
        var wu = CommandRunner.Jobs.Single(j => j.Title == "Reset Windows Update components");
        // net.exe exits 2 for 'already stopped' and for real failures alike, so the services are
        // stopped in-process, where the service state says which it was.
        wu.Steps.Where(s => s.File == "stop")
            .Should().HaveCount(4).And.OnlyContain(s => s.InProcess != null && !s.AlwaysRun);
        // Started in-process too: net start exits 2 for a service that is already running again
        // (CryptSvc often is), which failed a reset that had worked.
        wu.Steps.Where(s => s.File == "start")
            .Should().HaveCount(4).And.OnlyContain(s => s.InProcess != null && s.AlwaysRun);
        wu.Steps.Should().NotContain(s => s.File == "net.exe");
        wu.Steps.Select(s => s.Arguments).Where((_, i) => wu.Steps[i].File == "start")
            .Should().Equal("wuauserv", "cryptSvc", "bits", "msiserver");
        wu.Steps.Where(s => s.File == "rename").Should().HaveCount(2, "both caches are renamed by PowerX itself");

        var ip = CommandRunner.Jobs.Single(j => j.Title == "Release & renew IP address");
        ip.Steps.Should().HaveCount(2);
        ip.Steps[0].WarningCodes.Should().Contain(1, "disconnected adapters always make ipconfig exit 1");
        ip.Steps[1].AlwaysRun.Should().BeTrue("the lease is never left released");
    }

    [Fact]
    public void Only_one_job_cleans_up_superseded_components()
        => CommandRunner.Jobs.Count(j => j.Steps.Any(s => s.Arguments.Contains("StartComponentCleanup", StringComparison.Ordinal)))
            .Should().Be(1);
}

/// <summary>
/// Multi-step jobs: the first failure or Stop ends the job, but restore steps still run. All the
/// steps here are in-process fakes, so nothing on the machine is touched.
/// </summary>
public class JobStepFlowTests
{
    private static Step Fake(List<string> ran, string name, int code, bool always = false) =>
        new(name, "") { AlwaysRun = always, InProcess = _ => { lock (ran) ran.Add(name); return code; } };

    private static CommandRunner.Job JobOf(params Step[] steps) => new("Test", "fake", "fake", steps);

    [Fact]
    public async Task A_failed_step_skips_the_rest_but_runs_the_restore_steps()
    {
        var ran = new List<string>();
        var run = await CommandRunner.RunAsync(JobOf(
            Fake(ran, "stop", 0), Fake(ran, "rename", 1), Fake(ran, "rename2", 0), Fake(ran, "start", 0, always: true)), _ => { });

        ran.Should().Equal("stop", "rename", "start");
        run.Outcome.Should().Be(CommandRunner.JobOutcome.Failed);
        run.ExitCode.Should().Be(1);
    }

    [Fact]
    public async Task Stop_skips_the_rest_but_runs_the_restore_steps()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var ran = new List<string>();
        var run = await CommandRunner.RunAsync(JobOf(
            Fake(ran, "release", 0), Fake(ran, "renew", 0, always: true)), _ => { }, cts.Token);

        ran.Should().Equal("renew");
        run.Outcome.Should().Be(CommandRunner.JobOutcome.Cancelled);
        run.Succeeded.Should().BeFalse();
    }

    [Fact]
    public async Task A_restart_required_code_is_a_success_that_asks_for_a_restart()
    {
        var ran = new List<string>();
        var lines = new List<string>();
        var run = await CommandRunner.RunAsync(JobOf(Fake(ran, "dism", 3010)), lines.Add);

        run.Outcome.Should().Be(CommandRunner.JobOutcome.RestartRecommended);
        run.Succeeded.Should().BeTrue();
        run.ExitCode.Should().Be(0);
        lines.Should().Contain(l => l.Contains("restart", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task A_warning_code_is_a_success_with_its_note()
    {
        var lines = new List<string>();
        var step = new Step("ipconfig", "/release") { WarningCodes = [1], WarningNote = "some adapters failed", InProcess = _ => 1 };
        var run = await CommandRunner.RunAsync(JobOf(step), lines.Add);

        run.Outcome.Should().Be(CommandRunner.JobOutcome.SucceededWithWarnings);
        lines.Should().Contain("some adapters failed");
    }
}

/// <summary>
/// The Windows Update reset renames its caches aside. It used a fixed ".old" name, which made
/// every run after the first fail while the job still reported the caches as reset.
/// </summary>
public sealed class RenameAsideTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"powerx-aside-{Guid.NewGuid():N}");

    public RenameAsideTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { /* best effort */ }
    }

    [Fact]
    public void The_name_carries_the_date_and_time()
    {
        var now = new DateTime(2026, 11, 30, 14, 5, 9);
        CommandRunner.AsideName(@"C:\Windows\SoftwareDistribution", now, _ => false)
            .Should().Be(@"C:\Windows\SoftwareDistribution.old-20261130-140509");
    }

    [Fact]
    public void A_taken_name_gets_a_number()
    {
        var now = new DateTime(2026, 11, 30, 14, 5, 9);
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            @"C:\x\cache.old-20261130-140509", @"C:\x\cache.old-20261130-140509-2",
        };
        CommandRunner.AsideName(@"C:\x\cache\", now, taken.Contains).Should().Be(@"C:\x\cache.old-20261130-140509-3");
    }

    [Fact]
    public void A_second_run_works_although_the_first_left_its_old_folder()
    {
        string cache = Path.Combine(_root, "SoftwareDistribution");
        var now = new DateTime(2026, 11, 30, 14, 5, 9);

        Directory.CreateDirectory(cache);
        File.WriteAllText(Path.Combine(cache, "a.txt"), "first");
        CommandRunner.RenameAside(cache, now, _ => { }).Should().Be(0);

        Directory.CreateDirectory(cache);   // Windows builds a new one
        CommandRunner.RenameAside(cache, now, _ => { }).Should().Be(0, "the same second still gets a free name");

        Directory.Exists(cache).Should().BeFalse();
        Directory.GetDirectories(_root).Should().HaveCount(2);
        File.ReadAllText(Path.Combine(_root, "SoftwareDistribution.old-20261130-140509", "a.txt")).Should().Be("first");
    }

    [Fact]
    public void A_missing_folder_is_nothing_to_do()
        => CommandRunner.RenameAside(Path.Combine(_root, "nope"), DateTime.Now, _ => { }).Should().Be(0);

    [Fact]
    public void A_folder_that_cannot_be_moved_fails_and_says_the_cache_was_not_reset()
    {
        string cache = Path.Combine(_root, "catroot2");
        Directory.CreateDirectory(cache);
        var lines = new List<string>();
        // A file held open without delete sharing blocks the move, as a running service does.
        using (new FileStream(Path.Combine(cache, "locked.db"), FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            CommandRunner.RenameAside(cache, DateTime.Now, lines.Add).Should().Be(1);

        lines.Should().Contain(l => l.Contains("not reset", StringComparison.Ordinal));
        Directory.Exists(cache).Should().BeTrue();
    }
}

public class MemoryTestCancelTests
{
    /// <summary>A stopped test used to come back with no errors and read as "No errors".</summary>
    [Fact]
    public void A_cancelled_test_is_not_a_pass()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var r = MemoryTest.Run(64L * 1024 * 1024, 2, null, cts.Token);

        r.Cancelled.Should().BeTrue();
        r.PassesCompleted.Should().Be(0);
        r.Clean.Should().BeFalse();
        r.Errors.Should().BeEmpty();
    }

    [Fact]
    public void A_finished_test_counts_its_passes()
    {
        var r = MemoryTest.Run(32L * 1024 * 1024, 1, null, CancellationToken.None);
        r.Cancelled.Should().BeFalse();
        r.PassesCompleted.Should().Be(1);
        r.Clean.Should().Be(r.Errors.Count == 0);
    }
}

public class DismGateTests
{
    /// <summary>One test, not several: the gate is process-wide, and xunit runs test classes in
    /// parallel.</summary>
    [Fact]
    public async Task A_second_dism_waits_for_the_first_and_says_so()
    {
        using (var first = await DismGate.EnterAsync(null))
        {
            DismGate.IsBusy.Should().BeTrue();
            DismGate.TryEnter().Should().BeNull();

            bool waited = false;
            var second = DismGate.EnterAsync(() => waited = true);
            waited.Should().BeTrue();
            second.IsCompleted.Should().BeFalse();

            using var cts = new CancellationTokenSource();
            var third = DismGate.EnterAsync(null, cts.Token);
            await cts.CancelAsync();
            await FluentActions.Awaiting(() => third).Should().ThrowAsync<OperationCanceledException>();

            first.Dispose();
            first.Dispose();   // twice must not let two in
            using var turn = await second.WaitAsync(TimeSpan.FromSeconds(5));
            DismGate.IsBusy.Should().BeTrue();
            DismGate.TryEnter().Should().BeNull();
        }
        DismGate.IsBusy.Should().BeFalse();
    }
}

public class ConsoleEncodingTests
{
    [Theory]
    [InlineData("sfc.exe")]
    [InlineData(@"C:\Windows\System32\SFC.EXE")]
    public void Sfc_is_read_as_utf16(string file)
    {
        var enc = ConsoleOutput.For(file);
        enc.Should().BeOfType<UnicodeEncoding>();
        enc.GetString(Encoding.Unicode.GetBytes("Verification 100% complete.")).Should().Be("Verification 100% complete.");
    }

    [Theory]
    [InlineData("DISM.exe")]
    [InlineData("chkdsk.exe")]
    [InlineData("cmd.exe")]
    public void Other_tools_use_the_oem_code_page(string file)
        => ConsoleOutput.For(file).CodePage.Should().Be(ConsoleOutput.OemEncoding.CodePage);

    [Fact]
    public void The_oem_code_page_is_a_real_one() =>
        ConsoleOutput.OemEncoding.CodePage.Should().BeGreaterThan(0);

    [Fact]
    public void Nuls_are_dropped() => ConsoleOutput.Clean("V\0e\0r\0  ").Should().Be("Ver");
}

public class GpuAdapterRefreshTests
{
    private static readonly HashSet<long> Known = [0x1E92C, 0x2A000];

    [Fact]
    public void An_unknown_luid_asks_for_a_rebuild_once_per_interval()
    {
        var policy = new AdapterRefreshPolicy(TimeSpan.FromSeconds(30));
        policy.ShouldRefresh([0x1E92C], Known, 1_000).Should().BeFalse("every LUID is known");
        policy.ShouldRefresh([0x1E92C, 0x77777], Known, 1_000).Should().BeTrue();

        policy.Refreshed([0x1E92C, 0x77777], new HashSet<long> { 0x1E92C, 0x77777 }, 1_000);
        policy.ShouldRefresh([0x99999], Known, 20_000).Should().BeFalse("too soon after the last rebuild");
        policy.ShouldRefresh([0x99999], Known, 31_000).Should().BeTrue();
    }

    [Fact]
    public void A_luid_the_rebuild_did_not_explain_is_ignored_afterwards()
    {
        var policy = new AdapterRefreshPolicy(TimeSpan.FromSeconds(30));
        policy.ShouldRefresh([0x55555], Known, 0).Should().BeTrue();
        policy.Refreshed([0x55555], Known, 0);   // still not in the list: a software adapter, say
        policy.ShouldRefresh([0x55555], Known, 120_000).Should().BeFalse();
    }

    [Fact]
    public void Luid_zero_never_counts() =>
        new AdapterRefreshPolicy(TimeSpan.Zero).ShouldRefresh([0], Known, 0).Should().BeFalse();
}

public class ProcessIdentityTests
{
    [Fact]
    public void The_same_process_reads_the_same_start_time()
    {
        int me = Environment.ProcessId;
        var a = ProcessActions.StartTimeOf(me);
        a.Should().NotBeNull();
        ProcessActions.StartTimeOf(me).Should().Be(a);
        ProcessActions.SameProcess(a, a).Should().BeTrue();
        ProcessActions.SameProcess(a, a + 1).Should().BeFalse();
    }

    /// <summary>
    /// The PID is checked against the start time read when the menu opened, so a PID Windows has
    /// given to another program is not ended. The process here is one this test starts itself.
    /// </summary>
    [Fact]
    public void End_task_refuses_a_process_that_is_not_the_one_picked()
    {
        using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "PING.EXE"),
            "-n 30 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false })!;
        try
        {
            var started = ProcessActions.StartTimeOf(p.Id);
            started.Should().NotBeNull();

            ProcessActions.EndTask(p.Id, started + 1).Success.Should().BeFalse();
            p.HasExited.Should().BeFalse();

            ProcessActions.EndTask(p.Id, started).Success.Should().BeTrue();
            p.WaitForExit(5000).Should().BeTrue();
        }
        finally
        {
            try { if (!p.HasExited) p.Kill(entireProcessTree: true); } catch { /* gone */ }
        }
    }
}
