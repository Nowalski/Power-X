using FluentAssertions;
using PowerX.Core.Diagnostics;
using PowerX.Core.Telemetry;
using Xunit;

namespace PowerX.Core.Tests;

public class Sweep9s5Tests
{
    [Fact]
    public void Decimate_leaves_a_chart_with_room_for_every_sample_alone()
    {
        double[] data = [1, 2, 3, 4];
        ChartMath.Decimate(data, slots: 300, width: 900)
            .Should().Equal(new ChartPoint(0, 1), new ChartPoint(1, 2), new ChartPoint(2, 3), new ChartPoint(3, 4));
    }

    [Fact]
    public void Decimate_keeps_spikes_and_both_ends_on_a_narrow_chart()
    {
        var data = Enumerable.Repeat(5.0, 300).ToArray();
        data[137] = 100;
        data[^1] = 42;
        var points = ChartMath.Decimate(data, slots: 300, width: 100);

        points.Length.Should().BeLessThan(100);
        points.Max(p => p.Value).Should().Be(100);
        points[0].Slot.Should().Be(0);
        points[^1].Should().Be(new ChartPoint(299, 42));
        points.Select(p => p.Slot).Should().BeInAscendingOrder();
    }

    [Theory]
    [InlineData(-16.6, 0, 0, 0)]      // the sample after a spike fell dipped below zero
    [InlineData(116.6, 100, 100, 100)]
    [InlineData(40, 20, 80, 40)]
    [InlineData(90, 80, 20, 80)]
    public void Control_points_stay_between_their_samples(double c, double from, double to, double expected) =>
        ChartMath.ClampControl(c, from, to).Should().Be(expected);

    [Fact]
    public void Pointer_finds_the_sample_on_a_part_filled_chart()
    {
        // 11 slots, 3 samples: they sit at x = 80, 90, 100.
        ChartMath.SampleAt(100, 100, count: 3, slots: 11).Should().Be(2);
        ChartMath.SampleAt(81, 100, 3, 11).Should().Be(0);
        ChartMath.SampleAt(40, 100, 3, 11).Should().Be(-1);
        ChartMath.SampleAt(500, 100, 3, 11).Should().Be(2);
        ChartMath.SampleAt(10, 100, 0, 11).Should().Be(-1);
        ChartMath.SampleAt(10, 0, 3, 11).Should().Be(-1);
    }

    [Theory]
    [InlineData(0, "now")]
    [InlineData(40, "40 s ago")]
    [InlineData(130, "2 min 10 s ago")]
    [InlineData(120, "2 min ago")]
    [InlineData(2110, "35 min ago")]
    public void Age_reads_in_plain_words(double seconds, string expected) =>
        ChartMath.AgeText(seconds).Should().Be(expected);

    [Fact]
    public void Since_names_the_day_once_it_is_not_today()
    {
        var since = new DateTimeOffset(new DateTime(2026, 3, 4, 9, 30, 0, DateTimeKind.Local));
        ChartMath.SinceText(since, since.AddHours(1)).Should().Be(since.LocalDateTime.ToString("HH:mm"));
        ChartMath.SinceText(since, since.AddDays(2)).Should().Contain("4").And.NotBe(since.LocalDateTime.ToString("HH:mm"));
    }

    [Fact]
    public void Tiny_slices_do_not_push_the_bar_past_its_width()
    {
        double[] values = [1_000_000, 0, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1];
        var widths = ChartMath.SliceWidths(values, width: 400, gap: 1.5, min: 2);

        widths[1].Should().Be(0);
        widths.Where((_, i) => values[i] > 0).Should().OnlyContain(w => w >= 2);
        (widths.Sum() + 1.5 * (values.Count(v => v > 0) - 1)).Should().BeApproximately(400, 0.001);
    }

    [Fact]
    public void Engine_rows_keep_their_places_as_load_moves()
    {
        GpuEngineLoad[] a = [new("Copy", 60), new("3D", 10), new("OFA", 0), new("Video Decode", 0)];
        GpuEngineLoad[] b = [new("3D", 90), new("Copy", 5), new("Video Decode", 1), new("OFA", 0)];

        GpuEngineList.Pick(a).Select(e => e.Engine).Should().Equal("3D", "Copy", "Video Decode");
        GpuEngineList.Pick(b).Select(e => e.Engine).Should().Equal("3D", "Copy", "Video Decode");
    }

    [Fact]
    public void A_busy_rare_engine_still_makes_the_ten()
    {
        var engines = Enumerable.Range(0, 12).Select(i => new GpuEngineLoad($"Compute_{i}", 0))
            .Append(new GpuEngineLoad("Security", 30)).ToList();
        GpuEngineList.Pick(engines).Should().HaveCount(10).And.Contain(e => e.Engine == "Security");
    }

    [Fact]
    public void An_idle_gpu_does_not_name_a_busiest_engine()
    {
        GpuEngineList.Busiest([new("3D", 0.2), new("Copy", 0)]).Should().Be("idle");
        GpuEngineList.Busiest([new("3D", 2), new("Copy", 40)]).Should().Be("busiest: Copy");
        GpuEngineList.Busiest([]).Should().BeEmpty();
    }

    [Fact]
    public void Two_disks_of_one_model_are_told_apart()
    {
        ThermalReading R(string name, double t) =>
            new() { Name = name, Category = ThermalCategory.Disk, TemperatureC = t };

        ThermalReadings.NumberDuplicates([R("SSD 990", 40), R("WD Blue", 30), R("SSD 990", 55)])
            .Select(r => r.Name).Should().Equal("SSD 990 (1)", "WD Blue", "SSD 990 (2)");
    }

    [Theory]
    [InlineData(ThermalCategory.System, "", 60, "")]
    [InlineData(ThermalCategory.System, "", 80, "Warm")]
    [InlineData(ThermalCategory.System, "", 95, "Hot")]
    [InlineData(ThermalCategory.Disk, "SATA", 60, "Warm")]
    [InlineData(ThermalCategory.Disk, "NVMe", 60, "")]
    [InlineData(ThermalCategory.Disk, "NVMe", 80, "Hot")]
    public void Temperature_words_depend_on_the_sensor(ThermalCategory category, string detail, double c, string expected) =>
        ThermalReadings.Level(category, detail, c).Should().Be(expected);
}
