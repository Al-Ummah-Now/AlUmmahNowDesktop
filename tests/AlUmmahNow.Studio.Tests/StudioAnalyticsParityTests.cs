using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Analytics;
using AlUmmahNow.Studio.Shell;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

/// <summary>Studio Analytics &amp; Per-Video Analytics parity (docs/studio-parity.md §8 &amp; §4) and strict per-channel scoping.</summary>
public sealed class StudioAnalyticsParityTests : IDisposable
{
    private readonly FakeHttpServer _server = new();
    private readonly StudioHttpClient _http;
    private readonly FakeAccounts _accounts = new();
    private readonly FakeTransport _transport = new();
    private readonly DateTimeOffset _now = new(2026, 11, 21, 14, 0, 0, TimeSpan.Zero);

    public StudioAnalyticsParityTests()
    {
        _http = new StudioHttpClient(new Uri(_server.BaseUri, "v1"), _ => Task.FromResult("tok"), "AlUmmahNowStudio/test", "en");
        _transport.Responses["get_ChannelAccessList"] = _ => FakeTransport.Json(new
        {
            data = new object[]
            {
                new { id = "c1", userId = "u1", name = "Noor Channel", handle = "noor", isMain = true, role = "owner", capabilities = Array.Empty<string>() },
                new { id = "c2", userId = "u2", name = "Second Channel", handle = "second", isMain = false, role = "owner", capabilities = Array.Empty<string>() },
                new { id = "c3", userId = "u3", name = "Editor Channel", isMain = false, role = "editor", capabilities = new[] { "video.view_private" } },
            },
        });
        _accounts.Saved.Add(new StudioAccount("u1", "noor@example.org", "Noor", null, null, false));
        _accounts.ActiveId = "u1";
    }

    public void Dispose()
    {
        _http.Dispose();
        _server.Dispose();
    }

    private StudioShellViewModel CreateShell() =>
        new(_accounts, new StudioApiClient(_transport));

    [Fact]
    public async Task Analytics_is_top_level_per_channel_and_hidden_without_analytics_view()
    {
        var api = new StudioApiClient(_transport);
        var shell = new StudioShellViewModel(_accounts, api);
        var vm = new AnalyticsViewModel(shell, api, () => _now, new FakeAnalyticsApi(), TimeZoneInfo.Utc) { AutoRetryDelay = TimeSpan.Zero };
        var pages = new StudioPages(shell, vm, StudioPages.Analytics);
        await shell.InitializeAsync();

        // Top-level page outside Settings
        Assert.Contains(StudioPages.Analytics, StudioPages.All);
        Assert.NotEqual(StudioPages.Settings, StudioPages.Analytics);
        Assert.True(pages.IsVisible(StudioPages.Analytics));
        Assert.Equal(StudioPages.Analytics, pages.Current);

        // Switching to a channel without analytics.view hides Analytics & Reports and moves off them
        shell.SelectChannel(shell.Channels.Single(c => c.Id == "c3"));
        Assert.False(pages.IsVisible(StudioPages.Analytics));
        Assert.False(pages.IsVisible(StudioPages.Reports));
        Assert.NotEqual(StudioPages.Analytics, pages.Current);
    }

