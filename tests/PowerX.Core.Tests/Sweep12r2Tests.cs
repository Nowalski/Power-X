using System.Text.Json;
using FluentAssertions;
using PowerX.Cli;
using PowerX.Core.Diagnostics;
using PowerX.Core.Processes;
using PowerX.Core.Startup;
using PowerX.Core.Telemetry;
using PowerX.Core.Tweaks;
using Xunit;

namespace PowerX.Core.Tests;

public class Sweep12r2Tests
{
    // ---- GPU

    private static readonly GpuAdapter CardA = new() { Name = "A", Luid = 1 }, CardB = new() { Name = "B", Luid = 2 };
    private static Dictionary<long, Dictionary<string, double>> Engines(long luid, double load) =>
        new() { [luid] = new Dictionary<string, double> { ["3D"] = load } };

    [Fact]
    public void A_gpu_without_engine_counters_is_unavailable_not_idle() =>
        GpuMetricsProvider.Reading([CardA], new Dictionary<long, Dictionary<string, double>>(),
            new Dictionary<long, ulong> { [1] = 5 }, new Dictionary<long, ulong>(), null).Should().BeNull();

    [Fact]
    public void An_adapter_without_any_counter_is_left_out_but_an_idle_one_stays()
    {
        var none = new Dictionary<long, ulong>();
        GpuMetricsProvider.Reading([CardA, CardB], Engines(1, 40), none, none, null)!
            .Adapters.Should().ContainSingle().Which.Name.Should().Be("A");
        var both = GpuMetricsProvider.Reading([CardA, CardB], Engines(1, 40), new Dictionary<long, ulong> { [2] = 7 }, none, null)!;
        both.UtilizationPercent.Should().Be(40);
        both.Adapters.Select(a => (a.Name, a.UtilizationPercent)).Should().Equal(("A", 40d), ("B", 0d));
    }

    // ---- hardware

    [Theory]
    [InlineData(14, "Virtual")]
    [InlineData(15, "File-backed virtual")]
    [InlineData(16, "Storage Spaces")]
    [InlineData(17, "NVMe")]
    [InlineData(19, "UFS")]
    [InlineData(0, "Unknown")]
    public void Bus_types_have_names(int bus, string name) => StorageInfo.BusName(bus).Should().Be(name);

    [Fact]
    public void Only_the_fastest_class_of_three_counts_as_performance_cores()
    {
        CpuInfo.SplitCores([2, 2, 1, 1, 1, 1, 0, 0]).Should().Be((2, 6));
        CpuInfo.SplitCores([1, 1, 0, 0, 0]).Should().Be((2, 3));
        CpuInfo.SplitCores([0, 0, 0]).Should().Be((0, 0));
        CpuInfo.SplitCores([]).Should().Be((0, 0));
    }

    [Fact]
    public void A_memory_field_that_does_not_fit_reads_as_unknown()
    {
        MemoryHardware.ToInt(uint.MaxValue).Should().Be(0);
        MemoryHardware.ToInt(null).Should().Be(0);
        MemoryHardware.ToInt((ushort)6000).Should().Be(6000);
    }

    // ---- system report

    [Fact]
    public void The_report_says_when_tweak_states_could_not_be_read()
    {
        var defs = TweakCatalog.Default.Take(3).ToList();
        var none = new Dictionary<string, DateTimeOffset>();
        TweakStatus S(int i, TweakState state) => new(defs[i], state, null);

        SystemReport.AppliedTweaks([S(0, TweakState.Default)], none).Should().Be("None.");
        SystemReport.AppliedTweaks([S(0, TweakState.Default), S(1, TweakState.Unknown)], none)
            .Should().NotContain("None.").And.Contain("1 tweak could not be read");
        SystemReport.AppliedTweaks([S(0, TweakState.Applied), S(1, TweakState.Unknown), S(2, TweakState.Unknown)], none)
            .Should().Contain(defs[0].Id).And.Contain("2 tweaks could not be read");
    }

