using System.ComponentModel;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Shell;
using AlUmmahNow.Studio.Social;

namespace AlUmmahNow.Studio.Linux;

/// <summary>
/// Studio → Social, as on the web and on Windows: Connected accounts (Connect X, Telegram, Bluesky or Mastodon; the
/// language and what each account posts; Reconnect, Disconnect), Post text (a template per kind and language, placeholder
/// chips, and a preview per network cut as the sender cuts it), Recent posts (Try again, Post as a link instead), Scheduler
/// tools (the feeds, with Copy) and Webhooks (Add with the secret shown once, On, Send test, New secret, Remove).
/// </summary>
public sealed class SocialPage
{
    [Flags]
    private enum Part
    {
        None = 0,
        Accounts = 1,
        Templates = 2,
        Deliveries = 4,
        Feeds = 8,
        Webhooks = 16,
        State = 32,
        All = 63,
    }

    private sealed record Cell(Gtk.TextView View, Gtk.TextBuffer Buffer, Gtk.Label Problems, Gtk.Box Preview);

    private readonly Localizer _l;
    private readonly SocialViewModel _vm;
    private readonly Func<DateTimeOffset> _now;
    private readonly Action<string> _openHelp;
    private readonly Gtk.Box _page;
    private readonly Gtk.Spinner _loading = Gtk.Spinner.New();
    private readonly Gtk.Box _error = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
    private readonly Gtk.Box _content = Gtk.Box.New(Gtk.Orientation.Vertical, 16);
    private readonly Gtk.Box _accountsCard;
    private readonly Gtk.Box _networks = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
    private readonly Gtk.Box _connect = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
    private readonly Gtk.Label _accountsNotice = Ui.Label("");
    private readonly Gtk.Box _accountList = Gtk.Box.New(Gtk.Orientation.Vertical, 12);
    private readonly Gtk.Box _templatesCard;
    private readonly Dictionary<string, Cell> _cells = new(StringComparer.Ordinal);
    private readonly Gtk.Label _templatesNotice = Ui.Label("");
    private readonly Gtk.Button _saveTemplates;
    private readonly Gtk.Box _deliveriesCard;
    private readonly Gtk.Label _deliveriesNotice = Ui.Label("");
    private readonly Gtk.Box _deliveryList = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
    private readonly Gtk.Box _feedsCard;
    private readonly Gtk.DropDown _feedLanguage;
    private readonly Gtk.Box _feedList = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
    private readonly Gtk.Box _webhooksCard;
    private readonly Gtk.Button _addWebhook;
    private readonly Gtk.Box _webhookForm = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
    private readonly Gtk.Entry _webhookUrl = Gtk.Entry.New();
    private readonly Dictionary<string, Gtk.CheckButton> _webhookEvents = new(StringComparer.Ordinal);
    private readonly Gtk.Label _webhookError = Ui.Label("");
    private Gtk.Button _createWebhook = null!;
    private readonly Gtk.Box _secret = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
    private readonly Gtk.Label _webhooksNotice = Ui.Label("");
    private readonly Gtk.Box _webhookList = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
    private readonly Gtk.Label _webhookLimit = Ui.Label("", dim: true);
    private Part _pending;
    private bool _syncing;

    public SocialPage(Localizer l, SocialViewModel vm, Gtk.Window window, Action<string> openHelp, Func<DateTimeOffset>? now = null)
    {
        _l = l;
        _vm = vm;
        _openHelp = openHelp;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _vm.Confirm = ConfirmKeys.For(window, l);
        _vm.Language = () => l.Language;
        _vm.CopyText = text => Gdk.Display.GetDefault()?.GetClipboard().SetText(text);
        Root = Gtk.ScrolledWindow.New();
        _page = Ui.Page(16);
        Root.SetChild(_page);

        _page.Append(Ui.Heading(l["studio.social.title"]));
        _page.Append(Ui.Label(l["studio.social.intro"], dim: true));
        _loading.SetSizeRequest(32, 32);
        _loading.SetHalign(Gtk.Align.Center);
        _page.Append(_loading);
        _error.Append(Ui.Label(l["studio.social.loadFailed"]));
        var retry = Ui.Button(l["studio.social.retry"], () => _ = _vm.LoadAsync());
        retry.SetHalign(Gtk.Align.Start);
        _error.Append(retry);
        _page.Append(_error);
        _page.Append(_content);

        // Connected accounts
        (_accountsCard, var accounts) = Section("studio.social.accounts.heading", null, null);
        accounts.Append(_networks);
        accounts.Append(_connect);
        accounts.Append(_accountsNotice);
        accounts.Append(_accountList);

        // Post text
        _saveTemplates = Ui.Button(l["studio.social.templates.save"], () => _ = _vm.SaveTemplatesAsync(), "suggested-action");
        (_templatesCard, var templates) = Section("studio.social.templates.heading", "studio.social.templates.intro", null);
        templates.Append(Ui.Label(l["studio.social.templates.hint"], dim: true));
        foreach (var e in SocialRules.Events) templates.Append(TemplateGroup(e));
        templates.Append(_templatesNotice);
        var templateActions = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        templateActions.SetHalign(Gtk.Align.End);
        templateActions.Append(Ui.Button(l["studio.social.templates.reset"], _vm.ResetTemplates));
        templateActions.Append(_saveTemplates);
        templates.Append(templateActions);

        // Recent posts
        (_deliveriesCard, var deliveries) = Section("studio.social.deliveries.heading", null, null);
        deliveries.Append(_deliveriesNotice);
        deliveries.Append(_deliveryList);

        // Scheduler tools
        _feedLanguage = Gtk.DropDown.NewFromStrings(new[] { l["studio.social.languages.en"], l["studio.social.languages.ar"] });
        Ui.Say(_feedLanguage, l["studio.social.feeds.language"]);
        _feedLanguage.OnNotify += (_, e) =>
        {
            if (!_syncing && e.Pspec.GetName() == "selected") _vm.FeedLanguage = _feedLanguage.GetSelected() == 1 ? "ar" : "en";
        };
        var feedAction = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        var feedLabel = Ui.Label(l["studio.social.feeds.language"]);
        feedLabel.SetValign(Gtk.Align.Center);
        feedAction.Append(feedLabel);
        feedAction.Append(_feedLanguage);
        (_feedsCard, var feeds) = Section("studio.social.feeds.heading", "studio.social.feeds.intro", feedAction);
        feeds.Append(_feedList);
        var help = Gtk.LinkButton.NewWithLabel("", l["studio.social.feeds.help"]);
        help.SetHalign(Gtk.Align.Start);
        help.OnActivateLink += (_, _) =>
        {
            _openHelp(l.Language);
            return true;
        };
        feeds.Append(help);

        // Webhooks
        _addWebhook = Ui.Button(l["studio.social.webhooks.add"], _vm.StartAddingWebhook);
        (_webhooksCard, var webhooks) = Section("studio.social.webhooks.heading", "studio.social.webhooks.intro", _addWebhook);
        BuildWebhookForm();
        webhooks.Append(_webhookForm);
        webhooks.Append(_secret);
        webhooks.Append(_webhooksNotice);
        webhooks.Append(_webhookList);
        webhooks.Append(_webhookLimit);

        _vm.PropertyChanged += OnChanged;
        Render(Part.All);
    }

