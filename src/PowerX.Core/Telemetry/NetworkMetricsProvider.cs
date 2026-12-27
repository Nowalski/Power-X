using System.Diagnostics;
using System.Net.NetworkInformation;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PowerX.Core.Interop;

namespace PowerX.Core.Telemetry;

/// <summary>
/// Per-interface throughput and addressing via <c>System.Net.NetworkInformation</c>
/// (documented, managed). Rates are deltas against the previous sample — keep one instance.
/// </summary>
public sealed class NetworkMetricsProvider
{
    private readonly ILogger _log;
    private Dictionary<string, (long Rx, long Tx, long At)> _prev = new();

    // GetAllNetworkInterfaces() rebuilds an object for every adapter on the machine, which on a
    // box with a lot of virtual and filter adapters is most of a sampling tick all by itself
    // (measured: 10-12 ms for 55 adapters, against 0.7 ms to read the counters afterwards).
    // The byte counters on an already-enumerated interface stay live - GetIPStatistics() queries
    // the adapter each time it is called - so the enumeration is kept and only refreshed
    // periodically, while the counters behind the rates are still read every single tick.
    // The trade is that a change in the adapter *set* or in link state can be up to this old.
    private static readonly TimeSpan TopologyMaxAge = TimeSpan.FromSeconds(5);
    private NetworkInterface[] _nics = [];
    // Uptime, not the wall clock: when the clock was set back (time sync, dual boot) the age went
    // negative and the adapter list stayed frozen until the clock had caught up.
    private long _nicsAtMs;
    // Adapters whose counters failed on the last try. The first failure usually means the adapter
    // is gone (VPN closed, dongle pulled), so the list is read again on the next sample; one that
    // keeps failing does not cost an enumeration every tick.
    private readonly HashSet<string> _failing = new(StringComparer.OrdinalIgnoreCase);

    // What an enumerated interface reports about itself apart from its counters: names, MAC and
    // addresses. Windows captures all of it when the interface object is made, so it cannot
    // change until the next enumeration; it is formatted once per enumeration (filled in on first
    // use, slot for slot with _nics) instead of on every tick, which used to cost a dozen LINQ
    // pipelines and address strings per adapter per second.
    private NicInfo?[] _info = [];

    private sealed record NicInfo(
        string Name, string Description, string Type, string MacAddress, bool IsHardware,
        IReadOnlyList<string> IpAddresses, IReadOnlyList<string> Gateways, IReadOnlyList<string> DnsServers);

    public NetworkMetricsProvider(ILogger<NetworkMetricsProvider>? log = null)
        => _log = log ?? NullLogger<NetworkMetricsProvider>.Instance;

    private NetworkInterface[] Interfaces()
    {
        if (_nics.Length > 0 && Environment.TickCount64 - _nicsAtMs < (long)TopologyMaxAge.TotalMilliseconds) return _nics;
        _nics = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
            .Where(n => !IsPseudoInterface(n))
            .ToArray();
        _info = new NicInfo?[_nics.Length];
        _nicsAtMs = Environment.TickCount64;
        return _nics;
    }

    public ProviderResult<NetworkMetrics> Sample()
    {
        try
        {
            var now = DateTimeOffset.UtcNow;
            long at = Stopwatch.GetTimestamp();
            var list = new List<NetworkInterfaceMetrics>();
            var next = new Dictionary<string, (long, long, long)>();

            var nics = Interfaces();
            var infos = _info;
            int unreadActive = 0;
            bool newlyFailing = false;
            for (int k = 0; k < nics.Length; k++)
            {
                var nic = nics[k];
                IPInterfaceStatistics stats;
                try
                {
                    stats = nic.GetIPStatistics();
                    _failing.Remove(nic.Id);
                }
                catch (NetworkInformationException)
                {
                    newlyFailing |= _failing.Add(nic.Id);
                    if (nic.OperationalStatus == OperationalStatus.Up) unreadActive++;
                    continue;
                }

                long rx = stats.BytesReceived, tx = stats.BytesSent;
                double rxRate = 0, txRate = 0;
                if (_prev.TryGetValue(nic.Id, out var p))
                {
                    var elapsed = Stopwatch.GetElapsedTime(p.At, at);
                    rxRate = Rate(p.Rx, rx, elapsed);
                    txRate = Rate(p.Tx, tx, elapsed);
                }
                next[nic.Id] = (rx, tx, at);

                var info = infos[k] ??= Describe(nic);

                list.Add(new NetworkInterfaceMetrics
                {
                    Name = info.Name,
                    Description = info.Description,
                    Type = info.Type,
                    IsUp = nic.OperationalStatus == OperationalStatus.Up,
                    IsHardware = info.IsHardware,
                    LinkSpeedBps = nic.Speed > 0 ? nic.Speed : 0,
                    SendBytesPerSec = txRate,
                    ReceiveBytesPerSec = rxRate,
                    TotalBytesSent = tx,
                    TotalBytesReceived = rx,
                    MacAddress = info.MacAddress,
                    IpAddresses = info.IpAddresses,
                    Gateways = info.Gateways,
                    DnsServers = info.DnsServers,
                });
            }

            if (newlyFailing) _nics = [];   // Interfaces() enumerates again next time
            _prev = next;
            return Snapshot(list, list.Count == 0 ? nics.Length : list.Count + unreadActive, now);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Network sample failed");
            return ProviderResult<NetworkMetrics>.NotAvailable(ex.Message);
        }
    }

