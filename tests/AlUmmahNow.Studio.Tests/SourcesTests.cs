using System.Text.Json;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Demo;
using AlUmmahNow.Studio.Posts;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

public sealed class SourcesClientTests : IDisposable
{
    private readonly FakeHttpServer _server = new();
    private readonly StudioHttpClient _http;
    private readonly StudioSourcesClient _api;

    public SourcesClientTests()
    {
        _http = new StudioHttpClient(new Uri(_server.BaseUri, "v1"), _ => Task.FromResult("tok"), "AlUmmahNowStudio/test", "en");
        _api = new StudioSourcesClient(_http);
    }

    public void Dispose()
    {
        _http.Dispose();
        _server.Dispose();
    }

    private const string Passage = """
        {"id":"6f1c2a7e-3b4d-4c5e-8f90-1a2b3c4d5e01","title":"T","url":"https://qaf.ai/passages/6f1c2a7e-3b4d-4c5e-8f90-1a2b3c4d5e01",
         "turathUrl":"https://app.turath.io/book/1727?page=2295","text":"نص","pages":[{"vol":"4","page":2295},{"vol":null,"page":null}],
         "book":{"id":"9a8b7c6d-5e4f-4a3b-9c2d-1e0f9a8b7c01","title":"Sahih Muslim","titleArabic":"صحيح مسلم"},
         "author":{"id":261,"name":"Muslim ibn al-Hajjaj","nameArabic":"مسلم بن الحجاج"}}
        """;

    [Theory]
    [InlineData("week", "studio.sources.week")]
    [InlineData("user_week", "studio.sources.userWeek")]
    [InlineData("minute", "studio.sources.minute")]
    [InlineData("Too many requests", "studio.sources.minute")]
    public async Task QafLimitsAnswerWithErrorNotCodeAndStillSayWhichLimit(string limit, string key)
    {
        // Qaf's 429: { "error": "week" | "user_week" | "minute", "retryAfter" } without a "code"
        _server.On("POST /v1/api/community/channels/c1/sources/search", 429, "{\"error\":\"" + limit + "\",\"retryAfter\":3600}");
        var limited = await Assert.ThrowsAsync<RateLimitedException>(() => _api.SearchAsync("c1", new QafSearch { Query = "patience", Locale = "en" }));
        Assert.Equal(limit, limited.Code);
        Assert.Equal(TimeSpan.FromHours(1), limited.RetryAfter);
        Assert.Equal(key, SourcePickerViewModel.ErrorKeyOf(limited));
    }

    [Fact]
    public async Task SearchSendsTheTopicAndOnlyTheFiltersChosen()
    {
        _server.On("POST /v1/api/community/channels/c1/sources/search", 200, "{\"results\":[" + Passage + "]}");
        var found = await _api.SearchAsync("c1", new QafSearch { Query = "patience", Locale = "ar", Genre = "hadith-collections", AuthorId = 261, FromYearAH = 200 });
        var passage = Assert.Single(found);
        Assert.Equal("صحيح مسلم", passage.BookTitleArabic);
        Assert.Equal(261, passage.AuthorId);
        Assert.Equal("4", passage.Pages[0].Volume);
        Assert.Equal(2295, passage.Pages[0].Page);
        Assert.Null(passage.Pages[1].Page);
        var seen = Assert.Single(_server.Requests);
        Assert.Equal("c1", seen.Headers["channelId"]);
        using var body = JsonDocument.Parse(seen.Text);
        var root = body.RootElement;
        Assert.Equal("patience", root.GetProperty("query").GetString());
        Assert.Equal("ar", root.GetProperty("locale").GetString());
        Assert.Equal(8, root.GetProperty("limit").GetInt32());
        var filters = root.GetProperty("filters");
        Assert.Equal("hadith-collections", filters.GetProperty("genres")[0].GetString());
        Assert.Equal(261, filters.GetProperty("authorIds")[0].GetInt64());
        Assert.False(filters.TryGetProperty("bookIds", out _));
        Assert.Equal(200, filters.GetProperty("deathYearAH").GetProperty("gte").GetInt64());
        Assert.False(filters.GetProperty("deathYearAH").TryGetProperty("lte", out _));
    }