    [Fact]
    public async Task AnalyticsClient_parses_channel_top_content_video_and_retention()
    {
        _server.Routes["GET /v1/api/analytics/channels/c1"] = _ => FakeHttpServer.Answer.Json(200, """
        {
          "totalViews": 15000,
          "totalSubscribers": 420,
          "totalsUpdatedAt": "2026-11-21T12:30:00Z",
          "recentMetrics": [
            {"date": "2026-11-20", "views": 100, "likes": 10, "comments": 3, "subscribers": 2, "watchTime": 3600},
            {"date": "2026-11-21", "views": 150, "likes": 15, "comments": 4, "subscribers": 5, "watchTime": 5400}
          ],
          "traffic": {
            "totalViews": 250,
            "sources": {"unknown": 50, "home": 120, "external": 80},
            "externalHosts": [{"host": "alummahnow.org", "views": 60}],
            "surfaces": {"web": 150, "android": 100},
            "devices": {"phone": 180, "desktop": 70},
            "countries": {"EG": 100, "SA": 80, "other": 70},
            "campaigns": {"ramadan": 40}
          }
        }
        """);
        _server.Routes["GET /v1/api/channels/c1/analytics/top-content"] = _ => FakeHttpServer.Answer.Json(200, """
        {
          "success": true,
          "result": {
            "items": [
              {"videoId": "v1", "title": "First", "titleLocalized": {"ar": "الأول"}, "views": 400, "watchTime": 12000, "avgViewDuration": 300}
            ],
            "cursor": "20"
          }
        }
        """);
        _server.Routes["GET /v1/api/analytics/videos/v1"] = _ => FakeHttpServer.Answer.Json(200, """
        {
          "videoId": "v1",
          "title": "First",
          "views": 5000,
          "likes": 200,
          "comments": 35,
          "rangeViews": 400,
          "rangeLikes": 25,
          "rangeComments": 6,
          "watchTime": 12000,
          "avgViewDuration": 300,
          "totalsUpdatedAt": "2026-11-21T12:30:00Z",
          "recentMetrics": [{"date": "2026-11-21", "views": 400, "likes": 25, "comments": 6, "subscribers": 0, "watchTime": 12000}],
          "traffic": {"totalViews": 400, "sources": {"search": 300, "unknown": 100}, "externalHosts": []}
        }
        """);
        _server.Routes["GET /v1/api/analytics/videos/v1/retention"] = _ => FakeHttpServer.Answer.Json(200, """
        {
          "starts": 120,
          "points": [{"bucket": 0, "share": 1.0}, {"bucket": 1, "share": 0.85}]
        }
        """);

        var client = new StudioAnalyticsClient(_http);
        var (window, _) = AnalyticsDateWindow.ForPreset(AnalyticsRangePreset.Days28, _now, zone: TimeZoneInfo.Utc);

        var ch = await client.GetChannelAnalyticsAsync("c1", window);
        Assert.Equal(15000, ch.TotalViews);
        Assert.Equal(420, ch.TotalSubscribers);
        Assert.Equal(new DateTimeOffset(2026, 11, 21, 12, 30, 0, TimeSpan.Zero), ch.TotalsUpdatedAt);
        Assert.Equal(2, ch.Daily.Count);
        Assert.Equal(new[] { "home", "external", "unknown" }, ch.Traffic.TrafficRows().Select(r => r.Key));
        Assert.Single(ch.Traffic.ExternalHosts);

        var top = await client.GetTopContentAsync("c1", window, TopContentSort.WatchTime);
        Assert.Single(top.Items);
        Assert.Equal("الأول", top.Items[0].TitleFor("ar"));
        Assert.Equal("20", top.Cursor);

        var video = await client.GetVideoAnalyticsAsync("c1", "v1", window);
        Assert.Equal(400, video.PeriodViews);
        Assert.Equal(5000, video.Views);
        Assert.Equal(12000, video.WatchTimeSeconds);
        Assert.Equal(new DateTimeOffset(2026, 11, 21, 12, 30, 0, TimeSpan.Zero), video.TotalsUpdatedAt);

        var ret = await client.GetVideoRetentionAsync("c1", "v1", window);
        Assert.Equal(120, ret.Starts);
        Assert.Equal(2, ret.Points!.Count);
    }

