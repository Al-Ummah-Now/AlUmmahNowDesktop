using System.Collections.ObjectModel;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Studio;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.Customization;

public enum PickerKind { Video, Playlist, Channel }

/// <summary>
/// Pick videos, playlists or channels for a section (web VideoPicker, PlaylistPicker, ChannelPicker and SelectedList):
/// the channel's own list as soon as it opens, a page at a time; typing matches it at once and asks the search index
/// for more; a video can also be added by its link. The picked items keep their order, with move and remove.
/// With <see cref="Max"/> 1 a pick replaces the current one.
/// </summary>
public sealed partial class PickerViewModel : ObservableObject
{
    /// <summary>The search index is asked once typing has paused this long.</summary>
    public static readonly TimeSpan SearchDebounce = TimeSpan.FromMilliseconds(300);

    /// <summary>Channels are searched from two characters.</summary>
    public const int MinChannelQuery = 2;

    /// <summary>Most viewed channels per page, before anything is typed.</summary>
    public const int ChannelPage = 20;

    private static readonly Logger Logger = Log.For("layout");

    private readonly IStudioLayoutApi _api;
    private readonly string _channelId;
    private readonly Func<string> _language;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly List<SectionItem> _listed = new();
    private string? _next;
    private bool _opened;
    private CancellationTokenSource? _search;

    public PickerViewModel(IStudioLayoutApi api, string channelId, Func<string> language, PickerKind kind, int max, bool anyChannel,
        IEnumerable<SectionItem>? picked = null, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _api = api;
        _channelId = channelId;
        _language = language;
        _delay = delay ?? Task.Delay;
        Kind = kind;
        Max = Math.Max(1, max);
        AnyChannel = anyChannel;
        foreach (var item in picked ?? Enumerable.Empty<SectionItem>()) Selected.Add(item);
        Selected.CollectionChanged += (_, _) => Changed();
    }

    public PickerKind Kind { get; }
    public int Max { get; }

    /// <summary>Featured videos take any public video by its link; the spotlight takes only this channel's.</summary>
    public bool AnyChannel { get; }

    public bool Single => Max == 1;

    /// <summary>In the order they will show on the channel.</summary>
    public ObservableCollection<SectionItem> Selected { get; } = new();

    /// <summary>What the list offers now: the channel's own, matched, then what the search index found.</summary>
    public ObservableCollection<SectionItem> Options { get; } = new();

    [ObservableProperty]
    private string _query = "";

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private bool _loadFailed;

    [ObservableProperty]
    private string _paste = "";

    [ObservableProperty]
    private bool _pasteError;

    [ObservableProperty]
    private bool _isPasting;

    public bool Full => Kind == PickerKind.Channel ? Selected.Count >= Max : !Single && Selected.Count >= Max;

    public bool HasMore => _next != null && Query.Trim().Length == 0;

    /// <summary>The count line under a multi-pick list ("3 of 20 selected").</summary>
    public bool ShowsCount => !Single;

    public string EmptyKey => Kind switch
    {
        PickerKind.Video => "studio.sections.form.noVideos",
        PickerKind.Playlist => "studio.sections.form.noPlaylists",
        _ => "studio.sections.form.noChannelsFound",
    };

    public string SearchKey => Kind switch
    {
        PickerKind.Video => "studio.sections.form.searchVideos",
        PickerKind.Playlist => "studio.sections.form.searchPlaylists",
        _ => "studio.sections.form.searchChannels",
    };

    /// <summary>Raised when the picked items change.</summary>
    public event EventHandler? SelectionChanged;

    public bool IsSelected(SectionItem item) => Selected.Any(s => s.Id == item.Id);

    /// <summary>An option that can't be picked: the list is full, or (channels) it's featured already.</summary>
    public bool IsDisabled(SectionItem item) => IsSelected(item) ? Kind == PickerKind.Channel : Full;

    /// <summary>Lists the channel's own (most viewed channels for the channel picker) the first time it's shown.</summary>
    public Task OpenAsync() => _opened ? Task.CompletedTask : ReloadAsync();

    public async Task ReloadAsync()
    {
        _opened = true;
        _listed.Clear();
        _next = null;
        await PageAsync(null);
    }

    /// <summary>The next page of the channel's own list.</summary>
    public Task MoreAsync() => HasMore && !IsLoading ? PageAsync(_next) : Task.CompletedTask;

    private async Task PageAsync(string? cursor)
    {
        IsLoading = true;
        LoadFailed = false;
        try
        {
            var page = await FirstAsync(cursor);
            foreach (var item in page.Items)
            {
                if (_listed.All(l => l.Id != item.Id)) _listed.Add(item);
            }

            _next = page.Next;
            if (Query.Trim().Length == 0) Show(_listed);
        }
        catch (Exception e) when (e is StudioApiException or RateLimitedException or HttpRequestException or AuthRequiredException)
        {
            Logger.Warn($"picker list not loaded ({Kind})", e);
            LoadFailed = true;
        }
        finally
        {
            IsLoading = false;
            OnPropertyChanged(nameof(HasMore));
        }
    }

