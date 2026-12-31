using System.Net;
using System.Text;
using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.Services;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Temporary;
using Xunit;

namespace AlUmmahNow.App.Tests;

/// <summary>Channels blocked by the viewer: on the device or the account, and gone from what is shown (wiki AUN-VIEWER-BLOCKS, AUN-FEED-RANKING SH8 and SH18).</summary>
public class ViewerBlocksTests
{
    private sealed class Server : IViewerBlocksClient
    {
        public List<string> Asked { get; } = new();
        public List<BlockedEntry> List { get; } = new();
        public string[] Unsubscribed = Array.Empty<string>();
        public Exception? Fails;
        public Func<Task>? Meanwhile;

        private async Task Ask(string what)
        {
            Asked.Add(what);
            if (Meanwhile is { } meanwhile)
            {
                Meanwhile = null;
                await meanwhile();
            }
            if (Fails != null) throw Fails;
        }

        public async Task<IReadOnlyList<BlockedEntry>> ListAsync(bool details, CancellationToken cancellationToken)
        {
            var before = List.ToArray();
            await Ask(details ? "list details" : "list");
            return before;
        }

        public async Task<IReadOnlyList<string>> BlockAsync(string channelId, CancellationToken cancellationToken)
        {
            await Ask("block " + channelId);
            List.Insert(0, new BlockedEntry("channel", channelId));
            return Unsubscribed;
        }

        public async Task UnblockAsync(string kind, string id, IReadOnlyList<string>? resubscribe, CancellationToken cancellationToken)
        {
            await Ask($"unblock {kind} {id} {string.Join(",", resubscribe ?? Array.Empty<string>())}".TrimEnd());
            List.RemoveAll(e => e.Kind == kind && e.Id == id);
        }

        public async Task<IReadOnlyList<BlockedEntry>> MergeAsync(IReadOnlyList<BlockedEntry> items, CancellationToken cancellationToken)
        {
            await Ask("merge " + ViewerBlocksHandler.Encode(items));
            List.InsertRange(0, items);
            return List.ToArray();
        }

        public async Task<IReadOnlyList<BlockedEntry>> DetailsAsync(IReadOnlyList<BlockedEntry> items, CancellationToken cancellationToken)
        {
            await Ask("details " + ViewerBlocksHandler.Encode(items));
            return items;
        }

        public Task ReportVideoAsync(string videoId, string reason, string? description, CancellationToken cancellationToken) => Ask($"report {videoId} {reason} {description?.Length}");
    }

    private static readonly LocalizedText Name = new("Masjid Live");
    private static readonly CatalogException Conflict = new("409", isConflict: true);

    private readonly Server _server = new();
    private readonly FakeAuth _session = new();
    private readonly AuthViewModel _auth;
    private readonly AppSettings _settings = new();
    private readonly SettingsStore _store = new(Path.Combine(Path.GetTempPath(), "aun-blocks-" + Guid.NewGuid().ToString("N"), "settings.json"));
    private readonly Localizer _localizer = new() { Language = "en" };

    public ViewerBlocksTests() => _auth = new AuthViewModel(_session);

    private ViewerBlocksViewModel Create() => new(_server, _auth, _settings, _store, _localizer);

    [Fact]
    public async Task A_guests_block_stays_on_the_device_and_can_be_taken_back()
    {
        var blocks = Create();
        var (blocked, replaced) = (0, 0);
        blocks.Blocked += () => blocked++;
        blocks.Replaced += () => replaced++;

        Assert.True(await blocks.BlockAsync("a", Name));
        Assert.Empty(_server.Asked);
        Assert.True(blocks.IsBlocked("a"));
        Assert.Equal(new[] { "ca" }, _settings.ViewerBlocks![""]);
        Assert.Equal(_localizer["viewer.blocks.done"], blocks.Notice);
        Assert.True(blocks.CanUndo);
        Assert.True(Create().IsBlocked("a"));

        await blocks.UndoAsync();
        Assert.False(blocks.IsBlocked("a"));
        Assert.False(blocks.CanUndo);
        Assert.Contains("Masjid Live", blocks.Notice);
        Assert.Equal((1, 1), (blocked, replaced));
        Assert.Empty(_server.Asked);
    }

