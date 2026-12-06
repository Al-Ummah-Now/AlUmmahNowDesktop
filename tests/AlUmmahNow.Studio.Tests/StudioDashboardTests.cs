using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Analytics;
using AlUmmahNow.Studio.Dashboard;
using AlUmmahNow.Studio.Shell;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

/// <summary>Studio → Dashboard parity (docs/studio-parity.md §2): gating, API client, ViewModel, per-card errors and channel switching.</summary>
public sealed class StudioDashboardTests : IDisposable
{
    private readonly FakeHttpServer _server = new();
    private readonly StudioHttpClient _http;
    private readonly FakeAccounts _accounts = new();
    private readonly FakeTransport _transport = new();
    private readonly DateTimeOffset _now = new(2026, 11, 21, 14, 0, 0, TimeSpan.Zero);

    public StudioDashboardTests()
    {
        _http = new StudioHttpClient(new Uri(_server.BaseUri, "v1"), _ => Task.FromResult("tok"), "AlUmmahNowStudio/test", "en");
        _transport.Responses["get_ChannelAccessList"] = _ => FakeTransport.Json(new
        {
            data = new object[]
            {
                new { id = "c1", userId = "u1", name = "Noor Channel", handle = "noor", isMain = true, role = "owner", capabilities = Array.Empty<string>() },
                new { id = "c2", userId = "u2", name = "Moderator Channel", isMain = false, role = "moderator", capabilities = new[] { "comment.moderate" } },
                new { id = "c3", userId = "u3", name = "Viewer Only", isMain = false, role = "editor", capabilities = new[] { "analytics.view" } },
                new { id = "c4", userId = "u4", name = "Second Owner", isMain = false, role = "owner", capabilities = Array.Empty<string>() },
            },
        });
        _transport.Responses["GET " + FeaturesClient.Route] = _ => FakeTransport.Json(new
        {
            version = 1,
            features = new { upload = true, live = true },
        });
        _transport.Responses["get_AnalyticsChannelGet"] = _ => FakeTransport.Json(new { recentMetrics = Array.Empty<object>() });
        _accounts.Saved.Add(new StudioAccount("u1", "noor@example.org", "Noor", null, null, false));
        _accounts.ActiveId = "u1";
    }

    public void Dispose()
    {
        _http.Dispose();
        _server.Dispose();
    }

    private StudioShellViewModel CreateShell() =>
        new(_accounts, new StudioApiClient(_transport), new FeaturesClient(_transport));

    [Fact]
    public async Task Dashboard_is_gated_by_video_view_private_or_comment_moderate()
    {
        var api = new StudioApiClient(_transport);
        var shell = new StudioShellViewModel(_accounts, api, new FeaturesClient(_transport));
        var analytics = new AnalyticsViewModel(shell, api);
        var pages = new StudioPages(shell, analytics, StudioPages.Dashboard);
        await shell.InitializeAsync();

        // Owner has all capabilities → Dashboard visible and selected
        Assert.True(pages.IsVisible(StudioPages.Dashboard));
        Assert.Equal(StudioPages.Dashboard, pages.Current);

        // Moderator has comment.moderate → Dashboard still visible
        shell.SelectChannel(shell.Channels.Single(c => c.Id == "c2"));
        Assert.True(pages.IsVisible(StudioPages.Dashboard));
        Assert.Equal(StudioPages.Dashboard, pages.Current);

        // Role with neither video.view_private nor comment.moderate → Dashboard hidden, falls back to first allowed section
        shell.SelectChannel(shell.Channels.Single(c => c.Id == "c3"));
        Assert.False(pages.IsVisible(StudioPages.Dashboard));
        Assert.NotEqual(StudioPages.Dashboard, pages.Current);
        Assert.True(pages.IsVisible(pages.Current));
    }

