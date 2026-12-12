using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Duplicates;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.App.ViewModels
{
    /// <summary>
    /// Shared ViewModel for playlist duplicate cleanup: used in both Studio playlist editor ("Find duplicates")
    /// and the signed-in viewer library ("Remove duplicates" on personal playlists and Watch later).
    /// </summary>
    public sealed partial class PlaylistDuplicatesViewModel : ObservableObject, IDisposable
    {
        private readonly IDuplicatesApi _api;
        private readonly DuplicatePlaylistCollectionType _collectionType;
        private readonly string _collectionId;
        private readonly Func<TimeSpan, CancellationToken, Task>? _delay;
        private readonly Func<double>? _jitter;
        private readonly Action? _onAuthRequired;
        private readonly CancellationTokenSource _life = new();

        private readonly Dictionary<string, string> _keepers = new(StringComparer.Ordinal);
        private readonly Dictionary<string, HashSet<string>> _selectedRemovals = new(StringComparer.Ordinal);
        private IReadOnlyList<DuplicatePlaylistRemoveGroup>? _lastFailedGroups;
        private int _loadGeneration;

        [ObservableProperty] private IReadOnlyList<DuplicatePlaylistGroup> _groups = Array.Empty<DuplicatePlaylistGroup>();
        [ObservableProperty] private string _revision = "";
        [ObservableProperty] private string? _nextCursor;
        [ObservableProperty] private IReadOnlyList<DuplicateJob> _activeJobs = Array.Empty<DuplicateJob>();
        [ObservableProperty] private DuplicateJob? _failedJob;
        [ObservableProperty] private bool _isLoading;
        [ObservableProperty] private bool _isLoadingMore;
        [ObservableProperty] private bool _isSubmitting;
        [ObservableProperty] private bool _loadFailed;
        [ObservableProperty] private string? _errorKey;
        [ObservableProperty] private bool _isFeatureOff;

        public PlaylistDuplicatesViewModel(
            IDuplicatesApi api,
            DuplicatePlaylistCollectionType collectionType,
            string collectionId,
            string title,
            Func<TimeSpan, CancellationToken, Task>? delay = null,
            Func<double>? jitter = null,
            Action? onAuthRequired = null)
        {
            _api = api ?? throw new ArgumentNullException(nameof(api));
            _collectionType = collectionType;
            _collectionId = collectionType == DuplicatePlaylistCollectionType.WatchLater ? "me" : (collectionId ?? "");
            Title = title ?? "";
            _delay = delay;
            _jitter = jitter;
            _onAuthRequired = onAuthRequired;
        }

        public DuplicatePlaylistCollectionType CollectionType => _collectionType;
        public string CollectionId => _collectionId;
        public string Title { get; }

        /// <summary>Optional confirmation hook: (key, args) => confirmed.</summary>
        public Func<string, object[], Task<bool>>? Confirm { get; set; }

        /// <summary>Raised when a removal job completes and the parent playlist should reload.</summary>
        public event EventHandler? PlaylistChanged;

        /// <summary>Raised when the API answers 404 <c>feature_off</c> so the host rereads entitlements and hides the entry point.</summary>
        public event EventHandler? FeatureOff;

        public bool IsEmpty => !IsLoading && !LoadFailed && Groups.Count == 0;
        public bool HasActiveJob => ActiveJobs.Any(j => j.IsActive);
        public int SelectedRemovalCount => _selectedRemovals.Values.Sum(s => s.Count);
        public int SelectedGroupCount => _selectedRemovals.Count(kv => kv.Value.Count > 0);
        public bool CanRemove => !IsLoading && !IsSubmitting && !HasActiveJob && SelectedRemovalCount > 0
            && SelectedRemovalCount <= DuplicatesTransportClient.MaxRemovalsPerAction
            && SelectedGroupCount <= DuplicatesTransportClient.MaxPlaylistGroupsPerAction;

        public bool CanRetryFailedJob => FailedJob != null && _lastFailedGroups != null && !IsSubmitting && !HasActiveJob;

        public string KeeperOf(string videoId) =>
            _keepers.TryGetValue(videoId, out var k) ? k : "";

        public bool IsSelectedForRemoval(string videoId, string entryId) =>
            _selectedRemovals.TryGetValue(videoId, out var set) && set.Contains(entryId);

        public async Task LoadAsync(bool more = false)
        {
            if (more && (string.IsNullOrEmpty(NextCursor) || IsLoadingMore)) return;
            var gen = more ? _loadGeneration : ++_loadGeneration;
            if (more) IsLoadingMore = true;
            else
            {
                IsLoading = true;
                LoadFailed = false;
                ErrorKey = null;
            }

            try
            {
                var page = await _api.ListPlaylistEntriesAsync(_collectionType, _collectionId, more ? NextCursor : null, 25, _life.Token);
                if (gen != _loadGeneration) return;
                if (!more)
                {
                    Groups = page.Items;
                    Revision = page.Revision;
                    InitializeSelections(page.Items, reset: true);
                }
                else
                {
                    var combined = Groups.Concat(page.Items.Where(g => Groups.All(x => x.VideoId != g.VideoId))).ToList();
                    Groups = combined;
                    InitializeSelections(page.Items, reset: false);
                }

                NextCursor = page.NextCursor;
                ActiveJobs = page.ActiveJobs;
                OnSelectionChanged();
                StartPollingActiveJobs();
            }
            catch (AuthRequiredException)
            {
                _onAuthRequired?.Invoke();
            }
            catch (DuplicateApiException ex)
            {
                HandleError(ex, onLoad: !more);
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                if (more) IsLoadingMore = false;
                else if (gen == _loadGeneration) IsLoading = false;
                OnPropertyChanged(nameof(IsEmpty));
                OnPropertyChanged(nameof(CanRemove));
            }
        }

        private void InitializeSelections(IReadOnlyList<DuplicatePlaylistGroup> items, bool reset)
        {
            if (reset)
            {
                _keepers.Clear();
                _selectedRemovals.Clear();
            }

            var totalRemovals = _selectedRemovals.Values.Sum(s => s.Count);
            var totalGroups = _selectedRemovals.Count(kv => kv.Value.Count > 0);
            foreach (var group in items)
            {
                var keeper = !string.IsNullOrEmpty(group.SuggestedKeeperEntryId) && group.Entries.Any(e => e.Id == group.SuggestedKeeperEntryId)
                    ? group.SuggestedKeeperEntryId
                    : group.Entries.OrderBy(e => e.Position).FirstOrDefault()?.Id ?? "";
                _keepers[group.VideoId] = keeper;

                var removals = new HashSet<string>(StringComparer.Ordinal);
                if (totalGroups < DuplicatesTransportClient.MaxPlaylistGroupsPerAction)
                {
                    foreach (var entry in group.Entries)
                    {
                        if (entry.Id == keeper) continue;
                        if (totalRemovals >= DuplicatesTransportClient.MaxRemovalsPerAction) break;
                        removals.Add(entry.Id);
                        totalRemovals++;
                    }
                    if (removals.Count > 0) totalGroups++;
                }

                _selectedRemovals[group.VideoId] = removals;
            }
        }

        /// <summary>Choose which occurrence to keep for <paramref name="videoId"/>; clears removal on it.</summary>
        public void SetKeeper(string videoId, string entryId)
        {
            var group = Groups.FirstOrDefault(g => g.VideoId == videoId);
            if (group == null || group.Entries.All(e => e.Id != entryId)) return;
            var previousKeeper = KeeperOf(videoId);
            _keepers[videoId] = entryId;
            if (!_selectedRemovals.TryGetValue(videoId, out var set))
            {
                set = new HashSet<string>(StringComparer.Ordinal);
                _selectedRemovals[videoId] = set;
            }

            set.Remove(entryId);
            if (!string.IsNullOrEmpty(previousKeeper) && previousKeeper != entryId
                && SelectedRemovalCount < DuplicatesTransportClient.MaxRemovalsPerAction)
            {
                set.Add(previousKeeper);
            }

            OnSelectionChanged();
        }

        /// <summary>Toggles removal of an extra occurrence; never removes the kept entry.</summary>
        public void ToggleRemove(string videoId, string entryId)
        {
            var group = Groups.FirstOrDefault(g => g.VideoId == videoId);
            if (group == null || entryId == KeeperOf(videoId)) return;
            if (group.Entries.All(e => e.Id != entryId)) return;

            if (!_selectedRemovals.TryGetValue(videoId, out var set))
            {
                set = new HashSet<string>(StringComparer.Ordinal);
                _selectedRemovals[videoId] = set;
            }

            if (set.Contains(entryId))
            {
                set.Remove(entryId);
            }
            else
            {
                // Enforce contract bounds: retain at least 1 entry per group, at most 100 groups and 100 removals total.
                if (group.Entries.Count - (set.Count + 1) < 1) return;
                if (SelectedRemovalCount >= DuplicatesTransportClient.MaxRemovalsPerAction) return;
                if (set.Count == 0 && SelectedGroupCount >= DuplicatesTransportClient.MaxPlaylistGroupsPerAction) return;
                set.Add(entryId);
            }

            OnSelectionChanged();
        }

        public async Task<bool> RemoveSelectedAsync()
        {
            if (!CanRemove) return false;
            var payload = BuildRemovePayload();
            if (payload.Count == 0) return false;

            var totalRemovals = payload.Sum(g => g.RemoveEntryIds.Count);
            if (Confirm != null)
            {
                var key = totalRemovals == 1 ? "duplicates.playlist.removeConfirmOne" : "duplicates.playlist.removeConfirm";
                var args = totalRemovals == 1 ? Array.Empty<object>() : new object[] { totalRemovals };
                if (!await Confirm(key, args)) return false;
            }

            return await SubmitRemovalAsync(payload);
        }

        public async Task<bool> RetryFailedJobAsync()
        {
            if (!CanRetryFailedJob || _lastFailedGroups == null) return false;
            return await SubmitRemovalAsync(_lastFailedGroups);
        }

        private List<DuplicatePlaylistRemoveGroup> BuildRemovePayload()
        {
            var list = new List<DuplicatePlaylistRemoveGroup>();
            foreach (var group in Groups)
            {
                if (!_selectedRemovals.TryGetValue(group.VideoId, out var set) || set.Count == 0) continue;
                var keeper = KeeperOf(group.VideoId);
                if (string.IsNullOrEmpty(keeper)) continue;
                list.Add(new DuplicatePlaylistRemoveGroup
                {
                    VideoId = group.VideoId,
                    KeeperEntryId = keeper,
                    RemoveEntryIds = group.Entries.Where(e => set.Contains(e.Id)).Select(e => e.Id).ToList(),
                });
            }

            return list;
        }

        private async Task<bool> SubmitRemovalAsync(IReadOnlyList<DuplicatePlaylistRemoveGroup> payload)
        {
            IsSubmitting = true;
            ErrorKey = null;
            FailedJob = null;
            try
            {
                var key = DuplicateActionKeys.NewKey(_api);
                var job = await _api.RemovePlaylistEntriesAsync(_collectionType, _collectionId, Revision, payload, key, _life.Token);
                _lastFailedGroups = payload;
                TrackJob(job);
                return true;
            }
            catch (AuthRequiredException)
            {
                _onAuthRequired?.Invoke();
                return false;
            }
            catch (DuplicateApiException ex)
            {
                HandleError(ex, onLoad: false);
                if (ex.IsStaleRevision)
                {
                    await RefreshAfterStaleRevisionAsync();
                }
                else if (ex.IsJobInProgress && !string.IsNullOrEmpty(ex.JobId))
                {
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
                IsSubmitting = false;
                OnPropertyChanged(nameof(CanRemove));
                OnPropertyChanged(nameof(CanRetryFailedJob));
            }
        }

        private async Task RefreshAfterStaleRevisionAsync()
        {
            try
            {
                var page = await _api.ListPlaylistEntriesAsync(_collectionType, _collectionId, null, 25, _life.Token);
                Groups = page.Items;
                Revision = page.Revision;
                NextCursor = page.NextCursor;
                ActiveJobs = page.ActiveJobs;
                InitializeSelections(page.Items, reset: true);
                OnSelectionChanged();
            }
            catch (Exception)
            {
                // Keep the stale_revision notice visible.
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

        private void TrackJob(DuplicateJob job)
        {
            var list = ActiveJobs.Where(j => j.Id != job.Id).ToList();
            if (job.IsActive)
            {
                list.Add(job);
                ActiveJobs = list;
                _ = PollJobAsync(job);
            }
            else
            {
                ActiveJobs = list;
                OnJobTerminal(job);
            }

            OnPropertyChanged(nameof(HasActiveJob));
            OnPropertyChanged(nameof(CanRemove));
            OnPropertyChanged(nameof(CanRetryFailedJob));
        }

        private void StartPollingActiveJobs()
        {
            foreach (var job in ActiveJobs.Where(j => j.IsActive).ToList())
            {
                _ = PollJobAsync(job);
            }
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
                        OnPropertyChanged(nameof(HasActiveJob));
                        OnPropertyChanged(nameof(CanRemove));
                    },
                    _delay,
                    _jitter,
                    _life.Token);

                ActiveJobs = ActiveJobs.Where(j => j.Id != terminal.Id).ToList();
                OnJobTerminal(terminal);
            }
            catch (AuthRequiredException)
            {
                _onAuthRequired?.Invoke();
            }
            catch (DuplicateApiException ex)
            {
                HandleError(ex, onLoad: false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        private void OnJobTerminal(DuplicateJob job)
        {
            if (job.Status == DuplicateJobStatus.Succeeded)
            {
                FailedJob = null;
                _lastFailedGroups = null;
                PlaylistChanged?.Invoke(this, EventArgs.Empty);
                _ = LoadAsync();
            }
            else if (job.Status == DuplicateJobStatus.Failed)
            {
                FailedJob = job;
            }

            OnPropertyChanged(nameof(HasActiveJob));
            OnPropertyChanged(nameof(CanRemove));
            OnPropertyChanged(nameof(CanRetryFailedJob));
        }

        private void HandleError(DuplicateApiException ex, bool onLoad)
        {
            if (ex.IsFeatureOff)
            {
                IsFeatureOff = true;
                ErrorKey = null;
                FeatureOff?.Invoke(this, EventArgs.Empty);
                return;
            }

            ErrorKey = DuplicateText.ErrorKey(ex.Code, ex.IsNetwork);
            if (onLoad) LoadFailed = true;
        }

        private void OnSelectionChanged()
        {
            OnPropertyChanged(nameof(SelectedRemovalCount));
            OnPropertyChanged(nameof(SelectedGroupCount));
            OnPropertyChanged(nameof(CanRemove));
            OnPropertyChanged(nameof(Groups));
        }

        public void Dispose() => _life.Cancel();
    }
}