    [Fact]
    public async Task A_device_keeps_fifty_at_most()
    {
        var blocks = Create();
        for (var i = 0; i < ViewerBlocksViewModel.MostOnDevice; i++) Assert.True(await blocks.BlockAsync("c" + i, Name));

        Assert.False(await blocks.BlockAsync("more", Name));
        Assert.Equal(ViewerBlocksViewModel.MostOnDevice, blocks.Entries.Count);
        Assert.False(blocks.CanUndo);
        Assert.Contains("50", blocks.Notice);
    }

    [Fact]
    public async Task Signed_in_the_account_keeps_it_and_undo_subscribes_again()
    {
        await _auth.SignInAsync();
        var blocks = Create();
        _server.Unsubscribed = new[] { "me", "mine" };

        Assert.True(await blocks.BlockAsync("a", Name));
        Assert.Equal(_localizer["viewer.blocks.doneUnsubscribed"], blocks.Notice);
        await blocks.UndoAsync();

        Assert.Equal(new[] { "block a", "unblock channel a me,mine" }, _server.Asked);
        Assert.Empty(blocks.Entries);
    }

    [Fact]
    public async Task What_the_server_refuses_is_not_blocked()
    {
        await _auth.SignInAsync();
        var blocks = Create();
        _server.Fails = Conflict;
        Assert.False(await blocks.BlockAsync("a", Name));
        Assert.Equal(_localizer["viewer.blocks.full"], blocks.Notice);

        _server.Fails = new CatalogException("500");
        Assert.False(await blocks.BlockAsync("a", Name));
        Assert.Equal(_localizer["viewer.blocks.failed"], blocks.Notice);
        Assert.Empty(blocks.Entries);
    }

    [Fact]
    public async Task An_undo_that_failed_can_be_tried_again()
    {
        await _auth.SignInAsync();
        var blocks = Create();
        await blocks.BlockAsync("a", Name);
        _server.Fails = new CatalogException("500");
        await blocks.UndoAsync();
        Assert.True(blocks.IsBlocked("a"));
        Assert.True(blocks.CanUndo);

        _server.Fails = null;
        await blocks.UndoAsync();
        Assert.False(blocks.IsBlocked("a"));
    }

    [Fact]
    public async Task At_sign_in_the_devices_list_goes_to_the_account()
    {
        var blocks = Create();
        await blocks.BlockAsync("a", Name);
        _server.List.Add(new BlockedEntry("user", "p"));

        await _auth.SignInAsync();

        Assert.Equal(new[] { "merge ca" }, _server.Asked);
        Assert.Equal(new[] { "a", "p" }, blocks.Entries.Select(e => e.Id));
        Assert.False(_settings.ViewerBlocks!.ContainsKey(""));
        Assert.Equal(new[] { "ca", "up" }, _settings.ViewerBlocks["u"]);
        // The question of a block on the device is over
        Assert.False(blocks.CanUndo);
    }

    [Fact]
    public async Task A_merge_that_failed_keeps_the_devices_list_for_the_next_time()
    {
        var blocks = Create();
        await blocks.BlockAsync("a", Name);
        _server.Fails = new CatalogException("offline");
        await _auth.SignInAsync();
        Assert.Equal(new[] { "ca" }, _settings.ViewerBlocks![""]);

        _server.Fails = null;
        await blocks.RefreshAsync();
        Assert.True(blocks.IsBlocked("a"));
        Assert.False(_settings.ViewerBlocks.ContainsKey(""));
    }

