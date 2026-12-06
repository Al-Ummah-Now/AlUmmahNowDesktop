using System.Text.Json;
using System.Text.Json.Nodes;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Customization;
using AlUmmahNow.Studio.Customization.Design;
using AlUmmahNow.Studio.Demo;
using AlUmmahNow.Studio.Shell;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

public sealed class DesignClientTests : IDisposable
{
    private readonly FakeHttpServer _server = new();
    private readonly StudioHttpClient _http;
    private readonly HttpClient _public = new();
    private readonly StudioDesignClient _api;

    public DesignClientTests()
    {
        _http = new StudioHttpClient(new Uri(_server.BaseUri, "v1"), _ => Task.FromResult("tok"), "AlUmmahNowStudio/test", "en");
        _api = new StudioDesignClient(_http, _public);
    }

    public void Dispose()
    {
        _http.Dispose();
        _public.Dispose();
        _server.Dispose();
    }

    [Fact]
    public async Task TheStudioReadParsesDraftPublishedHistoryAndThemes()
    {
        _server.On("GET /v1/api/channels/c1/design/draft", 200, """
            {"success":true,"result":{"entitled":true,"upgrade":"pay","draftEtag":"\"e7\"",
              "draft":{"v":1,"themeRef":"nahas@1.0.0","modes":"dark","accent":"#1F8A70","font":"kufi",
                "layout":[{"kind":"section","id":"s-1","sectionId":"sec9"},{"kind":"block","block":{"id":"b1","type":"markdown","text":"Hi","extra":{"kept":true}}}]},
              "published":{"version":4,"publishedAt":"2026-11-01T10:00:00Z","themeRef":null,"modes":"both","accent":null,"font":"theme","layout":null},
              "job":null,
              "history":[{"version":4,"publishedAt":"2026-11-01T10:00:00Z","publishedBy":"u1"},{"version":3,"publishedAt":"2026-10-01T10:00:00Z","publishedBy":"u1"}],
              "themes":[{"ref":"lantern@1.0.0","id":"lantern","version":"1.0.0","name":{"en":"Lantern","ar":"الفانوس"},"kind":"base","builtIn":true,"css":null},
                        {"ref":"ramadan@2.1.0","id":"ramadan","version":"2.1.0","name":{"en":"Ramadan","ar":"رمضان"},"kind":"installed","builtIn":false,"css":"https://admin.example/public/themes/ramadan/2.1.0/theme.css"}]}}
            """);
        var view = await _api.DesignAsync("c1");
        Assert.Equal("c1", _server.Calls("GET /v1/api/channels/c1/design/draft").Single().Headers["channelId"]);
        Assert.True(view.Entitled);
        Assert.Equal("pay", view.Upgrade);
        Assert.Equal("\"e7\"", view.DraftEtag);
        Assert.Equal("nahas@1.0.0", view.Draft.ThemeRef);
        Assert.Equal("dark", view.Draft.Modes);
        Assert.Equal("#1f8a70", view.Draft.Accent);
        Assert.Equal("kufi", view.Draft.Font);
        Assert.Equal(2, view.Draft.Layout!.Count);
        Assert.True(view.Draft.Layout[1]["block"]!["extra"]!["kept"]!.GetValue<bool>());
        Assert.Equal(4, view.PublishedVersion);
        Assert.Null(view.Published!.ThemeRef);
        Assert.Null(view.Published.Layout);
        Assert.Equal(new[] { 4, 3 }, view.History.Select(h => h.Version));
        Assert.Equal(new DateTimeOffset(2026, 11, 1, 10, 0, 0, TimeSpan.Zero), view.History[0].PublishedAt);
        Assert.Equal(2, view.Themes.Count);
        Assert.Equal("رمضان", view.Themes[1].NameIn("ar"));
        Assert.False(view.Themes[1].BuiltIn);
    }

