using AlUmmahNow.Notifications;
using AlUmmahNow.App.Demo;
using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Live;
using AlUmmahNow.App.Media;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.Services;
using AlUmmahNow.App.Updates;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Duplicates;
using AlUmmahNow.CoreBridge.Native;
using AlUmmahNow.Updates.Views;

namespace AlUmmahNow.Linux;

/// <summary>Renders the current route. Views are rebuilt on navigation and language change.</summary>
public sealed partial class MainWindow
{
    private const uint KeySpace = 0x20, KeyLeft = 0xff51, KeyUp = 0xff52, KeyRight = 0xff53, KeyDown = 0xff54;

    private readonly Adw.ApplicationWindow _window;

    /// <summary>The window's widgets (CI's scenarios look for icons GTK cannot find).</summary>
    public Gtk.Widget Root => _window;
    private readonly NotificationsView _notifications;
    private Adw.HeaderBar? _notificationsHeader;
    internal bool NotificationsVisible => _notifications.Button.GetVisible();
    internal bool NotificationsInboxLoaded => _notifications.IsInboxLoaded;
    internal void OpenNotifications()
    {
        if (NotificationsVisible) _notifications.Button.Popup();
    }

    private readonly ICatalogClient _catalog;
    private readonly Localizer _localizer;
    private readonly Navigator _navigator;
    private readonly HomeViewModel _home;
    private readonly GstMediaPlayer _player;
    private readonly IMediaSession _session;
    private readonly HttpClient _http;
    private readonly AppSettings _settings;
    private readonly SettingsStore _store;
    private readonly AuthViewModel _auth;
    private readonly PageRenderer _page;
    private WatchViewModel? _watch;
    private Route.Watch? _watchRoute;
    private string? _watchSubject;
    private ViewerHistoryRecorder? _historyRecorder;
    private Action? _unbindWatch;
    private readonly UpdateService _updates;
    private readonly ITelemetryService _telemetry;

    public MainWindow(Adw.Application app, ICatalogClient catalog, Localizer localizer, Navigator navigator, GstMediaPlayer player, IMediaSession session, HttpClient http, AppSettings settings, SettingsStore store, AuthViewModel auth, ILiveClient live, string shortLinkHost, UpdateService updates, ITelemetryService telemetry, NotificationsSession notifications, Action<NotificationEntry> openNotification, IViewerLibraryApi? libraryApi = null, IDuplicatesApi? duplicatesApi = null, ViewerSearchViewModel? search = null, IEventsClient? events = null)
    {
        _updates = updates;
        _search = search;
        _browseNavigation = search != null && events != null ? new ViewerNavigationViewModel(navigator, search, events, shortsPlayer: true) : null;
        _telemetry = telemetry;
        _auth = auth;
        _notifications = new NotificationsView(notifications, localizer, openNotification);
        InitLibrary(libraryApi ?? FailClosedViewerLibraryApi.Instance, duplicatesApi ?? FailClosedViewerLibraryApi.Instance);
        _live = live;
        _shortLinkHost = shortLinkHost;
        _liveList = new LiveListViewModel(live, localizer, navigator);
        _page = new PageRenderer(Build);
        _kept = new KeptPages<KeptPage>(navigator, DropKeptPage);
        _livePage = new LivePage(_page, id => new LiveWatchViewModel(id, live, catalog, player, session, localizer));
        _catalog = catalog;
        _localizer = localizer;
        _navigator = navigator;
        _player = player;
        _player.StateChanged += OnQueuePlayerStateChanged;
        _player.PositionChanged += (_, _) => SampleHistory();
        _player.StateChanged += (_, _) =>
        {
            if (_player.State is PlayerState.Ended or PlayerState.Paused) SampleHistory(flush: true);
        };
        _session = session;
        _http = http;
        _settings = settings;
        _store = store;
        var discovery = DemoHooks.RankedHome(catalog) ?? search?.DiscoveryHome;
        _home = new HomeViewModel(catalog, localizer, navigator, discovery, search?.Collections);
        _window = Adw.ApplicationWindow.New(app);
        // Review frames ask for a size ("WIDTHxHEIGHT", AUN_WINDOW_SIZE), such as a full-page capture; else 1280x800.
        var size = (DemoHooks.WindowSize ?? "").Split('x');
        _window.SetDefaultSize(
            size.Length == 2 && int.TryParse(size[0], out var w) && w > 0 ? w : 1280,
            size.Length == 2 && int.TryParse(size[1], out var h) && h > 0 ? h : 800);

        var keys = Gtk.EventControllerKey.New();
        keys.OnKeyPressed += (_, a) => OnKey(a.Keyval, a.State);
        _window.AddController(keys);

        // Hidden or behind another workspace: nothing is asked for
        _window.OnNotify += (_, e) =>
        {
            var name = e.Pspec.GetName();
            if (name == "suspended" && LiveWatch != null) LiveWatch.IsHidden = _window.IsSuspended() && _compactWindow == null;
            if (name == "suspended" && BrowsePage?.Live is { } live) live.IsHidden = _window.IsSuspended();
            if (name == "is-active" && _window.IsActive) Returned();
        };

        navigator.Changed += (_, _) =>
        {
            Render();
            if (navigator.Current is Route.Home) _ = _home.Shorts.RefreshIfStaleAsync();
            if (navigator.Current is not Route.Watch && navigator.Current is not Route.Live) _ = RefreshLiveAsync();
        };
        localizer.LanguageChanged += (_, _) =>
        {
            Render();
            if (discovery != null) _ = ReloadLocalizedHomeAsync();
        };
        auth.PropertyChanged += (_, e) =>
        {
            // The channels an account blocked are left out of its row
            if (e.PropertyName == nameof(AuthViewModel.IsSignedIn)) _ = _home.Shorts.LoadAsync();
            if (e.PropertyName == nameof(AuthViewModel.IsSignedIn) && _browseNavigation != null)
                _ = RefreshEventVisibilityAsync();
            else
                Render();
        };
    }

