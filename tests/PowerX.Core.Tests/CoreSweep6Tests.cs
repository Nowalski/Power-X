using FluentAssertions;
using PowerX.Core.Processes;
using PowerX.Core.Programs;
using PowerX.Core.Services;
using PowerX.Core.Startup;
using Xunit;

namespace PowerX.Core.Tests;

/// <summary>Regression tests for the processes / startup / services / programs sweep.</summary>
public class CoreSweep6Tests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_reused_pid_shows_no_cpu_or_io_spike_on_its_first_refresh()
    {
        // Two different processes under one PID (different creation times): their lifetime
        // totals have nothing to do with each other, so no delta between them means anything.
        var old = new ProcessProvider.Sample(Cpu100Ns: 10_000_000, IoBytes: 1_000, CreateTime: 100, At: T0);
        var reused = new ProcessProvider.Sample(Cpu100Ns: 300_000_000, IoBytes: 900_000_000, CreateTime: 200, At: T0.AddSeconds(1));

        var (cpu, io) = ProcessProvider.Rates(old, reused, logicalCount: 4);

        cpu.Should().Be(0);
        io.Should().Be(0);
    }

    [Fact]
    public void The_same_process_still_gets_its_rates()
    {
        var a = new ProcessProvider.Sample(Cpu100Ns: 0, IoBytes: 0, CreateTime: 100, At: T0);
        var b = new ProcessProvider.Sample(Cpu100Ns: 10_000_000, IoBytes: 4096, CreateTime: 100, At: T0.AddSeconds(2));

        var (cpu, io) = ProcessProvider.Rates(a, b, logicalCount: 2);

        cpu.Should().BeApproximately(25, 1e-9);   // 1 CPU-second over 2 s on 2 processors
        io.Should().BeApproximately(2048, 1e-9);
    }

    [Fact]
    public void No_earlier_pass_or_no_processor_count_does_not_divide_by_zero()
    {
        var b = new ProcessProvider.Sample(10_000_000, 0, 1, T0.AddSeconds(1));
        ProcessProvider.Rates(null, b, 4).Should().Be((0d, 0d));
        var (cpu, _) = ProcessProvider.Rates(new ProcessProvider.Sample(0, 0, 1, T0), b, 0);
        double.IsFinite(cpu).Should().BeTrue();
    }

    [Fact]
    public void Acting_on_a_process_that_has_exited_says_so()
    {
        ProcessActions.OpenFailure(87).Should().Be("That process has already ended.");
        ProcessActions.OpenFailure(5).Should().Contain("denied access");
    }

    [Fact]
    public void A_tree_member_that_exited_on_its_own_is_not_counted_as_a_failure()
    {
        ProcessActions.Ended(ActionResult.Fail(ProcessActions.OpenFailure(87))).Should().BeTrue();
        ProcessActions.Ended(ActionResult.Ok).Should().BeTrue();
        ProcessActions.Ended(ActionResult.Fail(ProcessActions.OpenFailure(5))).Should().BeFalse();
    }

    [Fact]
    public void A_service_description_stored_as_a_resource_reference_is_resolved()
    {
        string raw = $"@%SystemRoot%\\system32\\test{Guid.NewGuid():N}.dll,-106";
        ServiceProvider.ResolveIndirect(raw, _ => "Enables the detection of updates.")
            .Should().Be("Enables the detection of updates.");
    }

    [Fact]
    public void An_unresolvable_reference_falls_back_to_its_inline_text_or_nothing()
    {
        ServiceProvider.ResolveIndirect($"@oem{Guid.NewGuid():N}.inf,%Desc%;Realtek audio service", _ => null)
            .Should().Be("Realtek audio service");
        ServiceProvider.ResolveIndirect($"@x{Guid.NewGuid():N}.dll,-1", _ => throw new DllNotFoundException())
            .Should().BeEmpty("a raw DLL reference must never reach the screen");
        ServiceProvider.ResolveIndirect("Plain text", _ => "never asked").Should().Be("Plain text");
    }

    [Theory]
    [InlineData(typeof(System.Security.SecurityException))]
    [InlineData(typeof(UnauthorizedAccessException))]
    [InlineData(typeof(IOException))]
    [InlineData(typeof(DirectoryNotFoundException))]
    public void One_unreadable_startup_location_does_not_fail_the_whole_list(Type exceptionType)
    {
        var after = false;
        StartupProvider.Tolerant(() => throw (Exception)Activator.CreateInstance(exceptionType)!);
        StartupProvider.Tolerant(() => after = true);
        after.Should().BeTrue();
        InstalledPrograms.IsUnreadable((Exception)Activator.CreateInstance(exceptionType)!).Should().BeTrue();
    }

    [Fact]
    public void A_programming_error_while_reading_startup_entries_is_not_swallowed()
    {
        var act = () => StartupProvider.Tolerant(() => throw new NullReferenceException());
        act.Should().Throw<NullReferenceException>();
    }

    [Theory]
    [InlineData(System.ServiceProcess.ServiceControllerStatus.Stopped, "Start")]
    [InlineData(System.ServiceProcess.ServiceControllerStatus.Running, "None")]
    [InlineData(System.ServiceProcess.ServiceControllerStatus.Paused, "Continue")]
    [InlineData(System.ServiceProcess.ServiceControllerStatus.PausePending, "Continue")]
    [InlineData(System.ServiceProcess.ServiceControllerStatus.StartPending, "WaitForRunning")]
    [InlineData(System.ServiceProcess.ServiceControllerStatus.ContinuePending, "WaitForRunning")]
    [InlineData(System.ServiceProcess.ServiceControllerStatus.StopPending, "StartAfterStopped")]
    public void Starting_a_paused_starting_or_stopping_service_does_not_call_StartService_blindly(
        System.ServiceProcess.ServiceControllerStatus status, string expected)
        => ServiceProvider.StartPlan(status).ToString().Should().Be(expected);

    [Theory]
    [InlineData(@"C:\Windows\System32\svchost.exe", @"C:\Windows", true)]
    [InlineData(@"c:\windows\explorer.exe", @"C:\Windows\", true)]
    [InlineData(@"C:\Windows.old\System32\x.exe", @"C:\Windows", false)]
    [InlineData(@"C:\WindowsTools\evil.exe", @"C:\Windows", false)]
    [InlineData(@"C:\Windows\x.exe", "", false)]
    [InlineData(null, @"C:\Windows", false)]
    public void Only_a_file_really_inside_the_Windows_folder_counts_as_in_it(string? path, string folder, bool expected)
        => ProcessKnowledge.IsUnder(path, folder).Should().Be(expected);

    [Fact]
    public void A_junk_estimated_size_counts_as_unknown_instead_of_negative()
    {
        InstalledPrograms.SizeBytes(unchecked((int)0xFFFFFFFF)).Should().Be(0);
        InstalledPrograms.SizeBytes(int.MinValue).Should().Be(0);
        InstalledPrograms.SizeBytes(2048).Should().Be(2048L * 1024);
        InstalledPrograms.SizeBytes(5_000_000L).Should().Be(5_000_000L * 1024);
        InstalledPrograms.SizeBytes("123").Should().Be(0);
        InstalledPrograms.SizeBytes(null).Should().Be(0);
    }

    [Fact]
    public void A_slow_service_at_boot_keeps_its_total_time()
    {
        const string ns = "http://schemas.microsoft.com/win/2004/08/events/event";
        string ev100 = $"<Event xmlns='{ns}'><EventData><Data Name='BootTime'>40000</Data></EventData></Event>";
        string ev103 = $"<Event xmlns='{ns}'><EventData><Data Name='Name'>Spooler</Data>" +
                       "<Data Name='TotalTime'>2500</Data><Data Name='DegradationTime'>1200</Data></EventData></Event>";
        var t0 = new DateTimeOffset(2026, 1, 1, 8, 0, 0, TimeSpan.Zero);

        var (_, items) = BootPerformance.Parse([(103, ev103, t0.AddSeconds(5)), (100, ev100, t0)], 12);

        items.Should().ContainSingle().Which.TotalMs.Should().Be(2500);
    }
}
