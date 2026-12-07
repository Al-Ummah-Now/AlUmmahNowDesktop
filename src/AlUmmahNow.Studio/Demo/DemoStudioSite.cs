#if DEMO_HOOKS
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Site;

namespace AlUmmahNow.Studio.Demo;

/// <summary>
/// The demo channel's white-label site for CI frames (AUN_DEMO=1), in the frame's language: live on its QA address with
/// one own domain live and one waiting for DNS, a menu with a page and a link, About, a home page, search engine settings,
/// a redirect, and three pages (one built from every kind of block, with saved versions). The second demo channel has no
/// site. Nothing is sent anywhere: previews and uploads answer QA-looking addresses that are never opened.
/// </summary>
public sealed class DemoStudioSite : IStudioSiteApi
{
    public const string ChannelId = "demo-c1";
    private const string SiteHost = "noor.qa.alummahnow.org";
    private const string LiveDomain = "noor-studio.qa-sites.alummahnow.com";
    private const string PendingDomain = "www.noor-demo.qa-sites.alummahnow.com";
    private const string Images = "https://images.qa.alummahnow.com/demo/";

    private readonly object _gate = new();
    private readonly Func<DateTimeOffset> _now;
    private readonly bool _ar;
    private SiteSettings _settings;
    private int _etag = 1;
    private readonly Dictionary<string, (SitePage Page, int Etag)> _pages = new(StringComparer.Ordinal);
    private List<SiteDomain> _domains;
    private List<SiteHost> _hosts;
    private int _uploads;

    public DemoStudioSite(string language = "en", Func<DateTimeOffset>? now = null)
    {
        _now = now ?? (() => AlUmmahNow.App.Demo.DemoClock.Now);
        _ar = language == "ar";
        var at = _now();
        _hosts = new List<SiteHost>
        {
            new() { Host = SiteHost, Kind = "subdomain", Primary = true },
            new() { Host = LiveDomain, Kind = "custom", Primary = false },
        };
        _domains = new List<SiteDomain>
        {
            new() { Host = LiveDomain, Status = "live", Records = Records(LiveDomain), CheckedAt = at.AddHours(-20) },
            new() { Host = PendingDomain, Status = "waiting_dns", Records = Records(PendingDomain), CheckedAt = at.AddMinutes(-6) },
        };
        AddPage("pg_about0001", "about-us", "About us", "من نحن", "published", at.AddDays(-3), AboutBlocks(), revisions: 2);
        AddPage("pg_ramadan01", "ramadan-timetable", "Ramadan timetable", "جدول رمضان", "draft", at.AddHours(-5), new Dictionary<string, List<SiteBlock>>
        {
            ["en"] = new() { new SiteBlock { Id = "b1", Type = "markdown", Text = "Nightly gatherings after Taraweeh, every day of Ramadan." } },
            ["ar"] = new() { new SiteBlock { Id = "b1", Type = "markdown", Text = "مجالس ليلية بعد التراويح، كل يوم من رمضان." } },
        });
        AddPage("pg_contact01", "contact", "Contact", "تواصل معنا", "published", at.AddDays(-9), new Dictionary<string, List<SiteBlock>>
        {
            ["en"] = new() { new SiteBlock { Id = "b1", Type = "cta", Label = "Write to us", Href = "https://t.me/noorchannel" } },
            ["ar"] = new() { new SiteBlock { Id = "b1", Type = "cta", Label = "راسلنا", Href = "https://t.me/noorchannel" } },
        });
        _settings = new SiteSettings
        {
            ChannelId = ChannelId,
            Slug = "noor",
            Status = "live",
            Tier = "white-label-domain",
            Limits = new SiteLimits { CustomDomainsMax = 2, PagesMax = 100, NavigationMax = 12, PlatformMark = "none" },
            Hosts = _hosts.ToList(),
            Values = new SiteDraft
            {
                ThemeRef = "fawanees@1.3.0",
                NameEn = "Noor Channel",
                NameAr = "قناة نور",
                LogoUrl = Images + "noor-logo.png",
                FaviconUrl = null,
                Locales = new List<string> { "ar", "en" },
                Navigation = new List<SiteNavItem>
                {
                    new() { Id = "item-1", Kind = "home" },
                    new() { Id = "item-2", Kind = "videos" },
                    new() { Id = "item-3", Kind = "page", PageId = "pg_about0001", LabelEn = "About us", LabelAr = "من نحن" },
                    new() { Id = "item-4", Kind = "url", Url = "https://t.me/noorchannel", LabelEn = "Telegram", LabelAr = "تيليجرام" },
                },
                AboutEn = "Noor Channel shares reflections on the Qur'an and the Seerah, filmed at the masjid every week.",
                AboutAr = "تشارك قناة نور تأملات في القرآن والسيرة، تُصوَّر في المسجد كل أسبوع.",
                HomePageId = "pg_about0001",
                Seo = new SiteSeo
                {
                    TitleTemplate = _ar ? "%s، قناة نور" : "%s | Noor Channel",
                    DescriptionEn = "Reflections on the Qur'an and the Seerah from Noor Channel.",
                    DescriptionAr = "تأملات في القرآن والسيرة من قناة نور.",
                    GoogleVerification = "noorGoogleCode_2026",
                },
                Redirects = new List<SiteRedirect> { new() { From = "/old-about", To = "/about-us/" } },
            },
        };
        Refresh();
    }