    /// <summary>The update bar, screen and section of the page that is there.</summary>
    public UpdateViews Updates { get; private set; } = null!;

    public HomeViewModel Home => _home;
    public WatchViewModel? Watch => _watch ?? LiveWatch?.Watch;

    private async Task RefreshEventVisibilityAsync()
    {
        var refresh = _browseNavigation!.RefreshFeaturesAsync();
        Render();
        await refresh;
        Render();
    }

    public async Task StartAsync()
    {
        ApplyTheme();
        Render();
        _window.Present();
        await Task.WhenAll(_home.LoadAsync(), _liveList.LoadAsync(), _browseNavigation?.RefreshFeaturesAsync() ?? Task.CompletedTask);
        Render();
    }

    private async Task ReloadLocalizedHomeAsync()
    {
        await _home.LoadAsync();
        if (_navigator.Current is Route.Home) Render();
    }

    private bool OnKey(uint key, Gdk.ModifierType modifiers)
    {
        var focus = _window.GetFocus();
        // An open list has the keys for itself
        if (Watch is not { } watch || focus is Gtk.Text or Gtk.Entry || CreditSheetOpen || IsBlocksDialogOpen || IsInPopover(focus)) return false;
        if (_navigator.Current is Route.PlaybackQueue { IsTall: true } queue && key is KeyDown or KeyUp)
        {
            if (key == KeyDown) _ = AdvanceQueueAsync(queue);
            else GoBackInQueue(queue);
            return true;
        }
        if (focus?.HasCssClass("caption-credit") == true || focus?.HasCssClass(ChannelActionClass) == true) return false;
        if (IsPipKey(key, modifiers)) watch.TogglePictureInPicture();
        else if (key == KeySpace) watch.TogglePlay();
        else if (key is KeyLeft or KeyRight) watch.SkipByArrow(right: key == KeyRight);
        else return false;
        return true;
    }

    private void ApplyTheme()
    {
        Adw.StyleManager.GetDefault().SetColorScheme(_settings.Theme switch
        {
            // Light or Dark only (owner rule): an old "System" setting reads as Dark.
            ThemePreference.Light => Adw.ColorScheme.ForceLight,
            _ => Adw.ColorScheme.ForceDark,
        });
    }

    private void Render() => _page.Render();

    private Adw.HeaderBar? _header;

    private void Build()
    {
        KeepShownPage();
        ResetSearchView();
        _showLive = null;
        _search?.Subscriptions?.Use(_auth.Subject);
        var direction = _localizer.IsRtl ? Gtk.TextDirection.Rtl : Gtk.TextDirection.Ltr;
        Gtk.Widget.SetDefaultDirection(direction);
        _window.SetDirection(direction);
        _window.SetTitle(_localizer["app.name"]);

        _liveTitles.Clear();
        _cardTexts.Clear();
        Updates?.Dispose();
        Updates = new UpdateViews(_updates, new UpdateText(_localizer, UpdateApp.Viewer, _updates), _window, UpdateText.Icon(UpdateApp.Viewer), () => _window.GetApplication()?.Quit());
        Updates.ForcedChanged += Render;

        var root = Gtk.Box.New(Gtk.Orientation.Vertical, 0);
        _header = BuildHeader();
        root.Append(_header);
        root.Append(_searchRow);
        _unbindWatch?.Invoke();
        _unbindWatch = null;
        if (Updates.IsForced)
        {
            _livePage.Close();
            CloseWatch();
            _kept.Clear();
            root.Append(Updates.Forced);
            _window.SetContent(root);
            DestroyCompactWindow();
            Updates.FocusForced();
            return;
        }

        root.Append(Updates.Bar);
        (_blocksBar.GetParent() as Gtk.Box)?.Remove(_blocksBar);
        root.Append(_blocksBar);
        if (_searchSuggestions != null) root.Append(_searchSuggestions);
        if (_navigator.Current is not Route.Live) _livePage.Close();
        if (_navigator.Current is not Route.Watch) CloseWatch();
        Gtk.Widget content;
        var kept = _kept.Take(Look());
        switch (_navigator.Current)
        {
            case Route when kept != null:
                content = ShowKeptPage(kept);
                break;
            case Route.Watch route:
                EnsureWatch(route);
                content = route is not Route.PlaybackQueue queue ? BuildWatch(_watch!)
                    : queue.IsTall ? BuildWatch(_watch!, tall: queue) : BuildQueuePlayer(queue, BuildWatch(_watch!));
                break;
            case Route.NewestShorts route when _search?.Collections is { } shortsClient:
                content = BuildNewestShorts(route, shortsClient);
                break;
            case Route.Live route:
                content = BuildLive(_livePage.Open(route.StreamId));
                break;
            case Route.LiveList:
                content = BuildLiveList();
                break;
            case Route.Settings:
                content = BuildSettings();
                break;
            case Route.ChannelPost post:
                content = BuildChannelPost(post);
                break;
            case Route.Channel hidden when Blocks is { } blocked && blocked.IsBlocked(hidden.Id):
                content = BuildBlockedChannel(blocked, hidden.Id);
                break;
            case Route.Collection when _auth.IsSignedIn && _search?.Collections != null && _browseNavigation != null:
            case Route.Playlist or Route.Shorts when _search?.Collections != null && _browseNavigation != null:
            case Route.Channel when _search?.Browse != null && _browseNavigation != null:
            case Route.Subscriptions when _auth.IsSignedIn && _search?.Browse != null && _browseNavigation != null:
            case Route.Events when _browseNavigation?.HasEvents == true:
                content = BuildBrowsePage(_navigator.Current);
                break;
            case Route.AllSubscriptions allRoute when _auth.IsSignedIn && _search?.Subscriptions is { } subscriptions:
                content = BuildAllSubscriptions(subscriptions, subscriptions.PageOf(allRoute));
                break;
            case Route.Explore exploreRoute when _search?.Explore != null:
                content = BuildExplore(exploreRoute);
                break;
            case Route.Search searchRoute when _search != null:
                content = BuildSearchResults(searchRoute);
                break;
            case Route.Library libraryRoute:
                content = BuildLibrary(libraryRoute);
                break;
            default:
                content = BuildHome();
                break;
        }

        if (Watch?.Pip.Active != true) DestroyCompactWindow();
        _shown = (_navigator.Current!, Look(), content, kept != null);
        root.Append(_browseNavigation != null ? AddSidebar(content) : content);
        _window.SetContent(root);
        KeepHeaderFitted();
    }

