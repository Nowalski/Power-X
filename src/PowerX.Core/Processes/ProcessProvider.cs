using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using PowerX.Core.Interop;

namespace PowerX.Core.Processes;

/// <summary>
/// Enumerates every process in a single <c>NtQuerySystemInformation(SystemProcessInformation)</c>
/// call and derives per-process CPU% / I/O rate from deltas against the previous pass.
/// Stateful: keep one instance and call <see cref="Enumerate"/> on a cadence.
/// </summary>
public sealed class ProcessProvider
{
    private readonly ILogger _log;
    private readonly int _logicalCount;
    // Per-PID state carried from one pass to the next. Besides the counters behind the rates it
    // keeps the name string and the start time made last pass, so a process that is still there
    // (almost all of them, every tick) reuses them: that saves ~400 strings and ~400 local-time
    // conversions (DateTimeOffset.FromFileTime) a second. Two dictionaries are swapped each pass
    // rather than a new one allocated.
    private Dictionary<int, PrevEntry> _prev = new(400);
    private Dictionary<int, PrevEntry> _next = new(400);

    private readonly record struct PrevEntry(
        long Cpu100Ns, long IoBytes, DateTimeOffset At, long CreateTime, string Name, DateTimeOffset? StartTime);

    /// <summary>What one pass saw of a process, for the next pass's rates. The creation time tells
    /// a reused PID apart from the process that had it before.</summary>
    internal readonly record struct Sample(long Cpu100Ns, long IoBytes, long CreateTime, DateTimeOffset At);

    public ProcessProvider(ILogger<ProcessProvider>? log = null)
    {
        _log = log ?? NullLogger<ProcessProvider>.Instance;
        _logicalCount = Kernel32.SystemLogicalProcessorCount();
    }

    ~ProcessProvider()
    {
        if (_buffer != 0) Marshal.FreeHGlobal(_buffer);
    }

    // Reused across calls to avoid a fresh 400-entry allocation every second.
    private nint _buffer;
    private int _bufferSize;

    public unsafe ProcessSnapshot Enumerate()
    {
        var now = DateTimeOffset.UtcNow;
        // Rates are measured on a clock that only moves forward: with the wall clock, setting the
        // time back an hour or a time sync gave every process a wrong CPU and I/O figure.
        var steady = DateTimeOffset.UnixEpoch + Stopwatch.GetElapsedTime(0);
        if (_buffer == 0) { _bufferSize = 512 * 1024; _buffer = Marshal.AllocHGlobal(_bufferSize); }
        nint buffer = _buffer;
        uint size = (uint)_bufferSize;
        try
        {
            int status;
            while ((status = NtDll.NtQuerySystemInformation(
                       NtDll.SystemProcessInformation, buffer, size, out uint needed)) == unchecked((int)0xC0000004))
            {
                // Forget the pointer before allocating. If AllocHGlobal throws, _buffer must not
                // still name memory that has already been freed: both the catch below and the
                // finalizer free _buffer when it is non-zero, which would be a double free.
                Marshal.FreeHGlobal(buffer);
                _buffer = 0;
                _bufferSize = 0;
                size = needed + (64 * 1024);
                buffer = _buffer = Marshal.AllocHGlobal((int)size);
                _bufferSize = (int)size;
            }

            if (status != 0)
            {
                _log.LogWarning("NtQuerySystemInformation returned 0x{Status:X8}", status);
                return new ProcessSnapshot([], now, 0, 0);
            }

            var list = new List<ProcessInfo>(400);
            var next = _next;
            next.Clear();
            byte* p = (byte*)buffer;
            int totalThreads = 0;

            while (true)
            {
                ref readonly var e = ref *(NtDll.SYSTEM_PROCESS_INFORMATION*)p;
                int pid = (int)e.UniqueProcessId;

                // A pid can, very rarely, appear twice in one walk (exit + reuse mid-snapshot).
                // Keep the first; skip the rest so downstream pid-keyed maps stay valid.
                if (next.ContainsKey(pid))
                {
                    if (e.NextEntryOffset == 0) break;
                    p += e.NextEntryOffset;
                    continue;
                }

                long cpu100Ns = e.KernelTime + e.UserTime;
                long ioBytes = e.ReadTransferCount + e.WriteTransferCount + e.OtherTransferCount;

                bool hasPrev = _prev.TryGetValue(pid, out var prev);
                var (cpuPercent, ioRate) = Rates(
                    hasPrev ? new Sample(prev.Cpu100Ns, prev.IoBytes, prev.CreateTime, prev.At) : null,
                    new Sample(cpu100Ns, ioBytes, e.CreateTime, steady), _logicalCount);
                // The same PID with the same creation time is the same process as last pass.
                bool same = hasPrev && prev.CreateTime == e.CreateTime;
                string name = e.ImageNameLength > 0 && e.ImageNameBuffer != 0
                    ? ReuseName(same ? prev.Name : null, new ReadOnlySpan<char>((char*)e.ImageNameBuffer, e.ImageNameLength / 2))
                    : pid == 0 ? "System Idle Process" : "System";
                DateTimeOffset? startTime = same
                    ? prev.StartTime
                    : e.CreateTime > 0 ? DateTimeOffset.FromFileTime(e.CreateTime) : null;
                next[pid] = new PrevEntry(cpu100Ns, ioBytes, steady, e.CreateTime, name, startTime);

                totalThreads += (int)e.NumberOfThreads;

                list.Add(new ProcessInfo
                {
                    Pid = pid,
                    ParentPid = (int)e.InheritedFromUniqueProcessId,
                    Name = name,
                    SessionId = (int)e.SessionId,
                    ThreadCount = (int)e.NumberOfThreads,
                    HandleCount = (int)e.HandleCount,
                    BasePriority = e.BasePriority,
                    CpuPercent = cpuPercent,
                    WorkingSetBytes = e.WorkingSetSize,
                    PrivateBytes = e.PrivatePageCount,
                    IoBytesPerSec = ioRate,
                    HardFaultDelta = e.HardFaultCount,
                    StartTime = startTime,
                    TotalProcessorTime = TimeSpan.FromTicks(cpu100Ns),
                });

                if (e.NextEntryOffset == 0) break;
                p += e.NextEntryOffset;
            }

            _next = _prev;
            _prev = next;
            return new ProcessSnapshot(list, now, list.Count, totalThreads);
        }
        catch
        {
            // a growth realloc may have thrown — drop the buffer so the next call starts clean
            if (_buffer != 0) { Marshal.FreeHGlobal(_buffer); _buffer = 0; _bufferSize = 0; }
            throw;
        }
    }