    [Fact]
    public async Task DashboardClient_parses_all_web_dashboard_routes()
    {
        _server.Routes["GET /v1/api/channels/c1/content/summary"] = _ =>
            FakeHttpServer.Answer.Json(200, """{"success":true,"result":{"counts":{"published":5,"scheduled":2,"drafts":3,"processing":1,"in_review":1,"not_approved":0,"failed":2}}}""");
        _server.Routes["GET /v1/api/channels/c1/content"] = _ =>
            FakeHttpServer.Answer.Json(200, """{"success":true,"result":{"items":[{"id":"v1","title":"Latest","titleLocalized":{"ar":"الأحدث"},"studioStatus":"published","views":1200,"likesCount":50,"commentsCount":12,"dateCreated":"2026-11-20T10:00:00Z","scheduledPublishDate":"2026-11-25T12:00:00Z","isPublic":true}]}}""");
        _server.Routes["GET /v1/api/channels/c1/comments"] = _ =>
            FakeHttpServer.Answer.Json(200, """{"success":true,"total":5,"items":[{"id":"cm1","kind":"video","targetId":"v1","targetTitle":"Latest","text":"Held comment","author":{"displayName":"Ali"},"createdAt":"2026-11-21T12:00:00Z"}]}""");
        _server.Routes["GET /v1/api/channels/c1/comments/summary"] = _ =>
            FakeHttpServer.Answer.Json(200, """{"success":true,"inbox":10,"held":3,"removed":1,"indexing":false,"recent":[{"id":"cm2","kind":"video","targetId":"v1","targetTitle":"Latest","text":"Nice video","author":{"displayName":"Sara"},"createdAt":"2026-11-21T13:30:00Z"}]}""");
        _server.Routes["GET /v1/api/analytics/channels/c1"] = _ =>
            FakeHttpServer.Answer.Json(200, """{"totalViews":10000,"totalSubscribers":250,"recentMetrics":[{"date":"2026-11-20","views":120},{"date":"2026-11-21","views":80}]}""");
        _server.Routes["GET /v1/api/analytics/videos/v1"] = _ =>
            FakeHttpServer.Answer.Json(200, """{"watchTime":7200}""");

        var client = new StudioDashboardClient(_http);

        var counts = await client.GetContentCountsAsync("c1");
        Assert.Equal(5, counts.Published);
        Assert.Equal(2, counts.Failed);
        Assert.Equal(1, counts.Processing);
        Assert.Equal(14, counts.Total);
        Assert.Equal(3, counts.AttentionCount);

        var videos = await client.ListContentAsync("c1", "published", 4, "newest");
        Assert.Single(videos);
        Assert.Equal("الأحدث", videos[0].TitleFor("ar"));
        Assert.Equal(1200, videos[0].Views);

        var held = await client.ListHeldCommentsAsync("c1", 3);
        Assert.Equal(5, held.Total);
        Assert.Single(held.Items);
        Assert.Equal("Ali", held.Items[0].AuthorFor("en"));

        var summary = await client.GetCommentSummaryAsync("c1");
        Assert.Equal(3, summary.Held);
        Assert.Single(summary.Recent);

        var overview = await client.GetChannelOverviewAsync("c1", "2026-10-25", "2026-11-21", "UTC");
        Assert.Equal(10000, overview.TotalViews);
        Assert.Equal(250, overview.TotalSubscribers);
        Assert.Equal(200, overview.RangeViews);

        var watchTime = await client.GetVideoWatchTimeAsync("c1", "v1", "2026-10-25", "2026-11-21", "UTC");
        Assert.Equal(7200, watchTime);
    }