    [Fact]
    public async Task ASearchWithoutFiltersSendsNone()
    {
        _server.On("POST /v1/api/community/channels/c1/sources/search", 200, """{"results":[]}""");
        Assert.Empty(await _api.SearchAsync("c1", new QafSearch { Query = "x" }));
        using var body = JsonDocument.Parse(Assert.Single(_server.Requests).Text);
        Assert.False(body.RootElement.TryGetProperty("filters", out _));
    }

    [Fact]
    public async Task CatalogReadsAuthorsAndBooks()
    {
        _server.On("GET /v1/api/community/channels/c1/sources/catalog", 200, """
            {"candidates":[{"type":"author","id":261,"label":"Muslim","deathYearAH":261,"deathInexactLabel":null},
             {"type":"book","id":"9a8b7c6d-5e4f-4a3b-9c2d-1e0f9a8b7c01","authorId":261,"authorLabel":"Muslim","label":"Sahih","deathYearAH":null,"deathInexactLabel":"3rd century"}]}
            """);
        var found = await _api.CatalogAsync("c1", QafCatalogType.Author, " muslim ", "en");
        Assert.Equal("261", found[0].Id);
        Assert.Equal(QafCatalogType.Book, found[1].Type);
        Assert.Equal("3rd century", found[1].DeathInexactLabel);
        var query = Assert.Single(_server.Requests).Query;
        Assert.Contains("type=author", query);
        Assert.Contains("query=muslim", query);
    }

    [Fact]
    public async Task APassageComesWithItsNeighboursAndFootnotes()
    {
        _server.On("GET /v1/api/community/channels/c1/sources/passages/6f1c2a7e-3b4d-4c5e-8f90-1a2b3c4d5e01", 200,
            Passage.Substring(0, Passage.LastIndexOf('}')) + ",\"before\":[" + Passage + "],\"after\":[],\"footnotes\":\"حاشية\"}");
        var context = await _api.PassageAsync("c1", "6f1c2a7e-3b4d-4c5e-8f90-1a2b3c4d5e01", "ar");
        Assert.Single(context.Before);
        Assert.Empty(context.After);
        Assert.Equal("حاشية", context.Footnotes);
        Assert.Contains("radius=2", Assert.Single(_server.Requests).Query);
    }

    [Fact]
    public async Task SourceSearchThatCannotBeAskedIsOff()
    {
        _server.On("GET /v1/api/community/channels/c1/sources", 403, """{"error":"forbidden"}""");
        Assert.False(await _api.IsEnabledAsync("c1"));
    }
}

public sealed class SourcesTests
{
    private static QafPassage Muslim(string url = "https://qaf.ai/passages/6f1c2a7e-3b4d-4c5e-8f90-1a2b3c4d5e01") => new()
    {
        Id = "p1", Url = url, TurathUrl = "https://app.turath.io/book/1727?page=2295", Text = "عجبًا لأمر المؤمن",
        Pages = new[] { new QafPage { Volume = "4", Page = 2295 } },
        BookTitle = "Sahih Muslim", BookTitleArabic = "صحيح مسلم", AuthorName = "Muslim ibn al-Hajjaj", AuthorNameArabic = "مسلم بن الحجاج",
    };

    [Fact]
    public void TheQuotationIsWrittenAsTheWebWritesIt()
    {
        // shared-types writeQafQuote, run in node on the same input
        var quote = StudioSources.WriteQuote(" عجبًا لأمر المؤمن، إن أمره كله خير (حديث) *مهم*\nسطر ", "صحيح مسلم — مسلم بن الحجاج، ج ٤، ص ٢٢٩٥",
            "https://qaf.ai/passages/6f1c2a7e-3b4d-4c5e-8f90-1a2b3c4d5e01");
        Assert.Equal("> &#32;عجبًا لأمر المؤمن، إن أمره كله خير &#40;حديث&#41; &#42;مهم&#42;&#10;سطر&#32;\n\n[صحيح مسلم — مسلم بن الحجاج، ج ٤، ص ٢٢٩٥](https://qaf.ai/passages/6f1c2a7e-3b4d-4c5e-8f90-1a2b3c4d5e01)", quote);
        Assert.Throws<ArgumentException>(() => StudioSources.WriteQuote("x", "y", "https://example.com/passages/1"));
    }

