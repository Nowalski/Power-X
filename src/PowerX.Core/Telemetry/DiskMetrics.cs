namespace PowerX.Core.Telemetry;

/// <summary>What one physical disk is doing right now, as Task Manager's disk pages show it.</summary>
public sealed record DiskUsage
{
    /// <summary>The disk's number, as in Disk Management.</summary>
    public required int Number { get; init; }

    /// <summary>The drive letters on it ("C: D:"); empty for a disk with none.</summary>
    public required string Drives { get; init; }

    /// <summary>Share of the time the disk had at least one request to work on, 0..100.</summary>
    public required double ActivePercent { get; init; }

    // A particular counter can be missing even when the disk's idle time is available.
    public required double? ReadBytesPerSec { get; init; }
    public required double? WriteBytesPerSec { get; init; }

    /// <summary>Average time one read or write took. Null when there was none to measure.</summary>
    public required double? ResponseMs { get; init; }

    /// <summary>Requests waiting or being worked on at the moment of the sample.</summary>
    public required double? QueueLength { get; init; }

    public string Name => Drives.Length > 0 ? $"Disk {Number} ({Drives})" : $"Disk {Number}";
}

public sealed record DiskMetrics(IReadOnlyList<DiskUsage> Disks, DateTimeOffset Timestamp)
{
    /// <summary>The busiest disk's active time. Not a sum or an average: one disk at 100% is what
    /// makes a PC feel slow, whatever the others do.</summary>
    public double ActivePercent => Disks.Count == 0 ? 0 : Disks.Max(d => d.ActivePercent);

    // Enumerable.Sum skips nulls, which would pass off a partial reading as the total.
    public double? ReadBytesPerSec => Total(d => d.ReadBytesPerSec);
    public double? WriteBytesPerSec => Total(d => d.WriteBytesPerSec);

    private double? Total(Func<DiskUsage, double?> counter)
    {
        if (Disks.Count == 0) return null;
        double sum = 0;
        foreach (var disk in Disks)
        {
            if (counter(disk) is not { } rate) return null;
            sum += rate;
        }
        return sum;
    }
}