    private static IReadOnlyList<SiteDnsRecord> Records(string host) => new[]
    {
        new SiteDnsRecord { Type = "CNAME", Name = host, Value = "sites.alummahnow.org", Purpose = "traffic" },
        new SiteDnsRecord { Type = "TXT", Name = "_cf-custom-hostname." + host, Value = "4f9c2a7e-demo-ownership", Purpose = "ownership" },
        new SiteDnsRecord { Type = "TXT", Name = "_acme-challenge." + host, Value = "demo-certificate-token-k2Q9", Purpose = "certificate" },
    };

    private Dictionary<string, List<SiteBlock>> AboutBlocks()
    {
        List<SiteBlock> For(bool ar) => new()
        {
            new SiteBlock { Id = "b1", Type = "markdown", Text = ar ? "## من نحن\nنصوّر كل أسبوع في المسجد مجلسًا عن القرآن والسيرة، ونشاركه هنا." : "## Who we are\nEvery week we film a gathering on the Qur'an and the Seerah at the masjid, and share it here." },
            new SiteBlock { Id = "b2", Type = "image", Url = Images + "masjid.jpg", Alt = ar ? "قاعة المسجد قبل المجلس" : "The masjid hall before the gathering", Caption = ar ? "قاعة المسجد" : "The masjid hall" },
            new SiteBlock { Id = "b3", Type = "video", VideoId = "kahf-reflections" },
            new SiteBlock { Id = "b4", Type = "cta", Label = ar ? "شاهد المرئيات" : "Watch the videos", Href = ar ? "/ar/videos/" : "/en/videos/" },
            new SiteBlock { Id = "b5", Type = "quote", Text = ar ? "خيركم من تعلّم القرآن وعلّمه." : "The best of you are those who learn the Qur'an and teach it.", Cite = ar ? "صحيح البخاري" : "Sahih al-Bukhari" },
            new SiteBlock { Id = "b6", Type = "divider" },
            new SiteBlock { Id = "b7", Type = "posts", Count = 3 },
            new SiteBlock { Id = "b8", Type = "videos", Count = 6, PlaylistId = "seerah-series" },
        };
        return new Dictionary<string, List<SiteBlock>> { ["en"] = For(false), ["ar"] = For(true) };
    }

    private void AddPage(string id, string slug, string titleEn, string titleAr, string status, DateTimeOffset updated, Dictionary<string, List<SiteBlock>> blocks, int revisions = 0)
    {
        var page = new SitePage
        {
            Summary = new SitePageSummary { Id = id, Slug = slug, TitleEn = titleEn, TitleAr = titleAr, Status = status, UpdatedAt = updated },
            Values = new SitePageDraft
            {
                Slug = slug,
                TitleEn = titleEn,
                TitleAr = titleAr,
                DescriptionEn = id == "pg_about0001" ? "Who Noor Channel is and what it shares." : null,
                DescriptionAr = id == "pg_about0001" ? "من هي قناة نور وماذا تشارك." : null,
                Blocks = blocks,
            },
            Revisions = Enumerable.Range(1, revisions).Select(i => new SiteRevision { SavedAt = updated.AddDays(-i), SavedBy = "demo-1" }).ToList(),
        };
        _pages[id] = (page, 1);
    }

