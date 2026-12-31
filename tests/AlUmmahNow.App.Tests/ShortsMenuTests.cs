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