    private void EnsureWatch(Route.Watch route)
    {
        if (_watch != null && ReferenceEquals(_watchRoute, route) && _watchSubject == _auth.Subject) return;
        // A queue goes on in the small window it was in.
        var staysSmall = _watch?.Pip.Active == true && route is Route.PlaybackQueue && _watchRoute is Route.PlaybackQueue;
        CloseWatch();
        _watchRoute = route;
        _watchSubject = _auth.Subject;
        _historyRecorder = _auth.Subject is { } subject && _search?.Collections is { } collections ? new ViewerHistoryRecorder(collections, subject) : null;
        var vm = _watch = new WatchViewModel(_catalog, _player, _session, _localizer) { AddsVowelMarks = _settings.CaptionVowelMarks };
        // While the video opens, not at its first subtitle
        if (_settings.CaptionVowelMarks) CaptionFont.Load();
        vm.TakenElsewhere = video => _search?.OpensTall(route, video) == true;
        vm.Pip.StaysAtEnd = route is Route.PlaybackQueue queue && (queue.Repeats || _search?.CanAdvance(queue) == true);
        if (staysSmall) vm.Pip.Continue();
        _page.After(() =>
        {
            if (!ReferenceEquals(vm, _watch)) return;
            _ = LoadWatchAsync(vm, route.VideoId, route.ResumeSeconds);
            if (route is Route.PlaybackQueue list) _ = _search?.PrepareAsync(list);
        });
    }

    private async Task LoadWatchAsync(WatchViewModel vm, string id, double resumeSeconds)
    {
        var isAgain = vm.State != LoadState.Loading;
        var loading = vm.LoadAsync(id, startSeconds: resumeSeconds);
        // Tried again: the page says that it is on its way
        if (isAgain && !loading.IsCompleted && ReferenceEquals(vm, _watch)) Render();
        await loading;
        if (!ReferenceEquals(vm, _watch)) return;
        Render();
        if (vm.IsProcessing && await vm.ProcessedAsync() && ReferenceEquals(vm, _watch)) await LoadWatchAsync(vm, id, resumeSeconds);
    }

    private void SampleHistory(bool flush = false)
    {
        if (!_auth.IsSignedIn || _watch?.Video is not { } video) return;
        var duration = _player.Duration > 0 ? _player.Duration : video.DurationSeconds ?? 0;
        _historyRecorder?.Sample(video.Id, _player.Position, duration, flush);
    }

    private void CloseWatch()
    {
        SampleHistory(flush: true);
        _historyRecorder = null;
        _showQueueMessage = null;
        _advance?.Leave();
        _watch?.Dispose();
        _watch = null;
        _watchRoute = null;
        _watchSubject = null;
    }

#if DEMO_HOOKS
    /// <summary>CI: where the header's search and buttons are, the least width of the header and the page, and what is wrong.</summary>
    public (string Places, string Wrong) HeaderPlaces()
    {
        var places = new List<string>();
        var wrong = new List<string>();
        var (buttons, entries) = (0, 0);
        void Look(Gtk.Widget widget)
        {
            if (widget is Gtk.Popover || !widget.GetVisible()) return;
            if (widget is Gtk.Button or Gtk.MenuButton or Gtk.Entry)
            {
                if (widget is Gtk.Entry) entries++; else buttons++;
                widget.ComputeBounds(_window, out var at);
                var name = widget.GetTooltipText() ?? (widget as Gtk.Button)?.GetLabel() ?? widget.GetName();
                places.Add($"{name}:{at.GetX():F0}-{at.GetX() + at.GetWidth():F0}");
                if (at.GetWidth() < (widget is Gtk.Entry ? 100 : 24) || at.GetX() < 0 || at.GetX() + at.GetWidth() > _window.GetWidth()) wrong.Add(name);
                return;
            }

            for (var child = widget.GetFirstChild(); child != null; child = child.GetNextSibling()) Look(child);
        }

        var parts = new List<int>();
        for (var part = _window.GetContent()?.GetFirstChild(); part != null; part = part.GetNextSibling())
        {
            part.Measure(Gtk.Orientation.Horizontal, -1, out var least, out _, out _, out _);
            parts.Add(least);
        }

        if (_header != null) Look(_header);
        Look(_searchRow);
        if (entries != 1) wrong.Add("no search");
        // Search and Suggestions; Back, menu, account, settings, theme and language; signed in, the bell; the window's own three
        if (buttons != (_auth.IsSignedIn ? 12 : 11)) wrong.Add($"{buttons} buttons");
        return ($"{_window.GetWidth()}x{_window.GetHeight()} least={string.Join("/", parts)} {string.Join(" ", places)}", string.Join(",", wrong));
    }
#endif