    public Gtk.ScrolledWindow Root { get; }

    /// <summary>The page has its data and nothing is being saved, for CI frames.</summary>
    public bool IsSettled => !_vm.IsLoading && _vm.Busy == null && _pending == Part.None;

    private (Gtk.Box Card, Gtk.Box Body) Section(string titleKey, string? introKey, Gtk.Widget? action)
    {
        var card = Ui.Card(12);
        var head = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        var titles = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
        titles.SetHexpand(true);
        titles.Append(Ui.CardTitle(_l[titleKey]));
        if (introKey != null) titles.Append(Ui.Label(_l[introKey], dim: true));
        head.Append(titles);
        if (action != null)
        {
            action.SetValign(Gtk.Align.Start);
            head.Append(action);
        }
        card.Append(head);
        var body = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
        card.Append(body);
        _content.Append(card);
        return (card, body);
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        var part = e.PropertyName switch
        {
            nameof(SocialViewModel.IsLoading) or nameof(SocialViewModel.LoadFailed) => Part.State,
            nameof(SocialViewModel.Accounts) => Part.Accounts | Part.Templates,
            nameof(SocialViewModel.Available) or nameof(SocialViewModel.AskingFor) or nameof(SocialViewModel.TelegramCode)
                or nameof(SocialViewModel.WaitingFor) or nameof(SocialViewModel.AccountsNotice) => Part.Accounts,
            nameof(SocialViewModel.DraftVersion) or nameof(SocialViewModel.Templates) or nameof(SocialViewModel.Preview) or nameof(SocialViewModel.TemplatesNotice) => Part.Templates,
            nameof(SocialViewModel.Deliveries) or nameof(SocialViewModel.DeliveriesNotice) => Part.Deliveries,
            nameof(SocialViewModel.Feeds) or nameof(SocialViewModel.FeedLanguage) => Part.Feeds,
            nameof(SocialViewModel.Webhooks) or nameof(SocialViewModel.IsAddingWebhook) or nameof(SocialViewModel.WebhookFieldError) or nameof(SocialViewModel.Secret)
                or nameof(SocialViewModel.WebhooksNotice) or nameof(SocialViewModel.WebhookLimit) or nameof(SocialViewModel.WebhookEvents) => Part.Webhooks,
            nameof(SocialViewModel.Busy) => Part.Accounts | Part.Templates | Part.Deliveries | Part.Webhooks,
            null => Part.All,
            _ => Part.None,
        };
        if (part == Part.None) return;
        // Coalesced and after the signal that changed it, so a check box is never rebuilt inside its own handler
        var idle = _pending == Part.None;
        _pending |= part;
        if (!idle) return;
        GLib.Functions.IdleAdd(0, () =>
        {
            var parts = _pending;
            _pending = Part.None;
            Render(parts);
            return false;
        });
    }

    private void Render(Part parts)
    {
        if (parts.HasFlag(Part.State) || parts == Part.All)
        {
            _loading.SetSpinning(_vm.IsLoading);
            _loading.SetVisible(_vm.IsLoading);
            _error.SetVisible(_vm.LoadFailed && !_vm.IsLoading);
            _content.SetVisible(!_vm.IsLoading && !_vm.LoadFailed);
        }
        if (parts.HasFlag(Part.Accounts)) RenderAccounts();
        if (parts.HasFlag(Part.Templates)) RenderTemplates();
        if (parts.HasFlag(Part.Deliveries)) RenderDeliveries();
        if (parts.HasFlag(Part.Feeds)) RenderFeeds();
        if (parts.HasFlag(Part.Webhooks)) RenderWebhooks();
    }

    private static void Notice(Gtk.Label label, SocialNotice? notice, Localizer l)
    {
        label.RemoveCssClass("error");
        label.RemoveCssClass("success");
        if (notice != null) label.AddCssClass(notice.IsError ? "error" : "success");
        Ui.Status(label, notice?.Text(l));
    }

    private static Gtk.Label Pill(string text, string tone)
    {
        var pill = Gtk.Label.New(text);
        pill.AddCssClass("pill-tag");
        pill.AddCssClass(tone switch { "ok" => "good", "error" => "bad", "warn" => "busy", _ => "quiet" });
        pill.SetMarginStart(0);
        pill.SetMarginEnd(0);
        pill.SetMarginTop(0);
        pill.SetMarginBottom(0);
        pill.SetValign(Gtk.Align.Center);
        return pill;
    }

    private static Gtk.Widget Mark(string network, int size = 40) =>
        Ui.Avatar(network switch { "x" => "X", "telegram" => "TG", "bluesky" => "BS", _ => "M" }, null, size, person: false);

    private string Network(string network) => _l["studio.social.networks." + network];

    private static Gtk.Label Muted(string text)
    {
        var label = Ui.Label(text, dim: true);
        label.AddCssClass("caption");
        return label;
    }

