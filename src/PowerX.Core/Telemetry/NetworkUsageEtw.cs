using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Session;

namespace PowerX.Core.Telemetry;

/// <summary>Cumulative network bytes attributed to one process since the trace started.</summary>
public sealed record ProcessNetTotals(int Pid, long BytesSent, long BytesReceived);

/// <summary>
/// Per-process network byte counts from a private ETW real-time session on
/// <c>Microsoft-Windows-Kernel-Network</c>. Attributing throughput to a process needs ETW; this
/// needs administrator rights. If the session cannot start, <see cref="Running"/> stays false and
/// callers fall back to the connection list with no rates. Read-only: it subscribes to counters,
/// it never touches the network.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class NetworkUsageEtw : IDisposable
{
    // Named per process: with one fixed name, a second PowerX window stopped the first one's
    // session, whose per-process list then froze for good.
    internal const string SessionPrefix = "PowerX-KernelNetwork";
    private static readonly string SessionName = $"{SessionPrefix}-{Environment.ProcessId}";
    private static readonly Guid KernelNetwork = new("7dd42a49-5329-4832-8dfd-43d979153a88");

    // TCP v4 send/recv, TCP v6 send/recv, UDP v4 send/recv, UDP v6 send/recv
    private static readonly HashSet<int> SendIds = [10, 26, 42, 58];
    private static readonly HashSet<int> RecvIds = [11, 27, 43, 59];

    private readonly ConcurrentDictionary<int, long[]> _totals = new();   // pid -> [sent, recv]
    private TraceEventSession? _session;
    private Thread? _pump;

    public bool Running { get; private set; }

    public bool Start()
    {
        if (Running) return true;
        try
        {
            StopLeftovers();

            _session = new TraceEventSession(SessionName, TraceEventSessionOptions.Create)
            {
                StopOnDispose = true,
                BufferSizeMB = 16,
            };
            _session.EnableProvider(KernelNetwork, TraceEventLevel.Informational);

            var source = _session.Source;
            source.AllEvents += OnEvent;

            var session = _session;
            _pump = new Thread(() =>
            {
                try { source.Process(); } catch (Exception) { }
                // Process returns when the session ends. If somebody else stopped it (another tool, or
                // Windows), say so: it went on counting as running and the list stayed frozen.
                if (ReferenceEquals(_session, session)) Running = false;
            })
            {
                IsBackground = true,
                Name = "PowerX-ETW",
            };
            Running = true;   // before the pump starts, which clears it when it ends
            _pump.Start();
            return true;
        }
        catch (Exception)
        {
            Cleanup();
            return false;
        }
    }

    /// <summary>Stop the sessions that crashed PowerX processes left behind (a kernel session
    /// outlives the process that made it, and Windows allows only so many).</summary>
    private static void StopLeftovers()
    {
        try
        {
            foreach (string name in TraceEventSession.GetActiveSessionNames().ToList())
                if (IsLeftover(name, Environment.ProcessId, IsRunning))
                    try { TraceEventSession.GetActiveSession(name)?.Stop(noThrow: true); } catch (Exception) { }
        }
        catch (Exception) { /* cannot list sessions: nothing to clear */ }

        static bool IsRunning(int pid)
        {
            try { using var p = System.Diagnostics.Process.GetProcessById(pid); return p.ProcessName.StartsWith("PowerX", StringComparison.OrdinalIgnoreCase); }
            catch (Exception) { return false; }
        }
    }

    /// <summary>Whether a session with this name belongs to a PowerX process that is gone: the
    /// fixed name of older versions, our own ID from an earlier process, or an ID no PowerX has now.</summary>
    internal static bool IsLeftover(string session, int ownPid, Func<int, bool> isRunningPowerX)
    {
        if (session.Equals(SessionPrefix, StringComparison.OrdinalIgnoreCase)) return true;
        if (!session.StartsWith(SessionPrefix + "-", StringComparison.OrdinalIgnoreCase)) return false;
        return int.TryParse(session.AsSpan(SessionPrefix.Length + 1), out int pid)
            && (pid == ownPid || !isRunningPowerX(pid));
    }

    private void OnEvent(TraceEvent data)
    {
        try
        {
            int id = (int)data.ID;
            bool send = SendIds.Contains(id);
            if (!send && !RecvIds.Contains(id)) return;

            // Microsoft-Windows-Kernel-Network's TCP/UDP send/recv events are logged in the kernel's
            // own context, so TraceEvent's own ProcessID/PayloadByName do not resolve to the owning
            // process (ProcessID here is usually 4 = System, and the manifest fields do not surface
            // through the generic parser). The owning PID and the byte count are, in every build
            // observed, the first two UInt32 fields of the raw payload (PID, then size) — this is
            // the same layout WPA's own network-usage view reads. Read them directly.
            // In place, not through EventData(), which copies the payload into a new array: this
            // runs for every packet group sent or received, tens of thousands a second on a fast link.
            if (data.EventDataLength < 8) return;
            int pid = Marshal.ReadInt32(data.DataStart, 0);
            long size = (uint)Marshal.ReadInt32(data.DataStart, 4);
            if (pid <= 0 || size <= 0) return;

            var slot = _totals.GetOrAdd(pid, static _ => new long[2]);
            Interlocked.Add(ref slot[send ? 0 : 1], size);
        }
        catch (Exception) { }
    }

    /// <summary>Cumulative totals per process since the trace started.</summary>
    public IReadOnlyList<ProcessNetTotals> Totals() =>
        _totals.Select(kv => new ProcessNetTotals(kv.Key,
                Interlocked.Read(ref kv.Value[0]), Interlocked.Read(ref kv.Value[1])))
            .ToList();

    public void Stop() => Cleanup();

    private void Cleanup()
    {
        Running = false;
        try { _session?.Dispose(); } catch { }
        _session = null;
        _pump = null;
        _totals.Clear();
    }

    public void Dispose() => Cleanup();
}
