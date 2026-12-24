using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Shell;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.Social;

/// <summary>A line under one of the page's cards: an i18n key, whether it is an error, and its arguments.</summary>
public sealed record SocialNotice(string Key, bool IsError, params object[] Args)
{
    public string Text(Localizer l) => Args.Length == 0 ? l[Key] : l.Format(Key, Args);
}

/// <summary>
/// One preview under a template: the tabs, the network shown, the text and its count, and the picture that network
/// shows with the post (<see cref="SocialRules.PreviewShape"/>; null without a network) with the values it was filled
/// in with (the link card's title, channel and link).
/// </summary>
public sealed record SocialPostPreview(IReadOnlyList<SocialPreviewTarget> Targets, SocialPreviewTarget? Target, string Text, SocialPostText? Composed, bool FromSample)
{
    public SocialPreviewShape? Shape { get; init; }
    public IReadOnlyDictionary<string, string> Values { get; init; } = new Dictionary<string, string>();
}

/// <summary>
/// Studio → Social, as on the web (<c>components/studio/social/SocialStudio.tsx</c>, wiki AUN-SOCIAL, SOC-1): connected
/// X, Telegram, Bluesky and Mastodon accounts with the language and what each posts; the post text per kind and language
/// with placeholders and a per-network preview cut by the sender's own rules; recent posts with Try again or Post as a link
/// instead; the channel's feeds for scheduler tools; and signed webhooks (the secret shown once, Send test, New secret).
/// Shown when <c>socialAutopost</c> is on to roles with <c>channel.edit</c>; the API checks every call again.
/// </summary>
/// <remarks>
/// The web connects in the same tab: the network sends the person back to web Studio, which links the account. Studio
/// opens that page in the browser instead and watches the channel's accounts until the new one is there, as it watches
/// a Telegram code until it has been posted.
/// </remarks>
public sealed partial class SocialViewModel : ObservableObject
{
    /// <summary>How often a connection in progress is checked (the web polls a Telegram code every 4 s).</summary>
    public static readonly TimeSpan PollEvery = TimeSpan.FromSeconds(4);

    /// <summary>How long Studio waits for the browser to come back before saying it took too long.</summary>
    public static readonly TimeSpan BrowserWait = TimeSpan.FromMinutes(15);

    private static readonly Logger Logger = Log.For("social");

    /// <summary>Error codes with their own message (<c>studio.social.errors.*</c>); anything else is the generic one.</summary>
    public static readonly IReadOnlyList<string> ErrorCodes = new[]
    {
        "invalid_handle", "invalid_instance", "handle_not_found", "instance_unreachable", "oauth_denied", "oauth_expired", "oauth_failed", "already_connected_elsewhere",
    };

    /// <summary>Webhook errors with their own message (<c>studio.social.webhooks.errors.*</c>).</summary>
    public static readonly IReadOnlyList<string> WebhookErrorCodes = new[]
    {
        "invalid_url", "https_required", "credentials_not_allowed", "port_not_allowed", "ip_not_allowed", "private_host", "own_host", "too_long", "events_required", "webhook_limit",
    };

    private readonly StudioShellViewModel _shell;
    private readonly IStudioSocialApi _api;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly Dictionary<string, string> _drafts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _previewPicks = new(StringComparer.Ordinal);
    private int _loadGeneration;
    private CancellationTokenSource? _watch;

    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private bool _loadFailed;
    [ObservableProperty] private IReadOnlyList<SocialAccount> _accounts = Array.Empty<SocialAccount>();
    [ObservableProperty] private IReadOnlyList<SocialTemplate> _templates = Array.Empty<SocialTemplate>();
    [ObservableProperty] private IReadOnlyList<SocialDelivery> _deliveries = Array.Empty<SocialDelivery>();
    [ObservableProperty] private IReadOnlyList<SocialWebhook> _webhooks = Array.Empty<SocialWebhook>();
    [ObservableProperty] private IReadOnlyList<string> _available = Array.Empty<string>();
    [ObservableProperty] private IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> _feeds = new Dictionary<string, IReadOnlyDictionary<string, string>>();
    [ObservableProperty] private int _webhookLimit = SocialRules.MaxWebhooks;
    [ObservableProperty] private SocialPreview? _preview;

