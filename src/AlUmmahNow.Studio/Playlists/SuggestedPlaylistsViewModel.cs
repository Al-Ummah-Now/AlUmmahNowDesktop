using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.PlaylistSuggest;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Shell;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.Playlists;

/// <summary>
/// Studio › Playlists › Suggested (wiki AUN-PLAYLIST-SUGGEST, web <c>SuggestedPlaylists</c>): the channel's suggested
/// playlists with a Suggested / Not now filter, "Last checked", Find suggestions (a queued scan, polled through Core),
/// and one suggestion reviewed in place: tick the videos, name it in English and Arabic, choose its visibility and
/// create it with the existing playlist create (D11), then record it as accepted.
/// </summary>
public sealed partial class SuggestedPlaylistsViewModel : ObservableObject, IDisposable
{
    private static readonly Logger Logger = Log.For("studio-playlist-suggest");

    private readonly StudioShellViewModel _shell;
    private readonly IPlaylistSuggestApi _api;
    private readonly IStudioPlaylistsApi _playlists;
    private readonly string _channelId;
    private readonly CancellationTokenSource _life = new();
    private readonly HashSet<string> _ticked = new(StringComparer.Ordinal);
    private int _generation;
    private int _reviewGeneration;
    private string? _scanKey;

    [ObservableProperty] private PlaylistSuggestionStatus _status = PlaylistSuggestionStatus.Open;
    [ObservableProperty] private IReadOnlyList<PlaylistSuggestionSummary> _items = Array.Empty<PlaylistSuggestionSummary>();
    [ObservableProperty] private string? _nextCursor;
    [ObservableProperty] private DateTimeOffset? _lastScannedAt;
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private bool _isLoadingMore;
    [ObservableProperty] private bool _loadFailed;
    [ObservableProperty] private PlaylistSuggestJob? _activeJob;
    [ObservableProperty] private bool _scanFailed;
    [ObservableProperty] private string? _busyId;

    [ObservableProperty] private string? _reviewingId;
    [ObservableProperty] private PlaylistSuggestion? _review;
    [ObservableProperty] private bool _isLoadingReview;
    [ObservableProperty] private bool _reviewFailed;
    [ObservableProperty] private string _nameEn = "";
    [ObservableProperty] private string _nameAr = "";
    [ObservableProperty] private PlaylistVisibility _visibility = PlaylistVisibility.Public;
    [ObservableProperty] private bool _isCreating;
    [ObservableProperty] private string? _reviewProblemKey;
    [ObservableProperty] private int _tickedCount;

    [ObservableProperty] private StudioPlaylistInfo? _created;
    [ObservableProperty] private string? _errorKey;

    public SuggestedPlaylistsViewModel(StudioShellViewModel shell, IPlaylistSuggestApi api, IStudioPlaylistsApi playlists, string channelId)
    {
        _shell = shell ?? throw new ArgumentNullException(nameof(shell));
        _api = api ?? throw new ArgumentNullException(nameof(api));
        _playlists = playlists ?? throw new ArgumentNullException(nameof(playlists));
        _channelId = channelId;
    }

    public Func<string> Language { get; set; } = () => "en";

    /// <summary>The clock "Last checked" counts from (the demo pins it).</summary>
    public Func<DateTimeOffset> Now { get; set; } = () => DateTimeOffset.UtcNow;

    /// <summary>A playlist was created from a suggestion (the list of playlists puts it first).</summary>
    public event EventHandler<StudioPlaylistInfo>? PlaylistCreated;

    public string ChannelId => _channelId;

    public bool IsScanning => ActiveJob is { IsActive: true };

    public bool IsEmpty => !IsLoading && !LoadFailed && Items.Count == 0;

    public bool CanFind => !IsScanning && !IsLoading;

    public bool IsTicked(string videoId) => _ticked.Contains(videoId);

    public bool AllTicked => Review is { Members.Count: > 0 } r && _ticked.Count == r.Members.Count;

    public bool CanCreate => Review != null && !IsCreating;

    partial void OnIsLoadingChanged(bool value) => NotifyList();
    partial void OnLoadFailedChanged(bool value) => NotifyList();
    partial void OnItemsChanged(IReadOnlyList<PlaylistSuggestionSummary> value) => NotifyList();
    partial void OnActiveJobChanged(PlaylistSuggestJob? value)
    {
        OnPropertyChanged(nameof(IsScanning));
        OnPropertyChanged(nameof(CanFind));
    }
    partial void OnIsCreatingChanged(bool value) => OnPropertyChanged(nameof(CanCreate));
    partial void OnReviewChanged(PlaylistSuggestion? value) => OnPropertyChanged(nameof(CanCreate));

