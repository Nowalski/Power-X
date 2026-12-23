namespace PowerX.Core.Telemetry;

/// <summary>Tells a pause in sampling (the PC slept) from the ordinary time between two samples.</summary>
public static class SamplingGap
{
    /// <summary>
    /// Whether so much time went by that a rate worked out across it would say nothing about now:
    /// the first sample after a night's sleep was the average of the whole night, shown as the
    /// current load and network speed, and kept as the session's minimum.
    /// </summary>
    public static bool IsGap(TimeSpan sinceLast, TimeSpan interval, TimeSpan backgroundInterval) =>
        sinceLast > 3 * (interval > backgroundInterval ? interval : backgroundInterval);
}