    /// <summary>The account, delivery or webhook a call is running for ("connect-x", "templates", "create" …).</summary>
    [ObservableProperty] private string? _busy;

    // Connected accounts
    [ObservableProperty] private string? _askingFor;
    [ObservableProperty] private string _askedValue = "";
    [ObservableProperty] private string? _telegramCode;
    [ObservableProperty] private string? _telegramBot;
    [ObservableProperty] private string? _waitingFor;
    [ObservableProperty] private string? _waitingUrl;
    [ObservableProperty] private SocialNotice? _accountsNotice;

    // Post text
    [ObservableProperty] private int _draftVersion;
    [ObservableProperty] private SocialNotice? _templatesNotice;

    // Recent posts
    [ObservableProperty] private SocialNotice? _deliveriesNotice;

    // Feeds
    [ObservableProperty] private string _feedLanguage = "en";

    // Webhooks
    [ObservableProperty] private bool _isAddingWebhook;
    [ObservableProperty] private string _webhookUrl = "";
    [ObservableProperty] private IReadOnlyList<string> _webhookEvents = SocialRules.WebhookEvents.ToList();
    [ObservableProperty] private string? _webhookFieldError;
    [ObservableProperty] private string? _secretFor;
    [ObservableProperty] private string? _secret;
    [ObservableProperty] private SocialNotice? _webhooksNotice;

