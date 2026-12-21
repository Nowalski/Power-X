using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PowerX.Core.Interop;

namespace PowerX.Core.Telemetry;

/// <summary>
/// Overall CPU via <c>GetSystemTimes</c> deltas; per-logical-processor via
/// <c>NtQuerySystemInformation(SystemProcessorPerformanceInformation)</c> deltas.
/// Stateful: call <see cref="Sample"/> on a fixed cadence (default UI cadence: 1 s).
/// </summary>
public sealed class CpuMetricsProvider
{
    private readonly ILogger _log;
    private readonly int _logicalCount;
    private readonly int[] _groupSizes;   // logical processors in each processor group
    private long _prevIdle, _prevKernel, _prevUser;
    private NtDll.SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION[] _prevPerCpu;
    private bool _primed;
    private bool _prevSummed;

    public CpuMetricsProvider(ILogger<CpuMetricsProvider>? log = null)
    {
        _log = log ?? NullLogger<CpuMetricsProvider>.Instance;
        _logicalCount = Kernel32.SystemLogicalProcessorCount();
        _groupSizes = Kernel32.ProcessorGroupSizes();
        _prevPerCpu = new NtDll.SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION[_logicalCount];
    }

    public ProviderResult<CpuMetrics> Sample()
    {
        try
        {
            if (!Kernel32.GetSystemTimes(out long idle, out long kernel, out long user))
            {
                return ProviderResult<CpuMetrics>.NotAvailable("GetSystemTimes failed");
            }

            var perCpu = QueryPerCpu();
            var perCpuUsage = new double[_logicalCount];

            // GetSystemTimes, too, answers for the calling thread's processor group only, and the
            // thread-pool thread that samples can be in another group next time. With more than one
            // group the total comes from every processor instead.
            bool summed = _groupSizes.Length > 1 && perCpu is not null;
            if (summed) (idle, kernel, user) = Sum(perCpu);
            if (summed != _prevSummed) _primed = false;   // the two sources have no common delta
            _prevSummed = summed;

            double total = 0, kernelShare = 0;
            bool wasPrimed = _primed;
            if (wasPrimed)
            {
                long dIdle = idle - _prevIdle;
                long dKernel = kernel - _prevKernel;
                long dUser = user - _prevUser;
                long dBusy = dKernel + dUser - dIdle; // kernel time includes idle
                long dTotal = dKernel + dUser;
                if (dTotal > 0)
                {
                    total = Math.Clamp(100.0 * dBusy / dTotal, 0, 100);
                    kernelShare = Math.Clamp(100.0 * (dKernel - dIdle) / dTotal, 0, 100);
                }

                if (perCpu is not null)
                {
                    for (int i = 0; i < _logicalCount && i < perCpu.Length; i++)
                    {
                        long cIdle = perCpu[i].IdleTime - _prevPerCpu[i].IdleTime;
                        long cKernel = perCpu[i].KernelTime - _prevPerCpu[i].KernelTime;
                        long cUser = perCpu[i].UserTime - _prevPerCpu[i].UserTime;
                        long cTotal = cKernel + cUser;
                        perCpuUsage[i] = cTotal > 0
                            ? Math.Clamp(100.0 * (cTotal - cIdle) / cTotal, 0, 100)
                            : 0;
                    }
                }
            }

            _prevIdle = idle;
            _prevKernel = kernel;
            _prevUser = user;
            if (perCpu is not null) _prevPerCpu = perCpu;
            _primed = true;

            Kernel32.PERFORMANCE_INFORMATION pi = default;
            bool havePi = Kernel32.GetPerformanceInfo(ref pi, (uint)Marshal.SizeOf<Kernel32.PERFORMANCE_INFORMATION>());

            var metrics = new CpuMetrics
            {
                TotalUsagePercent = total,
                KernelUsagePercent = kernelShare,
                PerLogicalProcessor = perCpuUsage,
                ProcessCount = havePi ? (int)pi.ProcessCount : 0,
                ThreadCount = havePi ? (int)pi.ThreadCount : 0,
                HandleCount = havePi ? (int)pi.HandleCount : 0,
                Uptime = TimeSpan.FromMilliseconds(Environment.TickCount64),
                Timestamp = DateTimeOffset.UtcNow,
            };

            if (!wasPrimed) return ProviderResult<CpuMetrics>.Approximate(metrics, "priming");
            return perCpu is null
                ? ProviderResult<CpuMetrics>.Approximate(metrics, "per-core data unavailable")
                : ProviderResult<CpuMetrics>.Ok(metrics);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "CPU sample failed");
            return ProviderResult<CpuMetrics>.NotAvailable(ex.Message);
        }
    }

    internal static (long Idle, long Kernel, long User) Sum(ReadOnlySpan<NtDll.SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION> cpus)
    {
        long idle = 0, kernel = 0, user = 0;
        foreach (ref readonly var c in cpus)
        {
            idle += c.IdleTime;
            kernel += c.KernelTime;
            user += c.UserTime;
        }
        return (idle, kernel, user);
    }

    /// <summary>
    /// Per-processor times of every group, one group after the other. The plain query covers the
    /// calling thread's group only, so with more than 64 processors the rest showed a steady 0%.
    /// Null when any group could not be read.
    /// </summary>
    private unsafe NtDll.SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION[]? QueryAllGroups()
    {
        var result = new NtDll.SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION[_groupSizes.Sum()];
        int entrySize = sizeof(NtDll.SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION), at = 0;
        for (ushort group = 0; group < _groupSizes.Length; group++)
        {
            int count = _groupSizes[group];
            fixed (NtDll.SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION* p = result.AsSpan(at, count))
            {
                int status = NtDll.NtQuerySystemInformationEx(NtDll.SystemProcessorPerformanceInformation,
                    &group, sizeof(ushort), (nint)p, (uint)(entrySize * count), out uint returned);
                if (status != 0 || returned < (uint)(entrySize * count)) return null;
            }
            at += count;
        }
        return result;
    }

    private unsafe NtDll.SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION[]? QueryPerCpu()
    {
        if (_groupSizes.Length > 1) return QueryAllGroups();

        int entrySize = Marshal.SizeOf<NtDll.SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION>();
        int size = entrySize * _logicalCount;
        nint buffer = Marshal.AllocHGlobal(size);
        try
        {
            int status = NtDll.NtQuerySystemInformation(
                NtDll.SystemProcessorPerformanceInformation, buffer, (uint)size, out uint returned);
            if (status != 0) return null;

            // It can fill less of the buffer than was asked for. Copy only what it wrote; the
            // rest of the buffer is uninitialised memory, and stays zero in the result.
            int filled = Math.Min(_logicalCount, (int)(returned / (uint)entrySize));
            var result = new NtDll.SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION[_logicalCount];
            var span = new ReadOnlySpan<NtDll.SYSTEM_PROCESSOR_PERFORMANCE_INFORMATION>((void*)buffer, filled);
            span.CopyTo(result);
            return result;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }
}
