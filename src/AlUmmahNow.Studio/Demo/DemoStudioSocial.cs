#if DEMO_HOOKS
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Social;

namespace AlUmmahNow.Studio.Demo;

/// <summary>
/// The demo channel's Social page for CI frames (AUN_DEMO=1), in the frame's language: X and Telegram connected,
/// Mastodon waiting to be reconnected, recent posts that went out, failed or are paused, one Zapier webhook, and the
/// channel's feeds. Connecting shows a Telegram code or waits for the browser; nothing is sent anywhere and no page opens.
/// </summary>
public sealed class DemoStudioSocial : IStudioSocialApi
{
    private const string Site = "https://qa.alummahnow.com";
    private readonly object _gate = new();
    private readonly Func<DateTimeOffset> _now;
    private readonly bool _ar;
    private List<SocialAccount> _accounts;
    private List<SocialTemplate> _templates = new();
    private List<SocialDelivery> _deliveries;
    private List<SocialWebhook> _webhooks;
    private int _secrets;

    public DemoStudioSocial(string language = "en", Func<DateTimeOffset>? now = null)
    {
        _now = now ?? (() => AlUmmahNow.App.Demo.DemoClock.Now);
        _ar = language == "ar";
        var lang = _ar ? "ar" : "en";
        var at = _now();
        SocialRule R(string e, bool on, string format, bool link = false) => new(e, on, format, link);
        _accounts = new List<SocialAccount>
        {
            new()
            {
                Id = "sa-x", Network = "x", Handle = "@noor_channel", DisplayName = _ar ? "قناة نور" : "Noor Channel", ProfileUrl = "https://x.com/noor_channel",
                Language = lang, Status = "active", ConnectedAt = at.AddDays(-40),
                Rules = new[] { R("video", true, "video", true), R("short", true, "video"), R("live", true, "link"), R("post", false, "link") },
            },
            new()
            {
                Id = "sa-tg", Network = "telegram", Handle = "@noorchannel", DisplayName = _ar ? "قناة نور على تيليجرام" : "Noor Channel on Telegram",
                ProfileUrl = "https://t.me/noorchannel", Language = lang, Status = "active", ConnectedAt = at.AddDays(-21),
                Rules = new[] { R("video", true, "link"), R("short", false, "video"), R("live", true, "link"), R("post", true, "link") },
            },
            new()
            {
                Id = "sa-md", Network = "mastodon", Handle = "@noor@mastodon.social", DisplayName = _ar ? "نور" : "Noor", Instance = "mastodon.social",
                ProfileUrl = "https://mastodon.social/@noor", Language = "en", Status = "needs_reconnect", ConnectedAt = at.AddDays(-90), MaxChars = 500,
                Rules = new[] { R("video", true, "link"), R("short", false, "video"), R("live", false, "link"), R("post", true, "link") },
            },
        };
        var kahf = _ar ? "تأملات في سورة الكهف" : "Reflections on Surat al-Kahf";
        var friday = _ar ? "خطبة الجمعة: الرفق" : "Friday khutbah: gentleness";
        var short1 = _ar ? "دقيقة مع آية" : "A minute with one verse";
        var live = _ar ? "حلقة الأحد المباشرة" : "Sunday circle, live";
        SocialDelivery D(string id, string account, string network, string handle, string e, string title, string format, string status, double hoursAgo, string? error = null, string? remote = null) => new()
        {
            Id = id, AccountId = account, Network = network, Handle = handle, Event = e, EntityId = "e-" + id, EntityTitle = title, Format = format,
            Status = status, Attempts = status == "failed" ? 4 : 1, Error = error, RemoteUrl = remote, CreatedAt = at.AddHours(-hoursAgo), UpdatedAt = at.AddHours(-hoursAgo + 0.2),
        };
        _deliveries = new List<SocialDelivery>
        {
            D("sd-1", "sa-x", "x", "@noor_channel", "video", kahf, "video", "sent", 3, remote: "https://x.com/noor_channel/status/1"),
            D("sd-2", "sa-tg", "telegram", "@noorchannel", "video", kahf, "link", "sent", 3, remote: "https://t.me/noorchannel/12"),
            D("sd-3", "sa-x", "x", "@noor_channel", "video", friday, "video", "failed", 30, error: "video_too_large: media is 612 MB"),
            D("sd-4", "sa-md", "mastodon", "@noor@mastodon.social", "post", _ar ? "سؤال الأسبوع" : "Question of the week", "link", "failed", 50, error: "auth: HTTP 401"),
            D("sd-5", "sa-x", "x", "@noor_channel", "live", live, "link", "blocked", 70, error: "x_budget_reached"),
            D("sd-6", "sa-tg", "telegram", "@noorchannel", "short", short1, "link", "queued", 0.1),
        };
        _webhooks = new List<SocialWebhook>
        {
            new()
            {
                Id = "wh-1", Url = "https://hooks.zapier.com/hooks/catch/1234567/abcdefg/", Events = SocialRules.WebhookEvents.ToList(), Enabled = true,
                CreatedAt = at.AddDays(-12), LastStatus = "200", LastDeliveryAt = at.AddHours(-3),
            },
        };
    }

