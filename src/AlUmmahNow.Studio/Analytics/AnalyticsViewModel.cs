using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Shell;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.Analytics;

/// <summary>Totals summed from a channel's daily analytics series (matching web <c>sumMetrics</c>).</summary>
public sealed record AnalyticsPeriodTotals(
    long Views,
    double WatchTimeSeconds,
    double AvgViewDurationSeconds,
    long Likes,
    long Comments,
    long Subscribers)
{
    public static readonly AnalyticsPeriodTotals Zero = new(0, 0, 0, 0, 0, 0);

    public static AnalyticsPeriodTotals Sum(IReadOnlyList<DailyMetric> days)
    {
        if (days.Count == 0) return Zero;
        long views = 0, likes = 0, comments = 0, subscribers = 0;
        double watchSeconds = 0;
        foreach (var d in days)
        {
            views += d.Views;
            watchSeconds += d.WatchTimeSeconds;
            likes += d.Likes;
            comments += d.Comments;
            subscribers += d.Subscribers;
        }

        var avg = views > 0 ? Math.Round(watchSeconds / views) : 0;
        return new AnalyticsPeriodTotals(views, watchSeconds, avg, likes, comments, subscribers);
    }
}

/// <summary>
/// Per-channel Studio Analytics and per-video drill-down (docs/studio-parity.md §8 &amp; §4, web <c>ChannelAnalytics.tsx</c> &amp; <c>VideoAnalytics.tsx</c>).
/// Strictly scoped per channel: switching channels immediately clears all prior channel and video state.
/// </summary>
public sealed partial class AnalyticsViewModel : ObservableObject
{
    public static readonly IReadOnlyList<int> Ranges = new[] { 7, 28, 90, 365 };

    public static readonly IReadOnlyList<AnalyticsRangePreset> RangePresets = new[]
    {
        AnalyticsRangePreset.Days7,
        AnalyticsRangePreset.Days28,
        AnalyticsRangePreset.Days90,
        AnalyticsRangePreset.Days365,
        AnalyticsRangePreset.AllTime,
    };

    public static readonly IReadOnlyList<string> ChartMetrics = new[]
    {
        "views", "watchTime", "likes", "comments", "subscribers",
    };

    private static readonly Logger Logger = Log.For("analytics");

    private readonly StudioShellViewModel _shell;
    private readonly IStudioApi _api;
    private readonly IStudioAnalyticsApi? _analyticsApi;
    private readonly Func<DateTimeOffset> _now;
    private readonly TimeZoneInfo? _zone;
    private int _generation;
    private int _topGeneration;
    private int _videoGeneration;
    private string? _autoRetriedKey;
    private bool _syncingRange;

    [ObservableProperty] private int _days = 28;
    [ObservableProperty] private AnalyticsRangePreset _rangePreset = AnalyticsRangePreset.Days28;
    [ObservableProperty] private ChannelAnalytics? _data;
    [ObservableProperty] private StudioChannelAnalyticsData? _overview;
    [ObservableProperty] private StudioChannelAnalyticsData? _previous;
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private bool _overviewFailed;
    [ObservableProperty] private string? _errorKey;
    [ObservableProperty] private string _metric = "views";

    [ObservableProperty] private IReadOnlyList<TopContentItem> _topContent = Array.Empty<TopContentItem>();
    [ObservableProperty] private string? _topCursor;
    [ObservableProperty] private TopContentSort _topSort = TopContentSort.Views;
    [ObservableProperty] private bool _topFailed;
    [ObservableProperty] private bool _isLoadingMoreTop;

    // Per-video analytics drill-down
    [ObservableProperty] private string? _selectedVideoId;
    [ObservableProperty] private string? _selectedVideoTitle;

    /// <summary>The video on screen is another channel's, shared through this collaboration.</summary>
    [ObservableProperty] private string? _selectedCollaborationId;
    [ObservableProperty] private double? _selectedVideoDurationSeconds;
    [ObservableProperty] private StudioVideoAnalyticsData? _videoAnalytics;
    [ObservableProperty] private RetentionCurve? _videoRetention;
    [ObservableProperty] private bool _isVideoLoading;
    [ObservableProperty] private bool _videoFailed;

