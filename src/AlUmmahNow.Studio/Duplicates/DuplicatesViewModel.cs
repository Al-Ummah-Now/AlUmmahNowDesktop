using AlUmmahNow.App.ViewModels;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Duplicates;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Shell;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.Duplicates;

public enum DuplicatesTab
{
    Groups,
    Trash,
}

/// <summary>
/// Studio › Content › Duplicates (AUN-DUPLICATES): scan status, group list with confidence &amp; channel filters,
/// side-by-side comparison, keeper pin, dismissal ("Not duplicates"), selected removal to trash, bulk exact removal
/// with server-generated preview counts, Trash with restore, and exponential-backoff job polling with Retry.
/// </summary>
public sealed partial class DuplicatesViewModel : ObservableObject, IDisposable
{
    private static readonly Logger Logger = Log.For("studio-duplicates");

    private readonly StudioShellViewModel _shell;
    private readonly IDuplicatesApi _api;
    private readonly Func<TimeSpan, CancellationToken, Task>? _delay;
    private readonly Func<double>? _jitter;
    private readonly CancellationTokenSource _life = new();

    private readonly HashSet<string> _selectedRemoveIds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _pollingJobIds = new(StringComparer.Ordinal);
    private Func<Task>? _retryFailedAction;
    private int _groupsGeneration;
    private int _trashGeneration;
    private int _groupDetailGeneration;

    [ObservableProperty] private DuplicatesTab _tab = DuplicatesTab.Groups;
    [ObservableProperty] private DuplicateConfidence? _confidenceFilter;
    [ObservableProperty] private string? _channelFilterId;
    [ObservableProperty] private IReadOnlyList<DuplicateGroupSummary> _groups = Array.Empty<DuplicateGroupSummary>();
    [ObservableProperty] private string? _nextGroupsCursor;
    [ObservableProperty] private DateTimeOffset? _lastScannedAt;
    [ObservableProperty] private bool _canBulkRemove;
    [ObservableProperty] private IReadOnlyList<DuplicateJob> _activeJobs = Array.Empty<DuplicateJob>();
    [ObservableProperty] private DuplicateJob? _failedJob;
    [ObservableProperty] private bool _isLoadingGroups;
    [ObservableProperty] private bool _isLoadingMoreGroups;
    [ObservableProperty] private bool _groupsLoadFailed;

    [ObservableProperty] private DuplicateGroup? _selectedGroup;
    [ObservableProperty] private bool _isLoadingGroup;
    [ObservableProperty] private bool _groupLoadFailed;
    [ObservableProperty] private bool _isMutating;

    [ObservableProperty] private DuplicateBulkPreview? _bulkPreview;
    [ObservableProperty] private bool _isBulkPreviewOpen;
    [ObservableProperty] private bool _isLoadingBulkPreview;
    [ObservableProperty] private bool _isSubmittingBulk;

    [ObservableProperty] private IReadOnlyList<DuplicateTrashItem> _trashItems = Array.Empty<DuplicateTrashItem>();
    [ObservableProperty] private string? _nextTrashCursor;
    [ObservableProperty] private bool _isLoadingTrash;
    [ObservableProperty] private bool _isLoadingMoreTrash;
    [ObservableProperty] private bool _trashLoadFailed;
    [ObservableProperty] private string? _restoringVideoId;

    [ObservableProperty] private string? _errorKey;
    [ObservableProperty] private string? _statusKey;