    /// <summary>The newest items the Post text preview fills in; the post is long, so X cuts it.</summary>
    private SocialPreview Preview() => new()
    {
        Channel = new Dictionary<string, string> { ["en"] = "Noor Channel", ["ar"] = "قناة نور" },
        ChannelUrl = new Dictionary<string, string> { ["en"] = Site + "/en/channel/noor", ["ar"] = Site + "/ar/channel/noor" },
        Items = new Dictionary<string, SocialPreviewItem>
        {
            ["video"] = new()
            {
                Title = new Dictionary<string, string> { ["en"] = "Reflections on Surat al-Kahf", ["ar"] = "تأملات في سورة الكهف" },
                Url = new Dictionary<string, string> { ["en"] = Site + "/en/video/kahf", ["ar"] = Site + "/ar/video/kahf" },
            },
            ["post"] = new()
            {
                Title = new Dictionary<string, string> { ["en"] = "Question of the week", ["ar"] = "سؤال الأسبوع" },
                Text = _ar
                    ? "سؤال هذا الأسبوع: ما الآية التي غيّرت نظرتك إلى الصبر؟ اكتبوا الآية وكيف أثّرت فيكم، وسنجمع أجمل المشاركات في حلقة الجمعة القادمة بإذن الله. شاركونا أيضًا كيف تحفظون أبناءكم القرآن في البيت، وما الذي ساعدكم على الثبات في الورد اليومي طوال الأسبوع، وأي التفاسير تقرؤونها معهم، وكيف تجعلون وقت الحفظ ممتعًا ولطيفًا للصغار قبل النوم وبعد صلاة الفجر."
                    : "This week's question: which verse changed how you see patience? Write the verse and how it moved you, and we will gather the most beautiful answers in next Friday's episode, in sha Allah. Tell us too how you help your children memorise the Qur'an at home, and what has kept you steady with your daily portion through the week.",
                Url = new Dictionary<string, string> { ["en"] = Site + "/en/post/week", ["ar"] = Site + "/ar/post/week" },
            },
        },
    };

    private static IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Feeds() =>
        SocialRules.FeedKinds.ToDictionary(k => k, k => (IReadOnlyDictionary<string, string>)new Dictionary<string, string>
        {
            ["en"] = Site + "/feeds/demo-channel/" + k + ".xml",
            ["ar"] = Site + "/feeds/demo-channel/" + k + ".xml?lang=ar",
        });

