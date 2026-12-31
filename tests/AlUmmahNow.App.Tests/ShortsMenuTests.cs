using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.Services;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Temporary;
using Xunit;

namespace AlUmmahNow.App.Tests;

/// <summary>Shorts in the side menu and the header menu (wiki AUN-FEED-RANKING, SH14, SH15 and SH19).</summary>
public class ShortsMenuTests
{
    private readonly HomeShortsTests.FakeShorts _client = new();
    private readonly Navigator _navigator = new();

    private NewestShortsViewModel Opened()
    {
        _navigator.Start(new Route.NewestShorts());
        return new NewestShortsViewModel((Route.NewestShorts)_navigator.Current, _client, _navigator, new Localizer("en"));
    }

    private ViewerDestination[] Menu(bool shortsPlayer = true)
    {
        // Nothing here asks the server
        var api = new Uri("https://api.test");
        var http = new HttpClient();
        var search = new ViewerSearchViewModel(new HttpViewerSearchClient(new HttpCatalogClient(http, api), api, http, null), new AppSettings(),
            new SettingsStore(Path.Combine(Path.GetTempPath(), "aun-" + Guid.NewGuid().ToString("n"), "settings.json")), _navigator, new Localizer("en"),
            new Uri("https://site.test/"), new NoBrowser());
        return new ViewerNavigationViewModel(_navigator, search, new HttpEventsClient(http, api), shortsPlayer).Destinations(signedIn: false).ToArray();
    }

    /// <summary>The page of all Shorts.</summary>
    private ViewerBrowsePageViewModel SeeAll(Localizer localizer)
    {
        var search = new ViewerSearchViewModel(_client, new AppSettings(),
            new SettingsStore(Path.Combine(Path.GetTempPath(), "aun-" + Guid.NewGuid().ToString("n"), "settings.json")), _navigator, localizer,
            new Uri("https://site.test/"), new NoBrowser());
        return new ViewerBrowsePageViewModel(new Route.Shorts(), _navigator, search,
            new ViewerNavigationViewModel(_navigator, search, new HttpEventsClient(new HttpClient(), new Uri("https://api.test"))), localizer, default);
    }

    [Fact]
    public void Home_Shorts_Explore_and_then_the_rest() =>
        Assert.Equal(new[] { "home", "shorts", "explore" }, Menu().Take(3).Select(item => item.Label));

    [Fact]
    public async Task Opens_the_player_at_the_newest_without_back_and_goes_on_in_the_servers_order()
    {
        _navigator.Push(new Route.Explore());
        await Opened().LoadAsync();
        var queue = Assert.IsType<Route.PlaybackQueue>(_navigator.Current);
        Assert.True(queue.IsShorts);
        Assert.Equal(("s1", "next"), (queue.VideoId, queue.Cursor));
        Assert.Equal("s2", queue.At(1).VideoId);
        Assert.False(_navigator.CanGoBack);
        Assert.Equal(new string?[] { null }, _client.Asked);
    }

    [Fact]
    public void Pressed_again_it_goes_back_to_the_newest()
    {
        _navigator.Push(new Route.PlaybackQueue(new LocalizedText("Shorts"), HomeShortsTests.Page(5).Items, 3, shorts: true));
        var shorts = Menu()[1];
        Assert.True(shorts.Selected);
        shorts.Open();
        Assert.IsType<Route.NewestShorts>(_navigator.Current);
        Assert.False(_navigator.CanGoBack);
        Assert.True(Menu()[1].Selected);
    }

    [Fact]
    public void An_app_without_the_player_keeps_the_page_of_cards()
    {
        Menu(shortsPlayer: false)[1].Open();
        Assert.IsType<Route.Shorts>(_navigator.Current);
        Assert.True(_navigator.CanGoBack);
    }

