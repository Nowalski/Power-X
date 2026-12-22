namespace PowerX.Core.Telemetry;

/// <summary>
/// Fixed-capacity ring buffer for one metric's recent history. Bounded memory —
/// old samples are overwritten, never retained (docs/PRODUCT_SPEC.md §7, prompt §57).
/// </summary>
public sealed class MetricRing(int capacity)
{
    private readonly double[] _buf = new double[capacity > 0 ? capacity : throw new ArgumentOutOfRangeException(nameof(capacity))];
    private readonly long[] _atMs = new long[capacity];
    private int _start;
    private int _count;

    public int Capacity => _buf.Length;
    public int Count => _count;
    internal long LatestAtMs => _count == 0 ? 0 : _atMs[(_start + _count - 1) % _buf.Length];
    public double Latest => _count == 0 ? 0 : _buf[(_start + _count - 1) % _buf.Length];

    public void Add(double value) => Add(value, Environment.TickCount64);

    /// <param name="atMs">When the sample was taken, in milliseconds of any clock that only goes forward.</param>
    public void Add(double value, long atMs)
    {
        int end = (_start + _count) % _buf.Length;
        _buf[end] = value;
        _atMs[end] = atMs;
        if (_count < _buf.Length) _count++;
        else _start = (_start + 1) % _buf.Length;
    }

    /// <summary>
    /// How long before the newest sample the one <paramref name="back"/> places earlier was taken.
    /// Measured, not counted: samples are further apart while PowerX is in the background, and
    /// there are none while the PC sleeps.
    /// </summary>
    public double SecondsBack(int back)
    {
        if (_count == 0) return 0;
        int newest = _start + _count - 1;
        return (_atMs[newest % _buf.Length] - _atMs[(newest - Math.Clamp(back, 0, _count - 1)) % _buf.Length]) / 1000.0;
    }

    /// <summary>Oldest → newest.</summary>
    public double[] ToArray()
    {
        var result = new double[_count];
        for (int i = 0; i < _count; i++) result[i] = _buf[(_start + i) % _buf.Length];
        return result;
    }

    /// <summary>The newest <paramref name="maxCount"/> samples (or all, if fewer), oldest → newest.
    /// Same as slicing the end of <see cref="ToArray()"/> without copying the whole ring first.</summary>
    public double[] ToArray(int maxCount)
    {
        int n = Math.Clamp(maxCount, 0, _count);
        var result = new double[n];
        int skip = _count - n;
        for (int i = 0; i < n; i++) result[i] = _buf[(_start + skip + i) % _buf.Length];
        return result;
    }

    public double Max()
    {
        double m = 0;
        for (int i = 0; i < _count; i++) m = Math.Max(m, _buf[(_start + i) % _buf.Length]);
        return m;
    }

    public double Average()
    {
        if (_count == 0) return 0;
        double s = 0;
        for (int i = 0; i < _count; i++) s += _buf[(_start + i) % _buf.Length];
        return s / _count;
    }
}