    [Fact]
    public void The_report_says_when_a_log_was_counted_only_in_part()
    {
        var text = SystemReport.EventSummary(
            new Dictionary<string, (int, DateTimeOffset)> { ["System  X  id 1"] = (4000, DateTimeOffset.UtcNow) },
            [SystemReport.CapNote("System")], TimeSpan.FromDays(7));
        text.Should().Contain("4000x").And.Contain("newest 4,000");
    }

    // ---- files in use

    [Fact]
    public void A_folder_that_cannot_be_opened_is_counted()
    {
        string dir = Directory.CreateTempSubdirectory("powerx-r2").FullName, shut = Path.Combine(dir, "shut");
        Directory.CreateDirectory(shut);
        File.WriteAllText(Path.Combine(dir, "a"), "");
        File.WriteAllText(Path.Combine(shut, "b"), "");
        Action open = Shut(shut);
        try
        {
            bool closed;
            try { closed = Directory.GetFiles(shut) is null; } catch (UnauthorizedAccessException) { closed = true; }
            if (!closed) return;   // root on Linux opens everything

            var (files, capped) = FileLocks.FilesIn(dir, 10, out int notOpened);
            files.Should().Equal(Path.Combine(dir, "a"));
            capped.Should().BeFalse();
            notOpened.Should().Be(1);
            FileLocks.FilesIn(shut, 10, out notOpened).Files.Should().BeEmpty();
            notOpened.Should().Be(1);
        }
        finally { open(); Directory.Delete(dir, true); }
    }