    public DuplicatesViewModel(
        StudioShellViewModel shell,
        IDuplicatesApi api,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        Func<double>? jitter = null)
    {
        _shell = shell ?? throw new ArgumentNullException(nameof(shell));
        _api = api ?? throw new ArgumentNullException(nameof(api));
        _delay = delay;
        _jitter = jitter;
        _shell.ChannelChanged += (_, _) => OnShellContextChanged();
        _shell.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(StudioShellViewModel.Features) or nameof(StudioShellViewModel.ActiveAccount))
                OnShellContextChanged();
        };
    }

    /// <summary>Optional confirmation hook: (key, args) => confirmed.</summary>
    public Func<string, object[], Task<bool>>? Confirm { get; set; }

    public bool IsFeatureEnabled => _shell.Features.IsOn(UserFeatures.StudioDuplicates) && (_shell.ActiveChannel?.Can("video.view_private") ?? false);

    public IReadOnlyList<StudioChannel> AccessibleChannels =>
        _shell.Channels.Where(c => c.Can("video.view_private")).ToList();

    public bool CanScan => IsFeatureEnabled && !ScanInProgress && !IsMutating && AccessibleChannels.Any(c => c.Can("video.edit"));

    public bool ScanInProgress => ActiveJobs.Any(j => j.IsActive && j.Kind == DuplicateJobKind.Scan);
    public bool HasActiveJobs => ActiveJobs.Any(j => j.IsActive);
    public bool CanRetryFailedJob => FailedJob != null && !IsMutating
        && (_retryFailedAction != null || FailedJob.Kind == DuplicateJobKind.Scan || (FailedJob.Kind == DuplicateJobKind.Restore && !string.IsNullOrEmpty(FailedJob.TargetId)));

    public bool IsGroupsEmpty => !IsLoadingGroups && !GroupsLoadFailed && Groups.Count == 0;
    public bool IsTrashEmpty => !IsLoadingTrash && !TrashLoadFailed && TrashItems.Count == 0;

    public IReadOnlyCollection<string> SelectedRemoveIds => _selectedRemoveIds;
    public int SelectedRemoveCount => _selectedRemoveIds.Count;

    public bool CanKeepOrDismiss => SelectedGroup != null && !IsMutating && !SelectedGroup.CrossChannel && CanEditChannel(SelectedGroup);
    public bool CanDismiss => SelectedGroup != null && !IsMutating && CanEditChannel(SelectedGroup);

    public bool CanRemoveSelected => SelectedGroup != null && !IsMutating && !SelectedGroup.CrossChannel
        && SelectedGroup.CanRemove
        && _selectedRemoveIds.Count > 0
        && _selectedRemoveIds.Count <= DuplicatesTransportClient.MaxRemovalsPerAction;

    public bool CanConfirmBulkRemove => BulkPreview is { HasMatches: true } && !IsSubmittingBulk && !IsLoadingBulkPreview;

    private bool CanEditChannel(DuplicateGroup group)
    {
        var channelId = group.Channels.FirstOrDefault()?.Id ?? _shell.ActiveChannel?.Id;
        var channel = _shell.Channels.FirstOrDefault(c => c.Id == channelId) ?? _shell.ActiveChannel;
        return channel?.Can("video.edit") ?? false;
    }

    private void OnShellContextChanged()
    {
        OnPropertyChanged(nameof(IsFeatureEnabled));
        OnPropertyChanged(nameof(AccessibleChannels));
        OnPropertyChanged(nameof(CanScan));
        if (!IsFeatureEnabled)
        {
            CloseGroup();
            CloseBulkPreview();
            Groups = Array.Empty<DuplicateGroupSummary>();
            TrashItems = Array.Empty<DuplicateTrashItem>();
            ActiveJobs = Array.Empty<DuplicateJob>();
            FailedJob = null;
            return;
        }

        if (ChannelFilterId != null && AccessibleChannels.All(c => c.Id != ChannelFilterId))
            ChannelFilterId = null;

        if (Tab == DuplicatesTab.Groups) _ = LoadGroupsAsync();
        else _ = LoadTrashAsync();
    }

    public async Task SetTabAsync(DuplicatesTab tab)
    {
        if (Tab == tab) return;
        Tab = tab;
        ErrorKey = null;
        if (tab == DuplicatesTab.Trash)
        {
            CloseGroup();
            await LoadTrashAsync();
        }
        else
        {
            await LoadGroupsAsync();
        }
    }

    public Task SetConfidenceFilterAsync(DuplicateConfidence? confidence)
    {
        if (ConfidenceFilter == confidence) return Task.CompletedTask;
        ConfidenceFilter = confidence;
        return LoadGroupsAsync();
    }

    public Task SetChannelFilterAsync(string? channelId)
    {
        if (ChannelFilterId == channelId) return Task.CompletedTask;
        ChannelFilterId = channelId;
        return Tab == DuplicatesTab.Trash ? LoadTrashAsync() : LoadGroupsAsync();
    }

    public async Task LoadGroupsAsync(bool more = false)
    {
        if (!IsFeatureEnabled) return;
        if (more && (string.IsNullOrEmpty(NextGroupsCursor) || IsLoadingMoreGroups)) return;

        var gen = more ? _groupsGeneration : ++_groupsGeneration;
        if (more) IsLoadingMoreGroups = true;
        else
        {
            IsLoadingGroups = true;
            GroupsLoadFailed = false;
            ErrorKey = null;
        }

        try
        {
            var page = await _api.ListGroupsAsync(ChannelFilterId, ConfidenceFilter, more ? NextGroupsCursor : null, 25, _life.Token);
            if (gen != _groupsGeneration) return;

            Groups = more
                ? Groups.Concat(page.Items.Where(g => Groups.All(x => x.Id != g.Id))).ToList()
                : page.Items;
            NextGroupsCursor = page.NextCursor;
            LastScannedAt = page.LastScannedAt;
            CanBulkRemove = page.CanBulkRemove;
            MergeActiveJobs(page.ActiveJobs);
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
        }
        catch (DuplicateApiException ex)
        {
            HandleError(ex);
            if (!more && !ex.IsFeatureOff) GroupsLoadFailed = true;
            if (ex.Code == "invalid_cursor" && more)
            {
                NextGroupsCursor = null;
                await LoadGroupsAsync(more: false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (more) IsLoadingMoreGroups = false;
            else if (gen == _groupsGeneration) IsLoadingGroups = false;
            OnPropertyChanged(nameof(IsGroupsEmpty));
            OnPropertyChanged(nameof(CanScan));
        }
    }

    public async Task OpenGroupAsync(string groupId)
    {
        if (!IsFeatureEnabled || string.IsNullOrEmpty(groupId)) return;
        var gen = ++_groupDetailGeneration;
        IsLoadingGroup = true;
        GroupLoadFailed = false;
        ErrorKey = null;
        try
        {
            var group = await _api.GetGroupAsync(groupId, _life.Token);
            if (gen != _groupDetailGeneration) return;
            ApplyGroup(group, resetSelection: true);
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
        }
        catch (DuplicateApiException ex)
        {
            HandleError(ex);
            if (!ex.IsFeatureOff) GroupLoadFailed = true;
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (gen == _groupDetailGeneration) IsLoadingGroup = false;
        }
    }

    public void CloseGroup()
    {
        _groupDetailGeneration++;
        SelectedGroup = null;
        _selectedRemoveIds.Clear();
        GroupLoadFailed = false;
        NotifyGroupSelectionChanged();
    }

    private void ApplyGroup(DuplicateGroup group, bool resetSelection)
    {
        SelectedGroup = group;
        if (resetSelection)
        {
            _selectedRemoveIds.Clear();
        }
        else
        {
            // Keep only still-eligible members that directly match the current keeper.
            _selectedRemoveIds.RemoveWhere(id => !CanSelectForRemoval(id));
        }

        // Update matching summary in the list so badge/keeper stay in sync.
        var idx = -1;
        for (var i = 0; i < Groups.Count; i++)
        {
            if (Groups[i].Id == group.Id) { idx = i; break; }
        }
        if (idx >= 0)
        {
            var copy = Groups.ToList();
            copy[idx] = group;
            Groups = copy;
        }

        NotifyGroupSelectionChanged();
    }

    public bool CanSelectForRemoval(string memberId)
    {
        if (SelectedGroup is not { } g) return false;
        if (g.CrossChannel || !g.CanRemove) return false;
        if (string.Equals(memberId, g.ActiveKeeperId, StringComparison.Ordinal)) return false;
        var member = g.Members.FirstOrDefault(m => m.Id == memberId);
        if (member == null || !member.CanRemove) return false;
        return g.HasDirectMatchToKeeper(memberId);
    }

    public bool IsSelectedForRemoval(string memberId) => _selectedRemoveIds.Contains(memberId);

    public void ToggleRemoveSelection(string memberId)
    {
        if (!CanSelectForRemoval(memberId)) return;
        if (_selectedRemoveIds.Contains(memberId))
        {
            _selectedRemoveIds.Remove(memberId);
        }
        else
        {
            if (_selectedRemoveIds.Count >= DuplicatesTransportClient.MaxRemovalsPerAction) return;
            _selectedRemoveIds.Add(memberId);
        }

        NotifyGroupSelectionChanged();
    }

    public Task KeepAsync(string? keeperId) => KeepCoreAsync(keeperId);

    public Task ClearPinAsync() => KeepCoreAsync(null);

    private async Task KeepCoreAsync(string? keeperId)
    {
        if (SelectedGroup is not { } g || IsMutating || g.CrossChannel) return;
        IsMutating = true;
        ErrorKey = null;
        try
        {
            var updated = await _api.KeepAsync(g.Id, g.Revision, keeperId, NewKey(), _life.Token);
            ApplyGroup(updated, resetSelection: false);
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
        }
        catch (DuplicateApiException ex)
        {
            HandleError(ex);
            if (ex.IsStaleRevision) await RefreshGroupSilentlyAsync(g.Id);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            IsMutating = false;
            NotifyGroupSelectionChanged();
        }
    }

    public async Task<bool> DismissAsync()
    {
        if (SelectedGroup is not { } g || IsMutating) return false;
        IsMutating = true;
        ErrorKey = null;
        try
        {
            await _api.DismissAsync(g.Id, g.Revision, NewKey(), _life.Token);
            Groups = Groups.Where(x => x.Id != g.Id).ToList();
            CloseGroup();
            OnPropertyChanged(nameof(IsGroupsEmpty));
            return true;
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
            return false;
        }
        catch (DuplicateApiException ex)
        {
            HandleError(ex);
            if (ex.IsStaleRevision) await RefreshGroupSilentlyAsync(g.Id);
            return false;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        finally
        {
            IsMutating = false;
            NotifyGroupSelectionChanged();
        }
    }

    public async Task<bool> RemoveSelectedAsync()
    {
        if (SelectedGroup is not { } g || !CanRemoveSelected) return false;
        var removeIds = g.Members.Where(m => _selectedRemoveIds.Contains(m.Id)).Select(m => m.Id).ToList();
        if (removeIds.Count == 0) return false;

        if (Confirm != null)
        {
            var key = removeIds.Count == 1 ? "duplicates.removeConfirmOne" : "duplicates.removeConfirm";
            var args = removeIds.Count == 1 ? Array.Empty<object>() : new object[] { removeIds.Count };
            if (!await Confirm(key, args)) return false;
        }

        return await SubmitGroupRemovalAsync(g.Id, g.Revision, g.ActiveKeeperId, removeIds);
    }

    private async Task<bool> SubmitGroupRemovalAsync(string groupId, string revision, string keeperId, IReadOnlyList<string> removeIds)
    {
        IsMutating = true;
        ErrorKey = null;
        FailedJob = null;
        try
        {
            var job = await _api.RemoveGroupAsync(groupId, revision, keeperId, removeIds, NewKey(), _life.Token);
            _retryFailedAction = () => RetryGroupRemovalAsync(groupId, keeperId, removeIds);
            TrackJob(job);
            return true;
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
            return false;
        }
        catch (DuplicateApiException ex)
        {
            HandleError(ex);
            if (ex.IsStaleRevision) await RefreshGroupSilentlyAsync(groupId);
            else if (ex.IsJobInProgress && !string.IsNullOrEmpty(ex.JobId)) await FetchAndTrackJobAsync(ex.JobId!);
            return false;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        finally
        {
            IsMutating = false;
            NotifyGroupSelectionChanged();
        }
    }

    private async Task RetryGroupRemovalAsync(string groupId, string keeperId, IReadOnlyList<string> removeIds)
    {
        var fresh = await _api.GetGroupAsync(groupId, _life.Token);
        await SubmitGroupRemovalAsync(fresh.Id, fresh.Revision, keeperId, removeIds);
    }

    public async Task StartScanAsync()
    {
        if (!CanScan) return;
        IsMutating = true;
        ErrorKey = null;
        FailedJob = null;
        var targetChannel = ChannelFilterId;
        try
        {
            var job = await _api.StartScanAsync(targetChannel, NewKey(), _life.Token);
            _retryFailedAction = () => StartScanWithChannelAsync(targetChannel);
            TrackJob(job);
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
        }
        catch (DuplicateApiException ex)
        {
            HandleError(ex);
            if (ex.IsJobInProgress && !string.IsNullOrEmpty(ex.JobId)) await FetchAndTrackJobAsync(ex.JobId!);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            IsMutating = false;
            OnPropertyChanged(nameof(CanScan));
            OnPropertyChanged(nameof(CanRetryFailedJob));
        }
    }

    private async Task StartScanWithChannelAsync(string? channelId)
    {
        var job = await _api.StartScanAsync(channelId, NewKey(), _life.Token);
        TrackJob(job);
    }

    public async Task OpenBulkPreviewAsync()
    {
        if (!IsFeatureEnabled || !CanBulkRemove || IsLoadingBulkPreview) return;
        IsBulkPreviewOpen = true;
        IsLoadingBulkPreview = true;
        BulkPreview = null;
        ErrorKey = null;
        try
        {
            BulkPreview = await _api.PreviewBulkRemoveAsync(ChannelFilterId, NewKey(), _life.Token);
        }
        catch (AuthRequiredException)
        {
            IsBulkPreviewOpen = false;
            _shell.ReportAuthRequired();
        }
        catch (DuplicateApiException ex)
        {
            IsBulkPreviewOpen = false;
            HandleError(ex);
        }
        catch (OperationCanceledException)
        {
            IsBulkPreviewOpen = false;
        }
        finally
        {
            IsLoadingBulkPreview = false;
            OnPropertyChanged(nameof(CanConfirmBulkRemove));
        }
    }

    public void CloseBulkPreview()
    {
        IsBulkPreviewOpen = false;
        BulkPreview = null;
        OnPropertyChanged(nameof(CanConfirmBulkRemove));
    }

    public async Task<bool> ConfirmBulkRemoveAsync()
    {
        if (!CanConfirmBulkRemove || BulkPreview?.PreviewId is not { Length: > 0 } previewId) return false;
        IsSubmittingBulk = true;
        ErrorKey = null;
        FailedJob = null;
        var targetChannel = ChannelFilterId;
        try
        {
            var job = await _api.StartBulkRemoveAsync(previewId, NewKey(), _life.Token);
            IsBulkPreviewOpen = false;
            BulkPreview = null;
            _retryFailedAction = async () =>
            {
                var fresh = await _api.PreviewBulkRemoveAsync(targetChannel, NewKey(), _life.Token);
                if (fresh.HasMatches && !string.IsNullOrEmpty(fresh.PreviewId))
                {
                    var j = await _api.StartBulkRemoveAsync(fresh.PreviewId!, NewKey(), _life.Token);
                    TrackJob(j);
                }
            };
            TrackJob(job);
            return true;
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
            return false;
        }
        catch (DuplicateApiException ex)
        {
            HandleError(ex);
            if (ex.IsPreviewExpired)
            {
                BulkPreview = null;
                IsBulkPreviewOpen = false;
            }
            else if (ex.IsJobInProgress && !string.IsNullOrEmpty(ex.JobId))
            {
                IsBulkPreviewOpen = false;
                await FetchAndTrackJobAsync(ex.JobId!);
            }

            return false;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        finally
        {
            IsSubmittingBulk = false;
            OnPropertyChanged(nameof(CanConfirmBulkRemove));
            OnPropertyChanged(nameof(CanRetryFailedJob));
        }
    }

    public async Task LoadTrashAsync(bool more = false)
    {
        if (!IsFeatureEnabled) return;
        if (more && (string.IsNullOrEmpty(NextTrashCursor) || IsLoadingMoreTrash)) return;
        var gen = more ? _trashGeneration : ++_trashGeneration;
        if (more) IsLoadingMoreTrash = true;
        else
        {
            IsLoadingTrash = true;
            TrashLoadFailed = false;
            ErrorKey = null;
        }

        try
        {
            var page = await _api.ListTrashAsync(ChannelFilterId, more ? NextTrashCursor : null, 25, _life.Token);
            if (gen != _trashGeneration) return;
            TrashItems = more
                ? TrashItems.Concat(page.Items.Where(t => TrashItems.All(x => x.Video.Id != t.Video.Id))).ToList()
                : page.Items;
            NextTrashCursor = page.NextCursor;
            MergeActiveJobs(page.ActiveJobs);
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
        }
        catch (DuplicateApiException ex)
        {
            HandleError(ex);
            if (!more && !ex.IsFeatureOff) TrashLoadFailed = true;
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (more) IsLoadingMoreTrash = false;
            else if (gen == _trashGeneration) IsLoadingTrash = false;
            OnPropertyChanged(nameof(IsTrashEmpty));
        }
    }

    public async Task<bool> RestoreAsync(DuplicateTrashItem item)
    {
        if (item == null || !item.CanRestore || RestoringVideoId != null) return false;
        RestoringVideoId = item.Video.Id;
        ErrorKey = null;
        FailedJob = null;
        try
        {
            var job = await _api.RestoreTrashAsync(item.Video.Id, NewKey(), _life.Token);
            _retryFailedAction = async () =>
            {
                var j = await _api.RestoreTrashAsync(item.Video.Id, NewKey(), _life.Token);
                TrackJob(j);
            };
            TrackJob(job);
            return true;
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
            return false;
        }
        catch (DuplicateApiException ex)
        {
            HandleError(ex);
            if (ex.Code is "not_deleted" or "restore_window_expired") await LoadTrashAsync();
            else if (ex.IsJobInProgress && !string.IsNullOrEmpty(ex.JobId)) await FetchAndTrackJobAsync(ex.JobId!);
            return false;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        finally
        {
            RestoringVideoId = null;
            OnPropertyChanged(nameof(CanRetryFailedJob));
        }
    }

    public async Task RetryFailedJobAsync()
    {
        if (!CanRetryFailedJob || FailedJob is not { } failed) return;
        var retry = _retryFailedAction
            ?? (failed.Kind == DuplicateJobKind.Scan ? () => StartScanWithChannelAsync(failed.ChannelId)
                : failed.Kind == DuplicateJobKind.Restore && !string.IsNullOrEmpty(failed.TargetId) ? async () => TrackJob(await _api.RestoreTrashAsync(failed.TargetId!, NewKey(), _life.Token))
                : (Func<Task>?)null);
        if (retry == null) return;
        IsMutating = true;
        ErrorKey = null;
        FailedJob = null;
        try
        {
            await retry();
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
        }
        catch (DuplicateApiException ex)
        {
            HandleError(ex);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            IsMutating = false;
            OnPropertyChanged(nameof(CanRetryFailedJob));
            OnPropertyChanged(nameof(CanScan));
        }
    }

    private async Task RefreshGroupSilentlyAsync(string groupId)
    {
        try
        {
            var fresh = await _api.GetGroupAsync(groupId, _life.Token);
            ApplyGroup(fresh, resetSelection: false);
        }
        catch (DuplicateApiException ex) when (ex.Status == 404)
        {
            CloseGroup();
            await LoadGroupsAsync();
        }
        catch (Exception)
        {
        }
    }

    private async Task FetchAndTrackJobAsync(string jobId)
    {
        try
        {
            var job = await _api.GetJobAsync(jobId, _life.Token);
            TrackJob(job);
        }
        catch (Exception)
        {
        }
    }

    private void MergeActiveJobs(IReadOnlyList<DuplicateJob> incoming)
    {
        var byId = ActiveJobs.Where(j => j.IsActive).ToDictionary(j => j.Id, StringComparer.Ordinal);
        foreach (var j in incoming)
        {
            if (j.IsActive) byId[j.Id] = j;
            else if (j.Status == DuplicateJobStatus.Failed) FailedJob = j;
        }

        ActiveJobs = byId.Values.ToList();
        OnPropertyChanged(nameof(ScanInProgress));
        OnPropertyChanged(nameof(HasActiveJobs));
        OnPropertyChanged(nameof(CanScan));
        OnPropertyChanged(nameof(CanRetryFailedJob));

        foreach (var j in ActiveJobs.ToList())
        {
            if (_pollingJobIds.Add(j.Id)) _ = PollJobAsync(j);
        }
    }

    private void TrackJob(DuplicateJob job)
    {
        if (job.IsActive)
        {
            var list = ActiveJobs.Where(j => j.Id != job.Id).ToList();
            list.Add(job);
            ActiveJobs = list;
            if (_pollingJobIds.Add(job.Id)) _ = PollJobAsync(job);
        }
        else
        {
            ActiveJobs = ActiveJobs.Where(j => j.Id != job.Id).ToList();
            OnJobTerminal(job);
        }

        OnPropertyChanged(nameof(ScanInProgress));
        OnPropertyChanged(nameof(HasActiveJobs));
        OnPropertyChanged(nameof(CanScan));
        OnPropertyChanged(nameof(CanRetryFailedJob));
    }

    private async Task PollJobAsync(DuplicateJob initial)
    {
        try
        {
            var terminal = await DuplicateJobPoller.PollUntilTerminalAsync(
                _api,
                initial,
                updated =>
                {
                    ActiveJobs = ActiveJobs.Select(j => j.Id == updated.Id ? updated : j).ToList();
                    OnPropertyChanged(nameof(ScanInProgress));
                    OnPropertyChanged(nameof(HasActiveJobs));
                    OnPropertyChanged(nameof(CanScan));
                },
                _delay,
                _jitter,
                _life.Token);

            ActiveJobs = ActiveJobs.Where(j => j.Id != terminal.Id).ToList();
            OnJobTerminal(terminal);
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
        }
        catch (DuplicateApiException ex)
        {
            Logger.Warn("duplicate job polling failed", ex);
            HandleError(ex);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            _pollingJobIds.Remove(initial.Id);
            OnPropertyChanged(nameof(ScanInProgress));
            OnPropertyChanged(nameof(HasActiveJobs));
            OnPropertyChanged(nameof(CanScan));
            OnPropertyChanged(nameof(CanRetryFailedJob));
        }
    }

    private void OnJobTerminal(DuplicateJob job)
    {
        if (job.Status == DuplicateJobStatus.Succeeded)
        {
            FailedJob = null;
            _retryFailedAction = null;
            if (job.Kind is DuplicateJobKind.Remove or DuplicateJobKind.BulkRemove)
            {
                CloseGroup();
            }

            if (Tab == DuplicatesTab.Trash) _ = LoadTrashAsync();
            else _ = LoadGroupsAsync();
        }
        else if (job.Status == DuplicateJobStatus.Failed)
        {
            FailedJob = job;
        }
    }

    private void HandleError(DuplicateApiException ex)
    {
        if (ex.IsFeatureOff)
        {
            ErrorKey = null;
            _ = _shell.RefreshFeaturesAsync(force: true);
            return;
        }

        ErrorKey = DuplicateText.ErrorKey(ex.Code, ex.IsNetwork);
    }

    private void NotifyGroupSelectionChanged()
    {
        OnPropertyChanged(nameof(SelectedRemoveIds));
        OnPropertyChanged(nameof(SelectedRemoveCount));
        OnPropertyChanged(nameof(CanRemoveSelected));
        OnPropertyChanged(nameof(CanKeepOrDismiss));
        OnPropertyChanged(nameof(CanDismiss));
        OnPropertyChanged(nameof(CanRetryFailedJob));
    }

    private static string NewKey() => Guid.NewGuid().ToString("N");

    public void Dispose() => _life.Cancel();
}