    [Fact]
    public async Task ViewModel_loads_all_cards_merges_recent_sorts_scheduled_and_computes_change_percent()
    {
        var fake = new FakeDashboardApi
        {
            Counts = _ => new DashboardContentCounts { Published = 3, Drafts = 4, Scheduled = 4, Failed = 2, Processing = 1 },
            Content = (_, status) => status switch
            {
                "processing" => new[] { new DashboardVideo { Id = "p1", Title = "Proc", StudioStatus = "processing", DateCreated = _now.AddHours(-1) } },
                "failed" => new[] { new DashboardVideo { Id = "f1", Title = "Fail", StudioStatus = "failed", DateCreated = _now.AddHours(-2) } },
                "published" => new[]
                {
                    new DashboardVideo { Id = "pub1", Title = "Newest Pub", StudioStatus = "published", Views = 500, LikesCount = 20, CommentsCount = 4, DateCreated = _now.AddHours(-3) },
                    new DashboardVideo { Id = "pub2", Title = "Older Pub", StudioStatus = "published", Views = 100, DateCreated = _now.AddDays(-2) },
                    new DashboardVideo { Id = "pub3", Title = "Oldest Pub", StudioStatus = "published", Views = 50, DateCreated = _now.AddDays(-5) },
                },
                "drafts" => new[]
                {
                    new DashboardVideo { Id = "d1", Title = "Draft 1", StudioStatus = "drafts" },
                    new DashboardVideo { Id = "d2", Title = "Draft 2", StudioStatus = "drafts" },
                    new DashboardVideo { Id = "d3", Title = "Draft 3", StudioStatus = "drafts" },
                },
                "scheduled" => new[]
                {
                    new DashboardVideo { Id = "s3", Title = "Later", StudioStatus = "scheduled", ScheduledPublishDate = _now.AddDays(5) },
                    new DashboardVideo { Id = "s1", Title = "Soonest", StudioStatus = "scheduled", ScheduledPublishDate = _now.AddDays(1) },
                    new DashboardVideo { Id = "s4", Title = "Latest", StudioStatus = "scheduled", ScheduledPublishDate = _now.AddDays(10) },
                    new DashboardVideo { Id = "s2", Title = "Second", StudioStatus = "scheduled", ScheduledPublishDate = _now.AddDays(2) },
                },
                _ => Array.Empty<DashboardVideo>(),
            },
            Held = _ => new DashboardHeldComments(new[] { new DashboardComment { Id = "h1", Text = "Wait", AuthorName = "User", TargetTitle = "Newest Pub" } }, 7),
            Summary = _ => new DashboardCommentSummary { Held = 7, Recent = new[] { new DashboardComment { Id = "r1", Text = "Great", AuthorName = "Viewer", TargetTitle = "Newest Pub", CreatedAt = _now.AddMinutes(-10) } } },
            Overview = (_, _, dateTo) => dateTo == "2026-11-21"
                ? new DashboardChannelOverview { TotalViews = 20000, TotalSubscribers = 500, RangeViews = 1200 }
                : new DashboardChannelOverview { TotalViews = 20000, TotalSubscribers = 500, RangeViews = 1000 },
            WatchTime = (_, _) => 9000,
        };

        var shell = CreateShell();
        var vm = new DashboardViewModel(shell, fake, () => _now, TimeZoneInfo.Utc);
        await shell.InitializeAsync();
        await vm.LoadAsync();

        Assert.False(vm.IsLoading);
        Assert.True(vm.HasLoaded);
        Assert.False(vm.IsWelcomeState);
        Assert.Equal(new[] { "p1", "f1", "pub1", "pub2" }, vm.Recent!.Select(v => v.Id));
        Assert.Equal("pub1", vm.Latest!.Id);
        Assert.Equal(9000, vm.LatestWatchTimeSeconds);
        Assert.Equal(3, vm.Drafts!.Count);
        Assert.Equal(new[] { "s1", "s2", "s3" }, vm.Scheduled!.Select(v => v.Id));
        Assert.Equal(7, vm.Held!.Total);
        Assert.Equal(20, vm.ViewsChangePercent);
        Assert.Equal(new[] { DashboardQuickLinkKind.Upload, DashboardQuickLinkKind.GoLive, DashboardQuickLinkKind.NewPost, DashboardQuickLinkKind.Customise }, vm.QuickLinks.Select(l => l.Kind));
    }