    private void Refresh()
    {
        _settings.Hosts = _hosts.ToList();
        _settings.Pages = _pages.Values.Select(p => p.Page.Summary).OrderBy(p => p.Id == "pg_about0001" ? 0 : 1).ThenByDescending(p => p.UpdatedAt).ToList();
    }

    private static StudioApiException Refused(int status, string code) =>
        StudioApiException.FromServer("demo: " + code, status, code);

    private static SiteSettings Copy(SiteSettings s) => new()
    {
        ChannelId = s.ChannelId,
        Slug = s.Slug,
        Status = s.Status,
        Tier = s.Tier,
        Limits = s.Limits,
        Hosts = s.Hosts.Select(h => new SiteHost { Host = h.Host, Kind = h.Kind, Primary = h.Primary }).ToList(),
        Pages = s.Pages.ToList(),
        Values = s.Values.Copy(),
    };

    public Task<StudioSite?> SiteAsync(string channelId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (channelId != ChannelId) return Task.FromResult<StudioSite?>(null);
            return Task.FromResult<StudioSite?>(new StudioSite
            {
                Settings = Copy(_settings),
                Etag = "demo-" + _etag,
                PrimaryHost = _hosts.First(h => h.Primary).Host,
                UsesChannelDesign = false,
                Themes = new[]
                {
                    new SiteTheme("lantern", "1.0.0", "lantern@1.0.0", "Lantern", "الفانوس"),
                    new SiteTheme("zujaj", "1.0.0", "zujaj@1.0.0", "Zujaj", "زجاج"),
                    new SiteTheme("nahas", "1.0.0", "nahas@1.0.0", "Nahas", "نحاس"),
                    new SiteTheme("fawanees", "1.3.0", "fawanees@1.3.0", "Fawanees", "فوانيس"),
                },
            });
        }
    }

    public Task<(SiteSettings Site, string Etag)> SaveAsync(string channelId, SiteDraft draft, string etag, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (etag != "demo-" + _etag) throw Refused(412, "changed_elsewhere");
            if (SiteRules.SettingsProblem(draft, _settings.Limits, new[] { "lantern@1.0.0", "zujaj@1.0.0", "nahas@1.0.0", "fawanees@1.3.0" }) is { } problem) throw Refused(400, problem);
            _settings.Values = draft.Copy();
            _etag++;
            return Task.FromResult((Copy(_settings), "demo-" + _etag));
        }
    }

    public Task<string> PreviewAsync(string channelId, SiteDraft? draft, CancellationToken cancellationToken = default) =>
        Task.FromResult("https://" + SiteHost + "/?preview=demo-preview-token");

    public Task<string> UploadImageAsync(string channelId, string fileName, string fileType, byte[] bytes, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _uploads++;
            return Task.FromResult(Images + "upload-" + _uploads + Path.GetExtension(fileName).ToLowerInvariant());
        }
    }

    public Task<(IReadOnlyList<SitePageSummary> Pages, int Limit)> PagesAsync(string channelId, CancellationToken cancellationToken = default)
    {
        lock (_gate) return Task.FromResult<(IReadOnlyList<SitePageSummary>, int)>((_settings.Pages.ToList(), _settings.Limits.PagesMax));
    }

    private SitePageResult Result(string id) => new(Clone(_pages[id].Page), "demo-page-" + _pages[id].Etag);

    private static SitePage Clone(SitePage p) => new()
    {
        Summary = new SitePageSummary { Id = p.Summary.Id, Slug = p.Summary.Slug, TitleEn = p.Summary.TitleEn, TitleAr = p.Summary.TitleAr, Status = p.Summary.Status, UpdatedAt = p.Summary.UpdatedAt },
        Values = p.Values.Copy(),
        Revisions = p.Revisions.ToList(),
    };

    public Task<SitePageResult> CreatePageAsync(string channelId, string slug, string lang, string title, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_pages.Count >= _settings.Limits.PagesMax) throw Refused(400, "pages_limit");
            if (_pages.Values.Any(p => p.Page.Summary.Slug == slug)) throw Refused(409, "slug_taken");
            var draft = new SitePageDraft { Slug = slug, TitleEn = lang == "ar" ? null : title, TitleAr = lang == "ar" ? title : null };
            if (SiteRules.PageProblem(draft) is { } problem) throw Refused(400, problem);
            var id = "pg_newpage" + (_pages.Count + 1);
            AddPage(id, slug, draft.TitleEn ?? "", draft.TitleAr ?? "", "draft", _now(), new Dictionary<string, List<SiteBlock>>());
            var page = _pages[id].Page;
            page.Summary.TitleEn = draft.TitleEn;
            page.Summary.TitleAr = draft.TitleAr;
            page.Values.TitleEn = draft.TitleEn;
            page.Values.TitleAr = draft.TitleAr;
            Refresh();
            return Task.FromResult(Result(id));
        }
    }

    public Task<SitePageResult> PageAsync(string channelId, string pageId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (!_pages.ContainsKey(pageId)) throw Refused(404, "page_not_found");
            return Task.FromResult(Result(pageId));
        }
    }

    public Task<SitePageResult> SavePageAsync(string channelId, string pageId, SitePageDraft draft, string? status, string etag, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (!_pages.TryGetValue(pageId, out var entry)) throw Refused(404, "page_not_found");
            if (etag != "demo-page-" + entry.Etag) throw Refused(412, "changed_elsewhere");
            if (SiteRules.PageProblem(draft) is { } problem) throw Refused(400, problem);
            if (_pages.Values.Any(p => p.Page.Id != pageId && p.Page.Summary.Slug == draft.Slug)) throw Refused(409, "slug_taken");
            var old = entry.Page;
            var revisions = new[] { new SiteRevision { SavedAt = old.Summary.UpdatedAt, SavedBy = "demo-1" } }.Concat(old.Revisions).Take(10).ToList();
            var page = new SitePage
            {
                Summary = new SitePageSummary { Id = pageId, Slug = draft.Slug, TitleEn = draft.TitleEn, TitleAr = draft.TitleAr, Status = status ?? old.Summary.Status, UpdatedAt = _now() },
                Values = draft.Copy(),
                Revisions = revisions,
            };
            _pages[pageId] = (page, entry.Etag + 1);
            Refresh();
            return Task.FromResult(Result(pageId));
        }
    }

    public Task<SitePageResult> RestorePageAsync(string channelId, string pageId, int index, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (!_pages.TryGetValue(pageId, out var entry) || index < 0 || index >= entry.Page.Revisions.Count) throw Refused(404, "revision_not_found");
            var page = entry.Page;
            page.Summary.UpdatedAt = _now();
            page.Revisions = new[] { new SiteRevision { SavedAt = _now(), SavedBy = "demo-1" } }.Concat(page.Revisions).Take(10).ToList();
            _pages[pageId] = (page, entry.Etag + 1);
            return Task.FromResult(Result(pageId));
        }
    }

    public Task<IReadOnlyList<SitePageSummary>> DeletePageAsync(string channelId, string pageId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _pages.Remove(pageId);
            _settings.Values.Navigation.RemoveAll(n => n.PageId == pageId);
            if (_settings.Values.HomePageId == pageId) _settings.Values.HomePageId = null;
            Refresh();
            return Task.FromResult<IReadOnlyList<SitePageSummary>>(_settings.Pages.ToList());
        }
    }

    private SiteDomainsView View() => new()
    {
        Domains = _domains.ToList(),
        Hosts = _hosts.Select(h => new SiteHost { Host = h.Host, Kind = h.Kind, Primary = h.Primary }).ToList(),
        PrimaryHost = _hosts.FirstOrDefault(h => h.Primary)?.Host,
        Limit = _settings.Limits.CustomDomainsMax,
    };

    public Task<SiteDomainsView> DomainsAsync(string channelId, CancellationToken cancellationToken = default)
    {
        lock (_gate) return Task.FromResult(View());
    }

    public Task<SiteDomain> AddDomainAsync(string channelId, string host, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var h = host.Trim().ToLowerInvariant();
            if (!h.Contains('.') || h.Contains(' ')) throw Refused(400, "domain_invalid");
            if (!h.EndsWith("." + SiteRules.TestDomainSuffix("qa"), StringComparison.Ordinal)) throw Refused(400, "domain_test_only");
            if (_domains.Any(d => d.Host == h)) throw Refused(409, "domain_exists");
            if (_domains.Count >= _settings.Limits.CustomDomainsMax) throw Refused(400, "domain_limit");
            var domain = new SiteDomain { Host = h, Status = "waiting_dns", Records = Records(h), CheckedAt = null };
            _domains.Add(domain);
            return Task.FromResult(domain);
        }
    }

    /// <summary>The demo's DNS never changes, so a check finds the domain as it was, just checked now.</summary>
    public Task<SiteDomain> RefreshDomainAsync(string channelId, string host, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var d = _domains.FirstOrDefault(x => x.Host == host) ?? throw Refused(404, "domain_not_found");
            d.CheckedAt = _now();
            return Task.FromResult(d);
        }
    }

    public Task<SiteDomainsView> RemoveDomainAsync(string channelId, string host, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _domains.RemoveAll(d => d.Host == host);
            var removed = _hosts.FirstOrDefault(h => h.Host == host);
            if (removed != null)
            {
                _hosts.Remove(removed);
                if (removed.Primary) _hosts[0].Primary = true;
            }
            Refresh();
            return Task.FromResult(View());
        }
    }

    public Task<SiteDomainsView> MakePrimaryAsync(string channelId, string host, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_domains.FirstOrDefault(d => d.Host == host) is { IsLive: false }) throw Refused(400, "host_not_live");
            foreach (var h in _hosts) h.Primary = h.Host == host;
            Refresh();
            return Task.FromResult(View());
        }
    }

    /// <summary>The pictures the frames show: the lantern mark for the logo, a title card for an image block.</summary>
    public static byte[]? ImageBytes(string url)
    {
        if (url.EndsWith("noor-logo.png", StringComparison.Ordinal) || url.Contains("/upload-")) return DemoStudioServices.DemoLogo();
        if (AlUmmahNow.App.Demo.DemoHooks.Thumbs is { Length: > 0 } dir)
        {
            var path = Path.Combine(dir, "thumb-2.jpg");
            if (File.Exists(path)) return File.ReadAllBytes(path);
        }
        return DemoStudioServices.DemoLogo();
    }
}

