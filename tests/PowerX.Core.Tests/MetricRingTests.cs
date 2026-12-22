using FluentAssertions;
using PowerX.Core.Telemetry;
using Xunit;

namespace PowerX.Core.Tests;

public class MetricRingTests
{
    [Fact]
    public void Overwrites_oldest_when_full_and_stays_bounded()
    {
        var ring = new MetricRing(3);
        for (int i = 1; i <= 5; i++) ring.Add(i);
        ring.Count.Should().Be(3);
        ring.ToArray().Should().Equal(3, 4, 5);
        ring.Latest.Should().Be(5);
        ring.Max().Should().Be(5);
    }

    [Fact]
    public void Partial_fill_reports_only_real_samples()
    {
        var ring = new MetricRing(10);
        ring.Add(20);
        ring.Add(40);
        ring.Count.Should().Be(2);
        ring.Average().Should().Be(30);
        ring.ToArray().Should().Equal(20, 40);
    }

    [Fact]
    public void Zero_capacity_is_rejected()
    {
        var act = () => new MetricRing(0);
        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void The_age_of_a_sample_is_measured_across_gaps()
    {
        var ring = new MetricRing(3);
        ring.SecondsBack(0).Should().Be(0);
        ring.Add(1, 0);
        ring.Add(2, 1_000);
        ring.Add(3, 2_000);
        ring.Add(4, 602_000);   // the PC slept for ten minutes
        ring.SecondsBack(0).Should().Be(0);
        ring.SecondsBack(1).Should().Be(600);
        ring.SecondsBack(2).Should().Be(601);
        ring.SecondsBack(9).Should().Be(601, "nothing older is kept");
    }

    [Fact]
    public void The_hour_view_measures_the_age_of_its_buckets_too()
    {
        long s = TimeSpan.TicksPerSecond;
        var ring = new BucketedRing(10, TimeSpan.FromSeconds(10));
        ring.SecondsBack(1).Should().Be(0);
        ring.Add(1, 0);
        ring.Add(2, 10 * s);
        ring.Add(3, 700 * s);
        ring.ToArray().Should().Equal(1, 2, 3);
        ring.SecondsBack(0).Should().Be(0);
        ring.SecondsBack(1).Should().Be(690);
        ring.SecondsBack(2).Should().Be(700);
    }
}