    [Fact]
    public async Task A_failure_says_so_and_trying_again_opens_the_player()
    {
        _client.Answer = _ => throw new CatalogException("HTTP 503");
        var page = Opened();
        var told = 0;
        page.Changed += () => told++;
        await page.LoadAsync();
        Assert.Equal((LoadState.Error, 1), (page.State, told));
        _client.Answer = _ => Task.FromResult(HomeShortsTests.Page(1, next: null));
        await page.LoadAsync();
        Assert.IsType<Route.PlaybackQueue>(_navigator.Current);
    }

    [Fact]
    public async Task No_shorts_at_all_is_an_empty_page()
    {
        _client.Answer = _ => Task.FromResult(HomeShortsTests.Page(0, next: null));
        var page = Opened();
        await page.LoadAsync();
        Assert.Equal(LoadState.Empty, page.State);
    }

    [Fact]
    public async Task Pages_that_hold_only_blocked_channels_are_passed()
    {
        _client.Answer = after => Task.FromResult(after == "3" ? HomeShortsTests.Page(2, next: "4") : HomeShortsTests.Page(0, next: after == null ? "1" : (int.Parse(after) + 1).ToString()));
        await Opened().LoadAsync();
        Assert.Equal("4", Assert.IsType<Route.PlaybackQueue>(_navigator.Current).Cursor);
        Assert.Equal(new[] { null, "1", "2", "3" }, _client.Asked);
    }

    [Theory]
    [InlineData(true, 5)]
    [InlineData(false, 2)]
    public async Task It_does_not_ask_without_end(bool moves, int asked)
    {
        _client.Answer = after => Task.FromResult(HomeShortsTests.Page(0, next: moves ? after + "1" : "same"));
        var page = Opened();
        await page.LoadAsync();
        Assert.Equal((LoadState.Empty, asked), (page.State, _client.Asked.Count));
    }

    [Fact]
    public async Task Only_blocked_ones_for_long_it_offers_to_go_on_from_there()
    {
        string? Next(string? after) => (int.Parse(after ?? "0") + 1).ToString();
        _client.Answer = after => Task.FromResult(HomeShortsTests.Page(after == "6" ? 2 : 0, Next(after)));
        var page = Opened();
        await page.LoadAsync();
        Assert.Equal((LoadState.Empty, true), (page.State, page.CanGoOn));
        // A failure on the way starts nothing over
        var answer = _client.Answer;
        _client.Answer = _ => throw new CatalogException("HTTP 503");
        await page.LoadAsync();
        Assert.Equal((LoadState.Error, false), (page.State, page.CanGoOn));
        _client.Answer = answer;
        await page.LoadAsync();
        Assert.Equal("7", Assert.IsType<Route.PlaybackQueue>(_navigator.Current).Cursor);
        Assert.Equal(new[] { null, "1", "2", "3", "4", "5", "5", "6" }, _client.Asked);
    }

    [Fact]
    public async Task At_the_real_end_there_is_nothing_to_go_on_to()
    {
        _client.Answer = _ => Task.FromResult(HomeShortsTests.Page(0, next: "same"));
        var page = Opened();
        await page.LoadAsync();
        Assert.False(page.CanGoOn);
    }

    [Fact]
    public async Task See_all_has_a_button_where_scrolling_would_not_ask_again()
    {
        string? Next(string? after) => (int.Parse(after ?? "0") + 1).ToString();
        _client.Answer = after => Task.FromResult(HomeShortsTests.Page(after == "6" ? 2 : 0, after == "7" ? null : Next(after)));
        var page = SeeAll(new Localizer("en"));
        await page.LoadAsync();
        Assert.Equal((0, true, false), (page.Rows.Count, page.ShowsMore, page.LoadsAtEnd));
        await page.LoadAsync();
        Assert.Equal((2, false, true), (page.Rows.Count, page.ShowsMore, page.LoadsAtEnd));
        await page.LoadAsync();
        Assert.Equal((2, false, false), (page.Rows.Count, page.ShowsMore, page.LoadsAtEnd));
    }

