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
        blocks.Blocked += _ => blocked++;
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
        await blocks.ReportAsync("v", "spam", new string('a', 600));
        Assert.Equal((_localizer["studio.report.thankYou"], false), (blocks.Notice, blocks.CanUndo));
        Assert.Equal(new[] { "report v spam 500" }, _server.Asked);
        _server.Fails = Conflict;
        await blocks.ReportAsync("v", "spam", "");
        Assert.Equal(_localizer["studio.report.alreadyReported"], blocks.Notice);
        _server.Fails = new CatalogException("500");
        await blocks.ReportAsync("v", "spam", "");
        Assert.Equal(_localizer["studio.report.failed"], blocks.Notice);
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
        row.Hides = blocks.Hides;
        blocks.Blocked += _ => row.LeaveOut();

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
        var blocks = search.Blocks = Create();
        await blocks.BlockAsync("a", Name);

        await search.LeaveBlockedAsync("3");

        var queue = Assert.IsType<Route.PlaybackQueue>(navigator.Current);
        Assert.Equal(new[] { "2", "5" }, queue.Items.Select(item => item.Id));
        Assert.Equal("5", queue.VideoId);
    }

    [Fact]
    public async Task With_nothing_left_the_player_is_left()
    {
        var (navigator, search, _) = Player();
        navigator.Push(new Route.PlaybackQueue(Name, new[] { Short("1", "a") }, 0, true));
        var blocks = search.Blocks = Create();
        await blocks.BlockAsync("a", Name);
        await search.LeaveBlockedAsync("1");
        Assert.IsType<Route.Home>(navigator.Current);
    }

    [Fact]
    public async Task Gone_on_before_the_answer_the_one_that_plays_stays()
    {
        await _auth.SignInAsync();
        var (navigator, search, _) = Player();
        var blocks = search.Blocks = Create();
        blocks.Blocked += video => _ = search.LeaveBlockedAsync(video);
        navigator.Push(new Route.PlaybackQueue(Name, new[] { Short("1", "a"), Short("2", "b"), Short("3", "a"), Short("4", "c") }, 0, true));
        // Next is pressed while the server is asked
        _server.Meanwhile = () => search.AdvanceAsync((Route.PlaybackQueue)navigator.Current);
        var playing = 0;
        navigator.Changed += (_, _) => playing++;

        await blocks.BlockAsync("a", Name, "1");

        var queue = Assert.IsType<Route.PlaybackQueue>(navigator.Current);
        Assert.Equal(new[] { "2", "4" }, queue.Items.Select(item => item.Id));
        // The same page, which plays on: only Next changed it
        Assert.Equal(("2", 0, 1), (queue.Items[queue.Index].Id, queue.Index, playing));
        Assert.True(await search.AdvanceAsync(queue));
        Assert.Equal("4", ((Route.PlaybackQueue)navigator.Current).VideoId);
    }

    [Fact]
    public async Task A_short_of_a_link_does_not_say_whose_it_is_and_goes_by_its_own_id()
    {
        var (navigator, search, _) = Player();
        var blocks = search.Blocks = Create();
        navigator.Push(new Route.PlaybackQueue(Name, new[] { new ViewerSearchItem("video", "1", Name, null, true), Short("2", "b") }, 0, true));
        await blocks.BlockAsync("a", Name, "1");
        await search.LeaveBlockedAsync("1");
        Assert.Equal("2", Assert.IsType<Route.PlaybackQueue>(navigator.Current).VideoId);
    }

    [Fact]
    public async Task An_answer_on_its_way_does_not_bring_a_blocked_channel_back_to_the_player()
    {
        var answer = new TaskCompletionSource<ViewerSearchPage>();
        var (navigator, search, _) = Player(new ShortsOnly { Answer = _ => answer.Task });
        var blocks = search.Blocks = Create();
        navigator.Push(new Route.PlaybackQueue(Name, new[] { Short("1", "b") }, 0, true, cursor: "more"));
        var queue = (Route.PlaybackQueue)navigator.Current;
        var more = search.PrepareAsync(queue);
        await blocks.BlockAsync("a", Name);
        answer.SetResult(new ViewerSearchPage(new[] { Short("2", "a"), Short("3", "c"), Short("4", "a") }, "next"));
        await more;
        Assert.Equal(new[] { "1", "3" }, queue.Items.Select(item => item.Id));
        Assert.Equal("next", queue.Cursor);
    }

    [Fact]
    public async Task An_answer_on_its_way_does_not_bring_it_back_to_Home()
    {
        var videos = new TaskCompletionSource<VideoPage>();
        var row = new TaskCompletionSource<ViewerSearchPage>();
        Video[] Two() => new[] { "a", "b" }.Select(channel =>
        {
            var video = FakeCatalog.Ready("of-" + channel);
            video.ChannelId = channel;
            return video;
        }).ToArray();
        foreach (var ranked in new[] { false, true })
        {
            (videos, row) = (new(), new());
            var home = new HomeViewModel(new FakeCatalog { Lists = _ => videos.Task }, _localizer, new Navigator(), ranked ? new Ranked(Two()) : null,
                new ShortsOnly { Answer = _ => row.Task });
            var blocks = home.Blocks = Create();
            var load = home.LoadAsync();
            await blocks.BlockAsync("a", Name);
            home.LeaveOut();
            videos.SetResult(new VideoPage(Two(), null));
            row.SetResult(new ViewerSearchPage(new[] { Short("1", "a"), Short("2", "b"), Short("3", "b"), Short("4", "b"), Short("5", "b") }, null));
            await load;
            Assert.Equal((LoadState.Content, ranked), (home.State, home.HasRankedRails));
            Assert.Equal("of-b", home.Featured!.Id);
            Assert.All(home.Rails, rail => Assert.Equal(new[] { "of-b" }, rail.Items.Select(card => card.Id)));
            Assert.Equal(new[] { "2", "3", "4", "5" }, home.Shorts.Cards.Select(card => card.Item.Id));
            await blocks.UndoAsync();
        }
    }

    [Fact]
    public async Task Signing_in_with_the_player_open_takes_out_what_the_account_blocked()
    {
        _server.List.Add(new BlockedEntry("channel", "a"));
        var (navigator, search, _) = Player();
        var blocks = search.Blocks = Create();
        blocks.Replaced += () => _ = search.LeaveBlockedAsync();
        navigator.Push(new Route.PlaybackQueue(Name, new[] { Short("1", "a"), Short("2", "b"), Short("3", "a"), Short("4", "c") }, 1, true));
        var open = navigator.Current;
        await _auth.SignInAsync();
        Assert.Same(open, navigator.Current);
        Assert.Equal(new[] { "2", "4" }, ((Route.PlaybackQueue)open).Items.Select(item => item.Id));
        Assert.Equal(0, ((Route.PlaybackQueue)open).Index);
    }

    [Fact]
    public async Task Two_accounts_on_one_computer_never_get_each_others_list()
    {
        var session = new Accounts();
        var auth = new AuthViewModel(session);
        var blocks = new ViewerBlocksViewModel(_server, auth, _settings, _store, _localizer);
        var sent = new List<string>();
        using var http = new HttpClient(new ViewerBlocksHandler(Api, new Wire(request =>
        {
            sent.Add(request.Headers.TryGetValues(ViewerBlocksHandler.Header, out var values) ? string.Join("|", values) : "");
            return "{}";
        })) { Blocks = () => blocks.Entries });
        Task Read() => http.GetAsync(new Uri(Api, "/api/videos"));

        session.Use("first");
        await blocks.BlockAsync("a", Name);
        await Read();
        session.Use(null);
        Assert.Empty(blocks.Entries);
        await Read();
        // The other account has its own list on the server
        _server.List.Clear();
        _server.List.Add(new BlockedEntry("channel", "b"));
        session.Use("second");
        Assert.Equal(new[] { "b" }, blocks.Entries.Select(e => e.Id));
        Assert.False(blocks.CanUndo);
        await Read();
        Assert.Equal(new[] { "ca", "", "cb" }, sent);
        Assert.DoesNotContain(_server.Asked, asked => asked.StartsWith("merge", StringComparison.Ordinal));
        Assert.Equal(new[] { "ca" }, _settings.ViewerBlocks!["first"]);
        Assert.Equal(new[] { "cb" }, _settings.ViewerBlocks["second"]);

        // Answers for the second one that come when the first is back
        _server.Meanwhile = () => { session.Use("first"); return Task.CompletedTask; };
        await blocks.RefreshAsync();
        Assert.Equal(new[] { "cb" }, _settings.ViewerBlocks["second"]);
        session.Use("second");
        _server.Meanwhile = () => { _server.List.Clear(); _server.List.Add(new BlockedEntry("channel", "a")); session.Use("first"); return Task.CompletedTask; };
        Assert.False(await blocks.BlockAsync("c", Name));
        Assert.False(blocks.IsBlocked("c"));
        Assert.DoesNotContain("cc", _settings.ViewerBlocks["first"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Players_under_the_open_page_lose_it_too(bool atSignIn)
    {
        var (navigator, search, _) = Player();
        var blocks = search.Blocks = Create();
        blocks.Blocked += video => _ = search.LeaveBlockedAsync(video);
        blocks.Replaced += () => _ = search.LeaveBlockedAsync();
        void Play(int index, params ViewerSearchItem[] items) => navigator.Push(new Route.PlaybackQueue(Name, items, index, true));
        // One that stays, one that plays the channel's own, one with nothing else, and the channel's page
        Play(1, Short("1", "a"), Short("2", "b"));
        var stays = navigator.Current;
        Play(0, Short("3", "a"), Short("4", "c"));
        Play(0, Short("5", "a"));
        navigator.Push(new Route.Channel("a"));
        var page = navigator.Current;
        if (!atSignIn) Play(0, Short("6", "a"));

        if (atSignIn)
        {
            _server.List.Add(new BlockedEntry("channel", "a"));
            await _auth.SignInAsync();
        }
        else await blocks.BlockAsync("a", Name, "6");

        // The open player had nothing else, so its page is left
        Assert.Same(page, navigator.Current);
        navigator.Back();
        Assert.Equal("4", Assert.IsType<Route.PlaybackQueue>(navigator.Current).VideoId);
        navigator.Back();
        Assert.Same(stays, navigator.Current);
        Assert.Equal(("2", 0, 1), (((Route.PlaybackQueue)stays).VideoId, ((Route.PlaybackQueue)stays).Index, ((Route.PlaybackQueue)stays).Items.Count));
        navigator.Back();
        Assert.IsType<Route.Home>(navigator.Current);
    }

    [Fact]
    public async Task The_menus_player_under_the_channel_gives_way_to_Home()
    {
        var (navigator, search, _) = Player();
        var blocks = search.Blocks = Create();
        navigator.Start(new Route.PlaybackQueue(Name, new[] { Short("1", "a") }, 0, true));
        navigator.Push(new Route.Channel("a"));
        await blocks.BlockAsync("a", Name);
        await search.LeaveBlockedAsync();
        Assert.IsType<Route.Channel>(navigator.Current);
        Assert.True(navigator.Back());
        Assert.IsType<Route.Home>(navigator.Current);
    }

    [Fact]
    public async Task A_page_opened_while_the_next_ones_are_read_does_not_keep_the_player_under_it()
    {
        var answer = new TaskCompletionSource<ViewerSearchPage>();
        var (navigator, search, _) = Player(new ShortsOnly { Answer = _ => answer.Task });
        var blocks = search.Blocks = Create();
        navigator.Push(new Route.PlaybackQueue(Name, new[] { Short("1", "a") }, 0, true, cursor: "more"));
        await blocks.BlockAsync("a", Name);
        var leaves = search.LeaveBlockedAsync("1");
        navigator.Push(new Route.Settings());
        answer.SetResult(new ViewerSearchPage(new[] { Short("2", "b") }, null));
        await leaves;
        Assert.IsType<Route.Settings>(navigator.Current);
        navigator.Back();
        Assert.Equal("2", navigator.Current is Route.PlaybackQueue queue ? queue.VideoId : null);
    }

    [Fact]
    public async Task A_playlists_own_video_plays_on_and_the_blocked_Shorts_after_it_leave()
    {
        var (navigator, search, _) = Player();
        var blocks = search.Blocks = Create();
        navigator.Push(new Route.PlaybackQueue(Name, new[] { Short("1", "a") with { IsShort = false }, Short("2", "a"), Short("3", "b") }, 0, false));
        var open = (Route.PlaybackQueue)navigator.Current;
        await blocks.BlockAsync("a", Name);
        await search.LeaveBlockedAsync();
        Assert.Same(open, navigator.Current);
        Assert.Equal(new[] { "1", "3" }, open.Items.Select(item => item.Id));
        navigator.Push(new Route.Channel("a"));
        await search.LeaveBlockedAsync();
        navigator.Back();
        Assert.Same(open, navigator.Current);
    }

    [Fact]
    public async Task A_short_of_a_link_is_known_by_its_own_page_when_the_channel_is_blocked_elsewhere()
    {
        var (navigator, search, _) = Player();
        var blocks = search.Blocks = Create();
        navigator.Push(new Route.PlaybackQueue(Name, new[] { new ViewerSearchItem("video", "1", Name, null, true), Short("2", "b") }, 0, true));
        var video = FakeCatalog.Ready("1");
        (video.IsShort, video.ChannelId) = (true, "a");
        Assert.False(search.OpensTall((Route.Watch)navigator.Current, video));
        navigator.Push(new Route.Channel("a"));
        await blocks.BlockAsync("a", Name);
        await search.LeaveBlockedAsync();
        navigator.Back();
        Assert.Equal("2", ((Route.PlaybackQueue)navigator.Current).VideoId);
    }

    [Fact]
    public async Task A_block_while_Next_waits_does_not_end_the_list()
    {
        var first = new TaskCompletionSource<ViewerSearchPage>();
        var (navigator, search, _) = Player(new ShortsOnly
        {
            Answer = after => after == "p1" ? first.Task : Task.FromResult(new ViewerSearchPage(new[] { Short("4", "c") }, null)),
        });
        var blocks = search.Blocks = Create();
        blocks.Blocked += video => _ = search.LeaveBlockedAsync(video);
        navigator.Push(new Route.PlaybackQueue(Name, new[] { Short("1", "a"), Short("2", "b") }, 1, true, cursor: "p1"));
        var next = search.AdvanceAsync((Route.PlaybackQueue)navigator.Current);
        await blocks.BlockAsync("a", Name);
        first.SetResult(new ViewerSearchPage(new[] { Short("3", "a") }, "p2"));
        Assert.True(await next);
        Assert.Equal("4", ((Route.PlaybackQueue)navigator.Current).VideoId);
    }

    [Fact]
    public async Task Only_blocked_ones_for_long_is_not_called_the_end()
    {
        var asked = 0;
        var (navigator, search, _) = Player(new ShortsOnly
        {
            Answer = _ => Task.FromResult(++asked <= 7 ? new ViewerSearchPage(new[] { Short("x" + asked, "a") }, "p" + asked) : new ViewerSearchPage(new[] { Short("2", "b") }, null)),
        });
        var blocks = search.Blocks = Create();
        await blocks.BlockAsync("a", Name);
        navigator.Push(new Route.PlaybackQueue(Name, new[] { Short("1", "b") }, 0, true, cursor: "p0"));
        var queue = (Route.PlaybackQueue)navigator.Current;
        Assert.False(await search.AdvanceAsync(queue));
        Assert.Equal((5, "viewer.queue.goOn"), (asked, search.StoppedKey(queue)));
        Assert.True(await search.AdvanceAsync(queue));
        queue = (Route.PlaybackQueue)navigator.Current;
        Assert.False(await search.AdvanceAsync(queue) && await search.AdvanceAsync(queue));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_late_merge_leaves_what_a_guest_blocked_since(bool staysOut)
    {
        var session = new Accounts();
        var blocks = new ViewerBlocksViewModel(_server, new AuthViewModel(session), _settings, _store, _localizer);
        await blocks.BlockAsync("a", Name);
        _server.Meanwhile = async () =>
        {
            session.Use(null);
            await blocks.BlockAsync("b", Name);
            if (!staysOut) session.Use("second");
        };
        session.Use("first");

        // The first went to the account that was signed in
        Assert.Contains(_server.List, entry => entry.Id == "a");
        if (staysOut)
        {
            Assert.Equal(new[] { "b" }, blocks.Entries.Select(entry => entry.Id));
            Assert.Equal(new[] { "cb" }, _settings.ViewerBlocks![""]);
        }
        else Assert.Contains(_server.List, entry => entry.Id == "b");
    }

    private sealed class Accounts : IAuthSession
    {
        public event EventHandler? AccountChanged;
        public AuthAccount? Account { get; private set; }
        public void Restore() { }
        public Task SignInAsync(CancellationToken ct = default) => Task.CompletedTask;
        public Task<string> GetAccessTokenAsync(CancellationToken ct = default) => Task.FromResult("token of " + Account!.Subject);
        public void SignOut() => Use(null);

        public void Use(string? subject)
        {
            Account = subject == null ? null : new AuthAccount(subject, subject + "@example.com");
            AccountChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private sealed class Ranked : IDiscoveryHomeClient
    {
        private readonly Video[] _videos;
        public Ranked(Video[] videos) => _videos = videos;
        public Task<IReadOnlyList<DiscoveryHomeRail>> HomeRailsAsync(string language, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<DiscoveryHomeRail>>(new[] { new DiscoveryHomeRail("k", "popular", null, new LocalizedText(""), _videos) });
    }

    /// <summary>More than the header carries: the server reads the account's own list. The header stays for a token that it does not take.</summary>
    [Fact]
    public async Task A_list_longer_than_the_header_goes_by_the_account()
    {
        var sent = new List<(string?, int)>();
        var wire = new Wire(request =>
        {
            sent.Add((request.Headers.Authorization?.ToString(), request.Headers.TryGetValues(ViewerBlocksHandler.Header, out var values) ? values.Single().Split('.').Length : 0));
            return "{}";
        });
        var (blocks, token) = (Many(50), new Func<Task<string?>>(() => Task.FromResult<string?>("token")));
        using var http = new HttpClient(new ViewerBlocksHandler(Api, wire) { Blocks = () => blocks, Token = _ => token() });
        await http.GetAsync(new Uri(Api, "/api/search?q=a"));
        blocks = Many(51);
        await http.GetAsync(new Uri(Api, "/api/search?q=a"));
        await http.GetAsync("https://elsewhere.example/api/search");
        token = () => Task.FromResult<string?>(null);
        await http.GetAsync(new Uri(Api, "/api/search?q=a"));
        token = () => throw new AuthRequiredException("Sign in required");
        await http.GetAsync(new Uri(Api, "/api/search?q=a"));
        Assert.Equal(new (string?, int)[] { (null, 50), ("Bearer token", 50), (null, 0), (null, 50), (null, 50) }, sent);

        static BlockedEntry[] Many(int count) => Enumerable.Range(0, count).Select(i => new BlockedEntry("channel", "x" + i)).ToArray();
    }

    /// <summary>The token is of no use while an app does not hand it over.</summary>
    [Theory]
    [InlineData("AlUmmahNow.Linux")]
    [InlineData("AlUmmahNow.Windows")]
    public void Both_apps_hand_the_accounts_token_to_the_reads(string app)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "AlUmmahNow.sln"))) root = root.Parent;
        Assert.NotNull(root);
        Assert.Contains("blockedOut.Token = ", File.ReadAllText(Path.Combine(root!.FullName, "src", app, "Program.cs")));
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

    private (Navigator, ViewerSearchViewModel, Browser) Player(ShortsOnly? client = null)
    {
        var (navigator, browser) = (new Navigator(), new Browser());
        return (navigator, new ViewerSearchViewModel(client ?? new ShortsOnly(), _settings, _store, navigator, _localizer, new Uri("https://site.example"), browser), browser);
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

        public Func<string?, Task<ViewerSearchPage>>? Answer;

        public Task<ViewerSearchPage> ShortsAsync(string? after, CancellationToken cancellationToken) => Answer?.Invoke(after) ?? Task.FromResult(new ViewerSearchPage(Items, null));
        public Task<ViewerSearchPage> SearchAsync(ViewerSearchQuery query, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<ViewerSearchItem>> SuggestAsync(string text, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ViewerPlaylistPage> PlaylistAsync(string id, string? offset, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ViewerSearchPage> CollectionAsync(ViewerCollection collection, string? cursor, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<ViewerChannelAbout> ChannelAboutAsync(string id, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<IReadOnlyList<ViewerChannelSection>> ChannelHomeAsync(string id, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task RecordProgressAsync(string account, string id, double seconds, double duration, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
