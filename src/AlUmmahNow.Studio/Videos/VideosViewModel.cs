using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Search;
using AlUmmahNow.Studio.Shell;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.Videos;

/// <summary>
/// The Videos page, as web Studio's: the active channel's videos in one status (Published, Scheduled, Drafts,
/// Processing, In review, Not approved, Failed, each with its count) or Recently deleted, with search (live
/// autocomplete), web's filters and sort, every page as you scroll, selection for bulk edit, single edit, delete to
/// Recently deleted and restore.
/// </summary>
public sealed partial class VideosViewModel : ObservableObject
{
    /// <summary>Days a soft-deleted video can be restored before it is deleted for good.</summary>
    public const int RestoreDays = 30;

    private static readonly Logger Logger = Log.For("videos");

    private readonly StudioShellViewModel _shell;
    private readonly IStudioApi _api;
    private readonly HashSet<string> _selected = new();
    private int _generation;

    [ObservableProperty] private IReadOnlyList<StudioVideo> _items = Array.Empty<StudioVideo>();
    [ObservableProperty] private string? _cursor;
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private string? _errorKey;
    [ObservableProperty] private string? _noticeKey;
    [ObservableProperty] private StudioVisibilityFilter _visibility;
    /// <summary>The list shown: All (every video that is not deleted) unless the server has none, then Published.</summary>
    [ObservableProperty] private StudioContentStatus _status = StudioContentStatus.All;
    [ObservableProperty] private bool _showingDeleted;
    [ObservableProperty] private StudioTypeFilter _type;
    [ObservableProperty] private StudioDurationFilter _duration;
    [ObservableProperty] private string? _categoryFilter;
    [ObservableProperty] private string? _languageFilter;
    [ObservableProperty] private StudioSort _sort;

    /// <summary>"Has title suggestion": only videos with a caption title waiting for review.</summary>
    [ObservableProperty] private bool _titleSuggestionFilter;
    [ObservableProperty] private IReadOnlyDictionary<StudioContentStatus, int>? _counts;

    /// <summary>The Recently deleted list could be read (the server lets owners and admins see it), so its pill shows.</summary>
    [ObservableProperty] private bool _canSeeDeleted;
    [ObservableProperty] private string _query = "";
    [ObservableProperty] private IReadOnlyList<DeletedVideo> _deleted = Array.Empty<DeletedVideo>();
    [ObservableProperty] private AlUmmahNow.Studio.Playlists.PlaylistJobTracker? _playlistJob;

    /// <summary>Reads the state of an add the server queued (over 200 videos), for <see cref="PlaylistJob"/>.</summary>
    public IStudioPlaylistsApi? PlaylistJobs { get; set; }

    /// <summary>The wait between reads of a queued add's state (tests pass a fast one).</summary>
    public Func<TimeSpan, CancellationToken, Task> JobDelay { get; set; } = (t, ct) => Task.Delay(t, ct);

    /// <param name="language">The page language: suggestions show a video's title in it, as its card does.</param>
    public VideosViewModel(StudioShellViewModel shell, IStudioApi api, Func<IReadOnlyList<string>> loadRecents, Action<IReadOnlyList<string>> saveRecents, Func<DateTimeOffset>? now = null, Func<TimeSpan, CancellationToken, Task>? delay = null, Func<string>? language = null)
    {
        _shell = shell;
        _api = api;
        _language = language ?? (() => "en");
        Search = new SuggestViewModel(
            async (text, ct) => (await _api.SuggestAsync(text, _shell.ActiveChannel?.Id, ct).ConfigureAwait(true)).Select(Localized).ToList(),
            text => Items.Select(v => v.TitleFor(_language())),
            loadRecents(),
            saveRecents,
            delay,
            now);
        Search.Submitted += (_, q) =>
        {
            // A search (the page's, or the header's) asks for videos: it leaves Recently deleted.
            if (q.Length > 0) ShowingDeleted = false;
            Query = q;
            _ = LoadAsync();
        };
        _shell.ChannelChanged += (_, _) =>
        {
            Query = "";
            Search.Text = "";
            // The last channel's counts must not sit on this channel's pills while they load.
            Counts = null;
            _ = LoadAsync();
        };
    }

    public SuggestViewModel Search { get; }

    private readonly Func<string> _language;

    /// <summary>
    /// A video suggestion shows the title its card shows (the page language's, see <c>TitleFor</c>). The
    /// API's suggestions carry only the original title, so a video on this page is named from its card.
    /// </summary>
    private Suggestion Localized(Suggestion s) =>
        s.Kind == SuggestionKind.Video && s.Id != null && Items.FirstOrDefault(v => v.Id == s.Id) is { } video
            ? new Suggestion(video.TitleFor(_language()), s.Kind, s.Id, s.Subtitle)
            : s;