    [Fact]
    public async Task Welcome_state_only_shows_when_channel_is_empty_and_uploads_enabled()
    {
        var fake = new FakeDashboardApi
        {
            Counts = _ => new DashboardContentCounts(),
        };
        var shell = CreateShell();
        var vm = new DashboardViewModel(shell, fake, () => _now, TimeZoneInfo.Utc);
        await shell.InitializeAsync();
        await vm.LoadAsync();
        Assert.True(vm.IsWelcomeState);

        // Turn upload off → welcome state disappears
        _transport.Responses["GET " + FeaturesClient.Route] = _ => FakeTransport.Json(new { version = 1, features = new { upload = false, live = false } });
        await shell.RefreshFeaturesAsync(force: true);
        Assert.False(vm.IsWelcomeState);
        Assert.DoesNotContain(vm.QuickLinks, l => l.Kind == DashboardQuickLinkKind.Upload);
        Assert.DoesNotContain(vm.QuickLinks, l => l.Kind == DashboardQuickLinkKind.GoLive);
    }

    [Fact]
    public async Task Per_card_failure_only_fails_that_card_and_retry_recovers_it()
    {
        var failCounts = true;
        var failSummary = true;
        var fake = new FakeDashboardApi
        {
            Counts = _ => failCounts ? throw StudioApiException.FromServer("boom", 500, null) : new DashboardContentCounts { Published = 1, Failed = 1 },
            Summary = _ => failSummary ? throw StudioApiException.FromServer("boom", 500, null) : new DashboardCommentSummary { Held = 2 },
        };
        var shell = CreateShell();
        var vm = new DashboardViewModel(shell, fake, () => _now, TimeZoneInfo.Utc);
        await shell.InitializeAsync();
        await vm.LoadAsync();

        Assert.True(vm.TasksFailed);
        Assert.True(vm.RecentCommentsFailed);
        Assert.False(vm.DraftsFailed);
        Assert.False(vm.TotalsFailed);
        Assert.False(vm.HeldFailed);

        failCounts = false;
        await vm.RetryTasksAsync();
        Assert.False(vm.TasksFailed);
        Assert.Equal(1, vm.Counts!.Failed);

        failSummary = false;
        await vm.RetryRecentCommentsAsync();
        Assert.False(vm.RecentCommentsFailed);
        Assert.Equal(2, vm.CommentSummary!.Held);
    }

    [Fact]
    public void Invite_welcome_banner_can_be_dismissed_and_persists()
    {
        var dismissed = false;
        var shell = CreateShell();
        var vm = new DashboardViewModel(shell, new FakeDashboardApi(), () => _now, TimeZoneInfo.Utc, showInviteWelcome: true, onDismissInviteWelcome: () => dismissed = true);
        Assert.True(vm.ShowInviteWelcome);
        vm.DismissInviteWelcome();
        Assert.False(vm.ShowInviteWelcome);
        Assert.True(dismissed);
    }

    [Fact]
    public async Task Switching_channels_immediately_clears_previous_channel_data()
    {
        var gate = new TaskCompletionSource<DashboardContentCounts>();
        var fake = new FakeDashboardApi
        {
            CountsAsync = (ch, _) => ch == "c4" ? gate.Task : Task.FromResult(new DashboardContentCounts { Published = 9 }),
        };
        var shell = CreateShell();
        var vm = new DashboardViewModel(shell, fake, () => _now, TimeZoneInfo.Utc);
        await shell.InitializeAsync();
        await vm.LoadAsync();
        Assert.Equal(9, vm.Counts!.Published);

        // Switch to channel c4 whose counts request is still in flight
        shell.SelectChannel(shell.Channels.Single(c => c.Id == "c4"));
        Assert.Null(vm.Counts);
        Assert.Null(vm.Overview);
        Assert.Null(vm.Recent);
        Assert.Null(vm.CommentSummary);
        Assert.Equal("c4", vm.ActiveChannel!.Id);

        gate.SetResult(new DashboardContentCounts { Published = 2 });
        await vm.LoadAsync();
        Assert.Equal(2, vm.Counts!.Published);
    }