    /// <summary>
    /// Analytics answered 404 <c>feature_off</c> or 402 for this channel: the page is hidden, with no text.
    /// The next load (channel switch) shows it again if the server allows it there.
    /// </summary>
    [ObservableProperty] private bool _isHidden;

    /// <summary>Delay before the single automatic retry on section failure (web <c>AUTO_RETRY_MS = 2000</c>). Set to <see cref="TimeSpan.Zero"/> to disable in tests.</summary>
    public TimeSpan AutoRetryDelay { get; set; } = TimeSpan.FromSeconds(2);

    public AnalyticsViewModel(
        StudioShellViewModel shell,
        IStudioApi api,
        Func<DateTimeOffset>? now = null,
        IStudioAnalyticsApi? analyticsApi = null,
        TimeZoneInfo? zone = null)
    {
        _shell = shell;
        _api = api;
        _analyticsApi = analyticsApi;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _zone = zone;
        _shell.ChannelChanged += (_, _) =>
        {
            ClearChannelState();
            _ = LoadAsync();
        };
    }

    public StudioChannel? ActiveChannel => _shell.ActiveChannel;

    /// <summary>The person goes back from a shared video: to the videos the channel joined.</summary>
    public event EventHandler? SharedVideoClosed;

    public bool IsViewingVideo => !string.IsNullOrEmpty(SelectedVideoId);

    public DateTimeOffset? TotalsUpdatedAt => IsViewingVideo ? VideoAnalytics?.TotalsUpdatedAt : Overview?.TotalsUpdatedAt;

    public TrafficData Traffic => Overview?.Traffic ?? TrafficData.Empty;

    public AnalyticsPeriodTotals PeriodTotals => Overview != null
        ? AnalyticsPeriodTotals.Sum(Overview.Daily)
        : Data != null
            ? new AnalyticsPeriodTotals(
                Data.Totals.Views,
                Data.Totals.WatchTimeMinutes * 60.0,
                Data.Totals.Views > 0 ? Math.Round((Data.Totals.WatchTimeMinutes * 60.0) / Data.Totals.Views) : Data.Totals.AverageViewSeconds,
                Data.Totals.Likes,
                Data.Totals.Comments,
                Data.Totals.Subscribers)
            : AnalyticsPeriodTotals.Zero;

    public AnalyticsPeriodTotals? PreviousTotals => Previous != null ? AnalyticsPeriodTotals.Sum(Previous.Daily) : null;

    public int? ViewsChange => ChangePercent(PeriodTotals.Views, PreviousTotals?.Views);
    public int? WatchTimeChange => ChangePercent(PeriodTotals.WatchTimeSeconds, PreviousTotals?.WatchTimeSeconds);
    public int? AvgViewDurationChange => ChangePercent(PeriodTotals.AvgViewDurationSeconds, PreviousTotals?.AvgViewDurationSeconds);
    public int? LikesChange => ChangePercent(PeriodTotals.Likes, PreviousTotals?.Likes);
    public int? CommentsChange => ChangePercent(PeriodTotals.Comments, PreviousTotals?.Comments);
    public int? SubscribersChange => ChangePercent(PeriodTotals.Subscribers, PreviousTotals?.Subscribers);

    public static int? ChangePercent(double current, double? previous)
    {
        if (previous == null || previous.Value <= 0) return null;
        return (int)Math.Round(((current - previous.Value) / previous.Value) * 100.0);
    }

    public bool IsWatchTimeMetric => Metric is "watchTime" or "watch";

    /// <summary>Whether the watch-time chart series uses hours (true) or minutes (false), matching web <c>watchTimeUnit</c>.</summary>
    public bool WatchTimeSeriesUsesHours
    {
        get
        {
            var maxSeconds = Overview?.Daily.Count > 0
                ? Overview.Daily.Max(d => d.WatchTimeSeconds)
                : Data?.Daily.Count > 0
                    ? Data.Daily.Max(d => d.WatchTimeMinutes * 60.0)
                    : 0;
            return maxSeconds >= 2 * 3600;
        }
    }

