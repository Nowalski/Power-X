using FluentAssertions;
using PowerX.Core.Telemetry;
using Xunit;

namespace PowerX.Core.Tests;

public class NetworkReadingTests
{
    private static NetworkInterfaceMetrics Nic(string name, double down) => new()
    {
        Name = name, Description = name, Type = "Ethernet", IsUp = true, LinkSpeedBps = 0,
        SendBytesPerSec = 0, ReceiveBytesPerSec = down, TotalBytesSent = 0, TotalBytesReceived = 0, MacAddress = "",
    };

    [Fact]
    public void Adapter_cards_keep_their_order_when_traffic_changes()
    {
        var first = NetworkMetricsProvider.Snapshot([Nic("Wi-Fi", 500), Nic("Ethernet", 1)], 2, default);
        var next = NetworkMetricsProvider.Snapshot([Nic("Wi-Fi", 1), Nic("Ethernet", 500)], 2, default);
        first.Value!.Interfaces.Select(i => i.Name).Should().Equal("Ethernet", "Wi-Fi");
        next.Value!.Interfaces.Select(i => i.Name).Should().Equal("Ethernet", "Wi-Fi");
    }

    [Fact]
    public void Unread_adapters_are_distinct_from_no_adapters()
    {
        NetworkMetricsProvider.Snapshot([], 0, default).Quality.Should().Be(ProviderQuality.Reliable);
        NetworkMetricsProvider.Snapshot([], 2, default).Quality.Should().Be(ProviderQuality.Unavailable);
        NetworkMetricsProvider.Snapshot([Nic("Ethernet", 0)], 2, default).Quality.Should().Be(ProviderQuality.Approximate);
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(3, null)]
    [InlineData(null, null)]
    public void Only_reported_adapter_states_are_switches(int? value, bool? expected) =>
        NetworkAdapterControl.EnabledStatus((uint?)value).Should().Be(expected);
}
