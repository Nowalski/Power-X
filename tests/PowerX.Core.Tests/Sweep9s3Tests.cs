using FluentAssertions;
using PowerX.Core.Diagnostics;
using PowerX.Core.Telemetry;
using Xunit;

namespace PowerX.Core.Tests;

public class Sweep9DiagnosticsTests
{
    // "echo Y| chkdsk" answered an English prompt, so nothing was scheduled on a German PC.
    [Fact]
    public void The_disk_check_is_scheduled_without_answering_a_prompt()
    {
        var job = CommandRunner.Jobs.Single(j => j.Title.StartsWith("Schedule a full check", StringComparison.Ordinal));
        job.Destructive.Should().BeTrue();
        var step = job.Steps.Should().ContainSingle().Subject;
        step.InProcess.Should().NotBeNull();
        step.Arguments.Should().NotContain("echo");
    }

    [Theory]
    [InlineData(0u, 0)]
    [InlineData(1u, 3010)]
    [InlineData(2u, 1)]
    [InlineData(5u, 1)]
    public void The_disk_check_result_becomes_the_right_exit_code(uint wmi, int exit) =>
        CommandRunner.ScheduleDiskCheckResult("C:", wmi, _ => { }).Should().Be(exit);

    [Fact]
    public void The_line_an_unelevated_read_gets_is_not_an_exclusion()
    {
        Defender.CountExclusions(["N/A: Must be an administrator to view exclusions"]).Should().Be(0);
        Defender.CountExclusions([@"C:\Games", ".iso"]).Should().Be(2);
    }

    [Fact]
    public void Scan_exit_code_2_is_explained() =>
        Defender.ScanEndLine(2).Should().Contain("needs your attention");

    [Fact]
    public void Intels_1968_date_does_not_make_a_driver_old()
    {
        var chipset = new DriverEntry
        {
            Device = "Intel(R) SMBus", Version = "10.1.1.38", Provider = "Intel",
            Date = new DateTimeOffset(1968, 7, 18, 0, 0, 0, TimeSpan.Zero),
        };
        chipset.Age.Should().Be(DriverAge.Unknown);
        chipset.AgeYears.Should().Be(0);
        (chipset with { Date = new DateTimeOffset(2015, 1, 1, 0, 0, 0, TimeSpan.Zero) }).Age.Should().Be(DriverAge.VeryOld);
    }

    [Fact]
    public void A_firewall_read_that_failed_is_not_an_empty_list()
    {
        FirewallRules.Reading([], 0, "access denied").Quality.Should().Be(ProviderQuality.Unavailable);
        FirewallRules.Reading([], 3, null).Quality.Should().Be(ProviderQuality.Approximate);
        FirewallRules.Reading([], 0, null).Quality.Should().Be(ProviderQuality.Reliable);
    }

    [Theory]
    [InlineData("3389", 3389, true)]
    [InlineData("135,445", 445, true)]
    [InlineData("5000-5010", 5005, true)]
    [InlineData("5000-5010", 5011, false)]
    [InlineData("RPC", 135, false)]
    [InlineData("*", 80, false)]
    [InlineData("", 80, false)]
    public void A_rule_is_found_by_its_port(string ports, int port, bool found)
    {
        var rule = new FirewallRule { Name = "r", Direction = FwDirection.In, Action = FwAction.Allow, Enabled = true, LocalPorts = ports };
        rule.NamesPort(port).Should().Be(found);
    }

    [Fact]
    public void Event_log_gaps_are_said()
    {
        new EventReading([]).Note.Should().BeNull();
        new EventReading([]) { Unreadable = ["System"] }.Note.Should().Contain("System log could not be read");
        new EventReading([]) { Capped = ["Application", "System"] }.Note.Should().Contain("newest").And.Contain("Application and System logs");
    }
}
