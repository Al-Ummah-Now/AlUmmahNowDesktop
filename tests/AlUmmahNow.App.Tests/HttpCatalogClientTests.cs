using System.Net;
using System.Text.Json;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Temporary;
using Xunit;

namespace AlUmmahNow.App.Tests;

public class HttpCatalogClientTests
{
    private sealed class Handler : HttpMessageHandler
    {
        public string Body = "{}";
        public HttpStatusCode Status = HttpStatusCode.OK;
        public Uri? Last;
        public string? Bearer;
        public string Charset = "utf-8";

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Last = r.RequestUri;
            Bearer = r.Headers.Authorization?.Parameter;
            var content = new StringContent(Body);
            content.Headers.ContentType!.CharSet = Charset;
            return Task.FromResult(new HttpResponseMessage(Status) { Content = content });
        }
    }

    private static (HttpCatalogClient, Handler) Make(string body)
    {
        var h = new Handler { Body = body };
        return (new HttpCatalogClient(new HttpClient(h), new Uri("https://api.test")), h);
    }

    [Fact]
    public async Task Viewer_search_parses_index_payloads_and_preserves_cursor()
    {
        var (catalog, handler) = Make("""
        {"results":[{"type":"video","id":"v","video":{"title":"Short","isShort":true,"views":1200,"duration":58,"dateCreated":"2026-11-01T12:30:00Z","channelName":"Example","channelNameLocalized":{"ar":"مثال"}}},
        {"type":"playlist","id":"p","playlist":{"name":"Saved","videosCount":8,"titleLocalized":{"ar":"مختارات"}}},
        {"type":"channel","id":"c","channel":{"name":"Channel","handle":"example","subscribersCount":2400}},
        {"type":"post","id":"x","post":{"content":"Post"}}],"nextCursor":"next+page"}
        """);
        var client = new HttpViewerSearchClient(catalog, new Uri("https://api.test"));
        var page = await client.SearchAsync(new ViewerSearchQuery("a & b", "video", "short", Cursor: "a+b",
            Language: "ar", Date: "week", Duration: "short", Verified: true, ChannelId: "channel"), default);
        Assert.Equal("/api/search?q=a%20%26%20b&type=video&format=short&cursor=a%2Bb&language=ar&date=week&limit=20&duration=short&verified=true&channelId=channel", handler.Last!.PathAndQuery);
        Assert.Equal("next+page", page.NextCursor);
        Assert.True(page.Items[0].IsShort);
        Assert.Equal(58, page.Items[0].Duration);
        Assert.Equal(new DateTimeOffset(2026, 11, 1, 12, 30, 0, TimeSpan.Zero), page.Items[0].PublishedAt);
        Assert.Equal("مثال", page.Items[0].Attribution!.For("ar"));
        Assert.Equal(8, page.Items[1].Count);
        Assert.Equal(2400, page.Items[2].Count);
        Assert.Equal("@example", page.Items[2].Subtitle);
        Assert.Equal("مختارات", page.Items[1].Title.For("ar"));
        Assert.Equal("Channel", page.Items[2].Title.Fallback);
        Assert.Equal("Post", page.Items[3].Title.Fallback);
    }

    [Fact]
    public async Task Video_dates_prefer_publication_and_fall_back_to_upload_in_results_and_suggestions()
    {
        var (catalog, handler) = Make("""
        {"results":[{"type":"video","id":"v","video":{"title":"Example","publishedAt":"2026-12-20","uploadedAt":"2026-12-19"}}]}
        """);
        var client = new HttpViewerSearchClient(catalog, new Uri("https://api.test"));
        var page = await client.SearchAsync(new ViewerSearchQuery("Example"), default);
        Assert.Equal(20, Assert.Single(page.Items).PublishedAt?.Day);
        handler.Body = """[{"type":"video","text":"Example","id":"v","views":12,"publishedAt":"invalid","uploadedAt":"2026-12-19"}]""";
        var suggestion = Assert.Single(await client.SuggestAsync("Example", default));
        Assert.Equal(19, suggestion.PublishedAt?.Day);
        Assert.Equal(12, suggestion.Views);
    }

    [Theory]
    [InlineData("""[{"type":"video","text":"Example","id":"v"}]""")]
    [InlineData("""{"data":[{"type":"video","text":"Example","id":"v"}]}""")]
    public async Task Viewer_suggestions_accept_both_public_response_shapes(string body)
    {
        var (catalog, handler) = Make(body);
        var client = new HttpViewerSearchClient(catalog, new Uri("https://api.test"));
        var item = Assert.Single(await client.SuggestAsync("a & b", default));
        Assert.Equal("/api/search/suggestions?q=a%20%26%20b&limit=8", handler.Last!.PathAndQuery);
        Assert.Equal("Example", item.Title.Fallback);
        Assert.Equal("v", item.Id);
    }

    [Fact]
    public async Task Explore_hides_empty_categories_and_preserves_localized_rails()
    {
        var (catalog, handler) = Make("""
        {"categories":[{"value":"full","label":{"en":"Full","ar":"متاح"},"count":1200},
        {"value":"empty","label":{"en":"Empty"},"count":0}],"seasonal":[{"title":{"en":"Seasonal","ar":"الموسم"},
        "videos":[{"id":"v","title":"Video"}]}],"newChannels":[{"id":"c","name":"Channel"}]}
        """);
        var client = new HttpViewerSearchClient(catalog, new Uri("https://api.test"));
        var page = await client.ExploreAsync("ar", default);
        Assert.Equal("/api/explore?language=ar", handler.Last!.PathAndQuery);
        Assert.Equal("متاح", Assert.Single(page.Categories).Title.For("ar"));
        Assert.Equal("الموسم", Assert.Single(page.Seasonal).Title.For("ar"));
        Assert.Equal("c", Assert.Single(page.NewChannels).Id);
    }

    [Fact]
    public async Task Channel_shorts_use_the_channel_endpoint_and_return_the_cursor()
    {
        var (catalog, handler) = Make("""{"data":[{"id":"v","title":"Short"}],"cursor":"next"}""");
        var client = new HttpViewerSearchClient(catalog, new Uri("https://api.test"));
        var page = await client.ChannelItemsAsync("channel-id", "shorts", "a+b", default);
        Assert.Equal("/api/channels/channel-id/shorts?limit=20&cursor=a%2Bb", handler.Last!.PathAndQuery);
        Assert.Equal("next", page.NextCursor);
        Assert.Equal("v", Assert.Single(page.Items).Id);
    }

    [Fact]
    public async Task Discovery_home_preserves_server_order_and_fallback_labels()
    {
        var (catalog, handler) = Make("""
        {"data":{"rails":[{"key":"trending","info":{"label":"new_this_week"},"data":[{"id":"v1","title":"First"}]},
        {"key":"popular","info":{"label":"featured"},"data":[{"id":"v2","title":"Second"}]},
        {"key":"new","info":{"label":"latest"},"data":[]}]}}
        """);
        var client = new HttpViewerSearchClient(catalog, new Uri("https://api.test"));
        var rails = await client.HomeRailsAsync("ar", default);
        Assert.Equal("/api/discovery/home?language=ar&limit=12", handler.Last!.PathAndQuery);
        Assert.Equal(new[] { "new_this_week", "featured" }, rails.Select(r => r.Label));
        Assert.Equal("v1", Assert.Single(rails[0].Videos).Id);
    }

    [Fact]
    public async Task History_is_account_scoped_and_completed_items_start_at_the_beginning()
    {
        var api = new Uri("https://api.test");
        var handler = new Handler { Body = """
        {"entries":[{"videoId":"v1","videoTitle":"First","progress":12.5},
        {"videoId":"v2","videoTitle":"Second","progress":50,"completed":true}],"cursor":"next"}
        """ };
        using var http = new HttpClient(handler);
        var session = new FakeAuth();
        var client = new HttpViewerSearchClient(new HttpCatalogClient(http, api), api, http, session);
        await Assert.ThrowsAsync<AuthRequiredException>(() => client.CollectionAsync(ViewerCollection.History, null, default));
        Assert.Null(handler.Last);
        await session.SignInAsync();
        var page = await client.CollectionAsync(ViewerCollection.History, "a+b", default);
        Assert.Equal("/api/watch-history?sort=newest&limit=24&cursor=a%2Bb", handler.Last!.PathAndQuery);
        Assert.Equal("token", handler.Bearer);
        Assert.Equal(12.5, page.Items[0].ResumeSeconds);
        Assert.Equal(0, page.Items[1].ResumeSeconds);
        Assert.Equal("next", page.NextCursor);
    }

    [Fact]
    public async Task Playlist_keeps_the_public_queue_order_and_numeric_offset()
    {
        var api = new Uri("https://api.test");
        var handler = new Handler { Body = """
        {"result":{"playlist":{"title":"Playlist","titleLocalized":{"ar":"قائمة"}},
        "items":[{"id":"v2","title":"Second"},{"id":"v1","title":"First"}],"nextOffset":24}}
        """ };
        using var http = new HttpClient(handler);
        var client = new HttpViewerSearchClient(new HttpCatalogClient(http, api), api, http);
        var playlist = await client.PlaylistAsync("list-id", null, default);
        Assert.Equal("/api/playlists/list-id/queue?limit=24", handler.Last!.PathAndQuery);
        Assert.Null(handler.Bearer);
        Assert.Equal("قائمة", playlist.Title.For("ar"));
        Assert.Equal(new[] { "v2", "v1" }, playlist.Page.Items.Select(i => i.Id));
        Assert.Equal("24", playlist.Page.NextCursor);
    }

    [Fact]
    public async Task List_builds_query_and_parses_qa_shape()
    {
        var (c, h) = Make("""
        {"cursor":"next","data":[{"id":"v1","title":"T","titleLocalized":{"en":"T","ar":"ع"},"playUrl":"https://cdn/p.m3u8",
        "isPublic":true,"uploadStatus":"ready","duration":70,"views":5,"likesCount":120,"commentsCount":0,"sharesCount":18,"channelName":"C","dateCreated":"2026-11-07T14:16:47.310Z",
        "chapters":{"chapters":[{"startTime":0,"endTime":15,"title":"I","titleLocalized":{"en":"I","ar":"م"}}],"version":1}}]}
        """);
        var page = await c.ListVideosAsync(new VideoQuery { Limit = 2, Sort = VideoSort.Views, Category = "fiqh", Cursor = "a b" });
        Assert.Equal("/api/videos?limit=2&sort=views&category=fiqh&cursor=a%20b", h.Last!.PathAndQuery);
        Assert.Equal("next", page.Cursor);
        var v = Assert.Single(page.Items);
        Assert.True(v.IsPlayable);
        Assert.Equal("ع", v.Title.For("ar"));
        Assert.Equal(70, v.DurationSeconds);
        Assert.Equal(120, v.LikesCount);
        Assert.Equal(0, v.CommentsCount);
        Assert.Equal(18, v.SharesCount);
        Assert.Equal("م", Assert.Single(v.Chapters).Title.For("ar"));
    }

    [Fact]
    public async Task Blank_translation_falls_back_and_null_chapters_are_empty()
    {
        var (c, _) = Make("""{"data":[{"id":"x","title":"Reload","titleLocalized":{"en":"Reload","ar":""},"chapters":null}]}""");
        var v = (await c.ListVideosAsync(new VideoQuery())).Items[0];
        Assert.Equal("Reload", v.Title.For("ar"));
        Assert.Empty(v.Chapters);
        Assert.False(v.IsPlayable);
    }

    [Fact]
    public async Task Subtitles_keep_only_ready_tracks()
    {
        var (c, _) = Make("""{"success":true,"data":{"tracks":[{"language":"ar","label":"ع","status":"ready","url":"https://u/ar","isDefault":true},{"language":"en","status":"processing","url":"https://u/en"}]}}""");
        var t = Assert.Single(await c.GetSubtitleTracksAsync("v"));
        Assert.Equal("ar", t.Language);
        Assert.True(t.IsDefault);
    }

    [Fact]
    public async Task Http_error_is_a_catalog_exception()
    {
        var (c, h) = Make("x");
        h.Status = HttpStatusCode.InternalServerError;
        await Assert.ThrowsAsync<CatalogException>(() => c.GetVideoAsync("v"));
    }

    [Fact]
    public async Task Unknown_charset_is_a_catalog_read_error()
    {
        var (c, h) = Make("WEBVTT");
        h.Charset = "unknown-charset";

        var error = await Assert.ThrowsAsync<CatalogException>(() => c.GetTextAsync("https://api.test/captions.vtt"));
        Assert.IsType<InvalidOperationException>(error.InnerException);
    }

    [Fact]
    public async Task Malformed_json_is_a_catalog_read_error()
    {
        var (c, _) = Make("{");

        var error = await Assert.ThrowsAsync<CatalogException>(() => c.ListVideosAsync(new VideoQuery()));
        Assert.IsAssignableFrom<JsonException>(error.InnerException);
    }
}
