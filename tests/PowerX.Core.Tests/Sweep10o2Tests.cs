using FluentAssertions;
using PowerX.Core.Appearance;
using PowerX.Core.Processes;
using PowerX.Core.Telemetry;
using Xunit;

namespace PowerX.Core.Tests;

/// <summary>Sleep gaps, the chart's peak, and window placement.</summary>
public class Sweep10o2Tests
{
    private const long Second = TimeSpan.TicksPerSecond;

    private static ProcessInfo P(int pid, string name, double cpu = 0, ulong memory = 0, int parent = -5) => new()
    {
        Pid = pid, ParentPid = parent, Name = name, CpuPercent = cpu, WorkingSetBytes = memory, SessionId = 1,
        ThreadCount = 1, HandleCount = 1, BasePriority = 8, PrivateBytes = memory, IoBytesPerSec = 0, HardFaultDelta = 0,
        StartTime = null, TotalProcessorTime = TimeSpan.Zero,
    };

    private static ProcessSnapshot Snap(params ProcessInfo[] processes) => new(processes, DateTimeOffset.UtcNow, processes.Length, 0);

    [Theory]
    [InlineData(2, 1, 5, false)]
    [InlineData(6, 1, 5, false)]        // the ordinary background rate
    [InlineData(11, 10, 5, false)]      // the slowest rate Settings offers
    [InlineData(16, 1, 5, true)]
    [InlineData(28800, 2, 5, true)]     // a night
    public void Only_a_real_pause_counts_as_a_gap(int elapsed, int interval, int background, bool gap) =>
        SamplingGap.IsGap(TimeSpan.FromSeconds(elapsed), TimeSpan.FromSeconds(interval), TimeSpan.FromSeconds(background)).Should().Be(gap);

    [Fact]
    public void The_first_sample_after_sleep_does_not_outweigh_the_ones_that_follow()
    {
        var h = new ActivityHistory(6, TimeSpan.FromSeconds(10));
        h.Add(Snap(P(1, "a.exe", 10)), 5 * Second);
        h.Add(Snap(P(1, "a.exe", 100)), 5000 * Second);
        h.Add(Snap(P(1, "a.exe", 0)), 5001 * Second);
        h.Add(Snap(P(1, "a.exe", 0)), 5003 * Second);
        h.At(5000 * Second)!.CpuPercent.Should().BeApproximately(25, 0.01);   // one second of four, not ten of thirteen
    }

    [Fact]
    public void The_peak_is_the_newest_of_the_highest_points()
    {
        ChartMath.Highest([]).Should().Be(-1);
        ChartMath.Highest([double.NaN]).Should().Be(-1);
        ChartMath.Highest([3, 90, double.NaN, 90, 12]).Should().Be(3);
    }

    [Theory]
    [InlineData(60)]
    [InlineData(63)]
    [InlineData(69)]
    public void A_point_of_the_hour_chart_opens_its_own_ten_seconds(int newest)
    {
        var h = new ActivityHistory(20, TimeSpan.FromSeconds(10));
        var ring = new BucketedRing(20, TimeSpan.FromSeconds(10));
        for (int s = 0; s <= newest; s++)
        {
            double cpu = s is >= 30 and < 40 ? 90 : 5;
            h.Add(Snap(P(1, "a.exe", cpu)), s * Second);
            ring.Add(cpu, s * Second);
        }
        var points = ring.ToArray();
        double back = ring.SecondsBack(points.Length - 1 - ChartMath.Highest(points));
        long ticks = h.Newest(averaged: true) - (long)(back * Second);
        ticks.Should().Be(30 * Second);
        h.At(ticks)!.CpuPercent.Should().BeApproximately(90, 0.01);
    }

    [Fact]
    public void A_marked_moment_stays_on_its_sample_until_it_leaves_the_chart()
    {
        double[] ages = [0, 2, 4, 9, 14, 600];   // slower in the background, then a night's sleep
        int Back(double seconds) => ChartMath.PlacesBack(seconds, ages.Length, i => ages[i]);
        Back(0).Should().Be(0);
        Back(4).Should().Be(2);
        Back(8.9).Should().Be(3);
        Back(600).Should().Be(5);
        Back(601).Should().Be(-1);
        ChartMath.PlacesBack(0, 0, _ => 0).Should().Be(-1);
        ChartMath.PlacesBack(0, 1, _ => 0).Should().Be(0);
    }

    [Fact]
    public void A_window_that_still_fits_opens_where_it_was()
    {
        WindowFit.Place(100, 50, 1200, 800, 0, 0, 1920, 1040, true).Should().Be((100, 50, 1200, 800));
        // Hanging off the left display onto the right one: the end of its title bar can be seen.
        WindowFit.Place(1500, 50, 1200, 800, 0, 0, 1920, 1040, true).Should().Be((1500, 50, 1200, 800));
    }

    [Fact]
    public void After_a_lower_resolution_the_close_button_is_on_the_screen()
    {
        WindowFit.Place(1300, 60, 1200, 800, 0, 0, 1920, 1040, false).Should().Be((720, 60, 1200, 800));
        WindowFit.Place(400, 200, 2400, 1300, 0, 0, 1920, 1040, false).Should().Be((0, 0, 1920, 1040));
        // A display left of the main one has negative coordinates.
        WindowFit.Place(-700, 10, 1000, 700, -1920, 0, 1920, 1040, false).Should().Be((-1000, 10, 1000, 700));
    }

    [Fact]
    public void Gpu_use_of_one_process_is_its_busiest_engine_and_zero_when_unknown()
    {
        var usage = new GpuProcessUsage();
        usage.Add(4, new(1, 0, 0), 30);
        usage.Add(4, new(1, 0, 1), 45);
        usage.Add(5, new(1, 0, 0), 120);
        usage.Of(4).Should().Be(45);
        usage.Of(5).Should().Be(100);
        usage.Of(6).Should().Be(0);
    }
}