    public IReadOnlyCollection<string> Selected => _selected.ToList();

    public bool HasMore => Cursor != null;

    public bool IsSelected(string id) => _selected.Contains(id);

    public void SetSelected(string id, bool selected)
    {
        if (selected && _selected.Count >= MaxEditSelection) return;
        if (selected) _selected.Add(id);
        else _selected.Remove(id);
        OnPropertyChanged(nameof(Selected));
    }

    public void SelectAll(bool selected)
    {
        _selected.Clear();
        // The page's videos only: "Select all matching" is offered again
        _matching.Clear();
        if (selected) foreach (var v in Items.Take(MaxEditSelection)) _selected.Add(v.Id);
        OnPropertyChanged(nameof(Selected));
    }

    private bool _clearing;

    partial void OnVisibilityChanged(StudioVisibilityFilter value) => FiltersChanged();

    partial void OnTypeChanged(StudioTypeFilter value) => FiltersChanged();

    partial void OnDurationChanged(StudioDurationFilter value) => FiltersChanged();

    partial void OnCategoryFilterChanged(string? value) => FiltersChanged();

    partial void OnLanguageFilterChanged(string? value) => FiltersChanged();

    partial void OnSortChanged(StudioSort value) => FiltersChanged();

    partial void OnTitleSuggestionFilterChanged(bool value) => FiltersChanged();

    partial void OnStatusChanged(StudioContentStatus value)
    {
        OnPropertyChanged(nameof(CanScanForReupload));
        OnPropertyChanged(nameof(StatusIsSet));
        if (!_clearing) _ = LoadAsync();
    }

    // The page shows "Load more" (and loads the next page as you scroll) from the cursor: HasMore follows it.
    partial void OnCursorChanged(string? value) => OnPropertyChanged(nameof(HasMore));

    private void FiltersChanged()
    {
        OnPropertyChanged(nameof(IsFiltered));
        OnPropertyChanged(nameof(ActiveFilters));
        OnPropertyChanged(nameof(CanClearAll));
        if (!_clearing) _ = LoadAsync();
    }

    /// <summary>A status pill: that status's videos (it leaves Recently deleted).</summary>
    public void ShowStatus(StudioContentStatus status)
    {
        ShowingDeleted = false;
        Status = status;
    }

    /// <summary>
    /// Opens the Videos view filtered directly to <paramref name="wireStatus"/> (for example clicking
    /// "Failed" or "Processing" on the Dashboard). Clears extra search/filter state and exits Recently deleted
    /// so the target status list is shown immediately in one load.
    /// </summary>
    public void OpenStatus(string? wireStatus)
    {
        var parsed = StudioContent.Parse(wireStatus)
            ?? (string.Equals(wireStatus, "draft", StringComparison.Ordinal) ? StudioContentStatus.Drafts : null);
        if (parsed is not { } target) return;

        _clearing = true;
        try
        {
            ShowingDeleted = false;
            Query = "";
            Search.Text = "";
            Visibility = StudioVisibilityFilter.All;
            Type = StudioTypeFilter.All;
            Duration = StudioDurationFilter.All;
            CategoryFilter = null;
            LanguageFilter = null;
            TitleSuggestionFilter = false;
            Uploaded = StudioUploadedFilter.All;
            DuplicatesFilter = false;
            Status = target;
        }
        finally
        {
            _clearing = false;
        }

        _ = LoadAsync();
    }

    /// <summary>The Recently deleted pill.</summary>
    public void ShowDeleted() => ShowingDeleted = true;

    /// <summary>A filter other than the status is set (web: the search, visibility, type, duration, category or language).</summary>
    public bool IsFiltered => Query.Length > 0 || FiltersSet;

    /// <summary>Only the search narrows the list: the empty list says what was searched for ("No videos match "…"").</summary>
    public bool OnlySearched => Query.Length > 0 && !FiltersSet;

    private bool FiltersSet => Visibility != StudioVisibilityFilter.All || Type != StudioTypeFilter.All
        || Duration != StudioDurationFilter.All || CategoryFilter != null || LanguageFilter != null || TitleSuggestionFilter
        || Uploaded != StudioUploadedFilter.All || DuplicatesFilter;

    partial void OnQueryChanged(string value)
    {
        OnPropertyChanged(nameof(IsFiltered));
        OnPropertyChanged(nameof(CanClearAll));
    }

