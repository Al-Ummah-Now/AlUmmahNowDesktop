using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Duplicates;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Media;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.Demo;
using AlUmmahNow.App.Services;
using AlUmmahNow.App.Updates;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.Updates.Views;
using AlUmmahNow.CoreBridge.Native;
using AlUmmahNow.CoreBridge.Native.Duplicates;
using AlUmmahNow.CoreBridge.Native.Studio;
using AlUmmahNow.CoreBridge.Temporary;
using AlUmmahNow.Platform.Linux;
using AlUmmahNow.Linux;

var configHome = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
if (string.IsNullOrEmpty(configHome)) configHome = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
var dataRoot = Path.Combine(configHome, AppBrand.LinuxViewerName);
var version = UpdateText.VersionOf(System.Reflection.Assembly.GetExecutingAssembly());
var crashReports = DesktopCrashReports.Start(AppBrand.Name, version, dataRoot, Path.Combine(dataRoot, "settings.json"), AppLanguage.Resolve(AppLanguage.Device, AppLanguage.LinuxPrimary()));
// GirCore catches exceptions from GTK callbacks before they reach AppDomain.
GLib.UnhandledException.SetHandler(exception =>
{
    crashReports.Capture(exception);
    Log.For("app").Error("unhandled GTK callback", exception);
    Environment.Exit(1);
});
Log.AddSink(TextWriterLogSink.StandardError());
Adw.Module.Initialize();
Gst.Module.Initialize();
var gstArgs = Array.Empty<string>();
Gst.Functions.Init(ref gstArgs);