    private Adw.HeaderBar BuildHeader()
    {
        var header = Adw.HeaderBar.New();
        _searchBox = null;
        _searchRow = Gtk.Box.New(Gtk.Orientation.Horizontal, 0);
        _searchRow.AddCssClass("header-search");
        _searchRow.SetVisible(false);
        if (!Updates.IsForced && _search != null) header.SetTitleWidget(_searchBox = BuildSearchBox());
        if (_navigator.CanGoBack && !Updates.IsForced)
        {
            var back = Gtk.Button.NewFromIconName(_localizer.IsRtl ? "aun-go-next-symbolic" : "aun-go-previous-symbolic");
            // The icon has its own direction, which would turn the arrow once more: it is drawn as named
            back.GetChild()?.SetDirection(Gtk.TextDirection.Ltr);
            back.SetTooltipText(_localizer["nav.back"]);
            back.OnClicked += (_, _) => _navigator.Back();
            header.PackStart(back);
        }

        if (!Updates.IsForced && _browseNavigation != null) header.PackStart(BuildNavigationMenu());
        var language = Gtk.Button.NewWithLabel(_localizer["settings.language"]);
        language.OnClicked += (_, _) =>
        {
            if (_navigator.Current is not Route.Settings) _navigator.Push(new Route.Settings());
        };
        header.PackEnd(language);

        if (_notificationsHeader != null)
        {
            _notifications.Close();
            _notificationsHeader.Remove(_notifications.Button);
            _notificationsHeader = null;
        }
        if (!Updates.IsForced)
        {
            header.PackEnd(_notifications.Button);
            _notificationsHeader = header;
        }
        if (!Updates.IsForced) header.PackEnd(BuildAccount());
        if (!Updates.IsForced && _navigator.Current is not Route.Settings)
        {
            var settings = Gtk.Button.NewFromIconName("aun-emblem-system-symbolic");
            settings.SetTooltipText(_localizer["updates.settings"]);
            settings.OnClicked += (_, _) => _navigator.Push(new Route.Settings());
            header.PackEnd(settings);
        }

        var dark = _settings.Theme != ThemePreference.Light;
        var theme = Gtk.Button.NewFromIconName(dark ? "aun-weather-clear-symbolic" : "aun-weather-clear-night-symbolic");
        theme.SetTooltipText(_localizer["settings.theme"] + ": " + _localizer[dark ? "settings.theme.light" : "settings.theme.dark"]);
        theme.OnClicked += (_, _) =>
        {
            _settings.Theme = _settings.Theme == ThemePreference.Light ? ThemePreference.Dark : ThemePreference.Light;
            _store.Save(_settings);
            ApplyTheme();
            Render();
        };
        header.PackEnd(theme);
        return header;
    }

    private Gtk.Widget BuildAccount()
    {
        if (_auth.IsBusy)
        {
            var waiting = Gtk.Label.New(_localizer["auth.signingIn"]);
            waiting.AddCssClass("dim-label");
            return waiting;
        }

        // Signed in: the acting identity's avatar and the one Act as menu
        if (_auth.IsSignedIn && BuildIdentityButton() is { } identity) return identity;
        var label = _auth.IsSignedIn ? "auth.signOut" : "auth.signIn";
        var button = Gtk.Button.NewWithLabel(_localizer[label]);
        button.SetTooltipText(_auth.Failed ? _localizer["auth.failed"] : Localizer.Isolate(_auth.AccountName));
        if (!_auth.IsSignedIn) button.AddCssClass("suggested-action");
        button.OnClicked += async (_, _) =>
        {
            if (_auth.IsSignedIn) _auth.SignOut();
            else await _auth.SignInAsync();
        };
        return button;
    }

    private Gtk.Widget StateMessage(string key, bool retry) => StateMessage(key, retry ? () => _home.LoadAsync() : null);

    private Gtk.Widget StateMessage(string key, Func<Task>? retry, string buttonKey = "action.retry")
    {
        var box = Gtk.Box.New(Gtk.Orientation.Vertical, 12);
        box.SetValign(Gtk.Align.Center);
        box.SetHalign(Gtk.Align.Center);
        box.SetVexpand(true);
        box.Append(Gtk.Label.New(_localizer[key]));
        if (retry != null)
        {
            var button = Gtk.Button.NewWithLabel(_localizer[buttonKey]);
            button.AddCssClass("suggested-action");
            button.OnClicked += async (_, _) =>
            {
                await retry();
                Render();
            };
            box.Append(button);
        }

        return box;
    }

    /// <summary>Diagnostics: off until turned on; turning it off deletes what was kept.</summary>
    private Gtk.Widget BuildDiagnostics()
    {
        var card = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
        card.AddCssClass("update-card");
        card.AddCssClass("update-settings");
        var heading = Gtk.Label.New(_localizer["settings.telemetry"]);
        heading.SetHalign(Gtk.Align.Start);
        heading.AddCssClass("title-4");
        card.Append(heading);
        var off = Gtk.CheckButton.NewWithLabel(_localizer["settings.telemetry.off"]);
        var on = Gtk.CheckButton.NewWithLabel(_localizer["settings.telemetry.on"]);
        on.SetGroup(off);
        (_settings.TelemetryEnabled ? on : off).SetActive(true);
        on.OnToggled += (_, _) =>
        {
            if (_settings.TelemetryEnabled == on.GetActive()) return;
            _settings.TelemetryEnabled = on.GetActive();
            _store.Save(_settings);
            _telemetry.SetEnabled(_settings.TelemetryEnabled);
        };
        card.Append(off);
        card.Append(on);
        var note = Gtk.Label.New(_localizer["settings.telemetry.note"]);
        note.SetHalign(Gtk.Align.Start);
        note.SetXalign(0);
        note.SetWrap(true);
        note.AddCssClass("diagnostics-note");
        card.Append(note);
        return card;
    }

    private Gtk.Widget BuildCrashReports()
    {
        var card = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
        card.AddCssClass("update-card");
        card.AddCssClass("update-settings");
        var heading = Gtk.Label.New(_localizer["settings.crashReports.title"]);
        heading.SetHalign(Gtk.Align.Start);
        heading.AddCssClass("title-4");
        card.Append(heading);
        var reports = Gtk.Switch.New();
        reports.SetActive(_settings.SendCrashReports);
        reports.OnNotify += (_, e) =>
        {
            if (e.Pspec.GetName() != "active") return;
            _settings.SendCrashReports = reports.GetActive();
            _store.Save(_settings);
            if (!_settings.SendCrashReports) DesktopCrashReports.DiscardPending();
        };
        card.Append(UpdateViews.SwitchRow(reports, _localizer["settings.crashReports"]));
        var note = Gtk.Label.New(_localizer["settings.crashReports.note"]);
        note.SetHalign(Gtk.Align.Start);
        note.SetXalign(0);
        note.SetWrap(true);
        note.AddCssClass("diagnostics-note");
        card.Append(note);
        return card;
    }