    /// <summary>"Clear all": every filter back to All and the search emptied, then one reload (never the status or the sort).</summary>
    public void ClearFilters()
    {
        _clearing = true;
        try
        {
            ShowingDeleted = false;
            Status = DefaultStatus;
            Query = "";
            Search.Text = "";
            Visibility = StudioVisibilityFilter.All;
            Type = StudioTypeFilter.All;
            Duration = StudioDurationFilter.All;
            CategoryFilter = null;
            LanguageFilter = null;
            TitleSuggestionFilter = false;
            Uploaded = StudioUploadedFilter.All;
            DuplicatesFilter = false;
        }
        finally
        {
            _clearing = false;
        }

        _ = LoadAsync();
    }

    /// <summary>The count on a status pill, or null before the counts arrive (or when they could not be read).</summary>
    public int? CountOf(StudioContentStatus status) => Counts is { } counts ? counts.TryGetValue(status, out var n) ? n : 0 : null;

    /// <summary>
    /// The empty list's text, as web's: "No videos match these filters." when filtered, else the status's own
    /// ("No drafts. Videos you save without publishing appear here.").
    /// </summary>
    public string EmptyKey => IsFiltered ? "studio.videos.empty.filtered" : "studio.videos.empty." + StudioContent.Wire(Status);

    /// <summary>
    /// "No videos here yet" (or "no results"): the load ended with nothing and no error. Raised whenever any of
    /// its inputs change, so the page never sits blank after a load that found no videos.
    /// </summary>
    public bool ShowEmpty => Items.Count == 0 && !IsLoading && ErrorKey == null && _shell.ActiveChannel != null;

    partial void OnItemsChanged(IReadOnlyList<StudioVideo> value) => OnPropertyChanged(nameof(ShowEmpty));

    partial void OnIsLoadingChanged(bool value) => OnPropertyChanged(nameof(ShowEmpty));

    partial void OnErrorKeyChanged(string? value) => OnPropertyChanged(nameof(ShowEmpty));

    public async Task LoadAsync()
    {
        var gen = Interlocked.Increment(ref _generation);
        _selected.Clear();
        _matching.Clear();
        OnPropertyChanged(nameof(Selected));
        Cursor = null;
        Items = Array.Empty<StudioVideo>();
        var counts = LoadCountsAsync();
        await FetchAsync(gen, null);
        await LoadDeletedAsync();
        await counts;
    }

    /// <summary>Re-reads the count on each status pill. Without them the pills show their names only, as web's do.</summary>
    public async Task LoadCountsAsync()
    {
        if (_shell.ActiveChannel is not { } channel)
        {
            Counts = null;
            return;
        }

        try
        {
            var counts = await _api.ContentCountsAsync(channel.Id);
            if (_shell.ActiveChannel?.Id == channel.Id) Counts = counts;
        }
        catch (Exception ex) when (ex is StudioApiException || ex is RateLimitedException)
        {
            Logger.Warn("video counts unavailable", ex);
            Counts = null;
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
        }
    }

    /// <summary>Re-reads Recently deleted from the server.</summary>
    public async Task LoadDeletedAsync()
    {
        if (_shell.ActiveChannel is not { } channel)
        {
            Deleted = Array.Empty<DeletedVideo>();
            CanSeeDeleted = false;
            return;
        }

        try
        {
            var list = await _api.ListDeletedAsync(channel.Id);
            if (_shell.ActiveChannel?.Id != channel.Id) return;
            Deleted = list;
            CanSeeDeleted = true;
        }
        catch (StudioApiException ex) when (ex.Status == 403)
        {
            // Owner-only on the server; editors simply don't see the list (or its pill).
            Logger.Info("recently deleted is not this account's");
            Deleted = Array.Empty<DeletedVideo>();
            CanSeeDeleted = false;
            ShowingDeleted = false;
        }
        catch (Exception ex) when (ex is StudioApiException || ex is RateLimitedException)
        {
            // Offline, busy or a server error: the pill (and the list, if open) stays as it was until the next read.
            Logger.Warn("recently deleted unavailable", ex);
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
        }
    }

    public Task LoadMoreAsync() => Cursor == null || IsLoading ? Task.CompletedTask : FetchAsync(_generation, Cursor);

    public async Task<bool> SaveAsync(string videoId, VideoChanges changes)
    {
        if (_shell.ActiveChannel is not { } channel) return false;
        try
        {
            await _api.UpdateVideoAsync(channel.Id, videoId, changes);
            NoticeKey = "studio.videos.saved";
            await RefreshOneAsync(videoId);
            return true;
        }
        catch (Exception ex) when (Handle(ex, "studio.videos.saveFailed"))
        {
            return false;
        }
    }