    [Fact]
    public async Task SavingSendsTheWholeDraftWithItsEtag()
    {
        _server.On("PUT /v1/api/channels/c1/design/draft", 200, """{"success":true,"result":{"draft":{},"etag":"\"e8\""}}""");
        var draft = new ChannelDesign { ThemeRef = null, Modes = "light", Accent = "#123456", Font = "naskh" };
        Assert.Equal("\"e8\"", await _api.SaveDraftAsync("c1", draft, "\"e7\""));
        var body = JsonDocument.Parse(_server.Calls("PUT /v1/api/channels/c1/design/draft").Single().Text).RootElement;
        Assert.Equal("\"e7\"", body.GetProperty("etag").GetString());
        var sent = body.GetProperty("draft");
        Assert.Equal(1, sent.GetProperty("v").GetInt32());
        Assert.Equal(JsonValueKind.Null, sent.GetProperty("themeRef").ValueKind);
        Assert.Equal("light", sent.GetProperty("modes").GetString());
        Assert.Equal("#123456", sent.GetProperty("accent").GetString());
        Assert.Equal("naskh", sent.GetProperty("font").GetString());
        Assert.Equal(JsonValueKind.Null, sent.GetProperty("layout").ValueKind);

        await _api.SaveDraftAsync("c1", draft, null);
        Assert.Equal(JsonValueKind.Null, JsonDocument.Parse(_server.Calls("PUT /v1/api/channels/c1/design/draft").Last().Text).RootElement.GetProperty("etag").ValueKind);
    }

    [Fact]
    public async Task ARefusedFieldIsNamed()
    {
        _server.On("PUT /v1/api/channels/c1/design/draft", 400, """{"success":false,"code":"invalid_channel_design","field":"layout.2.block.url"}""");
        var e = await Assert.ThrowsAsync<StudioApiException>(() => _api.SaveDraftAsync("c1", ChannelDesign.Default, null));
        Assert.Equal(400, e.Status);
        Assert.Equal("invalid_channel_design", e.Code);
        Assert.Equal("layout.2.block.url", e.Field);
    }

    [Fact]
    public async Task PublishRestoreAndJobsUseIdempotencyKeys()
    {
        _server.On("POST /v1/api/channels/c1/design/publish", 202, """{"success":true,"result":{"job":{"id":"j1","status":"queued","version":5}}}""");
        _server.On("POST /v1/api/channels/c1/design/restore", 202, """{"success":true,"result":{"job":{"id":"j2","status":"queued"}}}""");
        _server.On("GET /v1/api/channels/c1/design/jobs/j1", 200, """{"success":true,"result":{"job":{"id":"j1","status":"failed","error":"boom"}}}""");
        var job = await _api.PublishAsync("c1", "\"e8\"", "k-1");
        Assert.Equal(("j1", "queued", (int?)5), (job.Id, job.Status, job.Version));
        var body = JsonDocument.Parse(_server.Calls("POST /v1/api/channels/c1/design/publish").Single().Text).RootElement;
        Assert.Equal("\"e8\"", body.GetProperty("etag").GetString());
        Assert.Equal("k-1", body.GetProperty("idempotencyKey").GetString());

        Assert.Equal("j2", (await _api.RestoreAsync("c1", 3, "k-2")).Id);
        var restore = JsonDocument.Parse(_server.Calls("POST /v1/api/channels/c1/design/restore").Single().Text).RootElement;
        Assert.Equal(3, restore.GetProperty("version").GetInt32());
        Assert.Equal("k-2", restore.GetProperty("idempotencyKey").GetString());

        var failed = await _api.JobAsync("c1", "j1");
        Assert.Equal(("failed", "boom"), (failed.Status, failed.Error));
        Assert.Equal("_invalid_", StudioHttpClient.Segment("../x"));
    }

    [Theory]
    [InlineData("https://admin.example/public/themes/r/1.0.0/theme.css", "https://admin.example/public/themes/r/1.0.0/theme.json")]
    [InlineData("http://admin.example/public/themes/r/1.0.0/theme.css", null)]
    [InlineData("https://user:pw@admin.example/theme.css", null)]
    [InlineData("https://admin.example/public/themes/r/1.0.0/other.css", null)]
    [InlineData("/public/themes/r/theme.css", null)]
    public void InstalledThemesAreReadFromHttpsOnly(string css, string? expected) =>
        Assert.Equal(expected, StudioDesignClient.PackageUrl(css)?.ToString());