    /// <summary>Settings: Diagnostics, and the updates while the server's switch is on. Language is the first setting.</summary>
    private Gtk.Widget BuildSettings()
    {
        var column = Gtk.Box.New(Gtk.Orientation.Vertical, 18);
        column.SetMarginStart(24);
        column.SetMarginEnd(24);
        column.SetMarginTop(18);
        column.SetMarginBottom(24);
        var title = Gtk.Label.New(_localizer["updates.settings"]);
        title.SetHalign(Gtk.Align.Start);
        title.AddCssClass("title-1");
        column.Append(title);
        var languages = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        languages.Append(ExploreHeading(_localizer["settings.language"]));
        Gtk.CheckButton? first = null;
        var labels = _localizer.LanguageLabels();
        for (var i = 0; i < labels.Length; i++)
        {
            var choice = AppLanguage.Choices[i];
            var option = Gtk.CheckButton.NewWithLabel(labels[i]);
            if (first == null) first = option;
            else option.SetGroup(first);
            option.SetActive(i == AppLanguage.Index(_settings.Language));
            option.OnToggled += (_, _) =>
            {
                if (!option.GetActive() || choice == _settings.Language) return;
                _settings.Language = choice;
                _store.Save(_settings);
                _localizer.Language = _localizer.ResolveLanguage(choice);
            };
            languages.Append(option);
        }
        column.Append(languages);
        column.Append(BuildCrashReports());
        column.Append(BuildDiagnostics());
        var card = Gtk.Box.New(Gtk.Orientation.Vertical, 14);
        card.AddCssClass("update-card");
        card.AddCssClass("update-settings");
        Updates.SectionActions.SetHalign(Gtk.Align.Start);
        card.Append(Updates.SectionBody);
        card.Append(Updates.SectionActions);
        column.Append(card);
        Updates.UseSection(card);
        // Last, for a list of any length leaves the other settings where they are
        if (Blocks is { } blocks) column.Append(BuildBlockedChannels(blocks));
        var page = Gtk.ScrolledWindow.New();
        page.SetVexpand(true);
        page.SetChild(column);
        return page;
    }

    private Gtk.Widget BuildHome()
    {
        switch (_home.State)
        {
            case LoadState.Loading: return StateMessage("state.loading", false);
            case LoadState.Error: return StateMessage("state.error", true);
            case LoadState.Empty: return StateMessage("state.empty", false);
        }

        var page = Gtk.ScrolledWindow.New();
        var column = Gtk.Box.New(Gtk.Orientation.Vertical, 20);
        column.SetMarginTop(16);
        column.SetMarginBottom(24);
        column.SetMarginStart(20);
        column.SetMarginEnd(20);

        if (_home.HasRankedRails && _home.Featured is { } featured)
        {
            column.Append(ExploreHeading(_localizer["home.featured"]));
            var hero = Adw.Clamp.New();
            hero.SetMaximumSize(480);
            hero.SetSizeRequest(400, -1);
            hero.SetHalign(Gtk.Align.Start);
            hero.SetChild(BuildCard(featured, containImage: featured.Video.IsUpright));
            column.Append(hero);
        }
        column.Append(BuildLiveRail(page));
        if (_home.Rails.Count == 0) column.Append(BuildShortsRow(page));
        foreach (var rail in _home.Rails)
        {
            var title = Gtk.Label.New(rail.Title);
            title.SetHalign(Gtk.Align.Start);
            title.AddCssClass("title-3");
            // A fixed line box, above both scripts' natural height: the Arabic heading came out 3 px shorter than the
            // English one, and by the last rail the Arabic page sat 27 px higher.
            title.SetSizeRequest(-1, RailHeadingLine);
            title.SetValign(Gtk.Align.Start);
            if (_home.HasRankedRails)
            {
                var heading = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
                heading.Append(title);
                heading.Append(SearchButton(_localizer["home.rank.all"], () => OpenHomeRail(rail)));
                column.Append(heading);
            }
            else column.Append(title);

            // One row of RailColumns whole cards that share the width (a short rail keeps the same card size): never a
            // card cut off at the window edge, as a horizontally scrolled rail had.
            var grid = Gtk.Grid.New();
            grid.SetColumnHomogeneous(true);
            grid.SetColumnSpacing(14);
            for (var i = 0; i < RailColumns; i++)
            {
                grid.Attach(i < rail.Items.Count ? BuildCard(rail.Items[i]) : Gtk.Box.New(Gtk.Orientation.Vertical, 0), i, 0, 1, 1);
            }

            column.Append(grid);
            if (ReferenceEquals(rail, _home.Rails[0])) column.Append(BuildShortsRow(page));
        }

        page.SetVexpand(true);
        page.SetChild(column);
        RefreshOnF5(page, ReloadLocalizedHomeAsync);
        return page;
    }

    private void OpenHomeRail(RailViewModel rail)
    {
        var info = rail.Discovery;
        switch (info?.Key)
        {
            case "trending":
                _navigator.Push(new Route.Explore());
                break;
            case "categories" when info.Category is { } category:
                _navigator.Push(new Route.Search(new ViewerSearchQuery("", "video", Category: category)));
                break;
            case "featured" or "popular":
                _search?.OpenSite("sections");
                break;
            default:
                _navigator.Push(new Route.Search(new ViewerSearchQuery("", "video", Sort: "date")));
                break;
        }
    }

    /// <summary>Cards per home rail: four, sharing the width.</summary>
    private const int RailColumns = 4;

