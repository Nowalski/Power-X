namespace PowerX.App;

internal static class Fmt
{
    public static string Bytes(ulong b)
    {
        string[] u = ["B", "KB", "MB", "GB", "TB"];
        double v = b;
        int i = 0;
        while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
        // One decimal from MB up, none below. "0.#" used to drop the decimal whenever the value
        // happened to be whole, so a right-aligned column read "377.3 GB / 5.2 GB / 3 GB / 1.1 GB"
        // with one row visibly out of step. Bytes and kilobytes keep no decimal: a tenth of a
        // kilobyte is noise, not information.
        return i <= 1 ? $"{v:0} {u[i]}" : $"{v:0.0} {u[i]}";
    }

    public static string Bytes(double b) => Bytes((ulong)Math.Max(0, b));

    /// <summary>Plural suffix for a count, so messages read "1 rule" / "3 rules" rather than
    /// "rule(s)". Only regular plurals; irregular ones are written out at the call site.</summary>
    public static string S(int n) => n == 1 ? "" : "s";

    public static string Rate(double bytesPerSec) => bytesPerSec < 1 ? "0/s" : $"{Bytes(bytesPerSec)}/s";

    /// <summary>How long ago something happened, for a result shown again later: "just now",
    /// "5 minutes ago", "2 hours ago", "3 days ago".</summary>
    public static string Ago(TimeSpan t)
    {
        int n;
        if (t.TotalMinutes < 1) return "just now";
        if (t.TotalHours < 1) { n = (int)t.TotalMinutes; return $"{n} minute{S(n)} ago"; }
        if (t.TotalDays < 1) { n = (int)t.TotalHours; return $"{n} hour{S(n)} ago"; }
        n = (int)t.TotalDays;
        return $"{n} day{S(n)} ago";
    }

    /// <summary>Elapsed time as a clock, "0:42" or "12:05", for something still running.</summary>
    public static string Clock(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{(int)t.TotalMinutes}:{t.Seconds:00}";

    public static string Duration(TimeSpan t) =>
        t.TotalDays >= 1 ? $"{(int)t.TotalDays}d {t.Hours}h" :
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes}m" :
        $"{t.Minutes}m {t.Seconds}s";
    /// <summary>
    /// The empty-state line of a filtered list, naming the action that brings rows back (design
    /// system, States): "No services match \u201Cfoo\u201D. Clear the search box to see all 312."
    /// <paramref name="filterActions"/> are the steps that undo the page's other active filters
    /// ("choose All", "turn off Old only"); pass null for a filter that is off. With nothing to
    /// filter (<paramref name="total"/> is 0) it returns <paramref name="none"/>, or
    /// "No {plural} were found.".
    /// </summary>
    public static string NoMatch(string plural, string search, int total, string? none = null, params string?[] filterActions)
    {
        if (total == 0) return none ?? $"No {plural} were found.";
        var steps = new List<string>();
        if (search.Length > 0) steps.Add("clear the search box");
        steps.AddRange(filterActions.OfType<string>().Where(a => a.Length > 0));
        int filters = steps.Count - (search.Length > 0 ? 1 : 0);
        string what = filters == 1 ? "the current filter" : "the current filters";
        string head = search.Length > 0
            ? (filters > 0 ? $"No {plural} match \u201C{search}\u201D with {what}." : $"No {plural} match \u201C{search}\u201D.")
            : filters > 0 ? $"No {plural} match {what}." : $"No {plural} to show.";
        if (steps.Count == 0) return head;
        string joined = steps.Count == 1
            ? steps[0]
            : string.Join(", ", steps.Take(steps.Count - 1)) + " and " + steps[^1];
        return $"{head} {char.ToUpperInvariant(joined[0])}{joined[1..]} to see all {total}.";
    }
}
