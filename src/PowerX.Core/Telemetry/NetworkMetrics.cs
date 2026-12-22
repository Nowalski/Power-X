namespace PowerX.Core.Telemetry;

public sealed record NetworkInterfaceMetrics
{
    public required string Name { get; init; }
    public required string Description { get; init; }
    public required string Type { get; init; }          // Ethernet / Wi-Fi / …
    public required bool IsUp { get; init; }
    /// <summary>A real network card, not one Windows or a program made (a Hyper-V or WSL switch,
    /// a VPN tunnel, a Wi-Fi hotspot). True when Windows does not say.</summary>
    public bool IsHardware { get; init; } = true;
    public required long LinkSpeedBps { get; init; }
    public required double SendBytesPerSec { get; init; }
    public required double ReceiveBytesPerSec { get; init; }
    public required long TotalBytesSent { get; init; }
    public required long TotalBytesReceived { get; init; }
    public required string MacAddress { get; init; }
    public IReadOnlyList<string> IpAddresses { get; init; } = [];
    public IReadOnlyList<string> Gateways { get; init; } = [];
    public IReadOnlyList<string> DnsServers { get; init; } = [];
}

public sealed record NetworkMetrics(
    IReadOnlyList<NetworkInterfaceMetrics> Interfaces,
    DateTimeOffset Timestamp)
{
    public double TotalSendBytesPerSec => Counted.Sum(i => i.SendBytesPerSec);
    public double TotalReceiveBytesPerSec => Counted.Sum(i => i.ReceiveBytesPerSec);

    /// <summary>
    /// The adapters that make up the total: the real cards that are up. What goes through a VPN or
    /// a virtual switch leaves through a real card as well, so adding every adapter counted it twice
    /// and a 10 MB/s download over a VPN read 20. With no real card up, whatever is up counts.
    /// </summary>
    private IEnumerable<NetworkInterfaceMetrics> Counted => Interfaces.Any(i => i.IsUp && i.IsHardware)
        ? Interfaces.Where(i => i.IsUp && i.IsHardware)
        : Interfaces.Where(i => i.IsUp);
}
