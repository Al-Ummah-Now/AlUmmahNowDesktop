using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Duplicates;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.PlaylistSuggest;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Shell;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.Playlists;

/// <summary>
/// Studio → Playlists, as the web's Manage Playlists: the channel's playlists with search and Show more, Edit, View
/// and Delete (asks first), and New playlist. Editing and creating happen in <see cref="Editor"/>.
/// </summary>
public sealed partial class PlaylistsViewModel : ObservableObject
{
    private static readonly Logger Logger = Log.For("studio-playlists");
    private readonly StudioShellViewModel _shell;
    private readonly IStudioPlaylistsApi _api;
    private readonly IStudioApi _videos;
    private readonly IDuplicatesApi? _duplicatesApi;
    private readonly IPlaylistSuggestApi? _suggestApi;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private int _generation;
    private CancellationTokenSource? _searchDelay;

    [ObservableProperty] private IReadOnlyList<StudioPlaylistInfo> _items = Array.Empty<StudioPlaylistInfo>();
    [ObservableProperty] private string? _cursor;
    [ObservableProperty] private string _search = "";
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private bool _isLoadingMore;
    [ObservableProperty] private bool _loadFailed;
    [ObservableProperty] private bool _moreFailed;
    [ObservableProperty] private bool _searched;
    [ObservableProperty] private string? _deletingId;
    [ObservableProperty] private string? _errorKey;
    [ObservableProperty] private PlaylistEditorViewModel? _editor;

    // Studio › Playlists › Suggested (wiki AUN-PLAYLIST-SUGGEST): the banner's count and the Suggested view.
    [ObservableProperty] private int _suggestionCount;
    [ObservableProperty] private SuggestedPlaylistsViewModel? _suggested;
    private int _suggestionGeneration;

