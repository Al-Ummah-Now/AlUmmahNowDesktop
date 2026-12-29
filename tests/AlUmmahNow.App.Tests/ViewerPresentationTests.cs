using AlUmmahNow.App.Demo;
using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.Services;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.CoreBridge;
using Xunit;

namespace AlUmmahNow.App.Tests;

public class ViewerPresentationTests
{
    [Theory]
    [InlineData("en", "en")]
    [InlineData("en-GB", "en")]
    [InlineData("ar", "ar")]
    [InlineData("ar-EG", "ar")]
    [InlineData("ara_SA", "ar")]
    [InlineData("AR_SA.UTF-8", "ar")]
    [InlineData("fr", "en")]
    [InlineData("fr:ar", "en")]
    [InlineData("ur", "en")]
    [InlineData("", "en")]
    [InlineData(null, "en")]
    public void Match_only_the_first_language(string? primary, string expected)
    {
        Assert.Equal(expected, AppLanguage.Resolve(new AppSettings().Language, primary));
        Assert.Equal("en", AppLanguage.Resolve("en", primary));
        Assert.Equal("ar", AppLanguage.Resolve("ar", primary));
    }

    [Fact]
    public void Settings_keep_the_choice_separate_from_the_device()
    {
        using var folder = new TemporaryFolder();
        var store = new SettingsStore(Path.Combine(folder.Path, "settings.json"));
        var settings = store.Load();
        var primary = "fr:ar";
        var l = new Localizer("en") { PrimaryLanguage = () => primary };
        Assert.Equal(new[] { "Match device (English)", "English", "العربية" }, l.LanguageLabels());
        store.Save(settings);
        primary = "ar-EG";
        Assert.Equal("Match device (Arabic)", l.LanguageLabels()[0]);
        l.Language = l.ResolveLanguage(store.Load().Language);
        Assert.True(l.IsRtl);
        Assert.Equal("١", l.Number(1));
        Assert.Equal("مطابقة الجهاز (العربية)", l.LanguageLabels()[0]);
        primary = "en";
        Assert.Equal("مطابقة الجهاز (الإنجليزية)", l.LanguageLabels()[0]);
        settings.Language = "ar";
        store.Save(settings);
        Assert.Equal("ar", l.ResolveLanguage(store.Load().Language));
    }

    [Fact]
    public void The_sign_in_screens_switch_names_the_other_language_in_its_own_script_and_a_new_start_keeps_it()
    {
        using var folder = new TemporaryFolder();
        var store = new SettingsStore(Path.Combine(folder.Path, "settings.json"));
        var l = new Localizer("en") { PrimaryLanguage = () => "en-US" };
        foreach (var (name, language, isRtl) in new[] { ("العربية", "ar", true), ("English", "en", false) })
        {
            Assert.Equal(name, l.OtherLanguageName);
            var settings = store.Load();
            settings.Language = l.OtherLanguage;
            store.Save(settings);

            l = new Localizer("en") { PrimaryLanguage = () => "en-US" };
            l.Language = l.ResolveLanguage(store.Load().Language);
            Assert.Equal(language, l.Language);
            Assert.Equal(isRtl, l.IsRtl);
        }
    }

    [Fact]
    public async Task Requests_use_the_resolved_language_after_switching()
    {
        var l = new Localizer("en") { PrimaryLanguage = () => "ar-EG" };
        using var http = new HttpClient(new ViewerLanguageHandler(l, new LocaleHandler()));
        foreach (var choice in new[] { AppLanguage.Device, "en", "ar" })
        {
            l.Language = l.ResolveLanguage(choice);
            Assert.Equal(l.Language, await http.GetStringAsync("https://site.test"));
        }
    }