    private void NotifyList()
    {
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(CanFind));
    }

    public async Task SetStatusAsync(PlaylistSuggestionStatus status)
    {
        if (Status == status) return;
        Status = status;
        CloseReview();
        Created = null;
        await LoadAsync();
    }

    /// <summary>The list, a page of 25 at a time. A visit with no scan in the last 7 days queues one on the server.</summary>
    public async Task LoadAsync(bool more = false)
    {
        if (more && (NextCursor == null || IsLoadingMore)) return;
        var generation = more ? _generation : ++_generation;
        if (more) IsLoadingMore = true;
        else
        {
            IsLoading = true;
            LoadFailed = false;
        }
        ErrorKey = null;
        try
        {
            var page = await _api.ListAsync(_channelId, Status, more ? NextCursor : null, PlaylistSuggestText.PageSize, _life.Token);
            if (generation != _generation) return;
            Items = more ? Items.Concat(page.Items.Where(s => Items.All(i => i.Id != s.Id))).ToList() : page.Items;
            NextCursor = page.NextCursor;
            LastScannedAt = page.LastScannedAt;
            if (page.ActiveJob is { IsActive: true } job && ActiveJob?.Id != job.Id) _ = FollowAsync(job);
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
        }
        catch (PlaylistSuggestApiException ex)
        {
            Logger.Warn("playlist suggestions did not load", ex);
            if (generation != _generation) return;
            if (ex.IsFeatureOff) { _ = _shell.RefreshFeaturesAsync(force: true); return; }
            if (ex.Code == "invalid_cursor" && more)
            {
                NextCursor = null;
                return;
            }
            if (more) ErrorKey = "playlistSuggest.loadFailed";
            else LoadFailed = true;
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (more) IsLoadingMore = false;
            else if (generation == _generation) IsLoading = false;
        }
    }

    /// <summary>Find suggestions: queues a scan, follows it, then lists again.</summary>
    public async Task FindAsync()
    {
        if (!CanFind) return;
        ScanFailed = false;
        ErrorKey = null;
        _scanKey ??= _api.NewActionKey();
        try
        {
            var job = await _api.ScanAsync(_channelId, _scanKey, _life.Token);
            _scanKey = null;
            await FollowAsync(job);
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
        }
        catch (PlaylistSuggestApiException ex)
        {
            Logger.Warn("playlist suggestion scan did not start", ex);
            if (ex.IsFeatureOff) { _ = _shell.RefreshFeaturesAsync(force: true); return; }
            ScanFailed = true;
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task FollowAsync(PlaylistSuggestJob job)
    {
        ActiveJob = job;
        try
        {
            var settled = await _api.PollJobAsync(_channelId, job, _life.Token);
            ActiveJob = settled.IsActive ? settled : null;
            if (settled.IsFailed) ScanFailed = true;
            else if (settled.Status == PlaylistSuggestJobStatus.Succeeded) await LoadAsync();
        }
        catch (AuthRequiredException)
        {
            ActiveJob = null;
            _shell.ReportAuthRequired();
        }
        catch (PlaylistSuggestApiException ex)
        {
            Logger.Warn("playlist suggestion scan was not followed", ex);
            ActiveJob = null;
            ScanFailed = true;
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>Review opens the draft in place; Review on the open card (Hide) closes it.</summary>
    public async Task ReviewAsync(string id)
    {
        if (ReviewingId == id)
        {
            CloseReview();
            return;
        }
        var generation = ++_reviewGeneration;
        ReviewingId = id;
        Review = null;
        ReviewFailed = false;
        ReviewProblemKey = null;
        Created = null;
        IsLoadingReview = true;
        try
        {
            var suggestion = await _api.GetAsync(_channelId, id, _life.Token);
            if (generation != _reviewGeneration) return;
            _ticked.Clear();
            foreach (var m in suggestion.Members) _ticked.Add(m.Id);
            var (en, ar) = PlaylistSuggestText.DraftNames(suggestion);
            NameEn = en;
            NameAr = ar;
            Visibility = PlaylistVisibility.Public;
            Review = suggestion;
            NotifyTicks();
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
        }
        catch (PlaylistSuggestApiException ex)
        {
            Logger.Warn("playlist suggestion did not open", ex);
            if (generation != _reviewGeneration) return;
            if (ex.Status == 404) { Items = Items.Where(i => i.Id != id).ToList(); CloseReview(); return; }
            ReviewFailed = true;
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (generation == _reviewGeneration) IsLoadingReview = false;
        }
    }

    public void CloseReview()
    {
        _reviewGeneration++;
        ReviewingId = null;
        Review = null;
        ReviewFailed = false;
        IsLoadingReview = false;
        ReviewProblemKey = null;
        _ticked.Clear();
        NotifyTicks();
    }

    public void ToggleMember(string videoId)
    {
        if (Review == null || IsCreating) return;
        if (!_ticked.Remove(videoId) && Review.Members.Any(m => m.Id == videoId)) _ticked.Add(videoId);
        ReviewProblemKey = null;
        NotifyTicks();
    }

    public void ToggleAll()
    {
        if (Review == null || IsCreating) return;
        if (AllTicked) _ticked.Clear();
        else foreach (var m in Review.Members) _ticked.Add(m.Id);
        ReviewProblemKey = null;
        NotifyTicks();
    }

    private void NotifyTicks()
    {
        TickedCount = _ticked.Count;
        OnPropertyChanged(nameof(AllTicked));
    }

    /// <summary>Creates the playlist with the ticked videos in series order, then records the suggestion as created.</summary>
    public async Task<bool> CreateAsync()
    {
        if (Review is not { } suggestion || IsCreating) return false;
        var en = NameEn.Trim();
        var ar = NameAr.Trim();
        if (en.Length == 0 && ar.Length == 0) { ReviewProblemKey = "playlistSuggest.nameRequired"; return false; }
        var videoIds = suggestion.Members.Where(m => _ticked.Contains(m.Id)).Select(m => m.Id).ToList();
        if (videoIds.Count == 0) { ReviewProblemKey = "playlistSuggest.noneTicked"; return false; }

        IsCreating = true;
        ReviewProblemKey = null;
        try
        {
            // A suggestion keeps its series order: manual order, in the order the videos are sent (D7).
            var draft = new PlaylistDraft { Visibility = Visibility, Sort = new PlaylistSort { Mode = PlaylistSortMode.Manual } };
            draft.Titles["en"] = en;
            draft.Titles["ar"] = ar;
            foreach (var id in videoIds) draft.VideoIds.Add(id);
            var (playlist, _) = await _playlists.CreateAsync(_channelId, draft, _life.Token);
            try
            {
                // Recording it only hides the card; the playlist exists either way (D11).
                await _api.AcceptAsync(_channelId, suggestion.Id, playlist.Id, _api.NewActionKey(), _life.Token);
            }
            catch (Exception ex) when (ex is PlaylistSuggestApiException or OperationCanceledException)
            {
                Logger.Warn("created playlist was not recorded on its suggestion", ex);
            }
            Items = Items.Where(i => i.Id != suggestion.Id).ToList();
            CloseReview();
            Created = playlist;
            PlaylistCreated?.Invoke(this, playlist);
            return true;
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
            return false;
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or OperationCanceledException)
        {
            Logger.Warn("suggested playlist was not created", ex);
            ReviewProblemKey = "playlistSuggest.createFailed";
            return false;
        }
        finally
        {
            IsCreating = false;
        }
    }

    /// <summary>Not now: sets the suggestion aside for the whole team until Show again (D10).</summary>
    public Task DismissAsync(PlaylistSuggestionSummary suggestion) =>
        ChangeAsync(suggestion, () => _api.DismissAsync(_channelId, suggestion.Id, suggestion.Revision, _api.NewActionKey(), _life.Token), "dismiss");

    public Task RestoreAsync(PlaylistSuggestionSummary suggestion) =>
        ChangeAsync(suggestion, () => _api.RestoreAsync(_channelId, suggestion.Id, _api.NewActionKey(), _life.Token), "restore");

    private async Task ChangeAsync(PlaylistSuggestionSummary suggestion, Func<Task> call, string what)
    {
        if (BusyId != null) return;
        BusyId = suggestion.Id;
        ErrorKey = null;
        try
        {
            await call();
            if (ReviewingId == suggestion.Id) CloseReview();
            Items = Items.Where(i => i.Id != suggestion.Id).ToList();
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
        }
        catch (PlaylistSuggestApiException ex)
        {
            Logger.Warn("playlist suggestion " + what + " failed", ex);
            if (ex.IsFeatureOff) { _ = _shell.RefreshFeaturesAsync(force: true); return; }
            if (ex.IsStaleRevision || ex.Status == 404)
            {
                // The group changed since it was listed: show it as it is now.
                await LoadAsync();
                return;
            }
            ErrorKey = "playlistSuggest.actionFailed";
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            BusyId = null;
        }
    }

    public void Dispose() => _life.Cancel();
}