    /// <summary>Applies the same changes to every selected video.</summary>
    public async Task<bool> BulkEditAsync(BulkVideoChanges changes)
    {
        if (_shell.ActiveChannel is not { } channel || _selected.Count == 0 || changes.IsEmpty) return false;
        var ids = _selected.ToList();
        try
        {
            await _api.BulkUpdateAsync(channel.Id, ids, changes);
            Logger.Info($"bulk edit applied to {ids.Count} videos");
            NoticeKey = "studio.videos.bulkSaved";
            await LoadAsync();
            return true;
        }
        catch (Exception ex) when (Handle(ex, "studio.videos.saveFailed"))
        {
            return false;
        }
    }

    /// <summary>
    /// Adds the selected videos (up to 1000) in one request. Over 200, the server continues the rest as a queued job,
    /// followed in <see cref="PlaylistJob"/> with its progress and Retry.
    /// </summary>
    public async Task<bool> AddSelectedToPlaylistAsync(string playlistId, string playlistTitle = "")
    {
        if (_shell.ActiveChannel is not { } channel || _selected.Count == 0) return false;
        if (_selected.Count > StudioPlaylists.BulkMax)
        {
            ErrorKey = "studio.videos.playlistTooMany";
            return false;
        }
        try
        {
            var result = await _api.AddToPlaylistAsync(channel.Id, playlistId, _selected.ToList());
            if (result.Status == "failed")
            {
                ErrorKey = "studio.videos.saveFailed";
                return false;
            }
            if (result.Status == "queued" && result.JobId != null && PlaylistJobs != null)
            {
                NoticeKey = null;
                var job = new AlUmmahNow.Studio.Playlists.PlaylistJobTracker(PlaylistJobs, channel.Id, playlistId, playlistTitle,
                    new PlaylistAddJob { Id = result.JobId, Status = "queued", Total = result.Pending }, JobDelay, _shell.ReportAuthRequired, CancellationToken.None);
                PlaylistJob = job;
                _ = job.FollowAsync();
                return true;
            }
            NoticeKey = "studio.videos.addedToPlaylist";
            return true;
        }
        catch (Exception ex) when (Handle(ex, "studio.videos.saveFailed"))
        {
            return false;
        }
    }

    /// <summary>Hides a finished playlist job's line.</summary>
    public void DismissPlaylistJob() => PlaylistJob = null;

    /// <summary>Soft delete: gone from the channel at once, restorable for 30 days. The UI confirms first.</summary>
    public async Task<int> DeleteAsync(IReadOnlyCollection<string> videoIds)
    {
        if (_shell.ActiveChannel is not { } channel || videoIds.Count == 0) return 0;
        try
        {
            var outcome = await _api.DeleteVideosAsync(channel.Id, videoIds.ToList());
            var gone = outcome.Succeeded.ToHashSet();
            Items = Items.Where(v => !gone.Contains(v.Id)).ToList();
            foreach (var id in gone) _selected.Remove(id);
            OnPropertyChanged(nameof(Selected));
            if (outcome.Failed.Count > 0)
            {
                Logger.Warn($"{outcome.Failed.Count} of {videoIds.Count} deletes refused");
                ErrorKey = "studio.videos.deleteFailed";
            }

            if (gone.Count > 0) NoticeKey = "studio.videos.movedToDeleted";
            await LoadDeletedAsync();
            await LoadCountsAsync();
            return gone.Count;
        }
        catch (Exception ex) when (Handle(ex, "studio.videos.deleteFailed"))
        {
            return 0;
        }
    }

    public async Task<bool> RestoreAsync(string videoId)
    {
        if (_shell.ActiveChannel is not { } channel) return false;
        try
        {
            var outcome = await _api.RestoreVideosAsync(channel.Id, new[] { videoId });
            if (outcome.Failed.Count > 0)
            {
                ErrorKey = "studio.videos.restoreFailed";
                await LoadDeletedAsync();
                return false;
            }

            NoticeKey = "studio.videos.restored";
            await LoadAsync();
            return true;
        }
        catch (Exception ex) when (Handle(ex, "studio.videos.restoreFailed"))
        {
            return false;
        }
    }

