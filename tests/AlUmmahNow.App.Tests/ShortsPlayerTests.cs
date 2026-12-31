using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Media;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.Services;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Temporary;
using Xunit;

namespace AlUmmahNow.App.Tests;

/// <summary>The tall player: how it opens, goes on and leaves (wiki AUN-FEED-RANKING, SH17 to SH27).</summary>
public class ShortsPlayerTests
{
    /// <summary>Shorts s1, s2… for everyone, two pages of a channel and two of a playlist.</summary>
    private sealed class Server : IViewerSearchClient, IViewerCollectionsClient, IViewerBrowseClient
    {
        public List<string> Asked { get; } = new();
        public Func<string?, ViewerSearchPage> Shorts = _ => new(Array.Empty<ViewerSearchItem>(), null);

        /// <summary>The answer that is waited for, when there is one.</summary>
        public Task<ViewerSearchPage>? Late;
        public Task<ViewerPlaylistPage>? LatePlaylist;

        public Task<ViewerSearchPage> ShortsAsync(string? after, CancellationToken cancellationToken)
        {
            Asked.Add("shorts:" + after);
            return Late ?? Task.FromResult(Shorts(after));
        }

        public Task<ViewerSearchPage> ChannelItemsAsync(string id, string section, string? cursor, CancellationToken cancellationToken)
        {
            Asked.Add($"{id}/{section}:{cursor}");
            return Task.FromResult(new ViewerSearchPage(Items("c4", "c5"), null));
        }

        public Task<ViewerPlaylistPage> PlaylistAsync(string id, string? offset, CancellationToken cancellationToken)
        {
            Asked.Add($"{id}:{offset}");
            return LatePlaylist ?? Task.FromResult(new ViewerPlaylistPage(new LocalizedText("List"), new ViewerSearchPage(Items("p4"), null)));
        }

