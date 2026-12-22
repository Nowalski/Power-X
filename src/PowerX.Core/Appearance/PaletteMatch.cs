namespace PowerX.Core.Appearance;

/// <summary>
/// Palette matching: a forgiving score so "rel mon", "wupd" or "temps" find what you mean.
/// Exact prefix beats word prefix beats substring beats letters-in-order; every word of the
/// query must match the title or the keywords. 0 means no match.
/// <para>
/// Pages are listed as "Go to CPU" and matched on what follows. Someone typing what the list says
/// ("go to cpu") used to get "Nothing matches", so a leading "go to" is dropped from the query too,
/// and on its own (also half typed) it lists the pages.
/// </para>
/// </summary>
public static class PaletteMatch
{
    private const string GoTo = "Go to ";

    public static int Score(string query, string title, string keywords)
    {
        query = query.TrimStart();
        if (title.StartsWith(GoTo, StringComparison.Ordinal))
        {
            string typed = query.TrimEnd();
            if (typed.Length >= 2 && GoTo.StartsWith(typed, StringComparison.OrdinalIgnoreCase)) return 4;
            if (query.StartsWith(GoTo, StringComparison.OrdinalIgnoreCase)) query = query[GoTo.Length..];
        }
        int total = 0;
        foreach (var word in query.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            int s = ScoreWord(word, title);
            if (s == 0) s = ScoreWord(word, keywords) > 0 ? 3 : 0;
            if (s == 0) return 0;
            total += s;
        }
        return total;
    }

    private static int ScoreWord(string w, string text)
    {
        if (text.Length == 0) return 0;
        // "Go to " is the same on every page entry; match against what follows it.
        string t = text.StartsWith(GoTo, StringComparison.Ordinal) ? text[GoTo.Length..] : text;
        if (t.StartsWith(w, StringComparison.OrdinalIgnoreCase)) return 10;
        if (t.Contains(" " + w, StringComparison.OrdinalIgnoreCase)) return 8;
        if (t.Contains(w, StringComparison.OrdinalIgnoreCase)) return 6;
        // letters in order ("wupd" -> "Windows Update")
        int i = 0;
        foreach (char ch in t)
            if (i < w.Length && char.ToLowerInvariant(ch) == char.ToLowerInvariant(w[i])) i++;
        return i == w.Length && w.Length >= 3 ? 2 : 0;
    }
}
