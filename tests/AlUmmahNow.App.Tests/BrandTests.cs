using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Services;
using AlUmmahNow.App.Updates;
using AlUmmahNow.CoreBridge;
using Xunit;

namespace AlUmmahNow.App.Tests;

using Fanous = AlUmmahNow.App.Theme.Fanous;

/// <summary>
/// What an installed copy of Al Ummah Now is known by. A change here signs people out, loses their drafts or makes an update a
/// second app beside the first: these values never change (docs/BRANDS.md).
/// </summary>
public class AlUmmahNowIdentityTests
{
    [Fact]
    public void Installed_copies_keep_their_folders_ids_and_servers()
    {
        Assert.Equal("default", AppBrand.Id);
        Assert.Equal(("AlUmmahNow", "AlUmmahNowStudio"), (AppBrand.WindowsViewerFolder, AppBrand.WindowsStudioFolder));
        Assert.Equal(("alummahnow", "alummahnow-studio"), (AppBrand.LinuxViewerName, AppBrand.LinuxStudioName));
        Assert.Equal(("net.alummahnow.AlUmmahNow", "net.alummahnow.Studio"), (AppBrand.LinuxViewerId, AppBrand.LinuxStudioId));
        // Where Linux keeps the sign-in
        Assert.Equal("net.alummahnow.Tokens", AppBrand.LinuxSecretSchema);
        Assert.Equal(("Al-Ummah-Now", "AlUmmahNowDesktop"), (AppBrand.UpdateOwner, AppBrand.UpdateRepo));
        Assert.Equal("https://github.com/Al-Ummah-Now/AlUmmahNowDesktop/releases", UpdateInstalls.DownloadPage.AbsoluteUri);
        Assert.Equal("alummahnow", AppBrand.UrlScheme);

        var prod = AppEnvironment.Production;
        Assert.Equal("https://videos.api.alummahnow.net/", prod.VideosApi.AbsoluteUri);
        Assert.Equal("https://auth.alummahnow.net/", prod.AuthIssuer.AbsoluteUri);
        Assert.Equal("https://admin.api.alummahnow.net/", prod.AdminApi.AbsoluteUri);
        Assert.Equal("https://videos.alummahnow.net/", prod.Site.AbsoluteUri);
        Assert.Equal(("alummahnow.link", "https://alummahnow.com"), (prod.ShortLinkHost, prod.StudioPages));
        Assert.Equal("f97abe68-ef61-41b6-bf08-d86650cc7cb3", prod.ViewerClientId);
        Assert.Equal("950e2b3b-6353-4472-affe-7c1f57f4e6a4", prod.StudioClientId);
        Assert.Equal("288b80b9-ecc6-4927-8b5a-bded5aa00e55", prod.AdminClientId);

        var qa = AppEnvironment.Qa;
        Assert.Equal("https://videos.api.qa.alummahnow.net/", qa.VideosApi.AbsoluteUri);
        Assert.Equal("https://auth.qa.alummahnow.net/", qa.AuthIssuer.AbsoluteUri);
        Assert.Equal("https://admin.api.qa.alummahnow.net/", qa.AdminApi.AbsoluteUri);
        Assert.Equal("https://videos.qa.alummahnow.net/", qa.Site.AbsoluteUri);
        Assert.Equal(("qa.alummahnow.link", "https://qa.alummahnow.com"), (qa.ShortLinkHost, qa.StudioPages));
        Assert.Equal("ce7de8a4-59dd-4682-ab4d-105399105294", qa.ViewerClientId);
        Assert.Equal("29b4792a-caad-4814-a83f-4337bc6a1aeb", qa.StudioClientId);
        Assert.Equal("306b6f10-d9f0-4609-84a1-23c92da978e9", qa.AdminClientId);
    }

    [Theory]
    [InlineData("ar", "app.name", "الأمة الآن")]
    [InlineData("ar", "studio.name", "استوديو الأمة الآن")]
    [InlineData("ar", "admin.name", "إدارة الأمة الآن")]
    [InlineData("ar", "passkey.error.none", "لم يُعثر على مفتاح مرور للأمة الآن. سجّل الدخول بطريقة أخرى، ثم أضف مفتاح مرور من قائمة حسابك.")]
    [InlineData("ar", "studio.site.statusSuspended", "أوقفته الأمة الآن")]
    [InlineData("ar", "studio.shell.signInBody", "سجّل الدخول بحسابك في الأمة الآن من المتصفح لترفع مرئيات قناتك وتديرها.")]
    [InlineData("ar", "studio.shell.noChannelBody", "هذا الحساب لا يملك قناة ولا يشارك في إدارة قناة. أنشئ قناة على alummahnow.net ثم أعد المحاولة.")]
    [InlineData("en", "app.name", "Al Ummah Now")]
    [InlineData("en", "studio.name", "Al Ummah Now Studio")]
    [InlineData("en", "admin.name", "Al Ummah Now Admin")]
    [InlineData("en", "studio.general.transferNote", "Ownership can’t be changed here. Contact the Al\u00A0Ummah\u00A0Now team.")]
    [InlineData("en", "studio.site.domains.intro", "Use your own domain for your site. Your site also keeps its address on alummahnow.org.")]
    public void Its_texts_read_as_before(string language, string key, string text) => Assert.Equal(text, new Localizer(language)[key]);

