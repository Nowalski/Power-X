using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PowerX.Core.Interop;

namespace PowerX.Core.Telemetry;

/// <summary>
/// Live activity per physical disk from the <c>\PhysicalDisk</c> performance counters. Read-only.
/// Use from one thread at a time.
/// </summary>
public sealed class DiskMetricsProvider : IDisposable
{
    private const string Unavailable = "Windows' disk activity counters are not available";

    private readonly ILogger _log;
    private nint _query, _idle, _read, _write, _latency, _queue;
    private long _lastOpenAttemptMs;

    public DiskMetricsProvider(ILogger<DiskMetricsProvider>? log = null)
    {
        _log = log ?? NullLogger<DiskMetricsProvider>.Instance;
        TryOpen();
    }

    private void TryOpen()
    {
        _lastOpenAttemptMs = Environment.TickCount64;
        try
        {
            if (Pdh.PdhOpenQueryW(0, 0, out _query) != 0) { _query = 0; return; }
            // Idle time, not "% Disk Time": that one is derived from the queue and goes over 100.
            if (!Add("% Idle Time", out _idle) || !Add("Disk Read Bytes/sec", out _read) || !Add("Disk Write Bytes/sec", out _write))
            {
                Close();
                return;
            }
            Add("Avg. Disk sec/Transfer", out _latency);
            Add("Current Disk Queue Length", out _queue);
            Pdh.PdhCollectQueryData(_query);   // the first of the two readings every rate needs
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "PDH disk query open failed");
            Close();
        }
    }

    private bool Add(string counter, out nint handle) =>
        Pdh.PdhAddEnglishCounterW(_query, @"\PhysicalDisk(*)\" + counter, 0, out handle) == 0;

    public ProviderResult<DiskMetrics> Sample()
    {
        if (_query == 0)
        {
            // Like the GPU counters, these can be missing for a while and come back. What was
            // opened just now has one reading, so the figures start with the next sample.
            if (Environment.TickCount64 - _lastOpenAttemptMs >= (long)GpuMetricsProvider.RetryInterval.TotalMilliseconds) TryOpen();
            return ProviderResult<DiskMetrics>.NotAvailable(Unavailable);
        }
        try
        {
            if (Pdh.PdhCollectQueryData(_query) != 0)
            {
                Close();
                return ProviderResult<DiskMetrics>.NotAvailable(Unavailable);
            }
            var disks = Combine(Pdh.ReadArray(_idle), Pdh.ReadArray(_read), Pdh.ReadArray(_write),
                _latency == 0 ? [] : Pdh.ReadArray(_latency), _queue == 0 ? [] : Pdh.ReadArray(_queue));
            return disks.Count == 0
                ? ProviderResult<DiskMetrics>.NotAvailable(Unavailable)
                : ProviderResult<DiskMetrics>.Ok(new DiskMetrics(disks, DateTimeOffset.Now));
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Disk sample failed");
            return ProviderResult<DiskMetrics>.NotAvailable(ex.Message);
        }
    }

    /// <summary>One entry per disk that reported how busy it is, in disk order.</summary>
    internal static IReadOnlyList<DiskUsage> Combine(
        IReadOnlyList<(string Name, double Value)> idle,
        IReadOnlyList<(string Name, double Value)> read,
        IReadOnlyList<(string Name, double Value)> write,
        IReadOnlyList<(string Name, double Value)> latencySeconds,
        IReadOnlyList<(string Name, double Value)> queue)
    {
        var list = new List<DiskUsage>(idle.Count);
        foreach (var (name, value) in idle)
        {
            if (ParseInstance(name) is not { } disk) continue;
            double seconds = Of(latencySeconds, name);
            list.Add(new DiskUsage
            {
                Number = disk.Number,
                Drives = disk.Drives,
                ActivePercent = Active(value),
                ReadBytesPerSec = Math.Max(0, Of(read, name)),
                WriteBytesPerSec = Math.Max(0, Of(write, name)),
                // Zero is what Windows reports when nothing was read or written: no measurement,
                // not an instant answer.
                ResponseMs = seconds > 0 ? seconds * 1000 : null,
                QueueLength = Math.Max(0, Of(queue, name)),
            });
        }
        list.Sort((a, b) => a.Number.CompareTo(b.Number));
        return list;
    }

    private static double Of(IReadOnlyList<(string Name, double Value)> values, string name)
    {
        foreach (var (n, v) in values)
            if (n == name) return v;
        return 0;
    }

    /// <summary>Busy time from idle time. Windows' idle figure can land a little over 100.</summary>
    internal static double Active(double idlePercent) => Math.Clamp(100 - idlePercent, 0, 100);

    /// <summary>A counter instance is the disk's number and then its drive letters: "0 C: D:".
    /// Null for the "_Total" of all disks and anything else that is not a disk.</summary>
    internal static (int Number, string Drives)? ParseInstance(string instance)
    {
        int space = instance.IndexOf(' ');
        var number = space < 0 ? instance.AsSpan() : instance.AsSpan(0, space);
        return int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out int n)
            ? (n, space < 0 ? "" : instance[(space + 1)..].Trim())
            : null;
    }

    private void Close()
    {
        if (_query != 0) Pdh.PdhCloseQuery(_query);
        _query = _idle = _read = _write = _latency = _queue = 0;
    }

    public void Dispose() => Close();
}