    [Fact]
    public void DesignsCompareByValueAndLayoutJson()
    {
        var a = new ChannelDesign { Accent = "#111111", Layout = new[] { PageBlocks.SectionEntry("s-1", "x") } };
        var b = new ChannelDesign { Accent = "#111111", Layout = new[] { PageBlocks.SectionEntry("s-1", "x") } };
        Assert.True(a.Equals(b));
        Assert.False(a.Equals(b.With(layout: null, setLayout: true)));
        Assert.False(a.Equals(b.With(accent: null, setAccent: true)));
        Assert.Equal("#111111", a.With(modes: "dark").Accent);
    }
}

public sealed class PageBlocksTests
{
    [Fact]
    public void EmptyBlocksAreTheWebEditorsStartingValues()
    {
        foreach (var type in PageBlocks.Types)
        {
            var b = PageBlocks.Empty(type, "b123");
            Assert.Equal("b123", PageBlocks.Str(b, "id"));
            Assert.Equal(type, PageBlocks.Str(b, "type"));
            Assert.NotNull(b["appearance"]);
            Assert.Equal(type == "divider", PageBlocks.IsComplete(b));
            Assert.NotEmpty(PageBlocks.StyleOptions(type));
        }

        Assert.Equal("night", PageBlocks.Str(PageBlocks.Style(PageBlocks.Empty("hero", "b1")), "tone"));
        Assert.Matches("^b[0-9a-f]{12}$", PageBlocks.NewBlockId());
        Assert.NotEqual(PageBlocks.NewBlockId(), PageBlocks.NewBlockId());
    }

    [Fact]
    public void BlocksAreCompleteWithWhatTheyNeed()
    {
        var hero = PageBlocks.Empty("hero", "b1");
        hero["subtitle"] = "Hello";
        Assert.True(PageBlocks.IsComplete(hero));
        var cta = PageBlocks.Empty("cta", "b2");
        cta["label"] = "Go";
        Assert.False(PageBlocks.IsComplete(cta));
        cta["url"] = "https://example.org";
        Assert.True(PageBlocks.IsComplete(cta));
        var faq = PageBlocks.Empty("faq", "b3");
        faq["items"] = new JsonArray(new JsonObject { ["q"] = "Why?", ["a"] = "" });
        Assert.False(PageBlocks.IsComplete(faq));
        faq["items"]![0]!["a"] = "Because.";
        Assert.True(PageBlocks.IsComplete(faq));
        var md = PageBlocks.Empty("markdown", "b4");
        md["text"] = "   ";
        Assert.False(PageBlocks.IsComplete(md));
    }

    [Fact]
    public void SnippetsAreTheBlocksOwnWordsWithoutMarkdown()
    {
        var md = PageBlocks.Empty("markdown", "b1");
        md["text"] = "## **New** _series_ `now`";
        Assert.Equal("New series now", PageBlocks.Snippet(md));
        var quote = PageBlocks.Empty("quote", "b2");
        quote["text"] = new string('x', 200);
        Assert.Equal(120, PageBlocks.Snippet(quote).Length);
        Assert.Equal("", PageBlocks.Snippet(PageBlocks.Empty("divider", "b3")));
    }