    [Fact]
    public void Traffic_and_origin_rows_put_unknown_and_other_last_and_cap_countries_at_ten()
    {
        var countries = new Dictionary<string, long>();
        for (var i = 1; i <= 12; i++) countries[$"C{i}"] = 100 - i;
        countries["other"] = 10;

        var traffic = new TrafficData
        {
            TotalViews = 1200,
            Sources = new Dictionary<string, long> { ["unknown"] = 500, ["search"] = 200, ["home"] = 400 },
            Countries = countries,
        };

        var sources = traffic.TrafficRows();
        Assert.Equal(new[] { "home", "search", "unknown" }, sources.Select(r => r.Key));

        var topCountries = traffic.OriginRows(traffic.Countries, limit: 10);
        Assert.Equal(11, topCountries.Count);
        Assert.Equal(TrafficData.OtherOrigin, topCountries[^1].Key);
        Assert.Equal((100 - 11) + (100 - 12) + 10, topCountries[^1].Views);
    }

    [Fact]
    public void Range_presets_compute_current_and_previous_windows_and_all_time_has_no_previous()
    {
        foreach (var preset in new[] { AnalyticsRangePreset.Days7, AnalyticsRangePreset.Days28, AnalyticsRangePreset.Days90, AnalyticsRangePreset.Days365 })
        {
            var (cur, prev) = AnalyticsDateWindow.ForPreset(preset, _now, zone: TimeZoneInfo.Utc);
            Assert.Equal("2026-11-21", cur.DateTo);
            Assert.NotNull(prev);
        }

        var (allCur, allPrev) = AnalyticsDateWindow.ForPreset(AnalyticsRangePreset.AllTime, _now, zone: TimeZoneInfo.Utc);
        Assert.Equal("2026-11-21", allCur.DateTo);
        Assert.Null(allPrev);
    }

    [Fact]
    public async Task ViewModel_computes_six_tiles_percent_change_switches_all_five_metrics_and_drills_into_video()
    {
        var fake = new FakeAnalyticsApi
        {
            Channel = (_, w) => w.DateTo == "2026-11-21"
                ? new StudioChannelAnalyticsData
                {
                    Daily = new[]
                    {
                        new DailyMetric { Day = new DateTime(2026, 11, 20, 0, 0, 0, DateTimeKind.Utc), Views = 100, Likes = 10, Comments = 4, Subscribers = 2, WatchTimeSeconds = 4000 },
                        new DailyMetric { Day = new DateTime(2026, 11, 21, 0, 0, 0, DateTimeKind.Utc), Views = 200, Likes = 20, Comments = 6, Subscribers = 8, WatchTimeSeconds = 8000 },
                    },
                    TotalsUpdatedAt = _now,
                }
                : new StudioChannelAnalyticsData
                {
                    Daily = new[]
                    {
                        new DailyMetric { Day = new DateTime(2026, 10, 24, 0, 0, 0, DateTimeKind.Utc), Views = 200, Likes = 20, Comments = 5, Subscribers = 5, WatchTimeSeconds = 10000 },
                    },
                },
            Top = (_, _, sort, cursor) => cursor == null
                ? new TopContentPage(new[] { new TopContentItem { VideoId = "v1", Title = "First", Views = 200, WatchTimeSeconds = 8000, AvgViewDurationSeconds = 40 } }, "1")
                : new TopContentPage(new[] { new TopContentItem { VideoId = "v2", Title = "Second", Views = 100, WatchTimeSeconds = 4000, AvgViewDurationSeconds = 40 } }, null),
            Video = (_, vid, _) => new StudioVideoAnalyticsData { VideoId = vid, Title = "First", Views = 900, RangeViews = 200, RangeLikes = 15, RangeComments = 3, WatchTimeSeconds = 8000, AvgViewDurationSeconds = 40 },
            Retention = (_, _, _) => new RetentionCurve(50, new[] { new RetentionPoint(0, 1.0), new RetentionPoint(1, 0.8) }),
        };

        var shell = CreateShell();
        var vm = new AnalyticsViewModel(shell, new StudioApiClient(_transport), () => _now, fake, TimeZoneInfo.Utc) { AutoRetryDelay = TimeSpan.Zero };
        await shell.InitializeAsync();
        await vm.LoadAsync();

        Assert.Equal(300, vm.PeriodTotals.Views);
        Assert.Equal(12000, vm.PeriodTotals.WatchTimeSeconds);
        Assert.Equal(40, vm.PeriodTotals.AvgViewDurationSeconds);
        Assert.Equal(30, vm.PeriodTotals.Likes);
        Assert.Equal(10, vm.PeriodTotals.Comments);
        Assert.Equal(10, vm.PeriodTotals.Subscribers);
        Assert.Equal(50, vm.ViewsChange);
        Assert.Equal(20, vm.WatchTimeChange);
        Assert.Equal(50, vm.LikesChange);
        Assert.Equal(100, vm.CommentsChange);
        Assert.Equal(100, vm.SubscribersChange);

        // Switch through all 5 chartable metrics
        vm.Metric = "watchTime";
        Assert.True(vm.WatchTimeSeriesUsesHours);
        Assert.Equal(new[] { 1.1, 2.2 }, vm.Series.Select(p => p.Value));
        vm.Metric = "likes";
        Assert.Equal(new double[] { 10, 20 }, vm.Series.Select(p => p.Value));
        vm.Metric = "comments";
        Assert.Equal(new double[] { 4, 6 }, vm.Series.Select(p => p.Value));
        vm.Metric = "subscribers";
        Assert.Equal(new double[] { 2, 8 }, vm.Series.Select(p => p.Value));

        // Sort + Load more top content
        await vm.LoadMoreTopAsync();
        Assert.Equal(new[] { "v1", "v2" }, vm.TopContent.Select(x => x.VideoId));
        Assert.Null(vm.TopCursor);
        await vm.ChangeTopSortAsync(TopContentSort.AvgViewDuration);
        Assert.Equal(TopContentSort.AvgViewDuration, vm.TopSort);

        // Per-video analytics drill-down
        await vm.OpenVideoAsync("v1", "First", 600);
        Assert.True(vm.IsViewingVideo);
        Assert.Equal(200, vm.VideoAnalytics!.PeriodViews);
        Assert.Equal(900, vm.VideoAnalytics.Views);
        Assert.Equal(2, vm.VideoRetention!.Points!.Count);

        vm.CloseVideo();
        Assert.False(vm.IsViewingVideo);
        Assert.Null(vm.VideoAnalytics);
    }