    internal static ProviderResult<NetworkMetrics> Snapshot(
        List<NetworkInterfaceMetrics> interfaces, int expected, DateTimeOffset now)
    {
        if (expected > 0 && interfaces.Count == 0)
            return ProviderResult<NetworkMetrics>.NotAvailable("Windows did not report network traffic.");
        // A throughput sort swapped entire adapter cards whenever the busiest one changed.
        var ordered = interfaces.OrderByDescending(i => i.IsUp).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var metrics = new NetworkMetrics(ordered, now);
        return interfaces.Count < expected
            ? ProviderResult<NetworkMetrics>.Approximate(metrics, "Some network adapters could not be read.")
            : ProviderResult<NetworkMetrics>.Ok(metrics);
    }

    /// <summary>
    /// Bytes per second between two counter readings. The time comes from <see cref="Stopwatch"/>,
    /// not the wall clock: Windows setting the clock back between two samples (often just after
    /// waking up) left a fraction of the real interval, and the false spike stayed on as the
    /// session's peak. A counter that went down (the adapter was reset) gives 0.
    /// </summary>
    internal static double Rate(long before, long after, TimeSpan elapsed) =>
        elapsed <= TimeSpan.Zero || after <= before ? 0 : (after - before) / elapsed.TotalSeconds;

    private static NicInfo Describe(NetworkInterface nic)
    {
        IPInterfaceProperties? props;
        try { props = nic.GetIPProperties(); }
        catch (NetworkInformationException) { props = null; }

        return new NicInfo(
            nic.Name,
            nic.Description,
            FriendlyType(nic.NetworkInterfaceType),
            FormatMac(nic.GetPhysicalAddress().GetAddressBytes()),
            IpHlpApi.IsHardwareInterface(nic.Id) ?? true,
            props?.UnicastAddresses
                .Where(a => a.Address.AddressFamily is System.Net.Sockets.AddressFamily.InterNetwork or System.Net.Sockets.AddressFamily.InterNetworkV6)
                .Select(a => a.Address.ToString()).ToList() ?? [],
            props?.GatewayAddresses.Select(g => g.Address.ToString()).ToList() ?? [],
            props?.DnsAddresses.Select(d => d.ToString()).ToList() ?? []);
    }

    private static readonly string[] PseudoMarkers =
    [
        "WFP", "QoS Packet Scheduler", "Native MAC Layer", "LightWeight Filter",
        "Filter Driver", "Miniport", "Kernel Debug", "Pseudo-Interface",
        "Teredo", "ISATAP", "6to4", "Virtual WiFi Filter",
    ];

    private static bool IsPseudoInterface(NetworkInterface nic)
    {
        string d = nic.Description;
        if (PseudoMarkers.Any(m => d.Contains(m, StringComparison.OrdinalIgnoreCase))) return true;
        // real Ethernet/Wi-Fi adapters have a MAC address
        if (nic.NetworkInterfaceType is NetworkInterfaceType.Ethernet
            or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.Wireless80211
            && nic.GetPhysicalAddress().GetAddressBytes().Length == 0) return true;
        return false;
    }

    private static string FriendlyType(NetworkInterfaceType t) => t switch
    {
        NetworkInterfaceType.Ethernet or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT => "Ethernet",
        NetworkInterfaceType.Wireless80211 => "Wi-Fi",
        NetworkInterfaceType.Ppp => "PPP",
        _ => t.ToString(),
    };

    private static string FormatMac(byte[] bytes) =>
        bytes.Length == 0 ? "" : string.Join(":", bytes.Select(b => b.ToString("X2")));
}