    public SocialViewModel(StudioShellViewModel shell, IStudioSocialApi api, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _shell = shell;
        _api = api;
        _delay = delay ?? ((t, ct) => Task.Delay(t, ct));
        _shell.ChannelChanged += (_, _) => OnChannelChanged();
        _shell.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(StudioShellViewModel.Features)) OnFeaturesChanged();
        };
    }

    private string? _loadedChannelId;

    /// <summary>Asks before Disconnect, New secret and Remove by i18n key ("&lt;key&gt;.heading", "&lt;key&gt;", "&lt;key&gt;.ok").</summary>
    public Func<string, object[], Task<bool>> Confirm { get; set; } = (_, _) => Task.FromResult(false);

    /// <summary>Opens a network's sign-in page or a posted item in the browser.</summary>
    public Action<string> OpenUrl { get; set; } = _ => { };

    public Func<string, bool> CopyText { get; set; } = _ => false;

    /// <summary>The page language: new accounts post in it, and the network sends the person back to web Studio in it.</summary>
    public Func<string> Language { get; set; } = () => "ar";

    public StudioChannel? ActiveChannel => _shell.ActiveChannel;

    /// <summary>The nav item: owners and channel admins (<c>channel.edit</c>), while <c>socialAutopost</c> is on.</summary>
    public bool IsAvailable => _shell.Features.IsOn(UserFeatures.SocialAutopost) && _shell.ActiveChannel?.Can("channel.edit") == true;

    public bool HasNetworks => Available.Count > 0;

    public bool CanAddWebhook => !IsAddingWebhook && Webhooks.Count < WebhookLimit;

    public bool AtWebhookLimit => Webhooks.Count >= WebhookLimit;

    public bool IsBusyWith(string id) => Busy == id;

    public bool IsAvailableNetwork(string network) => Available.Contains(network);

    /// <summary>The account's status pill: Connected, Reconnect needed, or an error.</summary>
    public static string StatusTone(SocialAccount account) => account.Status switch
    {
        "active" => "ok",
        "needs_reconnect" => "warn",
        _ => "error",
    };

    public static string DeliveryTone(SocialDelivery d) => d.Status switch
    {
        "sent" => "ok",
        "failed" => "error",
        "blocked" => "warn",
        _ => "muted",
    };

    public static string WebhookTone(SocialWebhook hook) => hook.LastStatus == null ? "muted" : hook.LastOk ? "ok" : "error";

    /// <summary>A failed post can be tried again; a video too long or too large for the network can go out as a link.</summary>
    public static bool CanRetry(SocialDelivery d) => d.Status == "failed";

    public static bool RetriesAsLink(SocialDelivery d) => d.Status == "failed" && d.Format == "video" && SocialRules.LinkFixes(d.Error);

    public static string ReasonKey(SocialDelivery d) => "studio.social.deliveries.reasons." + (SocialRules.FailureReason(d.Error) == "network_not_configured" ? "generic" : SocialRules.FailureReason(d.Error));

    /// <summary>One line under the preview: how <paramref name="network"/> carries the picture.</summary>
    public static string ShapeNote(SocialPreviewShape shape, string network, Localizer l)
    {
        var name = l["studio.social.networks." + network];
        return shape.Kind switch
        {
            SocialPreviewShape.Video => l.Format("studio.social.templates.shape.asVideo", name),
            SocialPreviewShape.Images => l["studio.social.templates.shape.images"],
            SocialPreviewShape.Photo => shape.Reply ? l.Format("studio.social.templates.shape.photoThenReply", shape.CaptionLimit) : l["studio.social.templates.shape.photo"],
            SocialPreviewShape.UploadedCard => l["studio.social.templates.shape.uploadedCard"],
            SocialPreviewShape.PageCard => network == "telegram" ? l["studio.social.templates.shape.linkPreview"] : l.Format("studio.social.templates.shape.pageCard", name),
            _ => l["studio.social.templates.shape.noLink"],
        };
    }

    /// <summary>A link card's site line: the link's host, or empty.</summary>
    public static string LinkHost(string? url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp) ? uri.Host : "";

    /// <summary>The feed URL of <paramref name="kind"/> in the chosen feed language, or null.</summary>
    public string? FeedUrl(string kind) => Feeds.TryGetValue(kind, out var byLang) && byLang.TryGetValue(FeedLanguage, out var url) && !string.IsNullOrEmpty(url) ? url : null;

    public static string ErrorKey(string? code) =>
        code != null && ErrorCodes.Contains(code) ? "studio.social.errors." + code : "studio.social.errors.generic";

    public static string WebhookErrorKey(string? code) =>
        code != null && WebhookErrorCodes.Contains(code) ? "studio.social.webhooks.errors." + code : ErrorKey(code);

    private static string? Code(Exception e) => e is StudioApiException api ? api.Code : null;

    private void ResetState()
    {
        Interlocked.Increment(ref _loadGeneration);
        _loadedChannelId = null;
        StopWatching();
        Accounts = Array.Empty<SocialAccount>();
        Templates = Array.Empty<SocialTemplate>();
        Deliveries = Array.Empty<SocialDelivery>();
        Webhooks = Array.Empty<SocialWebhook>();
        Available = Array.Empty<string>();
        Preview = null;
        _drafts.Clear();
        _previewPicks.Clear();
        AskingFor = null;
        AskedValue = "";
        Busy = null;
        IsLoading = false;
        LoadFailed = false;
        IsAddingWebhook = false;
        WebhookUrl = "";
        WebhookEvents = SocialRules.WebhookEvents.ToList();
        Secret = null;
        SecretFor = null;
        ClearNotices();
    }

    private void OnChannelChanged()
    {
        ResetState();
        OnPropertyChanged(nameof(ActiveChannel));
        OnPropertyChanged(nameof(IsAvailable));
        if (IsAvailable) _ = LoadAsync();
    }

    private void OnFeaturesChanged()
    {
        OnPropertyChanged(nameof(IsAvailable));
        if (!IsAvailable)
        {
            ResetState();
            return;
        }
        if (_shell.ActiveChannel is { } channel && _loadedChannelId != channel.Id && !IsLoading)
        {
            _ = LoadAsync();
        }
    }

    private void ClearNotices()
    {
        AccountsNotice = null;
        TemplatesNotice = null;
        DeliveriesNotice = null;
        WebhooksNotice = null;
        WebhookFieldError = null;
    }

    partial void OnAvailableChanged(IReadOnlyList<string> value) => OnPropertyChanged(nameof(HasNetworks));

    partial void OnWebhooksChanged(IReadOnlyList<SocialWebhook> value)
    {
        OnPropertyChanged(nameof(CanAddWebhook));
        OnPropertyChanged(nameof(AtWebhookLimit));
    }

    partial void OnIsAddingWebhookChanged(bool value) => OnPropertyChanged(nameof(CanAddWebhook));

    partial void OnWebhookLimitChanged(int value)
    {
        OnPropertyChanged(nameof(CanAddWebhook));
        OnPropertyChanged(nameof(AtWebhookLimit));
    }

    public async Task LoadAsync()
    {
        if (_shell.ActiveAccount == null || _shell.ActiveChannel is not { } channel || !IsAvailable) return;
        var gen = Interlocked.Increment(ref _loadGeneration);
        IsLoading = true;
        LoadFailed = false;
        FeedLanguage = Language() == "ar" ? "ar" : "en";
        try
        {
            var o = await _api.OverviewAsync(channel.Id);
            if (gen != _loadGeneration) return;
            _loadedChannelId = channel.Id;
            Apply(o);
        }
        catch (Exception e)
        {
            if (gen != _loadGeneration) return;
            Logger.Warn("Social overview failed", e);
            LoadFailed = true;
        }
        finally
        {
            if (gen == _loadGeneration) IsLoading = false;
        }
    }

    private void Apply(SocialOverview o)
    {
        Available = o.Available;
        Feeds = o.Feeds;
        WebhookLimit = o.WebhookLimit;
        Preview = o.Preview;
        Accounts = o.Accounts;
        Deliveries = o.Deliveries;
        Webhooks = o.Webhooks;
        Templates = o.Templates;
        _drafts.Clear();
        foreach (var t in o.Templates) _drafts[t.Event + "|" + t.Lang] = t.Body;
        DraftVersion++;
    }

    // ---------------------------------------------------------------- Connected accounts

    /// <summary>Connect: Bluesky and Mastodon first ask for the handle or server; X opens its page; Telegram shows a code.</summary>
    public Task ConnectAsync(string network)
    {
        if (network == "bluesky" || network == "mastodon")
        {
            StopWatching();
            AskingFor = network;
            AskedValue = "";
            return Task.CompletedTask;
        }
        return StartAsync(network, null, null);
    }

    public bool CanContinue => AskingFor != null && AskedValue.Trim().Length > 0 && Busy == null;

    partial void OnAskedValueChanged(string value) => OnPropertyChanged(nameof(CanContinue));

    partial void OnAskingForChanged(string? value) => OnPropertyChanged(nameof(CanContinue));

    partial void OnBusyChanged(string? value) => OnPropertyChanged(nameof(CanContinue));

    public Task ContinueAsync()
    {
        if (!CanContinue) return Task.CompletedTask;
        var network = AskingFor!;
        return network == "bluesky" ? StartAsync(network, AskedValue, null) : StartAsync(network, null, AskedValue);
    }

    public void CancelConnect()
    {
        StopWatching();
        AskingFor = null;
        AskedValue = "";
    }

    private void StopWatching()
    {
        _watch?.Cancel();
        _watch = null;
        TelegramCode = null;
        TelegramBot = null;
        WaitingFor = null;
        WaitingUrl = null;
    }

    private async Task StartAsync(string network, string? handle, string? instance)
    {
        if (_shell.ActiveChannel is not { } channel) return;
        StopWatching();
        Busy = "connect-" + network;
        AccountsNotice = null;
        try
        {
            var lang = Language() == "ar" ? "ar" : "en";
            var r = await _api.ConnectAsync(channel.Id, network, lang, lang, handle, instance);
            AskingFor = null;
            AskedValue = "";
            var watch = new CancellationTokenSource();
            _watch = watch;
            if (r.IsTelegram && !string.IsNullOrEmpty(r.Code))
            {
                TelegramCode = r.Code;
                TelegramBot = "@" + r.BotUsername;
                _ = WatchTelegramAsync(channel.Id, r.Code!, watch.Token);
            }
            else if (SafeHttpUrl(r.AuthorizeUrl) is { } url)
            {
                WaitingFor = network;
                WaitingUrl = url;
                OpenUrl(url);
                _ = WatchBrowserAsync(channel.Id, network, watch.Token);
            }
            else AccountsNotice = new SocialNotice("studio.social.errors.generic", true);
        }
        catch (Exception e)
        {
            AccountsNotice = new SocialNotice(ErrorKey(Code(e)), true);
        }
        finally
        {
            Busy = null;
        }
    }

    /// <summary>The network's page again, after the person closed it.</summary>
    public void OpenAgain()
    {
        if (WaitingUrl != null) OpenUrl(WaitingUrl);
    }

    public bool CopyTelegramCode()
    {
        return TelegramCode != null && CopyText(TelegramCode);
    }

    private async Task WatchTelegramAsync(string channelId, string code, CancellationToken ct)
    {
        var rounds = (int)(TimeSpan.FromMinutes(SocialRules.TelegramCodeMinutes).Ticks / PollEvery.Ticks);
        for (var i = 0; i < rounds && !ct.IsCancellationRequested; i++)
        {
            try
            {
                await _delay(PollEvery, ct);
                if (await _api.TelegramPendingAsync(channelId, code, ct)) continue;
                if (ct.IsCancellationRequested) return;
                await ConnectedAsync(channelId, "telegram");
                return;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception e)
            {
                Logger.Warn("Telegram code check failed", e);
            }
        }
        if (ct.IsCancellationRequested) return;
        StopWatching();
        AccountsNotice = new SocialNotice("studio.social.errors.oauth_expired", true);
    }

    private async Task WatchBrowserAsync(string channelId, string network, CancellationToken ct)
    {
        // Done when the network has an account that is new, or connected again (Reconnect), since Connect was pressed
        var before = Accounts.Where(a => a.Network == network).ToDictionary(a => a.Id, a => (a.IsActive, a.ConnectedAt), StringComparer.Ordinal);
        var rounds = (int)(BrowserWait.Ticks / PollEvery.Ticks);
        for (var i = 0; i < rounds && !ct.IsCancellationRequested; i++)
        {
            try
            {
                await _delay(PollEvery, ct);
                var o = await _api.OverviewAsync(channelId, ct);
                if (ct.IsCancellationRequested) return;
                var linked = o.Accounts.Any(a => a.Network == network && a.IsActive
                    && (!before.TryGetValue(a.Id, out var was) || !was.IsActive || was.ConnectedAt != a.ConnectedAt));
                if (!linked) continue;
                Accounts = o.Accounts;
                StopWatching();
                AccountsNotice = new SocialNotice("studio.social.accounts.connected", false, "studio.social.networks." + network);
                return;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception e)
            {
                Logger.Warn("Social account check failed", e);
            }
        }
        if (ct.IsCancellationRequested) return;
        StopWatching();
        AccountsNotice = new SocialNotice("studio.social.errors.oauth_expired", true);
    }

    private async Task ConnectedAsync(string channelId, string network)
    {
        var gen = _loadGeneration;
        try
        {
            var accounts = (await _api.OverviewAsync(channelId)).Accounts;
            if (gen != _loadGeneration) return;
            Accounts = accounts;
        }
        catch (Exception e)
        {
            if (gen != _loadGeneration) return;
            Logger.Warn("Social overview failed", e);
        }
        if (gen != _loadGeneration) return;
        StopWatching();
        AccountsNotice = new SocialNotice("studio.social.accounts.connected", false, "studio.social.networks." + network);
    }

    /// <summary>Only http(s) pages are opened (the web's <c>safeHttpUrl</c>).</summary>
    public static string? SafeHttpUrl(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp) ? u.AbsoluteUri : null;

    public Task SetLanguageAsync(SocialAccount account, string language) =>
        language == account.Language ? Task.CompletedTask : SaveAccountAsync(account, language, null, null);

    /// <summary>A rule's box, format or "Add the link"; the change shows at once and is put back if saving fails.</summary>
    public Task SetRuleAsync(SocialAccount account, string socialEvent, bool? enabled = null, string? format = null, bool? includeLink = null)
    {
        var rules = account.RulesWith(socialEvent, enabled, format, includeLink);
        var shown = account.Copy();
        shown.Rules = rules;
        return SaveAccountAsync(account, null, rules, shown);
    }

    private async Task SaveAccountAsync(SocialAccount account, string? language, IReadOnlyList<SocialRule>? rules, SocialAccount? shown)
    {
        if (_shell.ActiveChannel is not { } channel) return;
        var gen = _loadGeneration;
        var before = Accounts;
        Busy = account.Id;
        AccountsNotice = null;
        if (shown != null) Accounts = Replace(before, shown);
        try
        {
            var saved = await _api.UpdateAccountAsync(channel.Id, account.Id, language, rules);
            if (gen != _loadGeneration) return;
            Accounts = Replace(Accounts, saved);
            AccountsNotice = new SocialNotice("studio.social.accounts.saved", false);
        }
        catch (Exception e)
        {
            if (gen != _loadGeneration) return;
            if (shown != null) Accounts = before;
            AccountsNotice = new SocialNotice(ErrorKey(Code(e)), true);
        }
        finally
        {
            if (gen == _loadGeneration) Busy = null;
        }
    }

    private static IReadOnlyList<SocialAccount> Replace(IReadOnlyList<SocialAccount> list, SocialAccount account) =>
        list.Select(a => a.Id == account.Id ? account : a).ToList();

    public async Task DisconnectAsync(SocialAccount account)
    {
        if (_shell.ActiveChannel is not { } channel) return;
        if (!await Confirm("studio.social.accounts.disconnectConfirm", new object[] { account.Handle, "studio.social.networks." + account.Network })) return;
        Busy = account.Id;
        try
        {
            await _api.DisconnectAsync(channel.Id, account.Id);
            Accounts = Accounts.Where(a => a.Id != account.Id).ToList();
            AccountsNotice = null;
        }
        catch (Exception e)
        {
            AccountsNotice = new SocialNotice(ErrorKey(Code(e)), true);
        }
        finally
        {
            Busy = null;
        }
    }

    // ---------------------------------------------------------------- Post text

    public string TemplateBody(string socialEvent, string lang) =>
        _drafts.TryGetValue(socialEvent + "|" + lang, out var body) ? body : SocialRules.DefaultTemplate(socialEvent);

    public void SetTemplate(string socialEvent, string lang, string body)
    {
        if (TemplateBody(socialEvent, lang) == body) return;
        _drafts[socialEvent + "|" + lang] = body ?? "";
        TemplatesNotice = null;
        DraftVersion++;
    }

    /// <summary>Puts <c>{field}</c> at the cursor (or over the selection); returns where the cursor goes after it.</summary>
    public int InsertField(string socialEvent, string lang, string field, int start, int end)
    {
        var value = TemplateBody(socialEvent, lang);
        start = Math.Clamp(start, 0, value.Length);
        end = Math.Clamp(end, start, value.Length);
        var token = "{" + field + "}";
        SetTemplate(socialEvent, lang, value[..start] + token + value[end..]);
        return start + token.Length;
    }

    public IReadOnlyList<string> TemplateProblems(string socialEvent, string lang) => SocialRules.TemplateProblems(socialEvent, TemplateBody(socialEvent, lang));

    private IReadOnlyList<SocialTemplate> DraftList() =>
        SocialRules.Events.SelectMany(e => SocialRules.Languages.Select(l => new SocialTemplate(e, l, TemplateBody(e, l)))).ToList();

    private static string Sorted(IEnumerable<SocialTemplate> list) =>
        string.Join("\u0001", list.OrderBy(t => t.Event + t.Lang, StringComparer.Ordinal).Select(t => t.Event + "|" + t.Lang + "|" + t.Body));

    /// <summary>The draft differs from what is saved (unsaved defaults count, as on the web).</summary>
    public bool IsTemplatesDirty => Sorted(_drafts.Select(d => new SocialTemplate(d.Key.Split('|')[0], d.Key.Split('|')[1], d.Value))) != Sorted(Templates);

    public bool TemplatesInvalid => SocialRules.Events.Any(e => SocialRules.Languages.Any(l => TemplateProblems(e, l).Count > 0));

    public bool CanSaveTemplates => IsTemplatesDirty && !TemplatesInvalid && Busy != "templates";

    /// <summary>"Use the default": every template back to the default text (saved with Save text).</summary>
    public void ResetTemplates()
    {
        foreach (var e in SocialRules.Events)
        {
            foreach (var l in SocialRules.Languages) _drafts[e + "|" + l] = SocialRules.DefaultTemplate(e);
        }
        TemplatesNotice = null;
        DraftVersion++;
    }

    public async Task SaveTemplatesAsync()
    {
        if (_shell.ActiveChannel is not { } channel || !CanSaveTemplates) return;
        Busy = "templates";
        TemplatesNotice = null;
        try
        {
            var saved = await _api.SaveTemplatesAsync(channel.Id, DraftList());
            Templates = saved;
            _drafts.Clear();
            foreach (var t in saved) _drafts[t.Event + "|" + t.Lang] = t.Body;
            DraftVersion++;
            TemplatesNotice = new SocialNotice("studio.social.templates.saved", false);
        }
        catch (Exception)
        {
            TemplatesNotice = new SocialNotice("studio.social.errors.generic", true);
        }
        finally
        {
            Busy = null;
        }
    }

    public void PickPreview(string socialEvent, string lang, string network)
    {
        _previewPicks[socialEvent + "|" + lang] = network;
        DraftVersion++;
    }

    /// <summary>What the post will look like on the picked (or first) connected network, filled in from the newest item or a sample.</summary>
    public SocialPostPreview PostPreview(string socialEvent, string lang, string sampleTitle)
    {
        var template = TemplateBody(socialEvent, lang);
        var targets = SocialRules.PreviewTargets(Accounts, socialEvent);
        _previewPicks.TryGetValue(socialEvent + "|" + lang, out var picked);
        var target = targets.FirstOrDefault(t => t.Network == picked) ?? targets.FirstOrDefault();
        var values = SocialRules.PreviewValues(socialEvent, lang, Preview, sampleTitle, out var fromSample);
        var composed = target == null ? null : SocialRules.ComposePostText(template, values, target.Network, socialEvent, target.Format, target.IncludeLink, target.Limit);
        var text = composed?.Text ?? SocialRules.RenderTemplate(template, values);
        var shape = target == null ? null : SocialRules.PreviewShape(target, socialEvent, lang, text, values.TryGetValue("url", out var url) ? url : "", Preview, fromSample);
        return new SocialPostPreview(targets, target, text, composed, fromSample) { Shape = shape, Values = values };
    }

    partial void OnTemplatesChanged(IReadOnlyList<SocialTemplate> value) => DraftVersion++;

    partial void OnAccountsChanged(IReadOnlyList<SocialAccount> value) => DraftVersion++;

    // ---------------------------------------------------------------- Recent posts

    public async Task RetryAsync(SocialDelivery item, bool asLink)
    {
        if (_shell.ActiveChannel is not { } channel) return;
        var gen = _loadGeneration;
        Busy = item.Id;
        DeliveriesNotice = null;
        try
        {
            await _api.RetryAsync(channel.Id, item.Id, asLink ? "link" : null);
            if (gen != _loadGeneration) return;
            Deliveries = Deliveries.Select(d =>
            {
                if (d.Id != item.Id) return d;
                var queued = d.Copy();
                queued.Status = "queued";
                queued.Error = null;
                if (asLink) queued.Format = "link";
                return queued;
            }).ToList();
            DeliveriesNotice = new SocialNotice("studio.social.deliveries.retried", false);
        }
        catch (Exception)
        {
            if (gen != _loadGeneration) return;
            DeliveriesNotice = new SocialNotice("studio.social.errors.generic", true);
        }
        finally
        {
            if (gen == _loadGeneration) Busy = null;
        }
    }

    public void OpenPost(SocialDelivery item)
    {
        if (item.Status == "sent" && SafeHttpUrl(item.RemoteUrl) is { } url) OpenUrl(url);
    }

    // ---------------------------------------------------------------- Feeds

    public bool CopyFeed(string kind)
    {
        return FeedUrl(kind) is { } url && CopyText(url);
    }

    // ---------------------------------------------------------------- Webhooks

    public void StartAddingWebhook()
    {
        WebhookUrl = "";
        WebhookEvents = SocialRules.WebhookEvents.ToList();
        WebhookFieldError = null;
        IsAddingWebhook = true;
    }

    public void CancelAddingWebhook()
    {
        IsAddingWebhook = false;
        WebhookFieldError = null;
    }

    public void SetWebhookEvent(string webhookEvent, bool on)
    {
        var list = WebhookEvents.Where(e => e != webhookEvent).ToList();
        if (on) list.Add(webhookEvent);
        WebhookEvents = SocialRules.WebhookEvents.Where(list.Contains).ToList();
    }

    public async Task CreateWebhookAsync()
    {
        if (_shell.ActiveChannel is not { } channel) return;
        // The API applies the full URL rule and names the problem; this only catches the obvious
        if (WebhookUrl.Trim().Length == 0)
        {
            WebhookFieldError = WebhookErrorKey("invalid_url");
            return;
        }
        if (WebhookEvents.Count == 0)
        {
            WebhookFieldError = WebhookErrorKey("events_required");
            return;
        }
        var gen = _loadGeneration;
        WebhookFieldError = null;
        Busy = "create";
        try
        {
            var created = await _api.CreateWebhookAsync(channel.Id, WebhookUrl.Trim(), WebhookEvents);
            if (gen != _loadGeneration) return;
            Webhooks = Webhooks.Concat(new[] { created.Webhook }).ToList();
            SecretFor = created.Webhook.Id;
            Secret = created.Secret;
            IsAddingWebhook = false;
            WebhookUrl = "";
        }
        catch (Exception e)
        {
            if (gen != _loadGeneration) return;
            WebhookFieldError = WebhookErrorKey(Code(e));
        }
        finally
        {
            if (gen == _loadGeneration) Busy = null;
        }
    }

    public async Task ToggleWebhookAsync(SocialWebhook hook, bool enabled)
    {
        if (_shell.ActiveChannel is not { } channel || hook.Enabled == enabled) return;
        Busy = hook.Id;
        try
        {
            var saved = await _api.UpdateWebhookAsync(channel.Id, hook.Id, enabled);
            Webhooks = Webhooks.Select(w => w.Id == hook.Id ? saved : w).ToList();
        }
        catch (Exception e)
        {
            WebhooksNotice = new SocialNotice(WebhookErrorKey(Code(e)), true);
            Webhooks = Webhooks.ToList();
        }
        finally
        {
            Busy = null;
        }
    }

    public async Task TestWebhookAsync(SocialWebhook hook)
    {
        if (_shell.ActiveChannel is not { } channel) return;
        Busy = hook.Id;
        try
        {
            await _api.TestWebhookAsync(channel.Id, hook.Id);
            WebhooksNotice = new SocialNotice("studio.social.webhooks.testSent", false);
        }
        catch (Exception e)
        {
            WebhooksNotice = new SocialNotice(WebhookErrorKey(Code(e)), true);
        }
        finally
        {
            Busy = null;
        }
    }

    public async Task RotateSecretAsync(SocialWebhook hook)
    {
        if (_shell.ActiveChannel is not { } channel) return;
        var gen = _loadGeneration;
        if (!await Confirm("studio.social.webhooks.rotateConfirm", Array.Empty<object>())) return;
        if (gen != _loadGeneration) return;
        Busy = hook.Id;
        try
        {
            var secret = await _api.RotateSecretAsync(channel.Id, hook.Id);
            if (gen != _loadGeneration) return;
            Secret = secret;
            SecretFor = hook.Id;
        }
        catch (Exception e)
        {
            if (gen != _loadGeneration) return;
            WebhooksNotice = new SocialNotice(WebhookErrorKey(Code(e)), true);
        }
        finally
        {
            if (gen == _loadGeneration) Busy = null;
        }
    }

    public async Task RemoveWebhookAsync(SocialWebhook hook)
    {
        if (_shell.ActiveChannel is not { } channel) return;
        if (!await Confirm("studio.social.webhooks.removeConfirm", new object[] { hook.Url })) return;
        Busy = hook.Id;
        try
        {
            await _api.DeleteWebhookAsync(channel.Id, hook.Id);
            Webhooks = Webhooks.Where(w => w.Id != hook.Id).ToList();
            if (SecretFor == hook.Id)
            {
                Secret = null;
                SecretFor = null;
            }
        }
        catch (Exception e)
        {
            WebhooksNotice = new SocialNotice(WebhookErrorKey(Code(e)), true);
        }
        finally
        {
            Busy = null;
        }
    }

    public bool CopySecret()
    {
        return Secret != null && CopyText(Secret);
    }
}