    /// <summary>The selected metric per day (watch time in hours or minutes according to <see cref="WatchTimeSeriesUsesHours"/>).</summary>
    public IReadOnlyList<(DateTime Date, double Value)> Series
    {
        get
        {
            if (Overview is { Daily: { Count: > 0 } daily })
            {
                var hours = WatchTimeSeriesUsesHours;
                return daily.Select(d => (d.Day, MetricValue(d, hours))).ToList();
            }

            if (Data is { Daily: { Count: > 0 } legacy })
            {
                var hours = WatchTimeSeriesUsesHours;
                return legacy.Select(d => (d.Date, IsWatchTimeMetric
                    ? Math.Round((d.WatchTimeMinutes * 60.0) / (hours ? 3600.0 : 60.0), 1)
                    : (double)d.Views)).ToList();
            }

            return new List<(DateTime, double)>();
        }
    }

    private double MetricValue(DailyMetric d, bool watchHours) => Metric switch
    {
        "watchTime" or "watch" => Math.Round(d.WatchTimeSeconds / (watchHours ? 3600.0 : 60.0), 1),
        "likes" => d.Likes,
        "comments" => d.Comments,
        "subscribers" => d.Subscribers,
        _ => d.Views,
    };

    partial void OnDaysChanged(int value)
    {
        if (_syncingRange) return;
        _syncingRange = true;
        try
        {
            RangePreset = value switch
            {
                7 => AnalyticsRangePreset.Days7,
                90 => AnalyticsRangePreset.Days90,
                365 => AnalyticsRangePreset.Days365,
                _ => AnalyticsRangePreset.Days28,
            };
        }
        finally
        {
            _syncingRange = false;
        }

        ReloadForRangeChange();
    }

    partial void OnRangePresetChanged(AnalyticsRangePreset value)
    {
        if (_syncingRange) return;
        _syncingRange = true;
        try
        {
            if (value != AnalyticsRangePreset.AllTime) Days = AnalyticsDateWindow.DaysFor(value);
        }
        finally
        {
            _syncingRange = false;
        }

        ReloadForRangeChange();
    }

    private void ReloadForRangeChange()
    {
        _autoRetriedKey = null;
        if (IsViewingVideo) _ = LoadSelectedVideoAsync();
        else _ = LoadAsync();
    }

    partial void OnMetricChanged(string value)
    {
        OnPropertyChanged(nameof(IsWatchTimeMetric));
        OnPropertyChanged(nameof(Series));
    }

    partial void OnDataChanged(ChannelAnalytics? value) => NotifyOverviewDerived();

    partial void OnOverviewChanged(StudioChannelAnalyticsData? value) => NotifyOverviewDerived();

    partial void OnPreviousChanged(StudioChannelAnalyticsData? value) => NotifyOverviewDerived();

    partial void OnSelectedVideoIdChanged(string? value)
    {
        OnPropertyChanged(nameof(IsViewingVideo));
        OnPropertyChanged(nameof(TotalsUpdatedAt));
    }

    partial void OnVideoAnalyticsChanged(StudioVideoAnalyticsData? value) => OnPropertyChanged(nameof(TotalsUpdatedAt));

    private void NotifyOverviewDerived()
    {
        OnPropertyChanged(nameof(Series));
        OnPropertyChanged(nameof(WatchTimeSeriesUsesHours));
        OnPropertyChanged(nameof(PeriodTotals));
        OnPropertyChanged(nameof(PreviousTotals));
        OnPropertyChanged(nameof(Traffic));
        OnPropertyChanged(nameof(TotalsUpdatedAt));
        OnPropertyChanged(nameof(ViewsChange));
        OnPropertyChanged(nameof(WatchTimeChange));
        OnPropertyChanged(nameof(AvgViewDurationChange));
        OnPropertyChanged(nameof(LikesChange));
        OnPropertyChanged(nameof(CommentsChange));
        OnPropertyChanged(nameof(SubscribersChange));
    }

