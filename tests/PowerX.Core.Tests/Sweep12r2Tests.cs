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
}