    [Theory]
    [InlineData("abc_DEF-1", null, "abc_DEF-1")]
    [InlineData("https://videos.example/en/watch?v=v123&list=p9", "video", "v123")]
    [InlineData("https://videos.example/en/playlist?list=p9", "playlist", "p9")]
    [InlineData("https://videos.example/ar/video/v77/", "video", "v77")]
    [InlineData("https://videos.example/ar/playlists/p%2D1", "playlist", "p-1")]
    [InlineData("not a link", null, null)]
    [InlineData("/video/v1", null, null)]
    [InlineData("https://videos.example/en/channel/x", null, null)]
    public void FeaturedLinksGiveTheirKindAndId(string input, string? kind, string? id)
    {
        var parsed = PageBlocks.ParseFeatured(input);
        Assert.Equal(id, parsed?.Id);
        Assert.Equal(kind, parsed?.Kind);
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("https://example.org/a?b=c", true)]
    [InlineData("HTTPS://EXAMPLE.ORG", true)]
    [InlineData("http://example.org", false)]
    [InlineData("https://", false)]
    [InlineData("https://exa mple.org", false)]
    public void LinksMustBeHttps(string url, bool ok) => Assert.Equal(ok, PageBlocks.HttpsOk(url));

    [Fact]
    public void WithoutALayoutTheSectionsShowInOrderAndNewSectionsFollowALayout()
    {
        var sections = new[]
        {
            new ChannelSection { Id = "b", Position = 1 },
            new ChannelSection { Id = "a", Position = 0 },
            new ChannelSection { Id = "c", Position = 2 },
        };
        var shown = PageBlocks.Shown(null, sections);
        Assert.Equal(new[] { "a", "b", "c" }, shown.Select(e => PageBlocks.Str(e, "sectionId")));
        Assert.Equal(new[] { "s-1", "s-2", "s-3" }, shown.Select(PageBlocks.EntryId));

        var layout = new[] { PageBlocks.SectionEntry("s-2", "c"), PageBlocks.BlockEntry(PageBlocks.Empty("cta", "b1")) };
        var withNew = PageBlocks.Shown(layout, sections);
        Assert.Equal(new[] { "s-2", "b1", "s-3", "s-4" }, withNew.Select(PageBlocks.EntryId));
        Assert.Equal(new[] { "c", "", "b", "a" }, withNew.Select(e => PageBlocks.Str(e, "sectionId")));
        Assert.Equal("s-2", PageBlocks.Str(layout[0], "id"));
    }
}

public sealed class DesignViewModelTests
{
    /// <summary>Saves run at once; the published note stays until a test lets it go.</summary>
    private static Task Delay(TimeSpan t, CancellationToken token) =>
        t == DesignViewModel.PublishedNoteTime ? Task.Delay(Timeout.Infinite, token) : Task.CompletedTask;

    private static async Task<(DesignViewModel Vm, DemoStudioDesign Demo, StudioShellViewModel Shell)> LoadAsync(string language = "en",
        Func<TimeSpan, CancellationToken, Task>? delay = null, Func<DateTimeOffset>? now = null, bool entitled = true)
    {
        var transport = new DemoTransport(DemoTransport.FeaturesOff(""), language: language);
        var shell = new StudioShellViewModel(new DemoAccounts(language), new StudioApiClient(transport), new FeaturesClient(transport));
        await shell.InitializeAsync();
        var demo = new DemoStudioDesign(language) { Entitled = entitled };
        var vm = new DesignViewModel(shell, demo, new DemoStudioLayout(language), new DemoStudioServices(language), new Localizer(language), new Uri("https://videos.qa.alummahnow.net"), delay ?? Delay, now);
        vm.IsShown = true;
        await LayoutScenes.UntilAsync(() => vm.Load == DesignLoad.Ready && (!entitled || vm.Sections != null));
        return (vm, demo, shell);
    }

    [Fact]
    public async Task LoadsTheDraftWithItsSectionsBrandColoursAndStatus()
    {
        var (vm, _, _) = await LoadAsync();
        Assert.True(vm.IsAvailable);
        Assert.True(vm.Entitled);
        Assert.Equal("#1f8a70", vm.HexInput);
        Assert.True(vm.Dirty);
        Assert.Equal("Unpublished changes", vm.Status);
        Assert.Equal(10, vm.Entries.Count);
        Assert.Equal("Hero", vm.EntryName(vm.Entries[0]));
        Assert.Equal("Start here", vm.EntryName(vm.Entries[4]));
        Assert.Equal("Latest videos", vm.EntryName(vm.Entries[3]));
        Assert.Equal(2, vm.BrandColors.Count);
        Assert.Equal(new[] { 3, 2, 1 }, vm.View!.History.Select(h => h.Version));
        Assert.False(vm.CanUndo);
        Assert.True(vm.CanPublish);
    }