    [Fact]
    public async Task Section_errors_are_independent_and_auto_retry_runs_once()
    {
        var topCalls = 0;
        var fake = new FakeAnalyticsApi
        {
            Channel = (_, _) => new StudioChannelAnalyticsData
            {
                Daily = new[] { new DailyMetric { Day = new DateTime(2026, 11, 21, 0, 0, 0, DateTimeKind.Utc), Views = 50 } },
            },
            Top = (_, _, _, _) =>
            {
                topCalls++;
                if (topCalls == 1) throw StudioApiException.FromServer("rebuilding", 503, null);
                return new TopContentPage(new[] { new TopContentItem { VideoId = "v1", Title = "Recovered", Views = 50 } }, null);
            },
        };

        var shell = CreateShell();
        await shell.InitializeAsync();
        var vm = new AnalyticsViewModel(shell, new StudioApiClient(_transport), () => _now, fake, TimeZoneInfo.Utc)
        {
            AutoRetryDelay = TimeSpan.FromMilliseconds(20),
        };
        await vm.LoadAsync();

        // Overview succeeded while Top failed on first try
        Assert.False(vm.OverviewFailed);
        Assert.True(vm.TopFailed);

        // Automatic second try heals Top content
        for (var i = 0; i < 40 && vm.TopFailed; i++) await Task.Delay(15);
        Assert.False(vm.TopFailed);
        Assert.Single(vm.TopContent);
        Assert.Equal("Recovered", vm.TopContent[0].Title);
    }

