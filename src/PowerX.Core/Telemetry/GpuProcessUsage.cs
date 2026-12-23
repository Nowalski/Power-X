namespace PowerX.Core.Telemetry;

/// <summary>
/// How much of the graphics card each process is using. As in Task Manager that is its busiest
/// engine, not a sum: a program that plays a video and draws at the same time uses two engines, and
/// adding them up could say 130%.
/// </summary>
public sealed class GpuProcessUsage
{
    // Only engines a process really used: most of the hundreds of counters read zero.
    private readonly Dictionary<int, List<(GpuMetricsProvider.EngineKey Engine, double Percent)>> _byPid = [];

    internal GpuProcessUsage() { }

    /// <summary>One figure per process, for sample data.</summary>
    public GpuProcessUsage(IEnumerable<KeyValuePair<int, double>> percentByPid)
    {
        foreach (var (pid, percent) in percentByPid) Add(pid, default, percent);
    }

    internal void Add(int pid, GpuMetricsProvider.EngineKey engine, double percent)
    {
        if (pid < 0 || !(percent > 0)) return;
        if (!_byPid.TryGetValue(pid, out var list)) _byPid[pid] = list = [];
        list.Add((engine, percent));
    }

    /// <summary>One process, 0..100.</summary>
    public double Of(int pid)
    {
        // Asked for every process on every tick, and nearly all of them use no graphics at all.
        if (!_byPid.TryGetValue(pid, out var list)) return 0;
        return list.Count == 1 ? Math.Min(100, list[0].Percent) : Of([pid]);
    }

    /// <summary>Several processes of one program: their use of each engine adds up, and the busiest
    /// engine counts.</summary>
    public double Of(IEnumerable<int> pids)
    {
        var sums = new Dictionary<GpuMetricsProvider.EngineKey, double>();
        foreach (int pid in pids)
            if (_byPid.TryGetValue(pid, out var list))
                foreach (var (engine, percent) in list)
                    sums[engine] = sums.GetValueOrDefault(engine) + percent;
        return sums.Count == 0 ? 0 : Math.Min(100, sums.Values.Max());
    }
}