    [Fact]
    public async Task The_accounts_list_is_there_before_the_server_answers()
    {
        await _auth.SignInAsync();
        _settings.ViewerBlocks = new() { ["u"] = new() { "ca", "x", "up" } };
        var blocks = Create();
        Assert.Equal(new[] { ("channel", "a"), ("user", "p") }, blocks.Entries.Select(e => (e.Kind, e.Id)));

        _server.Fails = new CatalogException("offline");
        await blocks.RefreshAsync();
        Assert.Equal(2, blocks.Entries.Count);
    }

    [Fact]
    public async Task An_answer_from_before_a_block_does_not_take_it_back()
    {
        await _auth.SignInAsync();
        var blocks = Create();
        _server.Meanwhile = () => blocks.BlockAsync("a", Name);
        await blocks.RefreshAsync();
        Assert.True(blocks.IsBlocked("a"));
    }

    [Fact]
    public void A_channel_credited_on_a_video_hides_it_too()
    {
        _settings.ViewerBlocks = new() { [""] = new() { "ca" } };
        var blocks = Create();
        var item = new ViewerSearchItem("video", "v", Name, null, ChannelId: "b");
        Assert.False(blocks.Hides(item));
        Assert.True(blocks.Hides(item with { ChannelId = "a" }));
        Assert.True(blocks.Hides(new ViewerSearchItem("channel", "a", Name, null)));
        Assert.True(blocks.Hides(new Video { ChannelId = "a" }));
        Assert.False(blocks.Hides(new Video { ChannelId = "b" }));
    }

    [Fact]
    public async Task A_report_says_what_came_of_it()
    {
        await _auth.SignInAsync();
        var blocks = Create();
        Assert.Equal("studio.report.thankYou", await blocks.ReportAsync("v", "spam", new string('a', 600)));
        Assert.Equal(new[] { "report v spam 500" }, _server.Asked);
        _server.Fails = Conflict;
        Assert.Equal("studio.report.alreadyReported", await blocks.ReportAsync("v", "spam", ""));
        _server.Fails = new CatalogException("500");
        Assert.Equal("studio.report.failed", await blocks.ReportAsync("v", "spam", ""));
    }

    [Theory]
    [InlineData("en")]
    [InlineData("ar")]
    public void Every_reason_has_words(string language)
    {
        _localizer.Language = language;
        foreach (var key in ViewerBlocksViewModel.Reasons.Select(reason => "studio.report.reason." + reason)) Assert.NotEqual(key, _localizer[key]);
    }

    [Fact]
    public void The_same_person_under_another_id_keeps_their_blocks()
    {
        _settings.ViewerBlocks = new() { ["old"] = new() { "ca" } };
        Assert.True(_settings.RenameAccount("old", "new"));
        Assert.Equal(new[] { "ca" }, _settings.ViewerBlocks["new"]);
        Assert.False(_settings.RenameAccount("old", "new"));
    }

    [Fact]
    public async Task A_block_leaves_Homes_row_at_once()
    {
        var shorts = new ShortsOnly { Items = new[] { Short("1", "a"), Short("2", "b"), Short("3", "b"), Short("4", "b"), Short("5", "b") } };
        var row = new HomeShortsViewModel(shorts, _localizer, new Navigator());
        await row.LoadAsync();
        var changed = 0;
        row.Changed += () => changed++;
        var blocks = Create();
        blocks.Blocked += () => row.LeaveOut(blocks.Hides);

        await blocks.BlockAsync("a", Name);
        Assert.Equal(new[] { "2", "3", "4", "5" }, row.Cards.Select(card => card.Item.Id));
        await blocks.BlockAsync("c", Name);
        Assert.Equal(1, changed);
        await blocks.BlockAsync("b", Name);
        Assert.False(row.IsVisible);
    }

