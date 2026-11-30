using System.Collections.ObjectModel;

namespace PowerX.App.Services;

/// <summary>
/// Brings an <see cref="ObservableCollection{T}"/> in line with a new list while touching as little
/// as possible: slots whose item is equal (records compare by value) are left alone, changed slots
/// are replaced one by one, and only the tail grows or shrinks. Assigning a fresh list to
/// ItemsSource instead throws away and re-creates every row, which on the Network page meant
/// rebuilding up to 400 connection rows every refresh, most of them unchanged; that was the
/// largest single cost of PowerX while idle on that page.
/// </summary>
public static class ListSync
{
    /// <returns>True when anything changed.</returns>
    public static bool Sync<T>(ObservableCollection<T> target, IReadOnlyList<T> source)
    {
        bool changed = false;
        int common = Math.Min(target.Count, source.Count);
        var cmp = EqualityComparer<T>.Default;
        for (int i = 0; i < common; i++)
        {
            if (!cmp.Equals(target[i], source[i])) { target[i] = source[i]; changed = true; }
        }
        while (target.Count > source.Count) { target.RemoveAt(target.Count - 1); changed = true; }
        for (int i = target.Count; i < source.Count; i++) { target.Add(source[i]); changed = true; }
        return changed;
    }
}
