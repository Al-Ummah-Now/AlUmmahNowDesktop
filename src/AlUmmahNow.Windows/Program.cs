using AlUmmahNow.Contrast;
using AlUmmahNow.App.Demo;
using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.Services;
using AlUmmahNow.App.Updates;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Duplicates;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Native;
using AlUmmahNow.CoreBridge.Native.Duplicates;
using AlUmmahNow.CoreBridge.Native.Studio;
using AlUmmahNow.CoreBridge.Temporary;
using AlUmmahNow.Updates.Views;
using AlUmmahNow.Windowing;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;

namespace AlUmmahNow.Windows;

public sealed partial class App : Application
{
    private Window? _window;

    // Held in fields: a DispatcherQueueTimer referenced only locally can be garbage collected.
#if DEMO_HOOKS
    private DispatcherQueueTimer? _sampleTimer;
    private DispatcherQueueTimer? _endTimer;
#endif
    private DispatcherQueueTimer? _updateTimer;

    public App()
    {
        UnhandledException += (_, e) =>
        {
            ReportCrash("unhandled: " + e.Message + "\n" + e.Exception);
            CrashLog.Capture(e.Exception);
        };
        InitializeComponent();
    }

    /// <summary>Opt-in usage diagnostics.</summary>
    private static ITelemetryService _telemetry = NullTelemetryService.Instance;

    private static void ReportCrash(string text)
    {
        CrashLog.Write("viewer", text);
        try
        {
            // CI's scenarios read it next to their result
            File.AppendAllText((DemoHooks.Result ?? "aun-result.txt") + ".crash.txt", text + "\n");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // An installed app's own folder (Program Files) is not writable: crash.log has it
        }
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        // Application.Resources only exists from here on (not in App()).
        try
        {
            SystemBrushes.Start();
            ViewerTheme.Apply(this);
        }
        catch (Exception ex)
        {
            // Never a dead viewer over styling: report it, keep the stock accent.
            ReportCrash("theme: " + ex);
        }

        try
        {
            await LaunchAsync();
        }
        catch (Exception ex)
        {
            CrashLog.Capture(ex);
            ReportCrash("launch: " + ex);
            throw;
        }
    }

    private async Task LaunchAsync()
    {

        var environment = AppEnvironment.Resolve(Environment.GetEnvironmentVariable("AUN_ENV"), AppEnvironment.BuildDefault);
        var tenant = new BrandTenant(AppBrand.Current, environment.Hosts);
        // What a person can send when something goes wrong: %LOCALAPPDATA%\AlUmmahNow\logs (with crash.log)
        if (!DemoHooks.Demo)
        {
            Log.AddSink(new FileLogSink(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppBrand.WindowsViewerFolder, "logs", "viewer.log")));
            Log.For("app").Info($"{AppBrand.Name} {UpdateText.VersionOf(typeof(App).Assembly)} for Windows, environment {environment.Name}, core {CoreRuntime.VersionOrNone()}");
        }
        var store = new SettingsStore(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppBrand.WindowsViewerFolder, "settings.json"));
        var settings = store.Load();
        if (DemoHooks.Language is { Length: > 0 } lang) settings.Language = DemoHooks.Automation == "language" ? AppLanguage.Device : lang;
        if (Enum.TryParse<ThemePreference>(DemoHooks.Theme, true, out var theme)) settings.Theme = theme;
        if (DemoHooks.IsCaptionScene) settings.CaptionVowelMarks = DemoHooks.Automation is not ("caption-usual" or "caption-font-menu");
        var automation = DemoHooks.Automation;
        if (DemoHooks.Demo && automation == "diagnostics")
            settings.TelemetryEnabled = DemoHooks.DiagnosticsOn;
        var exitAfter = DemoHooks.ExitAfter;

        var localizer = new Localizer { PrimaryLanguage = () => global::Windows.System.UserProfile.GlobalizationPreferences.Languages.FirstOrDefault() };
        if (DemoHooks.Automation == "language" && DemoHooks.Demo) localizer.PrimaryLanguage = () => DemoHooks.Language;
        localizer.Language = localizer.ResolveLanguage(settings.Language);
        var blockedOut = new ViewerBlocksHandler(environment.VideosApi, new ViewerLanguageHandler(localizer));
        var http = new HttpClient(blockedOut) { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd(AppBrand.Token + "Windows/0.1");
        // AUN_DEMO=1: fixture catalog for the store screenshots (no network, never in a normal launch).
        var navigator = new Navigator();
        var secureStore = new DpapiSecureStore(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppBrand.WindowsViewerFolder, "secure"));
        var demoAuth = DemoHooks.Auth();
        IAuthSession authSession = demoAuth ?? AccountsAuthSession.ForViewer(tenant, environment.ViewerClientId, secureStore, new ShellBrowserLauncher(), localizer["auth.browser.done"],
            (oldId, newId) =>
            {
                if (settings.RenameAccount(oldId, newId)) store.Save(settings);
            });
        var auth = new AuthViewModel(authSession);
        ICatalogClient catalog = DemoHooks.Catalog(localizer.Language) ?? new HttpCatalogClient(http, environment.VideosApi, HttpLiveClient.TokenOf(authSession));
        // CI's watch scenario plays a local fixture (AUN_FIXTURE_MEDIA), never a remote stream.
        catalog = DemoHooks.WithFixtureMedia(catalog);
        auth.Restore();
        // AUN_DEMO_LIVE=1: fixture streams for review frames and the live scenarios (no network, never in a normal launch).
        ILiveClient live = DemoHooks.Live(localizer.Language) ?? new HttpLiveClient(http, environment.VideosApi, HttpLiveClient.TokenOf(authSession));
        var coreVersion = CoreRuntime.VersionOrNone();
        var ui = DispatcherQueue.GetForCurrentThread();