    [Fact]
    public async Task The_player_goes_on_with_the_next_one_that_is_not_blocked()
    {
        var (navigator, search, _) = Player();
        navigator.Push(new Route.PlaybackQueue(Name, new[] { Short("1", "a"), Short("2", "b"), Short("3", "a"), Short("4", "a"), Short("5", "c") }, 2, true));
        var blocks = Create();
        await blocks.BlockAsync("a", Name);

        await search.LeaveBlockedAsync((Route.PlaybackQueue)navigator.Current!, blocks.Hides);

        var queue = Assert.IsType<Route.PlaybackQueue>(navigator.Current);
        Assert.Equal(new[] { "2", "5" }, queue.Items.Select(item => item.Id));
        Assert.Equal("5", queue.VideoId);
    }

    [Fact]
    public async Task With_nothing_left_the_player_is_left()
    {
        var (navigator, search, _) = Player();
        navigator.Push(new Route.PlaybackQueue(Name, new[] { Short("1", "a") }, 0, true));
        var blocks = Create();
        await blocks.BlockAsync("a", Name);
        await search.LeaveBlockedAsync((Route.PlaybackQueue)navigator.Current!, blocks.Hides);
        Assert.IsType<Route.Home>(navigator.Current);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("ar")]
    public void A_guest_reports_on_the_website(string language)
    {
        _localizer.Language = language;
        var (_, search, browser) = Player();
        search.ReportOnSite("v 1");
        Assert.Equal($"https://site.example/{language}/report?type=video&id=v%201", browser.Opened!.AbsoluteUri);
    }

    [Fact]
    public async Task Only_reads_without_the_account_carry_the_list()
    {
        var sent = new List<string?>();
        var wire = new Wire(request =>
        {
            sent.Add(request.Headers.TryGetValues(ViewerBlocksHandler.Header, out var values) ? string.Join("|", values) : null);
            return "{}";
        });
        using var http = new HttpClient(new ViewerBlocksHandler(Api, wire) { Blocks = () => new[] { new BlockedEntry("channel", "a"), new BlockedEntry("user", "p"), new BlockedEntry("channel", "no\nheader") } });
        await http.GetAsync(new Uri(Api, "/api/videos"));
        await http.GetAsync("https://elsewhere.example/api/videos");
        await http.PostAsync(new Uri(Api, "/api/videos"), null);
        using var own = new HttpRequestMessage(HttpMethod.Get, new Uri(Api, "/api/videos")) { Headers = { { "Authorization", "Bearer token" } } };
        await http.SendAsync(own);
        Assert.Equal(new[] { "ca.up", null, null, null }, sent);

        Assert.Equal(50, ViewerBlocksHandler.Encode(Enumerable.Range(0, 80).Select(i => new BlockedEntry("channel", "x" + i))).Split('.').Length);
    }

