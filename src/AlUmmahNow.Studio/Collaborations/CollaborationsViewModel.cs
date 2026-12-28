using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Shell;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.Collaborations;

/// <summary>What the page says after an answer: an i18n key, and the video it is about.</summary>
public sealed record CollaborationNotice(string Key, LocalizedText? Title = null, bool IsError = false);

/// <summary>
/// Content → Collaborations, as web Studio's: the invitations waiting for the active channel and the videos it joined. While
/// the feature is off nothing of it exists (<see cref="IsVisible"/>).
/// </summary>
public sealed partial class CollaborationsViewModel : ObservableObject
{
    private static readonly Logger Logger = Log.For("collaborations");

    private readonly StudioShellViewModel _shell;
    private readonly ICollaborationsApi _api;
    private readonly Dictionary<string, CollaborationPreview> _previews = new();
    private readonly Dictionary<string, Task<CollaborationPreview?>> _asking = new();
    private string? _cursor;
    private int _generation;
    private string? _channelId;

    /// <summary>The invitation a notice or a link asked for: it stays on top.</summary>
    private string? _pinned;

    [ObservableProperty] private bool _isVisible;
    [ObservableProperty] private bool _joined;
    [ObservableProperty] private CollaboratorsPhase _phase = CollaboratorsPhase.Loading;
    [ObservableProperty] private IReadOnlyList<Collaboration> _rows = Array.Empty<Collaboration>();
    [ObservableProperty] private int _waiting;
    [ObservableProperty] private string? _busyId;
    [ObservableProperty] private bool _hasMore;
    [ObservableProperty] private bool _loadingMore;
    [ObservableProperty] private CollaborationNotice? _notice;

