namespace PowerX.Core.Appearance;

/// <summary>
/// The pages visited, by navigation tag, for Back and Forward: like a browser's history. Opening
/// a page after going back drops the pages that were ahead. Bounded, and not thread-safe (UI thread).
/// </summary>
public sealed class PageTrail(string first, int capacity = 50)
{
    private readonly List<string> _tags = [first];
    private int _at;

    public string Current => _tags[_at];
    public bool CanGoBack => _at > 0;
    public bool CanGoForward => _at < _tags.Count - 1;

    /// <summary>The page now showing. Nothing happens when it already is the current one, so the
    /// navigation that <see cref="Back"/> or <see cref="Forward"/> causes adds no entry.</summary>
    public void Visit(string tag)
    {
        if (tag == Current) return;
        _tags.RemoveRange(_at + 1, _tags.Count - _at - 1);
        _tags.Add(tag);
        if (_tags.Count > Math.Max(2, capacity)) _tags.RemoveAt(0);
        _at = _tags.Count - 1;
    }

    /// <summary>Step back and return the page to show, or null at the start.</summary>
    public string? Back() => _at > 0 ? _tags[--_at] : null;

    /// <summary>Step forward again and return the page to show, or null at the end.</summary>
    public string? Forward() => _at < _tags.Count - 1 ? _tags[++_at] : null;
}