    [Fact]
    public async Task The_calls_are_the_websites()
    {
        await _session.SignInAsync();
        var asked = new List<string>();
        var wire = new Wire(request =>
        {
            asked.Add($"{request.Method} {request.RequestUri!.PathAndQuery} {request.Headers.Authorization} {request.Content?.ReadAsStringAsync().Result}".TrimEnd());
            return request.Method == HttpMethod.Post && request.RequestUri.AbsolutePath.EndsWith("channels", StringComparison.Ordinal) ? """{"unsubscribed":["me"]}"""
                : """{"items":[{"kind":"channel","id":"a","displayName":"A","displayNameLocalized":{"ar":"أ"},"avatarUrl":"https://x.example/a.jpg"},{"kind":"user","id":"p","avatarUrl":"http://x.example/p.jpg"},{"id":"no id"}]}""";
        });
        using var http = new HttpClient(wire);
        var client = new HttpViewerBlocksClient(http, Api, _session);

        var list = await client.ListAsync(true, default);
        Assert.Equal(new[] { ("channel", "a"), ("user", "p") }, list.Select(e => (e.Kind, e.Id)));
        Assert.Equal(("أ", "https://x.example/a.jpg"), (list[0].Name!.For("ar"), list[0].AvatarUrl));
        Assert.Equal((null, null), (list[1].Name, list[1].AvatarUrl));
        Assert.Equal(new[] { "me" }, await client.BlockAsync("a", default));
        await client.UnblockAsync("channel", "a", new[] { "me", "c1" }, default);
        await client.MergeAsync(new[] { new BlockedEntry("channel", "a") }, default);
        await client.DetailsAsync(new[] { new BlockedEntry("user", "p") }, default);
        await client.ReportVideoAsync("v", "spam", " ", default);
        await client.ReportVideoAsync("v", "other", "words", default);

        Assert.Equal(new[]
        {
            "GET /api/blocked-channels?details=true Bearer token",
            """POST /api/blocked-channels Bearer token {"kind":"channel","id":"a"}""",
            "DELETE /api/blocked-channels/channel/a?resubscribe=me%2Cc1 Bearer token",
            """POST /api/blocked-channels/merge Bearer token {"items":[{"kind":"channel","id":"a"}]}""",
            """POST /api/blocked-channels/details  {"items":[{"kind":"user","id":"p"}]}""",
            """POST /api/moderation/reports Bearer token {"entityType":"video","entityId":"v","reason":"spam"}""",
            """POST /api/moderation/reports Bearer token {"entityType":"video","entityId":"v","reason":"other","description":"words"}""",
        }, asked);
    }

    [Fact]
    public async Task A_409_is_told_from_a_failure()
    {
        await _session.SignInAsync();
        using var http = new HttpClient(new Wire(_ => "{}", HttpStatusCode.Conflict));
        var client = new HttpViewerBlocksClient(http, Api, _session);
        Assert.True((await Assert.ThrowsAsync<CatalogException>(() => client.BlockAsync("a", default))).IsConflict);
        Assert.True((await Assert.ThrowsAsync<CatalogException>(() => client.ReportVideoAsync("v", "spam", null, default))).IsConflict);
    }

    private static readonly Uri Api = new("https://api.example");

    private static ViewerSearchItem Short(string id, string channel) => new("video", id, new LocalizedText(id), null, true, ChannelId: channel);

    private (Navigator, ViewerSearchViewModel, Browser) Player()
    {
        var (navigator, browser) = (new Navigator(), new Browser());
        return (navigator, new ViewerSearchViewModel(new ShortsOnly(), _settings, _store, navigator, _localizer, new Uri("https://site.example"), browser), browser);
    }

    private sealed class Browser : IBrowserLauncher
    {
        public Uri? Opened { get; private set; }
        public void Open(Uri uri) => Opened = uri;
    }

    private sealed class Wire : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, string> _answer;
        private readonly HttpStatusCode _status;
        public Wire(Func<HttpRequestMessage, string> answer, HttpStatusCode status = HttpStatusCode.OK) => (_answer, _status) = (answer, status);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(_status) { Content = new StringContent(_answer(request), Encoding.UTF8, "application/json") });
    }

    private sealed class ShortsOnly : IViewerSearchClient, IViewerCollectionsClient
    {
        public ViewerSearchItem[] Items = Array.Empty<ViewerSearchItem>();

        public Task<ViewerSearchPage> ShortsAsync(string? after, CancellationToken cancellationToken) => Task.FromResult(new ViewerSearchPage(Items, null));
        public Task<ViewerSearchPage> SearchAsync(ViewerSearchQuery query, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<ViewerSearchItem>> SuggestAsync(string text, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ViewerPlaylistPage> PlaylistAsync(string id, string? offset, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ViewerSearchPage> CollectionAsync(ViewerCollection collection, string? cursor, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ViewerChannelAbout> ChannelAboutAsync(string id, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<ViewerChannelSection>> ChannelHomeAsync(string id, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task RecordProgressAsync(string account, string id, double seconds, double duration, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