    /// <summary>A Copy button that says "Copied" for two seconds.</summary>
    private Gtk.Button CopyButton(string labelKey, string copiedKey, Action copy)
    {
        Gtk.Button? button = null;
        button = Ui.Button(_l[labelKey], () =>
        {
            copy();
            button!.SetLabel(_l[copiedKey]);
            GLib.Functions.TimeoutAdd(0, 2000, () =>
            {
                button.SetLabel(_l[labelKey]);
                return false;
            });
        });
        return button;
    }

    // ---------------------------------------------------------------- Connected accounts

    private void RenderAccounts()
    {
        Ui.Clear(_networks);
        if (_vm.HasNetworks)
        {
            var grid = Gtk.FlowBox.New();
            grid.SetSelectionMode(Gtk.SelectionMode.None);
            grid.SetHomogeneous(true);
            grid.SetMinChildrenPerLine(1);
            grid.SetMaxChildrenPerLine(2);
            grid.SetColumnSpacing(12);
            grid.SetRowSpacing(12);
            Ui.Say(grid, _l["studio.social.accounts.connect"]);
            foreach (var network in SocialRules.Networks.Where(_vm.IsAvailableNetwork))
            {
                var tile = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
                tile.AddCssClass("card");
                tile.AddCssClass("aun-pad");
                tile.Append(Mark(network));
                var name = Ui.Label(Network(network));
                name.AddCssClass("heading");
                name.SetHexpand(true);
                name.SetValign(Gtk.Align.Center);
                tile.Append(name);
                var connect = Ui.Button(_l["studio.social.accounts.connect"], () => _ = _vm.ConnectAsync(network));
                connect.SetValign(Gtk.Align.Center);
                connect.SetSensitive(!_vm.IsBusyWith("connect-" + network));
                Ui.Say(connect, _l.Format("studio.social.accounts.connectNetwork", Network(network)));
                tile.Append(connect);
                grid.Append(tile);
            }
            _networks.Append(grid);
        }

        Ui.Clear(_connect);
        if (_vm.AskingFor is { } asking) _connect.Append(AskForm(asking));
        if (_vm.TelegramCode != null) _connect.Append(TelegramPanel());
        if (_vm.WaitingFor is { } waiting) _connect.Append(BrowserPanel(waiting));
        _connect.SetVisible(_connect.GetFirstChild() != null);
        Notice(_accountsNotice, _vm.AccountsNotice, _l);

        Ui.Clear(_accountList);
        if (_vm.Accounts.Count == 0) _accountList.Append(Ui.Label(_l["studio.social.accounts.none"], dim: true));
        foreach (var account in _vm.Accounts) _accountList.Append(AccountCard(account));
    }