const string Css = """
    .caption-credit { color: #f7f1e8; background: @BACKGROUND@; font-size: 14px; text-decoration: underline; padding: 1px 4px; min-height: 0; }
    .viewer-category-art { background-color: #143e4e; color: #f7f1e8; font-size: 34px; border-radius: 8px; }
    button.watch-channel-action.flat { padding: 4px 8px; margin-left: -8px; margin-right: -8px; }
    .watch-channel-error { color: @fanous_error_text; }
    /* The pictures of a video's channels: a line of the page's colour parts one from the next. */
    .credit-picture { border-radius: 999px; background-color: #155668; }
    .credit-letter { color: #f7f1e8; font-size: 16px; font-weight: 600; }
    .credit-picture.small .credit-letter { font-size: 11px; }
    .credit-badge { border-radius: 999px; padding: 1px 8px; font-size: 11px; font-weight: 600; background-color: alpha(currentColor, 0.12); }
    .credit-badge.creator { background-color: @accent_bg_color; color: @accent_fg_color; }
    .credit-ring { border-radius: 999px; box-shadow: 0 0 0 2px @window_bg_color; }
    .short-frame { background-color: black; border-radius: 12px; }
    .short-message { color: #f7f1e8; }
    .caption-overlay { background-color: rgba(9,48,65,0.82); color: #f7f1e8; padding: 6px 14px; border-radius: 6px; font-size: 20px; }
    .caption-overlay.compact { padding: 2px 8px; font-size: 13px; }
    /* The small window: its own bar in the theme's surface, then the video to every edge. */
    .pip-bar { background-color: @fanous_surface; color: @fanous_text_primary; }
    .pip-title { font-size: 13px; font-weight: 600; }
    .pip-bar button { min-width: 32px; min-height: 28px; padding: 0; border-radius: 6px; background: none; box-shadow: none; color: @fanous_text_secondary; }
    .pip-bar button:hover { background-color: alpha(@fanous_text_primary, 0.10); color: @fanous_text_primary; }
    .pip-bar button:active { background-color: alpha(@fanous_text_primary, 0.18); color: @fanous_text_primary; }
    .pip-bar button:focus-visible { outline: 2px solid @fanous_focus_ring; outline-offset: -2px; }
    .pip-video { background-color: black; }
    /* Over a video, so in the dark theme's colours in both. GTK drops the fade when animations are off. */
    .pip-controls { opacity: 0; transition: opacity 160ms ease-out; color: @ON_NIGHT@;
        background-image: linear-gradient(to bottom, alpha(@NIGHT@, 0.45), alpha(@NIGHT@, 0.50) 60%, alpha(@NIGHT@, 0.85)); }
    .pip-controls.shown { opacity: 1; }
    .pip-controls button { min-width: 36px; min-height: 36px; padding: 0; border-radius: 999px; box-shadow: none; border: 1px solid transparent;
        background: alpha(@NIGHT@, 0.55); color: @ON_NIGHT@; }
    .pip-controls button.pip-play { min-width: 54px; min-height: 54px; -gtk-icon-size: 26px; }
    .pip-controls button:hover { background: alpha(@NIGHT@, 0.80); border-color: alpha(@ON_NIGHT@, 0.55); }
    .pip-controls button:active { background: @NIGHT@; border-color: @ON_NIGHT@; }
    .pip-controls button:focus-visible { outline: 2px solid @NIGHT_RING@; outline-offset: 1px; }
    .pip-progress > trough { min-height: 3px; border-radius: 0; background-color: alpha(@ON_NIGHT@, 0.35); }
    .pip-progress > trough > progress { min-height: 3px; border-radius: 0; background-color: @NIGHT_ACCENT@; }
    /* Over the black video surface in both modes: parchment text, the gold ring. */
    .player-starting { color: #f7f1e8; font-size: 16px; }
    .player-starting spinner { color: @fanous_primary; }
    /* Not gold in light mode, where it is under 3:1 on the page: the registry's accent is darker there. */
    scale > trough { background-color: alpha(currentColor, 0.55); }
    scale > trough > highlight, scale > trough > slider { background-color: @fanous_accent; }
    /* The toolkit dims with 55% opacity, under 4.5:1 in light mode: the theme's own second color instead. */
    .dim-label { opacity: 1; color: @fanous_text_secondary; }
    .diagnostics-note { color: @fanous_text_muted; }
    /* The header is dark in both modes. */
    .header-search { background-color: @headerbar_bg_color; color: @headerbar_fg_color; padding: 0 6px 8px 6px; }
    headerbar .dim-label { color: @headerbar_fg_color; }
    /* Menus opened from the header take the popover colours, light in light mode. */
    headerbar popover .dim-label { color: @fanous_text_secondary; }
    .aun-badge { border: 1px solid alpha(currentColor, 0.5); border-radius: 999px; padding: 2px 10px; min-height: 18px; font-size: 12px; font-weight: 600; }
    .aun-badge.on-air { background-color: @fanous_primary; color: @fanous_on_primary; border-color: transparent; }
    .aun-new { background-color: @fanous_primary; border: 2px solid @window_bg_color; border-radius: 999px; min-width: 12px; min-height: 12px; }
    .aun-waiting { background-color: alpha(currentColor, 0.12); border-radius: 12px; }
    .aun-short { padding: 6px; }
    .aun-short-art { background-color: alpha(currentColor, 0.1); }
    .aun-short-views { font-size: 0.87em; }
    .aun-waiting.round { border-radius: 999px; }
    button.aun-channel { padding: 8px; }
    button.aun-row-heading { padding: 4px 10px; margin: 0 -10px; }
    .aun-pinned { background-color: alpha(currentColor, 0.06); padding: 10px 12px; }
    button.destructive-action { background-color: @fanous_error_fill; background-image: none; color: @fanous_on_error_fill; padding: 6px 14px; }
    button.library-action { padding: 6px 14px; min-height: 36px; }
    .aun-status-badge { border-radius: 999px; padding: 4px 12px; font-size: 0.85em; font-weight: 600; background-color: alpha(@fanous_primary, 0.16); color: @fanous_primary; border: none; }
    """;

var environment = AppEnvironment.Resolve(Environment.GetEnvironmentVariable("AUN_ENV"), AppEnvironment.BuildDefault);
var tenant = new BrandTenant(AppBrand.Current, environment.Hosts);
var store = new SettingsStore(Path.Combine(dataRoot, "settings.json"));
var settings = store.Load();
if (DemoHooks.Language is { Length: > 0 } lang) settings.Language = DemoHooks.Automation == "language" ? AppLanguage.Device : lang;
if (Enum.TryParse<ThemePreference>(DemoHooks.Theme, true, out var theme)) settings.Theme = theme;
if (DemoHooks.IsCaptionScene) settings.CaptionVowelMarks = DemoHooks.Automation is not ("caption-usual" or "caption-font-menu");

