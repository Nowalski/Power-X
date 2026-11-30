namespace PowerX.Core.Telemetry;

/// <summary>
/// Long, coarse history for one metric: samples are averaged into fixed time buckets and only the
/// bucket averages are kept, in a <see cref="MetricRing"/>. With 10-second buckets and 360 slots it
/// holds the last hour in 360 doubles, whatever the sampling rate. The peak inside each bucket is
/// kept alongside so a short spike is not averaged away on the chart's max label.
/// </summary>
public sealed class BucketedRing
{
    private readonly MetricRing _avg;
    private readonly MetricRing _peak;
    private readonly long _bucketTicks;
    private long _bucketStart = long.MinValue;
    private double _sum;
    private double _max;
    private int _n;

    public BucketedRing(int capacity, TimeSpan bucket)
    {
        if (bucket <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(bucket));
        _avg = new MetricRing(capacity);
        _peak = new MetricRing(capacity);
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
        if (_bucketStart == long.MinValue) _bucketStart = at - at % _bucketTicks;
        if (at >= _bucketStart + _bucketTicks)
        {
            Flush();
            _bucketStart = at - at % _bucketTicks;
        }
        _sum += value;
        if (_n == 0 || value > _max) _max = value;
        _n++;
    }

    private void Flush()
    {
        if (_n == 0) return;
        _avg.Add(_sum / _n);
        _peak.Add(_max);
        _sum = 0; _max = 0; _n = 0;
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

    /// <summary>The highest single sample in the retained window (not the highest average).</summary>
    public double Peak() => Math.Max(_peak.Max(), _n > 0 ? _max : 0);
}