#if UPDATE_TEST
        // The test's live stream is a short file.
        const bool loopPlayback = true;
#else
        const bool loopPlayback = false;
#endif
        var player = new WindowsMediaPlayer(ui, traceStartup: exitAfter > 0, loopPlayback: loopPlayback);
        var session = new SmtcSession(player, ui);
        // The check for a new version: none in a demo, or in a build that is no release.
        var version = UpdateText.VersionOf(typeof(App).Assembly);
        Shell? shown = null;
        bool IsBusy() => shown?.LiveWatch?.DefersUpdate == true;
        var updateScene = UpdateScene.FromEnvironment(localizer, UpdateInstall.Msix, IsBusy);
        var updateStore = new UpdateStore(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppBrand.WindowsViewerFolder, "updates.json"));
        var updates = updateScene?.Service ?? WindowsInstall.Service("viewer", tenant, version, AppBrand.Token + "Windows/" + version,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppBrand.WindowsViewerFolder), updateStore, DemoHooks.Demo, IsBusy, WindowsEnd.Close);
        // Demo mode and CI scenarios never report.
        if (!DemoHooks.Demo)
            _telemetry = CoreTelemetryService.Start(tenant, AppBrand.Token + "Windows/" + version, version, localizer.Language,
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppBrand.WindowsViewerFolder, "telemetry.json"), settings.TelemetryEnabled);
        var viewerDemo = DemoHooks.ViewerLibrary(localizer.Language);
        var viewerCore = viewerDemo == null ? new CoreViewerDuplicatesHost(tenant, AppBrand.Token + "Windows/" + version, authSession, () => localizer.Language) : null;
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
        var shell = shown = new Shell(catalog, localizer, navigator, player, session, settings, store, auth, live, environment.ShortLinkHost, updates, WindowsEnd.Close, _telemetry, notifications, OpenNotification, libraryApi, duplicatesApi, search,
            DemoHooks.ViewerEvents(localizer.IsRtl) ?? new HttpEventsClient(http, environment.VideosApi, HttpLiveClient.TokenOf(authSession)));
        shell.UseIdentity(identity);
        shell.UseBlocks(blocks);
        CrashLog.Observe(blocks.RefreshAsync(), "read the blocked channels");
        CrashLog.Observe(identity.RefreshAsync(), "load viewer identities");
        var closing = new CancellationTokenSource();

        var window = _window = new Window();
        window.Activated += (_, _) => localizer.Language = localizer.ResolveLanguage(settings.Language);
        shell.ViewerWindow = window.AppWindow;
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
            onCreated: (_, _) => CrashLog.Observe(identity.RefreshAsync(), "refresh viewer identity after profile create"));
        var videosProfileView = new VideosProfileView(videosProfiles, localizer, () => shell.Root, auth.SignOut);
        window.Closed += (_, _) =>
        {
            videosProfileView.Dispose();
            videosProfiles.Dispose();
            notifications.Dispose();
        };
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
        void ApplyCaptionLanguage()
        {
            WindowLayout.Apply(hwnd, localizer.IsRtl);
            window.Title = localizer["app.name"];
        }
        ApplyCaptionLanguage();
        localizer.LanguageChanged += (_, _) => ApplyCaptionLanguage();
        window.Content = shell.Root;
        // The title bar follows the viewer's theme, not Windows'
        var titleBar = _window.AppWindow.TitleBar;
        TitleBarTheme TitleTheme() => SystemBrushes.IsHighContrast ? TitleBarTheme.UseDefaultAppMode : shell.IsDark ? TitleBarTheme.Dark : TitleBarTheme.Light;
        void Title() => titleBar.PreferredTheme = TitleTheme();
        shell.Root.ActualThemeChanged += (_, _) => Title();
        // Built anew: an edge that is there in high contrast only is not a brush
        SystemBrushes.Painted += () =>
        {
            Title();
            shell.Rebuild();
        };
        Title();
        shell.KeepMinimumSize();
        var reviewSize = (DemoHooks.WindowSize ?? "").Split('x');
        if (reviewSize.Length == 2 && int.TryParse(reviewSize[0], out var reviewWidth)
            && int.TryParse(reviewSize[1], out var reviewHeight) && reviewWidth > 0 && reviewHeight > 0)
            _window.AppWindow.MoveAndResize(new global::Windows.Graphics.RectInt32(20, 20, reviewWidth, reviewHeight));
        else
        {
            _window.AppWindow.Resize(new global::Windows.Graphics.SizeInt32(1280, 800));
            if (_window.AppWindow.Presenter is OverlappedPresenter presenter) presenter.Maximize();
        }
        var leaving = Task.CompletedTask;
        WindowsEnd.Attach(_window, updates, new Action[] { closing.Cancel, shell.EndPresentation, player.Stop, () => leaving = shell.LeaveLive() },
            stop => Task.WhenAny(leaving, Task.Delay(TimeSpan.FromSeconds(2), stop)), allowRestart: updateScene == null,
            handleClose: shell.CloseCompact);
        _window.VisibilityChanged += (_, e) => shell.SetHidden(!e.Visible);
        _window.Activated += (_, e) =>
        {
            if (e.WindowActivationState != WindowActivationState.Deactivated) shell.Returned();
        };
        _window.Activate();