        public Task<ViewerSearchPage> SearchAsync(ViewerSearchQuery query, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<ViewerSearchItem>> SuggestAsync(string text, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ViewerChannel> ChannelAsync(string id, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ViewerSearchPage> SubscriptionsAsync(string? cursor, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ViewerSearchPage> CollectionAsync(ViewerCollection collection, string? cursor, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task RecordProgressAsync(string account, string id, double seconds, double duration, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ViewerChannelAbout> ChannelAboutAsync(string id, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<ViewerChannelSection>> ChannelHomeAsync(string id, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class NoBrowser : IBrowserLauncher
    {
        public void Open(Uri uri) { }
    }

    private static ViewerSearchItem[] Items(params string[] ids) => ids.Select(id => new ViewerSearchItem("video", id, new LocalizedText(id), null, true)).ToArray();

    private readonly Server _server = new();
    private readonly Navigator _navigator = new();
    private readonly ViewerSearchViewModel _search;

    public ShortsPlayerTests() => _search = new ViewerSearchViewModel(_server, new AppSettings(),
        new SettingsStore(Path.Combine(Path.GetTempPath(), "aun-" + Guid.NewGuid().ToString("n"), "settings.json")), _navigator, new Localizer("en"),
        new Uri("https://site.test/"), new NoBrowser());

    private Route.PlaybackQueue Current => Assert.IsType<Route.PlaybackQueue>(_navigator.Current);

    private Route.PlaybackQueue Open(ViewerSearchItem[] items, int index = 0, bool shorts = true, string? playlist = null, string? cursor = null, string? channel = null)
    {
        _navigator.Push(new Route.PlaybackQueue(new LocalizedText("Shorts"), items, index, shorts, playlist, cursor, channel));
        return Current;
    }

    private async Task<string[]> GoOn(int times)
    {
        var seen = new List<string>();
        for (var i = 0; i < times && await _search.AdvanceAsync(Current); i++) seen.Add(Current.VideoId);
        return seen.ToArray();
    }

    // ---- The list (SH21 to SH23)

    [Fact]
    public async Task Two_before_the_end_the_next_page_is_read_and_the_player_stays_where_it_is()
    {
        _server.Shorts = after => new(Items("s6", "s7"), "s7");
        var queue = Open(Items("s1", "s2", "s3", "s4", "s5"), index: 1, cursor: "s5");
        await _search.PrepareAsync(queue);
        Assert.Empty(_server.Asked);
        _navigator.Replace(queue.At(2));
        var told = 0;
        queue.List.Changed += () => told++;
        await _search.PrepareAsync(Current);
        Assert.Equal(new[] { "shorts:s5" }, _server.Asked);
        Assert.Equal((7, "s3", 1), (Current.Items.Count, Current.VideoId, told));
        Assert.Equal("s7", Current.Cursor);
    }

    [Fact]
    public async Task One_short_goes_on_with_the_ones_after_it()
    {
        _server.Shorts = after => after == "s1" ? new(Items("s1", "s2"), null) : throw new InvalidOperationException(after);
        _search.Open(Items("s1")[0]);
        Assert.True(_search.CanAdvance(Current));
        // s1 again in the answer is not played twice
        Assert.Equal(new[] { "s2" }, await GoOn(3));
        Assert.Equal("s2", Current.VideoId);
        Assert.False(_search.CanAdvance(Current));
    }

    [Fact]
    public async Task A_channels_shorts_go_on_inside_the_channel_first()
    {
        _server.Shorts = after => new(Items("s9"), null);
        Open(Items("c1", "c2", "c3"), index: 2, cursor: "page2", channel: "ch");
        Assert.Equal(new[] { "c4", "c5", "s9" }, await GoOn(9));
        Assert.Equal(new[] { "ch/shorts:page2", "shorts:" }, _server.Asked);
    }

    [Fact]
    public async Task After_a_channels_last_short_everyones_follow_from_the_newest_without_those_already_shown()
    {
        _server.Shorts = after => after switch
        {
            null => new(Items("n1", "c2", "n2"), "n2"),
            "n2" => new(Items("c1", "c3"), "c3"),
            "c3" => new(Items("n3", "n1"), null),
            _ => throw new InvalidOperationException(after),
        };
        // The channel's list ends with what the page has
        Open(Items("c1", "c2", "c3"), index: 2, channel: "ch");
        Assert.Equal(new[] { "n1", "n2", "n3" }, await GoOn(9));
        Assert.Equal(new[] { "shorts:", "shorts:n2", "shorts:c3" }, _server.Asked);
        Assert.False(_search.CanAdvance(Current));
    }

    [Fact]
    public async Task Everyones_begin_at_the_newest_also_when_the_first_try_failed()
    {
        _server.Shorts = _ => throw new CatalogException("HTTP 503");
        Open(Items("c1"), channel: "ch");
        await Assert.ThrowsAsync<CatalogException>(() => _search.AdvanceAsync(Current));
        _server.Shorts = after => after == null ? new(Items("n1"), null) : throw new InvalidOperationException(after);
        Assert.Equal(new[] { "n1" }, await GoOn(9));
    }

    [Fact]
    public async Task A_short_in_a_playlist_is_tall_and_goes_on_inside_the_playlist_first()
    {
        var items = Items("p1", "p2", "p3");
        items[0] = items[0] with { IsShort = false };
        Open(items, shorts: false, playlist: "pl", cursor: "3");
        Assert.False(Current.IsTall);
        await GoOn(1);
        Assert.True(Current.IsTall);
        Assert.False(Current.Repeats);
        _server.Shorts = after => new(Items("s9"), null);
        Assert.Equal(new[] { "p3", "p4", "s9" }, await GoOn(9));
        Assert.Equal(new[] { "pl:3", "shorts:p4" }, _server.Asked);
    }

    [Fact]
    public async Task A_playlist_of_videos_ends_with_its_last_one()
    {
        Open(new[] { new ViewerSearchItem("video", "v1", new LocalizedText("v1"), null) }, shorts: false, playlist: "pl");
        Assert.False(_search.CanAdvance(Current));
        Assert.Empty(await GoOn(1));
        Assert.Empty(_server.Asked);
    }

    [Fact]
    public async Task A_page_that_fails_is_asked_for_again_and_the_player_stays()
    {
        _server.Shorts = _ => throw new CatalogException("HTTP 503");
        Open(Items("s1"), cursor: "s1");
        await _search.PrepareAsync(Current);
        await Assert.ThrowsAsync<CatalogException>(() => _search.AdvanceAsync(Current));
        Assert.Equal("s1", Current.VideoId);
        _server.Shorts = _ => new(Items("s2"), null);
        Assert.Equal(new[] { "s2" }, await GoOn(1));
    }

    // ---- Late answers and Shorts that do not load (SH22, SH23)

    [Fact]
    public async Task Only_blocked_ones_for_five_pages_says_so_and_next_goes_on_from_there()
    {
        // The seventh page has one
        _server.Shorts = after => int.Parse(after!) is var page && page < 7 ? new(Array.Empty<ViewerSearchItem>(), (page + 1).ToString()) : new(Items("s7"), null);
        var queue = Open(Items("s1"), cursor: "1");
        var advance = new QueueAdvance(_navigator);
        Assert.Equal("viewer.queue.goOn", await advance.GoOnAsync(_search, queue));
        Assert.Equal((5, "s1", true), (_server.Asked.Count, Current.VideoId, _search.CanAdvance(Current)));
        Assert.Null(await advance.GoOnAsync(_search, queue));
        Assert.Equal((7, "s7"), (_server.Asked.Count, Current.VideoId));
        Assert.Equal("viewer.queue.end", await advance.GoOnAsync(_search, Current));
        Assert.Equal("s7", Current.VideoId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_answer_after_the_player_was_closed_moves_nothing_also_when_it_is_open_again(bool fails)
    {
        var answer = new TaskCompletionSource<ViewerSearchPage>();
        _server.Late = answer.Task;
        var queue = Open(Items("s1"), cursor: "s1");
        var advance = new QueueAdvance(_navigator);
        var going = advance.GoOnAsync(_search, queue);
        // The channel, which closes the player, and Back to the same Short
        _navigator.Push(new Route.Channel("c"));
        advance.Leave();
        _navigator.Back();
        if (fails) answer.SetException(new CatalogException("HTTP 503"));
        else answer.SetResult(new(Items("s2"), null));
        Assert.Null(await going);
        Assert.Same(queue, _navigator.Current);
        // What came is there for the next move
        _server.Late = null;
        _server.Shorts = _ => new(Items("s2"), null);
        Assert.Null(await advance.GoOnAsync(_search, queue));
        Assert.Equal("s2", Current.VideoId);
    }

    [Fact]
    public async Task A_request_of_the_player_before_does_not_hold_the_next_one()
    {
        var answer = new TaskCompletionSource<ViewerSearchPage>();
        _server.Late = answer.Task;
        var advance = new QueueAdvance(_navigator);
        var before = advance.GoOnAsync(_search, Open(Items("s1"), cursor: "s1"));
        // Pressed twice, it goes on once
        Assert.Null(await advance.GoOnAsync(_search, Current));
        Assert.Single(_server.Asked);
        _navigator.Back();
        advance.Leave();
        Open(Items("t1", "t2", "t3"));
        Assert.Null(await advance.GoOnAsync(_search, Current));
        Assert.Equal("t2", Current.VideoId);
        advance.Leave();
        answer.SetResult(new(Items("s2"), null));
        Assert.Null(await before);
        Assert.Equal("t2", Current.VideoId);
        Assert.Null(await advance.GoOnAsync(_search, Current));
        Assert.Equal("t3", Current.VideoId);
    }

    [Fact]
    public async Task From_a_short_that_is_gone_next_and_back_go_on_and_trying_again_plays_it()
    {
        var catalog = new FakeCatalog();
        var player = new FakePlayer();
        var watch = new WatchViewModel(catalog, player, new FakeSession(), new Localizer("en"));
        await watch.LoadAsync("s2");
        Assert.Equal(LoadState.Error, watch.State);
        var queue = Open(Items("s1", "s2", "s3"), index: 1);
        Assert.True(_search.CanAdvance(queue) && queue.Index > 0);
        await GoOn(1);
        Assert.Equal("s3", Current.VideoId);
        catalog.Videos.Add(FakeCatalog.Ready("s2"));
        await watch.LoadAsync("s2");
        Assert.Equal((LoadState.Content, PlayerState.Playing), (watch.State, player.State));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Tried_again_twice_the_first_answer_does_nothing(bool fails)
    {
        var first = new TaskCompletionSource<Video>();
        var catalog = new FakeCatalog { Gate = first };
        var player = new FakePlayer();
        var watch = new WatchViewModel(catalog, player, new FakeSession(), new Localizer("en"));
        var late = watch.LoadAsync("s1");
        catalog.Gate = null;
        catalog.Videos.Add(FakeCatalog.Ready("s1"));
        await watch.LoadAsync("s1");
        if (fails) first.SetException(new CatalogException("HTTP 503"));
        else first.SetResult(FakeCatalog.Ready("s1"));
        await late;
        Assert.Equal((LoadState.Content, 1), (watch.State, player.Opened.Count));
    }

    [Theory]
    [InlineData("/api/videos/s1", LoadState.Error)]
    [InlineData("/s1.m3u8", LoadState.Content)]
    [InlineData("/s1.vtt", LoadState.Content)]
    public async Task What_never_answers_does_not_leave_the_short_waiting(string silent, LoadState state)
    {
        using var http = new HttpClient(new Silent(silent)) { Timeout = TimeSpan.FromMilliseconds(100) };
        var watch = new WatchViewModel(new HttpCatalogClient(http, new Uri("https://api.test")), new FakePlayer(), new FakeSession(), new Localizer("en"));
        await watch.LoadAsync("s1");
        Assert.Equal(state, watch.State);
    }

    private sealed class Silent(string path) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var asked = request.RequestUri!.AbsolutePath;
            if (asked == path) await Task.Delay(Timeout.Infinite, cancellationToken);
            return new HttpResponseMessage
            {
                Content = new StringContent(asked.EndsWith("/subtitles", StringComparison.Ordinal)
                    ? """{"data":{"tracks":[{"status":"ready","url":"https://cdn.test/s1.vtt","language":"en"}]}}"""
                    : asked.StartsWith("/api", StringComparison.Ordinal) ? """{"data":{"id":"s1","playUrl":"https://cdn.test/s1.m3u8"}}""" : ""),
            };
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Next_while_a_playlist_still_loads_stays_in_the_playlist(bool fails)
    {
        var answer = new TaskCompletionSource<ViewerPlaylistPage>();
        _server.LatePlaylist = answer.Task;
        var queue = Open(Items("p3"), shorts: false, playlist: "pl", cursor: "3");
        var reading = _search.PrepareAsync(queue);
        var advance = new QueueAdvance(_navigator);
        var going = advance.GoOnAsync(_search, queue);
        Assert.False(going.IsCompleted);
        if (fails) answer.SetException(new CatalogException("HTTP 503"));
        else answer.SetResult(new(new LocalizedText("List"), new(Items("p4"), null)));
        await reading;
        Assert.Equal(fails ? "viewer.explore.error" : null, await going);
        _server.LatePlaylist = null;
        if (fails) Assert.Null(await advance.GoOnAsync(_search, Current));
        Assert.Equal("p4", Current.VideoId);
        Assert.All(_server.Asked, asked => Assert.Equal("pl:3", asked));
    }

    [Fact]
    public void A_short_of_a_playlist_does_not_go_on_while_a_panel_is_open()
    {
        var items = Items("p1", "v2", "p3");
        items[1] = items[1] with { IsShort = false };
        var queue = Open(items, shorts: false, playlist: "pl");
        Assert.True(queue.RepeatsNow(isPanelOpen: true));
        Assert.False(queue.RepeatsNow(isPanelOpen: false));
        // A video with the normal player has no such panel
        Assert.False(queue.At(1).RepeatsNow(isPanelOpen: true));
        Assert.True(Open(Items("s1", "s2")).RepeatsNow(isPanelOpen: false));
    }

    // ---- Not ready yet

    [Theory]
    [InlineData("initiated", "watch.processing")]
    [InlineData("uploading", "watch.processing")]
    [InlineData("processing", "watch.processing")]
    [InlineData("failed", "watch.processingFailed")]
    public async Task A_short_that_is_not_ready_says_so_and_nothing_is_played(string status, string key)
    {
        var catalog = new FakeCatalog();
        // An address may be there already
        catalog.Videos.Add(FakeCatalog.Ready("s1"));
        catalog.Videos[0].UploadStatus = status;
        var player = new FakePlayer();
        var watch = new WatchViewModel(catalog, player, new FakeSession(), new Localizer("en"));
        await watch.LoadAsync("s1");
        Assert.Equal((LoadState.Empty, key, "t"), (watch.State, watch.NotReadyKey, watch.Title));
        Assert.Empty(player.Opened);
        Assert.NotEqual(key, new Localizer("ar")[key]);
    }

    [Fact]
    public async Task It_plays_when_it_is_ready_also_after_a_failed_look()
    {
        var catalog = new FakeCatalog();
        catalog.Videos.Add(FakeCatalog.Ready("s1"));
        catalog.Videos[0].UploadStatus = "processing";
        var watch = new WatchViewModel(catalog, new FakePlayer(), new FakeSession(), new Localizer("en")) { ProcessingPause = TimeSpan.FromMilliseconds(20) };
        await watch.LoadAsync("s1");
        catalog.ReadsLeft = 0;
        var processed = watch.ProcessedAsync();
        await Task.Delay(100);
        catalog.ReadsLeft = int.MaxValue;
        await Task.Delay(100);
        Assert.False(processed.IsCompleted);
        catalog.Videos[0].UploadStatus = "ready";
        Assert.True(await processed.WaitAsync(TimeSpan.FromSeconds(5)));
        await watch.LoadAsync("s1");
        Assert.Equal((LoadState.Content, null), (watch.State, watch.NotReadyKey));
    }

    [Fact]
    public async Task Left_while_it_is_processed_it_is_not_asked_for_any_more()
    {
        var catalog = new FakeCatalog();
        catalog.Videos.Add(FakeCatalog.Ready("s1"));
        catalog.Videos[0].UploadStatus = "processing";
        var watch = new WatchViewModel(catalog, new FakePlayer(), new FakeSession(), new Localizer("en")) { ProcessingPause = TimeSpan.FromMilliseconds(20) };
        await watch.LoadAsync("s1");
        var processed = watch.ProcessedAsync();
        watch.Dispose();
        catalog.Videos[0].UploadStatus = "ready";
        Assert.False(await processed.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    // ---- From everywhere (SH17, SH27)

    [Fact]
    public void A_short_opened_as_a_video_moves_to_the_tall_player_with_the_same_way_back()
    {
        var route = new Route.Watch("s1");
        _navigator.Push(route);
        Assert.False(_search.OpensTall(route, new Video { Id = "s1" }));
        Assert.True(_search.OpensTall(route, new Video { Id = "s1", IsShort = true, Title = new LocalizedText("One") }));
        Assert.True(Current.IsTall);
        Assert.Equal(("s1", "s1"), (Current.VideoId, Current.Cursor));
        _navigator.Back();
        Assert.IsType<Route.Home>(_navigator.Current);
    }

    [Fact]
    public void A_playlist_that_does_not_say_it_learns_it_from_the_video()
    {
        var queue = Open(new[] { new ViewerSearchItem("video", "p1", new LocalizedText("p1"), null) }, shorts: false, playlist: "pl");
        Assert.True(_search.OpensTall(queue, new Video { Id = "p1", IsShort = true }));
        Assert.True(Current.IsTall);
        Assert.Equal("pl", Current.PlaylistId);
        Assert.False(_search.OpensTall(Current, new Video { Id = "p1", IsShort = true }));
    }

    [Theory]
    [InlineData("https://site.test/en/shorts/s1", true, "s1")]
    [InlineData("https://site.test/ar/shorts/s1", true, "s1")]
    [InlineData("https://link.test/s/s1", true, "s1")]
    [InlineData("https://site.test/en/video/v1?t=9", false, "v1")]
    public void A_link_opens_in_the_app_and_back_goes_home(string link, bool tall, string id)
    {
        Assert.True(_search.OpenVideoLink(new Uri(link), "link.test"));
        var watch = Assert.IsAssignableFrom<Route.Watch>(_navigator.Current);
        Assert.Equal((id, tall), (watch.VideoId, watch is Route.PlaybackQueue { IsTall: true }));
        _navigator.Back();
        Assert.IsType<Route.Home>(_navigator.Current);
    }

    [Theory]
    [InlineData("https://site.test/en/channels/c1")]
    [InlineData("https://site.test/en/video/v1?list=pl")]
    [InlineData("https://other.test/en/shorts/s1")]
    public void Any_other_link_is_the_browsers(string link)
    {
        Assert.False(_search.OpenVideoLink(new Uri(link), "link.test"));
        Assert.IsType<Route.Home>(_navigator.Current);
    }

    [Theory]
    [InlineData("""{"duration":180,"width":1080,"height":1920}""", true)]
    [InlineData("""{"duration":60,"width":1080,"height":1080}""", true)]
    [InlineData("""{"duration":181,"width":1080,"height":1920}""", false)]
    [InlineData("""{"duration":60,"width":1920,"height":1080}""", false)]
    [InlineData("""{"duration":60}""", false)]
    [InlineData("""{"duration":60,"width":1080,"height":1920,"isLive":true}""", false)]
    [InlineData("""{"duration":60,"width":1080,"height":1920,"format":"video"}""", false)]
    [InlineData("""{"duration":600,"width":1920,"height":1080,"format":"short"}""", true)]
    [InlineData("""{"isShort":true}""", true)]
    public async Task A_short_is_what_the_server_calls_one(string json, bool isShort)
    {
        var catalog = new HttpCatalogClient(new HttpClient(new Answer("""{"success":true,"data":{"id":"x",""" + json[1..] + "}")), new Uri("https://api.test"));
        Assert.Equal(isShort, (await catalog.GetVideoAsync("x")).IsShort);
    }

    private sealed class Answer(string json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage { Content = new StringContent(json) });
    }

    [Fact]
    public async Task A_short_does_not_begin_in_the_normal_player_first()
    {
        var catalog = new FakeCatalog();
        var video = FakeCatalog.Ready("s1");
        video.IsShort = true;
        catalog.Videos.Add(video);
        var player = new FakePlayer();
        var watch = new WatchViewModel(catalog, player, new FakeSession(), new Localizer("en")) { TakenElsewhere = v => v.IsShort };
        await watch.LoadAsync("s1");
        Assert.Equal(LoadState.Loading, watch.State);
        Assert.Equal(PlayerState.Idle, player.State);
    }

    // ---- Above the comments (10.4)

    [Theory]
    [InlineData("""{"captionSources":["quranFoundation","another"]}""", 1)]
    [InlineData("""{"captionSources":["another"]}""", 0)]
    [InlineData("""{"captionSources":"quranFoundation"}""", 0)]
    [InlineData("""{"captionSources":[1,null]}""", 0)]
    [InlineData("""{"duration":60}""", 0)]
    public async Task The_sources_are_the_ones_the_app_knows(string json, int count)
    {
        var catalog = new HttpCatalogClient(new HttpClient(new Answer("""{"success":true,"data":{"id":"x",""" + json[1..] + "}")), new Uri("https://api.test"));
        var watch = new WatchViewModel(new FakeCatalog(), new FakePlayer(), new FakeSession(), new Localizer("ar"));
        Assert.Empty(watch.Sources);
        await watch.ShowAsync(await catalog.GetVideoAsync("x"), null);
        Assert.Equal(count, watch.Sources.Count);
        if (count > 0) Assert.Equal(("مؤسسة القرآن", new Uri("https://quran.foundation/")), watch.Sources[0]);
    }

    // ---- Back (SH19)

    private sealed record Page(string Name);

    [Fact]
    public void Back_shows_the_page_as_it_was_left_and_nothing_stays_that_nobody_can_reach()
    {
        var dropped = new List<string>();
        var kept = new KeptPages<Page>(_navigator, page => dropped.Add(page.Name));
        var home = _navigator.Current;
        Open(Items("s1", "s2"));
        Assert.True(kept.Keeps(home));
        kept.Keep(home, "en", new Page("home"));
        Assert.Null(kept.Take("en"));
        _navigator.Replace(Current.At(1));
        Assert.Null(kept.Take("en"));

        // A channel opened from the player, and a Short of it
        var channel = new Route.Channel("c");
        _navigator.Push(channel);
        Assert.Null(kept.Take("en"));
        Open(Items("c1"));
        kept.Keep(channel, "en", new Page("channel"));
        _navigator.Back();
        Assert.Equal("channel", kept.Take("en")?.Name);
        _navigator.Back();
        _navigator.Back();
        Assert.Equal("home", kept.Take("en")?.Name);
        Assert.Empty(dropped);
    }

    [Fact]
    public void Another_language_or_the_menus_shorts_lets_the_page_go()
    {
        var dropped = new List<string>();
        var kept = new KeptPages<Page>(_navigator, page => dropped.Add(page.Name));
        var home = _navigator.Current;
        Open(Items("s1"));
        kept.Keep(home, "en", new Page("english"));
        Assert.Null(kept.Take("ar"));
        kept.Keep(home, "ar", new Page("arabic"));
        _navigator.Start(new Route.NewestShorts());
        Assert.Null(kept.Take("ar"));
        Assert.Equal(new[] { "english", "arabic" }, dropped);
    }

    // ---- The place (SH24, SH26)

    [Theory]
    [InlineData(1000, 800)]
    [InlineData(500, 640)]
    [InlineData(300, 900)]
    public void The_video_is_nine_to_sixteen_and_leaves_room_for_its_title(double width, double height)
    {
        // Longer lines in a narrow column
        double Text(int column) => column < 300 ? 150 : 110;
        var (w, h) = TallPlayer.Fit(width, height, Text);
        Assert.InRange(w * 16 / 9.0, h - 2, h + 2);
        Assert.True(w <= width && h + Text(w) <= height, $"{w}x{h}");
        Assert.True(h > height - 170 || w > width - 2, $"{w}x{h}");
    }

    [Fact]
    public void In_a_low_window_the_page_scrolls_and_the_video_keeps_a_least_size() =>
        Assert.Equal(TallPlayer.LeastHeight, TallPlayer.Fit(900, 200, _ => 120).Height);

    [Theory]
    [InlineData(400, 600, 400)]
    [InlineData(280, 600, 320)]
    [InlineData(135, 600, 320)]
    [InlineData(280, 300, 300)]
    [InlineData(280, 200, 280)]
    public void The_channel_has_room_under_a_narrow_video(int video, int room, int text) =>
        Assert.Equal(text, TallPlayer.TextWidth(video, room));

    [Fact]
    public async Task A_short_opened_from_a_list_has_its_heading_in_every_language()
    {
        _search.Open(Items("a")[0]);
        await Task.Yield();
        Assert.Equal(new Localizer("ar")["viewer.nav.shorts"], Current.Title.For("ar"));
        Assert.Equal("Shorts", Current.Title.For("en"));
    }
}
