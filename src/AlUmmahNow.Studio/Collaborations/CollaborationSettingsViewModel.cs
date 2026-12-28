using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Studio;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.Collaborations;

/// <summary>Who may invite a channel, where its joined videos show, and the channels it takes no invitations from.</summary>
public sealed partial class CollaborationSettingsViewModel : ObservableObject
{
    private static readonly Logger Logger = Log.For("collaboration-settings");

    private readonly ICollaborationsApi _api;
    private readonly string _channelId;
    private readonly Action _authRequired;
    private readonly HashSet<string> _allowed = new();
    private CollaborationSettings _saved = new();
    private string? _cursor;
    private bool _taking;

    [ObservableProperty] private CollaboratorsPhase _phase = CollaboratorsPhase.Loading;
    [ObservableProperty] private CollaborationAudience _whoCanInvite;
    [ObservableProperty] private bool _showInTabs = true;
    [ObservableProperty] private IReadOnlyList<CollaborationChannel> _refused = Array.Empty<CollaborationChannel>();
    [ObservableProperty] private bool _hasMore;
    [ObservableProperty] private bool _isSaving;

    /// <summary>What the last action did.</summary>
    [ObservableProperty] private CollaborationNotice? _notice;

    public CollaborationSettingsViewModel(ICollaborationsApi api, string channelId, Action? authRequired = null)
    {
        _api = api;
        _channelId = channelId;
        _authRequired = authRequired ?? (() => { });
    }

    public bool HasChanges => Phase == CollaboratorsPhase.Ready && (WhoCanInvite != _saved.WhoCanInvite || ShowInTabs != _saved.ShowInTabs || _allowed.Count > 0);
    public bool CanSave => HasChanges && !IsSaving;

    partial void OnWhoCanInviteChanged(CollaborationAudience value) => Edited();

    partial void OnShowInTabsChanged(bool value) => Edited();

    partial void OnIsSavingChanged(bool value) => OnPropertyChanged(nameof(CanSave));

    private void Edited()
    {
        if (_taking) return;
        Notice = null;
        OnPropertyChanged(nameof(HasChanges));
        OnPropertyChanged(nameof(CanSave));
    }

    /// <summary>Allowed again with the next save.</summary>
    public bool IsAllowed(string channelId) => _allowed.Contains(channelId);

    public bool CanAllow => _allowed.Count < CollaborationSettings.MaxAllow;

    public void Allow(string channelId)
    {
        if (!CanAllow || !_allowed.Add(channelId)) return;
        Edited();
        OnPropertyChanged(nameof(Refused));
    }

    private void Take(CollaborationSettings settings)
    {
        _taking = true;
        _saved = settings;
        _allowed.Clear();
        _cursor = settings.RefusedCursor;
        WhoCanInvite = settings.WhoCanInvite;
        ShowInTabs = settings.ShowInTabs;
        Refused = settings.RefusedChannels;
        HasMore = _cursor != null;
        Phase = CollaboratorsPhase.Ready;
        _taking = false;
        OnPropertyChanged(nameof(HasChanges));
        OnPropertyChanged(nameof(CanSave));
    }

    public async Task LoadAsync()
    {
        if (Phase != CollaboratorsPhase.Ready) Phase = CollaboratorsPhase.Loading;
        await RunAsync(async () => Take(await _api.CollaborationSettingsAsync(_channelId)), _ =>
        {
            if (Phase != CollaboratorsPhase.Ready) Phase = CollaboratorsPhase.Failed;
        });
    }

    public async Task LoadMoreAsync()
    {
        if (_cursor is not { } cursor) return;
        await RunAsync(async () =>
        {
            var page = await _api.CollaborationSettingsAsync(_channelId, cursor);
            if (_cursor != cursor) return;
            var known = Refused.Select(c => c.Id).ToHashSet();
            _cursor = page.RefusedCursor;
            Refused = Refused.Concat(page.RefusedChannels.Where(c => !known.Contains(c.Id))).ToList();
            HasMore = _cursor != null;
        }, _ => Notice = new CollaborationNotice("studio.collab.loadFailed", IsError: true));
    }

    public async Task SaveAsync()
    {
        if (!CanSave) return;
        IsSaving = true;
        Notice = null;
        await RunAsync(async () =>
        {
            Take(await _api.SaveCollaborationSettingsAsync(_channelId, new CollaborationSettingsChange(
                ShowInTabs != _saved.ShowInTabs ? ShowInTabs : null,
                WhoCanInvite != _saved.WhoCanInvite ? WhoCanInvite : null,
                _allowed.Count > 0 ? _allowed.OrderBy(id => id, StringComparer.Ordinal).ToList() : null)));
            Notice = new CollaborationNotice("studio.collab.settings.saved");
        }, ex => Notice = new CollaborationNotice(CollaboratorsViewModel.MessageOf(ex), IsError: true));
        IsSaving = false;
    }

    private async Task RunAsync(Func<Task> action, Action<Exception> failed)
    {
        try
        {
            await action();
        }
        catch (AuthRequiredException)
        {
            _authRequired();
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            Logger.Warn("collaboration settings", ex);
            failed(ex);
        }
    }
}