    [Fact]
    public async Task ThePreviewShowsEachModeCheckedAgainstTheSitesTheme()
    {
        var (vm, _, _) = await LoadAsync();
        var preview = vm.Preview!;
        Assert.Equal(new[] { "light", "dark" }, preview.Modes.Select(m => m.Mode));
        Assert.Equal("Fawanees", preview.DerivedFor);
        Assert.All(preview.Modes, m => Assert.Equal(6, m.Checks.Count));
        Assert.All(preview.Modes.SelectMany(m => m.Checks), c => Assert.True(c.Ratio >= c.Min));
        var expected = ThemeEngine.DeriveChannelAccent(ThemeEngine.BuiltIn("fawanees")!, "#1f8a70", "both");
        Assert.Equal(expected.Tokens["dark"], preview.Modes[1].Tokens);

        vm.SetModes("dark");
        vm.SetTheme("nahas@1.0.0");
        Assert.Equal(new[] { "dark" }, vm.Preview!.Modes.Select(m => m.Mode));
        Assert.Null(vm.Preview.DerivedFor);
        Assert.Equal("4.5", vm.Ratio(4.56));
        Assert.Equal("Inter, Noto Kufi Arabic, sans-serif", vm.PreviewFont("kufi"));
        Assert.Null(vm.PreviewFont("theme"));
    }

    [Fact]
    public async Task ArabicRatiosUseOneEasternDecimal()
    {
        var (vm, _, _) = await LoadAsync("ar");
        Assert.Equal("٤٫٥", vm.Ratio(4.59));
        Assert.Equal("٧٫٠", vm.Ratio(7));
        Assert.Equal("فوانيس", vm.Preview!.DerivedFor);
        Assert.Equal("Amiri, Source Serif 4, serif", vm.PreviewFont("naskh"));
        Assert.Equal("نُقل واجهة إلى الموضع ٢ من ١٠.", Moved(vm));
    }

    private static string Moved(DesignViewModel vm)
    {
        vm.Move(0, 1);
        return vm.Announcement;
    }

    [Fact]
    public async Task ChangesAreSavedAfterAPauseAndTypingIsOneUndoStep()
    {
        var gate = new TaskCompletionSource();
        var clock = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
        var (vm, demo, _) = await LoadAsync(delay: (t, token) => t == DesignViewModel.SaveDelay ? gate.Task.WaitAsync(token) : Delay(t, token), now: () => clock);
        vm.TypeHex("#12");
        Assert.True(vm.HexError);
        Assert.Equal("#1f8a70", vm.Draft!.Accent);
        vm.TypeHex("#123456");
        Assert.Equal("#123456", vm.Draft.Accent);
        Assert.Equal(0, demo.Saves);
        Assert.True(vm.PendingSave);

        var block = vm.EditBlock(0, b => b["title"] = "One")!;
        vm.UpdateBlock(0, block, "title");
        clock = clock.AddMilliseconds(500);
        vm.UpdateBlock(0, vm.EditBlock(0, b => b["title"] = "One two")!, "title");
        clock = clock.AddSeconds(3);
        vm.UpdateBlock(0, vm.EditBlock(0, b => b["title"] = "One two three")!, "title");
        gate.SetResult();
        Assert.True(await LayoutScenes.UntilAsync(() => demo.Saves == 1 && vm.SaveState == DesignSave.Saved));
        Assert.False(vm.PendingSave);

        vm.Undo();
        Assert.Equal("One two", PageBlocks.Str(PageBlocks.BlockOf(vm.Entries[0])!, "title"));
        vm.Undo();
        Assert.Equal("Beneficial knowledge, every week", PageBlocks.Str(PageBlocks.BlockOf(vm.Entries[0])!, "title"));
        vm.Undo();
        Assert.Equal("#1f8a70", vm.Draft!.Accent);
        Assert.Equal("#1f8a70", vm.HexInput);
        Assert.False(vm.CanUndo);
    }

