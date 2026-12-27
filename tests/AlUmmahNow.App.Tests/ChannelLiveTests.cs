using System.Net;
using AlUmmahNow.App.Demo;
using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Live;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.Services;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Temporary;
using Xunit;

namespace AlUmmahNow.App.Tests;

public sealed class ChannelLiveTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "aun-channel-live-" + Guid.NewGuid().ToString("N"));
    private readonly CancellationTokenSource _page = new();
    private readonly DateTimeOffset _now = new(2026, 12, 27, 18, 0, 0, TimeSpan.Zero);

    public ChannelLiveTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        _page.Cancel();
        Directory.Delete(_folder, true);
    }

    private sealed class Server : HttpMessageHandler
    {
        public Dictionary<string, string> Answers { get; } = new();
        public List<(string Path, string? Token)> Asked { get; } = new();
        public HashSet<string> Down { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.PathAndQuery.TrimEnd('?');
            Asked.Add((path, request.Headers.Authorization?.Parameter));
            var key = Answers.Keys.OrderByDescending(k => k.Length).FirstOrDefault(k => path.StartsWith(k, StringComparison.Ordinal));
            if (Down.Any(d => path.Contains(d, StringComparison.Ordinal))) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            return Task.FromResult(key == null ? new HttpResponseMessage(HttpStatusCode.NotFound) : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Answers[key]) });
        }
    }

    // As api-videos answers
    private static string Row(string id, string status, string more = "") =>
        $$"""{"id":"{{id}}","userId":"u1","channelId":"c1","title":"Title {{id}}","description":null,"status":"{{status}}","kind":"live","eventType":null,"isPublic":true,"thumbnailUrl":"https://images.test/{{id}}.jpg","channelName":"Channel","currentViewers":0{{more}}}""";

    private static string List(string? cursor, params string[] rows) =>
        $$$"""{"success":true,"result":{"cursor":{{{(cursor == null ? "null" : $"\"{cursor}\"")}}},"limit":50,"data":[{{{string.Join(",", rows)}}}]}}""";

    private static string Streams(LiveStatus status) => "/api/live-streams?channelId=c1&status=" + status.ToString().ToLowerInvariant();

    private const string Tabs = """
        {"success":true,"data":{"defaultTab":"DEFAULT","tabs":[{"id":"home","visible":true,"position":0},{"id":"videos","visible":true,"position":1},{"id":"shorts","visible":true,"position":2},{"id":"live","visible":true,"position":3}],"counts":{"videos":1,"shorts":0,"live":0}}}
        """;

    private Server Channel(string defaultTab = "videos") => new()
    {
        Answers =
        {
            ["/api/channels/c1"] = """{"success":true,"data":{"id":"c1","name":"Channel"}}""",
            ["/api/channels/c1/tabs"] = Tabs.Replace("DEFAULT", defaultTab),
            ["/api/channels/c1/videos"] = """{"data":[{"id":"v1","title":"Video"}],"cursor":null}""",
            [Streams(LiveStatus.Live)] = List(null),
            [Streams(LiveStatus.Scheduled)] = List(null),
            [Streams(LiveStatus.Ended)] = List(null),
        },
    };

    private (ViewerBrowsePageViewModel Page, Navigator Navigator, Localizer Localizer) Open(Server server, string? section = null, IAuthSession? auth = null)
    {
        var api = new Uri("https://api.test");
        var http = new HttpClient(server);
        var localizer = new Localizer("en");
        var navigator = new Navigator();
        var client = new HttpViewerSearchClient(new HttpCatalogClient(http, api), api, http, auth);
        var search = new ViewerSearchViewModel(client, new AppSettings(), new SettingsStore(Path.Combine(_folder, "settings.json")), navigator, localizer, new Uri("https://site.test/"), new NoBrowser());
        var live = new HttpLiveClient(http, api, auth == null ? _ => Task.FromResult<string?>(null) : HttpLiveClient.TokenOf(auth));
        return (new ViewerBrowsePageViewModel(new Route.Channel("c1", section), navigator, search,
            new ViewerNavigationViewModel(navigator, search, new DemoViewerEventsClient(false)), localizer, _page.Token, live), navigator, localizer);
    }

    private sealed class NoBrowser : IBrowserLauncher
    {
        public void Open(Uri uri) { }
    }

    private ChannelLiveViewModel Model(FakeLive live, Func<TimeSpan, CancellationToken, Task>? delay = null) =>
        new("c1", live, new Localizer("en"), _page.Token, () => _now, delay);

    private static LiveStream Stream(string id, LiveStatus status, DateTimeOffset? at = null, bool hasRecording = false) =>
        new() { Id = id, Title = id, Status = status, ScheduledStart = at, EndedAt = at, HasRecording = hasRecording };

    private static LiveStreamsPage Page(params LiveStream[] streams) => new(streams);

    [Fact]
    public async Task A_channel_that_is_live_says_so_on_every_tab_and_opens_the_stream_in_the_app()
    {
        var server = Channel();
        server.Answers[Streams(LiveStatus.Live)] = List(null, Row("on", "live", ""","actualStartTime":"2026-12-27T17:00:00.000Z" """));
        server.Answers[Streams(LiveStatus.Ended)] = List(null, Row("kept", "ended", ""","vodUrl":"https://video.test/kept.m3u8" """), Row("lost", "ended", ""","vodUrl":null"""));
        var (page, navigator, localizer) = Open(server);
        await page.LoadAsync();

        var card = Assert.Single(page.LiveNow);
        Assert.Equal("on", card.Id);
        Assert.Equal("", card.Stats);
        Assert.Contains(localizer["video.live"], card.Label);
        Assert.Equal(new[] { "home", "videos", "live" }, page.Tabs.Select(t => t.Id));
        Assert.Equal("v1", Assert.Single(page.Rows).Item!.Id);
        page.OpenLive(card);
        Assert.Equal("on", Assert.IsType<Route.Live>(navigator.Current).StreamId);
    }

    [Fact]
    public async Task The_live_tab_has_what_is_on_then_coming_then_past_and_none_that_cannot_be_watched()
    {
        var server = Channel();
        server.Answers[Streams(LiveStatus.Live)] = List(null, Row("on", "live"));
        server.Answers[Streams(LiveStatus.Scheduled)] = List(null, Row("later", "scheduled", ""","scheduledStartTime":"2999-02-01T10:00:00Z" """),
            Row("never", "scheduled", ""","scheduledStartTime":"2020-01-01T10:00:00Z" """), Row("sooner", "scheduled", ""","scheduledStartTime":"2999-01-01T10:00:00Z" """));
        server.Answers[Streams(LiveStatus.Ended)] = List(null, Row("old", "ended", ""","vodUrl":"https://video.test/o.m3u8","actualEndTime":"2026-01-01T10:00:00Z" """),
            Row("none", "ended"), Row("new", "ended", ""","vodUrl":"https://video.test/n.m3u8","actualEndTime":"2026-02-01T10:00:00Z" """));
        var (page, _, _) = Open(server, "live");
        await page.LoadAsync();

        Assert.Equal("live", page.Section);
        Assert.Equal(new[] { "live.onAir", "live.coming", "live.past" }, page.LiveGroups.Select(g => g.TitleKey));
        Assert.Equal(new[] { "on", "sooner", "later", "new", "old" }, page.LiveGroups.SelectMany(g => g.Cards).Select(c => c.Id));
        Assert.Empty(page.LiveNow);
        Assert.DoesNotContain(server.Asked, a => a.Path.Contains("/channels/c1/live"));
    }

    [Theory]
    [InlineData("videos")]
    [InlineData("live")]
    public async Task Without_live_there_is_no_tab_and_the_page_opens_on_another(string defaultTab)
    {
        var server = Channel(defaultTab);
        // Live is switched off for this site
        foreach (var status in new[] { LiveStatus.Live, LiveStatus.Scheduled, LiveStatus.Ended }) server.Answers.Remove(Streams(status));
        server.Answers["/api/channels/c1/sections/populated"] = """{"success":true,"data":{"sections":[]}}""";
        var (page, _, _) = Open(server);
        await page.LoadAsync();
        Assert.Equal(new[] { "home", "videos" }, page.Tabs.Select(t => t.Id));
        Assert.NotEqual("live", page.Section);
        Assert.False(page.Live!.HasFailed);
        Assert.Empty(page.LiveNow);
    }

    [Fact]
    public async Task A_failed_live_read_leaves_the_videos_and_can_be_tried_again()
    {
        var server = Channel();
        server.Down.Add("live-streams");
        var (page, _, _) = Open(server);
        await page.LoadAsync();
        Assert.False(page.Failed);
        Assert.Single(page.Rows);
        Assert.True(page.Live!.HasFailed);

        server.Down.Clear();
        server.Answers[Streams(LiveStatus.Live)] = List(null, Row("on", "live"));
        var changed = 0;
        page.LiveChanged += () => changed++;
        await page.Live.LoadAsync();
        Assert.False(page.Live.HasFailed);
        Assert.Single(page.LiveNow);
        Assert.Equal(1, changed);
    }

    private const string Home = """
        {"success":true,"data":{"sections":[
          {"id":"s1","type":"live_streams","title":null,"liveFilter":"live_and_upcoming","isEmpty":false,"populatedContent":{"streams":[{"id":"on","title":"On","status":"live","currentViewers":4,"thumbnailUrl":"https://images.test/on.jpg"},{"id":"soon","title":"Soon","status":"scheduled","scheduledStartTime":"2999-01-01T10:00:00Z"}]}},
          {"id":"s2","type":"live_streams","title":null,"liveFilter":"past","isEmpty":false,"populatedContent":{"streams":[{"id":"was","title":"Was","status":"ended","actualEndTime":"2026-01-01T10:00:00Z"}]}},
          {"id":"s3","type":"community_posts","title":null,"isEmpty":false,"populatedContent":{"posts":[{"id":"p1","content":"Words","image":{"url":"https://images.test/p.jpg"},"createdAt":"2026-01-01T10:00:00Z"},{"id":"p2","content":"","poll":{"question":"Which day?"}},{"id":"p3","content":"","image":{"url":"https://images.test/q.jpg"}}]}},
          {"id":"s4","type":"shorts","sort":"popular","title":null,"isEmpty":false,"populatedContent":{"videos":[{"id":"v2","title":"Short","isShort":true}]}},
          {"id":"s5","type":"channel_spotlight","title":null,"isEmpty":false,"populatedContent":{"spotlight":{"returning":{"id":"back","title":"Back"},"trailer":{"id":"trail","title":"Trailer"}}}}]}}
        """;

    [Fact]
    public async Task The_channels_own_sections_are_live_cards_and_posts_that_open_and_a_stream_is_not_shown_twice()
    {
        var server = Channel("home");
        server.Answers["/api/channels/c1/sections/populated"] = Home;
        server.Answers[Streams(LiveStatus.Live)] = List(null, Row("on", "live"), Row("other", "live"));
        var (page, navigator, localizer) = Open(server);
        await page.LoadAsync();

        Assert.Equal("home", page.Section);
        Assert.Equal(new[] { "Live and upcoming", "Past live streams", "Community posts", "Popular Shorts", "Channel spotlight" }, page.Rows.Where(r => r.Open == null).Select(r => r.Label));
        Assert.Equal(new[] { "on", "soon", "was" }, page.Rows.Where(r => r.Live != null).Select(r => r.Live!.Id));
        Assert.True(page.Rows.First(r => r.Live != null).Live!.IsOnAir);
        Assert.Contains("4", page.Rows.First(r => r.Live != null).Live!.Stats);
        Assert.NotEqual("", page.Rows.Single(r => r.Live?.Id == "soon").Live!.Stats);
        Assert.Equal("trail", page.Rows.Last().Item!.Id);
        // What a section has is not at the top as well; what it does not have is
        Assert.Equal("other", Assert.Single(page.LiveNow).Id);

        page.Rows.Single(r => r.Live?.Id == "was").Open!();
        Assert.Equal("was", Assert.IsType<Route.Live>(navigator.Current).StreamId);
        var posts = page.Rows.Where(r => r.Item?.Type == "post").ToList();
        Assert.Equal("https://images.test/p.jpg", posts[0].Item!.ThumbnailUrl);
        Assert.Equal("Which day?", posts[1].Item!.Title.For("en"));
        foreach (var post in posts) post.Open!();
        var opened = Assert.IsType<Route.ChannelPost>(navigator.Current);
        Assert.Equal("https://images.test/q.jpg", opened.PictureUrl);
        Assert.Equal("Past live streams", localizer["live.past"]);
    }

    [Fact]
    public async Task A_section_whose_stream_ended_is_read_again()
    {
        var server = Channel("home");
        server.Answers["/api/channels/c1/sections/populated"] = Home;
        server.Answers[Streams(LiveStatus.Live)] = List(null, Row("on", "live"));
        var (page, _, _) = Open(server);
        await page.LoadAsync();
        Assert.Empty(page.LiveNow);

        server.Answers[Streams(LiveStatus.Live)] = List(null);
        server.Answers["/api/channels/c1/sections/populated"] = """{"success":true,"data":{"sections":[]}}""";
        await page.Live!.RefreshAsync();
        Assert.Empty(page.Rows);
        Assert.Empty(page.LiveNow);
    }

    [Fact]
    public async Task A_private_channel_is_asked_for_as_the_person_signed_in()
    {
        var server = Channel("home");
        server.Answers["/api/channels/c1/sections/populated"] = Home;
        var auth = new FakeAuth();
        await auth.SignInAsync();
        var (page, _, _) = Open(server, auth: auth);
        await page.LoadAsync();
        Assert.False(page.Failed);
        Assert.NotEmpty(server.Asked);
        Assert.All(server.Asked, a => Assert.False(string.IsNullOrEmpty(a.Token), a.Path));
    }

    [Fact]
    public async Task Only_what_is_on_air_is_asked_for_while_the_page_is_there_and_everything_when_that_changed()
    {
        var live = new FakeLive();
        var gates = new Queue<TaskCompletionSource>();
        var waits = new List<TimeSpan>();
        var model = Model(live, (wait, token) =>
        {
            waits.Add(wait);
            var gate = new TaskCompletionSource();
            gates.Enqueue(gate);
            token.Register(() => gate.TrySetCanceled());
            return gate.Task;
        });
        live.Channel[(LiveStatus.Live, "")] = Page(Stream("a", LiveStatus.Live));
        await model.LoadAsync();
        var changed = 0;
        model.Changed += () => changed++;
        var card = model.OnAir[0];
        var following = model.FollowAsync();

        // The same stream with more viewers: its card stays and says so
        live.ChannelReads.Clear();
        var more = Stream("a", LiveStatus.Live);
        more.Viewers = 12;
        live.Channel[(LiveStatus.Live, "")] = Page(more);
        var told = 0;
        card.StatsChanged += () => told++;
        gates.Dequeue().SetResult();
        Assert.Equal(new[] { "Live" }, live.ChannelReads);
        Assert.Same(card, model.OnAir[0]);
        Assert.Contains("12", card.Stats);
        Assert.Equal((1, 0), (told, changed));

        // Minimized: nothing is asked for
        model.IsHidden = true;
        gates.Dequeue().SetResult();
        Assert.Single(live.ChannelReads);
        model.IsHidden = false;

        // It ended, and has become a recording
        live.ChannelReads.Clear();
        live.Channel.Remove((LiveStatus.Live, ""));
        live.Channel[(LiveStatus.Ended, "")] = Page(Stream("a", LiveStatus.Ended, _now, hasRecording: true));
        gates.Dequeue().SetResult();
        Assert.Equal(new[] { "Live", "Live", "Scheduled", "Ended" }, live.ChannelReads);
        Assert.Empty(model.OnAir);
        Assert.Equal("a", Assert.Single(model.Past).Id);
        Assert.All(waits, w => Assert.Equal(TimeSpan.FromMinutes(1), w));

        _page.Cancel();
        await following;
    }

    [Fact]
    public async Task A_stream_past_its_time_by_six_hours_never_started()
    {
        var live = new FakeLive();
        live.Channel[(LiveStatus.Scheduled, "")] = Page(Stream("gone", LiveStatus.Scheduled, _now.AddHours(-6)), Stream("late", LiveStatus.Scheduled, _now.AddHours(-5)),
            Stream("open", LiveStatus.Scheduled), Stream("off", LiveStatus.Cancelled, _now.AddHours(1)));
        var model = Model(live);
        await model.LoadAsync();
        Assert.Equal(new[] { "late", "open" }, model.Coming.Select(c => c.Id));
    }

    [Fact]
    public async Task Recordings_are_looked_for_past_streams_without_one_and_more_are_added()
    {
        var live = new FakeLive();
        live.Channel[(LiveStatus.Ended, "")] = new LiveStreamsPage(new[] { Stream("none", LiveStatus.Ended, _now) }, "2");
        live.Channel[(LiveStatus.Ended, "2")] = new LiveStreamsPage(new[] { Stream("a", LiveStatus.Ended, _now, true) }, "3");
        live.Channel[(LiveStatus.Ended, "3")] = Page(Stream("a", LiveStatus.Ended, _now, true), Stream("b", LiveStatus.Ended, _now.AddDays(-1), true));
        var model = Model(live);
        await model.LoadAsync();
        Assert.Equal(new[] { "a" }, model.Past.Select(c => c.Id));
        Assert.True(model.HasMorePast);
        await model.LoadMorePastAsync();
        Assert.Equal(new[] { "a", "b" }, model.Past.Select(c => c.Id));
        Assert.False(model.HasMorePast);
    }

    [Fact]
    public async Task A_server_that_asks_for_time_gets_it_and_what_was_read_stays()
    {
        var live = new FakeLive();
        live.Channel[(LiveStatus.Live, "")] = Page(Stream("a", LiveStatus.Live));
        var waits = new List<TimeSpan>();
        var model = Model(live, (wait, _) =>
        {
            waits.Add(wait);
            return new TaskCompletionSource().Task;
        });
        await model.LoadAsync();
        live.ChannelRefuses[LiveStatus.Live] = new CatalogException("429", retryAfter: TimeSpan.FromMinutes(5));
        await model.RefreshAsync();
        Assert.Single(model.OnAir);
        Assert.False(model.HasFailed);
        _ = model.FollowAsync();
        Assert.Equal(TimeSpan.FromMinutes(5), Assert.Single(waits));
        // Coming back to the window does not break that promise
        live.ChannelReads.Clear();
        await model.ReturnAsync();
        Assert.Empty(live.ChannelReads);
    }
}
