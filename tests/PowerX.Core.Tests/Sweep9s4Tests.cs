using FluentAssertions;
using PowerX.Core.Diagnostics;
using PowerX.Core.Tweaks;
using Xunit;

namespace PowerX.Core.Tests;

public class Sweep9s4Tests
{
    [Fact]
    public void A_name_blocked_for_both_ip_versions_counts_once()
    {
        var report = HostsFile.Analyze("hosts", "0.0.0.0 virustotal.com\n:: virustotal.com\n");

        var item = HealthCheck.HostsItems(report).Should().ContainSingle().Subject;

        item.Title.Should().Be("The hosts file blocks a security service");
    }

    [Fact]
    public void A_check_that_cannot_run_is_not_reported_as_passed()
    {
        var unreadable = new HostsReport { Path = "hosts", Readable = false, Error = "Access denied." };

        HealthCheck.Safe(() => HealthCheck.HostsItems(unreadable)).Should().BeNull();
        HealthCheck.Safe(() => []).Should().BeEmpty();
    }

    [Fact]
    public void A_crash_count_that_hit_the_scan_limit_says_or_more()
    {
        HealthCheck.CrashesItem(20, 20)!.Title.Should().StartWith("20 or more crashes");
        HealthCheck.CrashesItem(3, 20)!.Title.Should().StartWith("3 crashes");
    }

    [Theory]
    [InlineData(TweakState.Default, true)]
    [InlineData(TweakState.Custom, true)]
    [InlineData(TweakState.Unknown, false)]
    [InlineData(TweakState.Applied, false)]
    [InlineData(TweakState.NotApplicable, false)]
    public void Home_and_health_check_agree_on_what_is_outstanding(TweakState state, bool expected)
        => HealthCheck.IsOutstanding(state).Should().Be(expected);

    [Fact]
    public void Report_memory_line_leaves_out_what_is_unknown()
    {
        var m = new MemoryHardware { TotalPhysicalBytes = 8UL << 30, SlotsTotal = 0, MaxCapacityBytes = 0 };

        SystemReport.MemoryLine(m).Should().NotContain("Unknown").And.NotContain("0/0").And.NotContain("MT/s");
    }

    [Fact]
    public void Report_does_not_say_no_errors_when_a_log_could_not_be_read()
    {
        var none = new Dictionary<string, (int n, DateTimeOffset last)>();

        SystemReport.EventSummary(none, ["Could not read the System log: denied"], TimeSpan.FromDays(7))
            .Should().NotContain("No errors").And.Contain("Could not read");
        SystemReport.EventSummary(none, [], TimeSpan.FromDays(7)).Should().Contain("No errors");
    }

    [Fact]
    public void An_existing_variable_is_found_whatever_the_case_of_the_name()
    {
        EnvVar[] all = [new("Path", "a", Machine: false), new("TEMP", "b", Machine: true)];

        EnvironmentVariables.Find(all, " path ", machine: false)!.Name.Should().Be("Path");
        EnvironmentVariables.Find(all, "path", machine: true).Should().BeNull();
    }

    [Fact]
    public void Plans_beyond_the_four_are_listed_by_themselves()
    {
        PowerPlan[] plans =
        [
            new(PowerPlans.Balanced, "Balanced", false),
            new(PowerPlans.PowerXUltimatePerformance, "Ultimate Performance", false),
            new(Guid.Parse("11111111-2222-3333-4444-555555555555"), "Dell Optimized", true),
        ];

        PowerPlans.Others(plans).Should().ContainSingle(p => p.Name == "Dell Optimized");
    }
}