    [Fact]
    public void Dashboard_localizer_helpers_match_web_en_and_ar_labels()
    {
        var en = new Localizer("en");
        var ar = new Localizer("ar");
        Assert.Equal("Dashboard", en["studio.tab.dashboard"]);
        Assert.Equal("لوحة التحكم", ar["studio.tab.dashboard"]);
        Assert.Equal("\u2068+12%\u2069", en.SignedPercent(0.12));
        Assert.Equal("\u2068+١٢٪\u2069", ar.SignedPercent(0.12));
        Assert.Equal("\u2068-5%\u2069", en.SignedPercent(-0.05));
        Assert.Equal("\u2068-٥٪\u2069", ar.SignedPercent(-0.05));
        Assert.Equal("15\u00A0hr", en.WatchTime(54000));
        Assert.Equal("١٥\u00A0س", ar.WatchTime(54000));
        Assert.Equal("30\u00A0min", en.WatchTime(1800));
        Assert.Equal("٣٠\u00A0د", ar.WatchTime(1800));
        Assert.Equal("1.2K\u00A0likes", en.CountNoun(1234, "likes"));
        Assert.Equal("١٫٢\u00A0ألف\u00A0إعجاب", ar.CountNoun(1234, "likes"));
    }

    private sealed class FakeDashboardApi : IStudioDashboardApi
    {
        public Func<string, DashboardContentCounts>? Counts { get; set; }
        public Func<string, CancellationToken, Task<DashboardContentCounts>>? CountsAsync { get; set; }
        public Func<string, string, IReadOnlyList<DashboardVideo>>? Content { get; set; }
        public Func<string, DashboardHeldComments>? Held { get; set; }
        public Func<string, DashboardCommentSummary>? Summary { get; set; }
        public Func<string, string, string, DashboardChannelOverview>? Overview { get; set; }
        public Func<string, string, double>? WatchTime { get; set; }

        public Task<DashboardContentCounts> GetContentCountsAsync(string channelId, CancellationToken cancellationToken = default) =>
            CountsAsync != null ? CountsAsync(channelId, cancellationToken)
            : Task.FromResult(Counts?.Invoke(channelId) ?? new DashboardContentCounts { Published = 1 });

        public Task<IReadOnlyList<DashboardVideo>> ListContentAsync(string channelId, string status, int limit, string? sort = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(Content?.Invoke(channelId, status) ?? Array.Empty<DashboardVideo>());

        public Task<DashboardHeldComments> ListHeldCommentsAsync(string channelId, int limit, CancellationToken cancellationToken = default) =>
            Task.FromResult(Held?.Invoke(channelId) ?? new DashboardHeldComments(Array.Empty<DashboardComment>(), 0));

        public Task<DashboardCommentSummary> GetCommentSummaryAsync(string channelId, CancellationToken cancellationToken = default) =>
            Task.FromResult(Summary?.Invoke(channelId) ?? new DashboardCommentSummary());

        public Task<DashboardChannelOverview> GetChannelOverviewAsync(string channelId, string dateFrom, string dateTo, string timeZone, CancellationToken cancellationToken = default) =>
            Task.FromResult(Overview?.Invoke(channelId, dateFrom, dateTo) ?? new DashboardChannelOverview());

        public Task<double> GetVideoWatchTimeAsync(string channelId, string videoId, string dateFrom, string dateTo, string timeZone, CancellationToken cancellationToken = default) =>
            Task.FromResult(WatchTime?.Invoke(channelId, videoId) ?? 0);
    }
}