    /// <summary>Immediately clears all prior channel and video state so switching channels never leaves stale data on screen.</summary>
    private void ClearChannelState()
    {
        Interlocked.Increment(ref _generation);
        Interlocked.Increment(ref _topGeneration);
        Interlocked.Increment(ref _videoGeneration);
        _autoRetriedKey = null;
        Data = null;
        Overview = null;
        Previous = null;
        OverviewFailed = false;
        ErrorKey = null;
        IsLoading = false;
        IsHidden = false;
        TopContent = Array.Empty<TopContentItem>();
        TopCursor = null;
        TopFailed = false;
        IsLoadingMoreTop = false;
        SelectedCollaborationId = null;
        SelectedVideoId = null;
        SelectedVideoTitle = null;
        SelectedVideoDurationSeconds = null;
        VideoAnalytics = null;
        VideoRetention = null;
        IsVideoLoading = false;
        VideoFailed = false;
        OnPropertyChanged(nameof(ActiveChannel));
        NotifyOverviewDerived();
    }

    public (AnalyticsDateWindow Current, AnalyticsDateWindow? Previous) CurrentWindows() =>
        AnalyticsDateWindow.ForPreset(RangePreset, _now(), createdAt: null, zone: _zone);

    private async Task<IReadOnlyList<TopVideo>> WithLocalizedTitlesAsync(string channelId, IReadOnlyList<TopVideo> top)
    {
        if (top.Count == 0 || top.All(v => v.TitleLocalized.Count > 0)) return top;
        try
        {
            var page = await _api.ListVideosAsync(new StudioVideoQuery { ChannelId = channelId, Limit = 100 });
            var byId = page.Items.GroupBy(v => v.Id).ToDictionary(g => g.Key, g => g.First().TitleLocalized);
            return top.Select(v => v.TitleLocalized.Count == 0 && byId.TryGetValue(v.Id, out var localized)
                ? new TopVideo(v.Id, v.Title, v.Views, localized, v.ThumbnailUrl)
                : v).ToList();
        }
        catch (StudioApiException ex)
        {
            Logger.Warn("top video titles kept as uploaded", ex);
            return top;
        }
    }

    public async Task LoadAsync()
    {
        if (_shell.ActiveChannel is not { } channel)
        {
            ClearChannelState();
            return;
        }

        var gen = Interlocked.Increment(ref _generation);
        var topGen = Interlocked.Increment(ref _topGeneration);
        IsLoading = true;
        IsLoadingMoreTop = false;
        OverviewFailed = false;
        TopFailed = false;
        ErrorKey = null;

        if (_analyticsApi == null)
        {
            await LoadLegacyAsync(channel, gen);
            return;
        }

        var (currentWindow, previousWindow) = CurrentWindows();
        StudioChannelAnalyticsData? current = null;
        StudioChannelAnalyticsData? before = null;
        TopContentPage? topPage = null;
        string? overviewErr = null;
        var hide = false;

        async Task LoadOverviewPartAsync()
        {
            try
            {
                current = await _analyticsApi.GetChannelAnalyticsAsync(channel.Id, currentWindow);
            }
            catch (AuthRequiredException)
            {
                _shell.ReportAuthRequired();
            }
            catch (StudioApiException ex) when (ex.HidesFeature)
            {
                Logger.Info("analytics is off for this channel: " + ex.Message);
                hide = true;
            }
            catch (RateLimitedException ex)
            {
                Logger.Warn("analytics rate limited", ex);
                overviewErr = "studio.analytics.failed";
            }
            catch (OperationCanceledException)
            {
            }
            catch (StudioApiException ex)
            {
                Logger.Warn("analytics did not load", ex);
                overviewErr = ex.Status == 403 ? "studio.analytics.ownerOnly" : "studio.analytics.failed";
            }
        }

        async Task LoadPreviousPartAsync()
        {
            if (previousWindow == null) return;
            try
            {
                before = await _analyticsApi.GetChannelAnalyticsAsync(channel.Id, previousWindow);
            }
            catch (Exception ex) when (ex is StudioApiException or RateLimitedException or OperationCanceledException or AuthRequiredException)
            {
                Logger.Warn("previous period analytics did not load", ex);
            }
        }

        async Task LoadTopPartAsync()
        {
            try
            {
                topPage = await _analyticsApi.GetTopContentAsync(channel.Id, currentWindow, TopSort);
            }
            catch (AuthRequiredException)
            {
                _shell.ReportAuthRequired();
            }
            catch (Exception ex) when (ex is StudioApiException or RateLimitedException or OperationCanceledException)
            {
                Logger.Warn("top content did not load", ex);
            }
        }

        await Task.WhenAll(LoadOverviewPartAsync(), LoadPreviousPartAsync(), LoadTopPartAsync());

        if (gen != _generation) return;

        if (hide)
        {
            Data = null;
            Overview = null;
            Previous = null;
            TopContent = Array.Empty<TopContentItem>();
            TopCursor = null;
            IsHidden = true;
            OverviewFailed = false;
            TopFailed = false;
            ErrorKey = null;
            IsLoading = false;
            _ = _shell.RefreshFeaturesAsync(force: true);
            return;
        }

        IsHidden = false;
        Overview = current;
        Previous = before;
        Data = current != null ? ToLegacy(current, topPage?.Items) : null;
        OverviewFailed = current == null;
        ErrorKey = current == null ? (overviewErr ?? "studio.analytics.failed") : null;

        if (topGen == _topGeneration)
        {
            TopContent = topPage?.Items ?? Array.Empty<TopContentItem>();
            TopCursor = topPage?.Cursor;
            TopFailed = topPage == null;
        }

        IsLoading = false;

        ScheduleAutoRetryIfNeeded(channel.Id, currentWindow, gen);
    }

