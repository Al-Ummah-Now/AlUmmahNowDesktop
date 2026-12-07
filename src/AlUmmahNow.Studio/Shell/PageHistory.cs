namespace AlUmmahNow.Studio.Shell;

/// <summary>
/// The Studio's Back and Forward (owner 2026-12-07: "back and next buttons at top bar"): the pages visited, as a
/// browser keeps them. Opening a page adds it after the current one and drops what was ahead; opening the page you
/// are on adds nothing. Back and Forward skip a page that is hidden now (its feature went off, or the channel's role
/// does not reach it) and one that is already on screen, without removing it: it is there again once it comes back.
/// </summary>
public sealed class PageHistory
{
    /// <summary>How many pages it remembers; the oldest go first.</summary>
    public const int Capacity = 50;

    private readonly List<string> _entries = new();
    private int _index = -1;

    public PageHistory(string? first = null)
    {
        if (!string.IsNullOrEmpty(first)) Visit(first!);
    }

    /// <summary>The pages, oldest first (tests and CI).</summary>
    public IReadOnlyList<string> Entries => _entries;

    /// <summary>Where in <see cref="Entries"/> the person is, -1 while it is empty.</summary>
    public int Index => _index;

    /// <summary>The entry the person is on, or null while it is empty.</summary>
    public string? Here => _index >= 0 ? _entries[_index] : null;

    /// <summary>
    /// The person opened <paramref name="page"/> (a click, a link, the search): it follows the current entry, and the
    /// pages ahead of it go. True when the history changed.
    /// </summary>
    public bool Visit(string page)
    {
        if (string.IsNullOrEmpty(page) || page == Here) return false;
        if (_index < _entries.Count - 1) _entries.RemoveRange(_index + 1, _entries.Count - _index - 1);
        _entries.Add(page);
        if (_entries.Count > Capacity) _entries.RemoveRange(0, _entries.Count - Capacity);
        _index = _entries.Count - 1;
        return true;
    }

    /// <summary>The page Back opens: the nearest earlier one that is shown and not <paramref name="current"/>, else null.</summary>
    public string? BackTarget(Func<string, bool> isVisible, string? current) => Find(-1, isVisible, current, out _);

    /// <summary>The page Forward opens: the nearest later one that is shown and not <paramref name="current"/>, else null.</summary>
    public string? ForwardTarget(Func<string, bool> isVisible, string? current) => Find(+1, isVisible, current, out _);

    /// <summary>Moves back to <see cref="BackTarget"/> and returns it, or null (nothing moves) when there is none.</summary>
    public string? Back(Func<string, bool> isVisible, string? current) => Move(-1, isVisible, current);

    /// <summary>Moves forward to <see cref="ForwardTarget"/> and returns it, or null (nothing moves) when there is none.</summary>
    public string? Forward(Func<string, bool> isVisible, string? current) => Move(+1, isVisible, current);

    private string? Move(int step, Func<string, bool> isVisible, string? current)
    {
        var page = Find(step, isVisible, current, out var at);
        if (page != null) _index = at;
        return page;
    }

    private string? Find(int step, Func<string, bool> isVisible, string? current, out int at)
    {
        for (at = _index + step; at >= 0 && at < _entries.Count; at += step)
        {
            var page = _entries[at];
            if (page != current && page != Here && isVisible(page)) return page;
        }

        at = -1;
        return null;
    }
}