    /// <summary>Line boxes for the rail heading and a card's title and meta lines: above the natural line height of both
    /// Latin and Arabic (with any fallback glyph), so a card and a rail are the same height in either language.</summary>
    private const int RailHeadingLine = 36, TitleTextLine = 24, MetaLine = 26;

    private Gtk.Widget BuildCard(VideoCardViewModel card, bool containImage = false)
    {
        const int cardMinWidth = 170;
        var box = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
        box.SetSizeRequest(cardMinWidth, -1);

        var picture = Gtk.Picture.New();
        picture.SetSizeRequest(cardMinWidth, cardMinWidth * 9 / 16);
        picture.SetContentFit(containImage ? Gtk.ContentFit.Contain : Gtk.ContentFit.Cover);
        // Full cell width and exactly 16:9 of it, so every card in every rail and language is the same size: the picture's
        // own height-for-width came out 3 px shorter in English than in Arabic, where the row was measured differently.
        picture.SetHexpand(true);
        picture.SetValign(Gtk.Align.Start);
        KeepAspect(picture, 16, 9, cardMinWidth);
        var art = Gtk.Overlay.New();
        art.SetChild(picture);
        if (card.Duration.Length > 0)
        {
            var badge = Gtk.Label.New(card.Duration);
            badge.SetHalign(Gtk.Align.End);
            badge.SetValign(Gtk.Align.End);
            badge.SetMarginEnd(5);
            badge.SetMarginBottom(5);
            badge.AddCssClass("caption-overlay");
            badge.AddCssClass("compact");
            art.AddOverlay(badge);
        }
        box.Append(art);
        _ = LoadThumbnailAsync(picture, card.ThumbnailUrl);

        var title = Gtk.Label.New(card.Title);
        // The label fills the card: at its own natural width GTK balances a short title over two half-empty lines
        title.SetXalign(0);
        // Fixed line boxes: a line that falls back to another font for one glyph (an Arabic decimal mark, a shadda) is a
        // few pixels taller, which put the meta lines of neighbouring cards out of line.
        title.SetWrap(true);
        title.BreakWithoutHyphen();
        title.SetYalign(0);
        title.SetLines(2);
        title.SetEllipsize(Pango.EllipsizeMode.End);
        title.SetMaxWidthChars(30);
        title.AddCssClass("heading");
        var lines = new List<Gtk.Label>();
        foreach (var text in new[] { card.Channel, card.Stats })
        {
            var meta = Gtk.Label.New(text);
            meta.SetHalign(Gtk.Align.Start);
            meta.SetEllipsize(Pango.EllipsizeMode.End);
            meta.SetMaxWidthChars(36);
            meta.AddCssClass("dim-label");
            lines.Add(meta);
        }

        var (channel, channelName) = card.Credit is { } credit ? CreditLine(credit) : (lines[0], lines[0]);
        box.Append(CardText(title, channel, channelName, lines[1], box.GetSpacing()));

        var button = Gtk.Button.New();
        button.AddCssClass("flat");
        button.SetChild(box);
        button.OnClicked += (_, _) => _home.Open(card);
        return button;
    }

    /// <summary>
    /// A video card's title (up to two lines), channel, and views and date. Each keeps its room, whether it fills it or
    /// not, so cards side by side are the same height with the channel and the date on the same lines.
    /// </summary>
    /// <param name="channel">The channel's line: <paramref name="channelName"/>, alone or beside a picture.</param>
    private Gtk.Box CardText(Gtk.Label title, Gtk.Widget channel, Gtk.Label channelName, Gtk.Label stats, int spacing)
    {
        KeepRoom(title, 2, TitleTextLine);
        KeepRoom(channelName, 1, MetaLine);
        KeepRoom(stats, 1, MetaLine);
        var text = Gtk.Box.New(Gtk.Orientation.Vertical, spacing);
        text.Append(title);
        text.Append(channel);
        text.Append(stats);
        _cardTexts.Add(text);
        return text;
    }

    /// <summary>
    /// Keeps the height of <paramref name="lines"/> lines of both scripts in the label's own font, so the room grows with
    /// the system's text size; never under <paramref name="line"/> px a line.
    /// </summary>
    private static void KeepRoom(Gtk.Label label, int lines, int line)
    {
        label.SetSizeRequest(-1, lines * line);
        label.OnRealize += (_, _) =>
        {
            label.CreatePangoLayout(string.Join("\n", Enumerable.Repeat("Aغ", lines))).GetPixelSize(out _, out var height);
            label.SetSizeRequest(-1, Math.Max(lines * line, height));
        };
    }

    private readonly List<Gtk.Box> _cardTexts = new();

    /// <summary>The heights of the text on the video cards on screen: one height when the cards are even (CI's scenarios ask).</summary>
    public IReadOnlyList<int> CardTextHeights => _cardTexts.Where(t => t.GetMapped()).Select(t => t.GetHeight()).Distinct().ToList();

    /// <summary>Keeps a widget's height at ratioHeight/ratioWidth of the width it is given (re-checked each frame).</summary>
    private static void KeepAspect(Gtk.Widget widget, int ratioWidth, int ratioHeight, int minWidth)
    {
        var last = -1;
        widget.AddTickCallback((w, _) =>
        {
            var px = w.GetWidth();
            if (px > 0 && px != last)
            {
                last = px;
                w.SetSizeRequest(minWidth, (int)Math.Round(px * (double)ratioHeight / ratioWidth));
            }

            return true;
        });
    }