    [Fact]
    public async Task See_all_passes_them_too_at_the_start_and_further_on()
    {
        _client.Answer = after => Task.FromResult(after is "1" or "4" ? HomeShortsTests.Page(2, next: after == "1" ? "2" : null)
            : HomeShortsTests.Page(0, next: after == null ? "1" : (int.Parse(after) + 1).ToString()));
        var page = SeeAll(new Localizer("en"));
        await page.LoadAsync();
        Assert.Equal((2, true), (page.Rows.Count, page.HasMore));
        await page.LoadAsync();
        Assert.Equal((4, false), (page.Rows.Count, page.HasMore));
        Assert.Equal(new[] { null, "1", "2", "3", "4" }, _client.Asked);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_answer_that_comes_while_another_page_is_open_is_not_lost(bool fails)
    {
        var answer = new TaskCompletionSource<ViewerSearchPage>();
        _client.Answer = _ => answer.Task;
        var page = Opened();
        var load = page.ShownAsync();
        _navigator.Push(new Route.Settings());
        if (fails) answer.SetException(new CatalogException("HTTP 503"));
        else answer.SetResult(HomeShortsTests.Page(12));
        await load;
        _client.Answer = _ => Task.FromResult(HomeShortsTests.Page(12));
        _navigator.Back();
        Assert.Same(page.Route, _navigator.Current);
        await page.ShownAsync();
        if (fails)
        {
            // It says so, and the button asks again
            Assert.Equal(LoadState.Error, page.State);
            await page.LoadAsync();
        }

        Assert.IsType<Route.PlaybackQueue>(_navigator.Current);
    }

    [Fact]
    public async Task Drawn_again_while_it_waits_it_asks_once()
    {
        var answer = new TaskCompletionSource<ViewerSearchPage>();
        _client.Answer = _ => answer.Task;
        var page = Opened();
        var asked = new[] { page.ShownAsync(), page.ShownAsync(), page.LoadAsync() };
        answer.SetResult(HomeShortsTests.Page(12));
        await Task.WhenAll(asked);
        Assert.Single(_client.Asked);
        Assert.IsType<Route.PlaybackQueue>(_navigator.Current);
    }

    [Fact]
    public async Task The_players_heading_follows_the_language()
    {
        var localizer = new Localizer("en");
        _navigator.Start(new Route.NewestShorts());
        await new NewestShortsViewModel((Route.NewestShorts)_navigator.Current, _client, _navigator, localizer).LoadAsync();
        Follows();

        var row = new HomeShortsViewModel(_client, localizer, _navigator);
        await row.LoadAsync();
        row.Open(row.Cards[0]);
        Follows();

        var all = SeeAll(localizer);
        await all.LoadAsync();
        all.Rows[0].Open!();
        Follows();

        void Follows()
        {
            var title = Assert.IsType<Route.PlaybackQueue>(_navigator.Current).Title;
            Assert.Equal(("Shorts", new Localizer("ar")["viewer.nav.shorts"]), (title.For("en"), title.For("ar")));
        }
    }

    [Fact]
    public async Task A_late_answer_does_not_take_the_page_opened_meanwhile()
    {
        var answer = new TaskCompletionSource<ViewerSearchPage>();
        _client.Answer = _ => answer.Task;
        var load = Opened().LoadAsync();
        _navigator.Push(new Route.Explore());
        answer.SetResult(HomeShortsTests.Page(12));
        await load;
        Assert.IsType<Route.Explore>(_navigator.Current);
    }

    [Fact]
    public async Task Closing_the_small_window_leaves_home()
    {
        await Opened().LoadAsync();
        _navigator.ClosePlayback();
        Assert.IsType<Route.Home>(_navigator.Current);
    }

    private sealed class NoBrowser : IBrowserLauncher
    {
        public void Open(Uri uri) { }
    }
}
