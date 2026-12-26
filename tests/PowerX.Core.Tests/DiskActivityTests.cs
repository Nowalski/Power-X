using FluentAssertions;
using PowerX.Core.Interop;
using PowerX.Core.Telemetry;
using Xunit;

namespace PowerX.Core.Tests;

public class DiskActivityTests
{
    [Fact]
    public void New_and_unchanged_counter_values_are_both_readings()
    {
        Pdh.HasReading(0, 0).Should().BeTrue();
        Pdh.HasReading(1, 12.5).Should().BeTrue();
        Pdh.HasReading(0xC0000BC6, 0).Should().BeFalse();
        Pdh.HasReading(0, double.NaN).Should().BeFalse();
    }

    [Fact]
    public void Missing_counters_are_not_zero_or_part_of_a_total()
    {
        var disks = DiskMetricsProvider.Combine(
            [("0", 92), ("1", 100)], [("0", 1000)], [("0", 0), ("1", 0)], [], [("1", 0)]);
        disks[0].QueueLength.Should().BeNull();
        disks[1].QueueLength.Should().Be(0);
        disks[1].ReadBytesPerSec.Should().BeNull();
        var all = new DiskMetrics(disks, default);
        all.ReadBytesPerSec.Should().BeNull();
        all.WriteBytesPerSec.Should().Be(0);
    }

    [Fact]
    public void Each_card_has_both_ranges_and_drops_both_when_its_disk_goes_away()
    {
        var history = new DiskActivityHistory(2, 360, TimeSpan.FromSeconds(10));
        var disks = DiskMetricsProvider.Combine([("0", 90), ("1", 50)], [], [], [], []);
        history.Add(disks, 0);
        history.Add([disks[0] with { ActivePercent = 30 }, disks[1]], 2_000);
        history.Add(disks, 10_000);
        var first = history.For(0)!;
        first.Recent.ToArray().Should().Equal(30, 10);
        first.Hour.ToArray().Should().Equal(20, 10);
        first.Hour.SecondsBack(1).Should().Be(10);
        first.Recent.SecondsBack(1).Should().Be(8);
        history.For(1)!.Hour.ToArray().Should().Equal(50, 50);
        history.Add([disks[1]], 12_000);
        history.Add([disks[1]], 14_000);
        history.For(0).Should().BeSameAs(first);
        history.Add([disks[1]], 16_000);
        history.For(0).Should().BeNull();
        history.Add(disks, 18_000);
        history.For(0)!.Hour.ToArray().Should().Equal(10);
        history.For(0)!.Recent.ToArray().Should().Equal(10);
    }
}
