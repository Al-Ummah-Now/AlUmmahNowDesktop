using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace AlUmmahNow.CoreBridge.Studio
{
    /// <summary>
    /// Studio → Site (wiki AUN-SCHOLAR-SITES §7.1, SS16; web <c>components/studio/site/*</c>): the rules of a channel's
    /// white-label site as shared-types <c>site.ts</c> has them, so the apps refuse exactly what the server refuses and
    /// name the same problem. Patterns end in <c>\z</c>: .NET's <c>$</c> also matches before a final newline, JavaScript's
    /// does not.
    /// </summary>
    public static class SiteRules
    {
        public static readonly IReadOnlyList<string> Locales = new[] { "en", "ar" };
        public static readonly IReadOnlyList<string> NavKinds = new[] { "home", "videos", "shorts", "posts", "about", "page", "url" };
        public static readonly IReadOnlyList<string> BlockTypes = new[] { "markdown", "image", "video", "cta", "quote", "divider", "posts", "videos" };

        /// <summary>The Languages choices, in the web's order: both (English first), both (Arabic first), one.</summary>
        public static readonly IReadOnlyList<string> LocaleChoices = new[] { "en,ar", "ar,en", "en", "ar" };

        public static readonly IReadOnlyList<string> SettingsProblems = new[]
        {
            "theme_not_available", "locales_invalid", "navigation_too_long", "navigation_invalid", "name_too_long", "about_too_long",
            "image_url_invalid", "home_invalid", "seo_invalid", "redirects_invalid",
        };

        public static readonly IReadOnlyList<string> PageProblems = new[]
        {
            "slug_invalid", "slug_reserved", "slug_taken", "title_invalid", "description_invalid", "blocks_invalid", "status_invalid",
            "pages_limit", "changed_elsewhere", "generic",
        };

        public static readonly IReadOnlyList<string> DomainErrors = new[]
        {
            "domain_invalid", "domain_platform", "domain_test_only", "domain_limit", "domain_exists", "host_taken", "host_not_live",
            "cloudflare_refused", "generic",
        };

        public static readonly IReadOnlyList<string> DomainStatuses = new[] { "waiting_dns", "issuing", "live", "failed" };
        public static readonly IReadOnlyList<string> RecordPurposes = new[] { "traffic", "ownership", "certificate" };

        public const int NavLabelMax = 40;
        public const int NameMax = 80;
        public const int AboutMax = 8000;
        public const int PageTitleMax = 120;
        public const int PageDescriptionMax = 300;
        public const int PageSlugMax = 60;
        public const int BlocksMax = 60;
        public const int MarkdownMax = 20000;
        public const int RedirectsMax = 50;
        public const int SeoTitleMax = 120;
        public const int VerificationMax = 100;
        public const int SlugMax = 40;

        /// <summary>How often Domains checks a pending domain again while it is open (the web's 30 s).</summary>
        public static readonly TimeSpan DomainPollEvery = TimeSpan.FromSeconds(30);

        /// <summary>The largest logo, icon or block image the apps send (the image upload's own limit is the server's).</summary>
        public const long ImageMaxBytes = 10L * 1024 * 1024;

        public static readonly IReadOnlyList<string> ImageExtensions = new[] { ".png", ".jpg", ".jpeg", ".webp", ".gif" };

        private const RegexOptions Opt = RegexOptions.CultureInvariant;
        private static readonly Regex ImageUrl = new Regex("^https://[^\\s\"'<>]+\\z", Opt);
        private static readonly Regex HttpsUrl = new Regex("^https://[^\\s\"'<>]{3,1000}\\z", Opt);
        private static readonly Regex NavUrl = new Regex("^https://[^\\s\"'<>]{3,500}\\z", Opt);
        private static readonly Regex NavId = new Regex("^[a-z0-9-]{1,40}\\z", Opt);
        private static readonly Regex BlockId = new Regex("^[a-z0-9-]{1,40}\\z", Opt);
        private static readonly Regex PageId = new Regex("^pg_[a-z0-9]{8,24}\\z", Opt);
        private static readonly Regex PageSlug = new Regex("^[a-z0-9](?:[a-z0-9-]{0,58}[a-z0-9])?\\z", Opt);
        private static readonly Regex SitePath = new Regex("^/[A-Za-z0-9\\-._~/%]{0,300}\\z", Opt);
        private static readonly Regex Verification = new Regex("^[A-Za-z0-9_-]{8,100}\\z", Opt);
        private static readonly Regex MediaId = new Regex("^[A-Za-z0-9_-]{4,64}\\z", Opt);
        private static readonly Regex WatchQuery = new Regex("[?&]v=([A-Za-z0-9_-]{4,64})", Opt);
        private static readonly Regex WatchPath = new Regex("/(?:video|watch|shorts)/([A-Za-z0-9_-]{4,64})", Opt);

        /// <summary>Page slugs the site's own routes use.</summary>
        public static readonly IReadOnlyCollection<string> ReservedPageSlugs = new HashSet<string>(StringComparer.Ordinal)
        {
            "en", "ar", "videos", "shorts", "posts", "watch", "about", "auth", "api", "search", "sitemap", "robots", "feed", "assets", "favicon",
        };

        /// <summary>The test-domain suffix own domains must end in on QA and stage; none in production.</summary>
        public static string? TestDomainSuffix(string environment) => environment switch
        {
            "qa" => TestSites(AppBrand.QaTestSites),
            "stage" => TestSites(AppBrand.StageTestSites),
            _ => null,
        };

        private static string? TestSites(string suffix) => suffix.Length == 0 ? null : suffix;

        private static bool Within(string? value, int max) => value != null && value.Length <= max;

        private static bool Blank(string? value) => string.IsNullOrWhiteSpace(value);

        /// <summary>shared-types <c>validateSiteSettingsUpdate</c>: the first problem of a settings draft, or null.</summary>
        public static string? SettingsProblem(SiteDraft draft, SiteLimits limits, IEnumerable<string> themeRefs)
        {
            if (!themeRefs.Contains(draft.ThemeRef)) return "theme_not_available";
            var l = draft.Locales;
            if (l.Count < 1 || l.Count > 2 || l.Distinct().Count() != l.Count || !l.All(x => Locales.Contains(x))) return "locales_invalid";
            if (draft.Navigation.Count > limits.NavigationMax) return "navigation_too_long";
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in draft.Navigation)
            {
                if (!NavId.IsMatch(item.Id) || !ids.Add(item.Id)) return "navigation_invalid";
                if (!NavKinds.Contains(item.Kind)) return "navigation_invalid";
                if (item.Kind == "url" && (item.Url == null || !NavUrl.IsMatch(item.Url))) return "navigation_invalid";
                if (item.Kind == "url" && string.IsNullOrEmpty(item.LabelEn) && string.IsNullOrEmpty(item.LabelAr)) return "navigation_invalid";
                if (item.Kind == "page" && (item.PageId == null || !PageId.IsMatch(item.PageId))) return "navigation_invalid";
                if ((item.LabelEn?.Length ?? 0) > NavLabelMax || (item.LabelAr?.Length ?? 0) > NavLabelMax) return "navigation_invalid";
            }
            if ((draft.NameEn?.Length ?? 0) > NameMax || (draft.NameAr?.Length ?? 0) > NameMax) return "name_too_long";
            if ((draft.AboutEn?.Length ?? 0) > AboutMax || (draft.AboutAr?.Length ?? 0) > AboutMax) return "about_too_long";
            foreach (var url in new[] { draft.LogoUrl, draft.FaviconUrl })
            {
                if (url != null && (url.Length > 1000 || !ImageUrl.IsMatch(url))) return "image_url_invalid";
            }
            if (draft.HomePageId != null && !PageId.IsMatch(draft.HomePageId)) return "home_invalid";
            if (!SeoValid(draft.Seo)) return "seo_invalid";
            if (!RedirectsValid(draft.Redirects)) return "redirects_invalid";
            return null;
        }

        private static bool SeoValid(SiteSeo seo)
        {
            if (seo.TitleTemplate != null && (!Within(seo.TitleTemplate, SeoTitleMax) || !seo.TitleTemplate.Contains("%s"))) return false;
            if ((seo.DescriptionEn?.Length ?? 0) > PageDescriptionMax || (seo.DescriptionAr?.Length ?? 0) > PageDescriptionMax) return false;
            foreach (var token in new[] { seo.GoogleVerification, seo.BingVerification })
            {
                if (token != null && !Verification.IsMatch(token)) return false;
            }
            return true;
        }

        private static bool RedirectsValid(IReadOnlyList<SiteRedirect> list)
        {
            if (list.Count > RedirectsMax) return false;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var r in list)
            {
                if (r.From == null || r.To == null) return false;
                if (!SitePath.IsMatch(r.From) || r.From == "/" || seen.Contains(r.From)) return false;
                if (!(SitePath.IsMatch(r.To) || HttpsUrl.IsMatch(r.To)) || r.To == r.From) return false;
                seen.Add(r.From);
            }
            return true;
        }

        /// <summary>shared-types <c>validateSitePageUpdate</c>: the first problem of a page draft, or null.</summary>
        public static string? PageProblem(SitePageDraft draft)
        {
            if (!PageSlug.IsMatch(draft.Slug) || draft.Slug.Contains("--")) return "slug_invalid";
            if (ReservedPageSlugs.Contains(draft.Slug)) return "slug_reserved";
            if ((draft.TitleEn?.Length ?? 0) > PageTitleMax || (draft.TitleAr?.Length ?? 0) > PageTitleMax) return "title_invalid";
            if ((draft.DescriptionEn?.Length ?? 0) > PageDescriptionMax || (draft.DescriptionAr?.Length ?? 0) > PageDescriptionMax) return "description_invalid";
            foreach (var pair in draft.Blocks)
            {
                if (!Locales.Contains(pair.Key) || pair.Value.Count > BlocksMax) return "blocks_invalid";
                var ids = new HashSet<string>(StringComparer.Ordinal);
                foreach (var b in pair.Value)
                {
                    if (!BlockValid(b) || !ids.Add(b.Id)) return "blocks_invalid";
                }
            }
            return null;
        }

        /// <summary>shared-types <c>validBlock</c>.</summary>
        public static bool BlockValid(SiteBlock b)
        {
            if (!BlockId.IsMatch(b.Id)) return false;
            switch (b.Type)
            {
                case "markdown":
                    return Within(b.Text, MarkdownMax);
                case "image":
                    return b.Url != null && ImageUrl.IsMatch(b.Url) && b.Url.Length <= 1000 && Within(b.Alt, 300) && (b.Caption == null || Within(b.Caption, 300));
                case "video":
                    return b.VideoId != null && MediaId.IsMatch(b.VideoId);
                case "cta":
                    return Within(b.Label, 80) && !Blank(b.Label) && b.Href != null && (HttpsUrl.IsMatch(b.Href) || SitePath.IsMatch(b.Href));
                case "quote":
                    return Within(b.Text, 2000) && !Blank(b.Text) && (b.Cite == null || Within(b.Cite, 200));
                case "divider":
                    return true;
                case "posts":
                    return b.Count >= 1 && b.Count <= 12;
                case "videos":
                    return b.Count >= 1 && b.Count <= 24 && (b.PlaylistId == null || MediaId.IsMatch(b.PlaylistId));
                default:
                    return false;
            }
        }

        /// <summary>The most a Count field takes: Latest posts 12, Latest videos 24.</summary>
        public static int CountMax(string blockType) => blockType == "posts" ? 12 : 24;

        /// <summary>shared-types <c>suggestSiteSlug</c>, kept to the page address's 60 characters (the web's slice).</summary>
        public static string SuggestSlug(string? input)
        {
            var text = (input ?? "");
            if (text.Length > 200) text = text.Substring(0, 200);
            var decomposed = text.Normalize(NormalizationForm.FormKD);
            var sb = new StringBuilder();
            foreach (var ch in decomposed)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark
                    || CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.SpacingCombiningMark
                    || CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.EnclosingMark) continue;
                sb.Append(char.ToLowerInvariant(ch));
            }
            var words = Regex.Split(sb.ToString(), "[^a-z0-9]").Where(w => w.Length > 0);
            var slug = "";
            foreach (var w in words)
            {
                var next = slug.Length > 0 ? slug + "-" + w : w;
                if (next.Length > SlugMax) break;
                slug = next;
            }
            return slug.Length > PageSlugMax ? slug.Substring(0, PageSlugMax) : slug;
        }

        /// <summary>The web's <c>videoIdFrom</c>: a watch address or a bare id → the video id.</summary>
        public static string VideoIdFrom(string? input)
        {
            var v = (input ?? "").Trim();
            var m = WatchQuery.Match(v);
            if (!m.Success) m = WatchPath.Match(v);
            return m.Success ? m.Groups[1].Value : v;
        }

        /// <summary>A new block of <paramref name="type"/> with the web's starting values and the next free <c>bN</c> id.</summary>
        public static SiteBlock NewBlock(string type, IReadOnlyList<SiteBlock> list)
        {
            var i = list.Count + 1;
            while (list.Any(b => b.Id == "b" + i)) i++;
            var block = new SiteBlock { Id = "b" + i, Type = type };
            switch (type)
            {
                case "markdown":
                case "quote":
                    block.Text = "";
                    break;
                case "image":
                    block.Url = "";
                    block.Alt = "";
                    break;
                case "video":
                    block.VideoId = "";
                    break;
                case "cta":
                    block.Label = "";
                    block.Href = "/";
                    break;
                case "posts":
                    block.Count = 3;
                    break;
                case "videos":
                    block.Count = 6;
                    break;
            }
            return block;
        }

        /// <summary>The web's <c>newNavId</c>: <c>item-N</c>, the next number not taken.</summary>
        public static string NewNavId(IReadOnlyList<SiteNavItem> items)
        {
            var i = items.Count + 1;
            while (items.Any(n => n.Id == "item-" + i)) i++;
            return "item-" + i;
        }

        /// <summary>A bare domain (example.com), which needs CNAME flattening, ALIAS or a redirect to www.</summary>
        public static bool IsApex(string host) => !host.StartsWith("www.", StringComparison.Ordinal) && host.Split('.').Length == 2;

        /// <summary>An http(s) address with a host (the preview link the server gives).</summary>
        public static bool IsWebUrl(string? url) =>
            Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == "https" || u.Scheme == "http") && u.Host.Length > 0 && string.IsNullOrEmpty(u.UserInfo);

        /// <summary>The MIME type of an image file the apps send, by its extension; null when it is not one.</summary>
        public static string? ImageType(string path) => Path.GetExtension(path ?? "").ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".webp" => "image/webp",
            ".gif" => "image/gif",
            _ => null,
        };
    }

    public sealed class SiteLimits
    {
        public int CustomDomainsMax { get; set; }
        public int PagesMax { get; set; }
        public int NavigationMax { get; set; } = 8;
        public string PlatformMark { get; set; } = "minimal";

        internal static SiteLimits Read(JsonElement e) => new SiteLimits
        {
            CustomDomainsMax = (int)J.Long(e, "customDomainsMax"),
            PagesMax = (int)J.Long(e, "pagesMax"),
            NavigationMax = (int)(J.LongOrNull(e, "navigationMax") ?? 8),
            PlatformMark = J.Str(e, "platformMark") ?? "minimal",
        };
    }

    public sealed class SiteNavItem
    {
        public string Id { get; set; } = "";
        public string Kind { get; set; } = "videos";
        public string? LabelEn { get; set; }
        public string? LabelAr { get; set; }
        public string? Url { get; set; }
        public string? PageId { get; set; }

        public SiteNavItem Copy() => (SiteNavItem)MemberwiseClone();

        internal static SiteNavItem Read(JsonElement e)
        {
            var label = e.TryGetProperty("label", out var l) ? l : default;
            return new SiteNavItem
            {
                Id = J.Str(e, "id") ?? "",
                Kind = J.Str(e, "kind") ?? "videos",
                LabelEn = J.Str(label, "en"),
                LabelAr = J.Str(label, "ar"),
                Url = J.Str(e, "url"),
                PageId = J.Str(e, "pageId"),
            };
        }

        internal void Write(Utf8JsonWriter w)
        {
            w.WriteStartObject();
            w.WriteString("id", Id);
            w.WriteString("kind", Kind);
            SiteJson.Langs(w, "label", LabelEn, LabelAr);
            if (Kind == "url") w.WriteString("url", Url ?? "");
            if (Kind == "page") w.WriteString("pageId", PageId ?? "");
            w.WriteEndObject();
        }
    }

    public sealed class SiteRedirect
    {
        public string From { get; set; } = "/";
        public string To { get; set; } = "/";

        public SiteRedirect Copy() => (SiteRedirect)MemberwiseClone();
    }

    public sealed class SiteSeo
    {
        public string? TitleTemplate { get; set; }
        public string? DescriptionEn { get; set; }
        public string? DescriptionAr { get; set; }
        public string? GoogleVerification { get; set; }
        public string? BingVerification { get; set; }

        public SiteSeo Copy() => (SiteSeo)MemberwiseClone();
    }

    /// <summary>What Studio may change on a site (shared-types SiteSettingsUpdate), edited in place and sent whole.</summary>
    public sealed class SiteDraft
    {
        public string ThemeRef { get; set; } = "";
        public string? NameEn { get; set; }
        public string? NameAr { get; set; }
        public string? LogoUrl { get; set; }
        public string? FaviconUrl { get; set; }
        public List<string> Locales { get; set; } = new List<string> { "en", "ar" };
        public List<SiteNavItem> Navigation { get; set; } = new List<SiteNavItem>();
        public string? AboutEn { get; set; }
        public string? AboutAr { get; set; }
        public string? HomePageId { get; set; }
        public SiteSeo Seo { get; set; } = new SiteSeo();
        public List<SiteRedirect> Redirects { get; set; } = new List<SiteRedirect>();

        public string? Name(string lang) => lang == "ar" ? NameAr : NameEn;

        public string? About(string lang) => lang == "ar" ? AboutAr : AboutEn;

        public SiteDraft Copy() => new SiteDraft
        {
            ThemeRef = ThemeRef,
            NameEn = NameEn,
            NameAr = NameAr,
            LogoUrl = LogoUrl,
            FaviconUrl = FaviconUrl,
            Locales = Locales.ToList(),
            Navigation = Navigation.Select(n => n.Copy()).ToList(),
            AboutEn = AboutEn,
            AboutAr = AboutAr,
            HomePageId = HomePageId,
            Seo = Seo.Copy(),
            Redirects = Redirects.Select(r => r.Copy()).ToList(),
        };

        /// <summary>The PUT / preview body. Empty texts are left out, as the server treats a missing language as empty.</summary>
        public string ToJson() => SiteJson.Body(w =>
        {
            w.WriteString("themeRef", ThemeRef);
            SiteJson.Langs(w, "name", NameEn, NameAr);
            SiteJson.NullableString(w, "logoUrl", LogoUrl);
            SiteJson.NullableString(w, "faviconUrl", FaviconUrl);
            w.WriteStartArray("locales");
            foreach (var l in Locales) w.WriteStringValue(l);
            w.WriteEndArray();
            w.WriteStartArray("navigation");
            foreach (var n in Navigation) n.Write(w);
            w.WriteEndArray();
            SiteJson.Langs(w, "about", AboutEn, AboutAr);
            w.WriteStartObject("home");
            SiteJson.NullableString(w, "pageId", HomePageId);
            w.WriteEndObject();
            w.WriteStartObject("seo");
            SiteJson.NullableString(w, "titleTemplate", Seo.TitleTemplate);
            SiteJson.Langs(w, "description", Seo.DescriptionEn, Seo.DescriptionAr);
            SiteJson.NullableString(w, "googleVerification", Seo.GoogleVerification);
            SiteJson.NullableString(w, "bingVerification", Seo.BingVerification);
            w.WriteEndObject();
            w.WriteStartArray("redirects");
            foreach (var r in Redirects)
            {
                w.WriteStartObject();
                w.WriteString("from", r.From);
                w.WriteString("to", r.To);
                w.WriteEndObject();
            }
            w.WriteEndArray();
        });

        /// <summary>Two drafts with the same key save the same thing (the web compares JSON the same way).</summary>
        public string Key() => ToJson();
    }

    public sealed class SiteHost
    {
        public string Host { get; set; } = "";
        public string Kind { get; set; } = "subdomain";
        public bool Primary { get; set; }

        internal static SiteHost Read(JsonElement e) => new SiteHost { Host = J.Str(e, "host") ?? "", Kind = J.Str(e, "kind") ?? "subdomain", Primary = J.Bool(e, "primary") };
    }

    public sealed class SitePageSummary
    {
        public string Id { get; set; } = "";
        public string Slug { get; set; } = "";
        public string? TitleEn { get; set; }
        public string? TitleAr { get; set; }
        public string Status { get; set; } = "draft";
        public DateTimeOffset? UpdatedAt { get; set; }

        public bool IsPublished => Status == "published";

        /// <summary>The title in <paramref name="lang"/>, the other language's, or <c>/slug/</c> (the web's titleOf).</summary>
        public string Title(string lang)
        {
            var mine = lang == "ar" ? TitleAr : TitleEn;
            if (!string.IsNullOrEmpty(mine)) return mine!;
            if (!string.IsNullOrEmpty(TitleEn)) return TitleEn!;
            if (!string.IsNullOrEmpty(TitleAr)) return TitleAr!;
            return "/" + Slug + "/";
        }

        internal static SitePageSummary Read(JsonElement e)
        {
            var title = e.TryGetProperty("title", out var t) ? t : default;
            return new SitePageSummary
            {
                Id = J.Str(e, "id") ?? "",
                Slug = J.Str(e, "slug") ?? "",
                TitleEn = J.Str(title, "en"),
                TitleAr = J.Str(title, "ar"),
                Status = J.Str(e, "status") ?? "draft",
                UpdatedAt = J.Date(e, "updatedAt"),
            };
        }
    }

    /// <summary>A channel's site settings as Studio reads them (GET /api/sites/channel/:id → site).</summary>
    public sealed class SiteSettings
    {
        public string ChannelId { get; set; } = "";
        public string Slug { get; set; } = "";
        public string Status { get; set; } = "setup";
        public string Tier { get; set; } = "white-label";
        public SiteLimits Limits { get; set; } = new SiteLimits();
        public SiteDraft Values { get; set; } = new SiteDraft();
        public IReadOnlyList<SiteHost> Hosts { get; set; } = Array.Empty<SiteHost>();
        public IReadOnlyList<SitePageSummary> Pages { get; set; } = Array.Empty<SitePageSummary>();

        public bool HasCustomHost => Hosts.Any(h => h.Kind == "custom");

        internal static SiteSettings Read(JsonElement e)
        {
            var name = e.TryGetProperty("name", out var n) ? n : default;
            var about = e.TryGetProperty("about", out var a) ? a : default;
            var seo = e.TryGetProperty("seo", out var s) ? s : default;
            var seoDescription = seo.ValueKind == JsonValueKind.Object && seo.TryGetProperty("description", out var sd) ? sd : default;
            var home = e.TryGetProperty("home", out var h) ? h : default;
            var limits = e.TryGetProperty("limits", out var lim) ? lim : default;
            return new SiteSettings
            {
                ChannelId = J.Str(e, "channelId") ?? "",
                Slug = J.Str(e, "slug") ?? "",
                Status = J.Str(e, "status") ?? "setup",
                Tier = J.Str(e, "tier") ?? "white-label",
                Limits = SiteLimits.Read(limits),
                Hosts = J.Array(e, "hosts").Select(SiteHost.Read).ToList(),
                Pages = J.Array(e, "pages").Select(SitePageSummary.Read).ToList(),
                Values = new SiteDraft
                {
                    ThemeRef = J.Str(e, "themeRef") ?? "",
                    NameEn = J.Str(name, "en"),
                    NameAr = J.Str(name, "ar"),
                    LogoUrl = J.Str(e, "logoUrl"),
                    FaviconUrl = J.Str(e, "faviconUrl"),
                    Locales = J.Array(e, "locales").Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString() ?? "").ToList(),
                    Navigation = J.Array(e, "navigation").Select(SiteNavItem.Read).ToList(),
                    AboutEn = J.Str(about, "en"),
                    AboutAr = J.Str(about, "ar"),
                    HomePageId = J.Str(home, "pageId"),
                    Seo = new SiteSeo
                    {
                        TitleTemplate = J.Str(seo, "titleTemplate"),
                        DescriptionEn = J.Str(seoDescription, "en"),
                        DescriptionAr = J.Str(seoDescription, "ar"),
                        GoogleVerification = J.Str(seo, "googleVerification"),
                        BingVerification = J.Str(seo, "bingVerification"),
                    },
                    Redirects = J.Array(e, "redirects").Select(r => new SiteRedirect { From = J.Str(r, "from") ?? "", To = J.Str(r, "to") ?? "" }).ToList(),
                },
            };
        }
    }

    public sealed class SiteTheme
    {
        public SiteTheme(string id, string version, string reference, string nameEn, string nameAr)
        {
            Id = id;
            Version = version;
            Ref = reference;
            NameEn = nameEn;
            NameAr = nameAr;
        }

        public string Id { get; }
        public string Version { get; }
        public string Ref { get; }
        public string NameEn { get; }
        public string NameAr { get; }

        public string Name(string lang) => lang == "ar" ? NameAr : NameEn;
    }

    /// <summary>GET /api/sites/channel/:id: the settings, their ETag, the main address and the themes on offer.</summary>
    public sealed class StudioSite
    {
        public SiteSettings Settings { get; set; } = new SiteSettings();
        public string Etag { get; set; } = "";
        public string PrimaryHost { get; set; } = "";
        public IReadOnlyList<SiteTheme> Themes { get; set; } = Array.Empty<SiteTheme>();
        public bool UsesChannelDesign { get; set; }

        internal static StudioSite Read(JsonElement root) => new StudioSite
        {
            Settings = SiteSettings.Read(root.GetProperty("site")),
            Etag = J.Str(root, "etag") ?? "",
            PrimaryHost = J.Str(root, "primaryHost") ?? "",
            UsesChannelDesign = J.Bool(root, "usesChannelDesign"),
            Themes = J.Array(root, "themes").Select(t =>
            {
                var name = t.TryGetProperty("name", out var n) ? n : default;
                var id = J.Str(t, "id") ?? "";
                var version = J.Str(t, "version") ?? "";
                return new SiteTheme(id, version, J.Str(t, "ref") ?? id + "@" + version, J.Str(name, "en") ?? id, J.Str(name, "ar") ?? id);
            }).ToList(),
        };
    }

    /// <summary>One block of a site page (shared-types SiteBlock); only the fields of its type are sent.</summary>
    public sealed class SiteBlock
    {
        public string Id { get; set; } = "";
        public string Type { get; set; } = "markdown";
        public string? Text { get; set; }
        public string? Url { get; set; }
        public string? Alt { get; set; }
        public string? Caption { get; set; }
        public string? VideoId { get; set; }
        public string? Label { get; set; }
        public string? Href { get; set; }
        public string? Cite { get; set; }
        public int Count { get; set; }
        public string? PlaylistId { get; set; }

        public SiteBlock Copy() => (SiteBlock)MemberwiseClone();

        internal static SiteBlock Read(JsonElement e) => new SiteBlock
        {
            Id = J.Str(e, "id") ?? "",
            Type = J.Str(e, "type") ?? "markdown",
            Text = J.Str(e, "text"),
            Url = J.Str(e, "url"),
            Alt = J.Str(e, "alt"),
            Caption = J.Str(e, "caption"),
            VideoId = J.Str(e, "videoId"),
            Label = J.Str(e, "label"),
            Href = J.Str(e, "href"),
            Cite = J.Str(e, "cite"),
            Count = (int)J.Long(e, "count"),
            PlaylistId = J.Str(e, "playlistId"),
        };

        internal void Write(Utf8JsonWriter w)
        {
            w.WriteStartObject();
            w.WriteString("id", Id);
            w.WriteString("type", Type);
            switch (Type)
            {
                case "markdown":
                    w.WriteString("text", Text ?? "");
                    break;
                case "image":
                    w.WriteString("url", Url ?? "");
                    w.WriteString("alt", Alt ?? "");
                    SiteJson.NullableString(w, "caption", Caption);
                    break;
                case "video":
                    w.WriteString("videoId", VideoId ?? "");
                    break;
                case "cta":
                    w.WriteString("label", Label ?? "");
                    w.WriteString("href", Href ?? "");
                    break;
                case "quote":
                    w.WriteString("text", Text ?? "");
                    SiteJson.NullableString(w, "cite", Cite);
                    break;
                case "posts":
                    w.WriteNumber("count", Count);
                    break;
                case "videos":
                    w.WriteNumber("count", Count);
                    SiteJson.NullableString(w, "playlistId", PlaylistId);
                    break;
            }
            w.WriteEndObject();
        }
    }

    /// <summary>A page's editable part: address, title and description per language, blocks per language.</summary>
    public sealed class SitePageDraft
    {
        public string Slug { get; set; } = "";
        public string? TitleEn { get; set; }
        public string? TitleAr { get; set; }
        public string? DescriptionEn { get; set; }
        public string? DescriptionAr { get; set; }
        public Dictionary<string, List<SiteBlock>> Blocks { get; set; } = new Dictionary<string, List<SiteBlock>>(StringComparer.Ordinal);

        public string? Title(string lang) => lang == "ar" ? TitleAr : TitleEn;

        public string? Description(string lang) => lang == "ar" ? DescriptionAr : DescriptionEn;

        public List<SiteBlock> BlocksFor(string lang)
        {
            if (!Blocks.TryGetValue(lang, out var list))
            {
                list = new List<SiteBlock>();
                Blocks[lang] = list;
            }
            return list;
        }

        public SitePageDraft Copy() => new SitePageDraft
        {
            Slug = Slug,
            TitleEn = TitleEn,
            TitleAr = TitleAr,
            DescriptionEn = DescriptionEn,
            DescriptionAr = DescriptionAr,
            Blocks = Blocks.ToDictionary(p => p.Key, p => p.Value.Select(b => b.Copy()).ToList(), StringComparer.Ordinal),
        };

        /// <summary>The PUT body, with <paramref name="status"/> when publishing or going back to draft.</summary>
        public string ToJson(string? status = null) => SiteJson.Body(w =>
        {
            w.WriteString("slug", Slug);
            SiteJson.Langs(w, "title", TitleEn, TitleAr);
            SiteJson.Langs(w, "description", DescriptionEn, DescriptionAr);
            w.WriteStartObject("blocks");
            foreach (var lang in SiteRules.Locales)
            {
                if (!Blocks.TryGetValue(lang, out var list)) continue;
                w.WriteStartArray(lang);
                foreach (var b in list) b.Write(w);
                w.WriteEndArray();
            }
            w.WriteEndObject();
            if (status != null) w.WriteString("status", status);
        });

        public string Key() => ToJson();
    }

    public sealed class SiteRevision
    {
        public DateTimeOffset? SavedAt { get; set; }
        public string SavedBy { get; set; } = "";
    }

    public sealed class SitePage
    {
        public SitePageSummary Summary { get; set; } = new SitePageSummary();
        public SitePageDraft Values { get; set; } = new SitePageDraft();
        public IReadOnlyList<SiteRevision> Revisions { get; set; } = Array.Empty<SiteRevision>();

        public string Id => Summary.Id;

        internal static SitePage Read(JsonElement e)
        {
            var summary = SitePageSummary.Read(e);
            var description = e.TryGetProperty("description", out var d) ? d : default;
            var blocks = new Dictionary<string, List<SiteBlock>>(StringComparer.Ordinal);
            if (e.TryGetProperty("blocks", out var b) && b.ValueKind == JsonValueKind.Object)
            {
                foreach (var lang in SiteRules.Locales)
                {
                    if (b.TryGetProperty(lang, out var list) && list.ValueKind == JsonValueKind.Array) blocks[lang] = list.EnumerateArray().Select(SiteBlock.Read).ToList();
                }
            }
            return new SitePage
            {
                Summary = summary,
                Values = new SitePageDraft
                {
                    Slug = summary.Slug,
                    TitleEn = summary.TitleEn,
                    TitleAr = summary.TitleAr,
                    DescriptionEn = J.Str(description, "en"),
                    DescriptionAr = J.Str(description, "ar"),
                    Blocks = blocks,
                },
                Revisions = J.Array(e, "revisions").Select(r => new SiteRevision { SavedAt = J.Date(r, "savedAt"), SavedBy = J.Str(r, "savedBy") ?? "" }).ToList(),
            };
        }
    }

    public sealed class SitePageResult
    {
        public SitePageResult(SitePage page, string etag)
        {
            Page = page;
            Etag = etag;
        }

        public SitePage Page { get; }
        public string Etag { get; }

        internal static SitePageResult Read(JsonElement root) => new SitePageResult(SitePage.Read(root.GetProperty("page")), J.Str(root, "etag") ?? "");
    }

    public sealed class SiteDnsRecord
    {
        public string Type { get; set; } = "CNAME";
        public string Name { get; set; } = "";
        public string Value { get; set; } = "";
        public string Purpose { get; set; } = "traffic";

        internal static SiteDnsRecord Read(JsonElement e) => new SiteDnsRecord
        {
            Type = J.Str(e, "type") ?? "CNAME",
            Name = J.Str(e, "name") ?? "",
            Value = J.Str(e, "value") ?? "",
            Purpose = J.Str(e, "purpose") ?? "traffic",
        };
    }

    public sealed class SiteDomain
    {
        public string Host { get; set; } = "";
        public string Status { get; set; } = "waiting_dns";
        public IReadOnlyList<SiteDnsRecord> Records { get; set; } = Array.Empty<SiteDnsRecord>();
        public DateTimeOffset? CheckedAt { get; set; }
        public string? Error { get; set; }

        public bool IsLive => Status == "live";
        public bool IsPending => Status == "waiting_dns" || Status == "issuing";

        internal static SiteDomain Read(JsonElement e) => new SiteDomain
        {
            Host = J.Str(e, "host") ?? "",
            Status = J.Str(e, "status") ?? "waiting_dns",
            Records = J.Array(e, "records").Select(SiteDnsRecord.Read).ToList(),
            CheckedAt = J.Date(e, "checkedAt"),
            Error = J.Str(e, "error"),
        };
    }

    /// <summary>Domains: the own domains, every host of the site, the main one and the plan's limit.</summary>
    public sealed class SiteDomainsView
    {
        public IReadOnlyList<SiteDomain> Domains { get; set; } = Array.Empty<SiteDomain>();
        public IReadOnlyList<SiteHost> Hosts { get; set; } = Array.Empty<SiteHost>();
        public string? PrimaryHost { get; set; }
        public int Limit { get; set; }

        public bool HasPending => Domains.Any(d => d.IsPending);

        public SiteDomainsView With(SiteDomain domain) => new SiteDomainsView
        {
            Domains = Domains.Any(d => d.Host == domain.Host) ? Domains.Select(d => d.Host == domain.Host ? domain : d).ToList() : Domains.Concat(new[] { domain }).ToList(),
            Hosts = Hosts,
            PrimaryHost = PrimaryHost,
            Limit = Limit,
        };

        internal static SiteDomainsView Read(JsonElement e) => new SiteDomainsView
        {
            Domains = J.Array(e, "domains").Select(SiteDomain.Read).ToList(),
            Hosts = J.Array(e, "hosts").Select(SiteHost.Read).ToList(),
            PrimaryHost = J.Str(e, "primaryHost"),
            Limit = (int)J.Long(e, "limit"),
        };
    }

    internal static class SiteJson
    {
        public static string Body(Action<Utf8JsonWriter> write)
        {
            using var stream = new MemoryStream();
            using (var w = new Utf8JsonWriter(stream))
            {
                w.WriteStartObject();
                write(w);
                w.WriteEndObject();
            }
            return Encoding.UTF8.GetString(stream.ToArray());
        }

        public static void NullableString(Utf8JsonWriter w, string name, string? value)
        {
            if (value == null) w.WriteNull(name);
            else w.WriteString(name, value);
        }

        /// <summary><c>{ en?, ar? }</c> with the languages that have text.</summary>
        public static void Langs(Utf8JsonWriter w, string name, string? en, string? ar)
        {
            w.WriteStartObject(name);
            if (!string.IsNullOrEmpty(en)) w.WriteString("en", en);
            if (!string.IsNullOrEmpty(ar)) w.WriteString("ar", ar);
            w.WriteEndObject();
        }
    }

    /// <summary>Studio → Site on api-videos: settings, preview, image upload, pages and own domains.</summary>
    public interface IStudioSiteApi
    {
        /// <summary>The channel's site, or null when it has none (or the caller may not run it).</summary>
        Task<StudioSite?> SiteAsync(string channelId, CancellationToken cancellationToken = default);

        /// <summary>Saves the settings; 412 <c>changed_elsewhere</c> when someone else saved since <paramref name="etag"/>.</summary>
        Task<(SiteSettings Site, string Etag)> SaveAsync(string channelId, SiteDraft draft, string etag, CancellationToken cancellationToken = default);

        /// <summary>A 10-minute preview of <paramref name="draft"/> (null: the saved settings) on the real site.</summary>
        Task<string> PreviewAsync(string channelId, SiteDraft? draft, CancellationToken cancellationToken = default);

        /// <summary>Uploads a logo, icon or block image through the channel image upload; its address.</summary>
        Task<string> UploadImageAsync(string channelId, string fileName, string fileType, byte[] bytes, CancellationToken cancellationToken = default);

        Task<(IReadOnlyList<SitePageSummary> Pages, int Limit)> PagesAsync(string channelId, CancellationToken cancellationToken = default);

        Task<SitePageResult> CreatePageAsync(string channelId, string slug, string lang, string title, CancellationToken cancellationToken = default);

        Task<SitePageResult> PageAsync(string channelId, string pageId, CancellationToken cancellationToken = default);

        Task<SitePageResult> SavePageAsync(string channelId, string pageId, SitePageDraft draft, string? status, string etag, CancellationToken cancellationToken = default);

        Task<SitePageResult> RestorePageAsync(string channelId, string pageId, int index, CancellationToken cancellationToken = default);

        Task<IReadOnlyList<SitePageSummary>> DeletePageAsync(string channelId, string pageId, CancellationToken cancellationToken = default);

        Task<SiteDomainsView> DomainsAsync(string channelId, CancellationToken cancellationToken = default);

        Task<SiteDomain> AddDomainAsync(string channelId, string host, CancellationToken cancellationToken = default);

        Task<SiteDomain> RefreshDomainAsync(string channelId, string host, CancellationToken cancellationToken = default);

        Task<SiteDomainsView> RemoveDomainAsync(string channelId, string host, CancellationToken cancellationToken = default);

        Task<SiteDomainsView> MakePrimaryAsync(string channelId, string host, CancellationToken cancellationToken = default);
    }

    public sealed class StudioSiteClient : IStudioSiteApi
    {
        private readonly StudioHttpClient _http;

        public StudioSiteClient(StudioHttpClient http) => _http = http ?? throw new ArgumentNullException(nameof(http));

        private static string Base(string channelId) => "/api/sites/channel/" + StudioHttpClient.Segment(channelId);

        private static string PagePath(string channelId, string pageId) => Base(channelId) + "/pages/" + StudioHttpClient.Segment(pageId);

        private static string HostSegment(string host) => StudioHttpClient.Segment(host.Trim().ToLowerInvariant());

        private async Task<T> Json<T>(HttpMethod method, string path, string channelId, string? body, Func<JsonElement, T> read, CancellationToken ct)
        {
            using var doc = await _http.SendJsonAsync(method, path, channelId, body, null, ct).ConfigureAwait(false);
            return read(doc.RootElement);
        }

        public async Task<StudioSite?> SiteAsync(string channelId, CancellationToken cancellationToken = default)
        {
            try
            {
                return await Json(HttpMethod.Get, Base(channelId), channelId, null, StudioSite.Read, cancellationToken).ConfigureAwait(false);
            }
            catch (StudioApiException e) when (e.Status == 404 || e.Status == 403)
            {
                // site_not_found is the normal answer for a channel without a site
                return null;
            }
        }

        public async Task<(SiteSettings Site, string Etag)> SaveAsync(string channelId, SiteDraft draft, string etag, CancellationToken cancellationToken = default)
        {
            using var doc = await _http.SendJsonIfMatchAsync(HttpMethod.Put, Base(channelId), channelId, draft.ToJson(), etag, cancellationToken).ConfigureAwait(false);
            var root = doc.RootElement;
            return (SiteSettings.Read(root.GetProperty("site")), J.Str(root, "etag") ?? "");
        }

        public async Task<string> PreviewAsync(string channelId, SiteDraft? draft, CancellationToken cancellationToken = default)
        {
            var url = await Json(HttpMethod.Post, Base(channelId) + "/preview", channelId, draft?.ToJson() ?? "{}", r => J.Str(r, "url"), cancellationToken).ConfigureAwait(false);
            if (!SiteRules.IsWebUrl(url)) throw new StudioApiException("POST preview returned no address");
            return url!;
        }

        public async Task<string> UploadImageAsync(string channelId, string fileName, string fileType, byte[] bytes, CancellationToken cancellationToken = default)
        {
            using var doc = await _http.SendFileAsync("/api/community/media/upload/images", "images", fileName, fileType, bytes, channelId, cancellationToken).ConfigureAwait(false);
            var root = doc.RootElement;
            var url = J.Array(root, "images").Select(i => J.Str(i, "url")).FirstOrDefault()
                ?? (root.TryGetProperty("result", out var result) ? J.Array(result, "images").Select(i => J.Str(i, "url")).FirstOrDefault() : null);
            if (url == null || !url.StartsWith("https://", StringComparison.Ordinal)) throw StudioApiException.FromServer("upload returned no image", 502, "upload_failed", Array.Empty<string>(), null, null);
            return url;
        }

        public Task<(IReadOnlyList<SitePageSummary> Pages, int Limit)> PagesAsync(string channelId, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Get, Base(channelId) + "/pages", channelId, null,
                r => ((IReadOnlyList<SitePageSummary>)J.Array(r, "pages").Select(SitePageSummary.Read).ToList(), (int)J.Long(r, "limit")), cancellationToken);

        public Task<SitePageResult> CreatePageAsync(string channelId, string slug, string lang, string title, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Post, Base(channelId) + "/pages", channelId, SiteJson.Body(w =>
            {
                w.WriteString("slug", slug);
                w.WriteStartObject("title");
                w.WriteString(lang == "ar" ? "ar" : "en", title);
                w.WriteEndObject();
            }), SitePageResult.Read, cancellationToken);

        public Task<SitePageResult> PageAsync(string channelId, string pageId, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Get, PagePath(channelId, pageId), channelId, null, SitePageResult.Read, cancellationToken);

        public async Task<SitePageResult> SavePageAsync(string channelId, string pageId, SitePageDraft draft, string? status, string etag, CancellationToken cancellationToken = default)
        {
            using var doc = await _http.SendJsonIfMatchAsync(HttpMethod.Put, PagePath(channelId, pageId), channelId, draft.ToJson(status), etag, cancellationToken).ConfigureAwait(false);
            return SitePageResult.Read(doc.RootElement);
        }

        public Task<SitePageResult> RestorePageAsync(string channelId, string pageId, int index, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Post, PagePath(channelId, pageId) + "/restore", channelId, SiteJson.Body(w => w.WriteNumber("index", index)), SitePageResult.Read, cancellationToken);

        public Task<IReadOnlyList<SitePageSummary>> DeletePageAsync(string channelId, string pageId, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Delete, PagePath(channelId, pageId), channelId, null,
                r => (IReadOnlyList<SitePageSummary>)J.Array(r, "pages").Select(SitePageSummary.Read).ToList(), cancellationToken);

        public Task<SiteDomainsView> DomainsAsync(string channelId, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Get, Base(channelId) + "/domains", channelId, null, r => SiteDomainsView.Read(J.Result(r)), cancellationToken);

        public Task<SiteDomain> AddDomainAsync(string channelId, string host, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Post, Base(channelId) + "/domains", channelId, SiteJson.Body(w => w.WriteString("host", host.Trim())),
                r => SiteDomain.Read(J.Result(r).GetProperty("domain")), cancellationToken);

        public Task<SiteDomain> RefreshDomainAsync(string channelId, string host, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Post, Base(channelId) + "/domains/" + HostSegment(host) + "/refresh", channelId, "{}",
                r => SiteDomain.Read(J.Result(r).GetProperty("domain")), cancellationToken);

        public Task<SiteDomainsView> RemoveDomainAsync(string channelId, string host, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Delete, Base(channelId) + "/domains/" + HostSegment(host), channelId, null, r => SiteDomainsView.Read(J.Result(r)), cancellationToken);

        public Task<SiteDomainsView> MakePrimaryAsync(string channelId, string host, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Put, Base(channelId) + "/primary", channelId, SiteJson.Body(w => w.WriteString("host", host)), r => SiteDomainsView.Read(J.Result(r)), cancellationToken);
    }
}
