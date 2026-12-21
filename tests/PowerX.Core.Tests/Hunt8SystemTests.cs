using System.Net;
using System.Net.NetworkInformation;
using System.Text;
using FluentAssertions;
using PowerX.Cli;
using PowerX.Core.Diagnostics;
using PowerX.Core.Diagnostics.Crash;
using PowerX.Core.Interop;
using PowerX.Core.Processes;
using PowerX.Core.Startup;
using PowerX.Core.Telemetry;
using Xunit;

namespace PowerX.Core.Tests;

public class Hunt8CrashTests
{
    [Theory]
    [InlineData("Application Error", 1000, EventCrashKind.AppError)]
    [InlineData("Application Hang", 1002, EventCrashKind.AppHang)]
    [InlineData(".NET Runtime", 1026, EventCrashKind.DotNetRuntime)]
    [InlineData("Windows Error Reporting", 1001, EventCrashKind.WerReference)]
    [InlineData("Microsoft-Windows-WER-SystemErrorReporting", 1001, EventCrashKind.Bugcheck)]
    [InlineData("EventLog", 6008, EventCrashKind.UnexpectedShutdown)]
    public void Crash_events_are_recognised(string provider, int id, EventCrashKind kind) =>
        EventLogCrashReader.KindOf(provider, id).Should().Be(kind);

    /// <summary>Other programs use the same IDs in the Application log.</summary>
    [Theory]
    [InlineData("Microsoft-Windows-LoadPerf", 1000)]
    [InlineData("Microsoft-Windows-LoadPerf", 1001)]
    [InlineData("MsiInstaller", 1002)]
    [InlineData("SomeService", 1026)]
    [InlineData(null, 1000)]
    public void The_same_id_from_another_provider_is_not_a_crash(string? provider, int id) =>
        EventLogCrashReader.KindOf(provider, id).Should().BeNull();

