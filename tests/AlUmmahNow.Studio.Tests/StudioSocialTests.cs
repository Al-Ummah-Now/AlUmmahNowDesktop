using System.Text.Json;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Analytics;
using AlUmmahNow.Studio.Demo;
using AlUmmahNow.Studio.Shell;
using AlUmmahNow.Studio.Social;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

/// <summary>Studio → Social: the client's routes and bodies, the shared post-text rules, and the view model's web behaviour.</summary>
public sealed class StudioSocialTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
    private readonly FakeHttpServer _server = new();
    private readonly StudioHttpClient _http;
    private readonly StudioSocialClient _api;
    private readonly FakeAccounts _accounts = new();
    private readonly FakeTransport _transport = new();

    private const string AccountJson = """
        {"id":"a1","channelId":"c1","network":"x","handle":"@noor","displayName":"Noor","profileUrl":"https://x.com/noor","language":"ar",
         "status":"active","connectedAt":"2026-11-01T10:00:00Z","rules":[{"event":"video","enabled":true,"format":"video","includeLink":true}],"maxChars":280}
        """;

    public StudioSocialTests()
    {
        _http = new StudioHttpClient(new Uri(_server.BaseUri, "v1"), _ => Task.FromResult("tok"), "AlUmmahNowStudio/test", "en");
        _api = new StudioSocialClient(_http);
        _transport.Responses["get_ChannelAccessList"] = _ => FakeTransport.Json(new
        {
            data = new object[]
            {
                new { id = "c1", userId = "u1", name = "Noor Channel", isMain = true, role = "owner", capabilities = Array.Empty<string>() },
                new { id = "c2", userId = "u9", name = "Masjid Media Team", isMain = false, role = "editor", capabilities = new[] { "video.upload" } },
            },
        });
        _transport.Responses["get_AnalyticsChannelGet"] = _ => FakeTransport.Json(new { recentMetrics = Array.Empty<object>() });
        _transport.Responses["GET " + FeaturesClient.Route] = _ => FakeTransport.Json(new { version = 1, features = new Dictionary<string, bool> { [UserFeatures.SocialAutopost] = true } });
        _accounts.Saved.Add(new StudioAccount("u1", "noor@example.org", "Noor", null, null, false));
        _accounts.ActiveId = "u1";
    }

    public void Dispose()
    {
        _http.Dispose();
        _server.Dispose();
    }

    private static JsonElement Body(FakeHttpServer.Seen seen) => JsonDocument.Parse(seen.Text).RootElement;

    // ---------------------------------------------------------------- Client

    [Fact]
    public async Task OverviewReadsEverySectionAndOnlyTheNetworksOnOffer()
    {
        _server.On("GET /v1/api/social/channel/c1", 200, "{\"accounts\":[" + AccountJson + "],"
            + "\"templates\":[{\"event\":\"video\",\"lang\":\"ar\",\"body\":\"{title} {url}\"}],"
            + "\"deliveries\":[{\"id\":\"d1\",\"accountId\":\"a1\",\"network\":\"x\",\"handle\":\"@noor\",\"event\":\"video\",\"entityId\":\"v1\",\"entityTitle\":\"Kahf\",\"format\":\"video\",\"status\":\"failed\",\"attempts\":4,\"error\":\"video_too_long\",\"createdAt\":\"2026-12-01T10:00:00Z\",\"updatedAt\":\"2026-12-01T11:00:00Z\"}],"
            + "\"webhooks\":[{\"id\":\"w1\",\"url\":\"https://hooks.zapier.com/x\",\"events\":[\"video.published\"],\"enabled\":true,\"createdAt\":\"2026-11-01T10:00:00Z\",\"lastStatus\":\"204\",\"lastDeliveryAt\":\"2026-12-01T10:00:00Z\",\"failureCount\":0}],"
            + "\"networks\":{\"telegram\":{\"available\":true,\"configured\":true},\"x\":{\"available\":true,\"configured\":true},\"bluesky\":{\"available\":false,\"configured\":true}},"
            + "\"feeds\":{\"all\":{\"en\":\"https://f/all.xml\",\"ar\":\"https://f/all.xml?lang=ar\"}},"
            + "\"limits\":{\"webhooks\":5},"
            + "\"preview\":{\"channel\":{\"en\":\"Noor\",\"ar\":\"نور\"},\"channelUrl\":{\"en\":\"https://s/en/c\",\"ar\":\"https://s/ar/c\"},\"items\":{\"video\":{\"title\":{\"en\":\"Kahf\",\"ar\":\"الكهف\"},\"url\":{\"en\":\"https://s/en/v\",\"ar\":\"https://s/ar/v\"}}}}}");
        var o = await _api.OverviewAsync("c1");

        Assert.Equal("c1", Assert.Single(_server.Requests).Headers["channelId"]);
        var a = Assert.Single(o.Accounts);
        Assert.Equal(("x", "@noor", "ar", true, 280), (a.Network, a.Handle, a.Language, a.IsActive, a.MaxChars));
        Assert.True(a.RuleFor("video")!.IncludeLink);
        Assert.Equal("{title} {url}", Assert.Single(o.Templates).Body);
        var d = Assert.Single(o.Deliveries);
        Assert.Equal(("failed", "video", 4), (d.Status, d.Format, d.Attempts));
        var w = Assert.Single(o.Webhooks);
        Assert.True(w.LastOk);
        // Site order, and Bluesky is left out (switched off by the site)
        Assert.Equal(new[] { "x", "telegram" }, o.Available);
        Assert.Equal("https://f/all.xml?lang=ar", o.Feeds["all"]["ar"]);
        Assert.Equal(5, o.WebhookLimit);
        Assert.Equal("الكهف", o.Preview!.Items["video"].Title["ar"]);
    }

    [Fact]
    public async Task APostHeldByTheSitesCapOnlyWaits()
    {
        _server.On("GET /v1/api/social/channel/c1", 200, """
            {"accounts":[],"deliveries":[
              {"id":"d1","network":"x","status":"blocked","error":"x_budget_reached"},
              {"id":"d2","network":"x","status":"blocked","error":"paused_by_admin"}]}
            """);
        var o = await _api.OverviewAsync("c1");
        Assert.Equal(("queued", null), (o.Deliveries[0].Status, o.Deliveries[0].Error));
        Assert.False(o.Deliveries[0].IsFailed);
        Assert.Equal(("blocked", "paused_by_admin"), (o.Deliveries[1].Status, o.Deliveries[1].Error));
    }

    [Fact]
    public async Task ConnectSendsTheWebBodyAndReadsBothAnswers()
    {
        _server.On("POST /v1/api/social/channel/c1/connect", 200, "{\"kind\":\"telegram\",\"code\":\"AUN-1\",\"botUsername\":\"Bot\",\"expiresAt\":\"2026-12-06T12:30:00Z\"}");
        var tg = await _api.ConnectAsync("c1", "telegram", "ar", "ar");
        Assert.True(tg.IsTelegram);
        Assert.Equal(("AUN-1", "Bot"), (tg.Code, tg.BotUsername));
        var body = Body(_server.Requests.Last());
        Assert.Equal("telegram", body.GetProperty("network").GetString());
        Assert.Equal("ar", body.GetProperty("language").GetString());
        Assert.Equal("ar", body.GetProperty("returnLang").GetString());
        Assert.False(body.TryGetProperty("handle", out _));

        _server.On("POST /v1/api/social/channel/c1/connect", 200, "{\"kind\":\"redirect\",\"authorizeUrl\":\"https://bsky.social/oauth/authorize?x=1\"}");
        var bs = await _api.ConnectAsync("c1", "bluesky", "en", "en", handle: " noor.bsky.social ");
        Assert.False(bs.IsTelegram);
        Assert.Equal("https://bsky.social/oauth/authorize?x=1", bs.AuthorizeUrl);
        Assert.Equal("noor.bsky.social", Body(_server.Requests.Last()).GetProperty("handle").GetString());
    }

    [Fact]
    public async Task AccountsTemplatesAndRetryUseTheWebRoutes()
    {
        _server.On("GET /v1/api/social/channel/c1/telegram/AUN-1", 200, "{\"pending\":false}");
        Assert.False(await _api.TelegramPendingAsync("c1", "AUN-1"));

        _server.On("PATCH /v1/api/social/channel/c1/accounts/a1", 200, "{\"account\":" + AccountJson + "}");
        var saved = await _api.UpdateAccountAsync("c1", "a1", "en", new[] { new SocialRule("short", true, "link", false) });
        Assert.Equal("a1", saved.Id);
        var patch = Body(_server.Requests.Last());
        Assert.Equal("en", patch.GetProperty("language").GetString());
        var rule = Assert.Single(patch.GetProperty("rules").EnumerateArray());
        Assert.Equal("short", rule.GetProperty("event").GetString());
        Assert.Equal("link", rule.GetProperty("format").GetString());
        Assert.False(rule.GetProperty("includeLink").GetBoolean());

        _server.On("DELETE /v1/api/social/channel/c1/accounts/a1", 200, "{\"ok\":true}");
        await _api.DisconnectAsync("c1", "a1");

        _server.On("PUT /v1/api/social/channel/c1/templates", 200, "{\"templates\":[{\"event\":\"post\",\"lang\":\"en\",\"body\":\"{text}\"}]}");
        var templates = await _api.SaveTemplatesAsync("c1", new[] { new SocialTemplate("post", "en", "{text}") });
        Assert.Equal("{text}", Assert.Single(templates).Body);
        Assert.Equal("post", Body(_server.Requests.Last()).GetProperty("templates")[0].GetProperty("event").GetString());

        _server.On("POST /v1/api/social/channel/c1/deliveries/d1/retry", 200, "{\"ok\":true}");
        await _api.RetryAsync("c1", "d1", "link");
        Assert.Equal("link", Body(_server.Requests.Last()).GetProperty("format").GetString());
        await _api.RetryAsync("c1", "d1");
        Assert.False(Body(_server.Requests.Last()).TryGetProperty("format", out _));
    }

    [Fact]
    public async Task WebhooksUseTheWebRoutes()
    {
        const string hook = "{\"id\":\"w1\",\"url\":\"https://hook.eu1.make.com/a\",\"events\":[\"post.published\"],\"enabled\":false,\"createdAt\":\"2026-11-01T10:00:00Z\",\"failureCount\":2}";
        _server.Routes["POST /v1/api/social/channel/c1/webhooks"] = _ => FakeHttpServer.Answer.Json(201, "{\"webhook\":" + hook + ",\"secret\":\"whsec_1\"}");
        var created = await _api.CreateWebhookAsync("c1", " https://hook.eu1.make.com/a ", new[] { "post.published" });
        Assert.Equal(("w1", "whsec_1"), (created.Webhook.Id, created.Secret));
        var body = Body(_server.Requests.Last());
        Assert.Equal("https://hook.eu1.make.com/a", body.GetProperty("url").GetString());
        Assert.Equal("post.published", body.GetProperty("events")[0].GetString());

        _server.On("PATCH /v1/api/social/channel/c1/webhooks/w1", 200, "{\"webhook\":" + hook + "}");
        var updated = await _api.UpdateWebhookAsync("c1", "w1", false);
        Assert.False(updated.Enabled);
        Assert.False(updated.LastOk);
        Assert.False(Body(_server.Requests.Last()).GetProperty("enabled").GetBoolean());

        _server.On("POST /v1/api/social/channel/c1/webhooks/w1/test", 200, "{\"deliveryId\":\"x\"}");
        await _api.TestWebhookAsync("c1", "w1");
        _server.On("POST /v1/api/social/channel/c1/webhooks/w1/secret", 200, "{\"secret\":\"whsec_2\"}");
        Assert.Equal("whsec_2", await _api.RotateSecretAsync("c1", "w1"));
        _server.On("DELETE /v1/api/social/channel/c1/webhooks/w1", 200, "{\"ok\":true}");
        await _api.DeleteWebhookAsync("c1", "w1");
        Assert.Equal(5, _server.Requests.Count);
    }

    [Fact]
    public async Task TheServersErrorCodeNamesTheMessage()
    {
        _server.On("POST /v1/api/social/channel/c1/webhooks", 400, "{\"error\":\"own_host\"}");
        var e = await Assert.ThrowsAsync<StudioApiException>(() => _api.CreateWebhookAsync("c1", "https://alummahnow.net/x", new[] { "video.published" }));
        Assert.Equal("own_host", e.Code);
        Assert.Equal("studio.social.webhooks.errors.own_host", SocialViewModel.WebhookErrorKey(e.Code));
        Assert.Equal("studio.social.errors.handle_not_found", SocialViewModel.ErrorKey("handle_not_found"));
        Assert.Equal("studio.social.errors.generic", SocialViewModel.ErrorKey("internal_error"));
        Assert.Equal("studio.social.errors.oauth_expired", SocialViewModel.WebhookErrorKey("oauth_expired"));
    }

    // ---------------------------------------------------------------- Shared rules (shared-types social.ts)

    [Fact]
    public void TemplatesFormatsAndProblemsAreTheWebs()
    {
        Assert.Equal(new[] { "video", "link" }, SocialRules.FormatsFor("short"));
        Assert.Equal(new[] { "link" }, SocialRules.FormatsFor("live"));
        Assert.Equal("video", SocialRules.DefaultFormat("video"));
        Assert.Equal("{text}\n\n{url}", SocialRules.DefaultTemplate("post"));
        Assert.Equal("{title}\n\n{url}", SocialRules.DefaultTemplate("short"));
        Assert.Equal(new[] { "text", "title", "channel", "url" }, SocialRules.FieldsFor("post"));
        Assert.Equal("video_published", SocialRules.WebhookEventKey("video.published"));

        var values = new Dictionary<string, string> { ["title"] = "Kahf", ["url"] = "https://s/v" };
        Assert.Equal("Kahf\n\nhttps://s/v", SocialRules.RenderTemplate("{title}  \n\n\n\n{channel}{url}{nope}", values).Replace("{nope}", ""));
        Assert.Equal("Kahf", SocialRules.RenderTemplate("  {title} \t\n", values));

        Assert.Equal(new[] { "empty" }, SocialRules.TemplateProblems("video", "  "));
        Assert.Equal(new[] { "unknown_field" }, SocialRules.TemplateProblems("video", "{titel}"));
        Assert.Equal(new[] { "text_only_for_posts" }, SocialRules.TemplateProblems("live", "{text}"));
        Assert.Empty(SocialRules.TemplateProblems("post", "{text} {url}"));
        Assert.Contains("too_long", SocialRules.TemplateProblems("post", new string('a', SocialRules.TemplateMax + 1)));
    }

    [Fact]
    public void EachNetworkCountsAsItsOwnRuleSays()
    {
        // X: a link is 23, an emoji 2, CJK 2, Latin and Arabic 1
        Assert.Equal(23 + 1, SocialRules.XWeightedLength("https://alummahnow.com/a/very/long/path?q=1 "));
        Assert.Equal(2, SocialRules.XWeightedLength("😀"));
        Assert.Equal(4, SocialRules.XWeightedLength("الله"));
        Assert.Equal(4, SocialRules.XWeightedLength("日本"));
        // Bluesky counts graphemes; Mastodon counts a link as 23; Telegram counts UTF-16 units
        Assert.Equal(1, SocialRules.MeasureText(SocialRules.CountRule.Graphemes, "👍🏽"));
        Assert.Equal(23 + 5, SocialRules.MeasureText(SocialRules.CountRule.CharsUrl23, "hi https://example.org/x y"));
        Assert.Equal(4, SocialRules.MeasureText(SocialRules.CountRule.Chars, "👍🏽"));
    }

    [Fact]
    public void ALongPostIsCutButKeepsItsLink()
    {
        var text = new string('a', 300) + "\n\nhttps://alummahnow.com/en/post/1";
        var fitted = SocialRules.FitText(SocialRules.CountRule.XWeighted, text, 280);
        Assert.EndsWith("…\n\nhttps://alummahnow.com/en/post/1", fitted);
        Assert.True(SocialRules.XWeightedLength(fitted) <= 280);
        Assert.Equal("short", SocialRules.FitText(SocialRules.CountRule.XWeighted, "short", 280));

        var values = new Dictionary<string, string> { ["title"] = "Kahf", ["url"] = "https://s/v", ["text"] = new string('b', 600), ["channel"] = "Noor" };
        var post = SocialRules.ComposePostText("{text}\n\n{url}", values, "x", "post", "link", false);
        Assert.True(post.Cut);
        Assert.Equal(280, post.Limit);
        Assert.Equal(600 + 2 + 23, post.FullLength);
        Assert.True(post.Length <= 280);
        // An X video without "Add the link" drops the link; the caption limit applies to a video
        var video = SocialRules.ComposePostText("{title}\n\n{url}", values, "x", "video", "video", false);
        Assert.Equal("Kahf", video.Text);
        Assert.Equal(1024, SocialRules.ComposePostText("{title}", values, "telegram", "video", "video", false).Limit);
        Assert.Equal(4096, SocialRules.ComposePostText("{title}", values, "telegram", "video", "link", false).Limit);
        // A Mastodon server's own limit
        Assert.Equal(1000, SocialRules.ComposePostText("{title}", values, "mastodon", "post", "link", false, 1000).Limit);
        // An empty post falls back to the title
        Assert.Equal("Kahf", SocialRules.ComposePostText("{url}", values, "x", "short", "video", false).Text);
    }

    [Fact]
    public void FailureReasonsAreTheWebs()
    {
        Assert.Equal("generic", SocialRules.FailureReason(null));
        Assert.DoesNotContain("x_budget_reached", SocialRules.FailureReasons);
        Assert.Equal("reconnect_needed", SocialRules.FailureReason("auth: expired"));
        Assert.Equal("reconnect_needed", SocialRules.FailureReason("upload failed (HTTP 401)"));
        Assert.Equal("video_too_large", SocialRules.FailureReason("media is 612 MB, the most is 512"));
        Assert.Equal("generic", SocialRules.FailureReason("boom"));
        Assert.True(SocialRules.LinkFixes("video_too_long"));
        Assert.False(SocialRules.LinkFixes("auth: x"));
        Assert.Equal("studio.social.deliveries.reasons.generic", SocialViewModel.ReasonKey(new SocialDelivery { Error = "network_not_configured" }));
    }

    // ---------------------------------------------------------------- The cover each network gets (#2590)

    private const string Cover = "https://v.example/thumb/v1.jpg";
    private const string PageCard = "https://v.example/og/v/v1.jpg";

    private static SocialPreview CoverPreview(string title = "Tafsir of al-Fatiha") => new()
    {
        Channel = new Dictionary<string, string> { ["en"] = "Noor", ["ar"] = "نور" },
        ChannelUrl = new Dictionary<string, string> { ["en"] = "https://v.example/en/@noor", ["ar"] = "https://v.example/ar/@noor" },
        ChannelCard = new Dictionary<string, string> { ["en"] = "https://v.example/og/c/c1.jpg", ["ar"] = "https://v.example/og/c/c1.jpg?lang=ar" },
        Items = new Dictionary<string, SocialPreviewItem>
        {
            ["video"] = new()
            {
                Title = new Dictionary<string, string> { ["en"] = title, ["ar"] = "تفسير الفاتحة" },
                Url = new Dictionary<string, string> { ["en"] = "https://s.example/v/1", ["ar"] = "https://s.example/v/1?lang=ar" },
                Cover = Cover,
                Card = new Dictionary<string, string> { ["en"] = PageCard, ["ar"] = PageCard },
            },
        },
    };

    private static SocialPreviewShape ShapeFor(string network, SocialPreview? preview, string socialEvent = "video", string lang = "en", string format = "link", string template = "{title}\n\n{url}")
    {
        var values = SocialRules.PreviewValues(socialEvent, lang, preview, "Your new video", out var fromSample);
        var target = new SocialPreviewTarget(network, format, false, null);
        var text = SocialRules.ComposePostText(template, values, network, socialEvent, format, false).Text;
        return SocialRules.PreviewShape(target, socialEvent, lang, text, values["url"], preview, fromSample);
    }

    [Fact]
    public void TelegramSendsTheCoverAsAPhotoWithTheTextAsItsCaption()
    {
        var shape = ShapeFor("telegram", CoverPreview());
        Assert.Equal((SocialPreviewShape.Photo, Cover, false, 1024), (shape.Kind, shape.Image, shape.Reply, shape.CaptionLimit));
        Assert.Equal("Tafsir of al-Fatiha\n\nhttps://s.example/v/1".Length, shape.CaptionLength);
        var l = new Localizer("en");
        Assert.Equal("Caption: 42/1,024", l.Format("studio.social.templates.shape.captionCount", shape.CaptionLength, shape.CaptionLimit));
        Assert.Equal("Sent as the cover photo, with the text as its caption.", SocialViewModel.ShapeNote(shape, "telegram", l));
    }

    [Fact]
    public void TelegramSendsTheTextAsAReplyWhenLongerThanACaption()
    {
        var shape = ShapeFor("telegram", CoverPreview(new string('a', 1100)));
        Assert.Equal((SocialPreviewShape.Photo, true), (shape.Kind, shape.Reply));
        Assert.True(shape.CaptionLength > 1024);
        Assert.Equal("The text is longer than a photo caption (1,024), so it follows the photo as a reply.", SocialViewModel.ShapeNote(shape, "telegram", new Localizer("en")));
    }

    [Fact]
    public void ArabicNamesThePhotoTextNotAComment()
    {
        var shape = ShapeFor("telegram", CoverPreview(), lang: "ar");
        var l = new Localizer("ar");
        var count = l.Format("studio.social.templates.shape.captionCount", shape.CaptionLength, shape.CaptionLimit);
        Assert.StartsWith("نص الصورة: ", count);
        Assert.EndsWith("/١٠٢٤", count);
        Assert.DoesNotMatch("[0-9]", count);
        Assert.Equal("يُرسَل الغلاف صورةً، والنص مكتوبًا تحتها.", SocialViewModel.ShapeNote(shape, "telegram", l));
        foreach (var key in new[] { "photo", "photoThenReply", "captionCount" }) Assert.DoesNotContain("تعليق", l["studio.social.templates.shape." + key]);
    }

    [Fact]
    public void BlueskyUploadsACardWithTheCoverAndXAndMastodonUseThePagesCard()
    {
        var bluesky = ShapeFor("bluesky", CoverPreview());
        Assert.Equal((SocialPreviewShape.UploadedCard, Cover), (bluesky.Kind, bluesky.Image));
        foreach (var network in new[] { "x", "mastodon" })
        {
            var shape = ShapeFor(network, CoverPreview());
            Assert.Equal((SocialPreviewShape.PageCard, PageCard), (shape.Kind, shape.Image));
        }
        Assert.Equal("Mastodon makes this card from the page’s link preview.", SocialViewModel.ShapeNote(ShapeFor("mastodon", CoverPreview()), "mastodon", new Localizer("en")));
        Assert.Equal("alummahnow.link", SocialViewModel.LinkHost("https://alummahnow.link/v/kahf?lang=ar"));
        Assert.Equal("", SocialViewModel.LinkHost("javascript:alert(1)"));
    }

    [Fact]
    public void ANativeVideoShowsItsOwnFrameAndALinklessTextNoPicture()
    {
        Assert.Equal(SocialPreviewShape.Video, ShapeFor("telegram", CoverPreview(), format: "video").Kind);
        Assert.Equal(SocialPreviewShape.None, ShapeFor("mastodon", CoverPreview(), template: "{title}").Kind);
        // Telegram without a link has nothing to preview, but its photo goes all the same
        Assert.Equal(SocialPreviewShape.Photo, ShapeFor("telegram", CoverPreview(), template: "{title}").Kind);
    }

    [Fact]
    public void ASampleShowsTheChannelsCardAndNeverAnotherItemsCover()
    {
        var telegram = ShapeFor("telegram", CoverPreview(), socialEvent: "live", lang: "ar");
        Assert.Equal((SocialPreviewShape.PageCard, "https://v.example/og/c/c1.jpg?lang=ar"), (telegram.Kind, telegram.Image));
        Assert.Equal("Telegram’s link preview of the page: no cover to send.", SocialViewModel.ShapeNote(telegram, "telegram", new Localizer("en")));
        Assert.Null(ShapeFor("bluesky", CoverPreview(), socialEvent: "live").Image);
    }

    [Fact]
    public async Task APostInTwoLanguagesPreviewsEachCopyWithItsOwnPicture()
    {
        var json = "{\"channel\":{\"en\":\"Noor\",\"ar\":\"نور\"},\"channelUrl\":{\"en\":\"https://v.example/en/@noor\",\"ar\":\"https://v.example/ar/@noor\"},"
            + "\"channelCard\":{\"en\":\"https://v.example/og/c/c1.jpg\",\"ar\":\"https://v.example/og/c/c1.jpg?lang=ar\"},"
            + "\"items\":{\"post\":{\"title\":{\"en\":\"Ten sayings\",\"ar\":\"Ten sayings\"},\"text\":\"Ten sayings on patience\",\"images\":0,"
            + "\"url\":{\"en\":\"https://s.example/p/1\",\"ar\":\"https://s.example/p/2?lang=ar\"},\"cover\":\"https://v.example/en.jpg\",\"card\":{\"en\":\"https://v.example/og/p1.jpg\",\"ar\":\"https://v.example/og/p1.jpg\"},"
            + "\"byLanguage\":{\"ar\":{\"text\":\"عشرة أقوال في الصبر\",\"images\":4,\"cover\":\"https://v.example/ar.jpg\",\"card\":{\"en\":\"https://v.example/og/p2.jpg\",\"ar\":\"https://v.example/og/p2.jpg\"}}}}}}";
        _server.On("GET /v1/api/social/channel/c1", 200, "{\"accounts\":[],\"templates\":[],\"deliveries\":[],\"webhooks\":[],\"preview\":" + json + "}");
        var preview = (await _api.OverviewAsync("c1")).Preview!;
        Assert.Equal("https://v.example/og/c/c1.jpg?lang=ar", preview.ChannelCard["ar"]);
        var en = ShapeFor("telegram", preview, socialEvent: "post", template: "{text}\n\n{url}");
        Assert.Equal((SocialPreviewShape.Photo, "https://v.example/en.jpg"), (en.Kind, en.Image));
        var ar = ShapeFor("telegram", preview, socialEvent: "post", lang: "ar", template: "{text}\n\n{url}");
        // The Arabic copy has 4 cards: its first image, the rest in order
        Assert.Equal((SocialPreviewShape.Images, "https://v.example/ar.jpg"), (ar.Kind, ar.Image));
        Assert.Equal("عشرة أقوال في الصبر", SocialRules.PreviewValues("post", "ar", preview, "", out _)["text"]);
        Assert.Equal("https://v.example/og/p1.jpg", ShapeFor("x", preview, socialEvent: "post", template: "{text}\n\n{url}").Image);
    }

    [Fact]
    public async Task TheDemoPreviewCarriesItsCoverAndTheLongPostFollowsThePhotoAsAReply()
    {
        var (_, vm, _) = await CreateAsync();
        vm.PickPreview("video", "en", "telegram");
        var video = vm.PostPreview("video", "en", "Sample");
        Assert.Equal(SocialPreviewShape.Photo, video.Shape!.Kind);
        Assert.False(video.Shape.Reply);
        Assert.Equal("Reflections on Surah Al-Kahf, part one", video.Values["title"]);
        vm.PickPreview("post", "en", "telegram");
        var post = vm.PostPreview("post", "en", "Sample");
        Assert.True(post.Shape!.Reply);
        Assert.False(post.Composed!.Cut);
        vm.PickPreview("video", "en", "bluesky");
        Assert.Equal(SocialPreviewShape.UploadedCard, vm.PostPreview("video", "en", "Sample").Shape!.Kind);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("ar")]
    public async Task TheDemoPostIsLongerThanACaptionInBothLanguages(string language)
    {
        // The social-cover-reply frames show the photo, then the text as a reply, in each column of each language
        var (_, vm, _) = await CreateAsync(language);
        foreach (var lang in SocialRules.Languages)
        {
            vm.PickPreview("post", lang, "telegram");
            Assert.True(vm.PostPreview("post", lang, "Sample").Shape!.Reply, language + "/" + lang);
        }
    }

    [Fact]
    public async Task EachDemoColumnShowsItsOwnLanguagesTextAndCoverWhateverStudiosLanguage()
    {
        // Studio in Arabic: the English column still previews the English post on the English cover, as the API sends it
        var (_, vm, _) = await CreateAsync("ar");
        vm.PickPreview("post", "en", "telegram");
        var en = vm.PostPreview("post", "en", "Sample");
        Assert.Equal("file:///demo/thumb-1.jpg", en.Shape!.Image);
        Assert.StartsWith("This week's question", en.Values["text"]);
        vm.PickPreview("video", "ar", "mastodon");
        Assert.Equal("file:///demo/thumb-1.ar.jpg", vm.PostPreview("video", "ar", "Sample").Shape!.Image);
        vm.PickPreview("post", "ar", "telegram");
        Assert.StartsWith("سؤال هذا الأسبوع", vm.PostPreview("post", "ar", "Sample").Values["text"]);
    }

    // ---------------------------------------------------------------- View model

    private async Task<(StudioShellViewModel Shell, SocialViewModel Vm, Scripted Api)> CreateAsync(string language = "en", Func<string, object[], Task<bool>>? confirm = null, Gate? gate = null)
    {
        var shell = new StudioShellViewModel(_accounts, new StudioApiClient(_transport), new FeaturesClient(_transport));
        var api = new Scripted(new DemoStudioSocial(language, () => Now, (i, l) => "file:///demo/thumb-" + (i + 1) + (l == "ar" ? ".ar" : "") + ".jpg"));
        var vm = new SocialViewModel(shell, api, gate != null ? gate.WaitAsync : (_, _) => Task.CompletedTask)
        {
            Confirm = confirm ?? ((_, _) => Task.FromResult(true)),
            Language = () => language,
        };
        await shell.InitializeAsync();
        await vm.LoadAsync();
        return (shell, vm, api);
    }

    private static async Task Until(Func<bool> done)
    {
        for (var i = 0; i < 200 && !done(); i++) await Task.Delay(10);
        Assert.True(done());
    }

    [Fact]
    public async Task OpensWithTheChannelsAccountsPostsFeedsAndWebhooks()
    {
        var (_, vm, _) = await CreateAsync("ar");
        Assert.True(vm.IsAvailable);
        Assert.False(vm.IsLoading);
        Assert.Equal(new[] { "x", "telegram", "mastodon", "bluesky" }, vm.Accounts.Select(a => a.Network));
        Assert.Equal("warn", SocialViewModel.StatusTone(vm.Accounts[2]));
        Assert.Equal(4, vm.Available.Count);
        Assert.Equal("ar", vm.FeedLanguage);
        Assert.EndsWith("all.xml?lang=ar", vm.FeedUrl("all"));
        vm.FeedLanguage = "en";
        Assert.EndsWith("all.xml", vm.FeedUrl("all"));
        Assert.Single(vm.Webhooks);
        Assert.True(vm.CanAddWebhook);
        Assert.Equal(6, vm.Deliveries.Count);
    }

    [Fact]
    public async Task OnlyOwnersAndChannelAdminsWithTheFeatureSeeSocial()
    {
        var demo = new DemoTransport(language: "en");
        var api = new StudioApiClient(demo);
        var shell = new StudioShellViewModel(new DemoAccounts("en"), api, new FeaturesClient(demo));
        var pages = new StudioPages(shell, new AnalyticsViewModel(shell, api), StudioPages.Social);
        await shell.InitializeAsync();
        Assert.True(pages.IsVisible(StudioPages.Social));
        Assert.Equal(StudioPages.Social, pages.Current);

        var off = new DemoTransport(DemoTransport.FeaturesOff("socialAutopost"), language: "en");
        var offShell = new StudioShellViewModel(new DemoAccounts("en"), new StudioApiClient(off), new FeaturesClient(off));
        var offPages = new StudioPages(offShell, new AnalyticsViewModel(offShell, new StudioApiClient(off)), StudioPages.Social);
        var offApi = new Scripted(new DemoStudioSocial("en", () => Now));
        var offVm = new SocialViewModel(offShell, offApi);
        await offShell.InitializeAsync();
        await offVm.LoadAsync();
        Assert.False(offPages.IsVisible(StudioPages.Social));
        Assert.False(offVm.IsAvailable);
        Assert.Empty(offVm.Accounts);
        Assert.Empty(offVm.Available);

        var (shellVm, vm, _) = await CreateAsync();
        shellVm.SelectChannel(shellVm.Channels.First(c => c.Id == "c2"));
        Assert.False(vm.IsAvailable);
        Assert.Empty(vm.Accounts);
    }

    [Fact]
    public async Task ARuleChangeShowsAtOnceAndIsPutBackWhenSavingFails()
    {
        var (_, vm, api) = await CreateAsync();
        var x = vm.Accounts[0];
        await vm.SetRuleAsync(x, "post", enabled: true);
        Assert.True(vm.Accounts[0].RuleFor("post")!.Enabled);
        Assert.Equal("studio.social.accounts.saved", vm.AccountsNotice!.Key);
        var sent = api.LastRules!;
        Assert.Equal(SocialRules.Events, sent.Select(r => r.Event));

        api.FailUpdate = true;
        var seen = new List<bool>();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SocialViewModel.Accounts)) seen.Add(vm.Accounts[0].RuleFor("short")!.Enabled);
        };
        await vm.SetRuleAsync(vm.Accounts[0], "short", enabled: false);
        Assert.Equal(new[] { false, true }, seen);
        Assert.True(vm.AccountsNotice!.IsError);
        Assert.Equal("studio.social.errors.generic", vm.AccountsNotice.Key);

        api.FailUpdate = false;
        await vm.SetRuleAsync(vm.Accounts[0], "video", format: "link");
        Assert.Equal("link", vm.Accounts[0].RuleFor("video")!.Format);
        await vm.SetLanguageAsync(vm.Accounts[0], "ar");
        Assert.Equal("ar", vm.Accounts[0].Language);
    }

    [Fact]
    public async Task DisconnectAsksFirst()
    {
        var asked = new List<(string Key, object[] Args)>();
        var answer = false;
        var (_, vm, _) = await CreateAsync(confirm: (k, a) =>
        {
            asked.Add((k, a));
            return Task.FromResult(answer);
        });
        await vm.DisconnectAsync(vm.Accounts[1]);
        Assert.Equal(4, vm.Accounts.Count);
        Assert.Equal("studio.social.accounts.disconnectConfirm", asked[0].Key);
        Assert.Equal(new object[] { "@noorchannel", "studio.social.networks.telegram" }, asked[0].Args);
        answer = true;
        await vm.DisconnectAsync(vm.Accounts[1]);
        Assert.DoesNotContain(vm.Accounts, a => a.Network == "telegram");
    }

    [Fact]
    public async Task BlueskyAndMastodonAskForTheHandleOrServerFirst()
    {
        var opened = new List<string>();
        var (_, vm, api) = await CreateAsync(gate: new Gate());
        vm.OpenUrl = opened.Add;
        await vm.ConnectAsync("mastodon");
        Assert.Equal("mastodon", vm.AskingFor);
        Assert.False(vm.CanContinue);
        vm.AskedValue = "  mastodon.social ";
        Assert.True(vm.CanContinue);
        await vm.ContinueAsync();
        Assert.Equal(("mastodon", null, "  mastodon.social "), (api.LastConnect!.Value.Network, api.LastConnect.Value.Handle, api.LastConnect.Value.Instance));
        Assert.Null(vm.AskingFor);
        Assert.Equal("mastodon", vm.WaitingFor);
        Assert.Equal(new[] { "https://qa.alummahnow.com/demo/connect/mastodon" }, opened);
        vm.OpenAgain();
        Assert.Equal(2, opened.Count);
        vm.CancelConnect();
        Assert.Null(vm.WaitingFor);
    }

    [Fact]
    public async Task TheBrowserConnectionEndsWhenTheAccountIsLinked()
    {
        var gate = new Gate();
        var (_, vm, api) = await CreateAsync(gate: gate);
        await vm.ConnectAsync("x");
        Assert.Equal("x", vm.WaitingFor);
        // Not linked yet: still waiting
        gate.Step();
        await Task.Delay(50);
        Assert.Equal("x", vm.WaitingFor);
        // The web linked a second X account
        api.Extra = new SocialAccount { Id = "sa-x2", Network = "x", Handle = "@noor_two", Status = "active", ConnectedAt = Now };
        gate.Step();
        await Until(() => vm.WaitingFor == null);
        Assert.Contains(vm.Accounts, a => a.Id == "sa-x2");
        Assert.Equal("studio.social.accounts.connected", vm.AccountsNotice!.Key);
        Assert.Equal(new object[] { "studio.social.networks.x" }, vm.AccountsNotice.Args);
    }

    [Fact]
    public async Task AReconnectEndsWhenTheAccountIsActiveAgain()
    {
        var gate = new Gate();
        var (_, vm, api) = await CreateAsync(gate: gate);
        await vm.ConnectAsync("mastodon");
        vm.AskedValue = "mastodon.social";
        await vm.ContinueAsync();
        api.Reconnect = "sa-md";
        gate.Step();
        await Until(() => vm.WaitingFor == null);
        Assert.True(vm.Accounts.Single(a => a.Id == "sa-md").IsActive);
    }

    [Fact]
    public async Task ATelegramCodeIsWatchedUntilItIsPosted()
    {
        var gate = new Gate();
        var (_, vm, api) = await CreateAsync(gate: gate);
        var copied = new List<string>();
        vm.CopyText = text =>
        {
            copied.Add(text);
            return true;
        };
        await vm.ConnectAsync("telegram");
        Assert.Equal(("AUN-7K2Q9", "@AlUmmahNowBot"), (vm.TelegramCode, vm.TelegramBot));
        Assert.True(vm.CopyTelegramCode());
        Assert.Equal(new[] { "AUN-7K2Q9" }, copied);
        vm.CopyText = _ => false;
        Assert.False(vm.CopyTelegramCode());
        gate.Step();
        await Task.Delay(50);
        Assert.NotNull(vm.TelegramCode);
        api.Posted = true;
        gate.Step();
        await Until(() => vm.TelegramCode == null);
        Assert.Equal("studio.social.accounts.connected", vm.AccountsNotice!.Key);
        Assert.Equal(new object[] { "studio.social.networks.telegram" }, vm.AccountsNotice.Args);
    }

    [Fact]
    public async Task AConnectErrorNamesTheProblem()
    {
        var (_, vm, api) = await CreateAsync();
        api.ConnectError = "handle_not_found";
        await vm.ConnectAsync("bluesky");
        vm.AskedValue = "nobody.bsky.social";
        await vm.ContinueAsync();
        Assert.Equal("studio.social.errors.handle_not_found", vm.AccountsNotice!.Key);
        Assert.True(vm.AccountsNotice.IsError);
        Assert.Null(vm.WaitingFor);
    }

    [Fact]
    public async Task TemplatesEditPreviewAndSave()
    {
        var (_, vm, api) = await CreateAsync();
        Assert.Equal("{title}\n\n{url}", vm.TemplateBody("video", "en"));
        // Nothing saved and nothing changed: Save is off, as on the web
        Assert.False(vm.IsTemplatesDirty);
        Assert.False(vm.CanSaveTemplates);

        var caret = vm.InsertField("video", "en", "channel", 7, 7);
        Assert.Equal("{title}{channel}\n\n{url}", vm.TemplateBody("video", "en"));
        Assert.Equal(16, caret);
        vm.InsertField("video", "en", "url", 0, 16);
        Assert.Equal("{url}\n\n{url}", vm.TemplateBody("video", "en"));

        vm.SetTemplate("live", "ar", "{text}");
        Assert.Equal(new[] { "text_only_for_posts" }, vm.TemplateProblems("live", "ar"));
        Assert.True(vm.TemplatesInvalid);
        Assert.False(vm.CanSaveTemplates);
        vm.SetTemplate("live", "ar", "{title} {url}");
        await vm.SaveTemplatesAsync();
        Assert.Equal(8, api.LastTemplates!.Count);
        Assert.Equal("studio.social.templates.saved", vm.TemplatesNotice!.Key);
        Assert.False(vm.IsTemplatesDirty);

        vm.ResetTemplates();
        Assert.Equal("{title}\n\n{url}", vm.TemplateBody("live", "ar"));
        Assert.True(vm.IsTemplatesDirty);
    }

    [Fact]
    public async Task ThePreviewIsComposedPerConnectedNetwork()
    {
        var (_, vm, _) = await CreateAsync();
        var p = vm.PostPreview("post", "en", "Sample");
        // X, Telegram, Bluesky and Mastodon are connected, in the site's order; X comes first
        Assert.Equal(new[] { "x", "telegram", "bluesky", "mastodon" }, p.Targets.Select(t => t.Network));
        Assert.Equal("x", p.Target!.Network);
        Assert.False(p.FromSample);
        Assert.True(p.Composed!.Cut);
        Assert.EndsWith("https://alummahnow.link/p/week", p.Text);
        vm.PickPreview("post", "en", "telegram");
        p = vm.PostPreview("post", "en", "Sample");
        Assert.Equal("telegram", p.Target!.Network);
        Assert.False(p.Composed!.Cut);
        // Mastodon's own limit
        vm.PickPreview("post", "en", "mastodon");
        Assert.Equal(500, vm.PostPreview("post", "en", "Sample").Composed!.Limit);
        // Nothing of the kind yet: the sample, linking to the channel
        var live = vm.PostPreview("live", "ar", "بثك المباشر");
        Assert.True(live.FromSample);
        Assert.Equal("بثك المباشر\n\nhttps://alummahnow.link/@noor?lang=ar", live.Text);
        // X posts a video without the link only when "Add the link" is off
        var video = vm.PostPreview("short", "en", "Sample");
        Assert.Equal("x", video.Target!.Network);
        Assert.DoesNotContain("https://", video.Text);
    }

    [Fact]
    public async Task FailedPostsAreTriedAgainOrPostedAsALink()
    {
        var (_, vm, api) = await CreateAsync();
        var tooLarge = vm.Deliveries.Single(d => d.Id == "sd-3");
        Assert.True(SocialViewModel.RetriesAsLink(tooLarge));
        Assert.Equal("studio.social.deliveries.reasons.video_too_large", SocialViewModel.ReasonKey(tooLarge));
        await vm.RetryAsync(tooLarge, asLink: true);
        Assert.Equal(("sd-3", "link"), (api.LastRetry!.Value.Id, api.LastRetry.Value.Format));
        var queued = vm.Deliveries.Single(d => d.Id == "sd-3");
        Assert.Equal(("queued", "link", null), (queued.Status, queued.Format, queued.Error));
        Assert.Equal("studio.social.deliveries.retried", vm.DeliveriesNotice!.Key);

        var auth = vm.Deliveries.Single(d => d.Id == "sd-4");
        Assert.False(SocialViewModel.RetriesAsLink(auth));
        Assert.Equal("studio.social.deliveries.reasons.reconnect_needed", SocialViewModel.ReasonKey(auth));
        Assert.False(SocialViewModel.CanRetry(vm.Deliveries.Single(d => d.Id == "sd-5")));
        Assert.Equal("warn", SocialViewModel.DeliveryTone(vm.Deliveries.Single(d => d.Id == "sd-5")));

        var opened = new List<string>();
        vm.OpenUrl = opened.Add;
        vm.OpenPost(vm.Deliveries.Single(d => d.Id == "sd-1"));
        vm.OpenPost(auth);
        Assert.Equal(new[] { "https://x.com/noor_channel/status/1" }, opened);
    }

    [Fact]
    public async Task AWebhookIsAddedWithItsSecretShownOnce()
    {
        var (_, vm, _) = await CreateAsync();
        vm.StartAddingWebhook();
        Assert.False(vm.CanAddWebhook);
        await vm.CreateWebhookAsync();
        Assert.Equal("studio.social.webhooks.errors.invalid_url", vm.WebhookFieldError);
        vm.WebhookUrl = "https://hook.eu1.make.com/a";
        foreach (var ev in SocialRules.WebhookEvents) vm.SetWebhookEvent(ev, false);
        await vm.CreateWebhookAsync();
        Assert.Equal("studio.social.webhooks.errors.events_required", vm.WebhookFieldError);
        vm.SetWebhookEvent("post.published", true);
        vm.SetWebhookEvent("video.published", true);
        Assert.Equal(new[] { "video.published", "post.published" }, vm.WebhookEvents);
        vm.WebhookUrl = "http://hook.eu1.make.com/a";
        await vm.CreateWebhookAsync();
        Assert.Equal("studio.social.webhooks.errors.https_required", vm.WebhookFieldError);
        vm.WebhookUrl = "https://hook.eu1.make.com/a";
        await vm.CreateWebhookAsync();
        Assert.Null(vm.WebhookFieldError);
        Assert.False(vm.IsAddingWebhook);
        Assert.Equal(2, vm.Webhooks.Count);
        Assert.StartsWith("whsec_demo_", vm.Secret);
        var copied = new List<string>();
        vm.CopyText = text =>
        {
            copied.Add(text);
            return true;
        };
        Assert.True(vm.CopySecret());
        Assert.Equal(vm.Secret, copied.Single());

        // Removing the new webhook clears its secret
        await vm.RemoveWebhookAsync(vm.Webhooks[1]);
        Assert.Single(vm.Webhooks);
        Assert.Null(vm.Secret);
        Assert.False(vm.CopySecret());
    }

    [Fact]
    public async Task WebhooksTestRotateToggleAndStopAtTheLimit()
    {
        var asked = new List<string>();
        var (_, vm, _) = await CreateAsync(confirm: (k, _) =>
        {
            asked.Add(k);
            return Task.FromResult(true);
        });
        var hook = vm.Webhooks[0];
        await vm.TestWebhookAsync(hook);
        Assert.Equal("studio.social.webhooks.testSent", vm.WebhooksNotice!.Key);
        await vm.RotateSecretAsync(hook);
        Assert.Equal(new[] { "studio.social.webhooks.rotateConfirm" }, asked);
        Assert.Equal(hook.Id, vm.SecretFor);
        await vm.ToggleWebhookAsync(hook, false);
        Assert.False(vm.Webhooks[0].Enabled);
        for (var i = 0; i < 4; i++)
        {
            vm.StartAddingWebhook();
            vm.WebhookUrl = "https://hook.eu1.make.com/" + i;
            await vm.CreateWebhookAsync();
        }
        Assert.Equal(5, vm.Webhooks.Count);
        Assert.True(vm.AtWebhookLimit);
        Assert.False(vm.CanAddWebhook);
    }

    [Theory]
    [InlineData("social-telegram")]
    [InlineData("social-browser")]
    [InlineData("social-templates")]
    [InlineData("social-deliveries")]
    [InlineData("social-webhooks")]
    public async Task EveryCiSceneReachesItsState(string scene)
    {
        foreach (var lang in new[] { "en", "ar" })
        {
            var (_, vm, _) = await CreateAsync(lang, gate: new Gate());
            Assert.True(SocialScenes.Is(scene));
            await SocialScenes.RunAsync(vm, scene, lang);
            Assert.True(SocialScenes.Ok(vm, scene), scene + " " + lang);
        }
        Assert.False(SocialScenes.Is("social"));
        Assert.Equal("templates", SocialScenes.Section("social-templates"));
        Assert.Equal("templates-video", SocialScenes.Section("social-cover"));
        Assert.Equal("templates-post", SocialScenes.Section("social-cover-reply"));
    }

    /// <summary>A poll delay the test lets through one round at a time.</summary>
    private sealed class Gate
    {
        private readonly SemaphoreSlim _go = new(0);

        public Task WaitAsync(TimeSpan delay, CancellationToken ct) => _go.WaitAsync(ct);

        public void Step() => _go.Release();
    }

    /// <summary>The demo API, with failures and what the web or Telegram did meanwhile.</summary>
    private sealed class Scripted : IStudioSocialApi
    {
        private readonly DemoStudioSocial _demo;

        public Scripted(DemoStudioSocial demo) => _demo = demo;

        public bool FailUpdate { get; set; }
        public string? ConnectError { get; set; }
        public bool Posted { get; set; }
        public SocialAccount? Extra { get; set; }
        public string? Reconnect { get; set; }
        public IReadOnlyList<SocialRule>? LastRules { get; private set; }
        public IReadOnlyList<SocialTemplate>? LastTemplates { get; private set; }
        public (string Network, string? Handle, string? Instance)? LastConnect { get; private set; }
        public (string Id, string? Format)? LastRetry { get; private set; }

        public async Task<SocialOverview> OverviewAsync(string channelId, CancellationToken cancellationToken = default)
        {
            var o = await _demo.OverviewAsync(channelId, cancellationToken);
            var accounts = o.Accounts.Select(a =>
            {
                if (a.Id != Reconnect) return a;
                var c = a.Copy();
                c.Status = "active";
                c.ConnectedAt = Now;
                return c;
            }).ToList();
            if (Extra != null) accounts.Add(Extra);
            if (Posted) accounts.Add(new SocialAccount { Id = "sa-tg2", Network = "telegram", Handle = "@second", Status = "active", ConnectedAt = Now });
            o.Accounts = accounts;
            return o;
        }

        public Task<SocialConnectResult> ConnectAsync(string channelId, string network, string language, string returnLang, string? handle = null, string? instance = null, CancellationToken cancellationToken = default)
        {
            LastConnect = (network, handle, instance);
            if (ConnectError != null) throw StudioApiException.FromServer(ConnectError, 400, ConnectError);
            return _demo.ConnectAsync(channelId, network, language, returnLang, handle, instance, cancellationToken);
        }

        public Task<bool> TelegramPendingAsync(string channelId, string code, CancellationToken cancellationToken = default) => Task.FromResult(!Posted);

        public Task<SocialAccount> UpdateAccountAsync(string channelId, string accountId, string? language, IReadOnlyList<SocialRule>? rules, CancellationToken cancellationToken = default)
        {
            LastRules = rules;
            if (FailUpdate) throw StudioApiException.FromServer("boom", 500, "internal_error");
            return _demo.UpdateAccountAsync(channelId, accountId, language, rules, cancellationToken);
        }

        public Task DisconnectAsync(string channelId, string accountId, CancellationToken cancellationToken = default) => _demo.DisconnectAsync(channelId, accountId, cancellationToken);

        public Task<IReadOnlyList<SocialTemplate>> SaveTemplatesAsync(string channelId, IReadOnlyList<SocialTemplate> templates, CancellationToken cancellationToken = default)
        {
            LastTemplates = templates;
            return _demo.SaveTemplatesAsync(channelId, templates, cancellationToken);
        }

        public Task RetryAsync(string channelId, string deliveryId, string? format = null, CancellationToken cancellationToken = default)
        {
            LastRetry = (deliveryId, format);
            return _demo.RetryAsync(channelId, deliveryId, format, cancellationToken);
        }

        public Task<SocialWebhookCreated> CreateWebhookAsync(string channelId, string url, IReadOnlyList<string> events, CancellationToken cancellationToken = default) =>
            _demo.CreateWebhookAsync(channelId, url, events, cancellationToken);

        public Task<SocialWebhook> UpdateWebhookAsync(string channelId, string webhookId, bool? enabled, IReadOnlyList<string>? events = null, CancellationToken cancellationToken = default) =>
            _demo.UpdateWebhookAsync(channelId, webhookId, enabled, events, cancellationToken);

        public Task DeleteWebhookAsync(string channelId, string webhookId, CancellationToken cancellationToken = default) => _demo.DeleteWebhookAsync(channelId, webhookId, cancellationToken);

        public Task TestWebhookAsync(string channelId, string webhookId, CancellationToken cancellationToken = default) => _demo.TestWebhookAsync(channelId, webhookId, cancellationToken);

        public Task<string> RotateSecretAsync(string channelId, string webhookId, CancellationToken cancellationToken = default) => _demo.RotateSecretAsync(channelId, webhookId, cancellationToken);
    }
}