    private async Task LoadLegacyAsync(StudioChannel channel, int gen)
    {
        try
        {
            var to = _now();
            var days = RangePreset == AnalyticsRangePreset.AllTime ? 365 : AnalyticsDateWindow.DaysFor(RangePreset);
            var data = await _api.ChannelAnalyticsAsync(channel.Id, to.AddDays(-(days - 1)), to);
            data.TopVideos = await WithLocalizedTitlesAsync(channel.Id, data.TopVideos);
            if (gen == _generation)
            {
                Data = data;
                Overview = null;
                Previous = null;
                TopContent = data.TopVideos.Select(v => new TopContentItem
                {
                    VideoId = v.Id,
                    Title = v.Title,
                    TitleLocalized = v.TitleLocalized,
                    ThumbnailUrl = v.ThumbnailUrl,
                    Views = v.Views,
                }).ToList();
                TopCursor = null;
                OverviewFailed = false;
                TopFailed = false;
                IsHidden = false;
            }
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
        }
        catch (StudioApiException ex) when (ex.HidesFeature)
        {
            Logger.Info("analytics is off for this channel: " + ex.Message);
            if (gen == _generation)
            {
                Data = null;
                Overview = null;
                Previous = null;
                TopContent = Array.Empty<TopContentItem>();
                IsHidden = true;
            }

            _ = _shell.RefreshFeaturesAsync(force: true);
        }
        catch (RateLimitedException ex)
        {
            Logger.Warn("analytics rate limited", ex);
            if (gen == _generation)
            {
                OverviewFailed = true;
                ErrorKey = "studio.analytics.failed";
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (StudioApiException ex)
        {
            Logger.Warn("analytics did not load", ex);
            if (gen == _generation)
            {
                OverviewFailed = true;
                ErrorKey = ex.Status == 403 ? "studio.analytics.ownerOnly" : "studio.analytics.failed";
            }
        }
        finally
        {
            if (gen == _generation) IsLoading = false;
        }
    }

    private void ScheduleAutoRetryIfNeeded(string channelId, AnalyticsDateWindow window, int gen)
    {
        if (AutoRetryDelay <= TimeSpan.Zero || (!OverviewFailed && !TopFailed)) return;
        var key = channelId + "/" + window.DateFrom + "/" + window.DateTo;
        if (string.Equals(_autoRetriedKey, key, StringComparison.Ordinal)) return;
        _autoRetriedKey = key;
        var retryOverview = OverviewFailed;
        _ = RunAutoRetryAsync(gen, retryOverview);
    }

    private async Task RunAutoRetryAsync(int gen, bool retryOverview)
    {
        try
        {
            await Task.Delay(AutoRetryDelay);
            if (gen != _generation || IsViewingVideo) return;
            if (retryOverview) await LoadAsync();
            else await LoadTopAsync(TopSort);
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
        }
    }

    public async Task ChangeTopSortAsync(TopContentSort sort)
    {
        if (TopSort == sort && !TopFailed) return;
        TopSort = sort;
        TopCursor = null;
        await LoadTopAsync(sort);
    }

    public async Task LoadTopAsync(TopContentSort? sort = null)
    {
        if (_analyticsApi == null || _shell.ActiveChannel is not { } channel) return;
        var nextSort = sort ?? TopSort;
        TopSort = nextSort;
        var topGen = Interlocked.Increment(ref _topGeneration);
        IsLoadingMoreTop = false;
        TopFailed = false;
        try
        {
            var (current, _) = CurrentWindows();
            var page = await _analyticsApi.GetTopContentAsync(channel.Id, current, nextSort);
            if (topGen != _topGeneration) return;
            TopContent = page.Items;
            TopCursor = page.Cursor;
            TopFailed = false;
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or OperationCanceledException)
        {
            Logger.Warn("top content did not load", ex);
            if (topGen == _topGeneration) TopFailed = true;
        }
    }

    public async Task LoadMoreTopAsync()
    {
        if (_analyticsApi == null || _shell.ActiveChannel is not { } channel || string.IsNullOrEmpty(TopCursor) || IsLoadingMoreTop) return;
        var topGen = _topGeneration;
        IsLoadingMoreTop = true;
        try
        {
            var (current, _) = CurrentWindows();
            var page = await _analyticsApi.GetTopContentAsync(channel.Id, current, TopSort, TopCursor);
            if (topGen != _topGeneration) return;
            var merged = new List<TopContentItem>(TopContent.Count + page.Items.Count);
            merged.AddRange(TopContent);
            merged.AddRange(page.Items);
            TopContent = merged;
            TopCursor = page.Cursor;
            TopFailed = false;
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or OperationCanceledException)
        {
            Logger.Warn("load more top content failed", ex);
            if (topGen == _topGeneration) TopFailed = true;
        }
        finally
        {
            if (topGen == _topGeneration) IsLoadingMoreTop = false;
        }
    }

    /// <summary>Opens per-video analytics for <paramref name="videoId"/> inside the Analytics page.</summary>
    public Task OpenVideoAsync(string videoId, string title, double? durationSeconds = null)
    {
        SelectedCollaborationId = null;
        return SelectVideoAsync(videoId, title, durationSeconds);
    }

    /// <summary>The same page for a video the channel joined, with the numbers its own channel shares.</summary>
    public Task OpenSharedVideoAsync(Collaboration row, string title)
    {
        if (!row.OpensAnalytics || row.Item is not { } item) return Task.CompletedTask;
        SelectedCollaborationId = row.Id;
        return SelectVideoAsync(item.Id, title, item.Duration);
    }

    private Task SelectVideoAsync(string videoId, string title, double? durationSeconds)
    {
        SelectedVideoId = videoId;
        SelectedVideoTitle = title;
        SelectedVideoDurationSeconds = durationSeconds;
        VideoAnalytics = null;
        VideoRetention = null;
        VideoFailed = false;
        return LoadSelectedVideoAsync();
    }

    /// <summary>Returns from per-video analytics to the channel overview, or to the joined videos.</summary>
    public void CloseVideo()
    {
        var shared = SelectedCollaborationId != null;
        LeaveVideo();
        if (shared) SharedVideoClosed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Another page is on screen: Analytics is the channel's own again.</summary>
    public void LeaveSharedVideo()
    {
        if (SelectedCollaborationId != null) LeaveVideo();
    }

    private void LeaveVideo()
    {
        SelectedCollaborationId = null;
        Interlocked.Increment(ref _videoGeneration);
        SelectedVideoId = null;
        SelectedVideoTitle = null;
        SelectedVideoDurationSeconds = null;
        VideoAnalytics = null;
        VideoRetention = null;
        IsVideoLoading = false;
        VideoFailed = false;
    }

    public async Task LoadSelectedVideoAsync()
    {
        if (_shell.ActiveChannel is not { } channel || string.IsNullOrEmpty(SelectedVideoId)) return;
        var videoId = SelectedVideoId!;
        var gen = Interlocked.Increment(ref _videoGeneration);
        IsVideoLoading = true;
        VideoFailed = false;

        try
        {
            if (_analyticsApi == null)
            {
                var (w, _) = CurrentWindows();
                var legacy = await _api.VideoAnalyticsAsync(videoId, w.FromUtc, w.ToUtc);
                if (gen != _videoGeneration) return;
                VideoAnalytics = new StudioVideoAnalyticsData
                {
                    VideoId = videoId,
                    Title = SelectedVideoTitle ?? "",
                    Views = legacy.Views,
                    Likes = legacy.Likes,
                    Comments = legacy.Comments,
                    WatchTimeSeconds = legacy.WatchTimeMinutes * 60.0,
                    AvgViewDurationSeconds = legacy.AverageViewSeconds,
                };
                VideoRetention = null;
                VideoFailed = false;
                return;
            }

            var (current, _) = CurrentWindows();
            StudioVideoAnalyticsData? stats = null;
            RetentionCurve? curve = null;
            double? length = null;

            async Task FetchSharedAsync(string collaborationId)
            {
                try
                {
                    (stats, curve, length) = await _analyticsApi.GetSharedVideoAnalyticsAsync(channel.Id, collaborationId, current);
                }
                catch (AuthRequiredException)
                {
                    _shell.ReportAuthRequired();
                }
                catch (Exception ex) when (ex is StudioApiException or RateLimitedException or OperationCanceledException)
                {
                    Logger.Warn("shared video analytics did not load", ex);
                }
            }

            async Task FetchStatsAsync()
            {
                try
                {
                    stats = await _analyticsApi.GetVideoAnalyticsAsync(channel.Id, videoId, current);
                }
                catch (AuthRequiredException)
                {
                    _shell.ReportAuthRequired();
                }
                catch (Exception ex) when (ex is StudioApiException or RateLimitedException or OperationCanceledException)
                {
                    Logger.Warn("video analytics did not load", ex);
                }
            }

            async Task FetchRetentionAsync()
            {
                try
                {
                    curve = await _analyticsApi.GetVideoRetentionAsync(channel.Id, videoId, current);
                }
                catch (Exception ex) when (ex is StudioApiException or RateLimitedException or OperationCanceledException or AuthRequiredException)
                {
                    Logger.Warn("video retention did not load", ex);
                }
            }

            if (SelectedCollaborationId is { } shared) await FetchSharedAsync(shared);
            else await Task.WhenAll(FetchStatsAsync(), FetchRetentionAsync());
            if (gen != _videoGeneration) return;
            if (length != null) SelectedVideoDurationSeconds = length;
            VideoAnalytics = stats;
            VideoRetention = curve;
            VideoFailed = stats == null;
            if (stats != null && !string.IsNullOrWhiteSpace(stats.Title) && string.IsNullOrWhiteSpace(SelectedVideoTitle))
                SelectedVideoTitle = stats.Title;
        }
        finally
        {
            if (gen == _videoGeneration) IsVideoLoading = false;
        }
    }

    private static ChannelAnalytics ToLegacy(StudioChannelAnalyticsData data, IReadOnlyList<TopContentItem>? top)
    {
        var totals = AnalyticsPeriodTotals.Sum(data.Daily);
        return new ChannelAnalytics
        {
            Totals = new AnalyticsTotals
            {
                Views = totals.Views,
                WatchTimeMinutes = totals.WatchTimeSeconds / 60.0,
                AverageViewSeconds = totals.AvgViewDurationSeconds,
                Likes = totals.Likes,
                Comments = totals.Comments,
                Subscribers = totals.Subscribers,
            },
            Daily = data.Daily.Select(d => new AnalyticsDay(d.Day, d.Views, d.WatchTimeSeconds / 60.0)).ToList(),
            TopVideos = (top ?? Array.Empty<TopContentItem>())
                .Select(t => new TopVideo(t.VideoId, t.Title, t.Views, t.TitleLocalized, t.ThumbnailUrl))
                .ToList(),
        };
    }
}
