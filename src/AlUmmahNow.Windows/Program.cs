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
        // What a person can send when something goes wrong: %LOCALAPPDATA%\AlUmmahNow\logs (with crash.log)
        if (!DemoHooks.Demo)
        {
            Log.AddSink(new FileLogSink(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AlUmmahNow", "logs", "viewer.log")));
            Log.For("app").Info($"Al Ummah Now {UpdateText.VersionOf(typeof(App).Assembly)} for Windows, environment {environment.Name}, core {CoreRuntime.VersionOrNone()}");
        }
        var store = new SettingsStore(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AlUmmahNow", "settings.json"));
        var settings = store.Load();
        if (DemoHooks.Language is { Length: > 0 } lang) settings.Language = lang;
        if (Enum.TryParse<ThemePreference>(DemoHooks.Theme, true, out var theme)) settings.Theme = theme;
        var automation = DemoHooks.Automation;
        if (DemoHooks.Demo && automation == "diagnostics")
            settings.TelemetryEnabled = DemoHooks.DiagnosticsOn;
        var exitAfter = DemoHooks.ExitAfter;

        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("AlUmmahNowWindows/0.1");
        // AUN_DEMO=1: fixture catalog for the store screenshots (no network, never in a normal launch).
        ICatalogClient catalog = DemoHooks.Catalog(settings.Language) ?? new HttpCatalogClient(http, environment.VideosApi);
        // CI's watch scenario plays a local fixture (AUN_FIXTURE_MEDIA), never a remote stream.
        catalog = DemoHooks.WithFixtureMedia(catalog, settings.Language);
        var localizer = new Localizer(settings.Language);
        var navigator = new Navigator();
        var secureStore = new DpapiSecureStore(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AlUmmahNow", "secure"));
        IAuthSession authSession = DemoHooks.Auth()
            ?? new PkceAuthSession(http, environment.AuthIssuer, environment.ViewerClientId, secureStore, new ShellBrowserLauncher(), localizer["auth.browser.done"]);
        var auth = new AuthViewModel(authSession);
        auth.Restore();
        // AUN_DEMO_LIVE=1: fixture streams for review frames and the live scenarios (no network, never in a normal launch).
        ILiveClient live = DemoHooks.Live(settings.Language) ?? new HttpLiveClient(http, environment.VideosApi, HttpLiveClient.TokenOf(authSession));
        var coreVersion = CoreRuntime.VersionOrNone();
        var ui = DispatcherQueue.GetForCurrentThread();
        var player = new WindowsMediaPlayer(ui);
        var session = new SmtcSession(player.Player, ui);
#if UPDATE_TEST
        // The test's live stream is a short file
        player.Player.IsLoopingEnabled = true;
#endif
        // The check for a new version: none in a demo, or in a build that is no release.
        var version = UpdateText.VersionOf(typeof(App).Assembly);
        Shell? shown = null;
        bool IsBusy() => shown?.LiveWatch?.DefersUpdate == true;
        var updateScene = UpdateScene.FromEnvironment(localizer, UpdateInstall.Msix, IsBusy);
        var updateStore = new UpdateStore(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AlUmmahNow", "updates.json"));
        var updates = updateScene?.Service ?? WindowsInstall.Service("viewer", environment.VideosApi, version, "AlUmmahNowWindows/" + version,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AlUmmahNow"), updateStore, DemoHooks.Demo, IsBusy, WindowsEnd.Close);
        // Demo mode and CI scenarios never report.
        if (!DemoHooks.Demo)
            _telemetry = CoreTelemetryService.Start(environment.VideosApi, "AlUmmahNowWindows/" + version, version, localizer.Language,
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AlUmmahNow", "telemetry.json"), settings.TelemetryEnabled);
        var viewerDemo = DemoHooks.ViewerLibrary(settings.Language);
        var viewerCore = viewerDemo == null ? new CoreViewerDuplicatesHost(environment.VideosApi, "AlUmmahNowWindows/" + version, authSession, () => localizer.Language) : null;
        IViewerLibraryApi libraryApi = (IViewerLibraryApi?)viewerDemo ?? viewerCore!.LibraryApi;
        IDuplicatesApi duplicatesApi = (IDuplicatesApi?)viewerDemo ?? viewerCore!.DuplicatesApi;
        var search = new ViewerSearchViewModel(DemoHooks.ViewerSearch() ?? new HttpViewerSearchClient(catalog, environment.VideosApi, http, authSession), settings, store, navigator, localizer, environment.Site, new ShellBrowserLauncher());
        var shell = shown = new Shell(catalog, localizer, navigator, player, session, settings, store, auth, live, environment.ShortLinkHost, updates, WindowsEnd.Close, _telemetry, libraryApi, duplicatesApi, search,
            DemoHooks.ViewerEvents(localizer.IsRtl) ?? new HttpEventsClient(http, environment.VideosApi));
        var closing = new CancellationTokenSource();

        var window = _window = new Window();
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
        WindowsEnd.Attach(_window, updates, new Action[] { closing.Cancel, player.Stop, () => leaving = shell.LeaveLive() },
            stop => Task.WhenAny(leaving, Task.Delay(TimeSpan.FromSeconds(2), stop)), allowRestart: updateScene == null);
        _window.VisibilityChanged += (_, e) => shell.SetHidden(!e.Visible);
        _window.Activate();

#if DEMO_HOOKS
        var furthest = 0d;
        var sawCaption = false;
        if (exitAfter > 0)
        {
            var capture = AutomationEnd.FromEnvironment();
            var waitsForLive = updateScene?.Name == "waiting";
            bool WaitingDuringPlayback() => furthest > 2 && IsBusy() && updates.View.Stage == UpdateStage.Waiting;
            var sample = _sampleTimer = ui.CreateTimer();
            sample.Interval = TimeSpan.FromMilliseconds(200);
            sample.Tick += (_, _) =>
            {
                if (shell.Watch is { } w)
                {
                    furthest = Math.Max(furthest, w.Position);
                    sawCaption |= w.Caption.Length > 0;
                    if (waitsForLive && WaitingDuringPlayback()) capture.Ready();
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
                var pass = isWatch ? furthest > 2 && (sawCaption || DemoHooks.ExpectNoCaption)
                    : automation is "library" or "library-duplicates" ? shell.Library.Collections.Count > 0 && (automation != "library-duplicates" || shell.Library.ActiveCleanup?.Groups.Count > 0)
                    : DemoHooks.LivePassed(automation, shell.LiveList, shell.LiveWatch, auth, furthest) is { } asAsked ? asAsked
                    : shell.Home.Rails.Count > 0;
                var updateWrong = updateScene?.Wrong(shell.Updates);
                if (updateWrong == null && updateScene != null && !shell.Updates.IsPainted) updateWrong = "not the system's colors";
                var updateLine = updateScene == null ? "" : $" update={updateScene.Name}:{updateWrong ?? "ok"}";
                var (accents, wrong) = ViewerTheme.Check(shell.Root, shell.IsDark, shell.Updates);
                if (accents == 0 && (isWatch || automation.StartsWith("behind:", StringComparison.Ordinal))) wrong = "nothing found";
                var title = titleBar.PreferredTheme;
                var (looked, strays) = SystemBrushes.Strays(shell.Root);
                pass = pass && (!waitsForLive || WaitingDuringPlayback()) && updateWrong == null && shell.IsBuiltOnce && shell.LiveTitlesAreWhole && wrong.Length == 0 && title == TitleTheme() && strays.Length == 0
                    && (!DemoHooks.ExpectHighContrast || (SystemBrushes.IsHighContrast && looked > 0));
                File.WriteAllText(DemoHooks.Result ?? "aun-result.txt",
                    $"AUTOMATION {automation} core={coreVersion} rails={shell.Home.Rails.Count} furthest={furthest:F1} caption={sawCaption} failed={shell.Watch?.PlaybackFailed} once={shell.IsBuiltOnce}{updateLine} accents={accents} notGold='{wrong}' titleBar={title} highContrast={SystemBrushes.IsHighContrast} looked={looked} strays='{strays}' titlesWhole={shell.LiveTitlesAreWhole} RESULT {(pass ? "PASS" : "FAIL")}");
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

        if (DemoHooks.Demo && automation == "search")
            navigator.Push(new Route.Search(new ViewerSearchQuery(localizer.IsRtl ? "تلاوة" : "Recitation")));
        else if (DemoHooks.Demo && automation == "explore") navigator.Push(new Route.Explore());
        else if (DemoHooks.Demo && automation == "channel") navigator.Push(new Route.Channel("demo-channel"));
        else if (DemoHooks.Demo && automation == "events")
        {
            await started;
            navigator.Push(new Route.Events());
        }
        else if (DemoHooks.Demo && automation == "subscriptions")
        {
            await auth.SignInAsync();
            navigator.Push(new Route.Subscriptions());
        }
        else if (DemoHooks.Demo && automation == "diagnostics") navigator.Push(new Route.Settings());
        else if (DemoHooks.Demo && (automation == "library" || automation == "library-duplicates"))
        {
            await auth.SignInAsync();
            navigator.Push(new Route.Library(automation == "library-duplicates" ? "me" : null));
        }
        else if (automation.StartsWith("watch:", StringComparison.Ordinal)) navigator.Push(new Route.Watch(automation.Substring(6)));
        if (DemoHooks.LiveRoute(automation) is { } route)
        {
            navigator.Push(route);
            CrashLog.Observe(DemoHooks.LiveActAsync(automation, () => shell.LiveWatch, auth), "run viewer live scenario");
        }

        await started;
    }
}
