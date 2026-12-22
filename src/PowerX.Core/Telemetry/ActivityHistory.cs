using PowerX.Core.Processes;

namespace PowerX.Core.Telemetry;

/// <summary>One program in an <see cref="ActivityMoment"/>: all its processes together, averaged over
/// the time the moment covers.</summary>
public sealed record ActivityRow(string Name, int Processes, double CpuPercent, ulong MemoryBytes, double IoBytesPerSec);

/// <summary>What was running in one stretch of ten seconds.</summary>
public sealed record ActivityMoment(
    DateTimeOffset From,
    DateTimeOffset To,
    double CpuPercent,
    ulong MemoryBytes,
    IReadOnlyList<ActivityRow> TopCpu,
    IReadOnlyList<ActivityRow> TopMemory,
    IReadOnlyList<ActivityRow> TopIo);

/// <summary>
/// Which programs were busy, for the last hour: the answer to "what was that spike?". The charts'
/// rings hold only totals. Kept in memory and nowhere else, because a file of it would be a record
/// of what somebody ran. Not thread-safe; the telemetry hub uses it on the UI thread.
/// </summary>
public sealed class ActivityHistory(int capacity, TimeSpan bucket, int top = 8)
{
    private sealed class Program
    {
        public double Cpu, Memory, Io;   // each sample's figure times the seconds it stands for
        public int Processes, Counted, LastSample;
    }

    private readonly long _bucketTicks = bucket > TimeSpan.Zero ? bucket.Ticks : throw new ArgumentOutOfRangeException(nameof(bucket));
    private readonly Queue<(long Start, ActivityMoment Moment)> _done = new(capacity);
    private readonly Dictionary<string, Program> _open = new(StringComparer.OrdinalIgnoreCase);
    private long _openStart = long.MinValue, _lastAt = long.MinValue;
    private double _openSeconds;
    private int _sample;
    private DateTimeOffset _openFrom, _openTo;

    /// <summary>When the newest sample was taken, on the clock <see cref="Add"/> was given.</summary>
    public long LatestTicks => _lastAt;

    /// <param name="snapshot">Every process now, with CPU and I/O since the previous snapshot.</param>
    /// <param name="at">When it was taken, in ticks of a clock that only goes forward.</param>
    public void Add(ProcessSnapshot snapshot, long at)
    {
        if (snapshot.Processes.Count == 0) return;   // the list could not be read: not "nothing ran"

        long start = Floor(at);
        if (_openStart != start)
        {
            Close();
            _openStart = start;
            _openFrom = snapshot.Timestamp;
        }
        // A sample stands for the time since the one before it. Samples are further apart in the
        // background, so averaging them evenly would misstate a short burst. After a gap (sleep)
        // it stands for no more than one bucket.
        double seconds = _lastAt == long.MinValue ? 1 : Math.Clamp((at - _lastAt) / (double)TimeSpan.TicksPerSecond, 0.05, bucket.TotalSeconds);
        _lastAt = at;
        _openTo = snapshot.Timestamp;
        _openSeconds += seconds;
        _sample++;

        foreach (var p in snapshot.Processes)
        {
            if (p.Pid == 0) continue;   // the idle "process"
            if (!_open.TryGetValue(p.Name, out var program)) _open[p.Name] = program = new Program();
            program.Cpu += p.CpuPercent * seconds;
            program.Memory += p.WorkingSetBytes * seconds;
            program.Io += p.IoBytesPerSec * seconds;
            if (program.LastSample != _sample) { program.LastSample = _sample; program.Counted = 0; }
            program.Processes = Math.Max(program.Processes, ++program.Counted);
        }
    }

    /// <summary>What was busy at <paramref name="ticks"/>; null when nothing was recorded then (the
    /// PC slept, or PowerX was not running).</summary>
    public ActivityMoment? At(long ticks)
    {
        long start = Floor(ticks);
        if (start == _openStart) return Summarize();
        foreach (var (at, moment) in _done)
            if (at == start) return moment;
        return null;
    }

    /// <summary>The moment since <paramref name="since"/> with the highest <paramref name="by"/>,
    /// which is processor use when not given.</summary>
    public ActivityMoment? Busiest(long since, Func<ActivityMoment, double>? by = null)
    {
        by ??= m => m.CpuPercent;
        ActivityMoment? best = null;
        foreach (var (at, moment) in _done)
            if (at + _bucketTicks > since && (best is null || by(moment) > by(best))) best = moment;
        var open = Summarize();
        return open is not null && (best is null || by(open) > by(best)) ? open : best;
    }

    private void Close()
    {
        if (Summarize() is { } moment)
        {
            if (_done.Count == capacity) _done.Dequeue();
            _done.Enqueue((_openStart, moment));
        }
        _open.Clear();
        _openSeconds = 0;
    }

    private ActivityMoment? Summarize()
    {
        if (_openSeconds <= 0) return null;
        var rows = new List<ActivityRow>(_open.Count);
        double total = 0, memory = 0;
        foreach (var (name, p) in _open)
        {
            total += p.Cpu;
            memory += p.Memory;
            rows.Add(new ActivityRow(name, p.Processes, p.Cpu / _openSeconds, (ulong)(p.Memory / _openSeconds), p.Io / _openSeconds));
        }
        return new ActivityMoment(_openFrom, _openTo, Math.Min(100, total / _openSeconds), (ulong)(memory / _openSeconds),
            Top(rows, r => r.CpuPercent, 0.05), Top(rows, r => r.MemoryBytes, 1), Top(rows, r => r.IoBytesPerSec, 1));
    }

    private IReadOnlyList<ActivityRow> Top(List<ActivityRow> rows, Func<ActivityRow, double> by, double least) =>
        [.. rows.Where(r => by(r) >= least).OrderByDescending(by).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase).Take(top)];

    // Rounds down, also below zero, where the demo's made-up hour can start.
    private long Floor(long at) => at - ((at % _bucketTicks) + _bucketTicks) % _bucketTicks;
}