    public PlaylistsViewModel(StudioShellViewModel shell, IStudioPlaylistsApi api, IStudioApi videos, Func<TimeSpan, CancellationToken, Task>? delay = null, IDuplicatesApi? duplicatesApi = null,
        IPlaylistSuggestApi? suggestApi = null)
    {
        _shell = shell;
        _api = api;
        _videos = videos;
        _duplicatesApi = duplicatesApi;
        _suggestApi = suggestApi;
        _delay = delay ?? ((t, ct) => Task.Delay(t, ct));
        _shell.ChannelChanged += (_, _) =>
        {
            Editor?.Dispose();
            Editor = null;
            CloseSuggested();
            SuggestionCount = 0;
            Items = Array.Empty<StudioPlaylistInfo>();
            Cursor = null;
            ErrorKey = null;
            OnPropertyChanged(nameof(IsAvailable));
            if (IsAvailable) _ = LoadAsync();
        };
        _shell.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(StudioShellViewModel.Features)) return;
            OnPropertyChanged(nameof(CanSuggest));
            if (!CanSuggest)
            {
                CloseSuggested();
                SuggestionCount = 0;
            }
            else if (ChannelId != null && Editor == null)
            {
                _ = LoadSuggestionCountAsync();
            }
        };
    }

    /// <summary>The playlistSuggestions switch is on for this person and they manage playlists here (D13, D15); hidden otherwise.</summary>
    public bool CanSuggest => _suggestApi != null && IsAvailable && _shell.Features.IsOn(UserFeatures.PlaylistSuggestions);

    /// <summary>The banner above the list: shown only when open suggestions exist.</summary>
    public bool ShowSuggestionBanner => CanSuggest && Suggested == null && SuggestionCount > 0;

    partial void OnSuggestionCountChanged(int value) => OnPropertyChanged(nameof(ShowSuggestionBanner));

    partial void OnSuggestedChanged(SuggestedPlaylistsViewModel? value) => OnPropertyChanged(nameof(ShowSuggestionBanner));

    /// <summary>How many open suggestions the channel has (the first 50, like the web's banner). A failure leaves the banner out.</summary>
    public async Task LoadSuggestionCountAsync()
    {
        if (!CanSuggest || ChannelId is not { } channel) return;
        var generation = ++_suggestionGeneration;
        try
        {
            var page = await _suggestApi!.ListAsync(channel, PlaylistSuggestionStatus.Open, null, PlaylistSuggestText.BannerLimit);
            if (generation == _suggestionGeneration && channel == ChannelId) SuggestionCount = page.Items.Count;
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
        }
        catch (Exception ex) when (ex is PlaylistSuggestApiException or OperationCanceledException)
        {
            Logger.Warn("playlist suggestion count did not load", ex);
            if (generation == _suggestionGeneration) SuggestionCount = 0;
        }
    }

    /// <summary>Studio › Playlists › Suggested.</summary>
    public SuggestedPlaylistsViewModel? OpenSuggested()
    {
        if (!CanSuggest || ChannelId is not { } channel) return null;
        Editor?.Dispose();
        Editor = null;
        Suggested?.Dispose();
        var vm = new SuggestedPlaylistsViewModel(_shell, _suggestApi!, _api, channel) { Language = Language, Now = Now };
        vm.PlaylistCreated += (_, created) =>
        {
            Items = new[] { created }.Concat(Items.Where(p => p.Id != created.Id)).ToList();
            OnPropertyChanged(nameof(IsEmpty));
        };
        Suggested = vm;
        _ = vm.LoadAsync();
        return vm;
    }

    /// <summary>Back to Playlists from Suggested; the banner counts again.</summary>
    public void CloseSuggested()
    {
        if (Suggested == null) return;
        Suggested.Dispose();
        Suggested = null;
        _ = LoadSuggestionCountAsync();
    }

    /// <summary>Open playlist, from the notice after creating one from a suggestion.</summary>
    public Task OpenCreatedAsync(StudioPlaylistInfo playlist)
    {
        CloseSuggested();
        return EditAsync(playlist);
    }

    /// <summary>Asks before deleting: "studio.playlists.deleteConfirm" with the playlist's name.</summary>
    public Func<string, object[], Task<bool>> Confirm { get; set; } = (_, _) => Task.FromResult(false);

    public Func<string> Language { get; set; } = () => "en";

    /// <summary>The clock Suggested's "Last checked" counts from (the demo pins it).</summary>
    public Func<DateTimeOffset> Now { get; set; } = () => DateTimeOffset.UtcNow;

    public string? ChannelId => _shell.ActiveChannel?.Id;

    public bool IsAvailable => _shell.ActiveChannel?.Can("playlist.manage") == true;

    public bool IsEmpty => !IsLoading && !LoadFailed && Items.Count == 0;

    /// <summary>The empty list's text: nothing matches the search, or no playlists yet.</summary>
    public string EmptyKey => Searched ? "studio.playlist.noMatchingPlaylists" : "studio.playlist.noPlaylists";

    partial void OnSearchChanged(string value)
    {
        _searchDelay?.Cancel();
        var cts = _searchDelay = new CancellationTokenSource();
        _ = DebouncedAsync(cts.Token);
    }

    private async Task DebouncedAsync(CancellationToken ct)
    {
        try
        {
            await _delay(TimeSpan.FromMilliseconds(300), ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (!ct.IsCancellationRequested) await LoadAsync();
    }

    public async Task LoadAsync(bool more = false)
    {
        if (ChannelId is not { } channel || !IsAvailable) return;
        if (more && (Cursor == null || IsLoadingMore)) return;
        var generation = more ? _generation : ++_generation;
        if (more) IsLoadingMore = true;
        else
        {
            IsLoading = true;
            if (string.IsNullOrWhiteSpace(Search)) _ = LoadSuggestionCountAsync();
        }
        LoadFailed = false;
        MoreFailed = false;
        try
        {
            var page = await _api.ListAsync(channel, Search, more ? Cursor : null, StudioPlaylists.PageSize);
            if (generation != _generation || channel != ChannelId) return;
            Items = more ? Items.Concat(page.Items.Where(p => Items.All(i => i.Id != p.Id))).ToList() : page.Items;
            Cursor = page.Cursor;
            Searched = !string.IsNullOrWhiteSpace(Search);
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or OperationCanceledException)
        {
            Logger.Warn("playlists did not load", ex);
            if (generation != _generation) return;
            if (more) MoreFailed = true;
            else LoadFailed = true;
        }
        finally
        {
            if (generation == _generation)
            {
                IsLoading = false;
                IsLoadingMore = false;
                OnPropertyChanged(nameof(IsEmpty));
                OnPropertyChanged(nameof(EmptyKey));
            }
        }
    }

    public async Task DeleteAsync(StudioPlaylistInfo playlist)
    {
        if (ChannelId is not { } channel || DeletingId != null) return;
        if (!await Confirm("studio.playlists.deleteConfirm", new object[] { playlist.TitleIn(Language()) })) return;
        DeletingId = playlist.Id;
        ErrorKey = null;
        try
        {
            await _api.DeleteAsync(channel, playlist.Id);
            Items = Items.Where(p => p.Id != playlist.Id).ToList();
            OnPropertyChanged(nameof(IsEmpty));
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or OperationCanceledException)
        {
            Logger.Warn("playlist was not deleted", ex);
            ErrorKey = "studio.playlist.deleteFailed";
        }
        finally
        {
            DeletingId = null;
        }
    }

    /// <summary>Opens a playlist in the editor (web PlaylistEditor).</summary>
    public async Task EditAsync(StudioPlaylistInfo playlist)
    {
        if (ChannelId is not { } channel) return;
        var editor = new PlaylistEditorViewModel(_shell, _api, _videos, channel, playlist, _delay, _duplicatesApi, _suggestApi) { Language = Language, Confirm = Confirm };
        Editor?.Dispose();
        Editor = editor;
        await editor.LoadAsync();
    }

    /// <summary>New playlist (web NewPlaylistPage): names, visibility, order and optional videos.</summary>
    public PlaylistEditorViewModel? New()
    {
        if (ChannelId is not { } channel) return null;
        var editor = new PlaylistEditorViewModel(_shell, _api, _videos, channel, null, _delay, _duplicatesApi, _suggestApi) { Language = Language, Confirm = Confirm };
        editor.Created += (_, created) =>
        {
            Items = new[] { created }.Concat(Items.Where(p => p.Id != created.Id)).ToList();
            OnPropertyChanged(nameof(IsEmpty));
        };
        Editor?.Dispose();
        Editor = editor;
        // A new playlist's videos are optional; the picker is open from the start, as on the web.
        editor.OpenPicker();
        return editor;
    }

    /// <summary>Back to all playlists, with the editor's changes in the list.</summary>
    public void CloseEditor()
    {
        if (Editor is { Playlist: { } saved } && Items.Any(p => p.Id == saved.Id))
        {
            Items = Items.Select(p => p.Id == saved.Id ? saved : p).ToList();
        }
        Editor?.Dispose();
        Editor = null;
    }
}
