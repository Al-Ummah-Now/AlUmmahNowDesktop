using AlUmmahNow.App.ViewModels;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Duplicates;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.PlaylistSuggest;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Shell;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.Playlists;

/// <summary>
/// One playlist, as the web's PlaylistEditor (or NewPlaylistPage when <see cref="IsNew"/>): English and Arabic names and
/// descriptions, Public / Unlisted / Private, the order (manual or automatic by a field and direction), the cover, and
/// its videos (move up / down, remove, add from the channel). Adds over 200 videos continue as a server job, shown with
/// its progress and Retry; the server flags failed jobs to admin.
/// </summary>
public sealed partial class PlaylistEditorViewModel : ObservableObject, IDisposable
{
    private static readonly Logger Logger = Log.For("studio-playlists");
    private readonly StudioShellViewModel _shell;
    private readonly IStudioPlaylistsApi _api;
    private readonly IStudioApi _videos;
    private readonly IDuplicatesApi? _duplicatesApi;
    private readonly IPlaylistSuggestApi? _suggestApi;
    private readonly string _channelId;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly CancellationTokenSource _life = new();
    private CancellationTokenSource? _pickerDelay;
    private int _pickerGeneration;
    private int _loadGeneration;
    private bool _loadingMore;
    private bool _pickerLoadingMore;
    private bool _detailsLoaded;

    [ObservableProperty] private StudioPlaylistInfo? _playlist;
    [ObservableProperty] private string _nameEn = "";
    [ObservableProperty] private string _nameAr = "";
    [ObservableProperty] private string _descriptionEn = "";
    [ObservableProperty] private string _descriptionAr = "";
    [ObservableProperty] private PlaylistVisibility _visibility = PlaylistVisibility.Public;
    [ObservableProperty] private PlaylistSortMode _sortMode = PlaylistSortMode.Manual;
    [ObservableProperty] private PlaylistSortField _sortField = PlaylistSortField.Added;
    [ObservableProperty] private PlaylistSortDirection _sortDirection = PlaylistSortDirection.Desc;
    [ObservableProperty] private string? _coverVideoId;
    [ObservableProperty] private IReadOnlyList<StudioPlaylistItem> _items = Array.Empty<StudioPlaylistItem>();
    [ObservableProperty] private int? _nextOffset;
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private bool _loadFailed;
    [ObservableProperty] private bool _isSaving;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string? _noticeKey;
    [ObservableProperty] private object[] _noticeArgs = Array.Empty<object>();
    [ObservableProperty] private bool _noticeIsError;
    [ObservableProperty] private PlaylistJobTracker? _job;
    [ObservableProperty] private PlaylistDuplicatesViewModel? _duplicates;

    // The video picker (web VideoPicker): the channel's videos, searched and paged; picked in the order chosen.
    [ObservableProperty] private bool _isPicking;
    [ObservableProperty] private string _pickerSearch = "";
    [ObservableProperty] private string _pickerFormat = "all";
    [ObservableProperty] private IReadOnlyList<StudioVideo> _pickerVideos = Array.Empty<StudioVideo>();
    [ObservableProperty] private string? _pickerCursor;
    [ObservableProperty] private bool _pickerLoading;
    [ObservableProperty] private bool _pickerFailed;
    [ObservableProperty] private IReadOnlyList<string> _picked = Array.Empty<string>();

    // The picker's Suggested rows (wiki AUN-PLAYLIST-SUGGEST D14): the series' next videos, its gaps, then related ones.
    [ObservableProperty] private IReadOnlyList<SuggestedVideo> _suggestedVideos = Array.Empty<SuggestedVideo>();
    private readonly HashSet<string> _suggestedShown = new(StringComparer.Ordinal);
    private CancellationTokenSource? _suggestedDelay;
    private int _suggestedGeneration;
    private string? _suggestedSeed;