    /// <summary>"Delete permanently": queued for the hourly cleanup. The UI confirms first: it can't be undone.</summary>
    public async Task<bool> DeleteNowAsync(string videoId)
    {
        if (_shell.ActiveChannel is not { } channel) return false;
        try
        {
            var outcome = await _api.PurgeVideosAsync(channel.Id, new[] { videoId });
            if (outcome.Failed.Count > 0) ErrorKey = "studio.videos.deleteFailed";
            else NoticeKey = "studio.videos.deletedForever";
            await LoadDeletedAsync();
            await LoadCountsAsync();
            return outcome.Failed.Count == 0;
        }
        catch (Exception ex) when (Handle(ex, "studio.videos.deleteFailed"))
        {
            return false;
        }
    }

    private async Task FetchAsync(int gen, string? cursor)
    {
        if (_shell.ActiveChannel is not { } channel)
        {
            // No channel (signed out, switching): an older load must not leave the spinner on.
            if (gen == _generation) IsLoading = false;
            return;
        }

        IsLoading = true;
        ErrorKey = null;
        try
        {
            var page = await _api.ListContentAsync(new StudioContentQuery
            {
                ChannelId = channel.Id,
                Status = Status,
                Text = Query,
                Visibility = Visibility,
                Type = Type,
                Duration = Duration,
                Category = CategoryFilter,
                Language = LanguageFilter,
                Sort = Sort,
                HasTitleSuggestion = TitleSuggestionFilter,
                Uploaded = Uploaded,
                HasDuplicates = DuplicatesFilter,
                Cursor = cursor,
            });
            if (gen != _generation) return;
            var fresh = page.Items;
            // The cursor first: the page draws the list (and its "Load more") when Items changes. Set after it, the
            // button was drawn while there was no next page yet and never shown, so the list stopped at 30 (0.1.7).
            Cursor = page.Cursor;
            Items = cursor == null ? fresh.ToList() : Items.Concat(fresh).GroupBy(v => v.Id).Select(g => g.First()).ToList();
        }
        catch (StudioApiException ex) when (gen == _generation && ex.Status == 400 && Status == StudioContentStatus.All && !_allUnsupported)
        {
            // An older server: no status=all. Published is the default there (and loads at once)
            Logger.Info("status=all refused: " + ex.Message);
            AllUnsupported();
        }
        catch (Exception ex) when (gen == _generation && Handle(ex, "studio.videos.loadFailed"))
        {
        }
        catch (Exception ex) when (gen != _generation && Stale(ex))
        {
            // A page of an older list (a filter or status changed since): its error isn't the newer list's.
        }
        finally
        {
            if (gen == _generation) IsLoading = false;
        }
    }

    private async Task RefreshOneAsync(string videoId)
    {
        if (_shell.ActiveChannel is not { } channel) return;
        try
        {
            var fresh = await _api.GetVideoAsync(channel.Id, videoId);
            // The single-video answer may not carry the Studio status; the list's still holds
            Items = Items.Select(v =>
            {
                if (v.Id != videoId) return v;
                fresh.StudioStatus ??= v.StudioStatus;
                return fresh;
            }).ToList();
        }
        catch (StudioApiException ex)
        {
            Logger.Warn("video refresh failed", ex);
        }
    }

    /// <summary>The failure of a load that a newer one replaced: only signing in again still matters.</summary>
    private bool Stale(Exception ex)
    {
        switch (ex)
        {
            case AuthRequiredException:
                _shell.ReportAuthRequired();
                return true;
            case StudioApiException or RateLimitedException or OperationCanceledException:
                Logger.Info("an older videos page failed: " + ex.Message);
                return true;
            default:
                return false;
        }
    }

    private bool Handle(Exception ex, string key)
    {
        switch (ex)
        {
            case AuthRequiredException:
                _shell.ReportAuthRequired();
                return true;
            case StudioApiException { HidesFeature: true } off:
                // 404 feature_off / 402: the feature isn't this person's. No text; the features re-read hides its entry point.
                Logger.Info(key + ": feature off: " + off.Message);
                ErrorKey = null;
                _ = _shell.RefreshFeaturesAsync(force: true);
                return true;
            case StudioApiException api:
                Logger.Warn(key, api);
                ErrorKey = api.Status == 403 ? "studio.videos.notAllowed" : api.Status == null ? "studio.error.offline"
                    : VideoTitleText.IsTooLong(api) ? VideoTitleText.TooLongKey : key;
                return true;
            case RateLimitedException:
                ErrorKey = "studio.error.server";
                return true;
            case OperationCanceledException:
                // Nothing to report; the caller's finally block stops the spinner.
                return true;
            default:
                return false;
        }
    }
}
