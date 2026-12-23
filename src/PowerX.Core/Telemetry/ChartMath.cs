namespace PowerX.Core.Telemetry;

/// <summary>A point of a chart line: <see cref="Slot"/> is the position on the time axis,
/// counted in samples from the oldest one held.</summary>
public readonly record struct ChartPoint(double Slot, double Value);

/// <summary>The arithmetic behind the history charts, kept apart from the drawing so it can be
/// tested.</summary>
public static class ChartMath
{
    /// <summary>
    /// The points to draw when samples would sit closer than <paramref name="minPixels"/> apart:
    /// each group of neighbours becomes its highest value, so a short spike stays visible. Groups
    /// are counted from the newest sample, which is always kept as it is.
    /// </summary>
    public static ChartPoint[] Decimate(IReadOnlyList<double> data, int slots, double width, double minPixels = 1.5)
    {
        int n = data.Count;
        slots = Math.Max(n, slots);
        int group = width > 0 && slots > 1 ? (int)Math.Ceiling(minPixels * (slots - 1) / width) : 1;
        if (group <= 1 || n <= 2)
        {
            var all = new ChartPoint[n];
            for (int i = 0; i < n; i++) all[i] = new ChartPoint(i, data[i]);
            return all;
        }

        int older = n - 1;                       // all but the newest
        int groups = (older + group - 1) / group;
        var result = new ChartPoint[groups + 1];
        for (int g = 0; g < groups; g++)
        {
            int end = older - (groups - 1 - g) * group;
            int start = Math.Max(0, end - group);
            double max = data[start];
            for (int i = start + 1; i < end; i++) max = Math.Max(max, data[i]);
            // The first group starts where the data starts, so the line does not begin late.
            result[g] = new ChartPoint(g == 0 ? 0 : (start + end - 1) / 2.0, max);
        }
        result[groups] = new ChartPoint(n - 1, data[n - 1]);
        return result;
    }

    /// <summary>
    /// Keeps a curve's control point between the two samples its segment joins. A plain
    /// Catmull-Rom spline overshoots next to a spike, which drew load below 0% or above 100%.
    /// </summary>
    public static double ClampControl(double control, double from, double to) =>
        Math.Clamp(control, Math.Min(from, to), Math.Max(from, to));

    /// <summary>The sample under the pointer, or -1 where the chart has no data yet. A chart that
    /// has not filled up is drawn against its right edge.</summary>
    public static int SampleAt(double x, double width, int count, int slots)
    {
        if (count <= 0 || width <= 0 || !double.IsFinite(x)) return -1;
        slots = Math.Max(count, slots);
        if (slots == 1) return 0;
        int slot = (int)Math.Round(Math.Clamp(x / width, 0, 1) * (slots - 1));
        int index = slot - (slots - count);
        return index < 0 ? -1 : Math.Min(index, count - 1);
    }

    /// <summary>The place of the highest value, the newest one when several are equal; -1 for none.</summary>
    public static int Highest(IReadOnlyList<double> values)
    {
        int best = -1;
        for (int i = 0; i < values.Count; i++)
            if (double.IsFinite(values[i]) && (best < 0 || values[i] >= values[best])) best = i;
        return best;
    }

    /// <summary>
    /// How many places before the newest sample the one nearest to <paramref name="seconds"/> ago is,
    /// or -1 when that has left the chart. <paramref name="age"/> grows with the place.
    /// </summary>
    public static int PlacesBack(double seconds, int count, Func<int, double> age)
    {
        if (count <= 0 || !(seconds >= 0) || seconds > age(count - 1)) return -1;
        int near = 0, far = count - 1;   // age(near) <= seconds <= age(far)
        while (far - near > 1)
        {
            int middle = (near + far) / 2;
            if (age(middle) <= seconds) near = middle; else far = middle;
        }
        return seconds - age(near) <= age(far) - seconds ? near : far;
    }

    /// <summary>"now", "40 s ago", "2 min 10 s ago", "35 min ago".</summary>
    public static string AgeText(double seconds)
    {
        if (!(seconds >= 0.5)) return "now";
        if (seconds < 1) return "1 s ago";
        long s = (long)Math.Round(seconds);
        if (s < 60) return $"{s} s ago";
        long min = s / 60, rest = s % 60;
        return min >= 10 || rest == 0 ? $"{min} min ago" : $"{min} min {rest} s ago";
    }

    /// <summary>When statistics began: the time alone for today, with the date before that
    /// (PowerX can sit in the tray for days).</summary>
    public static string SinceText(DateTimeOffset since, DateTimeOffset now) =>
        since.LocalDateTime.Date == now.LocalDateTime.Date
            ? since.LocalDateTime.ToString("HH:mm")
            : since.LocalDateTime.ToString("d MMM HH:mm");

    /// <summary>
    /// Widths for the slices of a stacked bar. Every slice above zero gets at least
    /// <paramref name="min"/>, and what that takes comes out of the larger ones, so the slices
    /// and the gaps between them never add up to more than <paramref name="width"/>.
    /// </summary>
    public static double[] SliceWidths(IReadOnlyList<double> values, double width, double gap = 1.5, double min = 2)
    {
        var result = new double[values.Count];
        var live = new List<int>();
        for (int i = 0; i < values.Count; i++)
            if (values[i] > 0 && double.IsFinite(values[i])) live.Add(i);
        if (live.Count == 0) return result;
        double room = width - gap * (live.Count - 1);
        if (room <= 0) return result;
        min = Math.Min(min, room / live.Count);

        var small = new HashSet<int>();
        while (true)
        {
            double total = 0, left = room - min * small.Count;
            foreach (int i in live) if (!small.Contains(i)) total += values[i];
            bool again = false;
            foreach (int i in live)
            {
                if (small.Contains(i)) { result[i] = min; continue; }
                result[i] = left * values[i] / total;
                if (result[i] < min) { small.Add(i); again = true; }
            }
            if (!again) return result;
        }
    }
}

/// <summary>Which GPU engines the GPU page lists, and in what order.</summary>
public static class GpuEngineList
{
    private static readonly string[] Main = ["3D", "Graphics", "Compute", "Copy", "Video Decode", "Video Encode"];

    private static int Rank(string engine)
    {
        for (int i = 0; i < Main.Length; i++)
            if (engine.StartsWith(Main[i], StringComparison.OrdinalIgnoreCase)) return i;
        return Main.Length;
    }

    /// <summary>The main engines plus whatever else is busy, the busiest ten at most, in a fixed
    /// order: sorted by load, the rows swapped places on nearly every sample.</summary>
    public static IReadOnlyList<GpuEngineLoad> Pick(IReadOnlyList<GpuEngineLoad> engines, int max = 10) =>
        engines
            .Where(e => e.Percent >= 0.3 || Rank(e.Engine) < Main.Length)
            .OrderByDescending(e => e.Percent)
            .ThenBy(e => Rank(e.Engine))
            .Take(max)
            .OrderBy(e => Rank(e.Engine))
            .ThenBy(e => e.Engine, StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>"busiest: 3D", or "idle" when nothing would round to 1% or more.</summary>
    public static string Busiest(IReadOnlyList<GpuEngineLoad> engines)
    {
        GpuEngineLoad? top = null;
        foreach (var e in engines)
            if (top is null || e.Percent > top.Percent) top = e;
        if (top is null) return "";
        return top.Percent >= 0.5 ? $"busiest: {top.Engine}" : "idle";
    }
}