    [Theory]
    [InlineData("https://qaf.ai/passages/6f1c2a7e-3b4d-4c5e-8f90-1a2b3c4d5e01", true)]
    [InlineData("https://qaf.ai/ar/passages/6f1c2a7e-3b4d-4c5e-8f90-1a2b3c4d5e01/", true)]
    [InlineData("https://qaf.ai/passages/6f1c2a7e-3b4d-4c5e-8f90-1a2b3c4d5e01\n", false)]
    [InlineData("http://qaf.ai/passages/6f1c2a7e-3b4d-4c5e-8f90-1a2b3c4d5e01", false)]
    [InlineData("https://qaf.ai/passages/٦f1c2a7e-3b4d-4c5e-8f90-1a2b3c4d5e0", false)]
    public void OnlyAQafPassageLinkCanBeCited(string url, bool ok) => Assert.Equal(ok, StudioSources.IsPassageUrl(url));

    [Theory]
    [InlineData("en", "Sahih Muslim — Muslim ibn al-Hajjaj, vol. 4, p. 2295")]
    [InlineData("ar", "صحيح مسلم — مسلم بن الحجاج، ج ٤، ص ٢٢٩٥")]
    public void TheCitationIsInThePostsLanguage(string locale, string expected) =>
        Assert.Equal(expected, SourcePickerViewModel.Citation(Muslim(), new Localizer(locale)));

    [Theory]
    [InlineData("minute", "studio.sources.minute")]
    [InlineData("user_week", "studio.sources.userWeek")]
    [InlineData("invalid_keys", "studio.sources.invalidKey")]
    [InlineData("no_matching_books", "studio.sources.noBooks")]
    [InlineData(null, "studio.sources.unavailable")]
    public void EachRefusalSaysWhy(string? code, string key)
    {
        Assert.Equal(key, SourcePickerViewModel.ErrorKeyOf(StudioApiException.FromServer("no", 400, code)));
        Assert.Equal(code == null ? "studio.sources.minute" : key, SourcePickerViewModel.ErrorKeyOf(new RateLimitedException(TimeSpan.FromSeconds(30), code)));
    }

    [Fact]
    public async Task YearsMustBeARange()
    {
        var picker = new SourcePickerViewModel(new DemoStudioSources(), "c1", "ar", "الصبر", _ => true) { FromYear = "٣٠٠", ToYear = "200" };
        await picker.SearchAsync();
        Assert.Equal("studio.sources.invalidYears", picker.ErrorKey);
        Assert.Empty(picker.Results);
        picker.ToYear = "abc";
        await picker.SearchAsync();
        Assert.Equal("studio.sources.invalidYears", picker.ErrorKey);
        picker.FromYear = "";
        picker.ToYear = "٣٠٠";
        await picker.SearchAsync();
        Assert.Null(picker.ErrorKey);
        Assert.Equal(2, picker.Results.Count);
    }

    [Fact]
    public async Task AChosenAuthorNarrowsTheSearchAndANewNameForgetsIt()
    {
        var picker = new SourcePickerViewModel(new DemoStudioSources(), "c1", "en", "patience", _ => true);
        picker.Author.Query = "Muslim";
        await picker.LookUpAsync(picker.Author);
        Assert.Equal(2, picker.Author.Choices!.Count);
        Assert.Equal("Muslim ibn al-Hajjaj, 261", picker.ChoiceText(picker.Author.Choices[0]));
        picker.Author.Chosen = picker.Author.Choices[0];
        await picker.SearchAsync();
        Assert.Equal("مسلم بن الحجاج", Assert.Single(picker.Results).Passage.AuthorNameArabic);
        picker.Author.Query = "Bukhari";
        Assert.Null(picker.Author.Chosen);
        Assert.Null(picker.Author.Choices);
    }

    [Fact]
    public async Task ContextIsReadOnceAndToggles()
    {
        var picker = new SourcePickerViewModel(new DemoStudioSources(), "c1", "ar", "الصبر", _ => true);
        await picker.SearchAsync();
        var first = picker.Results[0];
        await picker.ToggleContextAsync(first);
        Assert.True(first.IsExpanded);
        Assert.Single(first.Context!.Before);
        await picker.ToggleContextAsync(first);
        Assert.False(first.IsExpanded);
        Assert.NotNull(first.Context);
        Assert.True(first.HasTurath);
    }

    [Fact]
    public async Task NothingFoundSaysSo()
    {
        var picker = new SourcePickerViewModel(new DemoStudioSources(), "c1", "en", "nothing here", _ => true);
        Assert.False(picker.IsEmpty);
        await picker.SearchAsync();
        Assert.True(picker.IsEmpty);
    }