    [Fact]
    public async Task Switching_channels_immediately_clears_prior_channel_and_video_data()
    {
        var gate = new TaskCompletionSource<StudioChannelAnalyticsData>();
        var fake = new FakeAnalyticsApi
        {
            ChannelAsync = (ch, _, _) => ch == "c2"
                ? gate.Task
                : Task.FromResult(new StudioChannelAnalyticsData
                {
                    Daily = new[] { new DailyMetric { Day = new DateTime(2026, 11, 21, 0, 0, 0, DateTimeKind.Utc), Views = 999 } },
                }),
            Top = (ch, _, _, _) => new TopContentPage(new[] { new TopContentItem { VideoId = ch + "-v1", Title = "Vid", Views = 999 } }, null),
            Video = (_, vid, _) => new StudioVideoAnalyticsData { VideoId = vid, Title = "Vid", Views = 999 },
        };

        var shell = CreateShell();
        var vm = new AnalyticsViewModel(shell, new StudioApiClient(_transport), () => _now, fake, TimeZoneInfo.Utc) { AutoRetryDelay = TimeSpan.Zero };
        await shell.InitializeAsync();
        await vm.LoadAsync();
        await vm.OpenVideoAsync("c1-v1", "Vid");
        Assert.Equal(999, vm.PeriodTotals.Views);
        Assert.True(vm.IsViewingVideo);

        // Switch to c2 whose request is still in flight — all c1 data and video selection MUST clear immediately
        shell.SelectChannel(shell.Channels.Single(c => c.Id == "c2"));
        Assert.Null(vm.Overview);
        Assert.Null(vm.Data);
        Assert.Empty(vm.TopContent);
        Assert.False(vm.IsViewingVideo);
        Assert.Null(vm.VideoAnalytics);
        Assert.Equal("c2", vm.ActiveChannel!.Id);

        gate.SetResult(new StudioChannelAnalyticsData
        {
            Daily = new[] { new DailyMetric { Day = new DateTime(2026, 11, 21, 0, 0, 0, DateTimeKind.Utc), Views = 12 } },
        });
        await vm.LoadAsync();
        Assert.Equal(12, vm.PeriodTotals.Views);
    }

    [Fact]
    public async Task InsightsViewModel_pages_all_channel_videos_past_50_and_clears_on_channel_switch()
    {
        var page1 = Enumerable.Range(1, 50).Select(i => new { id = "v" + i, title = "Video " + i, channelId = "c1", isPublic = true, uploadStatus = "ready" }).ToArray();
        var page2 = Enumerable.Range(51, 25).Select(i => new { id = "v" + i, title = "Video " + i, channelId = "c1", isPublic = true, uploadStatus = "ready" }).ToArray();
        _transport.Responses["get_VideosList"] = r =>
        {
            var cursor = r.Query.TryGetValue("cursor", out var c) ? c : null;
            return cursor == null
                ? FakeTransport.Json(new { data = page1, cursor = "50" })
                : FakeTransport.Json(new { data = page2, cursor = (string?)null });
        };
        _transport.Responses["get_AnalyticsChannelGet"] = _ => FakeTransport.Json(new { recentMetrics = Array.Empty<object>(), topPerformingVideos = Array.Empty<object>() });

        var api = new StudioApiClient(_transport);
        var shell = new StudioShellViewModel(_accounts, api);
        var c2Gate = new TaskCompletionSource<AnalyticsSummary>();
        var insights = new FakeInsightsApi { SummaryForC2 = c2Gate.Task };
        var vm = new InsightsViewModel(shell, api, insights, () => _now);
        await shell.InitializeAsync();
        await vm.LoadAsync();

        Assert.Equal(75, vm.Videos.Count);
        Assert.NotNull(vm.Summary);
        var csv = vm.ExportDaily(new[] { "Date", "Views", "Watch", "Likes", "Comments", "Subs" });
        Assert.NotEmpty(csv.Bytes);

        // Switching channels clears prior channel state immediately even while c2 is still loading
        shell.SelectChannel(shell.Channels.Single(c => c.Id == "c2"));
        Assert.Null(vm.Summary);
        Assert.Empty(vm.Videos);
        Assert.Null(vm.VideoId);
        c2Gate.SetResult(new AnalyticsSummary { TotalViews = 5, TotalVideos = 1 });
    }

