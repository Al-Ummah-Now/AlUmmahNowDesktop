using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Admin.Review;

/// <summary>
/// The queue list: Action needed or History, sorted by SLA deadline then risk, with a live search.
/// Rows are text only, so the last list stays on screen offline (decisions do not).
/// </summary>
public sealed class ReviewQueue : ObservableObject
{
    public static readonly TimeSpan SearchDelay = TimeSpan.FromMilliseconds(250);

    private readonly IReviewService _service;
    private readonly TimeProvider _time;
    private readonly Dictionary<ReviewTab, IReadOnlyList<ReviewItem>> _byTab = new();
    private CancellationTokenSource? _load;
    private ReviewTab _tab = ReviewTab.ActionNeeded;
    private string _query = "";
    private IReadOnlyList<ReviewItem> _items = Array.Empty<ReviewItem>();
    private bool _isOffline;
    private bool _isLoading;
    private ReviewException? _error;
    private string? _nextCursor;

    /// <summary>The rows the server found for the tab and query on screen; null until it has answered.</summary>
    private HashSet<string>? _found;
    private bool _moreFailed;

    public ReviewQueue(IReviewService service, TimeProvider? time = null)
    {
        _service = service;
        _time = time ?? TimeProvider.System;
    }

    public ReviewTab Tab
    {
        get => _tab;
        set
        {
            if (!SetProperty(ref _tab, value)) return;
            ForgetAnswer();
            Items = _byTab.TryGetValue(value, out var cached) ? Shown(cached) : Array.Empty<ReviewItem>();
            _ = RefreshAsync();
        }
    }

    public string Query => _query;

    public IReadOnlyList<ReviewItem> Items
    {
        get => _items;
        private set => SetProperty(ref _items, value);
    }

    /// <summary>The last request could not reach the server: rows are the last ones seen, decisions are off.</summary>
    public bool IsOffline
    {
        get => _isOffline;
        private set => SetProperty(ref _isOffline, value);
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set => SetProperty(ref _isLoading, value);
    }

    public ReviewException? Error
    {
        get => _error;
        private set => SetProperty(ref _error, value);
    }

    public bool HasMore => _nextCursor != null;

    /// <summary>Waiting items whose SLA has passed (shown in red, read by Narrator as "overdue").</summary>
    public int OverdueCount => Items.Count(i => i.IsOpen && i.SlaDueAt is { } due && due <= _time.GetUtcNow());

