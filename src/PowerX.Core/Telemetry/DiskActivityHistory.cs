namespace PowerX.Core.Telemetry;

/// <summary>The two chart ranges for each disk. Keep them together so a drive that reuses
/// an unplugged disk's number starts fresh at both ranges.</summary>
public sealed class DiskActivityHistory(int samples, int buckets, TimeSpan bucket)
{
    public sealed record Series(MetricRing Recent, BucketedRing Hour)
    {
        internal int Missing { get; set; }
    }

    private readonly Dictionary<int, Series> _disks = [];

    public Series? For(int number) => _disks.GetValueOrDefault(number);

    // The demo seeds the two ranges separately because its recent sampling interval is
    // configurable, whereas its hour seed always uses two-second samples.
    public Series Track(int number)
    {
        if (!_disks.TryGetValue(number, out var series))
            _disks[number] = series = new(new MetricRing(samples), new BucketedRing(buckets, bucket));
        return series;
    }

    public void Add(IReadOnlyList<DiskUsage> disks, long atMs)
    {
        foreach (var series in _disks.Values) series.Missing++;
        foreach (var disk in disks)
        {
            var series = Track(disk.Number);
            series.Missing = 0;
            series.Recent.Add(disk.ActivePercent, atMs);
            series.Hour.Add(disk.ActivePercent, atMs * TimeSpan.TicksPerMillisecond);
        }

        // Ignore a momentary gap. Removing from a Dictionary during enumeration is supported
        // on .NET Core 3 and up.
        foreach (var (number, series) in _disks)
            if (series.Missing >= 3) _disks.Remove(number);
    }
}
