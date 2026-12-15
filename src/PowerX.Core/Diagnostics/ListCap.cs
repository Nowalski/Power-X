using System.Globalization;

namespace PowerX.Core.Diagnostics;

/// <summary>
/// The one wording for a list that stops short of everything it has. Lists in a virtualizing
/// ListView or ItemsRepeater show every row; only pages that build each row as a child of a plain
/// panel (every row realized, so thousands would stall the page) keep a cap, and they say so with
/// this note instead of letting the list look complete. Exports always carry every row.
/// </summary>
public static class ListCap
{
    /// <summary>The usual hint, for a page with a search box and an Export CSV button.</summary>
    public const string SearchOrExport = "Search to narrow the list, or use Export CSV for all of them.";

    /// <summary>
    /// "Showing the first 400 of 1,234. …", or null when nothing was left out.
    /// <paramref name="hint"/> says how to reach the rest; it defaults to <see cref="SearchOrExport"/>.
    /// </summary>
    public static string? Note(int shown, int total, string? hint = null)
    {
        if (total <= shown) return null;
        string text = string.Format(CultureInfo.CurrentCulture, "Showing the first {0:N0} of {1:N0}.", shown, total);
        hint ??= SearchOrExport;
        return hint.Length == 0 ? text : text + " " + hint;
    }
}