/// <summary>
/// The Site page's CI scenes: site-menu (the menu with a page and a link), site-seo (search engines and redirects with a
/// new redirect added), site-pages (the pages and a new page being named), site-domains (a domain waiting for DNS with its
/// records) and site-page (a page built from every kind of block, with its saved versions).
/// </summary>
public static class SiteScenes
{
    public static readonly IReadOnlyList<string> All = new[] { "site-menu", "site-seo", "site-pages", "site-domains", "site-page" };

    public static bool Is(string? scene) => scene != null && All.Contains(scene);

    /// <summary>The section the frame scrolls to; null for the top.</summary>
    public static string? Section(string scene) => scene switch
    {
        "site-menu" => "menu",
        "site-seo" => "seo",
        "site-pages" => "pages",
        "site-domains" => "domains",
        _ => null,
    };

    public static async Task RunAsync(SiteViewModel vm, string scene, string language)
    {
        var ar = language == "ar";
        switch (scene)
        {
            case "site-seo":
                vm.AddRedirect();
                vm.SetRedirect(vm.Draft.Redirects.Count - 1, "/old-schedule", "/ramadan-timetable/");
                break;
            case "site-pages":
                vm.NewPageTitle = ar ? "برنامج العيد" : "Eid programme";
                vm.TypeNewPageSlug("eid-programme");
                break;
            case "site-page":
                await vm.OpenPageAsync("pg_about0001");
                break;
        }
    }

    public static bool Ok(SiteViewModel vm, string? scene) => !vm.IsLoading && vm.HasSite && vm.PagesLoaded && scene switch
    {
        "site-seo" => vm.IsDirty && vm.Problem == null && vm.Draft.Redirects.Count == 2,
        "site-pages" => vm.CanCreatePage,
        "site-domains" => vm.Domains?.HasPending == true,
        "site-page" => vm.Editor is { } e && e.Blocks.Count == SiteRules.BlockTypes.Count && e.Page.Revisions.Count > 0,
        _ => vm.Editor == null,
    };
}
#endif
