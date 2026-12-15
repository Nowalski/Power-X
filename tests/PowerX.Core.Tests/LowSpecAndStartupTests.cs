using FluentAssertions;
using PowerX.Core.Diagnostics;
using PowerX.Core.Startup;
using PowerX.Core.Tweaks;
using Xunit;

namespace PowerX.Core.Tests;

public class LowSpecAdvisorTests
{
    private const ulong GiB = 1024UL * 1024 * 1024;

    private static HardwareSignals Hw(ulong ram = 16 * GiB, int cpus = 8, bool hdd = false)
        => new() { TotalPhysicalBytes = ram, LogicalProcessors = cpus, OnlyHardDrives = hdd };

    private static Dictionary<string, TweakState> States(TweakState state)
    {
        var d = Profiles.All.Single(p => p.Id == LowSpecAdvisor.ProfileId).TweakIds.ToDictionary(id => id, _ => state);
        d[LowSpecAdvisor.SearchIndexingTweakId] = state;
        return d;
    }

    [Fact]
    public void Mid_range_pc_is_not_low_spec()
    {
        LowSpecAdvisor.Reasons(Hw()).Should().BeEmpty();
        LowSpecAdvisor.Reasons(Hw(ram: 8 * GiB, cpus: 4)).Should().BeEmpty();
        LowSpecAdvisor.Suggest(Hw(), States(TweakState.Default)).Should().BeNull();
    }

    [Fact]
    public void Unknown_signals_never_trigger()
        => LowSpecAdvisor.Reasons(Hw(ram: 0, cpus: 0)).Should().BeEmpty();

    [Fact]
    public void Four_gb_class_machine_is_low_spec_even_with_reserved_memory()
    {
        var reasons = LowSpecAdvisor.Reasons(Hw(ram: 3 * GiB + 800UL * 1024 * 1024));
        reasons.Should().ContainSingle().Which.Should().EndWith("GB of memory");
    }

    [Fact]
    public void Two_thread_cpu_and_hard_drive_are_reasons()
    {
        LowSpecAdvisor.Reasons(Hw(cpus: 2, hdd: true)).Should().HaveCount(2);
        LowSpecAdvisor.Reasons(Hw(cpus: 1)).Should().ContainSingle().Which.Should().Be("1 logical processor");
    }

    [Fact]
    public void Suggests_potato_mode_with_pending_count_and_points_at_tweaks()
    {
        var r = LowSpecAdvisor.Suggest(Hw(ram: 4 * GiB), States(TweakState.Default));
        r.Should().NotBeNull();
        r!.Impact.Should().Be(RecommendationImpact.Low);
        r.NavigateTag.Should().Be("tweaks");
        int count = Profiles.All.Single(p => p.Id == "lowspec").TweakIds.Count;
        r.Detail.Should().Contain($"{count} of its {count} changes");
        r.Detail.Should().NotContain("Search indexing", "the PC is not on a hard drive");
    }

    [Fact]
    public void Nothing_when_potato_mode_is_already_applied()
        => LowSpecAdvisor.Suggest(Hw(ram: 4 * GiB), States(TweakState.Applied)).Should().BeNull();

    [Fact]
    public void Not_applicable_tweaks_are_not_counted()
    {
        var states = States(TweakState.Applied);
        states["start.disable-recommendations"] = TweakState.NotApplicable;
        LowSpecAdvisor.Suggest(Hw(cpus: 2), states).Should().BeNull();
    }

    [Fact]
    public void Hard_drive_mentions_search_indexing_while_it_is_on()
    {
        var states = States(TweakState.Applied);
        states[LowSpecAdvisor.SearchIndexingTweakId] = TweakState.Default;
        var r = LowSpecAdvisor.Suggest(Hw(hdd: true), states);
        r.Should().NotBeNull();
        r!.Title.Should().Contain("hard drive");
        r.Detail.Should().Contain("Search indexing");
    }

    [Fact]
    public void Only_hard_drives_ignores_usb_and_refuses_unknown_media()
    {
        static PhysicalDiskInfo Disk(string media, string bus = "SATA")
            => new() { Name = "d", MediaType = media, BusType = bus, SizeBytes = 1, Health = "Healthy" };

        LowSpecAdvisor.OnlyHardDrives([Disk("HDD"), Disk("SSD", "USB")]).Should().BeTrue();
        LowSpecAdvisor.OnlyHardDrives([Disk("HDD"), Disk("SSD", "NVMe")]).Should().BeFalse();
        LowSpecAdvisor.OnlyHardDrives([Disk("HDD"), Disk("Unknown")]).Should().BeFalse();
        LowSpecAdvisor.OnlyHardDrives([Disk("HDD", "USB")]).Should().BeFalse();
        LowSpecAdvisor.OnlyHardDrives([]).Should().BeFalse();
    }

    [Fact]
    public void Suggestion_only_names_tweaks_that_exist_in_the_catalog()
    {
        TweakCatalog.Default.Select(d => d.Id).Should().Contain(LowSpecAdvisor.SearchIndexingTweakId);
        Profiles.All.Should().Contain(p => p.Id == LowSpecAdvisor.ProfileId);
    }
}

public class RestoreProtectionCheckTests
{
    [Fact]
    public void Off_with_a_configuration_is_reported_and_points_at_tools()
    {
        var r = HealthCheck.RestoreProtectionItem(configured: true, enabled: false);
        r.Should().NotBeNull();
        r!.Impact.Should().Be(RecommendationImpact.Medium);
        r.NavigateTag.Should().Be("tools");
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void Nothing_when_on_or_when_system_restore_does_not_exist(bool configured, bool enabled)
        => HealthCheck.RestoreProtectionItem(configured, enabled).Should().BeNull();
}

public class StartupBootMatchTests
{
    private static BootItem Item(string name, string? path = null, int degradation = 1500) => new()
    {
        Name = name, Path = path, Kind = BootItemKind.App,
        TotalMs = degradation + 100, DegradationMs = degradation, When = DateTimeOffset.Now,
    };

    private static StartupEntry Entry(string name, string? exe = null, string? publisher = null) => new()
    {
        Name = name, Command = exe ?? name, Source = StartupSource.RunUser, Enabled = true,
        ExecutablePath = exe, Publisher = publisher,
    };

    [Fact]
    public void Matches_on_file_name_then_entry_name_then_publisher()
    {
        // Path.Combine so the directory separator is right on whichever OS runs the test.
        BootItem[] items = [Item("Contoso Sync", Path.Combine("Program Files", "Contoso", "sync.exe")), Item("Fabrikam Ltd")];

        BootPerformance.MatchEntry(items, Entry("Whatever", Path.Combine("Other", "SYNC.EXE")))!.Name.Should().Be("Contoso Sync");
        BootPerformance.MatchEntry(items, Entry("contoso sync"))!.Name.Should().Be("Contoso Sync");
        BootPerformance.MatchEntry(items, Entry("Helper", publisher: "Fabrikam Ltd"))!.Name.Should().Be("Fabrikam Ltd");
        BootPerformance.MatchEntry(items, Entry("Unrelated", Path.Combine("x", "y.exe"))).Should().BeNull();
    }

    [Fact]
    public void No_items_means_no_match()
        => BootPerformance.MatchEntry([], Entry("Anything")).Should().BeNull();
}
