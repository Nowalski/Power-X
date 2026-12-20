using Microsoft.Diagnostics.Tracing.Etlx;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Running;
using PowerX.Core.Diagnostics;
using PowerX.Core.Processes;
using PowerX.Core.Telemetry;

if (args.Length == 2 && args[0] == "--analyze")
{
    TraceAnalyzer.Run(args[1]);
    return;
}
if (args.Length >= 1 && args[0] == "--storage")
{
    StorageBench.Run(args.Length > 1 ? args[1] : null);
    return;
}
if (args.Contains("--cpu-cost"))
{
    CpuCost.Run();
    return;
}
BenchmarkRunner.Run<TelemetryBenchmarks>();

/// <summary>
/// `dotnet run -c Release --project bench/PowerX.Benchmarks -- --cpu-cost`: CPU time (user + kernel,
/// all threads) that one sample of each provider costs, which is what idle CPU use is made of.
/// BenchmarkDotNet measures wall time on one thread, which misses work done in the kernel or by
/// PDH's own threads.
/// </summary>
/// <summary>
/// `-- --analyze trace.nettrace`: inclusive sample counts per managed method on the busiest thread
/// of an EventPipe trace taken with the SampleProfiler provider (DOTNET_EnableEventPipe=1 and
/// DOTNET_EventPipeConfig=Microsoft-DotNETCore-SampleProfiler:0:5,Microsoft-Windows-DotNETRuntime:0x4c14fccbd:5).
/// Shows where PowerX's own UI thread spends its time without installing a profiler.
/// </summary>
internal static class TraceAnalyzer
{
    public static void Run(string path)
    {
        string etlx = Microsoft.Diagnostics.Tracing.Etlx.TraceLog.CreateFromEventPipeDataFile(path);
        using var log = new Microsoft.Diagnostics.Tracing.Etlx.TraceLog(etlx);
        var perThread = new Dictionary<int, int>();
        var samples = new List<(int Tid, Microsoft.Diagnostics.Tracing.Etlx.TraceCallStack? Stack)>();
        foreach (var e in log.Events)
        {
            if (e.EventName != "Thread/Sample") continue;
            perThread[e.ThreadID] = perThread.GetValueOrDefault(e.ThreadID) + 1;
            samples.Add((e.ThreadID, e.CallStack()));
        }
        int busiest = perThread.OrderByDescending(kv => kv.Value).First().Key;
        Console.WriteLine($"threads: {string.Join(", ", perThread.OrderByDescending(k => k.Value).Take(6).Select(k => $"{k.Key}={k.Value}"))}");
        // Pick the thread whose samples most often contain PowerX frames: the UI thread.
        var pxCount = new Dictionary<int, int>();
        var incl = new Dictionary<string, int>();
        foreach (var (tid, stack) in samples)
        {
            bool px = false;
            for (var s = stack; s is not null; s = s.Caller)
                if (s.CodeAddress.FullMethodName.StartsWith("PowerX", StringComparison.Ordinal)) { px = true; break; }
            if (px) pxCount[tid] = pxCount.GetValueOrDefault(tid) + 1;
        }
        int ui = pxCount.Count == 0 ? busiest : pxCount.OrderByDescending(k => k.Value).First().Key;
        int total = 0;
        foreach (var (tid, stack) in samples)
        {
            if (tid != ui) continue;
            total++;
            var seen = new HashSet<string>();
            for (var s = stack; s is not null; s = s.Caller)
            {
                string name = s.CodeAddress.FullMethodName;
                if (string.IsNullOrEmpty(name)) name = "?" + s.CodeAddress.ModuleName;
                if (seen.Add(name)) incl[name] = incl.GetValueOrDefault(name) + 1;
            }
        }
        Console.WriteLine($"UI thread {ui}: {total} samples, {pxCount.GetValueOrDefault(ui)} with PowerX frames");
        foreach (var kv in incl.Where(k => k.Key.StartsWith("PowerX", StringComparison.Ordinal) || k.Key.Contains("Microsoft.UI", StringComparison.Ordinal))
                     .OrderByDescending(k => k.Value).Take(45))
            Console.WriteLine($"{kv.Value,7}  {kv.Key}");
    }
}

internal static class CpuCost
{
    public static void Run()
    {
        var cpu = new CpuMetricsProvider();
        var mem = new MemoryMetricsProvider();
        var proc = new ProcessProvider();
        using var gpu = new GpuMetricsProvider();
        var net = new NetworkMetricsProvider();
        (string, Action)[] cases =
        [
            ("CPU", () => cpu.Sample()),
            ("Memory", () => mem.Sample()),
            ("Processes", () => proc.Enumerate()),
            ("GPU", () => gpu.Sample()),
            ("Network", () => net.Sample()),
            ("Connections", () => ConnectionProvider.Enumerate(new Dictionary<int, string>())),
        ];
        var me = System.Diagnostics.Process.GetCurrentProcess();
        foreach (var (name, act) in cases)
        {
            for (int i = 0; i < 3; i++) act();   // warm up, prime deltas
            const int n = 40;
            me.Refresh();
            var cpu0 = me.TotalProcessorTime;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < n; i++) { act(); Thread.Sleep(50); }
            sw.Stop();
            me.Refresh();
            double cpuMs = (me.TotalProcessorTime - cpu0).TotalMilliseconds / n;
            double wallMs = (sw.Elapsed.TotalMilliseconds - n * 50) / n;
            Console.WriteLine($"{name,-10} cpu {cpuMs,7:0.00} ms/sample   wall {wallMs,7:0.00} ms/sample");
        }
    }
}

[MemoryDiagnoser]
public class TelemetryBenchmarks
{
    private readonly ProcessProvider _proc = new();
    private readonly CpuMetricsProvider _cpu = new();
    private readonly MemoryMetricsProvider _mem = new();
    private readonly GpuMetricsProvider _gpu = new();
    private ProcessSnapshot _snapshot = null!;

    [GlobalSetup]
    public void Setup()
    {
        _cpu.Sample();
        _proc.Enumerate();
        _gpu.Sample();
        _snapshot = _proc.Enumerate();
    }

    [Benchmark] public ProcessSnapshot EnumerateProcesses() => _proc.Enumerate();

    [Benchmark] public object SampleCpu() => _cpu.Sample();

    [Benchmark] public object SampleMemory() => _mem.Sample();

    [Benchmark] public object SampleGpu() => _gpu.Sample();

    [Benchmark] public IReadOnlyDictionary<int, List<ProcessInfo>> BuildTree() => ProcessProvider.BuildTree(_snapshot);

    [Benchmark] public object CpuInfo() => PowerX.Core.Diagnostics.CpuInfo.Query();
}