var automation = DemoHooks.Automation;
var exitAfter = DemoHooks.ExitAfter;

var localizer = new Localizer { PrimaryLanguage = AppLanguage.LinuxPrimary };
if (DemoHooks.Automation == "language" && DemoHooks.Demo) localizer.PrimaryLanguage = () => DemoHooks.Language;
localizer.Language = localizer.ResolveLanguage(settings.Language);
var blockedOut = new ViewerBlocksHandler(environment.VideosApi, new ViewerLanguageHandler(localizer));
var http = new HttpClient(blockedOut) { Timeout = TimeSpan.FromSeconds(30) };
http.DefaultRequestHeaders.UserAgent.ParseAdd(AppBrand.Token + "Linux/0.1");
// AUN_DEMO=1: the fixture catalog for review frames and store screenshots (no network, never in a normal launch).
var navigator = new Navigator();
var demoAuth = DemoHooks.Auth();
AlUmmahNow.CoreBridge.IAuthSession authSession = demoAuth ?? AccountsAuthSession.ForViewer(tenant, environment.ViewerClientId, new LibSecretStore(AppBrand.LinuxViewerName), new ShellBrowserLauncher(), localizer["auth.browser.done"],
    (oldId, newId) =>
    {
        if (settings.RenameAccount(oldId, newId)) store.Save(settings);
    });
var auth = new AuthViewModel(authSession);
AlUmmahNow.CoreBridge.ICatalogClient catalog = DemoHooks.Catalog(localizer.Language) ?? new HttpCatalogClient(http, environment.VideosApi, HttpLiveClient.TokenOf(authSession));
// CI's watch scenario plays a local fixture (AUN_FIXTURE_MEDIA), never a remote stream.
catalog = DemoHooks.WithFixtureMedia(catalog);
// AUN_DEMO_LIVE=1: fixture streams for review frames and the live scenarios (no network, never in a normal launch).
AlUmmahNow.CoreBridge.ILiveClient live = DemoHooks.Live(localizer.Language) ?? new HttpLiveClient(http, environment.VideosApi, HttpLiveClient.TokenOf(authSession));
var coreVersion = CoreRuntime.VersionOrNone();
// The check for a new version: none in a demo, or in a build that is no release.
var isDemo = DemoHooks.Demo;
if (isDemo && automation == "diagnostics") settings.TelemetryEnabled = DemoHooks.DiagnosticsOn;
var updateInstall = isDemo ? UpdateInstall.Development : UpdateInstalls.OnLinux(UpdateInstalls.IsReleaseBuild, File.Exists("/.flatpak-info"), AppContext.BaseDirectory, UpdateApp.Viewer);
MainWindow? viewer = null;
bool IsBusy() => viewer?.LiveWatch?.DefersUpdate == true;
var updateScene = UpdateScene.FromEnvironment(localizer, UpdateInstall.Flatpak, IsBusy);
// Opt-in usage diagnostics (Settings → Diagnostics); demo mode never reports.
var telemetry = isDemo ? NullTelemetryService.Instance
    : CoreTelemetryService.Start(tenant, AppBrand.Token + "Linux/" + version, version, localizer.Language, Path.Combine(dataRoot, "telemetry.json"), settings.TelemetryEnabled);
var updateStore = new UpdateStore(Path.Combine(dataRoot, "updates.json"));
// Arabic text in Noto Sans Arabic, before GTK draws any (#190).
AlUmmahNow.Updates.Views.ArabicFont.Apply();
var app = Adw.Application.New(AppBrand.LinuxViewerId, Gio.ApplicationFlags.NonUnique);
var exitCode = 0;