    /// <summary>
    /// CPU % and I/O bytes/s of a process between two passes. None when there is no earlier pass,
    /// or when the earlier pass saw a different process under the same PID: Windows reuses PIDs,
    /// and subtracting the old owner's lifetime totals from the new one's showed a just-started
    /// process at up to 100 % CPU (or a burst of I/O) for one refresh.
    /// </summary>
    internal static (double CpuPercent, double IoBytesPerSec) Rates(Sample? prev, Sample now, int logicalCount)
    {
        if (prev is not { } p || p.CreateTime != now.CreateTime) return (0, 0);
        double secs = (now.At - p.At).TotalSeconds;
        if (secs <= 0) return (0, 0);
        double cpuSecs = (now.Cpu100Ns - p.Cpu100Ns) / 1e7;
        double cpu = Math.Clamp(100.0 * cpuSecs / (secs * Math.Max(1, logicalCount)), 0, 100);
        double io = Math.Max(0, (now.IoBytes - p.IoBytes) / secs);
        return (cpu, io);
    }

    /// <summary>The previous pass's name when the characters are unchanged, else a new string.</summary>
    internal static string ReuseName(string? previous, ReadOnlySpan<char> chars) =>
        previous is not null && chars.SequenceEqual(previous) ? previous : new string(chars);

    /// <summary>Build a parent→children map for tree views. Roots are entries whose parent is absent.</summary>
    public static IReadOnlyDictionary<int, List<ProcessInfo>> BuildTree(ProcessSnapshot snapshot)
    {
        var byParent = new Dictionary<int, List<ProcessInfo>>();
        var known = new Dictionary<int, ProcessInfo>(snapshot.Processes.Count);
        foreach (var proc in snapshot.Processes) known.TryAdd(proc.Pid, proc);
        foreach (var proc in snapshot.Processes)
        {
            int parent = known.TryGetValue(proc.ParentPid, out var candidate) && candidate.IsParentOf(proc)
                ? proc.ParentPid : -1;
            (byParent.TryGetValue(parent, out var kids) ? kids : byParent[parent] = []).Add(proc);
        }
        return byParent;
    }
}
