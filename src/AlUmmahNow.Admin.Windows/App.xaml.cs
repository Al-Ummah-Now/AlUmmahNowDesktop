using AlUmmahNow.Updates.Views;
using System.Reflection;
using AlUmmahNow.Admin.Auth;
using AlUmmahNow.Admin.Brands;
#if DEMO_HOOKS
using AlUmmahNow.Admin.Demo;
#endif
using AlUmmahNow.Admin.Media;
using AlUmmahNow.Admin.Push;
using AlUmmahNow.Admin.Review;
using AlUmmahNow.Admin.Security;
using AlUmmahNow.App.Demo;
using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Services;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Native;
using AlUmmahNow.CoreBridge.Passkeys;
using AlUmmahNow.Platform.Windows;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using Microsoft.Windows.AppNotifications;
using Windows.ApplicationModel.Activation;
using Path = System.IO.Path;

namespace AlUmmahNow.Admin.WindowsApp;

public sealed partial class App : Application
{
    private readonly AppInstance _instance;
#if DEMO_HOOKS
    private DispatcherQueueTimer? _sceneTimer;
    private DispatcherQueueTimer? _endTimer;
#endif
    private AdminWindow? _window;
    private IAdminAuth? _auth;
    private WindowsPush? _push;
    private Uri? _adminSite;
#if DEMO_HOOKS
    private string _sceneResult = "";
#endif

    public App(AppInstance instance)
    {
        _instance = instance;
        UnhandledException += (_, e) =>
        {
            AlUmmahNow.Updates.Views.CrashLog.Capture(e.Exception);
            AlUmmahNow.Updates.Views.CrashLog.Write("admin", e.Exception.ToString());
            Log.For("app").Error("unhandled exception", e.Exception);
            if (DemoHooks.Demo && ResultPath != null) File.AppendAllText(ResultPath + ".crash.txt", LogScrubber.Scrub(e.Exception.ToString()) + "\n");
        };
        InitializeComponent();
    }

    private static string? ResultPath => DemoHooks.Result;

    protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        var demo = DemoHooks.Demo;
        var brands = Program.OpenBrands();
        var brand = brands.Current;
        var environment = AppEnvironment.Of(brand, AppEnvironment.Resolve(Environment.GetEnvironmentVariable("AUN_ENV"), AppEnvironment.BuildDefault).Name == "prod");
        _adminSite = demo ? null : environment.AdminSite;
        // CI keeps each scenario's log next to its result (artifact); demo data is canned text only.
        var dataRoot = demo
            ? Path.Combine(ResultPath is { } r ? Path.GetDirectoryName(Path.GetFullPath(r))! : Path.GetTempPath(), "admin-data-" + Path.GetFileNameWithoutExtension(ResultPath ?? Guid.NewGuid().ToString("N")))
            : brands.Folder;
        Log.AddSink(new FileLogSink(Path.Combine(dataRoot, "logs", "admin.log")));
        var log = Log.For("app");
        var version = typeof(App).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
        log.Info($"{AdminApp.Name} {version} for Windows, brand {brand.Id}, environment {environment.Name}, core {CoreRuntime.VersionOrNone()}");

        var settingsPath = Path.Combine(dataRoot, "settings.json");
        var settings = AdminSettings.Load(settingsPath);
        if (DemoHooks.Language is { Length: > 0 } lang) settings.Language = lang == "ar" ? "ar" : "en";
        if (DemoHooks.Theme is { Length: > 0 } theme) settings.Theme = theme == "dark" ? "dark" : "light";
        settings.Save(settingsPath);
        var localizer = new Localizer(brand: brand)
        {
            PrimaryLanguage = () => global::Windows.System.UserProfile.GlobalizationPreferences.Languages.FirstOrDefault()
        };
        localizer.Language = localizer.ResolveLanguage(settings.Language);
#if DEMO_HOOKS
        // A review frame uses only Settings controls. The real Admin window always excludes screen capture.
        if (demo && DemoHooks.Scene == "crash-settings")
        {
            ShowCrashSettingsFrame(localizer, settings, settingsPath);
            return;
        }
#endif
        var userAgent = AdminApp.Token + "Windows/" + version;