    /// <summary>
    /// The queue's order: earliest SLA deadline first (none last), then highest risk, then oldest.
    /// History is newest decision first.
    /// </summary>
    public static IReadOnlyList<ReviewItem> Order(IEnumerable<ReviewItem> items, ReviewTab tab) => tab == ReviewTab.History
        ? items.OrderByDescending(i => i.DecidedAt ?? i.CreatedAt ?? DateTimeOffset.MinValue).ThenBy(i => i.Id, StringComparer.Ordinal).ToList()
        : items.OrderBy(i => i.SlaDueAt ?? DateTimeOffset.MaxValue)
            .ThenByDescending(i => i.Risk ?? -1)
            .ThenBy(i => i.CreatedAt ?? DateTimeOffset.MaxValue)
            .ThenBy(i => i.Id, StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// Matches title, channel or id, any case, every word. Only a first look at the rows already loaded: the server also
    /// finds Arabic letter forms and names in the other language, so its answer is never filtered by this.
    /// </summary>
    public static bool Matches(ReviewItem item, string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return true;
        var hay = string.Join(" ", item.Title, item.ChannelName, item.Id, item.SubjectId, item.TopCategory);
        return query.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .All(w => hay.Contains(w, StringComparison.CurrentCultureIgnoreCase));
    }

    /// <summary>The loaded rows that belong on screen: what the server found, or the local matches until it answers.</summary>
    private IReadOnlyList<ReviewItem> Shown(IReadOnlyList<ReviewItem> items) =>
        string.IsNullOrWhiteSpace(_query) ? items : items.Where(i => _found?.Contains(i.Id) ?? Matches(i, _query)).ToList();

    /// <summary>Another tab or query: the last answer and its next page do not belong to it.</summary>
    private void ForgetAnswer()
    {
        _found = null;
        _nextCursor = null;
        _moreFailed = false;
        Error = null;
        OnPropertyChanged(nameof(HasMore));
    }

    /// <summary>Autocomplete for the search box: titles and channels of rows already loaded, as the reviewer types.</summary>
    public IReadOnlyList<string> Suggestions(string text, int limit = 8)
    {
        if (string.IsNullOrWhiteSpace(text)) return Array.Empty<string>();
        var t = text.Trim();
        return _byTab.Values.SelectMany(v => v)
            .SelectMany(i => new[] { i.Title, i.ChannelName })
            .Where(s => !string.IsNullOrEmpty(s) && s!.Contains(t, StringComparison.CurrentCultureIgnoreCase))
            .Select(s => s!)
            .Distinct(StringComparer.CurrentCultureIgnoreCase)
            .OrderBy(s => s.StartsWith(t, StringComparison.CurrentCultureIgnoreCase) ? 0 : 1)
            .ThenBy(s => s.Length)
            .Take(limit)
            .ToList();
    }

    /// <summary>Live search: filters what is loaded at once, then asks the server after a short pause.</summary>
    public Task SearchAsync(string text)
    {
        var changed = !string.Equals(_query.Trim(), (text ?? "").Trim(), StringComparison.Ordinal);
        _query = text ?? "";
        OnPropertyChanged(nameof(Query));
        if (changed) ForgetAnswer();
        if (_byTab.TryGetValue(_tab, out var cached)) Items = Shown(cached);
        return RefreshAsync(SearchDelay);
    }

    public async Task RefreshAsync(TimeSpan delay = default)
    {
        _load?.Cancel();
        var cts = _load = new CancellationTokenSource();
        var tab = _tab;
        var query = _query;
        try
        {
            if (delay > TimeSpan.Zero) await Task.Delay(delay, _time, cts.Token).ConfigureAwait(true);
            IsLoading = true;
            var page = await _service.QueueAsync(tab, query, null, cts.Token).ConfigureAwait(true);
            if (cts.IsCancellationRequested) return;
            var ordered = Order(page.Items, tab);
            if (string.IsNullOrWhiteSpace(query)) _byTab[tab] = ordered;
            else _byTab[tab] = Order(Merge(_byTab.TryGetValue(tab, out var old) ? old : Array.Empty<ReviewItem>(), ordered), tab);
            _found = Ids(ordered);
            _nextCursor = page.NextCursor;
            _moreFailed = false;
            Items = ordered;
            IsOffline = false;
            Error = null;
            OnPropertyChanged(nameof(HasMore));
            OnPropertyChanged(nameof(OverdueCount));
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
        }
        catch (ReviewException ex)
        {
            if (cts.IsCancellationRequested) return;
            _moreFailed = false;
            Failed(ex);
        }
        finally
        {
            if (ReferenceEquals(_load, cts)) IsLoading = false;
        }
    }

    public async Task LoadMoreAsync()
    {
        if (_nextCursor is not { } cursor) return;
        var tab = _tab;
        var query = _query;
        // The list may have moved on while the page was on its way
        bool Current() => tab == _tab && query == _query && cursor == _nextCursor;
        try
        {
            var page = await _service.QueueAsync(tab, query, cursor).ConfigureAwait(true);
            if (!Current()) return;
            _nextCursor = page.NextCursor;
            _moreFailed = false;
            _found = Ids(Items.Concat(page.Items));
            _byTab[tab] = Order(Merge(_byTab.TryGetValue(tab, out var old) ? old : Items, page.Items), tab);
            Items = Order(Merge(Items, page.Items), tab);
            IsOffline = false;
            Error = null;
            OnPropertyChanged(nameof(HasMore));
        }
        catch (ReviewException ex)
        {
            if (!Current()) return;
            _moreFailed = true;
            Failed(ex);
        }
    }

    /// <summary>Asks again for what failed: the next page, or the list.</summary>
    public Task RetryAsync() => _moreFailed && HasMore ? LoadMoreAsync() : RefreshAsync();

    /// <summary>The rows on screen stay. Being offline has its own message, so only one of the two is said.</summary>
    private void Failed(ReviewException ex)
    {
        IsOffline = ex is OfflineException;
        Error = ex is OfflineException ? null : ex;
    }

    private static HashSet<string> Ids(IEnumerable<ReviewItem> items) => new(items.Select(i => i.Id), StringComparer.Ordinal);

    private static IEnumerable<ReviewItem> Merge(IEnumerable<ReviewItem> a, IEnumerable<ReviewItem> b)
    {
        var map = new Dictionary<string, ReviewItem>(StringComparer.Ordinal);
        foreach (var i in a) map[i.Id] = i;
        foreach (var i in b) map[i.Id] = i;
        return map.Values;
    }

    /// <summary>A decision (or its undo) changed a row: move it between the tabs at once, without waiting for a refresh.</summary>
    public void Apply(ReviewItem updated)
    {
        foreach (var tab in new[] { ReviewTab.ActionNeeded, ReviewTab.History })
        {
            var rows = _byTab.TryGetValue(tab, out var r) ? r.Where(i => i.Id != updated.Id).ToList() : new List<ReviewItem>();
            var belongs = tab == ReviewTab.ActionNeeded ? updated.IsOpen : !updated.IsOpen;
            if (belongs) rows.Add(updated);
            _byTab[tab] = Order(rows, tab);
        }

        Items = Shown(_byTab[_tab]);
        OnPropertyChanged(nameof(OverdueCount));
    }

    public ReviewItem? Find(string id) => _byTab.Values.SelectMany(v => v).FirstOrDefault(i => i.Id == id);

    /// <summary>Drop a review that the server can no longer return.</summary>
    internal void Remove(string id)
    {
        foreach (var tab in _byTab.Keys.ToArray())
        {
            _byTab[tab] = _byTab[tab].Where(i => i.Id != id).ToList();
        }

        if (Items.Any(i => i.Id == id))
        {
            Items = Items.Where(i => i.Id != id).ToList();
            OnPropertyChanged(nameof(OverdueCount));
        }
    }
}