    private async Task LoadThumbnailAsync(Gtk.Picture picture, string? url)
    {
        if (string.IsNullOrEmpty(url)) return;
        try
        {
            // A local file (the demo catalog's title cards) is read from disk: HttpClient has no file:// scheme.
            var data = Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.IsFile
                ? await File.ReadAllBytesAsync(uri.LocalPath)
                : await _http.GetByteArrayAsync(url);
            picture.SetPaintable(Gdk.Texture.NewFromBytes(GLib.Bytes.New(data)));
        }
        catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException || ex is GLib.GException || ex is IOException)
        {
            // A missing thumbnail leaves the placeholder area empty.
        }
    }

    /// <param name="heading">What stands under the video in place of the title and the channel.</param>
    /// <param name="tall">The place in the list, for a Short: it has the tall player.</param>
    private Gtk.Widget BuildWatch(WatchViewModel vm, Gtk.Widget? heading = null, Route.PlaybackQueue? tall = null)
    {
        if (vm.State == LoadState.Loading && vm.Pip.Active)
        {
            // The next video of a queue is on its way: the small window stays.
            var next = Gtk.Overlay.New();
            var (waiting, ring) = StartingView();
            ring.SetSpinning(true);
            next.SetChild(Gtk.Box.New(Gtk.Orientation.Vertical, 0));
            next.AddOverlay(waiting);
            vm.Pip.Changed += Render;
            _unbindWatch += () => vm.Pip.Changed -= Render;
            return tall != null ? BuildTallPlayer(tall, vm, CompactView(vm, next)) : CompactView(vm, next);
        }

        if (tall != null && vm.State != LoadState.Content) return BuildTallPlayer(tall, vm, ShortState(tall, vm));
        if (vm.State == LoadState.Loading) return StateMessage("state.loading", false);
        if (vm.State != LoadState.Content) return StateMessage(vm.NotReadyKey ?? (vm.State == LoadState.Error ? "state.error" : "state.empty"), false);

        var column = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        column.SetMarginStart(20);
        column.SetMarginEnd(20);
        column.SetMarginTop(12);
        column.SetMarginBottom(16);
        column.SetVexpand(true);

        var overlay = Gtk.Overlay.New();
        overlay.SetVexpand(true);
        var picture = Gtk.Picture.New();
        picture.SetPaintable(_player.Paintable);
        overlay.SetChild(picture);

        var caption = Gtk.Label.New(vm.Caption);
        caption.SetWrap(true);
        caption.SetJustify(Gtk.Justification.Center);
        var credit = Gtk.Button.New();
        credit.AccessibleRole = Gtk.AccessibleRole.Link;
        credit.AddCssClass("caption-credit");
        credit.OnClicked += (_, _) => vm.OpenCaptionCredit(new ShellBrowserLauncher());

        var captionBox = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
        captionBox.SetValign(Gtk.Align.End);
        captionBox.SetHalign(Gtk.Align.Center);
        captionBox.SetMarginBottom(24);
        captionBox.AddCssClass("caption-overlay");
        captionBox.Append(caption);
        captionBox.Append(credit);
        overlay.AddOverlay(captionBox);

        // While the video opens (a slow media stack can take many seconds): a ring and a line, on the black surface.
        var (starting, spinner) = StartingView();
        starting.SetVisible(vm.IsStarting);
        spinner.SetSpinning(vm.IsStarting);
        overlay.AddOverlay(starting);

        void SyncSurface(object? s, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName is null or nameof(WatchViewModel.CaptionParts)) CaptionFont.Show(caption, vm.Caption, vm.CaptionParts);
            caption.SetVisible(vm.Caption.Length > 0);
            if (e.PropertyName is null or nameof(WatchViewModel.CaptionCredit))
            {
                var attribution = vm.CaptionCredit;
                credit.SetVisible(attribution != null);
                if (attribution != null)
                {
                    var direction = attribution.Language == "ar" ? Gtk.TextDirection.Rtl : Gtk.TextDirection.Ltr;
                    captionBox.SetDirection(direction);
                    credit.SetDirection(direction);
                    credit.SetHalign(Gtk.Align.End);
                    credit.SetLabel(attribution.DisplayLabel!);
                    AccessibleName.Set(credit, vm.CaptionCreditAccessibleName!);
                }
                else captionBox.SetDirection(Gtk.TextDirection.None);
            }
            captionBox.SetVisible(vm.Caption.Length > 0 || vm.CaptionCredit != null);
            starting.SetVisible(vm.IsStarting);
            spinner.SetSpinning(vm.IsStarting);
        }

        vm.Pip.Changed += Render;
        vm.PropertyChanged += SyncSurface;
        _unbindWatch += () =>
        {
            vm.Pip.Changed -= Render;
            vm.PropertyChanged -= SyncSurface;
        };
        SyncSurface(null, new System.ComponentModel.PropertyChangedEventArgs(null));
        if (vm.Pip.Active)
        {
            // Clear of the progress line at the bottom edge
            captionBox.SetMarginBottom(10);
            captionBox.SetMarginStart(6);
            captionBox.SetMarginEnd(6);
            captionBox.AddCssClass("compact");
            return tall != null ? BuildTallPlayer(tall, vm, CompactView(vm, overlay)) : CompactView(vm, overlay);
        }

        if (tall != null)
        {
            picture.SetCanShrink(true);
            picture.SetContentFit(Gtk.ContentFit.Contain);
            var click = Gtk.GestureClick.New();
            click.OnReleased += (_, _) => vm.TogglePlay();
            picture.AddController(click);
            overlay.AddOverlay(ShortFailure(vm));
            return BuildTallPlayer(tall, vm, overlay);
        }

        column.Append(overlay);
        if (heading != null)
        {
            column.Append(heading);
        }
        else
        {
            var title = Gtk.Label.New(vm.Title);
            title.SetHalign(Gtk.Align.Start);
            title.SetWrap(true);
            title.AddCssClass("title-2");
            column.Append(title);

            if (vm.Stats.Length > 0) column.Append(ExploreHeading(vm.Stats, "dim-label"));
            column.Append(vm.Credit is { } named ? BuildCredit(named) : BuildWatchChannel(vm));
        }

        var seek = Gtk.Scale.NewWithRange(Gtk.Orientation.Horizontal, 0, Math.Max(1, vm.Duration), 1);
        seek.SetDrawValue(false);
        seek.SetHexpand(true);
        var syncing = false;
        seek.OnValueChanged += (_, _) =>
        {
            if (!syncing) vm.Seek(seek.GetValue());
        };

        var time = Gtk.Label.New("");
        var chapter = Gtk.Label.New("");
        chapter.AddCssClass("dim-label");

        var controls = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        var play = Gtk.Button.NewFromIconName(vm.IsPlaying ? "aun-media-playback-pause-symbolic" : "aun-media-playback-start-symbolic");
        play.SetTooltipText(_localizer[vm.IsPlaying ? "player.pause" : "player.play"]);
        play.OnClicked += (_, _) => vm.TogglePlay();
        var back10 = Gtk.Button.NewFromIconName("aun-media-seek-backward-symbolic");
        back10.SetTooltipText(_localizer["player.seekBack"]);
        back10.OnClicked += (_, _) => vm.SkipBack();
        var forward10 = Gtk.Button.NewFromIconName("aun-media-seek-forward-symbolic");
        forward10.SetTooltipText(_localizer["player.seekForward"]);
        forward10.OnClicked += (_, _) => vm.SkipForward();
        // Media controls never mirror (Apple HIG, Material; our website and Android): the transport, the seek bar,
        // the clock, then the menus run left to right in every language. Only the menus' own text and lists follow
        // the page.
        var transport = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        foreach (var w in new Gtk.Widget[] { controls, transport, back10, play, forward10, seek, time }) w.SetDirection(Gtk.TextDirection.Ltr);
        // The icon inside each button has its own direction (the app default, RTL in Arabic), which picks the
        // mirrored -rtl icons: set it too.
        foreach (var b in new[] { back10, play, forward10 }) b.GetChild()?.SetDirection(Gtk.TextDirection.Ltr);
        transport.Append(back10);
        transport.Append(play);
        transport.Append(forward10);
        controls.Append(transport);
        controls.Append(seek);
        controls.Append(time);

        var speeds = WatchViewModel.Speeds.ToList();
        var speed = BuildSelector("player.speed", WatchViewModel.Speeds.Select(s => _localizer.Speed(s)).ToArray(),
            speeds.IndexOf(vm.Speed), i => vm.SelectSpeed(speeds[i]));
        controls.Append(speed);
        // A live stream has no place to go to and no speed to choose
        foreach (var w in new Gtk.Widget[] { back10, forward10, seek, time, speed }) w.SetVisible(!vm.IsLive);

        var qualityLabels = vm.Qualities.Select((q, i) => i == 0 ? _localizer["player.quality.auto"] : q.Label).ToArray();
        controls.Append(BuildSelector("player.quality", qualityLabels, vm.Qualities.IndexOf(vm.Quality!), i => vm.SelectQuality(vm.Qualities[i])));

        var tracks = vm.SubtitleTracks.ToList();
        var subtitleLabels = new[] { _localizer["player.subtitles.off"] }.Concat(tracks.Select(t => t.Label)).ToArray();
        controls.Append(BuildSelector("player.subtitles", subtitleLabels, vm.Subtitle == null ? 0 : tracks.IndexOf(vm.Subtitle) + 1, i => _ = vm.SelectSubtitleAsync(i == 0 ? null : tracks[i - 1])));
        if (vm.HasArabicSubtitles) controls.Append(CaptionFontButton(vm));
        controls.Append(PipButton(vm));
        var pageDirection = _localizer.IsRtl ? Gtk.TextDirection.Rtl : Gtk.TextDirection.Ltr;
        for (var child = controls.GetFirstChild(); child != null; child = child.GetNextSibling())
            if (child is Gtk.DropDown menu) menu.SetDirection(pageDirection);
        column.Append(controls);
        column.Append(chapter);

        void Sync(object? s, System.ComponentModel.PropertyChangedEventArgs e)
        {
            chapter.SetText(vm.CurrentChapter?.Title.For(_localizer.Language) ?? "");
            time.SetText(_localizer.PlayerClock(vm.Position, vm.Duration));
            if (e.PropertyName is null or nameof(vm.IsPlaying))
            {
                var label = _localizer[vm.IsPlaying ? "player.pause" : "player.play"];
                play.SetTooltipText(label);
                AccessibleName.Set(play, label);
            }
            play.SetIconName(vm.IsPlaying ? "aun-media-playback-pause-symbolic" : "aun-media-playback-start-symbolic");
            play.GetChild()?.SetDirection(Gtk.TextDirection.Ltr);
            if (speeds.IndexOf(vm.Speed) is var at && at >= 0 && (int)speed.GetSelected() != at) speed.SetSelected((uint)at);
            syncing = true;
            if (vm.Duration > 0) seek.SetRange(0, vm.Duration);
            seek.SetValue(vm.Position);
            syncing = false;
        }

        vm.PropertyChanged += Sync;
        _unbindWatch += () => vm.PropertyChanged -= Sync;
        Sync(null, new System.ComponentModel.PropertyChangedEventArgs(null));
        return column;
    }

    private (Gtk.Box View, Gtk.Spinner Ring) StartingView()
    {
        var ring = Gtk.Spinner.New();
        ring.SetSizeRequest(48, 48);
        ring.SetHalign(Gtk.Align.Center);
        var view = Gtk.Box.New(Gtk.Orientation.Vertical, 12);
        view.SetHalign(Gtk.Align.Center);
        view.SetValign(Gtk.Align.Center);
        view.AddCssClass("player-starting");
        view.Append(ring);
        view.Append(Gtk.Label.New(_localizer["player.starting"]));
        return (view, ring);
    }

    private Gtk.DropDown BuildSelector(string labelKey, string[] items, int selected, Action<int> onChange)
    {
        var dropdown = Gtk.DropDown.NewFromStrings(items);
        dropdown.SetTooltipText(_localizer[labelKey]);
        if (selected >= 0) dropdown.SetSelected((uint)selected);
        var ready = false;
        dropdown.OnNotify += (_, a) =>
        {
            if (ready && a.Pspec.GetName() == "selected") onChange((int)dropdown.GetSelected());
        };
        ready = true;
        return dropdown;
    }
}