    [Fact]
    public async Task Superseding_load_more_resets_IsLoadingMoreTop_on_sort_and_range_change()
    {
        var loadMoreGate1 = new TaskCompletionSource<TopContentPage>();
        var loadMoreGate2 = new TaskCompletionSource<TopContentPage>();
        var fake = new FakeAnalyticsApi
        {
            Channel = (_, _) => new StudioChannelAnalyticsData
            {
                Daily = new[] { new DailyMetric { Day = new DateTime(2026, 11, 21, 0, 0, 0, DateTimeKind.Utc), Views = 100 } },
            },
            TopAsync = (_, _, sort, cursor, _) =>
            {
                if (cursor == "p2-views") return loadMoreGate1.Task;
                if (cursor == "p2-watch") return loadMoreGate2.Task;
                return Task.FromResult(new TopContentPage(
                    new[] { new TopContentItem { VideoId = sort.ToString(), Title = sort.ToString(), Views = 100 } },
                    sort == TopContentSort.Views ? "p2-views" : "p2-watch"));
            },
        };

        var shell = CreateShell();
        await shell.InitializeAsync();
        var vm = new AnalyticsViewModel(shell, new StudioApiClient(_transport), () => _now, fake, TimeZoneInfo.Utc) { AutoRetryDelay = TimeSpan.Zero };
        await vm.LoadAsync();
        Assert.Equal("p2-views", vm.TopCursor);

        // Start LoadMoreTopAsync and keep it in flight, then supersede via ChangeTopSortAsync
        var staleMore1 = vm.LoadMoreTopAsync();
        Assert.True(vm.IsLoadingMoreTop);
        await vm.ChangeTopSortAsync(TopContentSort.WatchTime);
        Assert.False(vm.IsLoadingMoreTop);
        Assert.Equal("p2-watch", vm.TopCursor);

        // Stale LoadMoreTopAsync completing must not corrupt state or leave IsLoadingMoreTop true
        loadMoreGate1.SetResult(new TopContentPage(new[] { new TopContentItem { VideoId = "stale", Title = "Stale", Views = 1 } }, null));
        await staleMore1;
        Assert.False(vm.IsLoadingMoreTop);
        Assert.Single(vm.TopContent);
        Assert.Equal("WatchTime", vm.TopContent[0].VideoId);

        // Start another LoadMoreTopAsync and supersede via full LoadAsync (e.g. range change)
        var staleMore2 = vm.LoadMoreTopAsync();
        Assert.True(vm.IsLoadingMoreTop);
        await vm.LoadAsync();
        Assert.False(vm.IsLoadingMoreTop);

        loadMoreGate2.SetResult(new TopContentPage(new[] { new TopContentItem { VideoId = "stale2", Title = "Stale2", Views = 1 } }, null));
        await staleMore2;
        Assert.False(vm.IsLoadingMoreTop);
        Assert.Single(vm.TopContent);
        Assert.Equal("WatchTime", vm.TopContent[0].VideoId);
    }

    [Fact]
    public void Analytics_en_and_ar_labels_match_web_studio()
    {
        var en = new Localizer("en");
        var ar = new Localizer("ar");
        Assert.Equal("Analytics", en["studio.tab.analytics"]);
        Assert.Equal("التحليلات", ar["studio.tab.analytics"]);
        Assert.Equal("All time", en["studio.analytics.allTime"]);
        Assert.Equal("كل الوقت", ar["studio.analytics.allTime"]);
        Assert.Equal("Show as table", en["studio.analytics.table"]);
        Assert.Equal("عرض كجدول", ar["studio.analytics.table"]);
        Assert.Equal("Traffic sources", en["studio.analytics.traffic.title"]);
        Assert.Equal("مصادر الزيارات", ar["studio.analytics.traffic.title"]);
        Assert.Equal("Where viewers watch", en["studio.analytics.origin.title"]);
        Assert.Equal("أين يشاهد المشاهدون", ar["studio.analytics.origin.title"]);
        Assert.Equal("Egypt", en.CountryName("EG"));
        Assert.Equal("مصر", ar.CountryName("EG"));
        Assert.Equal("ZZ", ar.CountryName("ZZ"));
    }

