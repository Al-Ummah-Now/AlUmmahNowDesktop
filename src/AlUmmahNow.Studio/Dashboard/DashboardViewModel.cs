using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Shell;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.Dashboard;

public enum DashboardQuickLinkKind
{
    Upload,
    GoLive,
    NewPost,
    Customise,
}

public sealed record DashboardQuickLink(DashboardQuickLinkKind Kind, string LabelKey);

/// <summary>
/// Studio → Dashboard (web <c>StudioDashboard.tsx</c> and <c>RecentComments.tsx</c>).
/// Every card settles independently: a failing card shows its own error and Try again button without
/// blanking the rest of the page, and switching channels immediately clears prior channel state.
/// </summary>
public sealed partial class DashboardViewModel : ObservableObject, IRefreshable
{
    public const int RecentDays = 28;
    public const int RecentCount = 4;
    public const int DraftsCount = 3;
    public const int NextScheduledCount = 3;
    public const int HeldCount = 3;
    private const int ScheduledFetchLimit = 50;

    public static readonly IReadOnlyList<string> UploadStates = new[]
    {
        "processing", "in_review", "failed", "not_approved", "published",
    };

    private static readonly Logger Logger = Log.For("dashboard");

    private readonly StudioShellViewModel _shell;
    private readonly IStudioDashboardApi _api;
    private readonly Func<DateTimeOffset> _now;
    private readonly TimeZoneInfo? _zone;
    private readonly Action? _onDismissInviteWelcome;
    private int _generation;
    private int _commentsGeneration;
    private bool _isRefreshing;

    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private bool _hasLoaded;
    [ObservableProperty] private bool _showInviteWelcome;

    [ObservableProperty] private DashboardContentCounts? _counts;
    [ObservableProperty] private bool _tasksFailed;

    [ObservableProperty] private IReadOnlyList<DashboardVideo>? _recent;
    [ObservableProperty] private bool _recentFailed;

    [ObservableProperty] private DashboardVideo? _latest;
    [ObservableProperty] private double? _latestWatchTimeSeconds;

    [ObservableProperty] private IReadOnlyList<DashboardVideo>? _drafts;
    [ObservableProperty] private IReadOnlyList<DashboardVideo>? _scheduled;
    [ObservableProperty] private bool _draftsFailed;

    [ObservableProperty] private DashboardHeldComments? _held;
    [ObservableProperty] private bool _heldFailed;

    [ObservableProperty] private DashboardChannelOverview? _overview;
    [ObservableProperty] private DashboardChannelOverview? _previous;
    [ObservableProperty] private bool _totalsFailed;

    [ObservableProperty] private DashboardCommentSummary? _commentSummary;
    [ObservableProperty] private bool _recentCommentsLoading;
    [ObservableProperty] private bool _recentCommentsFailed;

