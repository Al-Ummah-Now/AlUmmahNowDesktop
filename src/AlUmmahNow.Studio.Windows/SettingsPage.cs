using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Services;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Shell;
using AlUmmahNow.Studio.Upload;
using AlUmmahNow.Studio.Widgets;
using AlUmmahNow.Studio.WindowsApp.Widgets;
using AlUmmahNow.Updates.Views;
using AlUmmahNow.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.Globalization.NumberFormatting;

namespace AlUmmahNow.Studio.WindowsApp;

/// <summary>
/// Studio settings (Lantern Glass cards): Light or Dark (no "System"), language, the signed-in
/// accounts, passkeys, the watched folder, and the version. Only what Studio already stores or does.
/// The theme and the language are read at start-up, so a change offers "Restart now".
/// </summary>
internal sealed class SettingsPage
{
    private readonly Localizer _l;
    private readonly StudioShellViewModel _shell;
    private readonly UploadsViewModel _uploads;
    private readonly StackPanel _accounts = new() { Spacing = 6 };
    private readonly TextBlock _watch = new() { TextWrapping = TextWrapping.Wrap, TextReadingOrder = TextReadingOrder.UseFlowDirection };
    private readonly Button _stopWatching;
    private readonly InfoBar _restart;
    private readonly FrameworkElement _updatesCard;
    private readonly FrameworkElement? _passkeyCard;
    private readonly FrameworkElement _widgetsCard;
    private readonly Func<StudioAccount, Task> _signOut;

