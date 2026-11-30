namespace PowerX.Core.Telemetry;

/// <summary>
/// Running minimum, maximum and mean of one metric since <see cref="Since"/>: constant memory, no
/// history kept. The charts only hold the last few minutes; this answers "how high did it get
/// while I was gaming" for the whole session. Not thread-safe; the telemetry hub updates it on one
/// thread.
/// </summary>
public sealed class SessionStats
{
    private double _sum;

    public long Count { get; private set; }
    public double Min { get; private set; }
    public double Max { get; private set; }
    public double Mean => Count == 0 ? 0 : _sum / Count;
    public DateTimeOffset Since { get; private set; } = DateTimeOffset.Now;

    public void Add(double value)
    {
        if (double.IsNaN(value) || double.IsInfinity(value)) return;
        if (Count == 0) { Min = Max = value; }
        else
        {
            if (value < Min) Min = value;
            if (value > Max) Max = value;
        }
        _sum += value;
        Count++;
    }

    public void Reset(DateTimeOffset? now = null)
    {
        _sum = 0;
        Count = 0;
        Min = Max = 0;
        Since = now ?? DateTimeOffset.Now;
    }
}