app.OnActivate += async (_, _) =>
{
    // The viewer's own symbolic icons, never the system theme's (Icons.cs)
    AlUmmahNow.Updates.Views.Icons.Register(Gdk.Display.GetDefault()!);
    var provider = Gtk.CssProvider.New();
    static string Night(string name) => AlUmmahNow.App.Theme.Fanous.Hex(AlUmmahNow.App.Theme.Fanous.Night(name));
    provider.LoadFromString(Css.Replace("@BACKGROUND@", AppBrand.Background).Replace("@NIGHT@", Night("Background"))
        .Replace("@ON_NIGHT@", Night("TextPrimary")).Replace("@NIGHT_ACCENT@", Night("Accent")).Replace("@NIGHT_RING@", Night("FocusRing")));
    Gtk.StyleContext.AddProviderForDisplay(Gdk.Display.GetDefault()!, provider, 600);
    // The Fawanees tokens from the shared registry (light or dark stylesheet, following Light/Dark).
    var tokens = Gtk.CssProvider.New();
    var styles = Adw.StyleManager.GetDefault();
    void LoadTokens() => tokens.LoadFromString(AlUmmahNow.App.Theme.Fanous.File(styles.GetDark() ? AlUmmahNow.App.Theme.Fanous.NativeDark : AlUmmahNow.App.Theme.Fanous.NativeLight));
    LoadTokens();
    styles.OnNotify += (_, e) =>
    {
        if (e.Pspec.GetName() == "dark") LoadTokens();
    };
    Gtk.StyleContext.AddProviderForDisplay(Gdk.Display.GetDefault()!, tokens, 599);

    var mpris = new MprisSession(SynchronizationContext.Current!);
    IMediaSession session = mpris;
    _ = mpris.StartAsync();

    var player = new GstMediaPlayer();
    MainWindow? window = null;
    app.OnShutdown += (_, _) => window?.Close();
    var updates = updateScene?.Service ?? new UpdateService(
        new CoreUpdateChecker(tenant, "viewer", "linux", version, AppBrand.Token + "Linux/" + version, updateStore.Load().Core),
        updateStore, updateInstall, version, IsBusy, new DownloadPageDelivery(new ShellBrowserLauncher()));
    var closing = new CancellationTokenSource();
    app.OnShutdown += (_, _) => closing.Cancel();
    var viewerDemo = DemoHooks.ViewerLibrary(localizer.Language);
    var viewerCore = viewerDemo == null ? new CoreViewerDuplicatesHost(tenant, AppBrand.Token + "Linux/" + version, authSession, () => localizer.Language) : null;
    IViewerLibraryApi libraryApi = (IViewerLibraryApi?)viewerDemo ?? viewerCore!.LibraryApi;
    IDuplicatesApi duplicatesApi = (IDuplicatesApi?)viewerDemo ?? viewerCore!.DuplicatesApi;
    var notificationClientFor = NotificationsSession.ClientFactory(http, environment.VideosApi, authSession);
#if DEMO_HOOKS
    if (DemoHooks.Demo || demoAuth != null)
        notificationClientFor = _ => new DemoNotifications(localizer.Language, automation, DemoHooks.FeaturesOff);
#endif
    var notifications = new NotificationsSession(auth, () => authSession.Account?.Subject, notificationClientFor, localizer);
    var browser = new ShellBrowserLauncher();
    // A video or a Short opens here; the search that opens it is made further down
    Func<Uri, bool>? openInApp = null;
    void OpenNotification(NotificationEntry item)
    {
        if (DemoHooks.Demo || NotificationLinks.Link(item.ActionUrl, environment.Site, localizer.Language) is not { } link) return;
        if (openInApp?.Invoke(link) != true) browser.Open(link);
    }
    // Act as: one choice in the account menu; card actions send it as the website does
    var identity = new ViewerIdentityViewModel(auth, settings, store, localizer);
    var searchClient = DemoHooks.ViewerSearch() ?? new HttpViewerSearchClient(catalog, environment.VideosApi, http, authSession, identity);
    identity.Client = searchClient as IViewerIdentityClient;
    var blocks = new ViewerBlocksViewModel(DemoHooks.ViewerBlocks(settings) ?? new HttpViewerBlocksClient(http, environment.VideosApi, authSession), auth, settings, store, localizer);
    blockedOut.Blocks = () => blocks.Entries;
    blockedOut.Token = HttpLiveClient.TokenOf(authSession);
    var search = new ViewerSearchViewModel(searchClient, settings, store, navigator, localizer, environment.Site, new ShellBrowserLauncher());
    openInApp = link => search.OpenVideoLink(link, environment.ShortLinkHost);
    window = new MainWindow(app, catalog, localizer, navigator, player, session, http, settings, store, auth, live, environment.ShortLinkHost, updates, telemetry, notifications, OpenNotification, libraryApi, duplicatesApi, search,
        DemoHooks.ViewerEvents(localizer.IsRtl) ?? new HttpEventsClient(http, environment.VideosApi, HttpLiveClient.TokenOf(authSession)));
    viewer = window;
    window.UseIdentity(identity);
    window.UseBlocks(blocks);
    _ = blocks.RefreshAsync();
    _ = identity.RefreshAsync();
    IVideosProfileApi videosProfileApi = new HttpVideosProfileClient(http, environment.VideosApi, authSession);
#if DEMO_HOOKS
    if (DemoHooks.Demo || demoAuth != null)
        videosProfileApi = AlwaysExistsVideosProfileApi.Instance;
#endif
    var videosProfiles = new VideosProfileSession(
        auth,
        () => authSession.Account is { Subject.Length: > 0 } a ? new VideosProfileAccount(a.Subject, a.Email, a.DisplayName) : null,
        videosProfileApi,
        localizer,
        onCreated: (_, _) => _ = identity.RefreshAsync());
    var videosProfileView = new VideosProfileView(videosProfiles, localizer, window.Root, auth.SignOut);
    app.OnShutdown += (_, _) =>
    {
        videosProfileView.Dispose();
        videosProfiles.Dispose();
        notifications.Dispose();
    };
    try
    {
        auth.Restore();
    }
    catch (IOException ex)
    {
        Log.For("app").Warn("keyring unavailable", ex);
    }


    var sawCaption = false;
    double furthest = 0;
    var pipScene = automation is "pip" or "pip-portrait" or "pip-return" ? new PictureInPictureScene(automation) : null;
    if (exitAfter > 0)
    {
        var opensList = DemoHooks.OpensChannelList(automation);
        GLib.Functions.TimeoutAdd(0, 200, () =>
        {
            // Again if the page was drawn anew and closed it
            if (opensList && window.WatchCredit != null && !window.CreditSheetOpen) window.OpenCreditSheet();
            if (window.Watch is { } w)
            {
                if (w.Caption.Length > 0) sawCaption = true;
                pipScene?.Sample(w);
                furthest = Math.Max(furthest, w.Position);
            }

            return true;
        });
        GLib.Functions.TimeoutAdd(0, (uint)exitAfter * 1000, () =>
        {
            var isPlayback = DemoHooks.IsCaptionScene || automation.StartsWith("watch:", StringComparison.Ordinal)
                || pipScene != null || DemoHooks.PlaysShort(automation) || automation is "playlist-player" or "shorts-menu" or "watch-channel" or "watch-channel-no-logo";
            var pass = isPlayback
                ? (pipScene?.Ready ?? true) && furthest > 2 && (sawCaption || DemoHooks.ExpectNoCaption) && window.Watch?.PlaybackFailed == false
                : automation is "library" or "library-duplicates"
                ? window.Library.Collections.Count > 0 && (automation != "library-duplicates" || window.Library.ActiveCleanup?.Groups.Count > 0)
                : DemoHooks.SubscriptionsPassed(search.Subscriptions, navigator) is { } channelsShown ? channelsShown
                : DemoHooks.CollaborationPassed(automation, window.WatchCredit, window.CreditSheetOpen) is { } credited ? credited
                : DemoHooks.ChannelPassed(automation, window.BrowsePage) is { } channelShown ? channelShown
                : DemoHooks.LivePassed(automation, window.LiveList, window.LiveWatch, auth, furthest) is { } asAsked
                ? asAsked
                : window.Home.Rails.Count > 0;
            pass = pass && DemoHooks.HomeShortsPassed(automation, window.Home.Shorts) != false && DemoHooks.ShortsMenuPassed(automation, navigator) != false;
            pass = pass && window.LiveTitlesAreWhole
                && (automation != "notifications-badge" || window.NotificationsVisible)
                && (automation is not ("notifications-open" or "notifications-collab") || window.NotificationsInboxLoaded);
            // Cards side by side are even, whatever their titles (the demo has a long one beside short ones; an update page has no card)
            var cardHeights = window.CardTextHeights;
            if (automation == "home" && DemoHooks.Demo) pass = pass && cardHeights.Count <= 1;
            if (automation == "accounts-menu") pass = pass && identity.OtherAccounts.Count == 2;
            if (automation == "your-channels") pass = pass && identity.ChannelGroups.Count == 2;
            if (automation == "act-as-menu") pass = pass && identity.Rows.Count == 3 && identity.ChannelId == null;
            if (automation is "act-as-comment" or "comment-too-often") pass = pass && identity.ChannelId == "demo-acting-channel" && window.Watch != null;
            if (automation == "comment-too-often") pass = pass && window.CommentProblem == SendPause.TextKey;
            // The channel row under the video: its count has come, and Subscribe says what the review account is
            if (automation is "watch-channel" or "watch-channel-no-logo")
                pass = pass && window.WatchChannel is { CanOpen: true, SubscribersText.Length: > 0 } row && row.IsSubscribed == (automation == "watch-channel-no-logo");
            // No icon on screen is GTK's "image missing" page
            var missingIcons = AlUmmahNow.Updates.Views.Icons.Missing(window.Root);
            if (window.CompactWindow is { } compact) missingIcons += AlUmmahNow.Updates.Views.Icons.Missing(compact);
            if (pipScene != null) pass = pass && (window.CompactWindow?.GetMapped() == true) == (automation is "pip" or "pip-portrait");
            pass = pass && missingIcons.Length == 0;
#if DEMO_HOOKS
            pass = pass && DemoHooks.TallPlayerPassed(automation, navigator, window, window.Watch) != false && DemoHooks.BlocksPassed(automation, navigator, window) != false;
            if (automation.StartsWith("header-", StringComparison.Ordinal))
            {
                var (places, headerWrong) = window.HeaderPlaces();
                pass = pass && headerWrong.Length == 0;
                Log.For("automation").Info($"HEADER {places} wrong='{headerWrong}'");
            }
#endif
            if (automation == "caption-vowel-marks") Log.For("automation").Info(CaptionFont.Measure(Gtk.Label.New("")));
            var updateWrong = updateScene?.Wrong(window.Updates);
            pass = pass && updateWrong == null;
            if (updateScene != null) Log.For("automation").Info($"UPDATE {updateScene.Name} {updateWrong ?? "ok"}");
            Log.For("automation").Info($"AUTOMATION {automation} core={coreVersion} rails={window.Home.Rails.Count} furthest={furthest:F1} caption={sawCaption} titlesWhole={window.LiveTitlesAreWhole} cardTextHeights={string.Join('/', cardHeights)} missingIcons='{missingIcons}' RESULT {(pass ? "PASS" : "FAIL")}");
            exitCode = pass ? 0 : 3;
            app.Quit();
            return false;
        });
    }

    var started = window.StartAsync();
    _ = updates.RunAsync(closing.Token);
    if (updateScene != null)
    {
        GLib.Functions.TimeoutAdd(0, 6000, () =>
        {
            if (updateScene.IsInSettings && updates.IsSectionVisible) navigator.Push(new Route.Settings());
            _ = updateScene.ActAsync(window.Updates);
            return false;
        });
    }

    if (isDemo && automation.StartsWith("notifications-", StringComparison.Ordinal))
    {
        await auth.SignInAsync();
        if (automation is "notifications-open" or "notifications-collab")
        {
            await started;
            // The final home render replaces the header. Open only after that anchor is laid out.
            GLib.Functions.IdleAdd(GLib.Constants.PRIORITY_LOW, () => { window.OpenNotifications(); return false; });
        }
    }
    if (isDemo && automation == "search-empty")
        navigator.Push(new Route.Search(new ViewerSearchQuery("Moonlght", "video", "video")));
    else if (isDemo && automation == "search")
        navigator.Push(new Route.Search(new ViewerSearchQuery(localizer.IsRtl ? "تلاوة" : "Recitation")));
    else if (isDemo && automation == "explore") navigator.Push(new Route.Explore());
    else if (DemoHooks.ChannelRoute(automation) is { } channelScene) navigator.Push(channelScene);
    else if (DemoHooks.CollaborationRoute(automation, localizer["viewer.nav.shorts"], localizer.IsRtl) is { } creditScene) navigator.Push(creditScene);
    else if (isDemo && automation == "channel") navigator.Push(new Route.Channel("demo-channel"));
    else if (isDemo && automation == "events")
    {
        await started;
        navigator.Push(new Route.Events());
    }
    else if (isDemo && automation is "history" or "liked" or "watch-later")
    {
        await auth.SignInAsync();
        navigator.Push(new Route.Collection(automation switch
        {
            "history" => ViewerCollection.History,
            "liked" => ViewerCollection.Liked,
            _ => ViewerCollection.WatchLater,
        }));
    }
    else if (isDemo && automation == "playlist") navigator.Push(new Route.Playlist("demo-playlist"));
    else if (isDemo && automation is "shorts-menu" or "shorts-menu-failed") window.OpenDestination("shorts");
    else if (isDemo && automation == "shorts") navigator.Push(new Route.Shorts());
    else if (isDemo && automation == "playlist-player")
    {
        var item = new ViewerSearchItem("video", "fixture", new LocalizedText(localizer["viewer.nav.shorts"]), null);
        navigator.Push(new Route.PlaybackQueue(new LocalizedText(localizer["viewer.search.kind.playlist"]), new[] { item }, 0, false));
    }
    else if (isDemo && automation == "pip-queue") navigator.Push(PictureInPictureScene.Queue(localizer));
    else if (isDemo && automation == "pip-portrait") navigator.Push(new Route.Watch("fixture-short"));
    else if (isDemo && automation is ("watch-channel" or "pip" or "pip-return")) navigator.Push(new Route.Watch("fixture"));
    else if (isDemo && automation == "watch-channel-no-logo")
    {
        await auth.SignInAsync();
        navigator.Push(new Route.Watch("fixture-no-logo"));
    }
    else if (isDemo && automation == "sidebar") await auth.SignInAsync();
    else if (isDemo && automation.StartsWith("header-", StringComparison.Ordinal))
    {
        if (!automation.EndsWith("-out", StringComparison.Ordinal)) await auth.SignInAsync();
        navigator.Push(new Route.Explore());
    }
    else if (isDemo && automation is "act-as-menu" or "act-as-comment" or "comment-too-often" or "accounts-menu" or "your-channels")
    {
        await auth.SignInAsync();
        await identity.RefreshAsync();
        if (automation is "act-as-comment" or "comment-too-often")
        {
            if (identity.Rows.FirstOrDefault(r => r.Id == "demo-acting-channel") is { } channel) identity.Choose(channel);
            var item = new ViewerSearchItem("video", "fixture-short", new LocalizedText(localizer["viewer.nav.shorts"]), null, IsShort: true);
            navigator.Push(new Route.PlaybackQueue(new LocalizedText(localizer["viewer.nav.shorts"]), new[] { item }, 0, true));
        }
    }
    else if (DemoHooks.IsSubscriptionsScene)
    {
        await auth.SignInAsync();
        var subscriptions = search.Subscriptions!;
        subscriptions.Use(auth.Subject);
        await DemoHooks.OpenSubscriptionsAsync(subscriptions, navigator);
        if (automation == "all-subscriptions-ask") _ = window.AskFirstUnsubscribeAsync();
    }
    else if (isDemo && automation is "diagnostics" or "language") navigator.Push(new Route.Settings());
    else if (isDemo && (automation == "library" || automation == "library-duplicates"))
    {
        await auth.SignInAsync();
        navigator.Push(new Route.Library(automation == "library-duplicates" ? "me" : null));
    }
    else if (DemoHooks.IsCaptionScene) navigator.Push(new Route.Watch("fixture"));
    else if (automation.StartsWith("watch:", StringComparison.Ordinal)) navigator.Push(new Route.Watch(automation.Substring(6)));
    if (DemoHooks.ShortsRoute(automation, localizer["viewer.nav.shorts"], localizer["viewer.search.kind.playlist"], localizer.Language) is { } shortScene) navigator.Push(shortScene);
#if DEMO_HOOKS
    _ = DemoHooks.ShortsActAsync(automation, window.Home.Shorts, navigator, window);
    _ = DemoHooks.BlocksActAsync(automation, auth, window);
#endif
    if (DemoHooks.LiveRoute(automation) is { } route)
    {
        navigator.Push(route);
        _ = DemoHooks.LiveActAsync(automation, () => window.LiveWatch, auth);
    }

    await started;
};

var rc = app.RunWithSynchronizationContext(null);
return rc != 0 ? rc : exitCode;