    [Fact]
    public void TheTopicIsTheDraftCutTo2000()
    {
        var picker = new SourcePickerViewModel(new DemoStudioSources(), "c1", "en", "  " + new string('a', 2100), _ => true);
        Assert.Equal(StudioSources.MaxQuery, picker.Query.Length);
        Assert.False(new SourcePickerViewModel(new DemoStudioSources(), "c1", "en", "  ", _ => true).CanSearch);
    }
}

public sealed class ComposerSourcesTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    private sealed class Off : IStudioSourcesApi
    {
        public Task<bool> IsEnabledAsync(string channelId, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<IReadOnlyList<QafPassage>> SearchAsync(string channelId, QafSearch search, CancellationToken cancellationToken = default) => throw new InvalidOperationException();
        public Task<IReadOnlyList<QafCandidate>> CatalogAsync(string channelId, QafCatalogType type, string query, string locale, CancellationToken cancellationToken = default) => throw new InvalidOperationException();
        public Task<QafContext> PassageAsync(string channelId, string passageId, string locale, CancellationToken cancellationToken = default) => throw new InvalidOperationException();
    }

    private static async Task<PostComposerViewModel> ComposerAsync(IStudioSourcesApi sources)
    {
        var (shell, _, _) = await ScreensSetup.ShellAsync("owner");
        var vm = new PostsViewModel(shell, new DemoStudioPosts("en", () => T0), () => T0, () => "ar", sources);
        var composer = vm.New()!;
        await composer.CheckSourcesAsync();
        return composer;
    }

    [Fact]
    public async Task FindASourceShowsOnlyWhenSourceSearchIsOn()
    {
        var off = await ComposerAsync(new Off());
        Assert.False(off.SourcesEnabled);
        Assert.Null(off.FindSources(PostSourceField.Text));
        var on = await ComposerAsync(new DemoStudioSources());
        Assert.True(on.SourcesEnabled);
        Assert.NotNull(on.FindSources(PostSourceField.Text));
    }

    [Fact]
    public async Task TheQuotationGoesAfterTheDraftWithItsCitationInThePostsLanguage()
    {
        var c = await ComposerAsync(new DemoStudioSources());
        c.Kind = PostKind.Text;
        c.Text = "الصبر عند المصيبة  ";
        var picker = c.FindSources(PostSourceField.Text, selected: "")!;
        Assert.Equal("الصبر عند المصيبة", picker.Query);
        var inserted = false;
        picker.Inserted += (_, _) => inserted = true;
        await picker.SearchAsync();
        Assert.True(picker.Insert(picker.Results[0]));
        Assert.True(inserted);
        Assert.StartsWith("الصبر عند المصيبة\n\n> ", c.Text);
        Assert.EndsWith("[صحيح مسلم — مسلم بن الحجاج، ج ٤، ص ٢٢٩٥](https://qaf.ai/passages/6f1c2a7e-3b4d-4c5e-8f90-1a2b3c4d5e01)", c.Text);
    }

    [Fact]
    public async Task TheSelectionIsTheTopicAndAQuotationThatDoesNotFitIsRefused()
    {
        var c = await ComposerAsync(new DemoStudioSources());
        c.Kind = PostKind.Text;
        c.Text = new string('a', StudioPosts.MaxText - 20);
        var picker = c.FindSources(PostSourceField.Text, selected: "patience")!;
        Assert.Equal("patience", picker.Query);
        await picker.SearchAsync();
        Assert.False(picker.Insert(picker.Results[0]));
        Assert.Equal("studio.sources.tooLong", picker.InsertErrorKey);
        Assert.Equal(StudioPosts.MaxText - 20, c.Text.Length);
    }

    [Fact]
    public async Task AnArticleBodyTakesTheQuotationToo()
    {
        var c = await ComposerAsync(new DemoStudioSources());
        c.Kind = PostKind.Article;
        c.ArticleBody = "## الصبر";
        var picker = c.FindSources(PostSourceField.ArticleBody)!;
        Assert.Equal("## الصبر", picker.Query);
        await picker.SearchAsync();
        Assert.True(picker.Insert(picker.Results[1]));
        Assert.StartsWith("## الصبر\n\n> ", c.ArticleBody);
        Assert.Equal("", c.Text);
    }
}