    private sealed class FakeAnalyticsApi : IStudioAnalyticsApi
    {
        public Func<string, AnalyticsDateWindow, StudioChannelAnalyticsData>? Channel { get; set; }
        public Func<string, AnalyticsDateWindow, CancellationToken, Task<StudioChannelAnalyticsData>>? ChannelAsync { get; set; }
        public Func<string, AnalyticsDateWindow, TopContentSort, string?, TopContentPage>? Top { get; set; }
        public Func<string, AnalyticsDateWindow, TopContentSort, string?, CancellationToken, Task<TopContentPage>>? TopAsync { get; set; }
        public Func<string, string, AnalyticsDateWindow, StudioVideoAnalyticsData>? Video { get; set; }
        public Func<string, string, AnalyticsDateWindow, RetentionCurve>? Retention { get; set; }

        public Task<StudioChannelAnalyticsData> GetChannelAnalyticsAsync(string channelId, AnalyticsDateWindow window, CancellationToken cancellationToken = default) =>
            ChannelAsync != null ? ChannelAsync(channelId, window, cancellationToken)
            : Task.FromResult(Channel?.Invoke(channelId, window) ?? new StudioChannelAnalyticsData());

        public Task<TopContentPage> GetTopContentAsync(string channelId, AnalyticsDateWindow window, TopContentSort sort = TopContentSort.Views, string? cursor = null, int limit = 20, CancellationToken cancellationToken = default) =>
            TopAsync != null ? TopAsync(channelId, window, sort, cursor, cancellationToken)
            : Task.FromResult(Top?.Invoke(channelId, window, sort, cursor) ?? new TopContentPage(Array.Empty<TopContentItem>(), null));

        public Task<StudioVideoAnalyticsData> GetVideoAnalyticsAsync(string channelId, string videoId, AnalyticsDateWindow window, CancellationToken cancellationToken = default) =>
            Task.FromResult(Video?.Invoke(channelId, videoId, window) ?? new StudioVideoAnalyticsData { VideoId = videoId });

        public Task<RetentionCurve> GetVideoRetentionAsync(string channelId, string videoId, AnalyticsDateWindow window, CancellationToken cancellationToken = default) =>
            Task.FromResult(Retention?.Invoke(channelId, videoId, window) ?? new RetentionCurve(0, null));

        public Task<SharedVideoAnalytics> GetSharedVideoAnalyticsAsync(string channelId, string collaborationId, AnalyticsDateWindow window, CancellationToken cancellationToken = default) =>
            Task.FromResult(new SharedVideoAnalytics(new StudioVideoAnalyticsData(), null, null));
    }

    private sealed class FakeInsightsApi : IInsightsApi
    {
        public Task<AnalyticsSummary>? SummaryForC2 { get; set; }

        public Task<AnalyticsSummary> SummaryAsync(string? channelId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default) =>
            channelId == "c2" && SummaryForC2 != null
                ? SummaryForC2
                : Task.FromResult(new AnalyticsSummary { TotalViews = 100, TotalVideos = 75 });

        public Task<IReadOnlyList<DailyMetric>> DailyAsync(string? channelId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<DailyMetric>>(new[] { new DailyMetric { Day = from.UtcDateTime.Date, Views = 100 } });

        public Task<VideoStats> VideoAsync(string videoId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default) =>
            Task.FromResult(new VideoStats { VideoId = videoId, Title = videoId, Views = 10 });

        public Task<RetentionCurve> RetentionAsync(string videoId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default) =>
            Task.FromResult(new RetentionCurve(0, null));
    }
}