#if DEMO_HOOKS
        var furthest = 0d;
        var sawCaption = false;
        var pipScene = automation is "pip" or "pip-portrait" or "pip-return" ? new PictureInPictureScene(automation) : null;
        if (exitAfter > 0)
        {
            var capture = AutomationEnd.FromEnvironment();
            var waitsForLive = updateScene?.Name == "waiting";
            var isQueuePlayer = pipScene != null || DemoHooks.IsCaptionScene || DemoHooks.PlaysShort(automation) || automation is "playlist-player" or "shorts-menu" or "watch-channel" or "watch-channel-no-logo";
            bool PlaybackHasAdvanced() => (pipScene?.Ready ?? true) && furthest > 2 && (sawCaption || DemoHooks.ExpectNoCaption) && shell.Watch?.PlaybackFailed == false;
            bool WaitingDuringPlayback() => furthest > 2 && IsBusy() && updates.View.Stage == UpdateStage.Waiting;
            var sample = _sampleTimer = ui.CreateTimer();
            sample.Interval = TimeSpan.FromMilliseconds(200);
            // The longest the UI thread went without a turn while a video was starting (CI's slow-start scene).
            long lastTick = 0, startingGap = 0;
            var opensList = DemoHooks.OpensChannelList(automation);
            sample.Tick += (_, _) =>
            {
                // Again if the page was drawn anew and closed it
                if (opensList && shell.WatchCredit != null && !shell.CreditSheetOpen) shell.OpenCreditSheet();
                var now = Environment.TickCount64;
                if (lastTick > 0 && shell.Watch?.IsStarting == true) startingGap = Math.Max(startingGap, now - lastTick - 200);
                lastTick = now;
                if (shell.Watch is { } w)
                {
                    pipScene?.Sample(w);
                    furthest = Math.Max(furthest, w.Position);
                    sawCaption |= w.Caption.Length > 0;
                    if ((waitsForLive && WaitingDuringPlayback()) || (isQueuePlayer && PlaybackHasAdvanced())
                        || (automation == "collab-live" && furthest > 2)) capture.Ready();
                }
            };
            sample.Start();
            var end = _endTimer = ui.CreateTimer();
            end.Interval = TimeSpan.FromSeconds(exitAfter);
            end.IsRepeating = false;
            end.Tick += (_, _) =>
            {
                if (capture.Waits())
                {
                    end.Interval = TimeSpan.FromMilliseconds(500);
                    end.Start();
                    return;
                }

                var isWatch = automation.StartsWith("watch:", StringComparison.Ordinal);
                var pass = isWatch || isQueuePlayer
                    ? PlaybackHasAdvanced()
                    : automation is "library" or "library-duplicates" ? shell.Library.Collections.Count > 0 && (automation != "library-duplicates" || shell.Library.ActiveCleanup?.Groups.Count > 0)
                    : DemoHooks.SubscriptionsPassed(search.Subscriptions, navigator) is { } channelsShown ? channelsShown
                    : DemoHooks.CollaborationPassed(automation, shell.WatchCredit, shell.CreditSheetOpen) is { } credited ? credited
                    : DemoHooks.ChannelPassed(automation, shell.BrowsePage) is { } channelShown ? channelShown
                    : DemoHooks.LivePassed(automation, shell.LiveList, shell.LiveWatch, auth, furthest) is { } asAsked ? asAsked
                    : shell.Home.Rails.Count > 0;
                var updateWrong = updateScene?.Wrong(shell.Updates);
                if (updateWrong == null && updateScene != null && !shell.Updates.IsPainted) updateWrong = "not the system's colors";
                var updateLine = updateScene == null ? "" : $" update={updateScene.Name}:{updateWrong ?? "ok"}";
                var (accents, wrong) = ViewerTheme.Check(shell.Root, shell.IsDark, shell.Updates);
                if (accents == 0 && (isWatch || automation.StartsWith("behind:", StringComparison.Ordinal))) wrong = "nothing found";
                var title = titleBar.PreferredTheme;
                var (looked, strays) = SystemBrushes.Strays(shell.Root);
                pass = pass && DemoHooks.HomeShortsPassed(automation, shell.Home.Shorts) != false && DemoHooks.ShortsMenuPassed(automation, navigator) != false
                        && DemoHooks.TallPlayerPassed(automation, navigator, shell, shell.Watch) != false && DemoHooks.BlocksPassed(automation, navigator, shell) != false;
                pass = pass && (!waitsForLive || WaitingDuringPlayback()) && updateWrong == null && shell.IsBuiltOnce && shell.LiveTitlesAreWhole && wrong.Length == 0 && title == TitleTheme() && strays.Length == 0
                    && (automation != "notifications-badge" || shell.NotificationsVisible)
                    && (automation is not ("notifications-open" or "notifications-collab") || shell.NotificationsInboxLoaded)
                    && (!DemoHooks.ExpectHighContrast || (SystemBrushes.IsHighContrast && looked > 0));
                // Cards side by side are even, whatever their titles (the demo has a long one beside short ones; an update page has no card)
                var cardHeights = shell.CardTextHeights;
                if (automation == "home" && DemoHooks.Demo) pass = pass && cardHeights.Count <= 1;
                if (DemoHooks.SlowOpenMs > 0) pass = pass && startingGap < 1000;
                var mediaPlayerCreated = player.CreatedPlayer != null;
                if (automation == "home") pass = pass && !mediaPlayerCreated;
                if (automation == "accounts-menu") pass = pass && identity.OtherAccounts.Count == 2;
                if (automation == "your-channels") pass = pass && identity.ChannelGroups.Count == 2;
                if (automation == "act-as-menu") pass = pass && identity.Rows.Count == 3 && identity.ChannelId == null;
                if (automation is "act-as-comment" or "comment-too-often") pass = pass && identity.ChannelId == "demo-acting-channel" && shell.Watch != null;
                if (automation == "comment-too-often") pass = pass && shell.CommentProblem == SendPause.TextKey;
                // The channel row under the video: its count has come, and Subscribe says what the review account is
                if (automation is "watch-channel" or "watch-channel-no-logo")
                    pass = pass && shell.WatchChannel is { CanOpen: true, SubscribersText.Length: > 0 } row && row.IsSubscribed == (automation == "watch-channel-no-logo");
                var header = automation.StartsWith("header-", StringComparison.Ordinal) ? shell.HeaderPlaces() : ("", "");
                pass = pass && header.Item2.Length == 0;
                var notificationLine = automation.StartsWith("notifications-", StringComparison.Ordinal) ? $" notifications={shell.NotificationsCaptureState}" : "";
                var resultPath = DemoHooks.Result ?? "aun-result.txt";
                if (player.StartupTrace is { Length: > 0 } trace) File.WriteAllText(resultPath + ".media.txt", trace);
                File.WriteAllText(resultPath,
                    $"AUTOMATION {automation} core={coreVersion} rails={shell.Home.Rails.Count} furthest={furthest:F1} caption={sawCaption} failed={shell.Watch?.PlaybackFailed} mediaPlayerCreated={mediaPlayerCreated} once={shell.IsBuiltOnce}{updateLine} accents={accents} notGold='{wrong}' titleBar={title} highContrast={SystemBrushes.IsHighContrast} looked={looked} strays='{strays}' titlesWhole={shell.LiveTitlesAreWhole} cardTextHeights={string.Join('/', cardHeights)}{notificationLine}{(header.Item1.Length > 0 ? $" header='{header.Item1}' headerWrong='{header.Item2}'" : "")}{(DemoHooks.SlowOpenMs > 0 ? $" startingGapMs={startingGap}" : "")}{(automation == "caption-vowel-marks" ? " " + Shell.MeasureCaptionFont() : "")} RESULT {(pass ? "PASS" : "FAIL")}");
                shell.EndPresentation();
                player.Stop();
                Exit();
            };
            end.Start();
        }