        IReviewService service;
        IPushRegistry registry;
#if DEMO_HOOKS
        if (demo)
        {
            var stream = DemoHooks.Stream is { Length: > 0 } s ? new Uri(s) : null;
            var demoService = new DemoReviewService(senior: DemoHooks.Role != "junior", stream: stream);
            service = demoService;
            registry = demoService;
            var demoAuth = new DemoAdminAuth();
            _auth = demoAuth;
            if (DemoHooks.Scene == "notstaff") service = new NotStaffService(demoService);
        }
        else
#endif
        {
            // Native passkeys: the Windows security sheet over this window, modal to it.
            var passkeys = new PasskeyFlows(new NativePasskeyClient(new HttpClient { Timeout = TimeSpan.FromSeconds(30) }, environment.AuthIssuer, userAgent), new WindowsWebAuthn(() => _window?.Hwnd ?? IntPtr.Zero));
            var auth = new CoreAdminAuth(new BrandTenant(brand, environment.Hosts), environment.AdminClientId, new DpapiSecureStore(Path.Combine(dataRoot, "secure")), new ShellBrowserLauncher(), passkeys);
            _auth = auth;
            var api = new AdminApiReviewService(environment.AdminApi, environment.VideosApi, auth.AccessTokenAsync, userAgent,
                language: () => localizer.Language, fallbackAccount: () => auth.UserId == null ? null : new StaffProfile(auth.UserId, auth.DisplayName, Array.Empty<string>()));
            service = api;
            registry = api;
            ProtocolRegistration.EnsureRegistered();
        }

        var identity = typeof(App).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "AdminPackageIdentity")?.Value;
        var pushConfig = new PushConfig(identity, WindowsPush.IsPackaged());
        // Unregister while the token still works; if the server can't be told, retire
        // this install id so the stale registration never reaches the next account.
        async Task EndPushAsync()
        {
            if (_push != null && !await _push.StopAsync())
            {
                settings.InstallId = "win-" + Guid.NewGuid().ToString("N");
                settings.Save(settingsPath);
            }
        }

        var context = new AdminContext
        {
            L = localizer,
            Settings = settings,
            SaveSettings = () => settings.Save(settingsPath),
            Auth = _auth,
            Service = service,
            Lock = new LockPolicy(),
            Reveal = new RevealPolicy(),
            InstallId = settings.InstallId,
            Demo = demo,
            Banner = demo ? localizer["admin.demo"] : environment.Name != "prod" ? localizer.Format("admin.environment", environment.Name.ToUpperInvariant()) : null,
            AfterSignIn = async () =>
            {
                if (_push != null) await _push.StartAsync(version);
                if (_window != null) _window.ShowPushState(_push?.Message);
            },
            BeforeSignOut = EndPushAsync,
            Brands = brands,
            // An alert of a brand that is not open could be taken for one of the brand that is: none comes while it is closed
            OpenBrand = async id =>
            {
                if (id == brand.Id) return;
                await EndPushAsync();
                if (brands.Choose(id)) AppInstance.Restart("");
            },
        };
        context.PushMessage = pushConfig.CanRegister ? null : localizer["admin.push.off"];
        _window = new AdminWindow(context);
        _push = new WindowsPush(pushConfig, registry, () => settings.InstallId, localizer, a => _window.Window.DispatcherQueue.TryEnqueue(() => OpenAlert(a)));
        _push.ListenForToasts();
        SessionWatch.Start(_window);

        _instance.Activated += (_, e) => _window.Window.DispatcherQueue.TryEnqueue(() => HandleActivation(e));
        HandleActivation(_instance.GetActivatedEventArgs());

        _window.Window.Activate();
        CrashLog.Observe(_window.StartAsync(), "StartAsync");
#if DEMO_HOOKS
        StartAutomation(demo, settings);
#endif
    }

    /// <summary>A second launch redirected here: the sign-in callback, or a toast.</summary>
    private void HandleActivation(AppActivationArguments e)
    {
        if (e.Kind == ExtendedActivationKind.Protocol && e.Data is IProtocolActivatedEventArgs p)
        {
            _auth?.HandleRedirect(p.Uri.AbsoluteUri);
            _window?.Window.Activate();
        }
        else if (e.Kind == ExtendedActivationKind.Launch && e.Data is ILaunchActivatedEventArgs l)
        {
            OpenAlert(PushActivation.Parse(l.Arguments));
        }
        else if (e.Kind == ExtendedActivationKind.AppNotification && e.Data is AppNotificationActivatedEventArgs n)
        {
            // The tap that started the app
            OpenAlert(PushActivation.Parse(n.Argument));
        }
    }

    /// <summary>What an alert is about: its review here, or a page of the admin site this app does not have.</summary>
    private void OpenAlert(PushActivation? alert)
    {
        if (alert == null || _window == null) return;
        if (alert.Action == PushAction.Page)
        {
            if (_adminSite != null) new ShellBrowserLauncher().Open(alert.PageOn(_adminSite));
            return;
        }

        _window.BringForward();
        if (alert.Action != PushAction.Queue) CrashLog.Observe(_window.ActivateReviewAsync(alert.ReviewId), "ActivateReviewAsync");
    }