    [Fact]
    public async Task ADragOfThePickerIsOneUndoStep()
    {
        var clock = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);
        var (vm, _, _) = await LoadAsync(now: () => clock);
        foreach (var colour in new[] { "#202020", "#404040", "#606060" })
        {
            vm.SetAccent(colour, dragging: true);
            clock = clock.AddMilliseconds(100);
        }

        Assert.Equal("#606060", vm.Draft!.Accent);
        Assert.Equal("#606060", vm.HexInput);
        clock = clock.AddSeconds(3);
        vm.SetAccent("#C2185B");
        Assert.Equal("#c2185b", vm.Draft.Accent);
        vm.Undo();
        Assert.Equal("#606060", vm.Draft!.Accent);
        vm.Undo();
        Assert.Equal("#1f8a70", vm.Draft!.Accent);
        Assert.False(vm.CanUndo);
    }

    [Fact]
    public async Task PublishFollowsTheJobAndOffersUndoPublish()
    {
        var (vm, demo, _) = await LoadAsync();
        vm.SetFont("naskh");
        await vm.PublishAsync();
        Assert.Null(vm.PublishErrorKey);
        Assert.Equal(4, vm.View!.PublishedVersion);
        Assert.Equal("naskh", vm.Published!.Font);
        Assert.False(vm.Dirty);
        Assert.Equal("Published", vm.Status);
        Assert.True(vm.ShowPublished);
        Assert.Equal(3, vm.UndoVersion);

        await vm.UndoPublishAsync();
        Assert.False(vm.ShowPublished);
        Assert.Equal(5, vm.View!.PublishedVersion);
        Assert.Equal("theme", vm.Published!.Font);
        Assert.Equal("#1f8a70", vm.Published.Accent);
        Assert.True(demo.Saves >= 1);
    }

    [Fact]
    public async Task RestoreAsksFirst()
    {
        var (vm, _, _) = await LoadAsync();
        var asked = new List<(string, object[])>();
        vm.Confirm = (key, args) => { asked.Add((key, args)); return Task.FromResult(false); };
        await vm.RestoreAsync(1);
        Assert.Equal(3, vm.View!.PublishedVersion);
        Assert.Equal("studio.design.restoreConfirm", asked.Single().Item1);
        Assert.Equal(1, asked.Single().Item2[0]);

        vm.Confirm = (_, _) => Task.FromResult(true);
        await vm.RestoreAsync(2);
        Assert.Equal(4, vm.View!.PublishedVersion);
        Assert.Equal("nahas@1.0.0", vm.Published!.ThemeRef);
        Assert.Equal("nahas@1.0.0", vm.Draft!.ThemeRef);
        Assert.False(vm.IsPublishing);
    }

    [Fact]
    public async Task AStaleDraftSaysSoAndBlocksPublish()
    {
        var (vm, demo, _) = await LoadAsync();
        demo.ConflictNext = true;
        vm.SetModes("light");
        Assert.True(await LayoutScenes.UntilAsync(() => vm.SaveState == DesignSave.Conflict));
        Assert.False(vm.CanPublish);
        await vm.LoadAsync(true);
        Assert.Equal(DesignSave.Idle, vm.SaveState);
        Assert.True(vm.CanPublish);
    }

    [Fact]
    public async Task ARefusedFieldIsShownInTheStatus()
    {
        var (vm, _, shell) = await LoadAsync();
        var api = new RefusingDesign(new DemoStudioDesign("en"));
        var refusing = new DesignViewModel(shell, api, new DemoStudioLayout("en"), new DemoStudioServices("en"), new Localizer("en"), new Uri("https://x.example"), Delay) { IsShown = true };
        Assert.True(await LayoutScenes.UntilAsync(() => refusing.Load == DesignLoad.Ready));
        refusing.SetFont("kufi");
        Assert.True(await LayoutScenes.UntilAsync(() => refusing.SaveState == DesignSave.Failed));
        Assert.Equal("This can’t be saved: accent.", refusing.Status);
        Assert.NotNull(vm.View);
    }

    private sealed class RefusingDesign : IStudioDesignApi
    {
        private readonly IStudioDesignApi _inner;
        public RefusingDesign(IStudioDesignApi inner) => _inner = inner;
        public Task<ChannelDesignView> DesignAsync(string channelId, CancellationToken cancellationToken = default) => _inner.DesignAsync(channelId, cancellationToken);
        public Task<string> SaveDraftAsync(string channelId, ChannelDesign draft, string? etag, CancellationToken cancellationToken = default) =>
            throw StudioApiException.FromServer("PUT failed: HTTP 400", 400, "invalid_channel_design", field: "accent");
        public Task<ChannelDesignJob> PublishAsync(string channelId, string etag, string idempotencyKey, CancellationToken cancellationToken = default) => _inner.PublishAsync(channelId, etag, idempotencyKey, cancellationToken);
        public Task<ChannelDesignJob> RestoreAsync(string channelId, int version, string idempotencyKey, CancellationToken cancellationToken = default) => _inner.RestoreAsync(channelId, version, idempotencyKey, cancellationToken);
        public Task<ChannelDesignJob> JobAsync(string channelId, string jobId, CancellationToken cancellationToken = default) => _inner.JobAsync(channelId, jobId, cancellationToken);
        public Task<string?> ThemePackageAsync(string cssUrl, CancellationToken cancellationToken = default) => _inner.ThemePackageAsync(cssUrl, cancellationToken);
    }

    [Fact]
    public async Task WithoutTheEntitlementTheUpgradeIsOffered()
    {
        var (vm, _, _) = await LoadAsync(entitled: false);
        Assert.False(vm.Entitled);
        Assert.Equal("https://videos.qa.alummahnow.net/en/upgrade", vm.UpgradeUrl);
        Assert.Equal("studio.design.upsellPay", vm.UpgradeKey);
        string? opened = null;
        vm.Open = url => opened = url;
        vm.OpenUpgrade();
        Assert.Equal(vm.UpgradeUrl, opened);
        Assert.Null(vm.Sections);
    }

    [Fact]
    public async Task BlocksAreAddedDuplicatedAndRemovedSectionsOnlyMove()
    {
        var (vm, _, _) = await LoadAsync();
        vm.AddingType = "cta";
        vm.AddBlock();
        Assert.Equal(11, vm.Entries.Count);
        Assert.Equal("Call to action added.", vm.Announcement);
        Assert.Equal(PageBlocks.EntryId(vm.Entries[10]), vm.OpenEntry);
        vm.Duplicate(10);
        Assert.Equal(12, vm.Entries.Count);
        Assert.NotEqual(PageBlocks.EntryId(vm.Entries[10]), PageBlocks.EntryId(vm.Entries[11]));
        vm.Remove(1);
        Assert.Equal(12, vm.Entries.Count);
        vm.Remove(11);
        Assert.Equal("Call to action removed. Undo brings it back.", vm.Announcement);
        vm.Move(1, 0);
        Assert.Equal("s-spotlight", PageBlocks.Str(vm.Entries[0], "sectionId"));
        Assert.Contains("position 1 of 11", vm.Announcement);
        vm.Move(0, -1);
        Assert.Equal("s-spotlight", PageBlocks.Str(vm.Entries[0], "sectionId"));

        while (!vm.LayoutFull) vm.AddBlock();
        Assert.Equal(PageBlocks.MaxLayout, vm.Entries.Count);
        vm.AddBlock();
        vm.Duplicate(0);
        Assert.Equal(PageBlocks.MaxLayout, vm.Entries.Count);
    }

    [Fact]
    public void ConfirmHeadingsTakeTheVersion()
    {
        var l = new Localizer("ar");
        Assert.Equal("استعادة الإصدار ٢؟", l.Format("studio.design.restoreConfirm.heading", 2));
        Assert.Equal("Version 12", new Localizer("en").Format("studio.design.historyVersion", 12));
    }
}