    [Fact]
    public void Its_accent_is_lantern_gold() =>
        Assert.Equal(("#f4ae3a", "#ffd98a", "#ffe6a8"), (Fanous.Hex(Fanous.Accent), Fanous.Hex(Fanous.AccentEdge), Fanous.Hex(Fanous.AccentSheen)));
}

/// <summary>True of every brand's build. CI also runs these for the made-up one: AUN_BRAND=testbrand, --filter Brand=any.</summary>
[Trait("Brand", "any")]
public class BrandTests
{
    private static BrandInfo Made(string en, string ar, bool feminine) => new("made", en, ar, feminine, "sites.made.test",
        Hosts("made.test"), Hosts("qa.made.test"));

    private static BrandHosts Hosts(string d) => new("api." + d, "auth." + d, "admin-api." + d, "admin." + d, d, "go." + d, d, "https://" + d, "v", "s", "a");

    [Theory]
    [InlineData("ar")]
    [InlineData("en")]
    public void Every_text_has_this_brand_and_no_placeholder_is_left(string language)
    {
        var bundle = new Localizer(language).Bundle(language);
        Assert.DoesNotContain(bundle, t => t.Value.Contains("{brand", StringComparison.Ordinal));
        Assert.Equal(AppBrand.Current.Name(language), bundle["app.name"]);
        if (AppBrand.Current.Id == BrandInfo.DefaultId) return;
        foreach (var name in new[] { "Al Ummah Now", "Al\u00A0Ummah\u00A0Now", "أمة الآن", "alummahnow" })
            Assert.DoesNotContain(bundle, t => t.Value.Contains(name, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void The_app_knows_its_own_servers_alone()
    {
        Assert.Same(AppBrand.Current.Production, AppEnvironment.Production.Hosts);
        Assert.Same(AppBrand.Current.Qa, AppEnvironment.Qa.Hosts);
        Assert.NotEqual(AppEnvironment.Production.VideosApi, AppEnvironment.Qa.VideosApi);
        Assert.Equal(AppBrand.ProductionShortLinks, AppBrand.Current.Production.ShortLinks);
        Assert.Equal(AppBrand.QaShortLinks, AppBrand.Current.Qa.ShortLinks);
        Assert.Equal("https://" + AppBrand.ProductionShortLinks + "/v/abc", ShortLinks.Video("abc"));
        Assert.NotNull(ShortLinks.Parse(AppBrand.UrlScheme + "://watch/abc", "example.test"));
        Assert.Null(ShortLinks.Parse("another-brand://watch/abc", "example.test"));
    }

    [Fact]
    public void The_theme_and_icons_of_the_brand_are_in_the_build()
    {
        Assert.Contains("@define-color", Fanous.File(Fanous.NativeLight));
        Assert.Contains("@define-color", Fanous.File(Fanous.NativeDark));
        Assert.NotEqual(0u, Fanous.Accent);
        foreach (var app in new[] { UpdateApp.Viewer, UpdateApp.Studio })
        {
            using var icon = UpdateText.Icon(app);
            Assert.True(icon.Length > 0);
        }
    }

    [Theory]
    [InlineData("الأمة الآن", "للأمة الآن")]
    [InlineData("المنار", "للمنار")]
    [InlineData("نور", "لنور")]
    [InlineData("علامة اختبار", "لعلامة اختبار")]
    [InlineData("VideoHat", "لـVideoHat")]
    public void The_prefix_li_joins_the_name_as_it_is_written(string name, string written) => Assert.Equal(written, BrandText.ForArabic(name));

    [Fact]
    public void Arabic_words_agree_with_the_name_and_a_word_before_it_stays_apart()
    {
        var hat = Made("VideoHat", "VideoHat", feminine: false);
        var nour = Made("Manara", "منارة", feminine: true);
        Assert.Equal("أوقفه VideoHat", new Localizer("ar", brand: hat)["studio.site.statusSuspended"]);
        Assert.Equal("أوقفته منارة", new Localizer("ar", brand: nour)["studio.site.statusSuspended"]);
        Assert.Equal("مرحبًا بك في منارة", new Localizer("ar", brand: nour)["studio.dashboard.inviteWelcome.title"]);
        Assert.Contains("مفتاح مرور لمنارة.", new Localizer("ar", brand: nour)["passkey.error.none"]);
        Assert.Contains("sites.made.test", new Localizer("en", brand: hat)["studio.site.domains.intro"]);
        Assert.Equal("Suspended by VideoHat", new Localizer("en", brand: hat)["studio.site.statusSuspended"]);
    }

    [Fact]
    public void An_unknown_brand_placeholder_is_an_error_not_a_text() =>
        Assert.Throws<FormatException>(() => BrandText.Fill("{brandNope}", AppBrand.Current, "en"));
}