#endif

        var started = shell.StartAsync();
        CrashLog.Observe(updates.RunAsync(closing.Token), "run viewer update checks");
        if (updateScene != null)
        {
            var act = _updateTimer = ui.CreateTimer();
            act.Interval = TimeSpan.FromSeconds(6);
            act.IsRepeating = false;
            act.Tick += (_, _) =>
            {
                if (updateScene.IsInSettings && updates.IsSectionVisible) navigator.Push(new Route.Settings());
                // The page's controls are there a moment later
                ui.TryEnqueue(DispatcherQueuePriority.Low, () => CrashLog.Observe(updateScene.ActAsync(shell.Updates), "run viewer update scenario"));
            };
            act.Start();
        }

        if (DemoHooks.Demo && automation.StartsWith("notifications-", StringComparison.Ordinal))
        {
            await auth.SignInAsync();
            if (automation is "notifications-open" or "notifications-collab")
            {
                await started;
                ui.TryEnqueue(DispatcherQueuePriority.Low, shell.OpenNotifications);
            }
        }
        if (DemoHooks.Demo && automation == "search-empty")
            navigator.Push(new Route.Search(new ViewerSearchQuery("Moonlght", "video", "video")));
        else if (DemoHooks.Demo && automation == "search")
            navigator.Push(new Route.Search(new ViewerSearchQuery(localizer.IsRtl ? "تلاوة" : "Recitation")));
        else if (DemoHooks.Demo && automation == "explore") navigator.Push(new Route.Explore());
        else if (DemoHooks.ChannelRoute(automation) is { } channelScene) navigator.Push(channelScene);
        else if (DemoHooks.CollaborationRoute(automation, localizer["viewer.nav.shorts"], localizer.IsRtl) is { } creditScene) navigator.Push(creditScene);
        else if (DemoHooks.Demo && automation == "channel") navigator.Push(new Route.Channel("demo-channel"));
        else if (DemoHooks.Demo && automation == "events")
        {
            await started;
            navigator.Push(new Route.Events());
        }
        else if (DemoHooks.Demo && automation is "history" or "liked" or "watch-later")
        {
            await auth.SignInAsync();
            navigator.Push(new Route.Collection(automation switch
            {
                "history" => ViewerCollection.History,
                "liked" => ViewerCollection.Liked,
                _ => ViewerCollection.WatchLater,
            }));
        }
        else if (DemoHooks.Demo && automation == "playlist") navigator.Push(new Route.Playlist("demo-playlist"));
        else if (DemoHooks.Demo && automation is "shorts-menu" or "shorts-menu-failed") shell.OpenDestination("shorts");
        else if (DemoHooks.Demo && automation == "shorts") navigator.Push(new Route.Shorts());
        else if (DemoHooks.Demo && automation == "playlist-player")
        {
            var item = new ViewerSearchItem("video", "fixture", new LocalizedText(localizer["viewer.nav.shorts"]), null);
            navigator.Push(new Route.PlaybackQueue(new LocalizedText(localizer["viewer.search.kind.playlist"]), new[] { item }, 0, false));
        }
        else if (DemoHooks.Demo && automation == "pip-queue") navigator.Push(PictureInPictureScene.Queue(localizer));
        else if (DemoHooks.Demo && automation == "pip-portrait") navigator.Push(new Route.Watch("fixture-short"));
        else if (DemoHooks.Demo && automation is ("watch-channel" or "pip" or "pip-return")) navigator.Push(new Route.Watch("fixture"));
        else if (DemoHooks.Demo && automation == "watch-channel-no-logo")
        {
            await auth.SignInAsync();
            navigator.Push(new Route.Watch("fixture-no-logo"));
        }
        else if (DemoHooks.Demo && automation == "sidebar") await auth.SignInAsync();
        else if (DemoHooks.Demo && automation.StartsWith("header-", StringComparison.Ordinal))
        {
            if (!automation.EndsWith("-out", StringComparison.Ordinal)) await auth.SignInAsync();
            navigator.Push(new Route.Explore());
        }
        else if (DemoHooks.Demo && automation is "act-as-menu" or "act-as-comment" or "comment-too-often" or "accounts-menu" or "your-channels")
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
            if (automation == "all-subscriptions-ask") CrashLog.Observe(shell.AskFirstUnsubscribeAsync(), "ask before an unsubscribe");
        }
        else if (DemoHooks.Demo && automation is "diagnostics" or "language") navigator.Push(new Route.Settings());
        else if (DemoHooks.Demo && (automation == "library" || automation == "library-duplicates"))
        {
            await auth.SignInAsync();
            navigator.Push(new Route.Library(automation == "library-duplicates" ? "me" : null));
        }
        else if (DemoHooks.IsCaptionScene) navigator.Push(new Route.Watch("fixture"));
        else if (automation.StartsWith("watch:", StringComparison.Ordinal)) navigator.Push(new Route.Watch(automation.Substring(6)));
        if (DemoHooks.ShortsRoute(automation, localizer["viewer.nav.shorts"], localizer["viewer.search.kind.playlist"], localizer.Language) is { } shortScene) navigator.Push(shortScene);
#if DEMO_HOOKS
        CrashLog.Observe(DemoHooks.ShortsActAsync(automation, shell.Home.Shorts, navigator, shell), "run viewer Shorts scenario");
        CrashLog.Observe(DemoHooks.BlocksActAsync(automation, auth, shell), "run viewer blocks scenario");
#endif
        if (DemoHooks.LiveRoute(automation) is { } route)
        {
            navigator.Push(route);
            CrashLog.Observe(DemoHooks.LiveActAsync(automation, () => shell.LiveWatch, auth), "run viewer live scenario");
        }

        await started;
    }
}
