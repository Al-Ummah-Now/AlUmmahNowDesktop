using System.Net;
using System.Text.Json;
using System.Web;
using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.Services;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Temporary;
using Xunit;

namespace AlUmmahNow.App.Tests;

/// <summary>The channels of the Subscriptions page and All subscriptions, against the answers api-videos gives.</summary>
public sealed class SubscriptionsTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "aun-subscriptions-" + Guid.NewGuid().ToString("N"));
    private readonly CancellationTokenSource _page = new();
    private readonly Server _server = new();
    private readonly Navigator _navigator = new();
    private readonly AppSettings _settings = new();

    public SubscriptionsTests() => Directory.CreateDirectory(_folder);

    public void Dispose()
    {
        _page.Cancel();
        Directory.Delete(_folder, true);
    }

    private sealed record Row(string Id, string Name, bool Live = false, bool New = false, int Subscribers = 0, string? Latest = null, string? Arabic = null, bool Blocked = false);

    /// <summary>The routes of api-videos these pages use. A blocked channel counts in the total and has no row.</summary>
    private sealed class Server : HttpMessageHandler
    {
        public List<Row> Rows { get; set; } = new();
        public string Feed { get; set; } = "[]";
        public string[] Unsubscribed { get; set; } = { "me" };
        public string Bell { get; set; } = "highlights";

        /// <summary>The server before search, filters and marks: rows without the new fields.</summary>
        public bool Older { get; set; }
        public Func<string, bool> Down { get; set; } = _ => false;
        public List<(string Method, string Path, string? Channel, string? Body)> Sent { get; } = new();
        public TaskCompletionSource? Hold { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            var uri = r.RequestUri!;
            var call = r.Method.Method + " " + uri.PathAndQuery;
            Sent.Add((r.Method.Method, uri.PathAndQuery, r.Headers.TryGetValues("channelId", out var as_) ? as_.Single() : null,
                r.Content == null ? null : await r.Content.ReadAsStringAsync(ct)));
            if (r.Method != HttpMethod.Get && Hold != null) await Hold.Task;
            if (Down(call)) return new HttpResponseMessage(HttpStatusCode.InternalServerError) { Content = new StringContent("""{"success":false,"error":"Internal error"}""") };
            var answer = Answer(r.Method.Method, uri);
            return answer == null ? new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("""{"success":false,"error":"Not found"}""") }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(answer) };
        }

        private string? Answer(string method, Uri uri)
        {
            var q = HttpUtility.ParseQueryString(uri.Query);
            int page = int.Parse(q["page"] ?? "1"), size = int.Parse(q["pageSize"] ?? "20");
            switch (method + " " + uri.AbsolutePath)
            {
                case "GET /api/profile/subscriptions/menu":
                    var menu = Rows.OrderByDescending(x => x.Live).ThenByDescending(x => x.New).ToList();
                    return JsonSerializer.Serialize(new
                    {
                        success = true, data = Slice(menu, page, size).Select(x => Json(x, false)), total = Rows.Count, page, pageSize = size,
                        hasMore = page * size < Rows.Count,
                    });
                case "GET /api/profile/subscriptions":
                    if (Older || q["sort"] == null)
                        return JsonSerializer.Serialize(new { success = true, data = Slice(Rows, page, size).Select(x => Json(x, false, older: true)), total = Rows.Count, page, pageSize = size });
                    var found = Rows.Where(x => q["filter"] switch { "new" => x.New, "live" => x.Live, _ => true })
                        .Where(x => string.IsNullOrEmpty(q["q"]) || x.Name.Contains(q["q"]!, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (q["sort"] == "name") found = found.OrderBy(x => x.Name, StringComparer.Ordinal).ToList();
                    return JsonSerializer.Serialize(new
                    {
                        success = true, data = Slice(found, page, size).Select(x => Json(x, true)), total = found.Count, page, pageSize = size,
                        counts = new { all = Rows.Count, @new = Rows.Count(x => x.New), live = Rows.Count(x => x.Live) },
                    });
                case "GET /api/profile/subscriptions/feed":
                    return $$"""{"success":true,"data":{{Feed}},"cursor":null}""";
                case "POST /api/profile/subscriptions/visits":
                    return """{"success":true}""";
            }

            if (uri.AbsolutePath.StartsWith("/api/notifications/channels/", StringComparison.Ordinal)) return """{"success":true,"result":{"bell":"all"}}""";
            var parts = uri.AbsolutePath.Split('/');
            if (parts is ["", "api", "channels", var id, "subscriptions"] && method == "DELETE")
            {
                Rows = Rows.Where(x => x.Id != id).ToList();
                return JsonSerializer.Serialize(new { success = true, result = new { channelId = id, isSubscribed = false, subscriberCount = 4, unsubscribed = Unsubscribed, bell = Bell } });
            }

            if (parts is ["", "api", "channels", var joined, "subscriptions"] && method == "POST")
                return JsonSerializer.Serialize(new { success = true, result = new { channelId = joined, isSubscribed = true, subscriberCount = 5 } });
            return parts is ["", "api", "channels", var opened] ? JsonSerializer.Serialize(new { id = opened, name = "Channel " + opened }) : null;
        }

        private static IEnumerable<Row> Slice(IEnumerable<Row> rows, int page, int size) => rows.Skip((page - 1) * size).Take(size).Where(x => !x.Blocked);

        private static Dictionary<string, object?> Json(Row x, bool all, bool older = false)
        {
            var row = new Dictionary<string, object?>
            {
                ["id"] = x.Id, ["name"] = x.Name, ["nameLocalized"] = x.Arabic == null ? null : new { ar = x.Arabic },
                ["avatarUrl"] = null, ["handle"] = x.Id,
            };
            if (older) return row;
            row["isLive"] = x.Live;
            row["hasNew"] = x.New;
            if (!all) return row;
            row["subscribersCount"] = x.Subscribers;
            row["latestVideoAt"] = x.Latest;
            return row;
        }

        public IEnumerable<string> Asked(string start) => Sent.Select(s => s.Method + " " + s.Path).Where(p => p.StartsWith(start, StringComparison.Ordinal));
    }

    private static List<Row> Many(int count) => Enumerable.Range(1, count).Select(i => new Row($"c{i:00}", $"Channel {i:00}")).ToList();
    private static IEnumerable<string> Ids(IEnumerable<SubscribedChannel> channels) => channels.Select(c => c.Id);

    private async Task<ViewerSearchViewModel> Search(string language = "en")
    {
        var api = new Uri("https://api.test");
        var http = new HttpClient(_server);
        var auth = new FakeAuth();
        await auth.SignInAsync();
        var search = new ViewerSearchViewModel(new HttpViewerSearchClient(new HttpCatalogClient(http, api), api, http, auth), _settings,
            new SettingsStore(Path.Combine(_folder, "settings.json")), _navigator, new Localizer(language), new Uri("https://site.test/"), new NoBrowser());
        search.Subscriptions!.Use("u");
        return search;
    }

    private async Task<(ViewerSubscriptionsViewModel Subscriptions, AllSubscriptionsViewModel Page)> All(string language = "en")
    {
        var subscriptions = (await Search(language)).Subscriptions!;
        var page = subscriptions.PageOf(new Route.AllSubscriptions());
        await page.OpenAsync();
        return (subscriptions, page);
    }

    private ViewerBrowsePageViewModel Browse(Route route, ViewerSearchViewModel search)
    {
        var api = new Uri("https://api.test");
        return new ViewerBrowsePageViewModel(route, _navigator, search,
            new ViewerNavigationViewModel(_navigator, search, new HttpEventsClient(new HttpClient(_server), api)), new Localizer("en"), _page.Token);
    }

    private sealed class NoBrowser : IBrowserLauncher
    {
        public void Open(Uri uri) { }
    }

    // ---- The row

    [Fact]
    public async Task The_row_keeps_the_servers_order_and_shows_who_is_live_and_who_has_new_videos()
    {
        _server.Rows = new() { new("quiet", "Quiet"), new("new", "New", New: true), new("live", "Live", Live: true, New: true, Arabic: "مباشر") };
        var subscriptions = (await Search("ar")).Subscriptions!;
        var row = subscriptions.Row;
        await row.LoadAsync();

        Assert.Equal(new[] { "live", "new", "quiet" }, Ids(row.Channels));
        Assert.Equal(new[] { true, false, false }, row.Channels.Select(c => c.IsLive));
        Assert.Equal(new[] { true, true, false }, row.Channels.Select(c => c.HasNew));
        Assert.Equal("مباشر", row.Channels[0].DisplayName("ar"));
        Assert.Contains("مباشر", subscriptions.Spoken(row.Channels[0]));
        Assert.NotEqual(subscriptions.Spoken(row.Channels[0] with { IsLive = false }), subscriptions.Spoken(row.Channels[0]));
        Assert.Equal("Quiet", subscriptions.Spoken(row.Channels[2]));
    }

    [Fact]
    public async Task Many_channels_are_read_page_by_page_and_a_page_that_fails_keeps_the_rest()
    {
        _server.Rows = Many(70);
        var row = (await Search()).Subscriptions!.Row;
        await row.LoadAsync();
        Assert.Equal((30, 70, true), (row.Channels.Count, row.Count, row.HasMore));

        _server.Down = call => call.Contains("page=2&", StringComparison.Ordinal);
        await row.LoadMoreAsync();
        Assert.Equal((30, true, false), (row.Channels.Count, row.MoreFailed, row.IsLoadingMore));

        _server.Down = _ => false;
        await row.LoadMoreAsync();
        await row.LoadMoreAsync();
        Assert.Equal(Many(70).Select(x => x.Id), Ids(row.Channels));
        Assert.False(row.HasMore);
    }

    [Fact]
    public async Task Without_an_answer_the_row_says_so_and_tries_again_and_later_failures_keep_what_is_shown()
    {
        _server.Rows = Many(2);
        _server.Down = _ => true;
        var row = (await Search()).Subscriptions!.Row;
        await row.LoadAsync();
        Assert.Equal((LoadState.Error, false), (row.State, row.HasNone));

        _server.Down = _ => false;
        await row.LoadAsync();
        Assert.Equal(2, row.Channels.Count);

        _server.Down = _ => true;
        await row.LoadAsync();
        Assert.Equal((LoadState.Content, 2), (row.State, row.Channels.Count));
    }

    [Fact]
    public async Task Blocked_channels_leave_a_short_page_that_is_read_past()
    {
        _server.Rows = Many(33).Select((x, i) => i < 30 ? x with { Blocked = true } : x).ToList();
        var row = (await Search()).Subscriptions!.Row;
        await row.LoadAsync();
        Assert.Equal(new[] { "c31", "c32", "c33" }, Ids(row.Channels));
        Assert.False(row.HasNone);
    }

    [Fact]
    public async Task All_subscriptions_reads_past_a_page_of_blocked_channels()
    {
        _server.Rows = Many(52).Select((x, i) => i < 50 ? x with { Blocked = true } : x).ToList();
        var (_, page) = await All();
        Assert.Equal(new[] { "c51", "c52" }, Ids(page.Channels));
        Assert.Equal((false, false), (page.HasMore, page.IsEmpty));
    }

    // ---- The words of an empty page

    [Theory]
    [InlineData(0, false, "viewer.subscriptions.empty.notSubscribed")]
    [InlineData(2, false, "viewer.subscriptions.empty.noVideosYet")]
    [InlineData(2, true, "viewer.subscriptions.empty.noVideos")]
    public async Task An_empty_feed_says_not_subscribed_only_when_there_is_no_subscription(int channels, bool rowFails, string expected)
    {
        _server.Rows = Many(channels);
        _server.Down = call => rowFails && call.Contains("/menu", StringComparison.Ordinal);
        var search = await Search();
        var page = Browse(new Route.Subscriptions(), search);
        await page.LoadAsync();
        Assert.Empty(page.Rows);
        Assert.Null(page.EmptyKey);
        await search.Subscriptions!.Row.LoadAsync();
        Assert.Equal(expected, page.EmptyKey);
    }

    [Fact]
    public async Task Only_blocked_channels_are_still_subscriptions()
    {
        _server.Rows = new() { new("gone", "Gone", Blocked: true) };
        var (subscriptions, page) = await All();
        await subscriptions.Row.LoadAsync();
        Assert.Equal("viewer.subscriptions.empty.noVideosYet", subscriptions.EmptyFeedKey);
        Assert.True(page.IsEmpty);
        Assert.False(page.HasNone);
        Assert.Equal("viewer.subscriptions.noneShown", page.EmptyKey);
    }

    // ---- Visits

    [Fact]
    public async Task Opening_a_channel_takes_its_dot_away_here_and_on_the_server()
    {
        _server.Rows = new() { new("a", "A", New: true), new("b", "B", New: true) };
        var search = await Search();
        await search.Subscriptions!.Row.LoadAsync();
        await Browse(new Route.Channel("a", "videos"), search).LoadAsync();

        Assert.Equal(new[] { false, true }, search.Subscriptions.Row.Channels.Select(c => c.HasNew));
        var visit = Assert.Single(_server.Sent, s => s.Path.EndsWith("/visits", StringComparison.Ordinal));
        Assert.Equal(("POST", """{"target":"channel","channelId":"a"}"""), (visit.Method, visit.Body));
    }

    [Fact]
    public async Task Mark_all_as_seen_clears_every_dot_and_says_when_it_did_not_go_through()
    {
        _server.Rows = new() { new("a", "A", New: true), new("b", "B", New: true) };
        var (subscriptions, page) = await All();
        await subscriptions.Row.LoadAsync();
        _server.Down = call => call.Contains("/visits", StringComparison.Ordinal);
        await page.MarkAllSeenAsync();
        Assert.Equal("viewer.subscriptions.markSeenFailed", page.FailureKey);
        Assert.All(page.Channels, c => Assert.True(c.HasNew));

        _server.Down = _ => false;
        _server.Rows = _server.Rows.Select(x => x with { New = false }).ToList();
        await page.MarkAllSeenAsync();
        Assert.Null(page.FailureKey);
        Assert.Equal("""{"target":"all"}""", _server.Sent.Last(s => s.Path.EndsWith("/visits", StringComparison.Ordinal)).Body);
        Assert.DoesNotContain(page.Channels.Concat(subscriptions.Row.Channels), c => c.HasNew);
        Assert.Equal(0, page.Counts!.New);
    }

    // ---- All subscriptions

    [Fact]
    public async Task All_subscriptions_asks_the_server_to_search_filter_and_order()
    {
        _server.Rows = new()
        {
            new("b", "Beta", New: true, Subscribers: 1200, Latest: "2026-12-26T10:00:00.000Z"), new("a", "Alpha", Live: true), new("c", "Gamma"),
        };
        var (subscriptions, page) = await All();
        Assert.Equal(new[] { "b", "a", "c" }, Ids(page.Channels));
        Assert.Equal(new SubscriptionCounts(3, 1, 1), page.Counts);
        Assert.Equal("", subscriptions.SubscribersText(page.Channels[1]));
        Assert.Equal("", subscriptions.LatestText(page.Channels[1]));
        Assert.NotEqual("", subscriptions.SubscribersText(page.Channels[0]));
        Assert.NotEqual("", subscriptions.LatestText(page.Channels[0]));

        await page.SortAsync(SubscriptionSort.Name);
        Assert.Equal(new[] { "a", "b", "c" }, Ids(page.Channels));
        await page.FilterAsync(SubscriptionFilter.Live);
        Assert.Equal(new[] { "a" }, Ids(page.Channels));
        await page.SearchAsync(" beta ");
        Assert.Equal((true, "viewer.subscriptions.noneFound"), (page.IsEmpty, page.EmptyKey));
        Assert.False(page.HasNone);
        Assert.Equal(3, page.Count);
        Assert.Contains("sort=name&filter=live&q=beta&lang=en&page=1&pageSize=24", _server.Asked("GET /api/profile/subscriptions?").Last());

        await page.ShowAllAsync();
        Assert.Equal(new[] { "a", "b", "c" }, Ids(page.Channels));
    }

    [Fact]
    public async Task A_word_typed_letter_by_letter_is_one_question()
    {
        _server.Rows = Many(3);
        var (_, page) = await All();
        _server.Sent.Clear();
        await Task.WhenAll(page.SearchAsync("c"), page.SearchAsync("ch"), page.SearchAsync("channel 02"));
        Assert.Single(_server.Sent);
        Assert.Equal(new[] { "c02" }, Ids(page.Channels));
    }

    [Fact]
    public async Task All_subscriptions_reads_on_to_the_last_channel()
    {
        _server.Rows = Many(55);
        var (_, page) = await All();
        Assert.Equal((24, 55, true), (page.Channels.Count, page.Count, page.HasMore));
        var first = page.Channels;
        await page.LoadMoreAsync();
        Assert.Equal(24, AllSubscriptionsViewModel.Kept(first, page.Channels));
        _server.Down = _ => true;
        await page.LoadMoreAsync();
        Assert.Equal((48, true), (page.Channels.Count, page.MoreFailed));
        _server.Down = _ => false;
        await page.LoadMoreAsync();
        Assert.Equal((55, false), (page.Channels.Count, page.HasMore));
    }

    [Fact]
    public async Task All_subscriptions_that_cannot_be_read_can_be_tried_again()
    {
        _server.Rows = Many(1);
        _server.Down = _ => true;
        var (_, page) = await All();
        Assert.Equal((LoadState.Error, false), (page.State, page.HasNone));
        _server.Down = _ => false;
        await page.LoadAsync();
        Assert.Single(page.Channels);
    }

    [Fact]
    public async Task An_older_server_gives_the_plain_list_without_search_and_filters()
    {
        _server.Rows = Many(30);
        _server.Older = true;
        var (_, page) = await All();
        await page.LoadMoreAsync();
        Assert.Equal((30, 30, false), (page.Channels.Count, page.Count, page.CanAsk));
        Assert.DoesNotContain(page.Channels, c => c.IsLive || c.HasNew);
    }

    [Fact]
    public async Task Grid_or_list_asks_nothing_again_and_is_remembered()
    {
        _server.Rows = Many(3);
        var (subscriptions, _) = await All();
        Assert.False(subscriptions.AsList);
        _server.Sent.Clear();
        subscriptions.AsList = true;
        Assert.Empty(_server.Sent);
        Assert.True(new SettingsStore(Path.Combine(_folder, "settings.json")).Load().SubscriptionsAsList);
    }

    [Fact]
    public async Task The_way_back_finds_the_page_as_it_was_and_another_account_does_not()
    {
        _server.Rows = Many(30);
        var subscriptions = (await Search()).Subscriptions!;
        var route = new Route.AllSubscriptions();
        var page = subscriptions.PageOf(route);
        await page.OpenAsync();
        await page.LoadMoreAsync();
        _server.Sent.Clear();
        Assert.Same(page, subscriptions.PageOf(route));
        await subscriptions.PageOf(route).OpenAsync();
        Assert.Empty(_server.Sent);
        Assert.Equal(30, page.Channels.Count);

        subscriptions.Use("someone-else");
        Assert.NotSame(page, subscriptions.PageOf(route));
        Assert.Empty(subscriptions.Row.Channels);
    }

    // ---- Subscribe and unsubscribe

    [Fact]
    public async Task Unsubscribing_takes_the_channel_away_at_once_everywhere_and_undo_puts_all_of_it_back()
    {
        _server.Rows = Many(3);
        _server.Unsubscribed = new[] { "me", "mine" };
        _server.Bell = "all";
        var (subscriptions, page) = await All();
        await subscriptions.Row.LoadAsync();
        _server.Hold = new TaskCompletionSource();
        var leaving = page.UnsubscribeAsync(page.Channels[1]);
        Assert.Equal(new[] { "c01", "c03" }, Ids(page.Channels));
        Assert.Equal(new[] { "c01", "c03" }, Ids(subscriptions.Row.Channels));
        Assert.Equal((2, 2), (page.Count, subscriptions.Row.Count));
        _server.Hold.SetResult();
        await leaving;
        Assert.Equal("c02", page.Undoable!.Id);
        Assert.Equal((2, 2), (page.Count, subscriptions.Row.Count));
        Assert.Equal("DELETE /api/channels/c02/subscriptions?scope=all", _server.Asked("DELETE").Single());

        _server.Rows = Many(3);
        await page.UndoAsync();
        Assert.Equal(new[] { "c01", "c02", "c03" }, Ids(page.Channels));
        Assert.Null(page.Undoable);
        Assert.Equal(new string?[] { null, "mine" }, _server.Sent.Where(s => s.Method == "POST").Select(s => s.Channel));
        var bell = Assert.Single(_server.Sent, s => s.Method == "PUT");
        Assert.Equal(("/api/notifications/channels/c02/bell", """{"bell":"all"}"""), (bell.Path, bell.Body));
    }

    [Fact]
    public async Task An_unsubscribe_that_fails_brings_the_channel_back_and_says_so()
    {
        _server.Rows = Many(2);
        _server.Down = call => call.StartsWith("DELETE", StringComparison.Ordinal);
        var (_, page) = await All();
        await page.UnsubscribeAsync(page.Channels[0]);
        Assert.Equal(new[] { "c01", "c02" }, Ids(page.Channels));
        Assert.Equal(("viewer.subscriptions.unsubscribeFailed", 2), (page.FailureKey, page.Count));
        Assert.Null(page.Undoable);
    }

    [Fact]
    public async Task Channels_read_after_an_unsubscribe_are_not_skipped()
    {
        _server.Rows = Many(50);
        var (_, page) = await All();
        await page.UnsubscribeAsync(page.Channels[0]);
        await page.LoadMoreAsync();
        await page.LoadMoreAsync();
        await page.LoadMoreAsync();
        Assert.Equal(Many(50).Skip(1).Select(x => x.Id), Ids(page.Channels));
    }

    [Fact]
    public async Task Subscribe_buttons_elsewhere_change_the_row()
    {
        _server.Rows = Many(2);
        var search = await Search();
        var row = search.Subscriptions!.Row;
        await row.LoadAsync();
        await search.CardActions!.SetSubscribedAsync("c01", false, default);
        Assert.Equal(new[] { "c02" }, Ids(row.Channels));

        _server.Rows = Many(3);
        await search.CardActions.SetSubscribedAsync("c03", true, default);
        Assert.Equal(3, row.Channels.Count);
    }
}