    public Task<SocialOverview> OverviewAsync(string channelId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            return Task.FromResult(new SocialOverview
            {
                Accounts = _accounts.Select(a => a.Copy()).ToList(),
                Templates = _templates.ToList(),
                Deliveries = _deliveries.Select(d => d.Copy()).ToList(),
                Webhooks = _webhooks.ToList(),
                Available = SocialRules.Networks.ToList(),
                Feeds = Feeds(),
                WebhookLimit = SocialRules.MaxWebhooks,
                Preview = Preview(),
            });
        }
    }

    /// <summary>Telegram answers with a code; the others with a page the demo never opens, so Studio keeps waiting.</summary>
    public Task<SocialConnectResult> ConnectAsync(string channelId, string network, string language, string returnLang, string? handle = null, string? instance = null, CancellationToken cancellationToken = default) =>
        Task.FromResult(network == "telegram"
            ? new SocialConnectResult { IsTelegram = true, Code = "AUN-7K2Q9", BotUsername = "AlUmmahNowBot", ExpiresAt = _now().AddMinutes(SocialRules.TelegramCodeMinutes) }
            : new SocialConnectResult { AuthorizeUrl = Site + "/demo/connect/" + network });

    public Task<bool> TelegramPendingAsync(string channelId, string code, CancellationToken cancellationToken = default) => Task.FromResult(true);

    public Task<SocialAccount> UpdateAccountAsync(string channelId, string accountId, string? language, IReadOnlyList<SocialRule>? rules, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var a = _accounts.First(x => x.Id == accountId).Copy();
            if (language != null) a.Language = language;
            if (rules != null) a.Rules = rules.ToList();
            _accounts = _accounts.Select(x => x.Id == accountId ? a : x).ToList();
            return Task.FromResult(a.Copy());
        }
    }

    public Task DisconnectAsync(string channelId, string accountId, CancellationToken cancellationToken = default)
    {
        lock (_gate) _accounts = _accounts.Where(a => a.Id != accountId).ToList();
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<SocialTemplate>> SaveTemplatesAsync(string channelId, IReadOnlyList<SocialTemplate> templates, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _templates = templates.ToList();
            return Task.FromResult<IReadOnlyList<SocialTemplate>>(_templates.ToList());
        }
    }

    public Task RetryAsync(string channelId, string deliveryId, string? format = null, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            foreach (var d in _deliveries.Where(d => d.Id == deliveryId))
            {
                d.Status = "queued";
                d.Error = null;
                if (format != null) d.Format = format;
            }
        }
        return Task.CompletedTask;
    }

    public Task<SocialWebhookCreated> CreateWebhookAsync(string channelId, string url, IReadOnlyList<string> events, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (!url.StartsWith("https://", StringComparison.Ordinal)) throw StudioApiException.FromServer("https_required", 400, "https_required");
            if (_webhooks.Count >= SocialRules.MaxWebhooks) throw StudioApiException.FromServer("webhook_limit", 409, "webhook_limit");
            var hook = new SocialWebhook { Id = "wh-" + (_webhooks.Count + 2), Url = url, Events = events.ToList(), Enabled = true, CreatedAt = _now() };
            _webhooks.Add(hook);
            return Task.FromResult(new SocialWebhookCreated(hook, NewSecret()));
        }
    }

    private string NewSecret() => "whsec_demo_" + (++_secrets) + "f3a9c27d41b8e6052a7d9c1e4b3f8a6d";

    public Task<SocialWebhook> UpdateWebhookAsync(string channelId, string webhookId, bool? enabled, IReadOnlyList<string>? events = null, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var hook = _webhooks.First(w => w.Id == webhookId);
            if (enabled is bool on) hook.Enabled = on;
            if (events != null) hook.Events = events.ToList();
            return Task.FromResult(hook);
        }
    }

    public Task DeleteWebhookAsync(string channelId, string webhookId, CancellationToken cancellationToken = default)
    {
        lock (_gate) _webhooks = _webhooks.Where(w => w.Id != webhookId).ToList();
        return Task.CompletedTask;
    }

    public Task TestWebhookAsync(string channelId, string webhookId, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task<string> RotateSecretAsync(string channelId, string webhookId, CancellationToken cancellationToken = default)
    {
        lock (_gate) return Task.FromResult(NewSecret());
    }
}

/// <summary>
/// CI scenes of Studio → Social: social (the page), social-telegram (a Telegram code), social-browser (waiting for the
/// browser), social-templates (the Post text with X's preview cut), social-deliveries (Recent posts) and social-webhooks
/// (a new webhook with its secret).
/// </summary>
public static class SocialScenes
{
    public static readonly IReadOnlyList<string> All = new[] { "social-telegram", "social-browser", "social-templates", "social-deliveries", "social-webhooks" };

    public static bool Is(string? scene) => scene != null && All.Contains(scene);

    /// <summary>The card the frame shows: accounts, templates, deliveries or webhooks.</summary>
    public static string Section(string? scene) => scene switch
    {
        "social-templates" => "templates",
        "social-deliveries" => "deliveries",
        "social-webhooks" => "webhooks",
        _ => "accounts",
    };

    public static async Task RunAsync(SocialViewModel vm, string scene, string language)
    {
        switch (scene)
        {
            case "social-telegram":
                await vm.ConnectAsync("telegram");
                break;
            case "social-browser":
                await vm.ConnectAsync("x");
                break;
            case "social-templates":
                vm.PickPreview("post", language == "ar" ? "ar" : "en", "x");
                break;
            case "social-webhooks":
                vm.StartAddingWebhook();
                vm.WebhookUrl = "https://hook.eu1.make.com/demo-noor";
                await vm.CreateWebhookAsync();
                break;
        }
    }

    public static bool Ok(SocialViewModel vm, string? scene) => !vm.IsLoading && vm.Accounts.Count > 0 && scene switch
    {
        "social-telegram" => vm.TelegramCode != null,
        "social-browser" => vm.WaitingFor == "x",
        "social-templates" => vm.PostPreview("post", vm.Language() == "ar" ? "ar" : "en", "").Composed?.Cut == true,
        "social-deliveries" => vm.Deliveries.Count > 0,
        "social-webhooks" => vm.Secret != null && vm.Webhooks.Count == 2,
        _ => true,
    };
}
#endif