    private async Task<PickPage> FirstAsync(string? cursor)
    {
        switch (Kind)
        {
            case PickerKind.Video:
                return await _api.ChannelVideosAsync(_channelId, cursor, _language());
            case PickerKind.Playlist:
                return await _api.ChannelPlaylistsAsync(_channelId, cursor, _language());
            default:
                var offset = int.TryParse(cursor, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var o) ? o : 0;
                var found = await _api.SuggestAsync("", "channel", null, ChannelPage, offset);
                var channels = found.Where(c => c.Id != _channelId).ToList();
                return new PickPage(channels, found.Count >= ChannelPage ? (offset + ChannelPage).ToString(System.Globalization.CultureInfo.InvariantCulture) : null);
        }
    }

    private void Show(IEnumerable<SectionItem> items)
    {
        Options.Clear();
        foreach (var item in items) Options.Add(item);
    }

    partial void OnQueryChanged(string value)
    {
        _search?.Cancel();
        OnPropertyChanged(nameof(HasMore));
        var q = value.Trim();
        if (Kind == PickerKind.Channel) q = q.TrimStart('@');
        if (q.Length == 0 || (Kind == PickerKind.Channel && q.Length < MinChannelQuery))
        {
            Show(_listed);
            return;
        }

        // What's listed already matches at once; the search index adds older (or other channels') ones
        var local = Kind == PickerKind.Channel ? new List<SectionItem>() : _listed.Where(i => i.Label.Contains(q, StringComparison.CurrentCultureIgnoreCase)).ToList();
        Show(local);
        var cts = _search = new CancellationTokenSource();
        _ = SearchAsync(q, local, cts);
    }

    private async Task SearchAsync(string q, List<SectionItem> local, CancellationTokenSource cts)
    {
        try
        {
            await _delay(SearchDebounce, cts.Token);
            if (cts.IsCancellationRequested) return;
            IsLoading = true;
            var type = Kind switch { PickerKind.Video => "video", PickerKind.Playlist => "playlist", _ => "channel" };
            var channel = Kind == PickerKind.Channel || (Kind == PickerKind.Video && AnyChannel) ? null : _channelId;
            var found = await _api.SuggestAsync(q, type, channel, 10, 0, cts.Token);
            if (cts.IsCancellationRequested) return;
            var more = found.Where(f => (Kind != PickerKind.Channel || f.Id != _channelId) && local.All(l => l.Id != f.Id)).ToList();
            Show(local.Concat(more));
        }
        catch (OperationCanceledException)
        {
            // typed again
        }
        catch (Exception e) when (e is StudioApiException or RateLimitedException or HttpRequestException or AuthRequiredException)
        {
            // What's listed stays; the index only adds to it
            Logger.Warn($"picker search failed ({Kind})", e);
        }
        finally
        {
            if (ReferenceEquals(_search, cts)) IsLoading = false;
        }
    }

    /// <summary>Picks or unpicks an option (a single pick replaces the current one).</summary>
    public void Toggle(SectionItem item)
    {
        if (IsSelected(item))
        {
            // A featured channel is marked in the list, not taken out from it
            if (Kind == PickerKind.Channel) return;
            Remove(Selected.IndexOf(Selected.First(s => s.Id == item.Id)));
        }
        else if (Single)
        {
            Selected.Clear();
            Selected.Add(item);
        }
        else if (!Full)
        {
            Selected.Add(item);
        }
    }

    public void MoveUp(int index)
    {
        if (index > 0 && index < Selected.Count) Selected.Move(index, index - 1);
    }

    public void MoveDown(int index)
    {
        if (index >= 0 && index < Selected.Count - 1) Selected.Move(index, index + 1);
    }

    public void Remove(int index)
    {
        if (index >= 0 && index < Selected.Count) Selected.RemoveAt(index);
    }

    public bool CanAddPasted => Kind == PickerKind.Video && Paste.Trim().Length > 0 && !IsPasting && !Full;

    partial void OnPasteChanged(string value)
    {
        PasteError = false;
        OnPropertyChanged(nameof(CanAddPasted));
    }

    partial void OnIsPastingChanged(bool value) => OnPropertyChanged(nameof(CanAddPasted));

    /// <summary>Adds the video a pasted link or id names, when visitors can see it (and, for the spotlight, it's this channel's).</summary>
    public async Task AddPastedAsync()
    {
        if (Kind != PickerKind.Video) return;
        var id = SectionRules.ExtractVideoId(Paste);
        PasteError = false;
        if (id == null)
        {
            PasteError = true;
            return;
        }

        IsPasting = true;
        try
        {
            var video = await _api.VideoAsync(id, _language());
            if (video == null || !video.IsPublic || (!AnyChannel && video.ChannelId != _channelId))
            {
                PasteError = true;
                return;
            }

            if (!IsSelected(video.Item)) Toggle(video.Item);
            Paste = "";
        }
        catch (Exception e) when (e is StudioApiException or RateLimitedException or HttpRequestException or AuthRequiredException)
        {
            Logger.Warn("pasted video not found", e);
            PasteError = true;
        }
        finally
        {
            IsPasting = false;
        }
    }

    private void Changed()
    {
        OnPropertyChanged(nameof(Full));
        OnPropertyChanged(nameof(CanAddPasted));
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }
}
