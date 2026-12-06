using System.Text;
using System.Text.Json;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Analytics;
using AlUmmahNow.Studio.Demo;
using AlUmmahNow.Studio.Shell;
using AlUmmahNow.Studio.Site;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

/// <summary>Studio → Site: the client's routes, ETags and upload, the shared site rules, and the view models' web behaviour.</summary>
public sealed class StudioSiteTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
    private readonly FakeHttpServer _server = new();
    private readonly StudioHttpClient _http;
    private readonly StudioSiteClient _api;

    private const string SiteJson = """
        {"site":{"channelId":"c1","slug":"noor","status":"live","tier":"white-label","themeRef":"fawanees@1.3.0",
          "name":{"en":"Noor","ar":"نور"},"logoUrl":"https://images.alummahnow.com/l.png","faviconUrl":null,"locales":["ar","en"],
          "navigation":[{"id":"item-1","kind":"home"},{"id":"item-2","kind":"url","url":"https://t.me/noor","label":{"en":"Telegram"}}],
          "about":{"en":"About"},"home":{"pageId":"pg_about0001"},
          "seo":{"titleTemplate":"%s | Noor","description":{"ar":"وصف"},"googleVerification":"abc123"},
          "redirects":[{"from":"/old","to":"/new/"}],
          "limits":{"customDomainsMax":2,"pagesMax":20,"navigationMax":8,"platformMark":"minimal"},
          "hosts":[{"host":"noor.alummahnow.org","kind":"subdomain","primary":true},{"host":"www.noor.com","kind":"custom","primary":false}],
          "pages":[{"id":"pg_about0001","slug":"about-us","title":{"en":"About us"},"status":"published"}]},
         "etag":"e1","primaryHost":"noor.alummahnow.org","usesChannelDesign":true,
         "themes":[{"id":"fawanees","version":"1.3.0","ref":"fawanees@1.3.0","name":{"en":"Lanterns","ar":"فوانيس"}}]}
        """;

    private const string PageJson = """
        {"page":{"id":"pg_about0001","slug":"about-us","title":{"en":"About us","ar":"من نحن"},"description":{"en":"Who we are"},"status":"draft",
          "blocks":{"en":[{"id":"b1","type":"markdown","text":"Hello"},{"id":"b2","type":"videos","count":6}],"ar":[]},
          "revisions":[{"savedAt":"2026-12-01T10:00:00Z","savedBy":"u1"}]},"etag":"p7"}
        """;

    public StudioSiteTests()
    {
        _http = new StudioHttpClient(new Uri(_server.BaseUri, "v1"), _ => Task.FromResult("tok"), "AlUmmahNowStudio/test", "en");
        _api = new StudioSiteClient(_http);
    }

    public void Dispose()
    {
        _http.Dispose();
        _server.Dispose();
    }

    private static JsonElement Body(FakeHttpServer.Seen seen) => JsonDocument.Parse(seen.Text).RootElement;

    private static StudioApiException Refused(int status, string code) => StudioApiException.FromServer(code, status, code);

    // ---------------------------------------------------------------- Client

    [Fact]
    public async Task ReadsTheSiteAndAChannelWithoutOneHasNone()
    {
        _server.On("GET /v1/api/sites/channel/c1", 200, SiteJson);
        var site = await _api.SiteAsync("c1");
        Assert.NotNull(site);
        Assert.Equal("c1", Assert.Single(_server.Requests).Headers["channelId"]);
        Assert.Equal(("e1", "noor.alummahnow.org", true), (site!.Etag, site.PrimaryHost, site.UsesChannelDesign));
        var theme = Assert.Single(site.Themes);
        Assert.Equal(("fawanees@1.3.0", "فوانيس"), (theme.Ref, theme.Name("ar")));
        var v = site.Settings.Values;
        Assert.Equal(new[] { "ar", "en" }, v.Locales);
        Assert.Equal("Telegram", v.Navigation[1].LabelEn);
        Assert.Equal(("%s | Noor", "وصف", "abc123"), (v.Seo.TitleTemplate, v.Seo.DescriptionAr, v.Seo.GoogleVerification));
        Assert.Equal("/new/", Assert.Single(v.Redirects).To);
        Assert.Equal((2, 20, 8), (site.Settings.Limits.CustomDomainsMax, site.Settings.Limits.PagesMax, site.Settings.Limits.NavigationMax));
        Assert.True(site.Settings.HasCustomHost);
        Assert.Equal("About us", Assert.Single(site.Settings.Pages).Title("ar"));

        _server.On("GET /v1/api/sites/channel/c2", 404, "{\"error\":\"site_not_found\"}");
        Assert.Null(await _api.SiteAsync("c2"));
    }

    [Fact]
    public async Task SaveIsGuardedByTheETagAndSendsOnlyTheFilledLanguages()
    {
        _server.On("GET /v1/api/sites/channel/c1", 200, SiteJson);
        var site = (await _api.SiteAsync("c1"))!;
        var draft = site.Settings.Values.Copy();
        draft.NameEn = "Noor Channel";
        _server.On("PUT /v1/api/sites/channel/c1", 200, SiteJson.Replace("\"etag\":\"e1\"", "\"etag\":\"e2\""));
        var (_, etag) = await _api.SaveAsync("c1", draft, site.Etag);
        Assert.Equal("e2", etag);
        var put = _server.Requests.Last();
        Assert.Equal("\"e1\"", put.Headers["If-Match"]);
        var body = Body(put);
        Assert.Equal("Noor Channel", body.GetProperty("name").GetProperty("en").GetString());
        Assert.False(body.GetProperty("about").TryGetProperty("ar", out _));
        Assert.Equal("pg_about0001", body.GetProperty("home").GetProperty("pageId").GetString());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("faviconUrl").ValueKind);
        Assert.Equal("https://t.me/noor", body.GetProperty("navigation")[1].GetProperty("url").GetString());

        _server.On("PUT /v1/api/sites/channel/c1", 412, "{\"error\":\"changed_elsewhere\"}");
        var e = await Assert.ThrowsAsync<StudioApiException>(() => _api.SaveAsync("c1", draft, "e1"));
        Assert.Equal(412, e.Status);
        await Assert.ThrowsAsync<ArgumentException>(() => _api.SaveAsync("c1", draft, "bad\"tag"));
    }

    [Fact]
    public async Task PreviewAndUploadUseTheWebRoutes()
    {
        _server.On("POST /v1/api/sites/channel/c1/preview", 200, "{\"token\":\"t\",\"expiresAt\":\"2026-12-06T12:10:00Z\",\"url\":\"https://noor.alummahnow.org/?preview=t\"}");
        Assert.Equal("https://noor.alummahnow.org/?preview=t", await _api.PreviewAsync("c1", new SiteDraft { ThemeRef = "x@1" }));
        Assert.Equal("x@1", Body(_server.Requests.Last()).GetProperty("themeRef").GetString());
        _server.On("POST /v1/api/sites/channel/c1/preview", 200, "{\"url\":\"javascript:alert(1)\"}");
        await Assert.ThrowsAsync<StudioApiException>(() => _api.PreviewAsync("c1", null));

        _server.On("POST /v1/api/community/media/upload/images", 200, "{\"images\":[{\"url\":\"https://images.alummahnow.com/u/1.png\"}]}");
        var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3 };
        Assert.Equal("https://images.alummahnow.com/u/1.png", await _api.UploadImageAsync("c1", "my \"logo\".png", "image/png", png));
        var up = _server.Requests.Last();
        Assert.Equal("c1", up.Headers["channelId"]);
        Assert.StartsWith("multipart/form-data; boundary=", up.Headers["Content-Type"]);
        var text = Encoding.Latin1.GetString(up.Body);
        Assert.Contains("Content-Disposition: form-data; name=\"images\"; filename=\"", text);
        Assert.DoesNotContain("\"logo\"", text);
        Assert.Contains("Content-Type: image/png", text);
        Assert.Contains(Encoding.Latin1.GetString(png), text);

        _server.On("POST /v1/api/community/media/upload/images", 200, "{\"result\":{\"images\":[{\"url\":\"https://images.alummahnow.com/u/2.png\"}]}}");
        Assert.Equal("https://images.alummahnow.com/u/2.png", await _api.UploadImageAsync("c1", "a.png", "image/png", png));
        _server.On("POST /v1/api/community/media/upload/images", 200, "{\"images\":[{\"url\":\"http://x/1.png\"}]}");
        await Assert.ThrowsAsync<StudioApiException>(() => _api.UploadImageAsync("c1", "a.png", "image/png", png));
    }

    [Fact]
    public async Task PagesUseTheWebRoutesAndBodies()
    {
        _server.On("GET /v1/api/sites/channel/c1/pages", 200, "{\"pages\":[{\"id\":\"pg_about0001\",\"slug\":\"about\",\"title\":{\"ar\":\"من نحن\"},\"status\":\"published\"}],\"limit\":20}");
        var (pages, limit) = await _api.PagesAsync("c1");
        Assert.Equal(20, limit);
        Assert.Equal("من نحن", Assert.Single(pages).Title("en"));

        _server.On("POST /v1/api/sites/channel/c1/pages", 200, PageJson);
        var created = await _api.CreatePageAsync("c1", "about-us", "ar", "من نحن");
        var post = Body(_server.Requests.Last());
        Assert.Equal("about-us", post.GetProperty("slug").GetString());
        Assert.Equal("من نحن", post.GetProperty("title").GetProperty("ar").GetString());
        Assert.False(post.GetProperty("title").TryGetProperty("en", out _));
        Assert.Equal(("p7", 2, 6), (created.Etag, created.Page.Values.BlocksFor("en").Count, created.Page.Values.BlocksFor("en")[1].Count));
        Assert.Single(created.Page.Revisions);

        _server.On("PUT /v1/api/sites/channel/c1/pages/pg_about0001", 200, PageJson);
        await _api.SavePageAsync("c1", "pg_about0001", created.Page.Values, "published", "p7");
        var put = _server.Requests.Last();
        Assert.Equal("\"p7\"", put.Headers["If-Match"]);
        var body = Body(put);
        Assert.Equal("published", body.GetProperty("status").GetString());
        var block = body.GetProperty("blocks").GetProperty("en")[1];
        Assert.Equal("videos", block.GetProperty("type").GetString());
        Assert.Equal(6, block.GetProperty("count").GetInt32());
        Assert.False(block.TryGetProperty("text", out _));

        _server.On("POST /v1/api/sites/channel/c1/pages/pg_about0001/restore", 200, PageJson);
        await _api.RestorePageAsync("c1", "pg_about0001", 0);
        Assert.Equal(0, Body(_server.Requests.Last()).GetProperty("index").GetInt32());

        _server.On("DELETE /v1/api/sites/channel/c1/pages/pg_about0001", 200, "{\"pages\":[]}");
        Assert.Empty(await _api.DeletePageAsync("c1", "pg_about0001"));
    }

    [Fact]
    public async Task DomainsGoThroughTheVideosApiWithTheirOwnRoutes()
    {
        const string domain = "{\"host\":\"www.noor.com\",\"status\":\"waiting_dns\",\"records\":[{\"type\":\"CNAME\",\"name\":\"www\",\"value\":\"sites.alummahnow.com\",\"purpose\":\"traffic\"}],\"checkedAt\":null,\"error\":null}";
        _server.On("GET /v1/api/sites/channel/c1/domains", 200, "{\"result\":{\"domains\":[" + domain + "],\"hosts\":[{\"host\":\"noor.alummahnow.org\",\"kind\":\"subdomain\",\"primary\":true}],\"primaryHost\":\"noor.alummahnow.org\",\"limit\":2}}");
        var view = await _api.DomainsAsync("c1");
        Assert.True(view.HasPending);
        Assert.Equal(("www", "traffic"), (view.Domains[0].Records[0].Name, view.Domains[0].Records[0].Purpose));
        Assert.Equal(2, view.Limit);

        _server.On("POST /v1/api/sites/channel/c1/domains", 200, "{\"domain\":" + domain + "}");
        await _api.AddDomainAsync("c1", "  www.noor.com ");
        Assert.Equal("www.noor.com", Body(_server.Requests.Last()).GetProperty("host").GetString());

        _server.On("POST /v1/api/sites/channel/c1/domains/www.noor.com/refresh", 200, "{\"domain\":" + domain + "}");
        await _api.RefreshDomainAsync("c1", "WWW.Noor.com");
        Assert.Single(_server.Calls("POST /v1/api/sites/channel/c1/domains/www.noor.com/refresh"));

        _server.On("PUT /v1/api/sites/channel/c1/primary", 200, "{\"domains\":[],\"hosts\":[],\"primaryHost\":\"www.noor.com\",\"limit\":2}");
        Assert.Equal("www.noor.com", (await _api.MakePrimaryAsync("c1", "www.noor.com")).PrimaryHost);
        Assert.Equal("www.noor.com", Body(_server.Requests.Last()).GetProperty("host").GetString());

        _server.On("DELETE /v1/api/sites/channel/c1/domains/www.noor.com", 200, "{\"domains\":[],\"hosts\":[],\"primaryHost\":null,\"limit\":2}");
        Assert.Empty((await _api.RemoveDomainAsync("c1", "www.noor.com")).Domains);

        _server.On("GET /v1/api/sites/channel/c1/domains", 404, "{\"error\":\"feature_off\"}");
        var off = await Assert.ThrowsAsync<StudioApiException>(() => _api.DomainsAsync("c1"));
        Assert.Equal("feature_off", off.Code);
    }

    // ---------------------------------------------------------------- Rules

    [Fact]
    public void TheSharedRulesMatchTheWeb()
    {
        Assert.Equal("eid-programme", SiteRules.SuggestSlug("Eid Programme!"));
        Assert.Equal("cafe-du-monde", SiteRules.SuggestSlug("Café du Monde"));
        Assert.Equal("", SiteRules.SuggestSlug("برنامج العيد"));
        Assert.Equal("AbC123_-xyz", SiteRules.VideoIdFrom("https://alummahnow.com/en/watch?v=AbC123_-xyz"));
        Assert.Equal("v1", SiteRules.VideoIdFrom(" v1 "));
        Assert.True(SiteRules.IsApex("example.com"));
        Assert.False(SiteRules.IsApex("www.example.com"));
        Assert.Equal("qa-sites.alummahnow.com", SiteRules.TestDomainSuffix("qa"));
        Assert.Equal("stage-sites.alummahnow.com", SiteRules.TestDomainSuffix("stage"));
        Assert.Null(SiteRules.TestDomainSuffix("prod"));
        Assert.Equal("image/webp", SiteRules.ImageType("a.WEBP"));
        Assert.Null(SiteRules.ImageType("a.svg"));
        Assert.Equal(12, SiteRules.CountMax("posts"));
        Assert.Equal(24, SiteRules.CountMax("videos"));

        var list = new List<SiteBlock> { new() { Id = "b2", Type = "divider" } };
        var block = SiteRules.NewBlock("cta", list);
        Assert.Equal(("b3", "/", ""), (block.Id, block.Href, block.Label));
        Assert.Equal(6, SiteRules.NewBlock("videos", list).Count);
        Assert.Equal("item-2", SiteRules.NewNavId(new[] { new SiteNavItem { Id = "item-1" } }));

        var limits = new SiteLimits { NavigationMax = 8 };
        var themes = new[] { "fawanees@1.3.0" };
        var ok = new SiteDraft { ThemeRef = "fawanees@1.3.0" };
        Assert.Null(SiteRules.SettingsProblem(ok, limits, themes));
        Assert.Equal("theme_not_available", SiteRules.SettingsProblem(new SiteDraft { ThemeRef = "gone@1" }, limits, themes));
        var noLang = ok.Copy();
        noLang.Locales.Clear();
        Assert.Equal("locales_invalid", SiteRules.SettingsProblem(noLang, limits, themes));
        var link = ok.Copy();
        link.Navigation.Add(new SiteNavItem { Id = "item-1", Kind = "url", Url = "http://x.com", LabelEn = "X" });
        Assert.Equal("navigation_invalid", SiteRules.SettingsProblem(link, limits, themes));
        var seo = ok.Copy();
        seo.Seo.TitleTemplate = "No placeholder";
        Assert.Equal("seo_invalid", SiteRules.SettingsProblem(seo, limits, themes));
        var redirect = ok.Copy();
        redirect.Redirects.Add(new SiteRedirect { From = "/", To = "/x" });
        Assert.Equal("redirects_invalid", SiteRules.SettingsProblem(redirect, limits, themes));

        Assert.Equal("slug_invalid", SiteRules.PageProblem(new SitePageDraft { Slug = "a--b" }));
        Assert.Equal("slug_reserved", SiteRules.PageProblem(new SitePageDraft { Slug = "videos" }));
        var page = new SitePageDraft { Slug = "who-we-are" };
        page.BlocksFor("en").Add(new SiteBlock { Id = "b1", Type = "image", Url = "https://images.alummahnow.com/a.png", Alt = "" });
        Assert.Null(SiteRules.PageProblem(page));
        page.BlocksFor("en").Add(new SiteBlock { Id = "b2", Type = "cta", Label = "Go", Href = "javascript:x" });
        Assert.Equal("blocks_invalid", SiteRules.PageProblem(page));
    }

    // ---------------------------------------------------------------- View models

    private sealed class Api : IStudioSiteApi
    {
        public Api(DemoStudioSite demo) => Demo = demo;

        public DemoStudioSite Demo { get; }
        public Func<Exception?> DomainsFail { get; set; } = () => null;
        public int Refreshes { get; private set; }
        public SiteDraft? Previewed { get; private set; }

        public Task<StudioSite?> SiteAsync(string channelId, CancellationToken ct = default) => Demo.SiteAsync(channelId, ct);
        public Task<(SiteSettings Site, string Etag)> SaveAsync(string channelId, SiteDraft draft, string etag, CancellationToken ct = default) => Demo.SaveAsync(channelId, draft, etag, ct);

        public Task<string> PreviewAsync(string channelId, SiteDraft? draft, CancellationToken ct = default)
        {
            Previewed = draft;
            return Demo.PreviewAsync(channelId, draft, ct);
        }

        public Task<string> UploadImageAsync(string channelId, string fileName, string fileType, byte[] bytes, CancellationToken ct = default) => Demo.UploadImageAsync(channelId, fileName, fileType, bytes, ct);
        public Task<(IReadOnlyList<SitePageSummary> Pages, int Limit)> PagesAsync(string channelId, CancellationToken ct = default) => Demo.PagesAsync(channelId, ct);
        public Task<SitePageResult> CreatePageAsync(string channelId, string slug, string lang, string title, CancellationToken ct = default) => Demo.CreatePageAsync(channelId, slug, lang, title, ct);
        public Task<SitePageResult> PageAsync(string channelId, string pageId, CancellationToken ct = default) => Demo.PageAsync(channelId, pageId, ct);
        public Task<SitePageResult> SavePageAsync(string channelId, string pageId, SitePageDraft draft, string? status, string etag, CancellationToken ct = default) => Demo.SavePageAsync(channelId, pageId, draft, status, etag, ct);
        public Task<SitePageResult> RestorePageAsync(string channelId, string pageId, int index, CancellationToken ct = default) => Demo.RestorePageAsync(channelId, pageId, index, ct);
        public Task<IReadOnlyList<SitePageSummary>> DeletePageAsync(string channelId, string pageId, CancellationToken ct = default) => Demo.DeletePageAsync(channelId, pageId, ct);

        public Task<SiteDomainsView> DomainsAsync(string channelId, CancellationToken ct = default) =>
            DomainsFail() is { } e ? Task.FromException<SiteDomainsView>(e) : Demo.DomainsAsync(channelId, ct);

        public Task<SiteDomain> AddDomainAsync(string channelId, string host, CancellationToken ct = default) => Demo.AddDomainAsync(channelId, host, ct);

        public Task<SiteDomain> RefreshDomainAsync(string channelId, string host, CancellationToken ct = default)
        {
            Refreshes++;
            return Demo.RefreshDomainAsync(channelId, host, ct);
        }

        public Task<SiteDomainsView> RemoveDomainAsync(string channelId, string host, CancellationToken ct = default) => Demo.RemoveDomainAsync(channelId, host, ct);
        public Task<SiteDomainsView> MakePrimaryAsync(string channelId, string host, CancellationToken ct = default) => Demo.MakePrimaryAsync(channelId, host, ct);
    }

    /// <summary>The 30-second wait: each one waits for <see cref="Release"/>.</summary>
    private sealed class Gate
    {
        private TaskCompletionSource _next = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Waits { get; private set; }

        public async Task WaitAsync(TimeSpan delay, CancellationToken ct)
        {
            Waits++;
            var next = _next;
            using (ct.Register(() => next.TrySetCanceled()))
            {
                await next.Task;
            }
        }

        public void Release()
        {
            var done = _next;
            _next = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            done.TrySetResult();
        }
    }

    private sealed record Setup(StudioShellViewModel Shell, StudioPages Pages, SiteViewModel Vm, Api Api, List<string> Opened, List<string> Asked);

    private static async Task<Setup> CreateAsync(string language = "en", string featuresOff = "", Gate? gate = null, bool confirm = true)
    {
        var demo = new DemoTransport(DemoTransport.FeaturesOff(featuresOff), language: language);
        var client = new StudioApiClient(demo);
        var shell = new StudioShellViewModel(new DemoAccounts(language), client, new FeaturesClient(demo));
        var pages = new StudioPages(shell, new AnalyticsViewModel(shell, client), StudioPages.Site);
        var api = new Api(new DemoStudioSite(language, () => Now));
        var opened = new List<string>();
        var asked = new List<string>();
        // Without a gate the 30-second wait never ends: a wait that ended at once would check pending domains without stop
        var vm = new SiteViewModel(shell, api, "qa", gate != null ? gate.WaitAsync : (_, ct) => Task.Delay(Timeout.Infinite, ct))
        {
            Language = () => language,
            OpenUrl = opened.Add,
            Confirm = (key, _) =>
            {
                asked.Add(key);
                return Task.FromResult(confirm);
            },
            ReadFile = path => path.EndsWith("big.png", StringComparison.Ordinal) ? new byte[SiteRules.ImageMaxBytes + 1] : new byte[] { 1, 2, 3 },
        };
        pages.Watch(vm);
        await shell.InitializeAsync();
        await Until(() => vm.HasSite && vm.PagesLoaded && !vm.IsLoading && (featuresOff.Contains("siteDomains") || vm.Domains != null));
        return new Setup(shell, pages, vm, api, opened, asked);
    }

    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 300 && !done(); i++) await Task.Delay(10);
        Assert.True(done());
    }

    [Fact]
    public async Task SiteShowsOnlyForAChannelWithASiteAndItsChecklist()
    {
        var s = await CreateAsync("ar");
        Assert.True(s.Pages.IsVisible(StudioPages.Site));
        Assert.Equal(StudioPages.Site, s.Pages.Current);
        Assert.True(s.Vm.IsLive);
        Assert.Equal("https://noor.qa.alummahnow.org/ar/", s.Vm.LiveUrl);
        Assert.Equal("studio.site.statusLive", s.Vm.StatusKey);
        Assert.Equal(5, s.Vm.Checklist.Count);
        Assert.All(s.Vm.Checklist, c => Assert.True(c.Done));
        Assert.Equal(3, s.Vm.Pages.Count);
        Assert.True(s.Vm.ShowsDomains);
        Assert.False(s.Vm.IsDirty);
        Assert.False(s.Vm.CanSave);
        s.Vm.OpenSite();
        Assert.Equal("https://noor.qa.alummahnow.org/ar/", Assert.Single(s.Opened));

        // The second demo channel has no site: the page leaves the sidebar
        s.Shell.SelectChannel(s.Shell.Channels.First(c => c.Id == "demo-c2"));
        await Until(() => !s.Vm.IsLoading);
        Assert.False(s.Vm.HasSite);
        Assert.False(s.Pages.IsVisible(StudioPages.Site));
    }

    [Fact]
    public async Task EditingSavesWithTheETagAndAConflictAsksToReload()
    {
        var s = await CreateAsync();
        var vm = s.Vm;
        vm.SetName("en", "Noor TV");
        Assert.True(vm.IsDirty);
        Assert.True(vm.CanSave);
        var version = vm.DraftVersion;
        vm.AddNav();
        Assert.Equal(version + 1, vm.DraftVersion);
        Assert.Equal("item-5", vm.Draft.Navigation.Last().Id);
        vm.SetNavKind(4, "url");
        Assert.Equal("navigation_invalid", vm.Problem);
        Assert.False(vm.CanSave);
        vm.SetNavLabel(4, "en", "Site");
        vm.SetNavUrl(4, "https://example.com");
        Assert.Null(vm.Problem);
        vm.MoveNav(4, -1);
        Assert.Equal("url", vm.Draft.Navigation[3].Kind);
        vm.SetSeoTitle("No placeholder");
        Assert.Equal("seo_invalid", vm.Problem);
        Assert.Equal("studio.site.errors.seo_invalid", vm.ProblemKey(vm.Problem!));
        vm.SetSeoTitle("%s | Noor TV");
        vm.SetVerification("bing", "  ");
        Assert.Null(vm.Draft.Seo.BingVerification);

        await vm.SaveAsync();
        Assert.Equal("studio.site.saved", vm.Notice!.Key);
        Assert.False(vm.IsDirty);
        Assert.Equal("Noor TV", vm.Saved!.Values.NameEn);

        // Someone else saved meanwhile
        await s.Api.Demo.SaveAsync(DemoStudioSite.ChannelId, vm.Saved.Values.Copy(), vm.Site!.Etag);
        vm.SetAbout("en", "Changed here");
        await vm.SaveAsync();
        Assert.True(vm.Notice!.Conflict);
        Assert.Equal("studio.site.conflict", vm.Notice.Key);
        Assert.True(vm.IsDirty);
        await vm.LoadAsync();
        Assert.False(vm.IsDirty);
    }

    [Fact]
    public async Task PreviewOpensTheUnsavedSettingsInTheBrowser()
    {
        var s = await CreateAsync();
        s.Vm.SetName("en", "Unsaved");
        await s.Vm.PreviewAsync();
        Assert.Equal("Unsaved", s.Api.Previewed!.NameEn);
        Assert.Contains("preview=", Assert.Single(s.Opened));
        Assert.Equal("studio.site.previewOpened", s.Vm.Notice!.Key);
        Assert.True(s.Vm.IsDirty);
    }

    [Fact]
    public async Task ImagesAreCheckedBeforeTheyAreSent()
    {
        var s = await CreateAsync();
        await s.Vm.UploadImageAsync("favicon", "/tmp/icon.svg");
        Assert.Equal("studio.site.errors.image_url_invalid", s.Vm.Notice!.Key);
        await s.Vm.UploadImageAsync("favicon", "/tmp/big.png");
        Assert.Equal("studio.site.imageTooLarge", s.Vm.Notice!.Key);
        await s.Vm.UploadImageAsync("favicon", "/tmp/icon.png");
        Assert.EndsWith("upload-1.png", s.Vm.Draft.FaviconUrl);
        Assert.Null(s.Vm.Busy);
        s.Vm.RemoveImage("logo");
        Assert.Null(s.Vm.Draft.LogoUrl);
        Assert.True(s.Vm.IsDirty);
    }

    [Fact]
    public async Task NewPageSuggestsItsAddressAndOpensTheEditor()
    {
        var s = await CreateAsync();
        var vm = s.Vm;
        Assert.True(vm.ShowsNewPage);
        vm.NewPageTitle = "Eid Programme";
        Assert.Equal("eid-programme", vm.NewPageSlug);
        vm.TypeNewPageSlug("Eid-2026");
        vm.NewPageTitle = "Eid programme for families";
        Assert.Equal("eid-2026", vm.NewPageSlug);
        await vm.CreatePageAsync();
        Assert.NotNull(vm.Editor);
        Assert.Equal("eid-2026", vm.Editor!.Draft.Slug);
        Assert.Equal("", vm.NewPageTitle);
        Assert.Equal(4, vm.Pages.Count);

        vm.CloseEditor();
        await Until(() => vm.Editor == null && !vm.IsLoading && vm.PagesLoaded);
        vm.NewPageTitle = "About again";
        vm.TypeNewPageSlug("about-us");
        await vm.CreatePageAsync();
        Assert.Null(vm.Editor);
        Assert.Equal("studio.site.pages.errors.slug_taken", vm.PagesNotice!.Key);
    }

    [Fact]
    public async Task ThePageEditorSavesPublishesRestoresAndDeletes()
    {
        var s = await CreateAsync();
        var vm = s.Vm;
        await vm.OpenPageAsync("pg_ramadan01");
        var ed = vm.Editor!;
        Assert.Equal(new[] { "ar", "en" }, ed.Locales);
        Assert.Equal("en", ed.Tab);
        Assert.False(ed.IsPublished);
        Assert.False(ed.CanSave);

        ed.AddType = "image";
        ed.AddBlock();
        Assert.Equal("blocks_invalid", ed.Problem);
        await ed.UploadImageAsync(1, "/tmp/photo.jpg");
        Assert.EndsWith("upload-1.jpg", ed.Blocks[1].Url);
        Assert.Null(ed.Problem);
        ed.AddType = "video";
        ed.AddBlock();
        ed.SetVideo(2, "https://alummahnow.com/en/watch?v=AbC123");
        Assert.Equal("AbC123", ed.Blocks[2].VideoId);
        ed.AddType = "posts";
        ed.AddBlock();
        ed.SetCount(3, 99);
        Assert.Equal(12, ed.Blocks[3].Count);
        ed.MoveBlock(3, -1);
        Assert.Equal("posts", ed.Blocks[2].Type);
        ed.RemoveBlock(2);
        Assert.Equal(3, ed.Blocks.Count);
        ed.Tab = "ar";
        Assert.Single(ed.Blocks);
        ed.SetTitle("ar", "جدول رمضان المبارك");
        Assert.True(ed.CanSave);

        await ed.SaveAsync();
        Assert.Equal("studio.site.pages.saved", ed.Notice!.Key);
        Assert.False(ed.IsDirty);
        Assert.Single(ed.Page.Revisions);

        await ed.TogglePublishAsync();
        Assert.True(ed.IsPublished);

        await ed.PreviewAsync();
        Assert.StartsWith("https://noor.qa.alummahnow.org/ar/ramadan-timetable/?preview=", Assert.Single(s.Opened));

        await ed.RestoreAsync(0);
        Assert.Equal(3, ed.Page.Revisions.Count);

        ed.SetSlug("Videos");
        Assert.Equal("slug_reserved", ed.Problem);
        Assert.False(ed.CanSave);
        Assert.False(ed.CanPublish);
        ed.SetSlug("ramadan-timetable");

        await ed.DeleteAsync();
        Assert.Equal("studio.site.pages.deleteConfirm", Assert.Single(s.Asked));
        Assert.Null(vm.Editor);
        await Until(() => vm.PagesLoaded && vm.Pages.Count == 2 && !vm.IsLoading);
    }

    [Fact]
    public async Task AnEditorSaveAfterSomeoneElseIsRefused()
    {
        var s = await CreateAsync();
        await s.Vm.OpenPageAsync("pg_contact01");
        var ed = s.Vm.Editor!;
        var other = await s.Api.Demo.PageAsync(DemoStudioSite.ChannelId, "pg_contact01");
        await s.Api.Demo.SavePageAsync(DemoStudioSite.ChannelId, "pg_contact01", other.Page.Values, null, other.Etag);
        ed.SetTitle("en", "Contact us");
        await ed.SaveAsync();
        Assert.Equal("studio.site.pages.errors.changed_elsewhere", ed.Notice!.Key);
    }

    [Fact]
    public async Task DomainsAddCheckMakeMainAndRemoveAsOnTheWeb()
    {
        var gate = new Gate();
        var s = await CreateAsync(gate: gate);
        var vm = s.Vm;
        Assert.True(vm.Domains!.HasPending);
        Assert.Equal(2, vm.Domains.Limit);

        // A domain waiting for DNS is checked again every 30 s, only while Site is on screen
        await Until(() => gate.Waits >= 1);
        vm.IsShown = false;
        gate.Release();
        await Until(() => gate.Waits >= 2);
        Assert.Equal(0, s.Api.Refreshes);
        vm.IsShown = true;
        gate.Release();
        await Until(() => s.Api.Refreshes == 1);

        await vm.RefreshDomainAsync("www.noor-demo.qa-sites.alummahnow.com");
        Assert.Equal(Now, vm.Domains!.Domains[1].CheckedAt);
        Assert.Null(vm.Busy);

        vm.DomainHost = "www.example.com";
        Assert.False(vm.CanAddDomain); // the plan's two are taken
        await vm.RemoveDomainAsync("www.noor-demo.qa-sites.alummahnow.com");
        Assert.Equal("studio.site.domains.removeConfirm", Assert.Single(s.Asked));
        Assert.Single(vm.Domains!.Domains);
        Assert.True(vm.CanAddDomain);
        await vm.AddDomainAsync();
        Assert.Equal("studio.site.domains.errors.domain_test_only", vm.DomainsNotice!.Key);
        Assert.Equal("qa-sites.alummahnow.com", Assert.Single(vm.DomainsNotice.Args));
        vm.DomainHost = "shop.qa-sites.alummahnow.com";
        await vm.AddDomainAsync();
        Assert.Equal("", vm.DomainHost);
        Assert.Equal(2, vm.Domains!.Domains.Count);

        await vm.MakePrimaryAsync("shop.qa-sites.alummahnow.com");
        Assert.Equal("studio.site.domains.errors.host_not_live", vm.DomainsNotice!.Key);
        await vm.MakePrimaryAsync("noor-studio.qa-sites.alummahnow.com");
        Assert.Equal("noor-studio.qa-sites.alummahnow.com", vm.Domains!.PrimaryHost);

        vm.Copy("sites.qa.alummahnow.com", "r-1-v");
        Assert.Equal("r-1-v", vm.CopiedId);
        gate.Release();
        await Until(() => vm.CopiedId == null);
    }

    [Fact]
    public async Task DomainsHideWhenTheFeatureIsOffOrTheApiSaysSo()
    {
        var off = await CreateAsync(featuresOff: "siteDomains");
        Assert.False(off.Vm.ShowsDomains);
        Assert.Null(off.Vm.Domains);

        var demo = new DemoTransport(language: "en");
        var client = new StudioApiClient(demo);
        var shell = new StudioShellViewModel(new DemoAccounts("en"), client, new FeaturesClient(demo));
        var api = new Api(new DemoStudioSite("en", () => Now)) { DomainsFail = () => Refused(404, "feature_off") };
        var vm = new SiteViewModel(shell, api, "qa", (_, ct) => Task.Delay(Timeout.Infinite, ct));
        await shell.InitializeAsync();
        await Until(() => vm.HasSite && vm.DomainsOff);
        Assert.False(vm.ShowsDomains);
        Assert.Null(vm.DomainsNotice);
    }

    [Fact]
    public async Task OnlyOwnersAndChannelAdminsOpenTheSite()
    {
        var s = await CreateAsync();
        Assert.True(s.Vm.IsAvailable);
        s.Shell.SelectChannel(s.Shell.Channels.First(c => c.Role != ChannelRole.Owner));
        Assert.False(s.Vm.IsAvailable);
        await Until(() => !s.Vm.IsLoading);
        Assert.False(s.Vm.HasSite);
        Assert.Null(s.Vm.Site);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("ar")]
    public async Task EveryCiSceneReachesItsState(string language)
    {
        foreach (var scene in SiteScenes.All)
        {
            var s = await CreateAsync(language);
            Assert.True(SiteScenes.Is(scene));
            await SiteScenes.RunAsync(s.Vm, scene, language);
            Assert.True(SiteScenes.Ok(s.Vm, scene), scene + " " + language);
        }
        Assert.Equal("menu", SiteScenes.Section("site-menu"));
        Assert.Null(SiteScenes.Section("site-page"));
        Assert.False(SiteScenes.Is("social"));
    }
}
