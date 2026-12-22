namespace PowerX.Core.Telemetry;

/// <summary>
/// Long, coarse history for one metric: samples are averaged into fixed time buckets and only the
/// bucket averages are kept, in a <see cref="MetricRing"/>. With 10-second buckets and 360 slots it
/// holds the last hour in 360 doubles, whatever the sampling rate.
/// </summary>
public sealed class BucketedRing
{
    private readonly MetricRing _avg;
    private readonly long _bucketTicks;
    private long _bucketStart = long.MinValue;
    private double _sum;
    private int _n;

    public BucketedRing(int capacity, TimeSpan bucket)
    {
        if (bucket <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(bucket));
        _avg = new MetricRing(capacity);
        _bucketTicks = bucket.Ticks;
        Bucket = bucket;
    }

    public TimeSpan Bucket { get; }
    public int Capacity => _avg.Capacity;
    /// <summary>Completed buckets.</summary>
    public int Count => _avg.Count;
    /// <summary>The time span the completed buckets cover.</summary>
    public TimeSpan Covered => TimeSpan.FromTicks(_bucketTicks * _avg.Count);

    /// <summary>Add a sample taken at <paramref name="at"/> (UTC ticks or any monotonic tick count).
    /// Closes the open bucket first when <paramref name="at"/> is past its end; buckets with no
    /// samples at all (the app was asleep) are skipped rather than drawn as zero.</summary>
    public void Add(double value, long at)
    {
        if (double.IsNaN(value) || double.IsInfinity(value)) return;
        if (_bucketStart == long.MinValue) _bucketStart = BucketStart(at);
        if (at >= _bucketStart + _bucketTicks)
        {
            Flush();
            _bucketStart = BucketStart(at);
        }
        _sum += value;
        _n++;
    }

    // The start of the bucket holding at, rounding down. "at - at % bucket" rounds toward zero,
    // so for a negative tick (the demo seed reaches an hour back from Environment.TickCount64,
    // which is below zero for the first hour after boot) the bucket started after its own first
    // sample and the next bucket's samples were averaged into it.
    private long BucketStart(long at)
    {
        long r = at % _bucketTicks;
        return r < 0 ? at - r - _bucketTicks : at - r;
    }

    private void Flush()
    {
        if (_n == 0) return;
        _avg.Add(_sum / _n, _bucketStart / TimeSpan.TicksPerMillisecond);
        _sum = 0; _n = 0;
    }

    /// <summary>How long before the newest entry of <see cref="ToArray"/> the one
    /// <paramref name="back"/> places earlier began, including any time nothing was sampled.</summary>
    public double SecondsBack(int back)
    {
        if (_n == 0) return _avg.SecondsBack(back);
        if (back <= 0 || _avg.Count == 0) return 0;
        return (_bucketStart / TimeSpan.TicksPerMillisecond - _avg.LatestAtMs) / 1000.0 + _avg.SecondsBack(back - 1);
    }

    /// <summary>Bucket averages, oldest to newest, with the open bucket's running average last so
    /// the chart's right edge is live.</summary>
    public double[] ToArray()
    {
        var done = _avg.ToArray();
        if (_n == 0) return done;
        var all = new double[done.Length + 1];
        done.CopyTo(all, 0);
        all[^1] = _sum / _n;
        return all;
    }
}
