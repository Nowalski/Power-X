using FluentAssertions;
using PowerX.Core.Appearance;
using PowerX.Core.Telemetry;
using Xunit;

namespace PowerX.Core.Tests;

/// <summary>Live data, palette matching and window frame helpers.</summary>
public class Sweep9O2Tests
{
    private static NetworkInterfaceMetrics Nic(string name, double down, double up, bool isUp = true, bool hardware = true) => new()
    {
        Name = name, Description = name, Type = "Ethernet", IsUp = isUp, IsHardware = hardware, LinkSpeedBps = 0,
        SendBytesPerSec = up, ReceiveBytesPerSec = down, TotalBytesSent = 0, TotalBytesReceived = 0, MacAddress = "",
    };

    [Fact]
    public void Traffic_through_a_vpn_or_virtual_switch_is_counted_once()
    {
        var m = new NetworkMetrics([Nic("Wi-Fi", 1000, 100), Nic("WireGuard", 950, 90, hardware: false)], DateTimeOffset.UtcNow);
        m.TotalReceiveBytesPerSec.Should().Be(1000);
        m.TotalSendBytesPerSec.Should().Be(100);
    }

    [Fact]
    public void Two_real_cards_add_up_and_virtual_ones_count_when_nothing_else_is_up()
    {
        new NetworkMetrics([Nic("Ethernet", 10, 1), Nic("Wi-Fi", 5, 2)], DateTimeOffset.UtcNow).TotalReceiveBytesPerSec.Should().Be(15);
        new NetworkMetrics([Nic("Ethernet", 10, 1, isUp: false), Nic("vEthernet", 7, 3, hardware: false)], DateTimeOffset.UtcNow)
            .TotalReceiveBytesPerSec.Should().Be(7);
    }

    [Fact]
    public void Rate_survives_a_reset_counter_and_no_time_between_samples()
    {
        NetworkMetricsProvider.Rate(1000, 5000, TimeSpan.FromSeconds(2)).Should().Be(2000);
        NetworkMetricsProvider.Rate(5000, 10, TimeSpan.FromSeconds(2)).Should().Be(0);
        NetworkMetricsProvider.Rate(0, 5000, TimeSpan.Zero).Should().Be(0);
    }

    [Fact]
    public void An_unplugged_gpu_causes_one_rebuild_and_a_sleeping_one_does_not_repeat_it()
    {
        var policy = new AdapterRefreshPolicy(TimeSpan.FromSeconds(30));
        HashSet<long> known = [1, 2], both = [1, 2], only1 = [1];
        policy.ShouldRefresh(both, known, 0, both).Should().BeFalse();
        policy.ShouldRefresh(only1, known, 1_000, only1).Should().BeTrue("adapter 2 has no counter any more");

        // Windows still lists it: switched off, not removed.
        policy.Refreshed(only1, known, 1_000, only1);
        policy.ShouldRefresh(only1, known, 100_000, only1).Should().BeFalse();

        // It comes back, and is then really unplugged.
        policy.ShouldRefresh(both, known, 200_000, both).Should().BeFalse();
        policy.ShouldRefresh(only1, known, 300_000, only1).Should().BeTrue();
    }

    [Fact]
    public void No_gpu_counters_at_all_does_not_mean_every_gpu_was_removed() =>
        new AdapterRefreshPolicy(TimeSpan.Zero).ShouldRefresh([], new HashSet<long> { 1 }, 0, new HashSet<long>()).Should().BeFalse();

    [Theory]
    [InlineData("PowerX-KernelNetwork", true)]        // the fixed name of older versions
    [InlineData("PowerX-KernelNetwork-10", true)]     // our own ID, from an earlier process
    [InlineData("PowerX-KernelNetwork-20", false)]    // another PowerX window that is open
    [InlineData("PowerX-KernelNetwork-30", true)]     // one that crashed
    [InlineData("PowerX-KernelNetwork-x", false)]
    [InlineData("NT Kernel Logger", false)]
    public void Only_sessions_of_dead_PowerX_processes_are_stopped(string name, bool leftover) =>
        NetworkUsageEtw.IsLeftover(name, ownPid: 10, pid => pid == 20).Should().Be(leftover);

    [Theory]
    [InlineData("go to cpu")]
    [InlineData("Go to CPU")]
    [InlineData("go to")]
    [InlineData("go")]
    [InlineData("cpu")]
    public void Typing_what_the_palette_shows_finds_it(string query) =>
        PaletteMatch.Score(query, "Go to CPU", "Page processor cores").Should().BePositive();

    [Fact]
    public void Go_to_still_narrows_to_the_page_named()
    {
        PaletteMatch.Score("go to cpu", "Go to Memory", "Page ram").Should().Be(0);
        PaletteMatch.Score("to", "Go to CPU", "Page processor cores").Should().Be(0);
    }

    [Fact]
    public void Back_and_forward_walk_the_visited_pages()
    {
        var t = new PageTrail("home");
        t.Back().Should().BeNull();
        t.Visit("home");
        t.CanGoBack.Should().BeFalse();
        t.Visit("cpu"); t.Visit("gpu");
        t.Back().Should().Be("cpu");
        t.Visit("cpu");                       // the navigation Back causes
        t.CanGoForward.Should().BeTrue();
        t.Forward().Should().Be("gpu");
        t.Forward().Should().BeNull();
        t.Back(); t.Back().Should().Be("home");
        t.Visit("tweaks");
        t.CanGoForward.Should().BeFalse();
        t.Back().Should().Be("home");
    }

    [Fact]
    public void The_trail_is_bounded()
    {
        var t = new PageTrail("0", capacity: 3);
        for (int i = 1; i <= 10; i++) t.Visit(i.ToString());
        t.Back().Should().Be("9");
        t.Back().Should().Be("8");
        t.Back().Should().BeNull();
    }

    [Fact]
    public void The_minimum_window_size_fits_the_display()
    {
        WindowMinimum.Physical(900, 600, 1.0, 1920, 1040).Should().Be((900, 600));
        WindowMinimum.Physical(900, 600, 1.5, 1366, 720).Should().Be((1350, 720));
        WindowMinimum.Physical(900, 600, 2.0, 0, 0).Should().Be((1800, 1200));
        WindowMinimum.Physical(900, 600, double.NaN, 1920, 1040).Should().Be((900, 600));
    }
}
