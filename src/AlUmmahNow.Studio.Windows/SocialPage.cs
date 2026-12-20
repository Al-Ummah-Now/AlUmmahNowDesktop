using System.ComponentModel;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Shell;
using AlUmmahNow.Studio.Social;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace AlUmmahNow.Studio.WindowsApp;

/// <summary>
/// Studio → Social, as on the web and on Linux: Connected accounts (Connect X, Telegram, Bluesky or Mastodon; the
/// language and what each account posts; Reconnect, Disconnect), Post text (a template per kind and language, placeholder
/// chips, and a preview per network cut as the sender cuts it), Recent posts (Try again, Post as a link instead), Scheduler
/// tools (the feeds, with Copy) and Webhooks (Add with the secret shown once, On, Send test, New secret, Remove).
/// </summary>
internal sealed class SocialPage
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

    private sealed record Cell(TextBox Box, TextBlock Problems, StackPanel Preview);

    private readonly Localizer _l;
    private readonly SocialViewModel _vm;
    private readonly Func<DateTimeOffset> _now;
    private readonly Action<string> _openHelp;
    private readonly DispatcherQueue _queue;
    private readonly ProgressRing _loading = new() { IsActive = false, Width = 32, Height = 32, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly StackPanel _error = new() { Spacing = 8, Visibility = Visibility.Collapsed };
    private readonly StackPanel _content = new() { Spacing = 16 };
    private readonly FrameworkElement _accountsCard;
    private readonly StackPanel _networks = new() { Spacing = 8 };
    private readonly StackPanel _connect = new() { Spacing = 8 };
    private readonly TextBlock _accountsNotice = Notice();
    private readonly StackPanel _accountList = new() { Spacing = 12 };
    private readonly FrameworkElement _templatesCard;
    private readonly Dictionary<string, Cell> _cells = new(StringComparer.Ordinal);
    private readonly TextBlock _templatesNotice = Notice();
    private readonly Button _saveTemplates;
    private readonly FrameworkElement _deliveriesCard;
    private readonly TextBlock _deliveriesNotice = Notice();
    private readonly StackPanel _deliveryList = new() { Spacing = 8 };
    private readonly ComboBox _feedLanguage = new() { MinWidth = 140 };
    private readonly StackPanel _feedList = new() { Spacing = 8 };
    private readonly FrameworkElement _webhooksCard;
    private readonly Button _addWebhook;
    private readonly StackPanel _webhookForm = Ui.Card(8);
    private readonly TextBox _webhookUrl = new() { PlaceholderText = "https://", FlowDirection = FlowDirection.LeftToRight, InputScope = Scope(Microsoft.UI.Xaml.Input.InputScopeNameValue.Url) };
    private readonly Dictionary<string, CheckBox> _webhookEvents = new(StringComparer.Ordinal);
    private readonly TextBlock _webhookError = Notice();
    private Button _createWebhook = null!;
    private readonly StackPanel _secret = Ui.Card(6);
    private readonly TextBlock _webhooksNotice = Notice();
    private readonly StackPanel _webhookList = new() { Spacing = 8 };
    private readonly TextBlock _webhookLimit = Ui.Text("", dim: true);
    private Part _pending;
    private bool _syncing;

    public SocialPage(Localizer l, SocialViewModel vm, Func<XamlRoot?> root, Action<string> openHelp, Func<DateTimeOffset>? now = null)
    {
        _l = l;
        _vm = vm;
        _openHelp = openHelp;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _queue = DispatcherQueue.GetForCurrentThread();
        _vm.Confirm = ConfirmKeys.For(root, l);
        _vm.Language = () => l.Language;
        _vm.CopyText = Copy;
        Root = new StackPanel { Spacing = 16, Padding = new Thickness(20) };
        AutomationProperties.SetAutomationId(Root, "SocialPage");

        Root.Children.Add(Ui.Heading(l["studio.social.title"]));
        Root.Children.Add(Ui.Text(l["studio.social.intro"], dim: true));
        Root.Children.Add(_loading);
        _error.Children.Add(Ui.Text(l["studio.social.loadFailed"]));
        _error.Children.Add(Ui.Button(l["studio.social.retry"], () => _vm.LoadAsync()));
        Root.Children.Add(_error);
        Root.Children.Add(_content);

        // Connected accounts
        StackPanel body;
        (_accountsCard, body) = Section("studio.social.accounts.heading", null, null, "SocialAccounts");
        body.Children.Add(_networks);
        body.Children.Add(_connect);
        body.Children.Add(_accountsNotice);
        body.Children.Add(_accountList);

        // Post text
        _saveTemplates = Ui.Button(l["studio.social.templates.save"], () => _vm.SaveTemplatesAsync(), accent: true, id: "SocialTemplatesSave");
        (_templatesCard, body) = Section("studio.social.templates.heading", "studio.social.templates.intro", null, "SocialTemplates");
        body.Children.Add(Ui.Text(l["studio.social.templates.hint"], dim: true));
        foreach (var e in SocialRules.Events) body.Children.Add(TemplateGroup(e));
        body.Children.Add(_templatesNotice);
        var templateActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        templateActions.Children.Add(Ui.Button(l["studio.social.templates.reset"], _vm.ResetTemplates));
        templateActions.Children.Add(_saveTemplates);
        body.Children.Add(templateActions);

        // Recent posts
        (_deliveriesCard, body) = Section("studio.social.deliveries.heading", null, null, "SocialDeliveries");
        body.Children.Add(_deliveriesNotice);
        body.Children.Add(_deliveryList);

        // Scheduler tools
        _feedLanguage.Items.Add(l["studio.social.languages.en"]);
        _feedLanguage.Items.Add(l["studio.social.languages.ar"]);
        AutomationProperties.SetName(_feedLanguage, l["studio.social.feeds.language"]);
        AutomationProperties.SetAutomationId(_feedLanguage, "SocialFeedLanguage");
        _feedLanguage.SelectionChanged += (_, _) =>
        {
            if (!_syncing) _vm.FeedLanguage = _feedLanguage.SelectedIndex == 1 ? "ar" : "en";
        };
        var feedAction = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        feedAction.Children.Add(new TextBlock { Text = l["studio.social.feeds.language"], VerticalAlignment = VerticalAlignment.Center });
        feedAction.Children.Add(_feedLanguage);
        (_, body) = Section("studio.social.feeds.heading", "studio.social.feeds.intro", feedAction, "SocialFeeds");
        body.Children.Add(_feedList);
        var help = new HyperlinkButton { Content = l["studio.social.feeds.help"], Padding = new Thickness(0) };
        help.Click += (_, _) => _openHelp(l.Language);
        body.Children.Add(help);

        // Webhooks
        _addWebhook = Ui.Button(l["studio.social.webhooks.add"], _vm.StartAddingWebhook, id: "SocialWebhookAdd");
        (_webhooksCard, body) = Section("studio.social.webhooks.heading", "studio.social.webhooks.intro", _addWebhook, "SocialWebhooks");
        BuildWebhookForm();
        body.Children.Add(_webhookForm);
        body.Children.Add(_secret);
        body.Children.Add(_webhooksNotice);
        body.Children.Add(_webhookList);
        body.Children.Add(_webhookLimit);

        _vm.PropertyChanged += OnChanged;
        Render(Part.All);
    }

    public StackPanel Root { get; }

    /// <summary>The page has its data and nothing is being saved, for CI frames.</summary>
    public bool IsSettled => !_vm.IsLoading && _vm.Busy == null && _pending == Part.None;

    private static Microsoft.UI.Xaml.Input.InputScope Scope(Microsoft.UI.Xaml.Input.InputScopeNameValue name)
    {
        var scope = new Microsoft.UI.Xaml.Input.InputScope();
        scope.Names.Add(new Microsoft.UI.Xaml.Input.InputScopeName(name));
        return scope;
    }

    private static TextBlock Notice() => new() { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };

    private static void Copy(string text)
    {
        try
        {
            var package = new global::Windows.ApplicationModel.DataTransfer.DataPackage();
            package.SetText(text);
            global::Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
        }
        catch (Exception)
        {
        }
    }

    private (FrameworkElement Card, StackPanel Body) Section(string titleKey, string? introKey, FrameworkElement? action, string id)
    {
        var body = new StackPanel { Spacing = 10 };
        var head = new Grid { ColumnSpacing = 12 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var titles = new StackPanel { Spacing = 4 };
        var title = new TextBlock { Text = _l[titleKey], Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] };
        AutomationProperties.SetHeadingLevel(title, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        titles.Children.Add(title);
        if (introKey != null) titles.Children.Add(Ui.Text(_l[introKey], dim: true));
        head.Children.Add(titles);
        if (action != null)
        {
            action.VerticalAlignment = VerticalAlignment.Top;
            Grid.SetColumn(action, 1);
            head.Children.Add(action);
        }
        var all = new StackPanel { Spacing = 12 };
        all.Children.Add(head);
        all.Children.Add(body);
        var card = LanternGlass.Card(all);
        AutomationProperties.SetAutomationId(card, id);
        _content.Children.Add(card);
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
        // Coalesced and after the event that changed it, so a combo box is never rebuilt inside its own handler
        var first = _pending == Part.None;
        _pending |= part;
        if (!first) return;
        _queue.TryEnqueue(() =>
        {
            var parts = _pending;
            _pending = Part.None;
            Render(parts);
        });
    }

    private void Render(Part parts)
    {
        if (parts.HasFlag(Part.State) || parts == Part.All)
        {
            _loading.IsActive = _vm.IsLoading;
            _loading.Visibility = _vm.IsLoading ? Visibility.Visible : Visibility.Collapsed;
            _error.Visibility = _vm.LoadFailed && !_vm.IsLoading ? Visibility.Visible : Visibility.Collapsed;
            _content.Visibility = !_vm.IsLoading && !_vm.LoadFailed ? Visibility.Visible : Visibility.Collapsed;
        }
        if (parts.HasFlag(Part.Accounts)) RenderAccounts();
        if (parts.HasFlag(Part.Templates)) RenderTemplates();
        if (parts.HasFlag(Part.Deliveries)) RenderDeliveries();
        if (parts.HasFlag(Part.Feeds)) RenderFeeds();
        if (parts.HasFlag(Part.Webhooks)) RenderWebhooks();
    }

    private void Show(TextBlock line, SocialNotice? notice)
    {
        line.Foreground = notice is { IsError: true } ? Ui.Brush("SystemFillColorCriticalBrush") : Ui.Brush("SystemFillColorSuccessBrush");
        Ui.Status(line, notice?.Text(_l));
    }

    private static Border Pill(string text, string tone)
    {
        var brush = Ui.Brush(tone switch
        {
            "ok" => "SystemFillColorSuccessBrush",
            "error" => "SystemFillColorCriticalBrush",
            "warn" => "SystemFillColorCautionBrush",
            _ => "TextFillColorSecondaryBrush",
        });
        return new Border
        {
            Child = new TextBlock { Text = text, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = brush },
            Padding = new Thickness(10, 2, 10, 2), CornerRadius = new CornerRadius(999), BorderThickness = new Thickness(1), BorderBrush = brush,
            Background = LanternGlass.Res("StudioSelectedBrush"), VerticalAlignment = VerticalAlignment.Center,
        };
    }

    private static FrameworkElement Mark(string network, double size = 40) =>
        LanternGlass.Avatar(network switch { "x" => "X", "telegram" => "TG", "bluesky" => "BS", _ => "M" }, null, size, person: false);

    private string Network(string network) => _l["studio.social.networks." + network];

    private static TextBlock Muted(string text) => new()
    {
        Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = LanternGlass.Res("StudioMutedBrush"),
        TextReadingOrder = TextReadingOrder.DetectFromContent, VerticalAlignment = VerticalAlignment.Center,
    };

    private static TextBlock Ltr(string text, bool mono = false) => new()
    {
        Text = text, FlowDirection = FlowDirection.LeftToRight, TextTrimming = TextTrimming.CharacterEllipsis,
        FontFamily = mono ? new FontFamily("Cascadia Mono, Consolas") : FontFamily.XamlAutoFontFamily, IsTextSelectionEnabled = true,
    };

    /// <summary>A Copy button that says "Copied" for two seconds.</summary>
    private Button CopyButton(string labelKey, string copiedKey, Action copy, string? id = null)
    {
        var button = Ui.Button(_l[labelKey], () => { }, id: id);
        button.Click += (_, _) =>
        {
            copy();
            button.Content = _l[copiedKey];
            var timer = _queue.CreateTimer();
            timer.Interval = TimeSpan.FromSeconds(2);
            timer.IsRepeating = false;
            timer.Tick += (_, _) => button.Content = _l[labelKey];
            timer.Start();
        };
        return button;
    }

    private static ComboBox Choice(IEnumerable<string> items, int selected, string name)
    {
        var box = new ComboBox { MinWidth = 140 };
        foreach (var i in items) box.Items.Add(i);
        box.SelectedIndex = selected;
        AutomationProperties.SetName(box, name);
        return box;
    }

    // ---------------------------------------------------------------- Connected accounts

    private void RenderAccounts()
    {
        _networks.Children.Clear();
        if (_vm.HasNetworks)
        {
            var grid = new Grid { ColumnSpacing = 12, RowSpacing = 12 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            AutomationProperties.SetName(grid, _l["studio.social.accounts.connect"]);
            var i = 0;
            foreach (var network in SocialRules.Networks.Where(_vm.IsAvailableNetwork))
            {
                if (i % 2 == 0) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var tile = new Grid { ColumnSpacing = 12 };
                tile.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                tile.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                tile.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                tile.Children.Add(Mark(network));
                var name = new TextBlock { Text = Network(network), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(name, 1);
                tile.Children.Add(name);
                var connect = Ui.Button(_l["studio.social.accounts.connect"], () => _vm.ConnectAsync(network),
                    name: _l.Format("studio.social.accounts.connectNetwork", Network(network)), id: "SocialConnect-" + network);
                connect.IsEnabled = !_vm.IsBusyWith("connect-" + network);
                connect.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(connect, 2);
                tile.Children.Add(connect);
                var card = Ui.Card();
                card.Children.Add(tile);
                Grid.SetRow(card, i / 2);
                Grid.SetColumn(card, i % 2);
                grid.Children.Add(card);
                i++;
            }
            _networks.Children.Add(grid);
        }

        _connect.Children.Clear();
        if (_vm.AskingFor is { } asking) _connect.Children.Add(AskForm(asking));
        if (_vm.TelegramCode != null) _connect.Children.Add(TelegramPanel());
        if (_vm.WaitingFor is { } waiting) _connect.Children.Add(BrowserPanel(waiting));
        _connect.Visibility = _connect.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        Show(_accountsNotice, _vm.AccountsNotice);

        _accountList.Children.Clear();
        if (_vm.Accounts.Count == 0) _accountList.Children.Add(Ui.Text(_l["studio.social.accounts.none"], dim: true));
        foreach (var account in _vm.Accounts) _accountList.Children.Add(AccountCard(account));
    }

    private FrameworkElement AskForm(string network)
    {
        var form = Ui.Card(8);
        var label = _l[network == "bluesky" ? "studio.social.accounts.blueskyHandle" : "studio.social.accounts.mastodonInstance"];
        var entry = new TextBox { Header = label, Text = _vm.AskedValue, FlowDirection = FlowDirection.LeftToRight, IsSpellCheckEnabled = false };
        AutomationProperties.SetAutomationId(entry, "SocialConnectInput");
        form.Children.Add(entry);
        form.Children.Add(Muted(_l[network == "bluesky" ? "studio.social.accounts.blueskyHandleHint" : "studio.social.accounts.mastodonInstanceHint"]));
        var row = Ui.Row();
        var go = Ui.Button(_l["studio.social.accounts.continue"], () => _vm.ContinueAsync(), accent: true, id: "SocialConnectContinue");
        go.IsEnabled = _vm.CanContinue;
        row.Children.Add(go);
        row.Children.Add(Ui.Button(_l["studio.social.accounts.cancel"], _vm.CancelConnect));
        form.Children.Add(row);
        entry.TextChanged += (_, _) =>
        {
            _vm.AskedValue = entry.Text;
            go.IsEnabled = _vm.CanContinue;
        };
        entry.KeyDown += (_, e) =>
        {
            if (e.Key == global::Windows.System.VirtualKey.Enter) Ui.Observe(_vm.ContinueAsync(), "ContinueAsync");
        };
        entry.Loaded += (_, _) => entry.Focus(FocusState.Programmatic);
        return form;
    }

    private FrameworkElement TelegramPanel()
    {
        var panel = Ui.Card(8);
        AutomationProperties.SetAutomationId(panel, "SocialTelegramCode");
        panel.Children.Add(new TextBlock { Text = _l["studio.social.accounts.telegram.heading"], FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        panel.Children.Add(Ui.Text(_l.Format("studio.social.accounts.telegram.step1", _vm.TelegramBot ?? "")));
        panel.Children.Add(Ui.Text(_l["studio.social.accounts.telegram.step2"]));
        var row = Ui.Row();
        var code = Ltr(_vm.TelegramCode ?? "", mono: true);
        code.FontSize = 20;
        code.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetAutomationId(code, "SocialTelegramCodeValue");
        row.Children.Add(code);
        row.Children.Add(CopyButton("studio.social.accounts.telegram.copyCode", "studio.social.accounts.telegram.copied", _vm.CopyTelegramCode));
        panel.Children.Add(row);
        var waiting = Ui.Row();
        waiting.Children.Add(new ProgressRing { IsActive = true, Width = 16, Height = 16 });
        waiting.Children.Add(Muted(_l["studio.social.accounts.telegram.waiting"] + " " + _l.Plural("studio.social.accounts.telegram.expires", SocialRules.TelegramCodeMinutes)));
        panel.Children.Add(waiting);
        panel.Children.Add(Ui.Button(_l["studio.social.accounts.cancel"], _vm.CancelConnect));
        return panel;
    }

    private FrameworkElement BrowserPanel(string network)
    {
        var panel = Ui.Card(8);
        AutomationProperties.SetAutomationId(panel, "SocialBrowserWait");
        panel.Children.Add(new TextBlock { Text = _l["studio.social.accounts.browser.heading"], FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        panel.Children.Add(Ui.Text(_l.Format("studio.social.accounts.browser.body", Network(network))));
        var waiting = Ui.Row();
        waiting.Children.Add(new ProgressRing { IsActive = true, Width = 16, Height = 16 });
        waiting.Children.Add(Muted(_l.Format("studio.social.accounts.browser.waiting", Network(network))));
        panel.Children.Add(waiting);
        var row = Ui.Row();
        row.Children.Add(Ui.Button(_l["studio.social.accounts.browser.openAgain"], _vm.OpenAgain));
        row.Children.Add(Ui.Button(_l["studio.social.accounts.cancel"], _vm.CancelConnect));
        panel.Children.Add(row);
        return panel;
    }

    private FrameworkElement AccountCard(SocialAccount account)
    {
        var busy = _vm.IsBusyWith(account.Id);
        var body = new StackPanel { Spacing = 12 };
        var head = new Grid { ColumnSpacing = 12 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(Mark(account.Network));
        var who = new StackPanel { Spacing = 2 };
        who.Children.Add(new TextBlock
        {
            Text = string.IsNullOrEmpty(account.DisplayName) ? account.Handle : account.DisplayName, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap, TextReadingOrder = TextReadingOrder.DetectFromContent,
        });
        if (SocialViewModel.SafeHttpUrl(account.ProfileUrl) is { } profile)
        {
            var handle = new HyperlinkButton { Content = Ltr(account.Handle), Padding = new Thickness(0) };
            handle.Click += (_, _) => _vm.OpenUrl(profile);
            who.Children.Add(handle);
        }
        else who.Children.Add(Ltr(account.Handle));
        Grid.SetColumn(who, 1);
        head.Children.Add(who);
        var pill = Pill(_l["studio.social.accounts.status." + account.Status], SocialViewModel.StatusTone(account));
        AutomationProperties.SetAutomationId(pill, "SocialAccountStatus");
        Grid.SetColumn(pill, 2);
        head.Children.Add(pill);
        body.Children.Add(head);

        var language = Choice(new[] { _l["studio.social.languages.en"], _l["studio.social.languages.ar"] }, account.Language == "ar" ? 1 : 0, _l["studio.social.accounts.postsIn"]);
        language.Header = _l["studio.social.accounts.postsIn"];
        language.IsEnabled = !busy;
        language.SelectionChanged += (_, _) => Ui.Observe(_vm.SetLanguageAsync(account, language.SelectedIndex == 1 ? "ar" : "en"), "SetLanguageAsync");
        body.Children.Add(language);

        var rules = new StackPanel { Spacing = 6 };
        rules.Children.Add(new TextBlock { Text = _l["studio.social.accounts.rulesHeading"], FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        foreach (var e in SocialRules.Events) rules.Children.Add(RuleRow(account, e, busy));
        body.Children.Add(rules);

        var footer = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        if (!account.IsActive && _vm.IsAvailableNetwork(account.Network))
        {
            footer.Children.Add(Ui.Button(_l["studio.social.accounts.reconnect"], () => _vm.ConnectAsync(account.Network), accent: true, id: "SocialReconnect"));
        }
        var disconnect = Ui.Button(_l["studio.social.accounts.disconnect"], () => _vm.DisconnectAsync(account), id: "SocialDisconnect");
        disconnect.IsEnabled = !busy;
        footer.Children.Add(disconnect);
        var card = LanternGlass.Card(body, footer);
        AutomationProperties.SetAutomationId(card, "SocialAccount-" + account.Network);
        return card;
    }

    private FrameworkElement RuleRow(SocialAccount account, string socialEvent, bool busy)
    {
        var rule = account.RuleFor(socialEvent);
        var row = Ui.Card(6);
        var line = new WrapRow();
        var on = new CheckBox { Content = _l["studio.social.events." + socialEvent], IsChecked = rule?.Enabled == true, IsEnabled = !busy && account.IsActive };
        AutomationProperties.SetAutomationId(on, "SocialRule-" + socialEvent);
        on.Click += (_, _) => Ui.Observe(_vm.SetRuleAsync(account, socialEvent, enabled: on.IsChecked == true), "SetRuleAsync");
        line.Children.Add(on);
        var formats = SocialRules.FormatsFor(socialEvent);
        if (formats.Count > 1 && rule?.Enabled == true)
        {
            line.Children.Add(Muted(_l["studio.social.accounts.format"]));
            var format = Choice(formats.Select(f => _l["studio.social.accounts.formats." + f]), Math.Max(0, formats.ToList().IndexOf(rule.Format)), _l["studio.social.accounts.format"]);
            format.IsEnabled = !busy;
            format.SelectionChanged += (_, _) =>
            {
                if (format.SelectedIndex >= 0) Ui.Observe(_vm.SetRuleAsync(account, socialEvent, format: formats[format.SelectedIndex]), "SetRuleAsync");
            };
            line.Children.Add(format);
        }
        row.Children.Add(line);
        if (account.Network == "x" && rule?.Enabled == true && rule.Format == "video")
        {
            var link = new CheckBox { Content = _l["studio.social.accounts.includeLink"], IsChecked = rule.IncludeLink, IsEnabled = !busy };
            link.Click += (_, _) => Ui.Observe(_vm.SetRuleAsync(account, socialEvent, includeLink: link.IsChecked == true), "SetRuleAsync");
            row.Children.Add(link);
        }
        return row;
    }

    // ---------------------------------------------------------------- Post text

    private FrameworkElement TemplateGroup(string socialEvent)
    {
        var group = new StackPanel { Spacing = 8 };
        group.Children.Add(new TextBlock { Text = _l["studio.social.events." + socialEvent], FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        var columns = new Grid { ColumnSpacing = 16 };
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var i = 0;
        foreach (var lang in SocialRules.Languages)
        {
            var cell = TemplateCell(socialEvent, lang);
            Grid.SetColumn(cell, i++);
            columns.Children.Add(cell);
        }
        group.Children.Add(columns);
        return group;
    }

    private FrameworkElement TemplateCell(string socialEvent, string lang)
    {
        var cell = new StackPanel { Spacing = 6 };
        cell.Children.Add(Muted(_l["studio.social.languages." + lang]));
        var box = new TextBox
        {
            Text = _vm.TemplateBody(socialEvent, lang), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 72,
            FlowDirection = lang == "ar" ? FlowDirection.RightToLeft : FlowDirection.LeftToRight, Language = lang,
        };
        var name = _l.Join(new[] { _l["studio.social.events." + socialEvent], _l["studio.social.languages." + lang] });
        AutomationProperties.SetName(box, name);
        AutomationProperties.SetAutomationId(box, "SocialTemplate-" + socialEvent + "-" + lang);
        var chips = new WrapRow();
        AutomationProperties.SetName(chips, name);
        foreach (var field in SocialRules.FieldsFor(socialEvent))
        {
            var chip = new Button
            {
                Content = "+ " + _l["studio.social.templates.fields." + field], CornerRadius = new CornerRadius(999), Padding = new Thickness(12, 2, 12, 4), FontSize = 12,
            };
            AutomationProperties.SetName(chip, _l.Format("studio.social.templates.insert", _l["studio.social.templates.fields." + field]));
            chip.Click += (_, _) =>
            {
                // At the cursor, over any selection, and the typing goes on after it
                var caret = _vm.InsertField(socialEvent, lang, field, box.SelectionStart, box.SelectionStart + box.SelectionLength);
                _syncing = true;
                box.Text = _vm.TemplateBody(socialEvent, lang);
                _syncing = false;
                box.Focus(FocusState.Programmatic);
                box.SelectionStart = caret;
                box.SelectionLength = 0;
            };
            chips.Children.Add(chip);
        }
        cell.Children.Add(chips);
        box.TextChanged += (_, _) =>
        {
            if (!_syncing) _vm.SetTemplate(socialEvent, lang, box.Text.Replace("\r\n", "\n").Replace('\r', '\n'));
        };
        cell.Children.Add(box);
        var problems = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Ui.Brush("SystemFillColorCriticalBrush"), Visibility = Visibility.Collapsed };
        cell.Children.Add(problems);
        var preview = Ui.Card(6);
        AutomationProperties.SetAutomationId(preview, "SocialPreview-" + socialEvent + "-" + lang);
        cell.Children.Add(preview);
        _cells[socialEvent + "|" + lang] = new Cell(box, problems, preview);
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
                if (c.Box.Text.Replace("\r\n", "\n").Replace('\r', '\n') != body)
                {
                    _syncing = true;
                    c.Box.Text = body;
                    _syncing = false;
                }
                var problems = _vm.TemplateProblems(e, lang);
                Ui.Status(c.Problems, problems.Count == 0 ? null : string.Join(" ", problems.Select(p => _l["studio.social.templates.problems." + p])));
                c.Preview.Visibility = problems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
                if (problems.Count == 0) FillPreview(c.Preview, e, lang);
            }
        }
        _saveTemplates.IsEnabled = _vm.CanSaveTemplates;
        Show(_templatesNotice, _vm.TemplatesNotice);
    }

    /// <summary>The sample is in the template's language, whatever the page's language (as on the web).</summary>
    private static string SampleTitle(string socialEvent, string lang) => new Localizer(lang)["studio.social.templates.sample." + socialEvent];

    private void FillPreview(StackPanel box, string socialEvent, string lang)
    {
        box.Children.Clear();
        var p = _vm.PostPreview(socialEvent, lang, SampleTitle(socialEvent, lang));
        var head = new WrapRow();
        head.Children.Add(Muted(_l["studio.social.templates.preview"]));
        if (p.Targets.Count > 1)
        {
            var tabs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            AutomationProperties.SetName(tabs, _l["studio.social.templates.previewFor"]);
            foreach (var t in p.Targets)
            {
                var tab = new Microsoft.UI.Xaml.Controls.Primitives.ToggleButton
                {
                    Content = Network(t.Network), IsChecked = t.Network == p.Target?.Network, CornerRadius = new CornerRadius(999), FontSize = 12, Padding = new Thickness(10, 2, 10, 4),
                };
                AutomationProperties.SetAutomationId(tab, "SocialPreviewTab-" + t.Network);
                tab.Click += (_, _) => _vm.PickPreview(socialEvent, lang, t.Network);
                tabs.Children.Add(tab);
            }
            head.Children.Add(tabs);
        }
        else if (p.Target != null) head.Children.Add(Muted(Network(p.Target.Network)));
        box.Children.Add(head);
        var rtl = lang == "ar";
        TextBlock TextBody() => new()
        {
            Text = p.Text, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, TextReadingOrder = TextReadingOrder.DetectFromContent,
            FlowDirection = rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
        };
        // The picture this network shows with the post, where it shows it (SocialRules.PreviewShape)
        var shape = p.Shape;
        var photo = shape is { Kind: SocialPreviewShape.Photo, Image: { } } ? shape : null;
        if (photo != null)
        {
            // Telegram: the cover is the post's photo; the text is its caption, or a reply after it when too long
            var frame = PreviewFrame();
            AutomationProperties.SetAutomationId(frame, "SocialPreviewPhoto-" + socialEvent + "-" + lang);
            var inside = new StackPanel();
            inside.Children.Add(PreviewPhoto(photo.Image!, _l["studio.social.templates.shape.cover"]));
            if (!photo.Reply)
            {
                var caption = TextBody();
                caption.Margin = new Thickness(12, 8, 12, 10);
                inside.Children.Add(caption);
            }
            frame.Child = inside;
            box.Children.Add(frame);
            if (photo.Reply)
            {
                var reply = Ui.Card(4);
                AutomationProperties.SetAutomationId(reply, "SocialPreviewReply-" + socialEvent + "-" + lang);
                reply.Children.Add(Muted(_l["studio.social.templates.shape.reply"]));
                reply.Children.Add(TextBody());
                box.Children.Add(reply);
            }
        }
        else box.Children.Add(TextBody());
        if (shape is { Kind: SocialPreviewShape.PageCard or SocialPreviewShape.UploadedCard })
        {
            var card = LinkCard(shape.Image, Value(p, "url"), Value(p, "title"), Value(p, "channel"), rtl);
            AutomationProperties.SetAutomationId(card, "SocialPreviewCard-" + socialEvent + "-" + lang);
            box.Children.Add(card);
        }
        if (shape is { Kind: SocialPreviewShape.Images, Image: { } first })
        {
            var frame = PreviewFrame();
            frame.Child = PreviewPhoto(first, "");
            box.Children.Add(frame);
        }
        var foot = new Grid { ColumnSpacing = 8 };
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        foot.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        foot.Children.Add(Muted(_l[p.FromSample ? "studio.social.templates.fromSample" : "studio.social.templates.fromLatest"]));
        if (photo != null)
        {
            // A photo's caption has its own limit (1,024); a longer text is not cut, it follows as a reply
            var count = Muted(_l.Format("studio.social.templates.shape.captionCount", photo.CaptionLength, photo.CaptionLimit));
            AutomationProperties.SetAutomationId(count, "SocialPreviewCaptionCount-" + socialEvent + "-" + lang);
            Grid.SetColumn(count, 1);
            foot.Children.Add(count);
        }
        else if (p.Composed is { } composed)
        {
            var count = Muted(_l.Format("studio.social.templates.count", composed.Length, composed.Limit));
            count.FlowDirection = FlowDirection.LeftToRight;
            if (composed.Cut) count.Foreground = Ui.Brush("SystemFillColorCriticalBrush");
            Grid.SetColumn(count, 1);
            foot.Children.Add(count);
        }
        box.Children.Add(foot);
        if (shape != null && p.Target != null)
        {
            var note = Muted(SocialViewModel.ShapeNote(shape, p.Target.Network, _l));
            AutomationProperties.SetAutomationId(note, "SocialPreviewShape-" + socialEvent + "-" + lang);
            box.Children.Add(note);
        }
        if (p.Composed is { Cut: true } cut && p.Target != null)
        {
            var line = Muted(_l.Format("studio.social.templates.cut", Network(p.Target.Network), cut.FullLength, cut.Limit));
            line.Foreground = Ui.Brush("SystemFillColorCriticalBrush");
            AutomationProperties.SetAutomationId(line, "SocialPreviewCut-" + socialEvent + "-" + lang);
            box.Children.Add(line);
        }
    }

    private static string Value(SocialPostPreview p, string key) => p.Values.TryGetValue(key, out var v) ? v : "";

    private static Border PreviewFrame() => new()
    {
        Background = Ui.Brush("CardBackgroundFillColorDefaultBrush"),
        BorderBrush = Ui.Brush("CardStrokeColorDefaultBrush"),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(8),
    };

    /// <summary>A link card the way X, Mastodon, Bluesky and Telegram's link preview show one: picture, site, title, channel.</summary>
    private static Border LinkCard(string? image, string url, string title, string channel, bool rtl)
    {
        var frame = PreviewFrame();
        var inside = new StackPanel();
        if (image != null && Uri.TryCreate(image, UriKind.Absolute, out var source))
        {
            var bitmap = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(source) { DecodePixelWidth = 960 };
            var picture = LanternGlass.Picture(bitmap, new CornerRadius(8, 8, 0, 0));
            // A page's card is 1200x630 on every network: the picture keeps that shape at the card's width
            picture.Height = 200;
            picture.SizeChanged += (_, e) =>
            {
                var height = Math.Round(e.NewSize.Width * 630 / 1200);
                if (e.NewSize.Width > 0 && Math.Abs(picture.Height - height) >= 1) picture.Height = height;
            };
            bitmap.ImageFailed += (_, _) => picture.Visibility = Visibility.Collapsed;
            inside.Children.Add(picture);
        }
        var words = new StackPanel { Spacing = 2, Padding = new Thickness(12, 8, 12, 10), FlowDirection = rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight };
        var host = SocialViewModel.LinkHost(url);
        if (host.Length > 0)
        {
            // The host reads left to right but sits at the card's start (the right on an Arabic card)
            var site = Muted(host);
            site.FlowDirection = FlowDirection.LeftToRight;
            site.HorizontalAlignment = rtl ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            words.Children.Add(site);
        }
        words.Children.Add(new TextBlock
        {
            Text = title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, MaxLines = 2,
            TextTrimming = TextTrimming.CharacterEllipsis, TextReadingOrder = TextReadingOrder.DetectFromContent,
        });
        if (channel.Length > 0) words.Children.Add(Muted(channel));
        inside.Children.Add(words);
        frame.Child = inside;
        return frame;
    }

    /// <summary>A preview photo, whole (never cropped); hidden when it doesn't load (a cover still being made).</summary>
    /// <summary>
    /// The photo as wide as its frame, whole, at its own shape (a cover 16:9), as Telegram shows it: no bands. A tall
    /// picture (an album's portrait image) stops at 480 px high.
    /// </summary>
    private static FrameworkElement PreviewPhoto(string url, string name)
    {
        var image = new Image { Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Stretch, MaxHeight = 480, FlowDirection = FlowDirection.LeftToRight };
        if (name.Length > 0) AutomationProperties.SetName(image, name);
        if (!Uri.TryCreate(url, UriKind.Absolute, out var source))
        {
            image.Visibility = Visibility.Collapsed;
            return image;
        }
        var bitmap = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(source) { DecodePixelWidth = 960 };
        bitmap.ImageFailed += (_, _) => image.Visibility = Visibility.Collapsed;
        image.Source = bitmap;
        return image;
    }

    // ---------------------------------------------------------------- Recent posts

    private void RenderDeliveries()
    {
        Show(_deliveriesNotice, _vm.DeliveriesNotice);
        _deliveryList.Children.Clear();
        if (_vm.Deliveries.Count == 0)
        {
            _deliveryList.Children.Add(Ui.Text(_l["studio.social.deliveries.none"], dim: true));
            return;
        }
        foreach (var d in _vm.Deliveries)
        {
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var mark = Mark(d.Network, 32);
            mark.VerticalAlignment = VerticalAlignment.Top;
            row.Children.Add(mark);
            var main = new StackPanel { Spacing = 2 };
            main.Children.Add(new TextBlock
            {
                Text = string.IsNullOrEmpty(d.EntityTitle) ? d.EntityId : d.EntityTitle, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap, TextReadingOrder = TextReadingOrder.DetectFromContent, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis,
            });
            var when = d.UpdatedAt is { } at ? RelativeTime.Ago(_l, at, _now()) : "";
            main.Children.Add(Muted(_l.Join(new[] { Network(d.Network), _l["studio.social.events." + d.Event], when })));
            if (d.IsFailed && !string.IsNullOrEmpty(d.Error))
            {
                var reason = Muted(_l[SocialViewModel.ReasonKey(d)]);
                reason.Foreground = Ui.Brush("SystemFillColorCriticalBrush");
                AutomationProperties.SetAutomationId(reason, "SocialDeliveryReason");
                main.Children.Add(reason);
            }
            var actions = Ui.Row();
            if (d.Status == "sent" && SocialViewModel.SafeHttpUrl(d.RemoteUrl) != null)
            {
                var open = new HyperlinkButton { Content = _l["studio.social.deliveries.open"], Padding = new Thickness(0) };
                open.Click += (_, _) => _vm.OpenPost(d);
                actions.Children.Add(open);
            }
            if (SocialViewModel.CanRetry(d))
            {
                var asLink = SocialViewModel.RetriesAsLink(d);
                var retry = Ui.Button(_l[asLink ? "studio.social.deliveries.retryAsLink" : "studio.social.deliveries.retry"], () => _vm.RetryAsync(d, asLink),
                    id: asLink ? "SocialDeliveryRetryLink" : "SocialDeliveryRetry");
                retry.IsEnabled = !_vm.IsBusyWith(d.Id);
                actions.Children.Add(retry);
            }
            if (actions.Children.Count > 0) main.Children.Add(actions);
            Grid.SetColumn(main, 1);
            row.Children.Add(main);
            var pill = Pill(_l["studio.social.deliveries.status." + d.Status], SocialViewModel.DeliveryTone(d));
            pill.VerticalAlignment = VerticalAlignment.Top;
            Grid.SetColumn(pill, 2);
            row.Children.Add(pill);
            var card = Ui.Card();
            card.Children.Add(row);
            AutomationProperties.SetAutomationId(card, "SocialDelivery-" + d.Status);
            _deliveryList.Children.Add(card);
        }
    }

    // ---------------------------------------------------------------- Scheduler tools

    private void RenderFeeds()
    {
        _syncing = true;
        _feedLanguage.SelectedIndex = _vm.FeedLanguage == "ar" ? 1 : 0;
        _syncing = false;
        _feedList.Children.Clear();
        foreach (var kind in SocialRules.FeedKinds)
        {
            if (_vm.FeedUrl(kind) is not { } url) continue;
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var text = new StackPanel { Spacing = 2 };
            text.Children.Add(new TextBlock { Text = _l["studio.social.feeds.kinds." + kind], FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            var link = Ltr(url, mono: true);
            link.FontSize = 12;
            link.Foreground = LanternGlass.Res("StudioMutedBrush");
            text.Children.Add(link);
            row.Children.Add(text);
            var copy = CopyButton("studio.social.feeds.copy", "studio.social.feeds.copied", () => _vm.CopyFeed(kind), "SocialFeedCopy-" + kind);
            copy.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(copy, 1);
            row.Children.Add(copy);
            var card = Ui.Card();
            card.Children.Add(row);
            _feedList.Children.Add(card);
        }
    }

    // ---------------------------------------------------------------- Webhooks

    private void BuildWebhookForm()
    {
        AutomationProperties.SetAutomationId(_webhookForm, "SocialWebhookForm");
        _webhookUrl.Header = _l["studio.social.webhooks.url"];
        AutomationProperties.SetAutomationId(_webhookUrl, "SocialWebhookUrl");
        _webhookUrl.TextChanged += (_, _) =>
        {
            if (!_syncing) _vm.WebhookUrl = _webhookUrl.Text;
        };
        _webhookUrl.KeyDown += (_, e) =>
        {
            if (e.Key == global::Windows.System.VirtualKey.Enter) Ui.Observe(_vm.CreateWebhookAsync(), "CreateWebhookAsync");
        };
        _webhookForm.Children.Add(_webhookUrl);
        _webhookForm.Children.Add(Muted(_l["studio.social.webhooks.urlHint"]));
        _webhookForm.Children.Add(new TextBlock { Text = _l["studio.social.webhooks.events"], FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        var events = new WrapRow();
        foreach (var ev in SocialRules.WebhookEvents)
        {
            var check = new CheckBox { Content = _l["studio.social.webhooks.eventNames." + SocialRules.WebhookEventKey(ev)] };
            check.Click += (_, _) => _vm.SetWebhookEvent(ev, check.IsChecked == true);
            _webhookEvents[ev] = check;
            events.Children.Add(check);
        }
        _webhookForm.Children.Add(events);
        _webhookError.Foreground = Ui.Brush("SystemFillColorCriticalBrush");
        AutomationProperties.SetAutomationId(_webhookError, "SocialWebhookError");
        _webhookForm.Children.Add(_webhookError);
        var row = Ui.Row();
        _createWebhook = Ui.Button(_l["studio.social.webhooks.create"], () => _vm.CreateWebhookAsync(), accent: true, id: "SocialWebhookCreate");
        row.Children.Add(_createWebhook);
        row.Children.Add(Ui.Button(_l["studio.social.accounts.cancel"], _vm.CancelAddingWebhook));
        _webhookForm.Children.Add(row);
    }

    private void RenderWebhooks()
    {
        _addWebhook.Visibility = _vm.CanAddWebhook ? Visibility.Visible : Visibility.Collapsed;
        _webhookForm.Visibility = _vm.IsAddingWebhook ? Visibility.Visible : Visibility.Collapsed;
        _syncing = true;
        if (_webhookUrl.Text != _vm.WebhookUrl) _webhookUrl.Text = _vm.WebhookUrl;
        foreach (var (ev, check) in _webhookEvents) check.IsChecked = _vm.WebhookEvents.Contains(ev);
        _syncing = false;
        _createWebhook.IsEnabled = !_vm.IsBusyWith("create");
        Ui.Status(_webhookError, _vm.WebhookFieldError is { } key ? _l[key] : null);

        _secret.Children.Clear();
        if (_vm.Secret is { } secret)
        {
            AutomationProperties.SetAutomationId(_secret, "SocialWebhookSecret");
            _secret.Children.Add(new TextBlock { Text = _l["studio.social.webhooks.secretTitle"], FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            _secret.Children.Add(Muted(_l["studio.social.webhooks.secretOnce"]));
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var value = Ltr(secret, mono: true);
            value.TextTrimming = TextTrimming.None;
            value.TextWrapping = TextWrapping.Wrap;
            value.VerticalAlignment = VerticalAlignment.Center;
            AutomationProperties.SetAutomationId(value, "SocialWebhookSecretValue");
            row.Children.Add(value);
            var copy = CopyButton("studio.social.webhooks.copySecret", "studio.social.feeds.copied", _vm.CopySecret);
            Grid.SetColumn(copy, 1);
            row.Children.Add(copy);
            _secret.Children.Add(row);
        }
        _secret.Visibility = _vm.Secret != null ? Visibility.Visible : Visibility.Collapsed;
        Show(_webhooksNotice, _vm.WebhooksNotice);

        _webhookList.Children.Clear();
        if (_vm.Webhooks.Count == 0 && !_vm.IsAddingWebhook) _webhookList.Children.Add(Ui.Text(_l["studio.social.webhooks.none"], dim: true));
        foreach (var hook in _vm.Webhooks) _webhookList.Children.Add(WebhookRow(hook));
        Ui.Status(_webhookLimit, _vm.AtWebhookLimit ? _l.Format("studio.social.webhooks.limit", _vm.WebhookLimit) : null);
    }

    private FrameworkElement WebhookRow(SocialWebhook hook)
    {
        var busy = _vm.IsBusyWith(hook.Id);
        var body = new StackPanel { Spacing = 4 };
        var head = new Grid { ColumnSpacing = 12 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var url = Ltr(hook.Url, mono: true);
        url.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        url.VerticalAlignment = VerticalAlignment.Center;
        head.Children.Add(url);
        var on = new CheckBox { Content = _l["studio.social.webhooks.enabled"], IsChecked = hook.Enabled, IsEnabled = !busy, MinWidth = 0 };
        AutomationProperties.SetAutomationId(on, "SocialWebhookEnabled");
        on.Click += (_, _) => Ui.Observe(_vm.ToggleWebhookAsync(hook, on.IsChecked == true), "ToggleWebhookAsync");
        Grid.SetColumn(on, 1);
        head.Children.Add(on);
        body.Children.Add(head);
        body.Children.Add(Muted(_l.Join(hook.Events.Select(e => _l["studio.social.webhooks.eventNames." + SocialRules.WebhookEventKey(e)]))));
        if (hook.LastDeliveryAt is { } last)
        {
            var status = Ui.Row();
            status.Children.Add(Muted(_l["studio.social.webhooks.lastStatus"]));
            status.Children.Add(Pill(_l.InDigits(hook.LastStatus ?? ""), SocialViewModel.WebhookTone(hook)));
            status.Children.Add(Muted(RelativeTime.Ago(_l, last, _now())));
            body.Children.Add(status);
        }
        var footer = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var test = Ui.Button(_l["studio.social.webhooks.test"], () => _vm.TestWebhookAsync(hook), id: "SocialWebhookTest");
        test.IsEnabled = !busy && hook.Enabled;
        footer.Children.Add(test);
        var rotate = Ui.Button(_l["studio.social.webhooks.rotate"], () => _vm.RotateSecretAsync(hook), id: "SocialWebhookRotate");
        rotate.IsEnabled = !busy;
        footer.Children.Add(rotate);
        var remove = Ui.Button(_l["studio.social.webhooks.remove"], () => _vm.RemoveWebhookAsync(hook), id: "SocialWebhookRemove");
        remove.IsEnabled = !busy;
        footer.Children.Add(remove);
        var card = LanternGlass.Card(body, footer);
        AutomationProperties.SetAutomationId(card, "SocialWebhook-" + hook.Id);
        return card;
    }

    // ---------------------------------------------------------------- CI

    /// <summary>The card a CI frame shows, at the top of the page.</summary>
    public void ScrollTo(string section)
    {
        FrameworkElement? card = section switch
        {
            "accounts" => _accountsCard,
            "templates" => _templatesCard,
            // The community posts' template (the last), with its heading
            "templates-post" => _cells["post|en"].Box,
            // The new videos' template (the first)
            "templates-video" => _cells["video|en"].Box,
            "deliveries" => _deliveriesCard,
            "webhooks" => _webhooksCard,
            _ => null,
        };
        card?.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0, VerticalOffset = section switch
        {
            // WinUI moves the target by this much: the post's template goes just out of view so its long reply fits, the
            // new videos' template stays in view above its preview
            "templates-post" => -72,
            "templates-video" => 72,
            _ => 0,
        }, AnimationDesired = false });
    }
}