    public CollaborationsViewModel(StudioShellViewModel shell, ICollaborationsApi api)
    {
        _shell = shell;
        _api = api;
        shell.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(StudioShellViewModel.Features)) Follow();
        };
        shell.ChannelChanged += (_, _) => Follow();
        Follow();
    }

    public ICollaborationsApi Api => _api;
    public string? ChannelId => _channelId;

    /// <summary>The settings are for those who can edit the channel.</summary>
    public bool ShowsSettings => IsVisible && _shell.ActiveChannel?.Can("channel.edit") == true;

    public void ReportAuthRequired() => _shell.ReportAuthRequired();

    /// <summary>The channel or the switch changed: start again, and read how many invitations wait.</summary>
    private void Follow()
    {
        var visible = _shell.Features.IsOn(UserFeatures.Collaborations) && _shell.ActiveChannel?.Can("video.view_private") == true;
        var channelId = _shell.ActiveChannel?.Id;
        if (channelId != _channelId)
        {
            _generation++;
            (_channelId, _pinned, _cursor) = (channelId, null, null);
            _previews.Clear();
            _asking.Clear();
            Waiting = 0;
            Notice = null;
            Joined = false;
            HasMore = false;
            Rows = Array.Empty<Collaboration>();
            Phase = CollaboratorsPhase.Loading;
            OnPropertyChanged(nameof(ChannelId));
        }
        else if (visible == IsVisible)
        {
            return;
        }

        IsVisible = visible;
        OnPropertyChanged(nameof(ShowsSettings));
        if (visible) _ = CountAsync();
    }

    /// <summary>Only the badge, for the tab that is not open.</summary>
    public async Task CountAsync()
    {
        if (_channelId is not { } channelId) return;
        try
        {
            var page = await _api.CollaborationsAsync(channelId, joined: false);
            if (channelId == _channelId) Waiting = page.Waiting;
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or AuthRequiredException)
        {
            Logger.Warn("invitations were not counted", ex);
        }
    }

    public async Task ShowAsync(bool joined)
    {
        if (joined == Joined) return;
        Joined = joined;
        _pinned = null;
        Notice = null;
        Rows = Array.Empty<Collaboration>();
        await LoadAsync();
    }

    /// <summary>One invitation or joined video, on top of its list. Null when it cannot be read.</summary>
    public async Task<Collaboration?> FindAsync(string id)
    {
        try
        {
            return await _api.CollaborationAsync(id);
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or AuthRequiredException)
        {
            Logger.Warn("an invitation did not load", ex);
            return null;
        }
    }

    public async Task OpenAsync(Collaboration row)
    {
        Joined = row.State == CollaborationState.Accepted;
        _pinned = row.IsOpen ? row.Id : null;
        Rows = row.IsOpen ? new[] { row } : Array.Empty<Collaboration>();
        await LoadAsync();
        Notice = row.IsOpen ? null : new CollaborationNotice("studio.collab.invitationClosed", IsError: true);
    }

    public async Task LoadAsync()
    {
        if (_channelId is not { } channelId || !IsVisible) return;
        var current = ++_generation;
        if (Rows.Count == 0) Phase = CollaboratorsPhase.Loading;
        try
        {
            var page = await _api.CollaborationsAsync(channelId, Joined);
            if (current != _generation) return;
            var pinned = _pinned == null ? null : page.Items.FirstOrDefault(r => r.Id == _pinned) ?? Rows.FirstOrDefault(r => r.Id == _pinned);
            Rows = (pinned == null ? page.Items : page.Items.Where(r => r.Id != pinned.Id).Prepend(pinned)).ToList();
            _cursor = page.Cursor;
            HasMore = _cursor != null;
            Waiting = page.Waiting;
            Phase = CollaboratorsPhase.Ready;
        }
        catch (AuthRequiredException)
        {
            if (current == _generation) _shell.ReportAuthRequired();
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            if (current != _generation) return;
            Logger.Warn("collaborations did not load", ex);
            if (ex is StudioApiException { IsFeatureOff: true }) _ = _shell.RefreshFeaturesAsync(force: true);
            if (Rows.Count == 0) Phase = CollaboratorsPhase.Failed;
            else Notice = new CollaborationNotice("studio.collab.loadFailed", IsError: true);
        }
    }

    public async Task LoadMoreAsync()
    {
        if (_cursor is not { } cursor || LoadingMore || _channelId is not { } channelId) return;
        LoadingMore = true;
        var current = _generation;
        try
        {
            var page = await _api.CollaborationsAsync(channelId, Joined, cursor);
            if (current != _generation) return;
            var known = Rows.Select(r => r.Id).ToHashSet();
            Rows = Rows.Concat(page.Items.Where(r => !known.Contains(r.Id))).ToList();
            _cursor = page.Cursor;
            HasMore = _cursor != null;
            Waiting = page.Waiting;
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or AuthRequiredException)
        {
            if (current != _generation) return;
            Logger.Warn("more collaborations did not load", ex);
            Notice = new CollaborationNotice("studio.collab.loadFailed", IsError: true);
        }
        finally
        {
            LoadingMore = false;
        }
    }

    /// <summary>What plays before an answer, asked for once. Null while it is not known, also when it could not be read.</summary>
    /// <param name="fresh">Asks again: it was not ready or could not be read, or its address to play is old.</param>
    public Task<CollaborationPreview?> PreviewAsync(Collaboration row, bool fresh = false)
    {
        if (!fresh && _previews.TryGetValue(row.Id, out var known)) return Task.FromResult<CollaborationPreview?>(known);
        if (row.Item == null) return Task.FromResult<CollaborationPreview?>(null);
        if (_asking.TryGetValue(row.Id, out var asking)) return asking;
        var ask = AskAsync();
        if (!ask.IsCompleted) _asking[row.Id] = ask;
        return ask;

        async Task<CollaborationPreview?> AskAsync()
        {
            try
            {
                return _previews[row.Id] = await _api.CollaborationPreviewAsync(row.Id);
            }
            catch (Exception ex) when (ex is StudioApiException or RateLimitedException or AuthRequiredException)
            {
                Logger.Warn("an invitation's preview did not load", ex);
                return null;
            }
            finally
            {
                _asking.Remove(row.Id);
            }
        }
    }

    public async Task AnswerAsync(Collaboration row, CollaborationAnswer answer)
    {
        if (BusyId != null) return;
        BusyId = row.Id;
        Notice = null;
        try
        {
            await _api.AnswerCollaborationAsync(row.Id, answer);
            Rows = Rows.Where(r => r.Id != row.Id).ToList();
            if (row.State == CollaborationState.Waiting) Waiting = Math.Max(0, Waiting - 1);
            Notice = answer switch
            {
                CollaborationAnswer.Accept => new CollaborationNotice("studio.collab.acceptedNotice", row.Item?.Title),
                CollaborationAnswer.Withdraw => new CollaborationNotice("studio.collab.leftNotice", row.Item?.Title),
                _ => new CollaborationNotice("studio.collab.declinedNotice"),
            };
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            Logger.Warn("an invitation was not answered", ex);
            var key = CollaboratorsViewModel.MessageOf(ex);
            if (key == "studio.collab.invitationClosed") _pinned = null;
            await LoadAsync();
            Notice = new CollaborationNotice(key, IsError: true);
        }
        finally
        {
            BusyId = null;
        }
    }
}