    /// <summary>The folder walk stopped at the cap, so the alphabetically last (here: newest)
    /// report was the one left out.</summary>
    [Fact]
    public void The_report_cap_keeps_the_newest_reports()
    {
        string root = Directory.CreateTempSubdirectory("powerx-hunt8-").FullName;
        try
        {
            var now = DateTime.UtcNow;
            foreach (var (name, days) in new[] { ("AppCrash_a.exe", 5), ("AppCrash_b.exe", 9), ("AppCrash_z.exe", 1) })
            {
                string dir = Directory.CreateDirectory(Path.Combine(root, name)).FullName;
                string wer = Path.Combine(dir, "Report.wer");
                File.WriteAllText(wer, $"EventType=APPCRASH\r\nSig[0].Name=Application Name\r\nSig[0].Value={name[9..]}\r\n", Encoding.Unicode);
                File.SetLastWriteTimeUtc(wer, now.AddDays(-days));
            }

            WerReportReader.Read([root], DateTimeOffset.UtcNow.AddDays(-30), max: 2)
                .Select(r => r.AppName).Should().Equal("z.exe", "a.exe");
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Theory]
    [InlineData("BEX64", "app.exe|1.0|5f|bad.dll|2.0|60|0000beef|c0000409|0", "app.exe", "bad.dll", "c0000409")]
    [InlineData("MoAppCrash", "Pkg_1.0_x64|app.exe|1.0|5f|bad.dll|2.0|60|c0000005|0000beef", "app.exe", "bad.dll", "c0000005")]
    [InlineData("APPCRASH", "app.exe|1.0|5f|bad.dll|2.0|60|c0000005|0000beef", "app.exe", "bad.dll", "c0000005")]
    public void Translated_reports_are_read_by_position(string type, string values, string app, string module, string code)
    {
        string dir = Directory.CreateTempSubdirectory("powerx-hunt8-").FullName;
        try
        {
            var sb = new StringBuilder($"EventType={type}\r\n");
            string[] v = values.Split('|');
            for (int i = 0; i < v.Length; i++) sb.Append($"Sig[{i}].Name=Feld {i}\r\nSig[{i}].Value={v[i]}\r\n");
            string wer = Path.Combine(dir, "Report.wer");
            File.WriteAllText(wer, sb.ToString(), Encoding.Unicode);

            var r = WerReportReader.Parse(wer, dir, DateTime.Now)!;
            r.AppName.Should().Be(app);
            r.AppVersion.Should().Be("1.0");
            r.FaultModule.Should().Be(module);
            r.FaultModuleVersion.Should().Be("2.0");
            r.ExceptionCode.Should().Be(code);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}

public class Hunt8NetworkTests
{
    private static NetworkConnection Bound(string address, bool exposed) => new()
    {
        Protocol = "UDP", Pid = 900, ProcessName = "svchost.exe", LocalAddress = address, LocalPort = 1900,
        RemoteAddress = null, RemotePort = 0, State = "", IsListening = true, Exposed = exposed,
    };

    [Fact]
    public void A_port_bound_to_loopback_and_the_lan_is_reachable()
    {
        var ports = ConnectionProvider.ListeningPorts([Bound("127.0.0.1", false), Bound("192.168.1.20", true)]);
        ports.Should().ContainSingle().Which.Exposed.Should().BeTrue();

        ConnectionProvider.ListeningPorts([Bound("127.0.0.1", false)]).Should().ContainSingle().Which.Exposed.Should().BeFalse();
    }

    [Fact]
    public void A_router_on_the_way_shows_the_measured_time()
    {
        var router = IPAddress.Parse("10.0.0.1");
        NetTools.HopLine(3, IPStatus.TtlExpired, reported: 0, measured: 17, router, "").Should().Contain("17 ms").And.Contain("10.0.0.1");
        NetTools.HopLine(9, IPStatus.Success, reported: 21, measured: 30, router, "host").Should().Contain("21 ms").And.Contain("[host]");
    }

    [Fact]
    public void A_hop_that_never_answered_has_no_time()
    {
        string line = NetTools.HopLine(4, IPStatus.TimedOut, 0, 4000, IPAddress.Any, "");
        line.Should().Contain("*").And.Contain("no reply").And.NotContain("ms").And.NotContain("0.0.0.0");
    }
}

public class Hunt8TelemetryTests
{
    [Fact]
    public void The_default_refresh_rate_marker_does_not_overflow()
    {
        GpuMetricsProvider.ToInt(uint.MaxValue).Should().Be(0);
        GpuMetricsProvider.ToInt(144u).Should().Be(144);
        GpuMetricsProvider.ToInt(null).Should().Be(0);
    }

    [Fact]
    public void An_exact_adapter_name_wins_over_a_longer_one()
    {
        GpuAdapter A(string name, string driver) => new() { Name = name, DriverVersion = driver };
        var wmi = new[] { A("NVIDIA GeForce RTX 4070 Ti", "1"), A("NVIDIA GeForce RTX 4070", "2") };

        GpuMetricsProvider.MatchByName(wmi, "NVIDIA GeForce RTX 4070")!.DriverVersion.Should().Be("2");
        GpuMetricsProvider.MatchByName(wmi, "GeForce RTX 4070 Ti")!.DriverVersion.Should().Be("1");
        GpuMetricsProvider.MatchByName(wmi, "AMD Radeon").Should().BeNull();
    }

    [Fact]
    public void Times_of_every_processor_group_add_up()
    {
        var cpus = new NtDll.SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION[96];
        for (int i = 0; i < cpus.Length; i++) { cpus[i].IdleTime = 1; cpus[i].KernelTime = 3; cpus[i].UserTime = 2; }
        CpuMetricsProvider.Sum(cpus).Should().Be((96L, 288L, 192L));
    }

    [Fact]
    public void Processor_groups_cover_every_processor() =>
        Kernel32.ProcessorGroupSizes().Sum().Should().Be(Kernel32.SystemLogicalProcessorCount());
}

public class Hunt8DiagnosticsTests
{
    private const string DefenderId = "{D68DDC3A-831F-4FAE-9E44-DA132C1ACF46}";

    [Fact]
    public void Another_active_antivirus_means_the_pc_is_protected()
    {
        Defender.ActiveThirdParty([("Windows Defender", DefenderId, 0x61100), ("Avast", "{A}", 0x41000)]).Should().Be("Avast");
        Defender.ActiveThirdParty([("Windows Defender", DefenderId, 0x61100)]).Should().BeNull();
        Defender.ActiveThirdParty([("Avast", "{A}", 0x40000)]).Should().BeNull("it is switched off");
        Defender.ActiveThirdParty([("Avast", "{A}", 0x43010)]).Should().BeNull("its licence has expired");

        new DefenderStatus { Mode = DefenderMode.Disabled }.Unprotected.Should().BeTrue();
        new DefenderStatus { Mode = DefenderMode.Disabled, OtherAntivirus = "Avast" }.Unprotected.Should().BeFalse();
        new DefenderStatus { Mode = DefenderMode.Normal, RealTimeProtection = false }.Unprotected.Should().BeTrue();
    }

    [Fact]
    public void Definitions_that_were_never_installed_do_not_have_a_negative_age()
    {
        Defender.AgeDays(uint.MaxValue).Should().BePositive();
        Defender.AgeDays(3).Should().Be(3);
    }

    [Fact]
    public void One_power_loss_logged_twice_counts_once()
    {
        var boot = new DateTimeOffset(2026, 9, 1, 8, 0, 0, TimeSpan.Zero);
        PowerEvent E(PowerEventKind kind, DateTimeOffset when) => new() { Kind = kind, When = when };

        new ReliabilitySummary
        {
            PowerEvents =
            [
                E(PowerEventKind.KernelPowerLoss, boot.AddSeconds(4)), E(PowerEventKind.UnexpectedShutdown, boot.AddSeconds(12)),
                E(PowerEventKind.UnexpectedShutdown, boot.AddDays(3)),
            ],
        }.UnexpectedShutdowns.Should().Be(2);
    }

    [Theory]
    [InlineData(1033u, 1033)]
    [InlineData(0xC0001771u, 6001)]
    [InlineData(null, 0)]
    public void Event_ids_with_severity_bits_are_read(object? identifier, int id) =>
        ReliabilityHistory.EventIdOf(identifier).Should().Be(id);

    [Fact]
    public void An_install_that_started_a_restart_did_not_fail()
    {
        ReliabilityHistory.MsiFailed("MsiInstaller", "", ["P", "1", "1033", "1641"], 1033).Should().BeFalse();
        ReliabilityHistory.MsiFailed("MsiInstaller", "", ["P", "1", "1033", "1603"], 1033).Should().BeTrue();
    }

    [Fact]
    public void A_memory_test_that_tested_nothing_is_not_clean()
    {
        new MemoryTestResult(0, 1, TimeSpan.Zero, 0, []).Clean.Should().BeFalse();
        new MemoryTestResult(1024, 1, TimeSpan.Zero, 0, []).Clean.Should().BeTrue();
    }

    [Fact]
    public void A_disk_without_a_status_is_not_called_healthy()
    {
        StorageInfo.HealthText(null).Should().Be("Unknown");
        StorageInfo.HealthText((ushort)0).Should().Be("Healthy");
    }

    private static ConfigSnapshot Services(params (string Key, string State)[] items) => new()
    {
        TakenAt = DateTimeOffset.UnixEpoch,
        Items = new() { [SnapshotCategory.Service] = items.Select(i => new SnapshotItem(i.Key, i.Key, i.State)).ToList() },
    };

    [Fact]
    public void Per_user_service_copies_do_not_show_as_changes_after_a_sign_in()
    {
        var before = Services(("wpnuserservice", "Automatic"), ("wpnuserservice_5e3c1", "Automatic"), ("spooler", "Automatic"));
        var after = Services(("wpnuserservice", "Automatic"), ("wpnuserservice_a01f2", "Automatic"), ("spooler", "Disabled"));

        SystemSnapshot.Diff(before, after).Changes.Should().ContainSingle().Which.Label.Should().Be("spooler");
    }

    /// <summary>A suffix that merely looks like one, with no original beside it, is an ordinary service.</summary>
    [Fact]
    public void An_ordinary_service_with_a_number_in_its_name_is_still_compared()
    {
        var diff = SystemSnapshot.Diff(Services(("backup_2022", "Automatic")), Services(("backup_2025", "Automatic")));
        diff.Changes.Should().HaveCount(2);
    }
}

public class Hunt8ProcessTests
{
    /// <summary>The ID is right but the start time is another process's: nothing may be changed.
    /// Uses this test process with the priority it already has, so it is harmless either way.</summary>
    [Fact]
    public void Actions_refuse_when_the_id_now_belongs_to_another_process()
    {
        if (!OperatingSystem.IsWindows()) return;   // needs a real process handle
        int pid = Environment.ProcessId;
        long started = ProcessActions.StartTimeOf(pid)!.Value;

        ProcessActions.SetPriority(pid, ProcessPriority.Normal, started - 1).Message.Should().Be(ProcessActions.ReplacedUnchanged);
        ProcessActions.SetEfficiencyMode(pid, false, started - 1).Message.Should().Be(ProcessActions.ReplacedUnchanged);
        ProcessActions.Resume(pid, started - 1).Message.Should().Be(ProcessActions.ReplacedUnchanged);
        ProcessActions.SetPriority(pid, ProcessPriority.Normal, started).Success.Should().BeTrue();
    }
}

public class Hunt8StartupTests
{
    private static string TaskFor(string program) => StartupDelay.BuildTaskXml(
        new StartupDelay.DelayTaskSpec("Updater", program, "", null, 30, AllUsers: true, UserId: null));

    [Fact]
    public void A_shared_old_delay_task_belongs_to_the_entry_whose_program_it_starts()
    {
        const string cmd64 = @"""C:\Program Files\A\updater.exe"" /bg", cmd32 = @"C:\Program Files (x86)\B\updater.exe /bg";
        string xml = TaskFor(@"C:\Program Files (x86)\B\updater.exe");

        StartupDelay.LegacyTaskFitsView(StartupSource.RunMachine32, cmd32, cmd64, xml).Should().BeTrue();
        StartupDelay.LegacyTaskFitsView(StartupSource.RunMachine, cmd64, cmd32, xml).Should().BeFalse();
    }

    [Theory]
    [InlineData(@"C:\Same\updater.exe")]
    [InlineData(@"C:\Elsewhere\other.exe")]
    public void When_the_program_does_not_decide_exactly_one_entry_gets_the_task(string program)
    {
        const string cmd = @"C:\Same\updater.exe";
        StartupDelay.LegacyTaskFitsView(StartupSource.RunMachine, cmd, cmd, TaskFor(program)).Should().BeTrue();
        StartupDelay.LegacyTaskFitsView(StartupSource.RunMachine32, cmd, cmd, TaskFor(program)).Should().BeFalse();
    }

    [Fact]
    public void Without_a_namesake_the_task_stays_with_its_entry() =>
        StartupDelay.LegacyTaskFitsView(StartupSource.RunMachine32, "x.exe", null, TaskFor(@"C:\y.exe")).Should().BeTrue();

    /// <summary>Checked against the test process's own current directory, without changing it.</summary>
    [Fact]
    public void A_bare_program_name_is_not_looked_up_in_the_current_directory()
    {
        string name = $"powerx-hunt8-{Guid.NewGuid():N}.exe";
        string planted = Path.Combine(Environment.CurrentDirectory, name);
        File.WriteAllText(planted, "");
        try { StartupProvider.ResolveExe(name + " --tray").Exe.Should().BeNull(); }
        finally { File.Delete(planted); }
    }

    [Fact]
    public void The_startup_json_says_when_a_program_could_not_be_checked()
    {
        var e = new StartupEntry { Name = "Usb", Command = @"E:\a.exe", Source = StartupSource.RunUser, Enabled = true, Unavailable = true };
        using var doc = System.Text.Json.JsonDocument.Parse(CliJson.Startup(null, [(e, null)]));
        doc.RootElement.GetProperty("entries")[0].GetProperty("unavailable").GetBoolean().Should().BeTrue();
    }
}