#if DEMO_HOOKS
    // ---------------- CI scenarios (AUN_DEMO=1 only) ----------------

    private void ShowCrashSettingsFrame(Localizer localizer, AdminSettings settings, string settingsPath)
    {
        var button = AdminWindow.CrashSettingsButton(localizer, settings, () => settings.Save(settingsPath));
        button.Loaded += (_, _) => button.Flyout.ShowAt(button);
        var frame = new Microsoft.UI.Xaml.Controls.Border
        {
            Padding = new Thickness(24),
            Child = button,
            FlowDirection = localizer.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
            RequestedTheme = settings.Theme == "dark" ? ElementTheme.Dark : ElementTheme.Light,
        };
        var window = new Window { Title = localizer["admin.name"], Content = frame };
        window.Activate();
        _endTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _endTimer.Interval = TimeSpan.FromSeconds(DemoHooks.ExitAfter);
        _endTimer.IsRepeating = false;
        _endTimer.Tick += (_, _) =>
        {
            if (ResultPath is { } result) File.WriteAllText(result, "Crash settings frame RESULT PASS");
            window.Close();
        };
        _endTimer.Start();
    }

    private void StartAutomation(bool demo, AdminSettings settings)
    {
        var scene = DemoHooks.Scene;
        var exitAfter = DemoHooks.ExitAfter;
        var ui = DispatcherQueue.GetForCurrentThread();
        if (!demo || _window == null) return;
        var window = _window;
        if (scene.Length > 0)
        {
            _sceneTimer = ui.CreateTimer();
            _sceneTimer.Interval = TimeSpan.FromSeconds(4);
            _sceneTimer.IsRepeating = false;
            _sceneTimer.Tick += (_, _) => CrashLog.Observe(RunSceneAsync(), "run Admin scene");
            _sceneTimer.Start();

            async Task RunSceneAsync()
            {
                try
                {
                    _sceneResult = await Scenes.RunAsync(window, scene);
                }
                catch (Exception ex)
                {
                    _sceneResult = "scene error " + ex.GetType().Name;
                }
            }
        }

        if (exitAfter > 0 && ResultPath is { } result)
        {
            _endTimer = ui.CreateTimer();
            _endTimer.Interval = TimeSpan.FromSeconds(exitAfter);
            _endTimer.IsRepeating = false;
            _endTimer.Tick += (_, _) =>
            {
                var affinity = Protection.Affinity(window.Hwnd);
                var pass = Scenes.Passed(window, scene, _sceneResult) && affinity != 0;
                File.WriteAllText(result, $"AUTOMATION scene={scene} lang={settings.Language} theme={settings.Theme} state={window.State} rows={window.Queue.Items.Count} open={window.Session.Detail?.Item.Id} affinity={affinity} toast=\"{window.LastToast}\" detail={_sceneResult} RESULT {(pass ? "PASS" : "FAIL")}");
                Exit();
            };
            _endTimer.Start();
        }
    }

    /// <summary>The "staff only" screen: the profile check refuses this account.</summary>
    private sealed class NotStaffService : IReviewService
    {
        private readonly IReviewService _inner;

        public NotStaffService(IReviewService inner) => _inner = inner;

        public Task<StaffProfile> ProfileAsync(CancellationToken ct = default) => throw new NotStaffException();
        public Task<ReviewPage> QueueAsync(ReviewTab tab, string? query, string? cursor, CancellationToken ct = default) => throw new NotStaffException();
        public Task<ReviewDetail> DetailAsync(string id, CancellationToken ct = default) => throw new NotStaffException();
        public Task ClaimAsync(string id, CancellationToken ct = default) => throw new NotStaffException();
        public Task RevealAsync(string id, string target, string installId, CancellationToken ct = default) => throw new NotStaffException();
        public Task<ReviewItem> DecideAsync(string id, ReviewDecision decision, string? reasonCode, string? note, int? version, CancellationToken ct = default) => throw new NotStaffException();
        public Task<byte[]> MediaAsync(string id, string key, CancellationToken ct = default) => throw new NotStaffException();
        public Task RecordCaptureAsync(CaptureEvent captureEvent, string? reviewId, string installId, CancellationToken ct = default) => _inner.RecordCaptureAsync(captureEvent, reviewId, installId, ct);
    }
#endif
}