    private sealed class LocaleHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var locale = Assert.Single(request.Headers.GetValues("X-App-Locale"));
            Assert.Equal(locale, Assert.Single(request.Headers.AcceptLanguage).Value);
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent(locale) });
        }
    }

    [Theory]
    [InlineData("en", "3 days ago", "1.2K views", "0 views")]
    [InlineData("ar", "قبل ٣ أيام", "١٫٢ ألف مشاهدة", "لا مشاهدات")]
    public void Viewer_cards_and_spoken_results_share_date_and_positive_views_only(string language, string date, string count, string creatorZero)
    {
        var l = new Localizer(language);
        var at = DemoClock.Now.AddDays(-3);
        var search = Search(new Client(), new Navigator(), l);
        var item = new ViewerSearchItem("video", "v", new LocalizedText("a"), null, IsShort: true, PublishedAt: at);
        Assert.Equal(l.Join(date), search.CardMetadata(item));
        Assert.Equal(l.Join(date), search.CardMetadata(item with { Views = 0 }));
        Assert.Equal(l.Join(date), new VideoCardViewModel(new Video { PublishedAt = at }, l).Stats);
        Assert.Equal(l.Join(count, date), search.CardMetadata(item with { Views = 1200 }));
        Assert.Equal(l.Join(count), search.CardMetadata(item with { Views = 1200, PublishedAt = null }));
        Assert.Empty(search.CardMetadata(item with { Views = 0, PublishedAt = null }));
        Assert.DoesNotContain(creatorZero, search.Display(item with { Views = 0 }));
        Assert.Contains(date, search.Display(item));
        Assert.Equal(creatorZero, l.Views(0));
        Assert.Equal(l.Join(l.Views(1), date), VideoCardViewModel.Metadata(l, 1, at));
    }

    [Fact]
    public async Task Empty_search_loads_bounded_explore_lists_after_showing_the_title()
    {
        var client = new Client();
        var navigator = new Navigator();
        var l = new Localizer("ar");
        var search = Search(client, navigator, l);
        var query = new ViewerSearchQuery("test", "video", "short", Date: "week", Verified: true);
        var state = new ViewerSearchResults(search, query, default);
        Assert.False(state.Empty);
        Assert.Equal(0, client.ExploreCalls);
        var task = state.LoadAsync();
        Assert.True(state.Empty);
        Assert.False(state.Loading);
        Assert.True(state.Filtered);
        Assert.Equal(new ViewerSearchQuery("test"), state.Cleared);
        Assert.Equal("لم يتم العثور على نتائج", l["viewer.search.empty"]);
        Assert.Equal("لا شيء يطابق «⁨test⁩». تحقق من الإملاء أو جرّب كلمات أخرى.", search.NoMatch(query.Text));
        l.Language = "en";
        Assert.Equal("No results found", l["viewer.search.empty"]);
        Assert.Equal("Nothing matches “⁨سلام⁩”. Check the spelling or try other words.", search.NoMatch("سلام"));
        client.Explore.SetResult(Suggestions());
        await task;
        Assert.Equal(6, state.Channels.Count);
        Assert.Equal(8, state.Topics.Count);
        search.Open(state.Channels[0]);
        Assert.Equal("0", Assert.IsType<Route.Channel>(navigator.Current).Id);
        state.Discovery.Browse(state.Topics[0]);
        Assert.Equal("0", Assert.IsType<Route.Search>(navigator.Current).Query.Category);
    }

    [Fact]
    public async Task Retry_success_and_pagination_do_not_load_suggestions()
    {
        var client = new Client { Fail = true };
        var state = new ViewerSearchResults(Search(client, new Navigator(), new Localizer("en")), new ViewerSearchQuery("q"), default);
        await state.LoadAsync();
        Assert.False(state.Empty);
        Assert.True(state.Failed);
        client.Fail = false;
        client.Page = new(Array.Empty<ViewerSearchItem>(), "next");
        await state.LoadAsync();
        Assert.False(state.Empty);
        Assert.True(state.HasMore);
        client.Page = new(Suggestions().NewChannels, null);
        await state.LoadAsync();
        Assert.False(state.Empty);
        Assert.False(state.Failed);
        Assert.Equal(0, client.ExploreCalls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Late_or_failed_discovery_never_replaces_the_empty_state(bool cancelled)
    {
        using var cancel = new CancellationTokenSource();
        var client = new Client();
        var state = new ViewerSearchResults(Search(client, new Navigator(), new Localizer("en")), new ViewerSearchQuery("q"), cancel.Token);
        var task = state.LoadAsync();
        if (cancelled) { cancel.Cancel(); client.Explore.SetResult(Suggestions()); }
        else client.Explore.SetException(new CatalogException("offline"));
        await task;
        Assert.Empty(state.Channels);
        Assert.Empty(state.Topics);
        Assert.False(state.Filtered);
        Assert.False(state.Loading);
        Assert.False(state.Failed);
    }

    private static ViewerExplorePage Suggestions() => new(
        Enumerable.Range(0, 10).Select(i => new ExploreCategory(i.ToString(), new LocalizedText("topic"), 1)).ToArray(),
        Array.Empty<ExploreRail>(),
        Enumerable.Range(0, 10).Select(i => new ViewerSearchItem("channel", i.ToString(), new LocalizedText("channel"), null)).ToArray());

    private static ViewerSearchViewModel Search(Client client, Navigator navigator, Localizer l) =>
        new(client, new AppSettings(), new SettingsStore("unused"), navigator, l, new Uri("https://site.test"), client);

    private sealed class Client : IViewerSearchClient, IViewerExploreClient, IViewerBrowseClient, IBrowserLauncher
    {
        public bool Fail;
        public int ExploreCalls;
        public ViewerSearchPage Page = new(Array.Empty<ViewerSearchItem>(), null);
        public TaskCompletionSource<ViewerExplorePage> Explore = new();
        public Task<ViewerSearchPage> SearchAsync(ViewerSearchQuery query, CancellationToken token) =>
            Fail ? throw new CatalogException("offline") : Task.FromResult(Page);
        public Task<ViewerExplorePage> ExploreAsync(string? language, CancellationToken token)
        {
            ExploreCalls++;
            return Explore.Task;
        }
        public Task<ExploreTrending> TrendingAsync(string? language, CancellationToken token) => throw new NotSupportedException();
        public Task<IReadOnlyList<ViewerSearchItem>> SuggestAsync(string text, CancellationToken token) => throw new NotSupportedException();
        public Task<ViewerChannel> ChannelAsync(string id, CancellationToken token) => throw new NotSupportedException();
        public Task<ViewerSearchPage> ChannelItemsAsync(string id, string section, string? cursor, CancellationToken token) => throw new NotSupportedException();
        public Task<ViewerSearchPage> SubscriptionsAsync(string? cursor, CancellationToken token) => throw new NotSupportedException();
        public void Open(Uri uri) => throw new NotSupportedException();
    }

    private sealed class TemporaryFolder : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory().FullName;
        public void Dispose() => Directory.Delete(Path, true);
    }
}