    /// <summary>Takes the right to list a folder of this test away; the result gives it back.</summary>
    private static Action Shut(string folder)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(folder, UnixFileMode.None);
            return () => File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        var info = new DirectoryInfo(folder);
        var me = System.Security.Principal.WindowsIdentity.GetCurrent().User!;
        var deny = new System.Security.AccessControl.FileSystemAccessRule(me,
            System.Security.AccessControl.FileSystemRights.ListDirectory, System.Security.AccessControl.AccessControlType.Deny);
        void Set(bool on)
        {
            var acl = info.GetAccessControl();
            if (on) acl.AddAccessRule(deny); else acl.RemoveAccessRule(deny);
            info.SetAccessControl(acl);
        }
        Set(true);
        return () => Set(false);
    }

    // ---- restore points

    [Fact]
    public void Creating_a_point_turns_system_protection_on_when_it_is_off()
    {
        var codes = new Queue<uint>([1058, 1058, 0]);
        int enabled = 0, waits = 0;
        var r = SystemRestore.CreateWith(codes.Dequeue, () => { enabled++; return ActionResult.Ok; }, () => waits++);
        r.Success.Should().BeTrue();
        r.Message.Should().Contain("is now on");
        (enabled, waits).Should().Be((1, 2));
    }

    [Fact]
    public void System_protection_is_left_alone_when_it_is_on_or_the_point_fails_otherwise()
    {
        static ActionResult Never() => throw new InvalidOperationException("must not be called");
        SystemRestore.CreateWith(() => 0, Never, () => Never()).Should().Be(ActionResult.Ok);
        SystemRestore.CreateWith(() => 5, Never, () => Never()).Message.Should().Contain("code 5");
    }

    [Fact]
    public void A_point_that_cannot_be_made_says_system_protection_is_off()
    {
        SystemRestore.CreateWith(() => 1058, () => ActionResult.Fail("why"), () => { })
            .Should().Be(ActionResult.Fail("System Protection is off and could not be turned on. why"));
        int tries = 0;
        var r = SystemRestore.CreateWith(() => { tries++; return 1058; }, () => ActionResult.Ok, () => { });
        r.Success.Should().BeFalse();
        r.Message.Should().StartWith("System Protection is off and could not be turned on.");
        tries.Should().Be(6);
    }

    // ---- antivirus

    [Fact]
    public void Another_antivirus_is_named_when_defender_gives_no_status()
    {
        var s = Defender.NoStatus("Contoso AV", "x");
        s.Mode.Should().Be(DefenderMode.NotAvailable);
        s.OtherAntivirus.Should().Be("Contoso AV");
        s.Detail.Should().Contain("Contoso AV");
        s.Unprotected.Should().BeFalse();
        Defender.NoStatus(null, "x").Detail.Should().Be("x");
    }

    // ---- snapshots

    [Theory]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(null, false, false)]
    public void Tasks_are_not_compared_between_an_administrator_and_a_normal_snapshot(bool? before, bool? after, bool skipped)
    {
        static ConfigSnapshot Snap(bool? elevated, params string[] tasks) => new()
        {
            TakenAt = DateTimeOffset.UnixEpoch, Elevated = elevated,
            Items = new() { [SnapshotCategory.ScheduledTask] = tasks.Select(t => new SnapshotItem(t, t, "enabled")).ToList() },
        };
        var diff = SystemSnapshot.Diff(Snap(before, "a", "b"), Snap(after, "a"));
        diff.Any.Should().Be(!skipped);
        diff.NotCompared.Contains(SnapshotCategory.ScheduledTask).Should().Be(skipped);
    }

    // ---- CLI --json

    [Fact]
    public void Startup_json_says_which_entries_start_later()
    {
        var e = new StartupEntry { Name = "A", Command = "a.exe", Source = StartupSource.RunUser, Enabled = false };
        JsonElement Delayed(Func<StartupEntry, bool>? f) =>
            JsonDocument.Parse(CliJson.Startup(null, [(e, null)], f)).RootElement.GetProperty("entries")[0].GetProperty("delayed");
        Delayed(_ => true).GetBoolean().Should().BeTrue();
        Delayed(_ => false).GetBoolean().Should().BeFalse();
        Delayed(null).ValueKind.Should().Be(JsonValueKind.Null);
    }

    [Fact]
    public void Sleep_and_events_json_say_what_could_not_be_read()
    {
        var sleep = JsonDocument.Parse(CliJson.Sleep(new SleepWakeReport { TimersRead = false, DevicesRead = false, WakesRead = false, MoreWakes = true })).RootElement;
        foreach (var name in new[] { "wakeTimersRead", "wakeArmedDevicesRead", "recentWakesRead" })
            sleep.GetProperty(name).GetBoolean().Should().BeFalse();
        sleep.GetProperty("moreWakes").GetBoolean().Should().BeTrue();

        var events = JsonDocument.Parse(CliJson.Events(TimeSpan.FromDays(1), false, [], ["System"], ["Application"])).RootElement;
        events.GetProperty("unreadableLogs")[0].GetString().Should().Be("System");
        events.GetProperty("cappedLogs")[0].GetString().Should().Be("Application");
    }

    [Fact]
    public void Status_json_gives_null_for_what_was_not_measured()
    {
        var info = new SystemInfo
        {
            WindowsEdition = "Windows 11 Pro", DisplayVersion = "25H2", Build = 26200, UpdateBuildRevision = 1, Architecture = "x64",
            CpuName = "Cpu", LogicalProcessors = 8, TotalPhysicalMemory = 1024, MachineName = "PC", IsElevated = false,
        };
        var empty = JsonDocument.Parse(CliJson.Status(info, null, null, null, null, null)).RootElement;
        empty.GetProperty("system").GetProperty("build").GetString().Should().Be("26200.1");
        foreach (var part in new[] { "cpu", "memory", "disks", "gpu", "network" })
            empty.GetProperty(part).ValueKind.Should().Be(JsonValueKind.Null);

        var disk = new DiskMetrics([new DiskUsage
        {
            Number = 0, Drives = "C:", ActivePercent = 12.34, ReadBytesPerSec = 10, WriteBytesPerSec = null, ResponseMs = null, QueueLength = null,
        }], DateTimeOffset.UtcNow);
        var d = JsonDocument.Parse(CliJson.Status(info, null, null, disk, null, null)).RootElement.GetProperty("disks")[0];
        d.GetProperty("activePercent").GetDouble().Should().Be(12.3);
        d.GetProperty("readBytesPerSec").GetDouble().Should().Be(10);
        d.GetProperty("writeBytesPerSec").ValueKind.Should().Be(JsonValueKind.Null);
    }
}