    private Gtk.Widget AskForm(string network)
    {
        var form = Ui.Card(8);
        var entry = Gtk.Entry.New();
        entry.SetText(_vm.AskedValue);
        Ui.SetTextDirection(entry, false);
        entry.SetInputHints(Gtk.InputHints.NoSpellcheck);
        entry.OnChanged += (_, _) => _vm.AskedValue = entry.GetText();
        entry.OnActivate += (_, _) => _ = _vm.ContinueAsync();
        var label = _l[network == "bluesky" ? "studio.social.accounts.blueskyHandle" : "studio.social.accounts.mastodonInstance"];
        Ui.Say(entry, label);
        form.Append(Ui.LabelledAbove(label, entry));
        form.Append(Muted(_l[network == "bluesky" ? "studio.social.accounts.blueskyHandleHint" : "studio.social.accounts.mastodonInstanceHint"]));
        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        var go = Ui.Button(_l["studio.social.accounts.continue"], () => _ = _vm.ContinueAsync(), "suggested-action");
        go.SetSensitive(_vm.CanContinue);
        row.Append(go);
        row.Append(Ui.Button(_l["studio.social.accounts.cancel"], _vm.CancelConnect));
        form.Append(row);
        // Continue follows the typing without rebuilding the form
        _vm.PropertyChanged += Follow;
        form.OnUnrealize += (_, _) => _vm.PropertyChanged -= Follow;
        GLib.Functions.IdleAdd(0, () =>
        {
            entry.GrabFocus();
            return false;
        });
        return form;

        void Follow(object? s, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(SocialViewModel.CanContinue)) go.SetSensitive(_vm.CanContinue);
        }
    }

    private Gtk.Widget TelegramPanel()
    {
        var panel = Ui.Card(8);
        panel.Append(Ui.CardTitle(_l["studio.social.accounts.telegram.heading"]));
        panel.Append(Ui.Label(_l.Format("studio.social.accounts.telegram.step1", _vm.TelegramBot ?? "")));
        panel.Append(Ui.Label(_l["studio.social.accounts.telegram.step2"]));
        var codeRow = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        var code = Gtk.Label.New(_vm.TelegramCode);
        code.AddCssClass("monospace");
        code.AddCssClass("title-3");
        code.SetSelectable(true);
        Ui.SetTextDirection(code, false);
        Ui.Say(code, _vm.TelegramCode ?? "");
        codeRow.Append(code);
        codeRow.Append(CopyButton("studio.social.accounts.telegram.copyCode", "studio.social.accounts.telegram.copied", _vm.CopyTelegramCode));
        panel.Append(codeRow);
        var waiting = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        waiting.Append(WaitingIcon());
        waiting.Append(Muted(_l["studio.social.accounts.telegram.waiting"] + " " + _l.Plural("studio.social.accounts.telegram.expires", SocialRules.TelegramCodeMinutes)));
        panel.Append(waiting);
        var cancel = Ui.Button(_l["studio.social.accounts.cancel"], _vm.CancelConnect);
        cancel.SetHalign(Gtk.Align.Start);
        panel.Append(cancel);
        return panel;
    }

    private Gtk.Widget BrowserPanel(string network)
    {
        var panel = Ui.Card(8);
        panel.Append(Ui.CardTitle(_l["studio.social.accounts.browser.heading"]));
        panel.Append(Ui.Label(_l.Format("studio.social.accounts.browser.body", Network(network))));
        var waiting = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        waiting.Append(WaitingIcon());
        waiting.Append(Muted(_l.Format("studio.social.accounts.browser.waiting", Network(network))));
        panel.Append(waiting);
        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        row.Append(Ui.Button(_l["studio.social.accounts.browser.openAgain"], _vm.OpenAgain));
        row.Append(Ui.Button(_l["studio.social.accounts.cancel"], _vm.CancelConnect));
        panel.Append(row);
        return panel;
    }

    private static Gtk.Widget WaitingIcon()
    {
        // Under CI's software Cairo full-redraw (GSK_DEBUG=full-redraw), a continuously spinning Gtk.Spinner
        // repaints this large page at 60Hz and starves GTK's AT-SPI D-Bus replies until the scenario exits.
        // Render the same symbolic glyph statically in demo frames and spin normally for users.
        if (AlUmmahNow.App.Demo.DemoHooks.Demo)
        {
            var icon = Gtk.Image.NewFromIconName("aun-process-working-symbolic");
            icon.SetPixelSize(16);
            return icon;
        }
        var spin = Gtk.Spinner.New();
        spin.SetSpinning(true);
        return spin;
    }

    private Gtk.Widget AccountCard(SocialAccount account)
    {
        var busy = _vm.IsBusyWith(account.Id);
        var body = Gtk.Box.New(Gtk.Orientation.Vertical, 12);
        var head = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        head.Append(Mark(account.Network));
        var who = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
        who.SetHexpand(true);
        var name = Ui.Label(string.IsNullOrEmpty(account.DisplayName) ? account.Handle : account.DisplayName);
        name.AddCssClass("heading");
        who.Append(name);
        if (SocialViewModel.SafeHttpUrl(account.ProfileUrl) is { } profile)
        {
            var handle = Gtk.LinkButton.NewWithLabel(profile, account.Handle);
            handle.SetHalign(Gtk.Align.Start);
            Ui.SetTextDirection(handle, false);
            handle.OnActivateLink += (_, _) =>
            {
                _vm.OpenUrl(profile);
                return true;
            };
            who.Append(handle);
        }
        else
        {
            var handle = Muted(account.Handle);
            Ui.SetTextDirection(handle, false);
            who.Append(handle);
        }
        head.Append(who);
        head.Append(Pill(_l["studio.social.accounts.status." + account.Status], SocialViewModel.StatusTone(account)));
        body.Append(head);

        var language = Gtk.DropDown.NewFromStrings(new[] { _l["studio.social.languages.en"], _l["studio.social.languages.ar"] });
        language.SetSelected(account.Language == "ar" ? 1u : 0u);
        language.SetSensitive(!busy);
        language.SetHalign(Gtk.Align.Start);
        Ui.Say(language, _l["studio.social.accounts.postsIn"]);
        language.OnNotify += (sender, e) =>
        {
            if (e.Pspec.GetName() == "selected") _ = _vm.SetLanguageAsync(account, language.GetSelected() == 1 ? "ar" : "en");
        };
        body.Append(Ui.LabelledAbove(_l["studio.social.accounts.postsIn"], language));

        var rules = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
        var legend = Ui.Label(_l["studio.social.accounts.rulesHeading"]);
        legend.AddCssClass("heading");
        rules.Append(legend);
        foreach (var e in SocialRules.Events) rules.Append(RuleRow(account, e, busy));
        body.Append(rules);

        var footer = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        footer.SetHalign(Gtk.Align.End);
        footer.SetHexpand(true);
        if (!account.IsActive && _vm.IsAvailableNetwork(account.Network))
        {
            footer.Append(Ui.Button(_l["studio.social.accounts.reconnect"], () => _ = _vm.ConnectAsync(account.Network), "suggested-action"));
        }
        var disconnect = Ui.Button(_l["studio.social.accounts.disconnect"], () => _ = _vm.DisconnectAsync(account), "flat");
        disconnect.SetSensitive(!busy);
        footer.Append(disconnect);
        return Ui.Card(body, footer);
    }

    private Gtk.Widget RuleRow(SocialAccount account, string socialEvent, bool busy)
    {
        var rule = account.RuleFor(socialEvent);
        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        row.AddCssClass("card");
        row.AddCssClass("aun-pad");
        var on = Gtk.CheckButton.NewWithLabel(_l["studio.social.events." + socialEvent]);
        on.SetActive(rule?.Enabled == true);
        on.SetSensitive(!busy && account.IsActive);
        on.SetHexpand(true);
        on.OnToggled += (_, _) => _ = _vm.SetRuleAsync(account, socialEvent, enabled: on.GetActive());
        row.Append(on);
        var formats = SocialRules.FormatsFor(socialEvent);
        if (formats.Count > 1 && rule?.Enabled == true)
        {
            var label = Muted(_l["studio.social.accounts.format"]);
            label.SetValign(Gtk.Align.Center);
            row.Append(label);
            var format = Gtk.DropDown.NewFromStrings(formats.Select(f => _l["studio.social.accounts.formats." + f]).ToArray());
            format.SetSelected((uint)Math.Max(0, formats.ToList().IndexOf(rule.Format)));
            format.SetSensitive(!busy);
            Ui.Say(format, _l["studio.social.accounts.format"]);
            format.OnNotify += (sender, e) =>
            {
                if (e.Pspec.GetName() == "selected") _ = _vm.SetRuleAsync(account, socialEvent, format: formats[(int)format.GetSelected()]);
            };
            row.Append(format);
        }
        if (account.Network == "x" && rule?.Enabled == true && rule.Format == "video")
        {
            var box = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
            box.Append(row);
            var link = Gtk.CheckButton.NewWithLabel(_l["studio.social.accounts.includeLink"]);
            link.SetActive(rule.IncludeLink);
            link.SetSensitive(!busy);
            link.SetMarginStart(12);
            link.OnToggled += (_, _) => _ = _vm.SetRuleAsync(account, socialEvent, includeLink: link.GetActive());
            box.Append(link);
            row.RemoveCssClass("card");
            row.RemoveCssClass("aun-pad");
            var frame = Gtk.Box.New(Gtk.Orientation.Vertical, 0);
            frame.AddCssClass("card");
            frame.AddCssClass("aun-pad");
            frame.Append(box);
            return frame;
        }
        return row;
    }

    // ---------------------------------------------------------------- Post text

    private Gtk.Widget TemplateGroup(string socialEvent)
    {
        var group = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        var legend = Ui.Label(_l["studio.social.events." + socialEvent]);
        legend.AddCssClass("heading");
        group.Append(legend);
        var columns = Gtk.Box.New(Gtk.Orientation.Horizontal, 16);
        columns.SetHomogeneous(true);
        foreach (var lang in SocialRules.Languages) columns.Append(TemplateCell(socialEvent, lang));
        group.Append(columns);
        return group;
    }

    private Gtk.Widget TemplateCell(string socialEvent, string lang)
    {
        var cell = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
        cell.Append(Muted(_l["studio.social.languages." + lang]));
        // The placeholders wrap: four of them (a post's) are wider than a column of a narrow window, and a row that
        // could not wrap pushed the second language's column out of the window
        var chips = Gtk.FlowBox.New();
        chips.SetSelectionMode(Gtk.SelectionMode.None);
        chips.SetMaxChildrenPerLine(8);
        chips.SetColumnSpacing(6);
        chips.SetRowSpacing(6);
        chips.SetHomogeneous(false);
        Ui.Say(chips, _l.Join(new[] { _l["studio.social.events." + socialEvent], _l["studio.social.languages." + lang] }));
        var view = Gtk.TextView.New();
        var buffer = view.GetBuffer();
        foreach (var field in SocialRules.FieldsFor(socialEvent))
        {
            var chip = Gtk.Button.NewWithLabel("+ " + _l["studio.social.templates.fields." + field]);
            chip.AddCssClass("pill");
            chip.AddCssClass("flat");
            Ui.Say(chip, _l.Format("studio.social.templates.insert", _l["studio.social.templates.fields." + field]));
            chip.OnClicked += (_, _) =>
            {
                // At the cursor, over any selection, and the typing goes on after it
                buffer.DeleteSelection(true, true);
                buffer.InsertAtCursor("{" + field + "}", -1);
                view.GrabFocus();
            };
            chips.Append(chip);
            // Tab goes from button to button, not through the FlowBox's own child holders
            if (chip.GetParent() is Gtk.FlowBoxChild holder) holder.SetFocusable(false);
        }
        cell.Append(chips);
        view.SetWrapMode(Gtk.WrapMode.WordChar);
        view.SetSizeRequest(-1, 72);
        view.SetTopMargin(6);
        view.SetBottomMargin(6);
        view.SetLeftMargin(8);
        view.SetRightMargin(8);
        Ui.SetTextDirection(view, lang == "ar");
        Ui.Say(view, _l.Join(new[] { _l["studio.social.events." + socialEvent], _l["studio.social.languages." + lang] }));
        buffer.SetText(_vm.TemplateBody(socialEvent, lang), -1);
        buffer.OnChanged += (_, _) =>
        {
            if (_syncing) return;
            buffer.GetBounds(out var s, out var e);
            _vm.SetTemplate(socialEvent, lang, buffer.GetText(s, e, false));
        };
        var frame = Gtk.Frame.New(null);
        frame.SetChild(view);
        cell.Append(frame);
        var problems = Ui.Label("");
        problems.AddCssClass("error");
        problems.AddCssClass("caption");
        cell.Append(problems);
        var preview = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
        preview.AddCssClass("card");
        preview.AddCssClass("aun-pad");
        cell.Append(preview);
        _cells[socialEvent + "|" + lang] = new Cell(view, buffer, problems, preview);
        return cell;
    }

    private void RenderTemplates()
    {
        foreach (var e in SocialRules.Events)
        {
            foreach (var lang in SocialRules.Languages)
            {
                var c = _cells[e + "|" + lang];
                var body = _vm.TemplateBody(e, lang);
                c.Buffer.GetBounds(out var s, out var end);
                if (c.Buffer.GetText(s, end, false) != body)
                {
                    _syncing = true;
                    c.Buffer.SetText(body, -1);
                    _syncing = false;
                }
                var problems = _vm.TemplateProblems(e, lang);
                Ui.Status(c.Problems, problems.Count == 0 ? null : string.Join(" ", problems.Select(p => _l["studio.social.templates.problems." + p])));
                c.Preview.SetVisible(problems.Count == 0);
                if (problems.Count == 0) FillPreview(c.Preview, e, lang);
            }
        }
        _saveTemplates.SetSensitive(_vm.CanSaveTemplates);
        Notice(_templatesNotice, _vm.TemplatesNotice, _l);
    }

    /// <summary>The sample is in the template's language, whatever the page's language (as on the web).</summary>
    private static string SampleTitle(string socialEvent, string lang) => new Localizer(lang)["studio.social.templates.sample." + socialEvent];

    private void FillPreview(Gtk.Box box, string socialEvent, string lang)
    {
        Ui.Clear(box);
        var p = _vm.PostPreview(socialEvent, lang, SampleTitle(socialEvent, lang));
        var head = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        var title = Muted(_l["studio.social.templates.preview"]);
        title.SetHexpand(true);
        head.Append(title);
        if (p.Targets.Count > 1)
        {
            var tabs = Gtk.Box.New(Gtk.Orientation.Horizontal, 0);
            tabs.AddCssClass("linked");
            Ui.Say(tabs, _l["studio.social.templates.previewFor"]);
            foreach (var t in p.Targets)
            {
                var tab = Gtk.ToggleButton.NewWithLabel(Network(t.Network));
                tab.SetActive(t.Network == p.Target?.Network);
                tab.OnToggled += (_, _) =>
                {
                    if (tab.GetActive() && t.Network != p.Target?.Network) _vm.PickPreview(socialEvent, lang, t.Network);
                    else if (!tab.GetActive() && t.Network == p.Target?.Network) tab.SetActive(true);
                };
                tabs.Append(tab);
            }
            head.Append(tabs);
        }
        else if (p.Target != null) head.Append(Muted(Network(p.Target.Network)));
        box.Append(head);
        var rtl = lang == "ar";
        Gtk.Label TextLabel()
        {
            var text = Ui.Label(p.Text);
            text.SetSelectable(true);
            Ui.SetTextDirection(text, rtl);
            return text;
        }
        // The picture this network shows with the post, where it shows it (SocialRules.PreviewShape)
        var shape = p.Shape;
        var photo = shape is { Kind: SocialPreviewShape.Photo, Image: { } } ? shape : null;
        if (photo != null)
        {
            // Telegram: the cover is the post's photo; the text is its caption, or a reply after it when too long
            var frame = Gtk.Box.New(Gtk.Orientation.Vertical, 0);
            frame.AddCssClass("card");
            frame.SetOverflow(Gtk.Overflow.Hidden);
            frame.Append(PreviewPicture(photo.Image!, _l["studio.social.templates.shape.cover"], card: false));
            if (!photo.Reply)
            {
                var caption = Gtk.Box.New(Gtk.Orientation.Vertical, 0);
                caption.AddCssClass("aun-pad");
                caption.Append(TextLabel());
                frame.Append(caption);
            }
            box.Append(frame);
            if (photo.Reply)
            {
                var reply = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
                reply.AddCssClass("card");
                reply.AddCssClass("aun-pad");
                reply.Append(Muted(_l["studio.social.templates.shape.reply"]));
                reply.Append(TextLabel());
                box.Append(reply);
            }
        }
        else box.Append(TextLabel());
        if (shape is { Kind: SocialPreviewShape.PageCard or SocialPreviewShape.UploadedCard })
        {
            box.Append(LinkCard(shape.Image, Value(p, "url"), Value(p, "title"), Value(p, "channel"), rtl));
        }
        if (shape is { Kind: SocialPreviewShape.Images, Image: { } first })
        {
            var frame = Gtk.Box.New(Gtk.Orientation.Vertical, 0);
            frame.AddCssClass("card");
            frame.SetOverflow(Gtk.Overflow.Hidden);
            frame.Append(PreviewPicture(first, "", card: false));
            box.Append(frame);
        }
        var foot = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        var source = Muted(_l[p.FromSample ? "studio.social.templates.fromSample" : "studio.social.templates.fromLatest"]);
        source.SetHexpand(true);
        foot.Append(source);
        if (photo != null)
        {
            // A photo's caption has its own limit (1,024); a longer text is not cut, it follows as a reply
            foot.Append(Muted(_l.Format("studio.social.templates.shape.captionCount", photo.CaptionLength, photo.CaptionLimit)));
        }
        else if (p.Composed is { } composed)
        {
            var count = Muted(_l.Format("studio.social.templates.count", composed.Length, composed.Limit));
            Ui.SetTextDirection(count, false);
            if (composed.Cut) count.AddCssClass("error");
            foot.Append(count);
        }
        box.Append(foot);
        if (shape != null && p.Target != null) box.Append(Muted(SocialViewModel.ShapeNote(shape, p.Target.Network, _l)));
        if (p.Composed is { Cut: true } cut && p.Target != null)
        {
            var line = Muted(_l.Format("studio.social.templates.cut", Network(p.Target.Network), cut.FullLength, cut.Limit));
            line.AddCssClass("error");
            box.Append(line);
        }
    }

    private static string Value(SocialPostPreview p, string key) => p.Values.TryGetValue(key, out var v) ? v : "";

    /// <summary>A link card the way X, Mastodon, Bluesky and Telegram's link preview show one: picture, site, title, channel.</summary>
    private static Gtk.Widget LinkCard(string? image, string url, string title, string channel, bool rtl)
    {
        var card = Gtk.Box.New(Gtk.Orientation.Vertical, 0);
        card.AddCssClass("card");
        card.SetOverflow(Gtk.Overflow.Hidden);
        if (image != null) card.Append(PreviewPicture(image, "", card: true));
        var words = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
        words.AddCssClass("aun-pad");
        var host = SocialViewModel.LinkHost(url);
        Gtk.Label? hostLabel = host.Length > 0 ? Muted(host) : null;
        if (hostLabel != null) words.Append(hostLabel);
        var heading = Ui.Label(title);
        heading.AddCssClass("heading");
        heading.SetLines(2);
        heading.SetEllipsize(Pango.EllipsizeMode.End);
        words.Append(heading);
        if (channel.Length > 0) words.Append(Muted(channel));
        card.Append(words);
        Ui.SetTextDirection(card, rtl);
        if (hostLabel != null)
        {
            // The host reads left to right but sits at the card's start (the right on an Arabic card)
            hostLabel.SetDirection(Gtk.TextDirection.Ltr);
            hostLabel.SetHalign(rtl ? Gtk.Align.End : Gtk.Align.Start);
            hostLabel.SetXalign(rtl ? 1 : 0);
        }
        return card;
    }

    private static readonly Dictionary<string, Gdk.Texture> Pictures = new(StringComparer.Ordinal);

    /// <summary>
    /// A preview picture as wide as its card, its height following that width the way the networks show it: a photo
    /// whole at its own shape (a cover 16:9), a link card at 1200x630. Shown once it loads, never as a broken or empty
    /// box (a cover still being made).
    /// </summary>
    private static Gtk.Widget PreviewPicture(string url, string name, bool card)
    {
        var picture = Gtk.Picture.New();
        picture.SetContentFit(card ? Gtk.ContentFit.Cover : Gtk.ContentFit.Contain);
        picture.SetCanShrink(true);
        picture.SetHexpand(true);
        // GtkPicture that can shrink asks for no height of its own, so a box gives it none: the height is set from the
        // width it gets, each frame (the same pattern as the Videos grid's thumbnails).
        var lastWidth = 0;
        picture.AddTickCallback((_, _) =>
        {
            var width = picture.GetWidth();
            var paintable = picture.GetPaintable();
            if (width <= 0 || width == lastWidth || paintable == null) return true;
            lastWidth = width;
            var ratio = card ? 630.0 / 1200.0
                : paintable.GetIntrinsicWidth() > 0 ? (double)paintable.GetIntrinsicHeight() / paintable.GetIntrinsicWidth() : 9.0 / 16.0;
            // A tall picture (an album's portrait image) stops at 480 px high
            picture.SetSizeRequest(-1, (int)Math.Min(480, Math.Round(width * ratio)));
            return true;
        });
        if (name.Length > 0) picture.SetAlternativeText(name);
        if (Pictures.TryGetValue(url, out var known))
        {
            picture.SetPaintable(known);
            return picture;
        }
        picture.SetVisible(false);
        _ = LoadAsync();
        return picture;

        async Task LoadAsync()
        {
            try
            {
                var data = await Ui.ThumbnailBytesAsync(url);
                var texture = Gdk.Texture.NewFromBytes(GLib.Bytes.New(data));
                Pictures[url] = texture;
                picture.SetPaintable(texture);
                picture.SetVisible(true);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException or InvalidOperationException or UriFormatException or GLib.GException)
            {
                // Hidden: the note under the preview still says how the network carries the picture.
            }
        }
    }

    // ---------------------------------------------------------------- Recent posts

    private void RenderDeliveries()
    {
        Notice(_deliveriesNotice, _vm.DeliveriesNotice, _l);
        Ui.Clear(_deliveryList);
        if (_vm.Deliveries.Count == 0)
        {
            _deliveryList.Append(Ui.Label(_l["studio.social.deliveries.none"], dim: true));
            return;
        }
        foreach (var d in _vm.Deliveries)
        {
            var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
            row.AddCssClass("card");
            row.AddCssClass("aun-pad");
            var mark = Mark(d.Network, 32);
            mark.SetValign(Gtk.Align.Start);
            row.Append(mark);
            var main = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
            main.SetHexpand(true);
            var title = Ui.VideoTitle(string.IsNullOrEmpty(d.EntityTitle) ? d.EntityId : d.EntityTitle!);
            title.AddCssClass("heading");
            main.Append(title);
            var when = d.UpdatedAt is { } at ? RelativeTime.Ago(_l, at, _now()) : "";
            main.Append(Muted(_l.Join(new[] { Network(d.Network), _l["studio.social.events." + d.Event], when })));
            if (d.IsFailed && !string.IsNullOrEmpty(d.Error))
            {
                var reason = Muted(_l[SocialViewModel.ReasonKey(d)]);
                reason.AddCssClass("error");
                main.Append(reason);
            }
            var actions = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
            if (d.Status == "sent" && SocialViewModel.SafeHttpUrl(d.RemoteUrl) != null)
            {
                var open = Gtk.LinkButton.NewWithLabel(d.RemoteUrl!, _l["studio.social.deliveries.open"]);
                open.SetHalign(Gtk.Align.Start);
                open.OnActivateLink += (_, _) =>
                {
                    _vm.OpenPost(d);
                    return true;
                };
                actions.Append(open);
            }
            if (SocialViewModel.CanRetry(d))
            {
                var asLink = SocialViewModel.RetriesAsLink(d);
                var retry = Ui.Button(_l[asLink ? "studio.social.deliveries.retryAsLink" : "studio.social.deliveries.retry"], () => _ = _vm.RetryAsync(d, asLink));
                retry.SetSensitive(!_vm.IsBusyWith(d.Id));
                actions.Append(retry);
            }
            if (actions.GetFirstChild() != null) main.Append(actions);
            row.Append(main);
            row.Append(Pill(_l["studio.social.deliveries.status." + d.Status], SocialViewModel.DeliveryTone(d)));
            _deliveryList.Append(row);
        }
    }

    // ---------------------------------------------------------------- Scheduler tools

    private void RenderFeeds()
    {
        _syncing = true;
        _feedLanguage.SetSelected(_vm.FeedLanguage == "ar" ? 1u : 0u);
        _syncing = false;
        Ui.Clear(_feedList);
        foreach (var kind in SocialRules.FeedKinds)
        {
            if (_vm.FeedUrl(kind) is not { } url) continue;
            var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
            row.AddCssClass("card");
            row.AddCssClass("aun-pad");
            var text = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
            text.SetHexpand(true);
            var name = Ui.Label(_l["studio.social.feeds.kinds." + kind]);
            name.AddCssClass("heading");
            text.Append(name);
            var link = Muted(url);
            link.AddCssClass("monospace");
            link.SetEllipsize(Pango.EllipsizeMode.Middle);
            link.SetSelectable(true);
            Ui.SetTextDirection(link, false);
            text.Append(link);
            row.Append(text);
            var copy = CopyButton("studio.social.feeds.copy", "studio.social.feeds.copied", () => _vm.CopyFeed(kind));
            copy.SetValign(Gtk.Align.Center);
            row.Append(copy);
            _feedList.Append(row);
        }
    }

    // ---------------------------------------------------------------- Webhooks

    private void BuildWebhookForm()
    {
        _webhookForm.AddCssClass("card");
        _webhookForm.AddCssClass("aun-pad");
        _webhookUrl.SetPlaceholderText("https://");
        _webhookUrl.SetInputPurpose(Gtk.InputPurpose.Url);
        Ui.SetTextDirection(_webhookUrl, false);
        Ui.Say(_webhookUrl, _l["studio.social.webhooks.url"]);
        _webhookUrl.OnChanged += (_, _) =>
        {
            if (!_syncing) _vm.WebhookUrl = _webhookUrl.GetText();
        };
        _webhookUrl.OnActivate += (_, _) => _ = _vm.CreateWebhookAsync();
        _webhookForm.Append(Ui.LabelledAbove(_l["studio.social.webhooks.url"], _webhookUrl));
        _webhookForm.Append(Muted(_l["studio.social.webhooks.urlHint"]));
        var legend = Ui.Label(_l["studio.social.webhooks.events"]);
        legend.AddCssClass("heading");
        _webhookForm.Append(legend);
        var events = Gtk.FlowBox.New();
        events.SetSelectionMode(Gtk.SelectionMode.None);
        events.SetMaxChildrenPerLine(2);
        foreach (var ev in SocialRules.WebhookEvents)
        {
            var check = Gtk.CheckButton.NewWithLabel(_l["studio.social.webhooks.eventNames." + SocialRules.WebhookEventKey(ev)]);
            check.OnToggled += (_, _) =>
            {
                if (!_syncing) _vm.SetWebhookEvent(ev, check.GetActive());
            };
            _webhookEvents[ev] = check;
            events.Append(check);
        }
        _webhookForm.Append(events);
        _webhookError.AddCssClass("error");
        _webhookForm.Append(_webhookError);
        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        var create = Ui.Button(_l["studio.social.webhooks.create"], () => _ = _vm.CreateWebhookAsync(), "suggested-action");
        row.Append(create);
        row.Append(Ui.Button(_l["studio.social.accounts.cancel"], _vm.CancelAddingWebhook));
        _webhookForm.Append(row);
        _createWebhook = create;
    }

    private void RenderWebhooks()
    {
        _addWebhook.SetVisible(_vm.CanAddWebhook);
        _webhookForm.SetVisible(_vm.IsAddingWebhook);
        _syncing = true;
        if (_webhookUrl.GetText() != _vm.WebhookUrl) _webhookUrl.SetText(_vm.WebhookUrl);
        foreach (var (ev, check) in _webhookEvents) check.SetActive(_vm.WebhookEvents.Contains(ev));
        _syncing = false;
        _createWebhook.SetSensitive(!_vm.IsBusyWith("create"));
        Ui.Status(_webhookError, _vm.WebhookFieldError is { } key ? _l[key] : null);

        Ui.Clear(_secret);
        if (_vm.Secret is { } secret)
        {
            _secret.AddCssClass("card");
            _secret.AddCssClass("aun-pad");
            var title = Ui.Label(_l["studio.social.webhooks.secretTitle"]);
            title.AddCssClass("heading");
            _secret.Append(title);
            _secret.Append(Muted(_l["studio.social.webhooks.secretOnce"]));
            var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
            var value = Gtk.Label.New(secret);
            value.AddCssClass("monospace");
            value.SetSelectable(true);
            value.SetWrap(true);
            value.SetWrapMode(Pango.WrapMode.Char);
            value.SetHexpand(true);
            value.SetXalign(0);
            Ui.SetTextDirection(value, false);
            row.Append(value);
            var copy = CopyButton("studio.social.webhooks.copySecret", "studio.social.feeds.copied", _vm.CopySecret);
            copy.SetValign(Gtk.Align.Center);
            row.Append(copy);
            _secret.Append(row);
        }
        _secret.SetVisible(_vm.Secret != null);
        Notice(_webhooksNotice, _vm.WebhooksNotice, _l);

        Ui.Clear(_webhookList);
        if (_vm.Webhooks.Count == 0 && !_vm.IsAddingWebhook) _webhookList.Append(Ui.Label(_l["studio.social.webhooks.none"], dim: true));
        foreach (var hook in _vm.Webhooks) _webhookList.Append(WebhookRow(hook));
        Ui.Status(_webhookLimit, _vm.AtWebhookLimit ? _l.Format("studio.social.webhooks.limit", _vm.WebhookLimit) : null);
    }

    private Gtk.Widget WebhookRow(SocialWebhook hook)
    {
        var busy = _vm.IsBusyWith(hook.Id);
        var body = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
        var head = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        var url = Ui.Label(hook.Url);
        url.AddCssClass("monospace");
        url.AddCssClass("heading");
        url.SetEllipsize(Pango.EllipsizeMode.Middle);
        url.SetHexpand(true);
        Ui.SetTextDirection(url, false);
        head.Append(url);
        var on = Gtk.CheckButton.NewWithLabel(_l["studio.social.webhooks.enabled"]);
        on.SetActive(hook.Enabled);
        on.SetSensitive(!busy);
        on.OnToggled += (_, _) => _ = _vm.ToggleWebhookAsync(hook, on.GetActive());
        head.Append(on);
        body.Append(head);
        body.Append(Muted(_l.Join(hook.Events.Select(e => _l["studio.social.webhooks.eventNames." + SocialRules.WebhookEventKey(e)]))));
        if (hook.LastDeliveryAt is { } last)
        {
            var status = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
            status.Append(Muted(_l["studio.social.webhooks.lastStatus"]));
            status.Append(Pill(_l.InDigits(hook.LastStatus ?? ""), SocialViewModel.WebhookTone(hook)));
            status.Append(Muted(RelativeTime.Ago(_l, last, _now())));
            body.Append(status);
        }
        var footer = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        var test = Ui.Button(_l["studio.social.webhooks.test"], () => _ = _vm.TestWebhookAsync(hook));
        test.SetSensitive(!busy && hook.Enabled);
        footer.Append(test);
        var rotate = Ui.Button(_l["studio.social.webhooks.rotate"], () => _ = _vm.RotateSecretAsync(hook));
        rotate.SetSensitive(!busy);
        footer.Append(rotate);
        var remove = Ui.Button(_l["studio.social.webhooks.remove"], () => _ = _vm.RemoveWebhookAsync(hook), "flat");
        remove.SetSensitive(!busy);
        footer.Append(remove);
        return Ui.Card(body, footer);
    }

    // ---------------------------------------------------------------- CI

    /// <summary>The card a CI frame shows, at the top of the page.</summary>
    public void ScrollTo(string section)
    {
        Gtk.Widget? card = section switch
        {
            "accounts" => _accountsCard,
            "templates" => _templatesCard,
            // The community posts' template (the last), with its heading
            "templates-post" => _cells["post|en"].View,
            // The new videos' template (the first)
            "templates-video" => _cells["video|en"].View,
            "deliveries" => _deliveriesCard,
            "webhooks" => _webhooksCard,
            _ => null,
        };
        if (card == null || Root.GetVadjustment() is not { } v) return;
        var above = section is "templates-post" or "templates-video" ? 72 : 12;
        GLib.Functions.TimeoutAdd(0, 300, () =>
        {
            if (card.ComputeBounds(_page, out var at)) v.SetValue(Math.Min(Math.Max(0, at.GetY() - above), v.GetUpper() - v.GetPageSize()));
            return false;
        });
    }
}