    public DashboardViewModel(
        StudioShellViewModel shell,
        IStudioDashboardApi api,
        Func<DateTimeOffset>? now = null,
        TimeZoneInfo? zone = null,
        bool showInviteWelcome = false,
        Action? onDismissInviteWelcome = null)
    {
        _shell = shell;
        _api = api;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _zone = zone;
        _showInviteWelcome = showInviteWelcome;
        _onDismissInviteWelcome = onDismissInviteWelcome;
        _shell.ChannelChanged += (_, _) =>
        {
            ClearChannelState();
            NotifyCapabilities();
            _ = LoadAsync();
        };
        _shell.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(StudioShellViewModel.Features)) NotifyCapabilities();
        };
    }

    public StudioChannel? ActiveChannel => _shell.ActiveChannel;

    public DateTimeOffset Now => _now();

    public bool CanSeeVideos => _shell.ActiveChannel?.Can("video.view_private") ?? false;

    public bool CanSeeStats => _shell.ActiveChannel?.Can("analytics.view") ?? false;

    public bool CanModerate => _shell.ActiveChannel?.Can("comment.moderate") ?? false;

    public bool UploadOn => _shell.Features.IsOn(UserFeatures.Upload);

    public bool LiveOn => _shell.Features.IsOn(UserFeatures.Live);

    public bool CanUpload => UploadOn && (_shell.ActiveChannel?.Can("video.upload") ?? false);

    public bool CanGoLive => LiveOn && (_shell.ActiveChannel?.Can("live.manage") ?? false);

    public bool CanNewPost => _shell.ActiveChannel?.Can("post.manage") ?? false;

    public bool CanCustomise => _shell.ActiveChannel?.Can("channel.edit") ?? false;

    /// <summary>Welcome state when the channel has no videos yet and uploads are enabled (web <c>StudioDashboard.tsx</c>).</summary>
    public bool IsWelcomeState => HasLoaded && CanSeeVideos && Counts is { IsEmpty: true } && CanUpload;

    /// <summary>With uploads off and nothing uploaded there is nothing to list and nothing to invite: no card.</summary>
    public bool ShowRecentUploadsCard => CanSeeVideos && (UploadOn || Recent == null || Recent.Count > 0);

    public int? TotalVideos => Counts?.Total;

    public int? ViewsChangePercent => ChangePercent(Overview?.RangeViews, Previous?.RangeViews);

    public IReadOnlyList<DashboardQuickLink> QuickLinks
    {
        get
        {
            var links = new List<DashboardQuickLink>(4);
            if (CanUpload) links.Add(new DashboardQuickLink(DashboardQuickLinkKind.Upload, "studio.dashboard.quick.upload"));
            if (CanGoLive) links.Add(new DashboardQuickLink(DashboardQuickLinkKind.GoLive, "studio.dashboard.quick.goLive"));
            if (CanNewPost) links.Add(new DashboardQuickLink(DashboardQuickLinkKind.NewPost, "studio.dashboard.quick.newPost"));
            if (CanCustomise) links.Add(new DashboardQuickLink(DashboardQuickLinkKind.Customise, "studio.dashboard.quick.customise"));
            return links;
        }
    }

    public static int? ChangePercent(long? current, long? previous)
    {
        if (current == null || previous == null || previous.Value <= 0) return null;
        return (int)Math.Round(((current.Value - previous.Value) / (double)previous.Value) * 100.0);
    }

    public void DismissInviteWelcome()
    {
        if (!ShowInviteWelcome) return;
        ShowInviteWelcome = false;
        _onDismissInviteWelcome?.Invoke();
    }

    /// <summary>Immediately clears all per-channel data so switching channels never leaves stale data on screen.</summary>
    private void ClearChannelState()
    {
        Interlocked.Increment(ref _generation);
        Interlocked.Increment(ref _commentsGeneration);
        HasLoaded = false;
        IsLoading = false;
        Counts = null;
        TasksFailed = false;
        Recent = null;
        RecentFailed = false;
        Latest = null;
        LatestWatchTimeSeconds = null;
        Drafts = null;
        Scheduled = null;
        DraftsFailed = false;
        Held = null;
        HeldFailed = false;
        Overview = null;
        Previous = null;
        TotalsFailed = false;
        CommentSummary = null;
        RecentCommentsLoading = false;
        RecentCommentsFailed = false;
        NotifyDerived();
    }

    private void NotifyCapabilities()
    {
        OnPropertyChanged(nameof(ActiveChannel));
        OnPropertyChanged(nameof(CanSeeVideos));
        OnPropertyChanged(nameof(CanSeeStats));
        OnPropertyChanged(nameof(CanModerate));
        OnPropertyChanged(nameof(UploadOn));
        OnPropertyChanged(nameof(LiveOn));
        OnPropertyChanged(nameof(CanUpload));
        OnPropertyChanged(nameof(CanGoLive));
        OnPropertyChanged(nameof(CanNewPost));
        OnPropertyChanged(nameof(CanCustomise));
        OnPropertyChanged(nameof(QuickLinks));
        NotifyDerived();
    }

    private void NotifyDerived()
    {
        OnPropertyChanged(nameof(IsWelcomeState));
        OnPropertyChanged(nameof(ShowRecentUploadsCard));
        OnPropertyChanged(nameof(TotalVideos));
        OnPropertyChanged(nameof(ViewsChangePercent));
    }

    public async Task LoadAsync()
    {
        if (_shell.ActiveChannel is not { } channel)
        {
            ClearChannelState();
            return;
        }

        Interlocked.Increment(ref _generation);
        Interlocked.Increment(ref _commentsGeneration);
        IsLoading = true;
        HasLoaded = false;
        TasksFailed = false;
        RecentFailed = false;
        DraftsFailed = false;
        HeldFailed = false;
        TotalsFailed = false;
        RecentCommentsFailed = false;
        RecentCommentsLoading = CanModerate;
        NotifyDerived();
        await ReadAsync(channel, isRefresh: false);
    }

    public bool IsBusy => IsLoading || _isRefreshing;

    public bool IsProcessing => Counts is { Processing: > 0 } || Recent?.Any(v => v.StudioStatus == "processing") == true;

    /// <summary>Every card is read again behind what it shows; a card that could not be read stays as it is.</summary>
    public async Task<bool> RefreshAsync()
    {
        if (IsBusy || _shell.ActiveChannel is not { } channel) return true;
        if (!HasLoaded)
        {
            await LoadAsync();
            return true;
        }

        _isRefreshing = true;
        try
        {
            await ReadAsync(channel, isRefresh: true);
        }
        finally
        {
            _isRefreshing = false;
        }

        return true;
    }

    /// <summary>A card's fresh value. On a refresh what is shown stays when there is none, or when it is the same.</summary>
    private static T? Fresh<T>(T? shown, T? fresh, bool isRefresh) where T : class =>
        isRefresh && (fresh == null || KeepCurrent.IsSame(shown, fresh)) ? shown : fresh;

    private async Task ReadAsync(StudioChannel channel, bool isRefresh)
    {
        var gen = _generation;
        var commentsGen = _commentsGeneration;
        var canSeeVideos = channel.Can("video.view_private");
        var canSeeStats = channel.Can("analytics.view");
        var canModerate = channel.Can("comment.moderate");
        var (current, previous) = StudioDateWindow.LastDays(RecentDays, _now(), _zone);

        var countsTask = canSeeVideos ? SafeAsync(() => _api.GetContentCountsAsync(channel.Id)) : Task.FromResult<DashboardContentCounts?>(null);
        var scheduledTask = canSeeVideos ? SafeAsync(() => _api.ListContentAsync(channel.Id, "scheduled", ScheduledFetchLimit)) : Task.FromResult<IReadOnlyList<DashboardVideo>?>(null);
        var draftsTask = canSeeVideos ? SafeAsync(() => _api.ListContentAsync(channel.Id, "drafts", DraftsCount, "newest")) : Task.FromResult<IReadOnlyList<DashboardVideo>?>(null);
        var heldTask = canModerate ? SafeAsync(() => _api.ListHeldCommentsAsync(channel.Id, HeldCount)) : Task.FromResult<DashboardHeldComments?>(null);
        var summaryTask = canModerate ? SafeAsync(() => _api.GetCommentSummaryAsync(channel.Id)) : Task.FromResult<DashboardCommentSummary?>(null);
        var overviewTask = canSeeStats ? SafeAsync(() => _api.GetChannelOverviewAsync(channel.Id, current.DateFrom, current.DateTo, current.TimeZone)) : Task.FromResult<DashboardChannelOverview?>(null);
        var previousTask = canSeeStats ? SafeAsync(() => _api.GetChannelOverviewAsync(channel.Id, previous.DateFrom, previous.DateTo, previous.TimeZone)) : Task.FromResult<DashboardChannelOverview?>(null);
        var uploadTasks = UploadStates
            .Select(s => canSeeVideos ? SafeAsync(() => _api.ListContentAsync(channel.Id, s, RecentCount, "newest")) : Task.FromResult<IReadOnlyList<DashboardVideo>?>(null))
            .ToArray();

        await Task.WhenAll(
            countsTask, scheduledTask, draftsTask, heldTask, summaryTask, overviewTask, previousTask,
            Task.WhenAll(uploadTasks));

        var published = uploadTasks[Array.IndexOf(UploadStates.ToArray(), "published")].Result;
        var latest = published?.FirstOrDefault();
        double? latestWatch = null;
        if (latest != null && canSeeStats && gen == _generation)
        {
            latestWatch = await SafeValueAsync(() => _api.GetVideoWatchTimeAsync(channel.Id, latest.Id, current.DateFrom, current.DateTo, current.TimeZone));
        }

        if (gen != _generation) return;

        Counts = Fresh(Counts, countsTask.Result, isRefresh);
        TasksFailed = canSeeVideos && Counts == null;

        var answeredUploads = uploadTasks.Select(t => t.Result).Where(list => list != null).Select(list => list!).ToList();
        if (canSeeVideos)
        {
            if (isRefresh && Recent != null && answeredUploads.Count < uploadTasks.Length)
            {
                // Without the lists that did not answer, videos that are shown would go
            }
            else if (answeredUploads.Count > 0)
            {
                Recent = Fresh(Recent, answeredUploads
                    .SelectMany(list => list)
                    .OrderByDescending(v => v.DateCreated ?? DateTimeOffset.MinValue)
                    .Take(RecentCount)
                    .ToList(), isRefresh);
                RecentFailed = false;
            }
            else
            {
                Recent = null;
                RecentFailed = true;
            }
        }
        else
        {
            Recent = null;
            RecentFailed = false;
        }

        if (!isRefresh || published != null)
        {
            if (!isRefresh || latestWatch != null || latest?.Id != Latest?.Id) LatestWatchTimeSeconds = latestWatch;
            Latest = latest == null ? null : Fresh(Latest, latest, isRefresh);
        }

        if (canSeeVideos)
        {
            if (draftsTask.Result != null && scheduledTask.Result != null)
            {
                Drafts = Fresh(Drafts, draftsTask.Result.Take(DraftsCount).ToList(), isRefresh);
                Scheduled = Fresh(Scheduled, scheduledTask.Result
                    .OrderBy(v => v.ScheduledPublishDate ?? DateTimeOffset.MaxValue)
                    .Take(NextScheduledCount)
                    .ToList(), isRefresh);
                DraftsFailed = false;
            }
            else if (!isRefresh || Drafts == null)
            {
                Drafts = null;
                Scheduled = null;
                DraftsFailed = true;
            }
        }
        else
        {
            Drafts = null;
            Scheduled = null;
            DraftsFailed = false;
        }

        Held = Fresh(Held, heldTask.Result, isRefresh);
        HeldFailed = canModerate && Held == null;

        // Both or neither: the change is between the two
        if (!isRefresh || Overview == null || (overviewTask.Result != null && previousTask.Result != null))
        {
            Overview = Fresh(Overview, overviewTask.Result, isRefresh);
            Previous = Fresh(Previous, previousTask.Result, isRefresh);
        }

        TotalsFailed = canSeeStats && Overview == null;

        if (commentsGen == _commentsGeneration)
        {
            CommentSummary = Fresh(CommentSummary, summaryTask.Result, isRefresh);
            RecentCommentsFailed = canModerate && CommentSummary == null;
            RecentCommentsLoading = false;
        }

        // Those cards are drawn with the values above
        if (isRefresh) return;
        HasLoaded = true;
        IsLoading = false;
        NotifyDerived();
    }

    public async Task RetryTasksAsync()
    {
        if (_shell.ActiveChannel is not { } channel || !channel.Can("video.view_private")) return;
        var gen = _generation;
        TasksFailed = false;
        var counts = await SafeAsync(() => _api.GetContentCountsAsync(channel.Id));
        if (gen != _generation) return;
        Counts = counts;
        TasksFailed = counts == null;
        NotifyDerived();
    }

    public async Task RetryRecentAsync()
    {
        if (_shell.ActiveChannel is not { } channel || !channel.Can("video.view_private")) return;
        var gen = _generation;
        RecentFailed = false;
        var tasks = UploadStates.Select(s => SafeAsync(() => _api.ListContentAsync(channel.Id, s, RecentCount, "newest"))).ToArray();
        await Task.WhenAll(tasks);
        if (gen != _generation) return;
        var answered = tasks.Select(t => t.Result).Where(l => l != null).Select(l => l!).ToList();
        if (answered.Count > 0)
        {
            Recent = answered.SelectMany(l => l).OrderByDescending(v => v.DateCreated ?? DateTimeOffset.MinValue).Take(RecentCount).ToList();
            RecentFailed = false;
            var published = tasks[Array.IndexOf(UploadStates.ToArray(), "published")].Result;
            if (Latest == null && published?.FirstOrDefault() is { } latest)
            {
                Latest = latest;
                if (channel.Can("analytics.view"))
                {
                    var (current, _) = StudioDateWindow.LastDays(RecentDays, _now(), _zone);
                    var watch = await SafeValueAsync(() => _api.GetVideoWatchTimeAsync(channel.Id, latest.Id, current.DateFrom, current.DateTo, current.TimeZone));
                    if (gen == _generation) LatestWatchTimeSeconds = watch;
                }
            }
        }
        else
        {
            Recent = null;
            RecentFailed = true;
        }

        NotifyDerived();
    }

    public async Task RetryDraftsAsync()
    {
        if (_shell.ActiveChannel is not { } channel || !channel.Can("video.view_private")) return;
        var gen = _generation;
        DraftsFailed = false;
        var draftsTask = SafeAsync(() => _api.ListContentAsync(channel.Id, "drafts", DraftsCount, "newest"));
        var scheduledTask = SafeAsync(() => _api.ListContentAsync(channel.Id, "scheduled", ScheduledFetchLimit));
        await Task.WhenAll(draftsTask, scheduledTask);
        if (gen != _generation) return;
        if (draftsTask.Result != null && scheduledTask.Result != null)
        {
            Drafts = draftsTask.Result.Take(DraftsCount).ToList();
            Scheduled = scheduledTask.Result.OrderBy(v => v.ScheduledPublishDate ?? DateTimeOffset.MaxValue).Take(NextScheduledCount).ToList();
            DraftsFailed = false;
        }
        else
        {
            Drafts = null;
            Scheduled = null;
            DraftsFailed = true;
        }
    }

    public async Task RetryHeldAsync()
    {
        if (_shell.ActiveChannel is not { } channel || !channel.Can("comment.moderate")) return;
        var gen = _generation;
        HeldFailed = false;
        var held = await SafeAsync(() => _api.ListHeldCommentsAsync(channel.Id, HeldCount));
        if (gen != _generation) return;
        Held = held;
        HeldFailed = held == null;
    }

    public async Task RetryTotalsAsync()
    {
        if (_shell.ActiveChannel is not { } channel || !channel.Can("analytics.view")) return;
        var gen = _generation;
        TotalsFailed = false;
        var (current, previous) = StudioDateWindow.LastDays(RecentDays, _now(), _zone);
        var currentTask = SafeAsync(() => _api.GetChannelOverviewAsync(channel.Id, current.DateFrom, current.DateTo, current.TimeZone));
        var prevTask = SafeAsync(() => _api.GetChannelOverviewAsync(channel.Id, previous.DateFrom, previous.DateTo, previous.TimeZone));
        await Task.WhenAll(currentTask, prevTask);
        if (gen != _generation) return;
        Overview = currentTask.Result;
        Previous = prevTask.Result;
        TotalsFailed = Overview == null;
        NotifyDerived();
    }

    public async Task RetryRecentCommentsAsync()
    {
        if (_shell.ActiveChannel is not { } channel || !channel.Can("comment.moderate")) return;
        var gen = Interlocked.Increment(ref _commentsGeneration);
        RecentCommentsLoading = true;
        RecentCommentsFailed = false;
        var summary = await SafeAsync(() => _api.GetCommentSummaryAsync(channel.Id));
        if (gen != _commentsGeneration) return;
        CommentSummary = summary;
        RecentCommentsFailed = summary == null;
        RecentCommentsLoading = false;
    }

    private async Task<T?> SafeAsync<T>(Func<Task<T>> work) where T : class
    {
        try
        {
            return await work();
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
            return null;
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or OperationCanceledException)
        {
            Logger.Warn("dashboard card failed", ex);
            return null;
        }
    }

    private async Task<double?> SafeValueAsync(Func<Task<double>> work)
    {
        try
        {
            return await work();
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
            return null;
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or OperationCanceledException)
        {
            Logger.Warn("dashboard metric failed", ex);
            return null;
        }
    }
}
