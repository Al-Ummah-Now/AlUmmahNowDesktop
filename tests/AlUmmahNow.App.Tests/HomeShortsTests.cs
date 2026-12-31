using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Temporary;
using Xunit;

namespace AlUmmahNow.App.Tests;

/// <summary>The row of Shorts on Home (wiki AUN-FEED-RANKING, 10.2 and 10.8).</summary>
public class HomeShortsTests
{
    internal sealed class FakeShorts : IViewerCollectionsClient, IViewerSearchClient, IViewerBrowseClient
    {
        public Func<string?, Task<ViewerSearchPage>> Answer = _ => Task.FromResult(Page(12));
        public List<string?> Asked { get; } = new();

        public Task<ViewerSearchPage> ShortsAsync(string? after, CancellationToken cancellationToken)
        {
            Asked.Add(after);
            return Answer(after);
        }

        public Task<ViewerSearchPage> SearchAsync(ViewerSearchQuery query, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<ViewerSearchItem>> SuggestAsync(string text, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ViewerChannel> ChannelAsync(string id, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ViewerSearchPage> ChannelItemsAsync(string id, string section, string? cursor, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ViewerSearchPage> SubscriptionsAsync(string? cursor, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ViewerSearchPage> CollectionAsync(ViewerCollection collection, string? cursor, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ViewerPlaylistPage> PlaylistAsync(string id, string? offset, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task RecordProgressAsync(string account, string id, double seconds, double duration, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ViewerChannelAbout> ChannelAboutAsync(string id, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<ViewerChannelSection>> ChannelHomeAsync(string id, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    internal static ViewerSearchPage Page(int count, string? next = "next", DateTimeOffset? expires = null) =>
        new(Enumerable.Range(1, count).Select(i => new ViewerSearchItem("video", "s" + i, new LocalizedText("Short " + i), "Channel", true, i)).ToArray(), next, expires);

    private static readonly DateTimeOffset Now = new(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);

    private static (HomeShortsViewModel Row, FakeShorts Client, Navigator Nav) Make(string language = "en")
    {
        var client = new FakeShorts();
        var nav = new Navigator();
        return (new HomeShortsViewModel(client, new Localizer(language), nav, () => Now), client, nav);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(3, 0)]
    [InlineData(4, 4)]
    [InlineData(12, 12)]
    [InlineData(20, 12)]
    public async Task Four_to_twelve_in_the_servers_order_and_no_row_with_fewer(int answered, int shown)
    {
        var (row, client, _) = Make();
        client.Answer = _ => Task.FromResult(Page(answered));
        await row.LoadAsync();
        Assert.Equal(Enumerable.Range(1, shown).Select(i => "s" + i), row.Cards.Select(c => c.Item.Id));
        Assert.Equal(shown > 0, row.IsVisible);
        Assert.Equal(new string?[] { null }, client.Asked);
    }

    [Fact]
    public async Task Read_again_the_row_knows_where_its_card_went()
    {
        var (row, client, _) = Make();
        await row.LoadAsync();
        var before = row.Cards;
        client.Answer = _ => Task.FromResult(new ViewerSearchPage(Page(1).Items.Select(i => i with { Id = "new" }).Concat(Page(11).Items).ToArray(), null));
        await row.LoadAsync();
        Assert.Equal(1, HomeShortsViewModel.Moved(before, row.Cards, 4));
        Assert.Equal(-1, HomeShortsViewModel.Moved(row.Cards, before, 5));
        // Its card is gone, or there was none
        Assert.Equal(0, HomeShortsViewModel.Moved(before, row.Cards, 11));
        Assert.Equal(0, HomeShortsViewModel.Moved(Array.Empty<ShortCardViewModel>(), row.Cards, 0));
        Assert.Equal(0, HomeShortsViewModel.Moved(before, row.Cards, -1));
    }

    [Fact]
    public void The_next_card_peeks_in_at_every_width()
    {
        for (var row = 486; row < 1900; row++)
        {
            var gap = HomeShortsViewModel.Gap(row, 144);
            Assert.InRange(gap, 12, 39);
            // Whole cards and their gaps, and then a part of the next one, never all of it
            Assert.InRange(row % (144 + gap), 18, 132);
        }

        Assert.Equal(18, HomeShortsViewModel.Gap(1104, 144));
    }

    [Fact]
    public async Task Placeholders_until_the_answer_and_nothing_after_a_failure()
    {
        var (row, client, _) = Make();
        var answer = new TaskCompletionSource<ViewerSearchPage>();
        client.Answer = _ => answer.Task;
        var seen = new List<bool>();
        row.Changed += () => seen.Add(row.IsLoading);
        var load = row.LoadAsync();
        Assert.True(row.IsLoading && row.IsVisible);
        answer.SetException(new CatalogException("HTTP 503"));
        await load;
        Assert.False(row.IsLoading || row.IsVisible);
        Assert.Equal(new[] { true, false }, seen);
    }

    [Fact]
    public async Task Home_shows_its_videos_while_the_shorts_wait_or_fail_and_leaves_shorts_out_of_its_lists()
    {
        var catalog = new FakeCatalog();
        catalog.Videos.Add(FakeCatalog.Ready("a"));
        var formats = new List<string?>();
        catalog.FailWhen = q =>
        {
            formats.Add(q.Format);
            return false;
        };
        var client = new FakeShorts { Answer = _ => new TaskCompletionSource<ViewerSearchPage>().Task };
        var home = new HomeViewModel(catalog, new Localizer("en"), new Navigator(), null, client);
        await home.LoadAsync();
        Assert.Equal(LoadState.Content, home.State);
        Assert.True(home.Shorts.IsLoading);
        Assert.All(formats, format => Assert.Equal("video", format));

        client.Answer = _ => throw new CatalogException("HTTP 503");
        await home.LoadAsync();
        Assert.Equal(LoadState.Content, home.State);
        Assert.False(home.Shorts.IsVisible);
    }

    [Fact]
    public async Task Without_a_row_the_lists_stay_as_they_are()
    {
        var catalog = new FakeCatalog();
        catalog.FailWhen = q => q.Format != null;
        catalog.Videos.Add(FakeCatalog.Ready("a"));
        var home = new HomeViewModel(catalog, new Localizer("en"), new Navigator());
        await home.LoadAsync();
        Assert.Equal(LoadState.Content, home.State);
        Assert.False(home.Shorts.IsVisible);
    }

    [Fact]
    public async Task The_third_card_opens_the_tall_player_and_goes_on_with_the_fourth()
    {
        var (row, client, nav) = Make();
        await row.LoadAsync();
        row.Open(row.Cards[2]);
        var queue = Assert.IsType<Route.PlaybackQueue>(nav.Current);
        Assert.True(queue.IsShorts);
        Assert.Equal("s3", queue.VideoId);
        Assert.Equal("next", queue.Cursor);
        Assert.Equal("s4", queue.At(queue.Index + 1).VideoId);
        Assert.Equal("s2", queue.At(queue.Index - 1).VideoId);
        nav.Back();
        Assert.IsType<Route.Home>(nav.Current);
        row.SeeAll();
        Assert.IsType<Route.Shorts>(nav.Current);
    }

    [Fact]
    public async Task Asks_again_on_the_way_back_only_after_a_failure_or_when_the_pictures_ended()
    {
        var (row, client, _) = Make();
        client.Answer = _ => throw new CatalogException("offline");
        await row.LoadAsync();
        client.Answer = _ => Task.FromResult(Page(12, expires: Now.AddMinutes(1)));
        await row.RefreshIfStaleAsync();
        Assert.Equal(12, row.Cards.Count);
        await row.RefreshIfStaleAsync();
        Assert.Equal(2, client.Asked.Count);

        client.Answer = _ => Task.FromResult(Page(5, expires: Now));
        await row.LoadAsync();
        await row.RefreshIfStaleAsync();
        Assert.Equal(4, client.Asked.Count);

        // What is shown stays when asking again fails
        client.Answer = _ => throw new CatalogException("offline");
        await row.RefreshIfStaleAsync();
        Assert.Equal(5, row.Cards.Count);
    }

    [Fact]
    public async Task Drawn_again_while_it_asks_for_new_addresses_it_asks_once()
    {
        var (row, client, _) = Make();
        client.Answer = _ => Task.FromResult(Page(5, expires: Now));
        await row.LoadAsync();
        var answer = new TaskCompletionSource<ViewerSearchPage>();
        client.Answer = _ => answer.Task;
        var first = row.RefreshIfStaleAsync();
        var second = row.RefreshIfStaleAsync();
        answer.SetResult(Page(6, expires: Now.AddMinutes(5)));
        await Task.WhenAll(first, second);
        Assert.Equal((2, 6), (client.Asked.Count, row.Cards.Count));
    }

    /// <summary>Home that is left open draws itself again without a change of page, with addresses that may have ended.</summary>
    [Theory]
    [InlineData("AlUmmahNow.Linux", "MainWindow.Shorts.cs")]
    [InlineData("AlUmmahNow.Windows", "Shell.Shorts.cs")]
    public void Both_apps_check_the_addresses_whenever_the_row_is_drawn(string app, string file)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "AlUmmahNow.sln"))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, "src", app, file));
        var row = source.Substring(source.IndexOf(" BuildShortsRow(", StringComparison.Ordinal));
        Assert.Contains("RefreshIfStaleAsync()", row.Substring(0, row.IndexOf("\n    }", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task An_older_answer_never_replaces_a_newer_one()
    {
        var (row, client, _) = Make();
        var first = new TaskCompletionSource<ViewerSearchPage>();
        client.Answer = _ => first.Task;
        var slow = row.LoadAsync();
        client.Answer = _ => Task.FromResult(Page(5));
        await row.LoadAsync();
        first.SetResult(Page(12));
        await slow;
        Assert.Equal(5, row.Cards.Count);
    }

    [Theory]
    [InlineData("en", "A walk", "\u20681.2K views\u2069")]
    [InlineData("ar", "نزهة", "\u2068١٫٢ ألف مشاهدة\u2069")]
    public void A_card_has_the_title_in_the_viewers_language_and_views_only_when_there_are_some(string language, string title, string views)
    {
        var item = new ViewerSearchItem("video", "s", new LocalizedText("A walk", new Dictionary<string, string> { ["ar"] = "نزهة" }), "Channel", true, 1200);
        var card = new ShortCardViewModel(item, new Localizer(language));
        Assert.Equal(title, card.Title);
        Assert.Contains(card.Views.Trim('\u2068', '\u2069'), views);
        Assert.Contains("Channel", card.Spoken);
        Assert.Equal("", new ShortCardViewModel(item with { Views = 0 }, new Localizer(language)).Views);
        // A server from before the row does not say
        Assert.Equal("", new ShortCardViewModel(item with { Views = null }, new Localizer(language)).Views);
    }

    private sealed class Texts : ICatalogClient
    {
        public string Body = "";
        public string? Url;

        public Task<string> GetTextAsync(string url, CancellationToken ct = default)
        {
            Url = url;
            return Task.FromResult(Body);
        }

        public Task<VideoPage> ListVideosAsync(VideoQuery q, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<Video> GetVideoAsync(string id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<SubtitleTrack>> GetSubtitleTracksAsync(string id, CancellationToken ct = default) => throw new NotSupportedException();
    }

    [Fact]
    public async Task Reads_the_answer_with_and_without_the_new_fields()
    {
        var texts = new Texts
        {
            Body = """
            {"items":[
              {"id":"a","format":"short","title":"One","titleLocalized":{"ar":"واحد"},"views":7,"channelName":"C","channelNameLocalized":{"ar":"ق"},
               "channelId":"c1","poster":"https://cdn/a.jpg","expiresAt":"2026-12-31T20:00:00Z"},
              {"id":"b","format":"short","title":"Two","channelName":"C","channelId":null,"poster":null,"expiresAt":"2026-12-31T19:00:00Z"}],
             "next":"b"}
            """,
        };
        var client = new HttpViewerSearchClient(texts, new Uri("https://api.test"));
        var page = await client.ShortsAsync(null, default);
        Assert.Equal("https://api.test/api/v1/shorts?limit=12", texts.Url);
        Assert.Equal("b", page.NextCursor);
        Assert.Equal(new DateTimeOffset(2026, 12, 31, 19, 0, 0, TimeSpan.Zero), page.ExpiresAt);
        Assert.All(page.Items, item => Assert.True(item.IsShort));
        Assert.Equal(("واحد", 7L, "https://cdn/a.jpg", "ق"), (page.Items[0].Title.For("ar"), page.Items[0].Views!.Value, page.Items[0].ThumbnailUrl!, page.Items[0].Attribution!.For("ar")));
        Assert.Equal(("Two", null, null), (page.Items[1].Title.For("ar"), page.Items[1].Views, page.Items[1].ThumbnailUrl));
        await client.ShortsAsync("b", default);
        Assert.Equal("https://api.test/api/v1/shorts?after=b&limit=12", texts.Url);
    }
}