    public SettingsPage(Localizer l, AppSettings settings, SettingsStore store, StudioShellViewModel shell, UploadsViewModel uploads,
        Func<Task<string?>> chooseFolder, Func<StudioAccount, Task> signOut, Func<Task> addPasskey, string version, UpdateViews updates, Action restart, ITelemetryService telemetry,
        WidgetCenter widgets, Action openWidgets)
    {
        _l = l;
        _shell = shell;
        _uploads = uploads;
        _signOut = signOut;
        var startTheme = settings.Theme == ThemePreference.Light ? ThemePreference.Light : ThemePreference.Dark;
        var startLanguage = l.Language;

        Root = new StackPanel { Spacing = 18, Padding = new Thickness(16, 4, 16, 8) };
        var restartNow = new Button { Content = l["studio.settings.restartNow"] };
        // Ends this Studio as its close button does, and starts it again
        restartNow.Click += (_, _) => restart();
        _restart = new InfoBar { Severity = InfoBarSeverity.Informational, IsClosable = false, Message = l["studio.settings.restart"], ActionButton = restartNow };
        Root.Children.Add(_restart);
        void Changed() => _restart.IsOpen = (settings.Theme == ThemePreference.Light ? ThemePreference.Light : ThemePreference.Dark) != startTheme || l.ResolveLanguage(settings.Language) != startLanguage;

        var columns = new Grid { ColumnSpacing = 20 };
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var left = new StackPanel { Spacing = 18 };
        var right = new StackPanel { Spacing = 18 };
        Grid.SetColumn(right, 1);
        columns.Children.Add(left);
        columns.Children.Add(right);
        Root.Children.Add(columns);

        left.Children.Add(Choice(l["settings.theme"], new[] { l["settings.theme.light"], l["settings.theme.dark"] }, startTheme == ThemePreference.Light ? 0 : 1, i =>
        {
            settings.Theme = i == 0 ? ThemePreference.Light : ThemePreference.Dark;
            store.Save(settings);
            Changed();
        }));
        left.Children.Add(Choice(l["settings.language"], l.LanguageLabels(), AppLanguage.Index(settings.Language), i =>
        {
            settings.Language = AppLanguage.Choices[i];
            store.Save(settings);
            Changed();
        }));
        // Only while the server's switch is on
        _updatesCard = LanternGlass.Card(updates.SectionBody, updates.SectionActions);
        left.Children.Add(_updatesCard);
        updates.UseSection(_updatesCard);
        // Upload speed, after Updates: the cards above keep their place (the update and diagnostics shots see them unscrolled).
        left.Children.Add(SpeedCard(settings, store));
        _widgetsCard = WidgetsCard(widgets, openWidgets);
        left.Children.Add(_widgetsCard);

        var accountsBody = new StackPanel { Spacing = 8 };
        accountsBody.Children.Add(Heading(l[IdentityMenu.AccountsHeadingKey]));
        accountsBody.Children.Add(_accounts);
        var add = new Button { Content = l["studio.shell.addAccount"] };
        add.Click += (_, _) => Ui.Observe(_shell.SignInAsync(SignInMode.AddAccount), "SignInAsync");
        right.Children.Add(LanternGlass.Card(accountsBody, Footer(add)));

        var crashBody = new StackPanel { Spacing = 8 };
        crashBody.Children.Add(Heading(l["settings.crashReports.title"]));
        var reports = new ToggleSwitch
        {
            Header = l["settings.crashReports"], IsOn = settings.SendCrashReports,
        }.Labelled(k => l[k]);
        AutomationProperties.SetName(reports, l["settings.crashReports"]);
        reports.Toggled += (_, _) =>
        {
            settings.SendCrashReports = reports.IsOn;
            store.Save(settings);
            if (!settings.SendCrashReports) DesktopCrashReports.DiscardPending();
        };
        crashBody.Children.Add(reports);
        crashBody.Children.Add(new TextBlock { Text = l["settings.crashReports.note"], TextWrapping = TextWrapping.Wrap, Foreground = LanternGlass.Res("StudioMutedBrush") });
        right.Children.Add(LanternGlass.Card(crashBody));

        // Diagnostics: off until turned on; turning it off deletes what was kept.
        right.Children.Add(Choice(l["settings.telemetry"], new[] { l["settings.telemetry.off"], l["settings.telemetry.on"] }, settings.TelemetryEnabled ? 1 : 0, i =>
        {
            settings.TelemetryEnabled = i == 1;
            store.Save(settings);
            telemetry.SetEnabled(settings.TelemetryEnabled);
        }, l["settings.telemetry.note"]));

        if (_shell.PasskeysAvailable)
        {
            var passkeyBody = new StackPanel { Spacing = 8 };
            passkeyBody.Children.Add(Heading(l["studio.settings.passkeys"]));
            passkeyBody.Children.Add(new TextBlock { Text = l["passkey.intro"], TextWrapping = TextWrapping.Wrap, Foreground = LanternGlass.Res("StudioMutedBrush") });
            var addPasskeyButton = new Button { Content = l["passkey.add"], Style = (Style)Application.Current.Resources["AccentButtonStyle"] };
            AutomationProperties.SetAutomationId(addPasskeyButton, "SettingsAddPasskey");
            addPasskeyButton.Click += (_, _) => Ui.Observe(addPasskey(), "addPasskey");
            _passkeyCard = LanternGlass.Card(passkeyBody, Footer(addPasskeyButton));
            right.Children.Add(_passkeyCard);
        }

        var watchBody = new StackPanel { Spacing = 8 };
        watchBody.Children.Add(Heading(l["studio.upload.watch"]));
        watchBody.Children.Add(_watch);
        _stopWatching = new Button { Content = l["studio.upload.stopWatching"] };
        _stopWatching.Click += (_, _) =>
        {
            _uploads.Watch(null);
            settings.WatchFolder = null;
            store.Save(settings);
        };
        var choose = new Button { Content = l["studio.settings.chooseFolder"] };
        choose.Click += (_, _) => Ui.Observe(async () =>
        {
            if (await chooseFolder() is not { } path) return;
            _uploads.Watch(path);
            settings.WatchFolder = path;
            store.Save(settings);
        }, "choose upload watch folder");
        right.Children.Add(LanternGlass.Card(watchBody, Footer(_stopWatching, choose)));
        var about = new StackPanel { Spacing = 6 };
        about.Children.Add(Heading(l["studio.settings.about"]));
        about.Children.Add(new TextBlock { Text = l["studio.name"] });
        about.Children.Add(new TextBlock { Text = l.Format("studio.settings.version", l.Version(version)), Foreground = LanternGlass.Res("StudioMutedBrush") });
        right.Children.Add(LanternGlass.Card(about));

        _shell.PropertyChanged += (_, _) => RenderAccounts();
        _uploads.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(UploadsViewModel.WatchFolder)) RenderWatch();
        };
        RenderAccounts();
        RenderWatch();
    }

    public StackPanel Root { get; }

    // Capture the card and its footer together if the Settings viewport is short.
    public void BringUpdatesIntoView() =>
        _updatesCard.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });

    public bool IsUpdateCardInView
    {
        get
        {
            if (!_updatesCard.IsLoaded || _updatesCard.ActualHeight <= 0) return false;
            var parent = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(_updatesCard);
            while (parent is not (null or ScrollViewer)) parent = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(parent);
            if (parent is not ScrollViewer scroll) return false;
            var bounds = _updatesCard.TransformToVisual(scroll).TransformBounds(
                new global::Windows.Foundation.Rect(0, 0, _updatesCard.ActualWidth, _updatesCard.ActualHeight));
            return bounds.Top >= -1 && bounds.Bottom <= scroll.ViewportHeight + 1;
        }
    }

    private static TextBlock Heading(string text)
    {
        var t = new TextBlock { Text = text, Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] };
        AutomationProperties.SetHeadingLevel(t, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        return t;
    }

    private FrameworkElement SpeedCard(AppSettings settings, SettingsStore store)
    {
        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(Heading(_l["studio.settings.speed.title"]));
        body.Children.Add(Muted(_l["studio.settings.speed.note"]));
        var speeds = _uploads.Speeds;
        var syncing = false;
        void Save(UploadSpeeds next)
        {
            if (syncing) return;
            settings.UploadSpeeds = next.ToSettings();
            store.Save(settings);
            _uploads.Speeds = next;
        }

        var hash = Spin("SpeedHash", "studio.settings.speed.hash", UploadSpeeds.MaxHash, speeds.Hash, v => Save(_uploads.Speeds with { Hash = v }));
        var encode = Spin("SpeedEncode", "studio.settings.speed.encode", UploadSpeeds.MaxEncode, speeds.Encode, v => Save(_uploads.Speeds with { Encode = v }));
        var upload = Spin("SpeedUpload", "studio.settings.speed.upload", UploadSpeeds.MaxUpload, speeds.Upload, v => Save(_uploads.Speeds with { Upload = v }));
        body.Children.Add(hash);
        // Pre-encode only where this computer can encode
        if (_uploads.PreEncodeAvailable) body.Children.Add(encode);
        body.Children.Add(upload);
        body.Children.Add(Muted(_l["studio.settings.speed.transcribe"]));

        var reset = new Button { Content = _l["studio.settings.speed.reset"] };
        AutomationProperties.SetAutomationId(reset, "SpeedReset");
        reset.Click += (_, _) =>
        {
            syncing = true;
            hash.Value = UploadSpeeds.DefaultHash;
            encode.Value = UploadSpeeds.DefaultEncode;
            upload.Value = UploadSpeeds.DefaultUpload;
            syncing = false;
            Save(UploadSpeeds.Default);
        };
        return LanternGlass.Card(body, Footer(reset));
    }

    /// <summary>How often the desktop widgets update: here for those who look for it in Settings, and on their own page.</summary>
    private FrameworkElement WidgetsCard(WidgetCenter widgets, Action open)
    {
        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(Heading(_l["studio.widgets.pace.title"]));
        body.Children.Add(PaceChoice.Radios(widgets, _l));
        body.Children.Add(PaceChoice.Note(widgets, _l));
        return LanternGlass.Card(body, Footer(Ui.Button(_l["studio.tab.widgets"], open, id: "SettingsOpenWidgets")));
    }

    /// <summary>The card is not there for somebody who has no widgets page.</summary>
    public void ShowWidgets(bool show) => _widgetsCard.Visibility = show ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>CI: the review frame of the widgets' card.</summary>
    public void BringWidgetsIntoView() => _widgetsCard.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false, VerticalAlignmentRatio = 0.5 });

    private TextBlock Muted(string text) =>
        new() { Text = text, TextWrapping = TextWrapping.Wrap, TextReadingOrder = TextReadingOrder.UseFlowDirection, Foreground = LanternGlass.Res("StudioMutedBrush") };

    /// <summary>A 1–max number box in the UI's digits (the formatter also reads typed ٠–٩ back), its range below it.</summary>
    private NumberBox Spin(string id, string labelKey, int max, int value, Action<int> changed)
    {
        var box = new NumberBox
        {
            Header = _l[labelKey].Replace("_", "", StringComparison.Ordinal),
            Description = _l.Format("studio.settings.speed.range", _l.Number(1), _l.Number(max)),
            Minimum = 1, Maximum = max, Value = value, SmallChange = 1,
            SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline,
            ValidationMode = NumberBoxValidationMode.InvalidInputOverwritten,
            HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 160,
        };
        if (_l.Language == "ar")
            box.NumberFormatter = new DecimalFormatter { NumeralSystem = "Arab", FractionDigits = 0, IntegerDigits = 1, IsGrouped = false };
        else
            box.NumberFormatter = new DecimalFormatter { FractionDigits = 0, IntegerDigits = 1, IsGrouped = false };
        AutomationProperties.SetAutomationId(box, id);
        box.ValueChanged += (_, _) =>
        {
            if (double.IsNaN(box.Value)) return;
            changed((int)Math.Round(box.Value));
        };
        return box;
    }

    private static StackPanel Footer(params Button[] buttons)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var b in buttons) row.Children.Add(b);
        return row;
    }

    /// <summary>A card with a heading and one choice among options.</summary>
    private static FrameworkElement Choice(string title, string[] options, int selected, Action<int> picked, string? note = null)
    {
        var body = new StackPanel { Spacing = 8 };
        body.Children.Add(Heading(title));
        var radios = new RadioButtons { ItemsSource = options, SelectedIndex = selected };
        AutomationProperties.SetName(radios, title);
        radios.SelectionChanged += (_, _) =>
        {
            if (radios.SelectedIndex >= 0) picked(radios.SelectedIndex);
        };
        body.Children.Add(radios);
        if (note != null)
            body.Children.Add(new TextBlock { Text = note, TextWrapping = TextWrapping.Wrap, TextReadingOrder = TextReadingOrder.UseFlowDirection, Foreground = LanternGlass.Res("StudioMutedBrush") });
        return LanternGlass.Card(body);
    }

    private void RenderAccounts()
    {
        _accounts.Children.Clear();
        foreach (var r in IdentityMenu.Accounts(_shell.AccountList, _shell.ActiveAccount, a => _shell.NameOf(a), k => _l[k], _l.Separator))
        {
            var account = _shell.AccountList.First(a => a.UserId == r.Id);
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(LanternGlass.Avatar(r.Initials, r.AvatarUrl, 32, person: true));
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = r.Name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            text.Children.Add(new TextBlock { Text = r.Tag, FontSize = 12, Foreground = LanternGlass.Res("StudioMutedBrush") });
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            var signOut = new Button { Content = _l["auth.signOut"], Foreground = LanternGlass.Res("StudioDangerBrush"), Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0), VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(signOut, _l.Format("studio.shell.signOutOf", r.Name));
            signOut.Click += (_, _) => Ui.Observe(_signOut(account), "_signOut");
            Grid.SetColumn(signOut, 2);
            row.Children.Add(signOut);
            _accounts.Children.Add(row);
        }
    }

    private void RenderWatch()
    {
        _watch.Text = _uploads.WatchFolder is { } f ? _l.Format("studio.upload.watchingFolder", Localizer.IsolatePath(f)) : _l["studio.settings.noWatch"];
        _stopWatching.Visibility = _uploads.WatchFolder != null ? Visibility.Visible : Visibility.Collapsed;
    }
}