    public PlaylistEditorViewModel(StudioShellViewModel shell, IStudioPlaylistsApi api, IStudioApi videos, string channelId, StudioPlaylistInfo? playlist,
        Func<TimeSpan, CancellationToken, Task>? delay = null, IDuplicatesApi? duplicatesApi = null,
        IPlaylistSuggestApi? suggestApi = null)
    {
        _shell = shell;
        _api = api;
        _videos = videos;
        _duplicatesApi = duplicatesApi;
        _suggestApi = suggestApi;
        _channelId = channelId;
        _delay = delay ?? ((t, ct) => Task.Delay(t, ct));
        if (playlist != null) Fill(playlist);
        _shell.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(StudioShellViewModel.Features))
            {
                OnPropertyChanged(nameof(CanFindDuplicates));
                if (!CanFindDuplicates) CloseDuplicates();
                if (!CanSuggestVideos) SuggestedVideos = Array.Empty<SuggestedVideo>();
            }
        };
    }

    public Func<string> Language { get; set; } = () => "en";

    /// <summary>Raised when a new playlist was created (it is then edited in place).</summary>
    public event EventHandler<StudioPlaylistInfo>? Created;

    public bool IsNew => Playlist == null;

    /// <summary>Studio playlist editor › Find duplicates: hidden unless studioDuplicates is on and playlist exists.</summary>
    public bool CanFindDuplicates => !IsNew && _duplicatesApi != null && _shell.Features.IsOn(UserFeatures.StudioDuplicates) && (_shell.ActiveChannel?.Can("playlist.manage") ?? false);

    /// <summary>The picker's Suggested rows exist only when the playlistSuggestions switch is on here (hidden when off).</summary>
    public bool CanSuggestVideos => _suggestApi != null && _shell.Features.IsOn(UserFeatures.PlaylistSuggestions) && (_shell.ActiveChannel?.Can("playlist.manage") ?? false);

    public bool IsManual => SortMode == PlaylistSortMode.Manual;

    public bool CanSave => !IsSaving && (NameEn.Trim().Length > 0 || NameAr.Trim().Length > 0);

    /// <summary>Videos the picker lists that are already in the playlist ("In playlist").</summary>
    public bool InPlaylist(string videoId) => Items.Any(i => i.Id == videoId);

    /// <summary>Videos of the playlist that can be its cover.</summary>
    public IReadOnlyList<StudioPlaylistVideo> CoverChoices => Items.Where(i => i.Video != null).Select(i => i.Video!).ToList();

    /// <summary>
    /// A picker row's second line: "In playlist", "Short" and, once ticked, its place in the order the videos are
    /// added ("Order 2"); empty when none applies.
    /// </summary>
    public string PickerMeta(string videoId, AlUmmahNow.App.I18n.Localizer l)
    {
        var meta = new List<string>();
        if (InPlaylist(videoId)) meta.Add(l["studio.playlists.inPlaylist"]);
        if (PickerVideos.FirstOrDefault(v => v.Id == videoId) is { IsShort: true }) meta.Add(l["studio.playlists.shortBadge"]);
        var order = Picked.ToList().IndexOf(videoId);
        if (order >= 0) meta.Add(l.Format("studio.playlists.pickOrder", order + 1));
        return l.Join(meta);
    }

    public string Notice(AlUmmahNow.App.I18n.Localizer l) => NoticeKey == null ? "" : l.Format(NoticeKey, NoticeArgs);

    private void Say(string key, bool error = false, params object[] args)
    {
        NoticeArgs = args;
        NoticeIsError = error;
        NoticeKey = key;
    }

    partial void OnNameEnChanged(string value) => OnPropertyChanged(nameof(CanSave));
    partial void OnNameArChanged(string value) => OnPropertyChanged(nameof(CanSave));
    partial void OnIsSavingChanged(bool value) => OnPropertyChanged(nameof(CanSave));
    partial void OnPlaylistChanged(StudioPlaylistInfo? value)
    {
        OnPropertyChanged(nameof(IsNew));
        OnPropertyChanged(nameof(CanFindDuplicates));
    }
    partial void OnSortModeChanged(PlaylistSortMode value) => OnPropertyChanged(nameof(IsManual));
    partial void OnItemsChanged(IReadOnlyList<StudioPlaylistItem> value)
    {
        OnPropertyChanged(nameof(CoverChoices));
        OnPropertyChanged(nameof(VideosCount));
    }

    private void Fill(StudioPlaylistInfo p)
    {
        Playlist = p;
        NameEn = p.TitleLocalized.TryGetValue("en", out var en) ? en : p.TitleLocalized.ContainsKey("ar") ? "" : p.Title;
        NameAr = p.TitleLocalized.TryGetValue("ar", out var ar) ? ar : "";
        DescriptionEn = p.DescriptionLocalized.TryGetValue("en", out var den) ? den : p.DescriptionLocalized.ContainsKey("ar") ? "" : p.Description;
        DescriptionAr = p.DescriptionLocalized.TryGetValue("ar", out var dar) ? dar : "";
        Visibility = p.Visibility;
        SortMode = p.Sort.Mode;
        SortField = p.Sort.Field;
        SortDirection = p.Sort.Direction;
        CoverVideoId = p.CoverVideoId;
    }

    private PlaylistDraft Draft()
    {
        var d = new PlaylistDraft
        {
            Visibility = Visibility,
            Sort = new PlaylistSort { Mode = SortMode, Field = SortField, Direction = SortDirection },
            CoverVideoId = CoverVideoId,
        };
        d.Titles["en"] = NameEn;
        d.Titles["ar"] = NameAr;
        d.Descriptions["en"] = DescriptionEn;
        d.Descriptions["ar"] = DescriptionAr;
        return d;
    }

    /// <summary>The videos in the header: the playlist's own count once known.</summary>
    public int VideosCount => Math.Max(Playlist?.VideosCount ?? 0, Items.Count);

    /// <summary>
    /// The playlist's videos, first page (or the next with <paramref name="more"/>). The first load fills the form;
    /// later loads (after an add, a finished job, a new order) keep what was typed and take only the order, as the
    /// web's <c>load(true)</c>.
    /// </summary>
    public async Task LoadAsync(bool more = false)
    {
        if (Playlist is not { } p || (more && (NextOffset == null || _loadingMore))) return;
        var generation = more ? _loadGeneration : ++_loadGeneration;
        if (more) _loadingMore = true;
        else IsLoading = true;
        LoadFailed = false;
        try
        {
            var page = await _api.ItemsAsync(_channelId, p.Id, more ? NextOffset ?? 0 : 0, StudioPlaylists.ItemsPageSize, _life.Token);
            if (generation != _loadGeneration) return;
            Items = more ? Items.Concat(page.Items.Where(i => Items.All(x => x.Id != i.Id))).ToList() : page.Items;
            NextOffset = page.NextOffset;
            if (!more)
            {
                var latest = page.Playlist.Id.Length > 0 ? page.Playlist : p;
                if (_detailsLoaded)
                {
                    Playlist = latest;
                    SortMode = latest.Sort.Mode;
                    SortField = latest.Sort.Field;
                    SortDirection = latest.Sort.Direction;
                }
                else
                {
                    Fill(latest);
                    _detailsLoaded = true;
                }
                OnPropertyChanged(nameof(VideosCount));
            }
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or OperationCanceledException)
        {
            Logger.Warn("playlist videos did not load", ex);
            if (generation == _loadGeneration) LoadFailed = true;
        }
        finally
        {
            if (more) _loadingMore = false;
            else if (generation == _loadGeneration) IsLoading = false;
        }
    }

    /// <summary>Creates the playlist (with the picked videos), or saves its details.</summary>
    public async Task<bool> SaveAsync()
    {
        if (!CanSave)
        {
            Say("studio.playlist.nameRequired", error: true);
            return false;
        }
        IsSaving = true;
        NoticeKey = null;
        try
        {
            if (Playlist is { } p)
            {
                Playlist = await _api.SaveAsync(_channelId, p.Id, Draft(), _life.Token);
                OnPropertyChanged(nameof(VideosCount));
                Say("studio.playlists.detailsSaved");
                return true;
            }

            var draft = Draft();
            foreach (var id in Picked) draft.VideoIds.Add(id);
            var (created, add) = await _api.CreateAsync(_channelId, draft, _life.Token);
            Playlist = created;
            _detailsLoaded = true;
            Picked = Array.Empty<string>();
            Created?.Invoke(this, created);
            var title = created.TitleIn(Language());
            if (add != null) Report(add, title, created: true);
            else Say("studio.playlists.createdPlaylist", false, title);
            await LoadAsync();
            return true;
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
            return false;
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or OperationCanceledException)
        {
            Logger.Warn("playlist was not saved", ex);
            Say(IsNew ? "studio.playlist.createFailed" : "studio.playlist.updateFailed", error: true);
            return false;
        }
        finally
        {
            IsSaving = false;
        }
    }

    /// <summary>
    /// Changes the order: saved at once, as on the web, and only the order (unsaved names and descriptions stay
    /// unsaved); an automatic order sorts the videos again. When it fails, the order goes back.
    /// </summary>
    public async Task SetSortAsync(PlaylistSortMode mode, PlaylistSortField field, PlaylistSortDirection direction)
    {
        var before = (SortMode, SortField, SortDirection);
        if (before == (mode, field, direction)) return;
        SortMode = mode;
        SortField = field;
        SortDirection = direction;
        if (Playlist is not { } p) return;
        IsBusy = true;
        try
        {
            var saved = await _api.SaveAsync(_channelId, p.Id, new PlaylistDraft { SortOnly = true, Sort = new PlaylistSort { Mode = mode, Field = field, Direction = direction } }, _life.Token);
            Playlist = saved;
            Say("studio.playlists.sortSaved");
            await LoadAsync();
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or OperationCanceledException)
        {
            Logger.Warn("playlist order was not saved", ex);
            (SortMode, SortField, SortDirection) = before;
            Say("studio.playlists.sortFailed", error: true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public bool CanMoveUp(StudioPlaylistItem item) => IsManual && !IsBusy && Items.Count > 0 && Items[0].Id != item.Id;

    public bool CanMoveDown(StudioPlaylistItem item) => IsManual && !IsBusy && Items.Count > 0 && Items[Items.Count - 1].Id != item.Id;

    public Task MoveUpAsync(StudioPlaylistItem item) => MoveAsync(item, -1);

    public Task MoveDownAsync(StudioPlaylistItem item) => MoveAsync(item, 1);

    private async Task MoveAsync(StudioPlaylistItem item, int by)
    {
        if (Playlist is not { } p || !IsManual) return;
        var list = Items.ToList();
        var i = list.FindIndex(x => x.Id == item.Id);
        var j = i + by;
        if (i < 0 || j < 0 || j >= list.Count) return;
        (list[i], list[j]) = (list[j], list[i]);
        var before = Items;
        Items = list;
        IsBusy = true;
        try
        {
            // The whole loaded order; ids not yet loaded keep their place after them (mergePlaylistOrder on the server).
            await _api.ReorderAsync(_channelId, p.Id, list.Select(x => x.Id).ToList(), _life.Token);
            Say("studio.playlists.orderSaved");
        }
        catch (AuthRequiredException)
        {
            Items = before;
            _shell.ReportAuthRequired();
        }
        catch (StudioApiException ex) when (ex.Status == 409)
        {
            Items = before;
            Say("studio.playlists.autoNoDrag", error: true);
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or OperationCanceledException)
        {
            Logger.Warn("playlist was not reordered", ex);
            Items = before;
            Say("studio.playlist.reorderFailed", error: true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Asks before a video leaves the playlist ("studio.playlist.removeConfirm", the video's title).</summary>
    public Func<string, object[], Task<bool>> Confirm { get; set; } = (_, _) => Task.FromResult(true);

    /// <summary>Removes a video after asking; the video itself is not deleted.</summary>
    public async Task RemoveAsync(StudioPlaylistItem item)
    {
        if (Playlist is not { } p) return;
        var title = item.Video?.TitleIn(Language()) ?? item.Id;
        if (!await Confirm("studio.playlist.removeConfirm", new object[] { title })) return;
        IsBusy = true;
        try
        {
            await _api.RemoveAsync(_channelId, p.Id, new[] { item.Id }, _life.Token);
            Items = Items.Where(x => x.Id != item.Id).ToList();
            // The next page starts one earlier now, so no video is skipped
            if (NextOffset is int next) NextOffset = Math.Max(0, next - 1);
            if (Playlist is { } now)
            {
                now.VideosCount = Math.Max(0, now.VideosCount - 1);
                OnPropertyChanged(nameof(VideosCount));
            }
            if (CoverVideoId == item.Id) CoverVideoId = null;
            Say("studio.playlists.removedOne", false, title);
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or OperationCanceledException)
        {
            Logger.Warn("video was not removed from the playlist", ex);
            Say("studio.playlist.removeFailed", error: true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ---- Adding videos

    public void OpenPicker()
    {
        IsPicking = true;
        if (PickerVideos.Count == 0) _ = LoadPickerAsync();
        _ = LoadSuggestedVideosAsync();
    }

    partial void OnPickedChanged(IReadOnlyList<string> value)
    {
        if (!IsPicking || !CanSuggestVideos) return;
        _suggestedDelay?.Cancel();
        var cts = _suggestedDelay = new CancellationTokenSource();
        _ = SuggestedDebounceAsync(cts.Token);
    }

    private async Task SuggestedDebounceAsync(CancellationToken ct)
    {
        try
        {
            await _delay(TimeSpan.FromMilliseconds(400), ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (!ct.IsCancellationRequested) await LoadSuggestedVideosAsync();
    }

    /// <summary>
    /// The Suggested rows for the playlist and the newest picked videos (the seed). Rows tapped here keep their place
    /// when the seed changes because of that tap. A failure hides the rows; picking below still works.
    /// </summary>
    public async Task LoadSuggestedVideosAsync()
    {
        if (!CanSuggestVideos || _suggestApi == null)
        {
            SuggestedVideos = Array.Empty<SuggestedVideo>();
            return;
        }
        var seed = PlaylistSuggestText.Seed(Picked);
        var playlistId = Playlist?.Id;
        var seedKey = (playlistId ?? "") + "|" + string.Join(",", seed);
        if (seedKey == _suggestedSeed && SuggestedVideos.Count > 0) return;
        _suggestedSeed = seedKey;
        if (playlistId == null && seed.Count == 0)
        {
            SuggestedVideos = Array.Empty<SuggestedVideo>();
            return;
        }
        var generation = ++_suggestedGeneration;
        try
        {
            var found = await _suggestApi.SuggestedVideosAsync(_channelId, playlistId, seed, PlaylistSuggestText.SuggestedVideosLimit, _life.Token);
            if (generation != _suggestedGeneration) return;
            var keep = SuggestedVideos.Where(s => _suggestedShown.Contains(s.Video.Id)).ToList();
            var kept = new HashSet<string>(keep.Select(s => s.Video.Id), StringComparer.Ordinal);
            SuggestedVideos = keep
                .Concat(found.Where(s => !kept.Contains(s.Video.Id) && !InPlaylist(s.Video.Id)))
                .Take(PlaylistSuggestText.SuggestedVideosLimit)
                .ToList();
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
        }
        catch (Exception ex) when (ex is PlaylistSuggestApiException or OperationCanceledException)
        {
            Logger.Warn("suggested videos did not load", ex);
            if (generation == _suggestedGeneration) SuggestedVideos = Array.Empty<SuggestedVideo>();
        }
    }

    /// <summary>Ticking a Suggested row picks the video exactly like ticking it in the list below.</summary>
    public void ToggleSuggested(string videoId)
    {
        _suggestedShown.Add(videoId);
        TogglePick(videoId);
    }

    public void ClosePicker()
    {
        IsPicking = false;
        if (!IsNew) Picked = Array.Empty<string>();
    }

    partial void OnPickerSearchChanged(string value)
    {
        _pickerDelay?.Cancel();
        var cts = _pickerDelay = new CancellationTokenSource();
        _ = PickerDebounceAsync(cts.Token);
    }

    partial void OnPickerFormatChanged(string value) => _ = LoadPickerAsync();

    private async Task PickerDebounceAsync(CancellationToken ct)
    {
        try
        {
            await _delay(TimeSpan.FromMilliseconds(300), ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (!ct.IsCancellationRequested) await LoadPickerAsync();
    }

    /// <summary>The channel's videos for the picker, a page at a time (Videos / Shorts filter as the web's Format).</summary>
    public async Task LoadPickerAsync(bool more = false)
    {
        if (more && (PickerCursor == null || _pickerLoadingMore)) return;
        var generation = more ? _pickerGeneration : ++_pickerGeneration;
        if (more) _pickerLoadingMore = true;
        PickerLoading = true;
        PickerFailed = false;
        try
        {
            // The server filters Videos / Shorts (format), so every page is full
            var format = PickerFormat switch { "videos" => "video", "shorts" => "short", _ => null };
            var page = await _videos.ListVideosAsync(new StudioVideoQuery { ChannelId = _channelId, Text = PickerSearch, Cursor = more ? PickerCursor : null, Limit = 30, Format = format }, _life.Token);
            if (generation != _pickerGeneration) return;
            var rows = page.Items.Where(v => format == null || (format == "short") == v.IsShort).ToList();
            PickerVideos = more ? PickerVideos.Concat(rows.Where(v => PickerVideos.All(x => x.Id != v.Id))).ToList() : rows;
            PickerCursor = page.Cursor;
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or OperationCanceledException)
        {
            Logger.Warn("videos for the picker did not load", ex);
            if (generation == _pickerGeneration) PickerFailed = true;
        }
        finally
        {
            if (more) _pickerLoadingMore = false;
            if (generation == _pickerGeneration) PickerLoading = false;
        }
    }

    /// <summary>Picks or unpicks a video; picked videos are added in the order chosen.</summary>
    public void TogglePick(string videoId)
    {
        if (InPlaylist(videoId)) return;
        Picked = Picked.Contains(videoId) ? Picked.Where(i => i != videoId).ToList()
            : Picked.Count >= StudioPlaylists.BulkMax ? Picked
            : Picked.Concat(new[] { videoId }).ToList();
    }

    public void SelectAllOnPage()
    {
        var add = PickerVideos.Select(v => v.Id).Where(id => !InPlaylist(id) && !Picked.Contains(id));
        Picked = Picked.Concat(add).Take(StudioPlaylists.BulkMax).ToList();
    }

    public void ClearPicked() => Picked = Array.Empty<string>();

    /// <summary>Adds the picked videos to this playlist in one request; over 200 the rest continues as a server job.</summary>
    public async Task AddPickedAsync()
    {
        if (Playlist is not { } p || Picked.Count == 0) return;
        var title = p.TitleIn(Language());
        IsBusy = true;
        try
        {
            var result = await _api.AddAsync(_channelId, p.Id, Picked, _life.Token);
            Picked = Array.Empty<string>();
            IsPicking = false;
            Report(result, title, created: false);
            await LoadAsync();
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
        }
        catch (StudioApiException ex) when (ex.Status == 403)
        {
            Say("studio.playlists.addForbidden", true, title);
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or OperationCanceledException)
        {
            Logger.Warn("videos were not added to the playlist", ex);
            Say("studio.playlists.addFailed", true, title);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>What an add did, as the web's BulkAddNotice says it; a queued add is then followed as a job.</summary>
    private void Report(PlaylistAddResult add, string title, bool created)
    {
        if (add.Status == "failed")
        {
            Say(created ? "studio.playlists.createdAddFailed" : "studio.playlists.addFailed", true, title);
            return;
        }
        if (add.Status == "queued" && add.JobId != null && Playlist is { } p)
        {
            NoticeKey = null;
            var job = new PlaylistJobTracker(_api, _channelId, p.Id, title, new PlaylistAddJob { Id = add.JobId, Status = "queued", Total = add.Pending },
                _delay, _shell.ReportAuthRequired, _life.Token);
            job.Succeeded += async (_, _) => await LoadAsync();
            Job = job;
            _ = job.FollowAsync();
            return;
        }
        if (created && add.Added == 0) Say("studio.playlists.createdPlaylist", false, title);
        else if (add.Added == 0) Say("studio.playlists.addNothingNew", false, title);
        else Say(add.Added == 1 ? "studio.playlists.addDoneOne" : "studio.playlists.addDoneOther", false, add.Added == 1 ? title : add.Added, title);
    }

    public async Task<PlaylistDuplicatesViewModel?> OpenDuplicatesAsync()
    {
        if (!CanFindDuplicates || Playlist is not { } p || _duplicatesApi == null) return null;
        CloseDuplicates();
        var vm = new PlaylistDuplicatesViewModel(_duplicatesApi, DuplicatePlaylistCollectionType.Channel, p.Id, p.TitleIn(Language()), _delay, onAuthRequired: _shell.ReportAuthRequired)
        {
            Confirm = Confirm,
        };
        vm.FeatureOff += (_, _) =>
        {
            _ = _shell.RefreshFeaturesAsync(force: true);
            CloseDuplicates();
        };
        vm.PlaylistChanged += (_, _) => _ = LoadAsync();
        Duplicates = vm;
        await vm.LoadAsync();
        return vm;
    }

    public void CloseDuplicates()
    {
        Duplicates?.Dispose();
        Duplicates = null;
    }

    public void Dispose()
    {
        CloseDuplicates();
        _pickerDelay?.Cancel();
        _suggestedDelay?.Cancel();
        _life.Cancel();
        _life.Dispose();
    }
}
