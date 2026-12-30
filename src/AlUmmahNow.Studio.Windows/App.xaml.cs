using AlUmmahNow.App.ViewModels;
using Path = System.IO.Path;
using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Demo;
using AlUmmahNow.App.Services;
using AlUmmahNow.App.Updates;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Duplicates;
using AlUmmahNow.Contrast;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Native;
using AlUmmahNow.CoreBridge.Native.Duplicates;
using AlUmmahNow.CoreBridge.Native.PlaylistSuggest;
using AlUmmahNow.CoreBridge.PlaylistSuggest;
using AlUmmahNow.CoreBridge.Native.Studio;
using AlUmmahNow.CoreBridge.Passkeys;
using AlUmmahNow.Platform.Windows;
using AlUmmahNow.CoreBridge.Studio;
#if DEMO_HOOKS
using AlUmmahNow.Studio.Demo;
#endif
using AlUmmahNow.Studio.Collaborations;
using AlUmmahNow.Studio.Encode;
using AlUmmahNow.Studio.Shell;
using AlUmmahNow.Studio.Upload;
using AlUmmahNow.Studio.Videos;
using AlUmmahNow.Studio.Analytics;
using AlUmmahNow.Studio.Dashboard;
using AlUmmahNow.Studio.Duplicates;
using AlUmmahNow.Updates.Views;
using AlUmmahNow.Studio.Captions;
using AlUmmahNow.Studio.Comments;
using AlUmmahNow.Studio.Customization;
using AlUmmahNow.Studio.Customization.Design;
using AlUmmahNow.Studio.Social;
using AlUmmahNow.Studio.Site;
using AlUmmahNow.Studio.Institution;
using AlUmmahNow.Studio.Playlists;
using AlUmmahNow.Studio.Settings;
using AlUmmahNow.Studio.Live;
using AlUmmahNow.Studio.Posts;
using AlUmmahNow.Studio.Engines;
using AlUmmahNow.Studio.Timeline;
using AlUmmahNow.Studio.YoutubeImport;
using AlUmmahNow.Studio.Widgets;
using AlUmmahNow.Studio.WindowsApp.Widgets;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AlUmmahNow.Studio.WindowsApp;

public sealed partial class App : Application
{
    // Held in fields: a DispatcherQueueTimer referenced only locally can be garbage collected.
    private DispatcherQueueTimer? _refresh;
    private UploadsViewModel? _uploads;
#if DEMO_HOOKS
    private DispatcherQueueTimer? _sceneTimer;
    private DispatcherQueueTimer? _pageEndTimer;
    private DispatcherQueueTimer? _endTimer;
#endif
    private DispatcherQueueTimer? _updateTimer;
    private StudioWindow? _window;

    public App()
    {
        UnhandledException += (_, e) =>
        {
            Log.For("app").Error("unhandled exception", e.Exception);
            ReportCrash("unhandled", e.Exception.ToString());
            CrashLog.Capture(e.Exception);
        };
        InitializeComponent();
        // Light or Dark (no "System"): the saved choice, Dark by default; CI and screenshots force one with
        // AUN_THEME=dark|light. Only settable here, before any window.
        var theme = DemoHooks.Theme;
        if (theme is not ("dark" or "light"))
        {
            var saved = new SettingsStore(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppBrand.WindowsStudioFolder, "settings.json")).Load();
            theme = saved.Theme == ThemePreference.Light ? "light" : "dark";
        }

        RequestedTheme = theme == "dark" ? ApplicationTheme.Dark : ApplicationTheme.Light;

    }

    /// <summary>Opt-in usage diagnostics.</summary>
    private static ITelemetryService _telemetry = NullTelemetryService.Instance;

    private static string ResultPath => DemoHooks.Result ?? "aun-studio-result.txt";

    private static void ReportCrash(string what, string detail)
    {
        CrashLog.Write("studio " + what, detail);
        try
        {
            // CI's scenarios read it next to their result
            File.AppendAllText(ResultPath + ".crash.txt", (what == "theme" ? "theme: " : "") + LogScrubber.Scrub(detail) + "\n");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // An installed app's own folder (Program Files) is not writable: crash.log has it
        }
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
#if DEMO_HOOKS
        if (DemoHooks.Demo && Environment.GetEnvironmentVariable("AUN_TEST_CRASH") == "1")
            throw new InvalidOperationException("Crash reporter launch test");
#endif
        // Application.Resources only exists from here on (not in App()).
        try
        {
            LanternGlass.Apply(this);
        }
        catch (Exception ex)
        {
            // Never a dead Studio over styling: report it, keep the stock look.
            ReportCrash("theme", ex.ToString());
        }

        EmptyBoxDirection.Start();

        var automation = DemoHooks.Automation;
        var tabName = DemoHooks.Tab;
        var scene = DemoHooks.Scene;
        var exitAfter = DemoHooks.ExitAfter;
        var ui = DispatcherQueue.GetForCurrentThread();
        // CI and screenshots only: canned accounts and data, nothing sent to a server.
        var demo = DemoHooks.Demo;

        var environment = AppEnvironment.Resolve(Environment.GetEnvironmentVariable("AUN_ENV"), AppEnvironment.BuildDefault);
        var tenant = new BrandTenant(AppBrand.Current, environment.Hosts);
        // Each CI scenario starts clean.
        var dataRoot = demo || DemoHooks.SimulateUploads
            ? Path.Combine(Path.GetTempPath(), "aun-studio-" + Guid.NewGuid().ToString("N"))
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppBrand.WindowsStudioFolder);
        Log.AddSink(new FileLogSink(Path.Combine(dataRoot, "logs", "studio.log")));
        Log.AddSink(new DebugLogSink());
        var log = Log.For("app");
        var version = UpdateText.VersionOf(typeof(App).Assembly);
        log.Info($"{AppBrand.Name} Studio {version} for Windows, environment {environment.Name}, core {CoreRuntime.VersionOrNone()}");

        var settingsStore = new SettingsStore(Path.Combine(dataRoot, "settings.json"));
        var settings = settingsStore.Load();
        if (demo && scene == "diagnostics") settings.TelemetryEnabled = DemoHooks.DiagnosticsOn;
        // A forced theme is the one Settings shows as chosen.
        if (DemoHooks.Theme is "dark" or "light") settings.Theme = RequestedTheme == ApplicationTheme.Light ? ThemePreference.Light : ThemePreference.Dark;
        // The saved language (Settings), following the device by default; CI and screenshots force one with AUN_LANG.
        var localizer = new Localizer { PrimaryLanguage = () => global::Windows.System.UserProfile.GlobalizationPreferences.Languages.FirstOrDefault() };
        // The language scene is about the saved choice: there AUN_LANG is only the device's language.
        var savedLanguage = DemoHooks.Automation == "language";
        if ((DemoHooks.Demo || savedLanguage) && DemoHooks.Language is { Length: > 0 } demoLanguage) localizer.PrimaryLanguage = () => demoLanguage;
        localizer.Language = !savedLanguage && DemoHooks.Language is { Length: > 0 } lang ? lang : localizer.ResolveLanguage(settings.Language);
        var userAgent = AppBrand.Token + "StudioWindows/" + version;
        // Demo mode and CI scenarios never report.
        if (!demo) _telemetry = CoreTelemetryService.Start(tenant, userAgent, version, localizer.Language, Path.Combine(dataRoot, "telemetry.json"), settings.TelemetryEnabled);

        // The passkey sheet is modal to the Studio window; its handle is filled in once it exists.
        var hwnd = IntPtr.Zero;
        IStudioAccounts accounts;
        IApiTransport transport;
        Func<string, IUploadService> uploadServiceFor;
        ICaptionsApi captionsApi;
        IInstitutionApi institutionApi;
        IInsightsApi insightsApi;
        IStudioAnalyticsApi analyticsApi;
        IStudioLiveApi liveApi;
        IStudioDashboardApi dashboardApi;
        IYoutubeImportApi youtubeApi;
        IImportUploadApi youtubeUploads;
        IOnDeviceTranscriber transcriber;
        IRenditionsApi renditionsApi;
        IStudioCommentsApi commentsApi;
        IStudioPlaylistsApi playlistsApi;
        IStudioChannelsApi channelsApi;
        IStudioPostsApi postsApi;
        IStudioSourcesApi sourcesApi;
        VideoEditServices editServices;
        IStudioProfileApi profileApi;
        IStudioLayoutApi layoutApi;
        IStudioDesignApi designApi;
        IStudioSocialApi socialApi;
        IStudioSiteApi siteApi;
        IStudioChannelSettingsApi channelSettingsApi;
        IStudioProjectsApi projectsApi;
        IDuplicatesApi duplicatesApi;
        IPlaylistSuggestApi playlistSuggestApi;
        // Media work always runs on Core and Media Foundation: probing, the HLS ladder and packaging (D11), whisper
        // models (D10) and the edit list (19.5). Demo mode only swaps the server for canned data.
        var probe = new CoreMediaProbe();
        var modelsDir = DemoHooks.ModelsDir is { Length: > 0 } md ? md : Path.Combine(dataRoot, "models");
        // AUN_REAL_MEDIA=1 runs a demo pre-encode on the real encoder and packaging (CI); otherwise demo media is simulated.
        var realMedia = !demo || DemoHooks.RealMedia;
        Func<string, INotificationsClient> notificationClientFor;
        #if DEMO_HOOKS
        DemoStudioServices? demoLiveServices = null;
        DemoStudioPlaylists? demoPlaylists = null;
        DemoStudioDesign? demoDesign = null;
        DemoYoutubeImport? demoYoutube = null;
        DemoDuplicatesApi? demoDuplicates = null;
        if (demo)
        {
            notificationClientFor = _ => new DemoNotifications(localizer.Language, scene, DemoHooks.FeaturesOff);
            var canned = new DemoTransport(DemoTransport.FeaturesOff(DemoHooks.FeaturesOff), DemoHooks.Thumbs, localizer.Language, withDeleted: scene.StartsWith("deleted", StringComparison.Ordinal), withAvatars: scene == "avatar", owner: DemoHooks.DemoChannel == "owner", noChannels: scene == "nochannel", moreChannels: DemoHooks.WidgetChannels);
            transport = canned;
            accounts = new DemoAccounts(localizer.Language, canned.Avatar);
            uploadServiceFor = account => new SimulatedUploadService(account, TimeSpan.FromMilliseconds(250));
            var demoServices = new DemoStudioServices(localizer.Language);
            demoLiveServices = demoServices;
            captionsApi = demoServices;
            institutionApi = demoServices;
            insightsApi = demoServices;
            analyticsApi = new DemoStudioAnalytics(DemoTransport.FeaturesOff(DemoHooks.FeaturesOff), localizer.Language, DemoClock.Today, DemoHooks.Thumbs);
            liveApi = demoServices;
            dashboardApi = new DemoStudioDashboard(localizer.Language, empty: scene == "dashboard-welcome", now: DemoClock.Now, thumbnailFolder: DemoHooks.Thumbs);
            renditionsApi = demoServices;
            commentsApi = new AlUmmahNow.Studio.Demo.DemoStudioComments(localizer.Language) { TooOften = scene == "comments-too-often" };
            demoPlaylists = new DemoStudioPlaylists(canned.ThumbnailFor);
            playlistsApi = demoPlaylists;
            channelsApi = new DemoStudioChannels();
            postsApi = new DemoStudioPosts(localizer.Language, () => AlUmmahNow.App.Demo.DemoClock.Now);
            sourcesApi = new DemoStudioSources();
            editServices = new VideoEditServices(new DemoVideoEdit(canned) { Captions = demoServices }, demoServices, demoServices,
                new DemoStudioCollaborations(canned.ThumbnailFor, scene));
            profileApi = new DemoStudioProfile(localizer.Language, DemoHooks.Thumbs);
            layoutApi = new DemoStudioLayout(localizer.Language, DemoHooks.Thumbs);
            designApi = demoDesign = new DemoStudioDesign(localizer.Language);
            demoYoutube = new DemoYoutubeImport(localizer.Language, scene, DemoHooks.Thumbs, DemoClock.Now);
            youtubeApi = demoYoutube;
            youtubeUploads = demoYoutube;
            socialApi = new AlUmmahNow.Studio.Demo.DemoStudioSocial(localizer.Language, thumbnail: canned.ThumbnailFor);
            siteApi = new AlUmmahNow.Studio.Demo.DemoStudioSite(localizer.Language);
            channelSettingsApi = new DemoStudioChannelSettings(localizer.Language);
            projectsApi = new DemoStudioProjects(localizer.Language);
            demoDuplicates = new DemoDuplicatesApi(canned.ThumbnailFor, scene);
            duplicatesApi = demoDuplicates;
            playlistSuggestApi = new DemoPlaylistSuggestApi(canned.ThumbnailFor, localizer.Language, scene);
            // Screenshots show an installed model without downloading one; AUN_MODELS_DIR uses real models.
            transcriber = DemoHooks.ModelsDir is { Length: > 0 } ? new CoreOnDeviceTranscriber(modelsDir) : new DemoTranscriber();
        }
        else
#endif
        {
            var passkeys = new PasskeyFlows(new NativePasskeyClient(new HttpClient { Timeout = TimeSpan.FromSeconds(30) }, environment.AuthIssuer, userAgent), new WindowsWebAuthn(() => hwnd));
            var core = new CoreStudioAccounts(tenant, environment.StudioClientId, new DpapiSecureStore(Path.Combine(dataRoot, "secure")), new ShellBrowserLauncher(), localizer["auth.browser.done"], passkeys: passkeys);
            accounts = core;
            var coreTransport = new CoreApiTransport(core, environment.VideosApi, userAgent, () => localizer.Language);
            transport = coreTransport;
            uploadServiceFor = account => new CoreUploadService(core, tenant, userAgent, Path.Combine(dataRoot, "uploads"), account);
            var session = new AccountsAuthSession(core);
            var notificationsHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
            notificationsHttp.DefaultRequestHeaders.UserAgent.ParseAdd(userAgent);
            notificationClientFor = NotificationsSession.ClientFactory(notificationsHttp, environment.VideosApi, session);
            var http = new StudioHttpClient(environment.VideosApi, session.GetAccessTokenAsync, userAgent, localizer.Language);
            var services = new StudioServicesClient(http);
            commentsApi = new StudioCommentsClient(http);
            playlistsApi = new StudioPlaylistsClient(http);
            channelsApi = new StudioChannelsClient(http);
            postsApi = new StudioPostsClient(http);
            sourcesApi = new StudioSourcesClient(http);
            profileApi = new StudioProfileClient(http);
            layoutApi = new StudioLayoutClient(http);
            // A channel's installed theme is read from its own host, without the account's token
            designApi = new StudioDesignClient(http, new HttpClient { Timeout = TimeSpan.FromSeconds(20) });
            socialApi = new StudioSocialClient(http);
            siteApi = new StudioSiteClient(http);
            channelSettingsApi = new StudioChannelSettingsClient(http);
            projectsApi = new StudioProjectsClient(http);
            duplicatesApi = new CoreDuplicatesApi(coreTransport);
            playlistSuggestApi = new CorePlaylistSuggestApi(coreTransport);
            captionsApi = services;
            institutionApi = services;
            insightsApi = services;
            analyticsApi = new StudioAnalyticsClient(http);
            liveApi = services;
            dashboardApi = new StudioDashboardClient(http);
            renditionsApi = services;
            editServices = new VideoEditServices(services, services, services, services);
            youtubeApi = new YoutubeImportClient(http);
            youtubeUploads = new ImportUploadClient(http);
            transcriber = new CoreOnDeviceTranscriber(modelsDir);
        }

        PreEncodeCoordinator preEncoder;
        #if DEMO_HOOKS
        if (!realMedia)
        {
            var demoMedia = new DemoRenditionPackaging();
            preEncoder = new PreEncodeCoordinator(() => new LocalRenditionJob(demoMedia, demoMedia, demoMedia, renditionsApi), Path.Combine(dataRoot, "demo-renditions"));
        }
        else
        #endif
        {
            var packaging = new CoreRenditionPackaging();
            var rungEncoder = new MediaFoundationRungEncoder();
            preEncoder = new PreEncodeCoordinator(() => new LocalRenditionJob(probe, rungEncoder, packaging, renditionsApi) { EncoderName = $"{AppBrand.Name} Studio {version} (Windows)" }, Path.Combine(dataRoot, "renditions"));
        }

        var api = new StudioApiClient(transport);
        var profileClient = new ProfileClient(transport);
        var shell = new StudioShellViewModel(accounts, api, new FeaturesClient(transport),
            profiles: profileClient, language: localizer.Language,
            knownNames: settings.AccountNames, saveNames: names =>
            {
                settings.AccountNames = names.ToDictionary(kv => kv.Key, kv => kv.Value);
                settingsStore.Save(settings);
            });
        _uploads = new UploadsViewModel(shell, api, uploadServiceFor, Path.Combine(dataRoot, demo ? "demo" : "studio"),
            demo ? () => AlUmmahNow.App.Demo.DemoClock.Now : null)
        {
            PreEncoder = preEncoder,
            // The form's thumbnails, templates and AI category (web videoUpload parity)
            Thumbnails = editServices.Edit,
            Frames = new MediaFrameGrabber(),
            TemplatesApi = channelSettingsApi,
            FormApi = editServices.Edit as IUploadFormApi,
            TagsApi = editServices.Edit as ITagsApi,
            // Whether a file was uploaded before: the resume endpoint, as the web asks it
            UploadCheck = youtubeUploads,
            DubUpload = youtubeUploads as IDubUploadApi,
            DubAudioEncoder = new MediaFoundationEncodeBackend(),
            // The Tools importer's transcription step and Settings → Upload speed
            Transcriber = transcriber,
            CaptionsApi = captionsApi,
            CollaborationsApi = editServices.Collaborations,
            Speeds = UploadSpeeds.From(settings.UploadSpeeds),
        };
        var uploadsVm = _uploads;
        // Review frames, scene "active": a demo queue with one finished and one running job.
#if DEMO_HOOKS
        var encode = demo && scene == "active"
            ? new EncodeQueue(new AlUmmahNow.Studio.Demo.DemoEncodeBackend("Media Foundation H.264"), AlUmmahNow.Studio.Demo.DemoEncodeBackend.Clock())
            // The headless CI runner tests the real encode with Media Foundation's
            // software encoder. The queue's hardware fallback has its own tests.
            : new EncodeQueue(new MediaFoundationEncodeBackend(tryHardware: !automation.StartsWith("encode:", StringComparison.Ordinal)));
#else
        var encode = new EncodeQueue(new MediaFoundationEncodeBackend());
#endif
        // Pause new uploads holds the Encode page's queue too
        uploadsVm.Encodes = encode;

        var banner = demo ? localizer["studio.shell.demo"] : environment.Name != "prod" ? localizer.Format("studio.shell.environment", environment.Name.ToUpperInvariant()) : null;
        // Store screenshots (.github/workflows/store-screenshots.yml) show the demo data without the notice.
        if (demo && DemoHooks.StoreShot) banner = null;
        _window = new StudioWindow(localizer, shell, banner);
        var window = _window;
        hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window.Window);

        var watchDir = DemoHooks.WatchDir;
        uploadsVm.Watch(string.IsNullOrEmpty(watchDir) ? settings.WatchFolder : watchDir);

        async Task<string?> PickFolderAsync()
        {
            var picker = new global::Windows.Storage.Pickers.FolderPicker();
            picker.FileTypeFilter.Add("*");
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(window.Window));
            var folder = await picker.PickSingleFolderAsync();
            return folder?.Path;
        }

        async Task<IReadOnlyList<string>> PickFilesAsync()
        {
            var picker = new global::Windows.Storage.Pickers.FileOpenPicker();
            foreach (var ext in UploadPlanner.VideoExtensions) picker.FileTypeFilter.Add(ext);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(window.Window));
            var files = await picker.PickMultipleFilesAsync();
            return files.Select(f => f.Path).ToList();
        }

        async Task<string?> PickFileAsync(IEnumerable<string> extensions)
        {
            var picker = new global::Windows.Storage.Pickers.FileOpenPicker();
            foreach (var ext in extensions) picker.FileTypeFilter.Add(ext);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(window.Window));
            var file = await picker.PickSingleFileAsync();
            return file?.Path;
        }

        Task<string?> PickSaveAsync(string suggestedName) => PickSaveAsAsync(Path.GetFileNameWithoutExtension(suggestedName), "CSV", ".csv");

        Task<string?> PickSaveAsAsync(string suggestedName, string typeLabel, string extension) => SavePick.RunAsync(async () =>
        {
            var picker = new global::Windows.Storage.Pickers.FileSavePicker { SuggestedFileName = suggestedName };
            picker.FileTypeChoices.Add(typeLabel, new List<string> { extension });
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(window.Window));
            var file = await picker.PickSaveFileAsync();
            return file?.Path;
        });

        // A thumbnail of the uploader's own (the view-model checks its type, size and shape)
        Task<string?> PickImageAsync() => PickFileAsync(new[] { ".jpg", ".jpeg", ".png", ".webp" });

        var uploads = new UploadPage(localizer, uploadsVm, shell, () => window.Window.Content?.XamlRoot, PickFilesAsync, PickFolderAsync, PickImageAsync, () => PickFileAsync(UploadPlanner.VideoExtensions), path =>
        {
            settings.WatchFolder = path;
            settingsStore.Save(settings);
        });
        var videosVm = new VideosViewModel(shell, api,
            () => settings.RecentSearches ?? new List<string>(),
            recents =>
            {
                settings.RecentSearches = recents.ToList();
                settingsStore.Save(settings);
            },
            language: () => localizer.Language);
        var analyticsVm = new AnalyticsViewModel(shell, api, demo ? () => AlUmmahNow.App.Demo.DemoClock.Now : null, analyticsApi, demo ? TimeZoneInfo.Utc : null);
        var dashboardVm = new DashboardViewModel(
            shell,
            dashboardApi,
            demo ? () => AlUmmahNow.App.Demo.DemoClock.Now : null,
            showInviteWelcome: demo && scene == "dashboard-invite",
            onDismissInviteWelcome: () =>
            {
                settings.InviteWelcomeDismissed = true;
                settingsStore.Save(settings);
            });
        videosVm.ShortLinkHost = environment.ShortLinkHost;
        videosVm.EditServices = editServices;
        videosVm.ReuploadFolder = settings.ReuploadFolder;
        videosVm.SaveReuploadFolder = folder =>
        {
            settings.ReuploadFolder = folder;
            settingsStore.Save(settings);
        };
        var browser = new ShellBrowserLauncher();
        var webHost = environment.StudioPages;
        // Upload (creator tier) and Analytics (feature_off) are left out of the navigation when off.
        var pages = new StudioPages(shell, analyticsVm, tabName);
        var collaborationsVm = new CollaborationsViewModel(shell, editServices.Collaborations!);
        var collaborations = new CollaborationsView(localizer, collaborationsVm, () => window.Window.Content?.XamlRoot, webHost, url =>
        {
            if (!demo) browser.Open(new Uri(url));
        }, demo ? () => AlUmmahNow.App.Demo.DemoClock.Now : null)
        {
            OpenAnalytics = OpenSharedAnalytics,
            AnalyticsExist = () => pages.IsVisible(StudioPages.Analytics),
        };
        void OpenSharedAnalytics(AlUmmahNow.CoreBridge.Studio.Collaboration row)
        {
            Ui.Observe(analyticsVm.OpenSharedVideoAsync(row, CollaborationWords.Title(localizer, row)), "load shared analytics");
            window.ShowPage(StudioPages.Analytics);
        }
        analyticsVm.SharedVideoClosed += (_, _) => window.ShowPage(StudioPages.Videos);
        var videos = new VideosPage(localizer, videosVm, uploadsVm, () => window.Window.Content?.XamlRoot, collaborations) { OpenUpload = () => window.ShowPage(StudioPages.Uploads), PickFile = PickFileAsync, PickFolder = PickFolderAsync };
        var analytics = new AnalyticsPage(localizer, analyticsVm);
        // Demo frames never open the browser (Google's consent, the channel page): the page waits as it would.
        Action<Uri> openBrowser = demo ? _ => { } : browser.Open;
        var youtubeVm = new YoutubeImportViewModel(shell, youtubeApi, youtubeUploads, openBrowser, () => localizer.Language, demo ? () => AlUmmahNow.App.Demo.DemoClock.Now : null)
        {
            // Pause new uploads holds the import's files too
            Hold = uploadsVm.Pipeline,
        };
        if (demo) youtubeVm.ChunkSize = 400_000;
        var youtubeLinks = new YoutubeImportLinks(webHost, environment.ShortLinkHost, () => localizer.Language, () => shell.ActiveChannel, openBrowser);
        async Task<IReadOnlyList<string>> PickTakeoutAsync()
        {
            var picker = new global::Windows.Storage.Pickers.FileOpenPicker();
            foreach (var ext in Takeout.PickExtensions) picker.FileTypeFilter.Add(ext);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(window.Window));
            var files = await picker.PickMultipleFilesAsync();
            return files.Select(f => f.Path).ToList();
        }
        uploadsVm.OpenTerms = () => youtubeLinks.Open(youtubeLinks.Terms());
        var youtubePage = new YoutubeImportPage(localizer, youtubeVm, () => window.Window.Content?.XamlRoot, PickTakeoutAsync, PickSaveAsync, youtubeLinks, () => window.ShowPage(StudioPages.Videos));
        void OpenWebStudio(string subPath)
        {
            if (shell.ActiveChannel is not { } ch) return;
            var host = webHost;
            var url = host + "/" + localizer.Language + "/studio/" + Uri.EscapeDataString(ch.Id) + "/" + subPath.TrimStart('/');
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri)) browser.Open(uri);
        }
        var dashboard = new DashboardPage(
            localizer,
            dashboardVm,
            window.ShowPage,
            status =>
            {
                videosVm.OpenStatus(status);
                window.ShowPage(StudioPages.Videos);
            },
            tab =>
            {
                OpenWebStudio(string.IsNullOrEmpty(tab) ? "comments" : "comments?tab=" + Uri.EscapeDataString(tab));
            },
            kind =>
            {
                switch (kind)
                {
                    case DashboardQuickLinkKind.Upload:
                        window.ShowPage(StudioPages.Uploads);
                        break;
                    case DashboardQuickLinkKind.GoLive:
                        window.ShowPage(StudioPages.Live);
                        break;
                    case DashboardQuickLinkKind.NewPost:
                        OpenWebStudio("content/posts/new");
                        break;
                    case DashboardQuickLinkKind.Customise:
                        window.ShowPage(StudioPages.Brand);
                        break;
                }
            });
        var encodeExtensions = UploadPlanner.VideoExtensions.Concat(new[] { ".mp3", ".m4a", ".wav", ".aac", ".flac", ".ogg" });
        var encodePage = new EncodePage(localizer, encode, () => PickFileAsync(encodeExtensions));
        var titlePainter = new GdiTitlePainter();
        var editorVm = new EditorViewModel(new CoreEdlEditing(), probe, new MediaCompositionRenderer(), painter: titlePainter);
        var serverProjectVm = new ServerProjectViewModel(shell, api, projectsApi, editorVm, language: () => localizer.Language)
        {
            OpenDraftVideo = id =>
            {
                if (shell.ActiveChannel is not { } ch) return;
                window.ShowPage(StudioPages.Videos);
                Ui.Observe(videos.EditAsync(api, ch.Id, id), "EditAsync");
            },
        };
        videos.OpenTimeline = video =>
        {
            window.ShowPage(StudioPages.Timeline);
            Ui.Observe(serverProjectVm.OpenVideoAsync(video), "OpenVideoAsync");
        };
        var timeline = new TimelinePage(localizer, editorVm, uploadsVm, PickFilesAsync, () => PickFileAsync(new[] { EditorTime.ProjectExtension, ".json" }), PickSaveAsAsync, titlePainter, serverProjectVm, () => window.Window.Content?.XamlRoot);
        var captionsVm = new CaptionsViewModel(shell, api, captionsApi, transcriber);
        var captions = new CaptionsPage(localizer, captionsVm, () => window.Window.Content?.XamlRoot, () => PickFileAsync(UploadPlanner.VideoExtensions), PickSaveAsAsync);
        var insightsVm = new InsightsViewModel(shell, api, insightsApi, demo ? () => AlUmmahNow.App.Demo.DemoClock.Now : null);
        var reports = new InsightsPage(localizer, insightsVm, PickSaveAsync);
        var commentsVm = new CommentsViewModel(shell, commentsApi);
        var comments = new CommentsPage(localizer, commentsVm, () => window.Window.Content?.XamlRoot, environment.ShortLinkHost,
            url => new ShellBrowserLauncher().Open(new Uri(url)), demo ? () => AlUmmahNow.App.Demo.DemoClock.Now : null);
        videosVm.PlaylistJobs = playlistsApi;
        var playlistsVm = new PlaylistsViewModel(shell, playlistsApi, api, duplicatesApi: duplicatesApi, suggestApi: playlistSuggestApi);
        if (demo) playlistsVm.Now = () => DemoClock.Now;
        var playlists = new PlaylistsPage(localizer, playlistsVm, () => window.Window.Content?.XamlRoot, environment.ShortLinkHost, url => new ShellBrowserLauncher().Open(new Uri(url)));
        var duplicatesVm = new DuplicatesViewModel(shell, duplicatesApi);
        var duplicatesPage = new DuplicatesPage(localizer, duplicatesVm, () => window.Window.Content?.XamlRoot);
        // A video's "Possible duplicate" opens Duplicates at that group's comparison
        videos.OpenDuplicates = groupId =>
        {
            window.ShowPage(StudioPages.Duplicates);
            if (groupId != null) Ui.Observe(duplicatesVm.OpenGroupAsync(groupId), "OpenGroupAsync");
        };
        var socialVm = new SocialViewModel(shell, socialApi)
        {
            // A network's sign-in page, a profile or a posted item; the demo never opens anything
            OpenUrl = url =>
            {
                if (!demo && Uri.TryCreate(url, UriKind.Absolute, out var uri)) browser.Open(uri);
            },
        };
        var social = new SocialPage(localizer, socialVm, () => window.Window.Content?.XamlRoot, lang =>
        {
            // Never a production page from a demo or QA build
            var host = (demo ? AppEnvironment.Qa : environment).StudioPages;
            if (!demo) browser.Open(new Uri(host + "/" + lang + "/help/social"));
        }, demo ? () => AlUmmahNow.App.Demo.DemoClock.Now : null);
        var siteVm = new SiteViewModel(shell, siteApi, environment.Name)
        {
            // The preview and the live site open in the browser (no web views); a demo opens nothing.
            OpenUrl = url =>
            {
                if (!demo) browser.Open(new Uri(url));
            },
        };
#if DEMO_HOOKS
        if (demo) siteVm.LoadImage = (url, _) => Task.FromResult(AlUmmahNow.Studio.Demo.DemoStudioSite.ImageBytes(url));
#endif
        var site = new StudioSitePage(localizer, siteVm, () => window.Window.Content?.XamlRoot,
            () => PickFileAsync(SiteRules.ImageExtensions), () => window.ShowPage(StudioPages.Brand));
        pages.Watch(siteVm);
        var institutionVm = new InstitutionViewModel(shell, institutionApi);
        var brand = new BrandPage(localizer, institutionVm, () => window.Window.Content?.XamlRoot,
            () => PickFileAsync(new[] { ".png", ".jpg", ".jpeg", ".webp", ".mp4", ".mov", ".mp3", ".m4a", ".wav" }),
            asset => PickSaveAsAsync(Path.GetFileNameWithoutExtension(asset.FileName), localizer["studio.assets.kind." + asset.Kind.ToString().ToLowerInvariant()],
                asset.Extension.Length > 0 ? asset.Extension : ".bin"));
        var liveVm = new StudioLiveViewModel(shell, liveApi, demo ? () => AlUmmahNow.App.Demo.DemoClock.Now : null) { TagsApi = editServices.Edit as ITagsApi, CollaborationsApi = editServices.Collaborations };
        liveVm.Files = new PremiereUploads(shell, uploadsVm, liveApi, api, Path.Combine(dataRoot, demo ? "demo" : "studio"), demo ? () => AlUmmahNow.App.Demo.DemoClock.Now : null);
        liveVm.FindVideos = async (channelId, text) =>
            (await api.ListVideosAsync(new StudioVideoQuery { ChannelId = channelId, Text = text, Visibility = StudioVisibilityFilter.Private, Limit = 30 })).Items;
        liveVm.OpenWatchPage = stream =>
        {
            // Never a production page from a demo or QA build
            var host = (demo ? AppEnvironment.Qa : environment).StudioPages;
            if (!demo) browser.Open(LivePlan.WatchUri(host, localizer.Language, stream.Id));
        };
        liveVm.OpenVideo = id =>
        {
            if (shell.ActiveChannel is not { } ch) return;
            window.ShowPage(StudioPages.Videos);
            Ui.Observe(videos.EditAsync(api, ch.Id, id), "EditAsync");
        };
        // "Edit video" in an upload's row: the editor here, or the website's when only it can show the video
        uploadsVm.OpenEditor = async id =>
        {
            if (await NotificationNavigation.EditVideoAsync(id, shell, pages, api, liveVm.OpenVideo!)) return;
            openBrowser(new Uri(webHost + "/" + localizer.Language + "/studio/video/" + Uri.EscapeDataString(id) + "/edit"));
        };
        var notifications = new NotificationsSession(shell, () => shell.ActiveAccount is { NeedsReauth: false } account ? account.UserId : null, notificationClientFor, localizer);
        var videosProfiles = new VideosProfileSession(
            shell,
            () => shell.ActiveAccount is { NeedsReauth: false, UserId.Length: > 0 } account ? new VideosProfileAccount(account.UserId, account.Email, account.DisplayName) : null,
            profileClient,
            localizer,
            onCreated: shell.SetAccountProfileName,
            onAuthRequired: shell.ReportAuthRequired);
        var videosProfileView = new VideosProfileView(
            videosProfiles,
            localizer,
            () => window.Window.Content as FrameworkElement,
            () =>
            {
                if (shell.ActiveAccount is { } active) Ui.Observe(shell.SignOutAsync(active.UserId), "SignOutFromProfileCreate");
            },
            d => LanternGlass.Dialog(d, destructive: false));
        window.AttachNotifications(notifications, item => Ui.Observe(NotificationNavigation.OpenAsync(
            item, webHost, localizer.Language, shell, pages, api, liveApi, new NotificationScreens
            {
                ShowPage = window.ShowPage,
                EditVideo = liveVm.OpenVideo!,
                ShowHeldComments = () => commentsVm.Tab = StudioCommentTab.Held,
                OpenStream = async stream =>
                {
                    await liveVm.LoadAsync();
                    await liveVm.SelectStreamAsync(liveVm.Streams.FirstOrDefault(s => s.Id == stream.Id) ?? stream);
                },
                FindCollaboration = collaborationsVm.FindAsync,
                OpenCollaboration = videos.OpenCollaborationAsync,
                OpenBrowser = openBrowser,
            }), "notification navigation"));
        window.Window.Closed += (_, _) =>
        {
            WindowsEnd.Trail("window closed");
            videosProfileView.Dispose();
            videosProfiles.Dispose();
            notifications.Dispose();
            WindowsEnd.Trail("notifications stopped");
        };
        var liveSource = demo ? null : new WindowsLiveSource();
        liveVm.RememberedInputs = () => new(settings.LiveCamera, settings.LiveMicrophone);
        liveVm.RememberInputs = chosen =>
        {
            (settings.LiveCamera, settings.LiveMicrophone) = (chosen.Camera, chosen.Microphone);
            settingsStore.Save(settings);
        };
        if (liveSource != null) liveVm.AttachDevice(liveSource, Path.Combine(dataRoot, "live.checkpoint"));
        pages.BeforeLeavingLive = liveVm.LeaveDeviceAsync;
        WindowsEnd.BeforeClose = liveVm.LeaveDeviceAsync;
        var livePage = new LivePage(localizer, liveVm, () => window.Window.Content?.XamlRoot, PickFolderAsync,
            suggested => PickSaveAsAsync(Path.GetFileNameWithoutExtension(suggested), localizer["studio.live.obs.fileType"], ".json"), liveSource)
        {
            PickVideo = () => PickFileAsync(UploadPlanner.VideoExtensions),
            PickImage = PickImageAsync,
        };
        var postsVm = new PostsViewModel(shell, postsApi, demo ? () => AlUmmahNow.App.Demo.DemoClock.Now : null, () => localizer.Language, sourcesApi);
        // New post: images (several) or a GIF, chosen with the system picker
        async Task<IReadOnlyList<string>> PickPostImagesAsync(bool several, bool gif)
        {
            var picker = new global::Windows.Storage.Pickers.FileOpenPicker();
            foreach (var ext in gif ? new[] { ".gif" } : PostComposerViewModel.ImageExtensions) picker.FileTypeFilter.Add(ext);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(window.Window));
            if (several) return (await picker.PickMultipleFilesAsync()).Select(f => f.Path).ToList();
            return await picker.PickSingleFileAsync() is { } file ? new[] { file.Path } : Array.Empty<string>();
        }
        var posts = new PostsPage(localizer, postsVm, environment.ShortLinkHost, url => new ShellBrowserLauncher().Open(new Uri(url)), PickPostImagesAsync);
        EditorBrand.Attach(institutionVm, editorVm);
        var channelActions = new ChannelActionsViewModel(shell, channelsApi);
        window.UseChannelActions(channelActions);
        brand.UseChannelActions(channelActions, () => window.Window.Content?.XamlRoot, environment.ShortLinkHost, url => new ShellBrowserLauncher().Open(new Uri(url)));
        // The web's order (StudioPages.All): Dashboard, Upload, Videos, Live, Analytics, Reports, Comments, Playlists, Customization, Social, Site, desktop tools, General, Permissions, Brand, Settings.
        var uploadDefaultsVm = new UploadDefaultsViewModel(shell, channelSettingsApi) { TagsApi = editServices.Edit as ITagsApi };
        var generalVm = new GeneralViewModel(shell, channelSettingsApi, uploadDefaultsVm);
        var teamVm = new TeamViewModel(shell, channelSettingsApi);
        var general = new StudioGeneralPage(localizer, generalVm, () => window.Window.Content?.XamlRoot, () => window.ShowPage(StudioPages.Permissions), collaborations);
        var permissions = new StudioPermissionsPage(localizer, teamVm, () => window.Window.Content?.XamlRoot, demo ? () => AlUmmahNow.App.Demo.DemoClock.Now : null);
        var profileVm = new ProfileViewModel(shell, profileApi, environment.ShortLinkHost, () => localizer.Language);
        var layoutVm = new LayoutViewModel(shell, layoutApi, environment.ShortLinkHost, () => localizer.Language);
        var layoutView = new LayoutView(localizer, layoutVm, () => window.Window.Content?.XamlRoot, url => new ShellBrowserLauncher().Open(new Uri(url)));
        // Review frames keep the published note (Undo publish) until they are taken
        var designVm = new DesignViewModel(shell, designApi, layoutApi, institutionApi, localizer, environment.Site,
            demo ? (Func<TimeSpan, CancellationToken, Task>)((t, ct) => t == DesignViewModel.PublishedNoteTime ? Task.Delay(Timeout.Infinite, ct) : Task.Delay(t, ct)) : null);
        var designView = new DesignView(localizer, designVm, () => window.Window.Content?.XamlRoot, url => new ShellBrowserLauncher().Open(new Uri(url)));
        var customization = new CustomizationPage(localizer, profileVm, layoutView, designView, () => window.Window.Content?.XamlRoot,
            url => new ShellBrowserLauncher().Open(new Uri(url)), () => PickFileAsync(new[] { ".jpg", ".jpeg", ".png", ".webp" }));
        // The desktop widgets: they outlive the window while there are any (docs/STUDIO_WIDGETS.md)
        void OnUi(Action act) => ui.TryEnqueue(() =>
        {
            try
            {
                act();
            }
            catch (Exception ex)
            {
                CrashLog.Observe(Task.FromException(ex), "widgets");
            }
        });
#if DEMO_HOOKS
        // CI: the demo's stream is on air for the widgets
        if (demo && DemoHooks.WidgetState == "onair") demoLiveServices?.SimulateEncoderOnAir(since: DemoClock.Now.AddMinutes(-42));
#endif
        var widgetFeed = new WidgetFeed(analyticsApi, dashboardApi, liveApi, demo ? () => DemoClock.Now : null, demo ? TimeZoneInfo.Utc : null);
        var widgetCenter = new WidgetCenter(shell, analyticsVm, widgetFeed, settings, settingsStore, WidgetStart.BoardPath, localizer.Language, OnUi)
        {
#if DEMO_HOOKS
            Stage = DemoWidgets.Of(DemoHooks.WidgetState),
#endif
            Room = WidgetService.Room,
        };
        var isDark = RequestedTheme == ApplicationTheme.Dark;
        var widgetsPage = new WidgetsPage(localizer, widgetCenter, isDark, demo, demo ? () => DemoClock.Now : () => DateTimeOffset.Now, demo ? TimeZoneInfo.Utc : null, () => window.ShowPage(StudioPages.Settings));
        window.AddPage(StudioPages.Dashboard, localizer["studio.tab.dashboard"], Symbol.Home, dashboard.Root);
        window.AddPage(StudioPages.Uploads, localizer["studio.tab.upload"], Symbol.Upload, uploads.Root);
        window.AddPage(StudioPages.Videos, localizer["studio.tab.videos"], Symbol.List, videos.Root);
        window.AddPage(StudioPages.Live, localizer["studio.tab.live"], Symbol.Camera, livePage.Root);
        window.AddPage(StudioPages.YoutubeImport, localizer["studio.tab.youtube"], Symbol.Download, youtubePage.Root);
        window.AddPage(StudioPages.Posts, localizer["studio.tab.posts"], Symbol.Message, posts.Root);
        window.AddPage(StudioPages.Duplicates, localizer["studio.tab.duplicates"], Symbol.Copy, duplicatesPage.Root);
        window.AddPage(StudioPages.Analytics, localizer["studio.tab.analytics"], Symbol.Calculator, analytics.Root);
        window.AddPage(StudioPages.Reports, localizer["studio.tab.reports"], Symbol.ViewAll, reports.Root);
        window.AddPage(StudioPages.Comments, localizer["studio.tab.comments"], Symbol.Comment, comments.Root);
        window.AddPage(StudioPages.Playlists, localizer["studio.tab.playlists"], Symbol.List, playlists.Root);
        window.AddPage(StudioPages.Customization, localizer["studio.tab.customization"], Symbol.Contact, customization.Root);
        window.AddPage(StudioPages.Social, localizer["studio.tab.social"], Symbol.Share, social.Root);
        window.AddPage(StudioPages.Site, localizer["studio.tab.site"], Symbol.World, site.Root);
        window.AddPage(StudioPages.Captions, localizer["studio.tab.captions"], Symbol.ClosedCaption, captions.Root);
        window.AddPage(StudioPages.Encode, localizer["studio.tab.encode"], Symbol.Video, encodePage.Root);
        window.AddPage(StudioPages.Timeline, localizer["studio.tab.timeline"], Symbol.Edit, timeline.Root);
        window.AddPage(StudioPages.Widgets, localizer["studio.tab.widgets"], Symbol.AllApps, Ui.Centred(widgetsPage.Root, 1560));
        pages.HasWidgets = true;
        window.AddPage(StudioPages.General, localizer["studio.tab.general"], Symbol.Manage, general.Root);
        window.AddPage(StudioPages.Permissions, localizer["studio.tab.permissions"], Symbol.Contact, permissions.Root);
        window.AddPage(StudioPages.Brand, localizer["studio.tab.brand"], Symbol.People, brand.Root);
        // The check for a new version: none in a demo, or in a build that is no release.
        bool IsBusy() => uploadsVm.IsWorking || encode.IsBusy || liveVm.DeviceProtected;
        var updateScene = UpdateScene.FromEnvironment(localizer, UpdateInstall.Installer, IsBusy);
        var updateStore = new UpdateStore(Path.Combine(dataRoot, "updates.json"));
        var updates = updateScene?.Service ?? WindowsInstall.Service("studio", tenant, version, userAgent, dataRoot, updateStore, demo, IsBusy, WindowsEnd.Close);
        var updateViews = new UpdateViews(updates, new UpdateText(localizer, UpdateApp.Studio, updates), UpdateText.Icon(UpdateApp.Studio), WindowsEnd.Close);
        window.UseUpdates(updateViews);
        void Restart()
        {
            updates.AskRestart();
            WindowsEnd.Close();
        }

        // The window is built in one language: it starts again in the other, which on the sign-in screen interrupts nothing.
        window.LanguageSwitched += (_, _) =>
        {
            settings.Language = localizer.OtherLanguage;
            settingsStore.Save(settings);
            Restart();
        };
        var settingsPage = new SettingsPage(localizer, settings, settingsStore, shell, uploadsVm, PickFolderAsync, window.SignOut, window.AddPasskeyAsync, updates.InstalledVersion, updateViews, Restart, _telemetry, widgetCenter, () => window.ShowPage(StudioPages.Widgets));
        settingsPage.ShowWidgets(pages.IsVisible(StudioPages.Widgets));
        pages.Changed += (_, _) => settingsPage.ShowWidgets(pages.IsVisible(StudioPages.Widgets));
        window.AddPage(StudioPages.Settings, localizer["studio.tab.settings"], Symbol.Setting, settingsPage.Root);
        window.UsePages(pages);
        window.SearchRequested += (_, q) => videos.SearchFor(q);

#if DEMO_HOOKS
        bool? titleInExport = null;
        bool? playlistsScene = null;
        bool? postsScene = null;
        async Task RunPostsSceneAsync(string act) => postsScene = await posts.RunSceneAsync(act);
        bool? profileScene = null;

        // Studio screens (E19): the scene's data actually rendered, not only the shell.
        bool SceneOk() => tabName switch
        {
            StudioPages.Dashboard => dashboardVm.HasLoaded && !dashboardVm.IsLoading
                && (scene != "notifications-open" || window.NotificationsInboxLoaded)
                && (scene != "notifications-badge" || window.NotificationsVisible),
            StudioPages.Live => (scene.StartsWith("highcontrast-", StringComparison.Ordinal) ? scene["highcontrast-".Length..] : scene) switch
            {
                "live-team" => !liveVm.CanManage && liveVm.Streams.Count > 0,
                CollaborationScenes.Recording => CollaborationScenes.RecordingOk(liveVm) && livePage.CollaboratorsShown,
                var device when StudioLiveViewModel.IsDeviceScene(device) => liveVm.SceneFrame != null && livePage.DeviceFits,
                var plan when LivePlanScenes.Is(plan) => LivePlanScenes.Ok(liveVm, plan),
                var way when StudioLiveViewModel.IsWayScene(way) => liveVm.WaySceneOk(way),
                "live-onair" => liveVm.Phase == StudioGoLivePhase.Live && liveVm.IsSignalArriving && liveVm.StreamState?.BitrateKbps > 0
                    && (!shell.Features.IsOn(UserFeatures.LiveChat) || (liveVm.Chat.IsVisible && liveVm.Chat.Messages.Count >= 3 && liveVm.Chat.PinnedMessage != null && liveVm.Chat.HeldMessages.Count >= 1)),
                _ => liveVm.Ingest != null && !liveVm.IsKeyRevealed && liveVm.Phase == StudioGoLivePhase.Ready
                    && (!shell.Features.IsOn(UserFeatures.LiveChat) || (liveVm.Chat.IsVisible && liveVm.Chat.Messages.Count >= 3 && liveVm.Chat.PinnedMessage != null && liveVm.Chat.HeldMessages.Count >= 1)),
            },
            StudioPages.Posts => scene.Length == 0 ? postsVm.Items.Count > 0 : postsScene == true,
            StudioPages.Duplicates => DuplicatesScenes.Ok(duplicatesVm, scene.Length == 0 ? "duplicates" : scene),
            StudioPages.Captions => CaptionScenes.Ok(captionsVm, scene) && (scene != "captions-menu" || captions.MenuShown) && (scene != "captions-delete" || captions.DeleteAsked),
            StudioPages.Analytics => scene == CollaborationScenes.Analytics ? CollaborationScenes.AnalyticsOk(analyticsVm) : scene == "analytics-video" ? analyticsVm.IsViewingVideo && analyticsVm.VideoAnalytics != null && analyticsVm.VideoRetention != null : !analyticsVm.IsLoading,
            StudioPages.Reports => scene == "reports-video" ? insightsVm.Retention != null : insightsVm.Summary != null,
            StudioPages.Comments => commentsVm.Items.Count > 0 && (scene switch
            {
                "comments-held" => commentsVm.Tab == StudioCommentTab.Held,
                "comments-changed" => commentsVm.NoticeKey == "studio.comments.textChanged",
                "comments-removed" => commentsVm.Tab == StudioCommentTab.Removed,
                "comments-reply" => commentsVm.ReplyingTo != null && commentsVm.ReplyText.Length > 0,
                "comments-too-often" => commentsVm.ReplyProblem == SendPause.TextKey && commentsVm.ReplyText.Length > 0,
                "comments-bulk" => commentsVm.Selected.Count == 2,
                "comments-filtered" => commentsVm.Target != null,
                "comments-blocks" => commentsVm.Blocks?.Count > 0,
                "comments-menu-own" or "comments-menu-other" => comments.MenuShown,
                _ => commentsVm.Tab == StudioCommentTab.Inbox,
            }),
            StudioPages.Site => AlUmmahNow.Studio.Demo.SiteScenes.Ok(siteVm, scene),
            StudioPages.Playlists => scene.Length == 0 ? playlistsVm.Items.Count > 0 : playlistsScene == true,
            StudioPages.Videos when CollaborationScenes.IsField(scene) || CollaborationScenes.IsTab(scene) => videos.CollaborationSceneOk(scene),
            StudioPages.General => (scene != CollaborationScenes.General || collaborationsVm.ShowsSettings) && SettingsScenes.GeneralOk(generalVm, scene.Length == 0 ? null : scene),
            StudioPages.Permissions => SettingsScenes.PermissionsOk(teamVm, scene.Length == 0 ? null : scene),
            StudioPages.Brand => scene switch
            {
                "brand-team" => institutionVm.State != null && !institutionVm.CanEdit,
                "channel-create" => brand.CreateShown,
                "channel-leave" => shell.ActiveChannel?.Role != ChannelRole.Owner,
                "nochannel" => shell.State == ShellState.NoChannel,
                "brand-save-failed" => institutionVm.DownloadMessage is { Message.IsError: true },
                _ => institutionVm.State is { CanEdit: true },
            },
            StudioPages.Customization => scene.Length == 0 ? profileVm.Load == ProfileLoad.Ready && profileVm.Draft != null : profileScene == true,
            StudioPages.YoutubeImport => YoutubeImportScenes.Ok(youtubeVm, scene.Length == 0 ? "youtube" : scene) && (scene != "youtube-cancel" || youtubePage.CancelAsked),
            StudioPages.Social => AlUmmahNow.Studio.Demo.SocialScenes.Ok(socialVm, scene),
            StudioPages.Timeline => scene switch
            {
                "editor" => editorVm.Clips.Count >= 3,
                "editor-save-failed" => editorVm.Clips.Count >= 3 && editorVm.FileMessage is { IsError: true },
                // Titles: both titles placed, in the brand kit's look with its logo, and (export) drawn into the video.
                "editor-titles" => editorVm.Clips.Count >= 3 && editorVm.Titles.Count == EditorScenes.Titles.Count && editorVm.BrandLogo != null
                    && editorVm.TitlesOnScreen.Count == 1 && (automation != "export" || titleInExport == true),
                var s when ServerProjectScenes.Is(s) => ServerProjectScenes.Ok(serverProjectVm, editorVm, s),
                _ => true,
            },
            StudioPages.Uploads when UploadPage.IsUploadScene(scene) => uploads.UploadSceneOk(scene),
            _ => scene != "preencode" || uploadsVm.Items.Any(i => preEncoder?.StatusOf(i.Id) != null),
        };
#endif
        var windowActive = true;
        // Closed to the tray: nothing on its pages is on screen
        var windowClosed = false;
        void SyncLiveActive()
        {
            youtubeVm.SetActive(pages.Current == StudioPages.YoutubeImport && !windowClosed);
            var onLive = pages.Current == StudioPages.Live && !windowClosed;
            liveVm.IsTabSelected = onLive;
            liveVm.IsPageActive = onLive && windowActive;
        }
        pages.Changed += (_, _) => SyncLiveActive();
        // Pending domains are checked again only while Site is on screen.
        void SyncSite() => siteVm.IsShown = pages.Current == StudioPages.Site && !windowClosed;
        pages.Changed += (_, _) => SyncSite();
        SyncSite();
        var widgetHost = new StudioWidgetHost(window, shell, analyticsVm, () => liveVm.DeviceProtected, updates, closed =>
        {
            windowClosed = closed;
            SyncLiveActive();
            SyncSite();
        });
        var widgets = new WidgetService(widgetCenter, localizer, isDark, widgetHost, OnUi, demo ? () => DemoClock.Now : null, demo ? TimeZoneInfo.Utc : null);
        // Started for the widgets alone (with Windows, or after an update that waited for the window to close): the window waits for the tray icon
        if (WidgetStart.TakeQuiet() && widgets.KeepsRunning) windowClosed = true;
        else window.Window.Activate();
        SyncLiveActive();
        var keepCurrent = new KeepCurrent(pages, dashboardVm, videosVm, uploadsVm,
            () => !windowClosed && window.Window.AppWindow.Presenter is not Microsoft.UI.Windowing.OverlappedPresenter { State: Microsoft.UI.Windowing.OverlappedPresenterState.Minimized });
        // Features are re-read when Studio comes back to the foreground (at most once a minute).
        window.Window.Activated += (sender, e) =>
        {
            windowActive = e.WindowActivationState != WindowActivationState.Deactivated;
            SyncLiveActive();
            if (!windowActive) return;
            Ui.Observe(shell.RefreshFeaturesAsync(), "refresh Studio features");
            uploadsVm.CameBack();
            keepCurrent.CameBack();
        };
        static Task ClearSecretBoundedAsync(StudioLiveViewModel vm, CancellationToken stop)
        {
            if (vm.TryClearCopiedSecret()) return Task.CompletedTask;
            return RetryClearSecretAsync(vm, stop);
        }

        static async Task RetryClearSecretAsync(StudioLiveViewModel vm, CancellationToken stop)
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(stop);
                cts.CancelAfter(TimeSpan.FromSeconds(1));
                await Task.Run(async () =>
                {
                    while (!vm.TryClearCopiedSecret() && !cts.Token.IsCancellationRequested)
                    {
                        await Task.Delay(25, cts.Token);
                    }
                }, cts.Token);
            }
            catch (Exception)
            {
            }
        }

        var closing = new CancellationTokenSource();
        Ui.Observe(updates.RunAsync(closing.Token), "run Studio update checks");
        WindowsEnd.Attach(window.Window, updates, new Action[] { widgets.End, closing.Cancel, () => _refresh?.Stop(), serverProjectVm.Dispose, liveVm.ClearCopiedSecret },
            // Uploads (and the details of finished ones), encodes, and bounded secret cleanup, at once and within the end's limit
            stop => Task.WhenAll(Stopped("uploads", uploadsVm.StopAsync(stop)), Stopped("encodes", encode.StopAsync(stop)), Stopped("stream key", ClearSecretBoundedAsync(liveVm, stop))),
            allowRestart: updateScene == null, handleClose: () => widgetHost.CloseToTray(widgets));

        // Each part of the work, in the end's trail (CI's review frames)
        static async Task Stopped(string what, Task stopping)
        {
            try
            {
                await stopping.ConfigureAwait(false);
                WindowsEnd.Trail(what + " stopped");
            }
            catch (Exception ex)
            {
                WindowsEnd.Trail(what + " failed: " + ex.GetType().Name);
                throw;
            }
        }

        _refresh = ui.CreateTimer();
        _refresh.Interval = TimeSpan.FromMilliseconds(300);
        _refresh.Tick += (_, _) =>
        {
            uploadsVm.Tick();
            encodePage.Tick();
            liveVm.Tick();
            keepCurrent.Tick();
        };
        _refresh.Start();

        Ui.Observe(shell.InitializeAsync(), "initialize Studio");
        widgetCenter.ShellStarted();
        // CI screenshots: stage a folder on the Upload page.
        if (DemoHooks.StageDir is { Length: > 0 } stageDir) uploadsVm.AddFolder(stageDir, recursive: false);

#if DEMO_HOOKS
        var launchedAt = Environment.TickCount64;
        EncodeJob? job = null;
        if (automation.StartsWith("encode:", StringComparison.Ordinal))
        {
            var source = automation.Substring(7);
            job = encode.Add(new EncodeRequest(source, source + ".out.mp4", EncodePreset.Lecture));
        }

        var captureUpdate = demo && updateScene != null && !string.IsNullOrEmpty(DemoHooks.EndFile);
        var captureShot = DemoHooks.StoreShot && !string.IsNullOrEmpty(DemoHooks.EndFile) && (updateScene == null || scene == "diagnostics");
        var captureHold = captureUpdate || captureShot;
        var placedPath = captureShot ? DemoHooks.EndFile + ".placed" : null;
        // A late exit fails the frame: the trail says where the end was
        if (captureShot) WindowsEnd.TrailPath = ResultPath + ".exit.txt";
        var updateActed = updateScene == null;
#endif
        if (updateScene != null)
        {
            _updateTimer = ui.CreateTimer();
#if DEMO_HOOKS
            _updateTimer.Interval = captureShot && scene == "diagnostics" ? TimeSpan.FromMilliseconds(1800) : TimeSpan.FromSeconds(6);
#else
            _updateTimer.Interval = TimeSpan.FromSeconds(6);
#endif
            _updateTimer.IsRepeating = false;
            _updateTimer.Tick += (_, _) =>
            {
                if (updateScene.IsInSettings) window.ShowPage(StudioPages.Settings);
                // The page's controls are there a moment later
                ui.TryEnqueue(DispatcherQueuePriority.Low, () => Ui.Observe(async () =>
                {
                    await updateScene.ActAsync(updateViews);
#if DEMO_HOOKS
                    updateActed = true;
#endif
                }, "run update scenario"));
            };
            _updateTimer.Start();
        }

#if DEMO_HOOKS
        // Again and again: the page grows as it loads and as its scene plays
        if (DemoHooks.PageEnd)
        {
            _pageEndTimer = ui.CreateTimer();
            _pageEndTimer.Interval = TimeSpan.FromMilliseconds(300);
            _pageEndTimer.Tick += (_, _) => window.ScrollPageToEnd();
            _pageEndTimer.Start();
        }

        // "highcontrast-delete": the scene "delete", in high contrast
        var act = scene.StartsWith("highcontrast-", StringComparison.Ordinal) ? scene["highcontrast-".Length..] : scene;
        var isPassiveScene = scene.Length == 0 || act is "nochannel" or "diagnostics" or "avatar" or "searchhover" or "cardhover" or "highcontrast" or "highcontrastswitch" or "dashboard-welcome" or "dashboard-invite";
        var sceneActed = isPassiveScene;
        // "pageswitch": away from Upload to every other page and back, twice, as the owner clicked (0.1.7 closed on Upload)
        var pageSwitchesWanted = 0;
        // The page that held the window longest while it opened. Widgets stood still for up to 7 s, and with it all of Studio
        const long mostHeldMs = 2000;
        var (slowestPage, heldMs) = ("", 0L);
        if (scene.Length > 0 && !(captureShot && isPassiveScene))
        {
            bool ReadyToRunScene() => (!demo || shell.State == ShellState.Ready) && act switch
            {
                "title-long" or "title-edit" or "title-edit-over" or "title-editor-over" or "tags-editor" or "tags-long" or "tags-typing" or "tags-edit" or "tags-bulk" or "edit" or "bulk" or "delete" or "search" or "private" or "deleted" or "deleted-open" => !videosVm.IsLoading && videosVm.Items.Count > 0 && videos.Root.IsLoaded,
                // The filter bar's frames: the counts are in (Needs attention, Has duplicates and the status menu show them)
                "filters-three" or "filters-menu" or "filters-status" or "attention" or "duplicates-filter" => !videosVm.IsLoading && videosVm.Items.Count > 0 && videosVm.Counts != null && videos.Root.IsLoaded,
                // The owner's channel (73 videos): the status pills and their counts are in
                "allvideos" or "processing" or "failed" or "drafts" or "reupload-find" or "reupload-review" or "reupload-review-find" => !videosVm.IsLoading && videosVm.Items.Count > 0 && videosVm.Counts != null && videos.Root.IsLoaded,
                "scheduled" when pages.Current == StudioPages.Videos => !videosVm.IsLoading && videosVm.Items.Count > 0 && videosVm.Counts != null && videos.Root.IsLoaded,
                _ when act.StartsWith("captions", StringComparison.Ordinal) => captionsVm.List != null && captionsVm.Minutes != null && captions.Root.IsLoaded,
                "analytics-video" => !analyticsVm.IsLoading && analyticsVm.TopContent.Count > 0,
                "reports-video" or "reports-save-failed" => insightsVm.Summary != null && insightsVm.VideoStats.Count > 0,
                _ when act.StartsWith("comments-", StringComparison.Ordinal) => !commentsVm.IsLoading && commentsVm.Items.Count > 0 && comments.Root.IsLoaded,
                _ when AlUmmahNow.Studio.Demo.SocialScenes.Is(act) => !socialVm.IsLoading && socialVm.Accounts.Count > 0 && social.Root.IsLoaded,
                // The site, its pages and (Domains) its own domains are read first
                _ when AlUmmahNow.Studio.Demo.SiteScenes.Is(act) => !siteVm.IsLoading && siteVm.HasSite && siteVm.PagesLoaded && (act != "site-domains" || siteVm.Domains != null) && site.Root.IsLoaded,
                "brand-team" or "emptychannel" or "live-team" => shell.Channels.Count >= 2,
                "brand-save-failed" => institutionVm.Library is { Assets.Count: > 0 } && brand.Root.IsLoaded,
                "channel-leave" => shell.Channels.Count >= 2 && brand.Root.IsLoaded && window.Window.Content?.XamlRoot != null,
                "channel-create" => institutionVm.State != null && brand.Root.IsLoaded && window.Window.Content?.XamlRoot != null,
                "live-onair" => liveVm.SelectedStream != null && liveVm.Ingest != null && !liveVm.IsLoading && !liveVm.IsLoadingIngest,
                _ when CollaborationScenes.IsField(act) || CollaborationScenes.IsTab(act) => !videosVm.IsLoading && videosVm.Items.Count > 0 && collaborationsVm.IsVisible && videos.Root.IsLoaded,
                _ when CollaborationScenes.IsUpload(act) => uploads.Root.IsLoaded,
                CollaborationScenes.Analytics => !analyticsVm.IsLoading && collaborationsVm.IsVisible,
                CollaborationScenes.General => !generalVm.IsLoading && uploadDefaultsVm.Loaded && general.Root.IsLoaded,
                _ when act == CollaborationScenes.Recording || StudioLiveViewModel.IsDeviceScene(act) || LivePlanScenes.Is(act) || StudioLiveViewModel.IsWayScene(act) => !liveVm.IsLoading && liveVm.Streams.Count > 0 && livePage.Root.IsLoaded,
                _ when UploadScenes.StagesItsOwn(act) => uploads.Root.IsLoaded,
                _ when UploadPage.IsUploadScene(act) => uploadsVm.Staged.Count > 0 && uploads.Root.IsLoaded,
                "editor-titles" => institutionVm.State != null,
                _ when ServerProjectScenes.Is(act) => !serverProjectVm.IsLoadingVideos && serverProjectVm.ChannelVideos.Count > 0,
                _ when YoutubeImportScenes.Is(act) => youtubeVm.Load == AlUmmahNow.Studio.YoutubeImport.ImportLoad.Ready && youtubePage.Root.IsLoaded,
                _ when SettingsScenes.Is(act) => !generalVm.IsLoading && !teamVm.IsLoading && (SettingsScenes.PageOf(act) != StudioPages.General || uploadDefaultsVm.Loaded)
                    && window.Window.Content is FrameworkElement { IsLoaded: true, ActualWidth: > 0 },
                "searchfocus" => window.CanFocusSearch,
                "notifications-open" => window.CanOpenNotifications,
                "notifications-badge" => window.NotificationsVisible,
                "pageswitch" => pages.IsVisible(StudioPages.Uploads) && window.PageOnScreen == StudioPages.Uploads,
                // Once the account's features are in (CI sends them late, as production does: the sidebar is rebuilt then)
                "sidebar" or "header" or "header-sweep" => shell.State == ShellState.Ready && pages.IsVisible(StudioPages.Uploads) && window.Window.Content is FrameworkElement { IsLoaded: true, ActualHeight: > 0 },
                _ when act.StartsWith("profile-", StringComparison.Ordinal) => profileVm.Load == ProfileLoad.Ready && customization.Root.IsLoaded,
                _ when act.StartsWith("layout-", StringComparison.Ordinal) => customization.Root.IsLoaded,
                _ when act == "design" || act.StartsWith("design-", StringComparison.Ordinal) => customization.Root.IsLoaded,
                _ => window.Window.Content is FrameworkElement { IsLoaded: true, ActualWidth: > 0 },
            };

            async Task ApplySceneAsync()
            {
                if (act == "accounts") window.OpenAccountMenu();
                else if (act == "channels") window.OpenChannelPicker();
                else if (act == "notifications-open") window.OpenNotifications();
                else if (act == "signout") window.AskSignOut();
                else if (act == "searchfocus") window.FocusSearch();
                else if (act == "widgets-settings") settingsPage.BringWidgetsIntoView();
                else if (act == "sidebar") await window.CheckSidebarAsync();
                else if (act is "header" or "header-sweep") await window.CheckHeaderAsync(sweep: act == "header-sweep");
                else if (act == "addpasskey") Ui.Observe(window.AddPasskeyAsync(), "AddPasskeyAsync");
                else if (act is "schedulepick" or "schedulesoon" or "schedulesoonpick" || (act == "scheduled" && pages.Current == StudioPages.Uploads)) uploads.RunScene(act);
                else if (act == "active")
                {
                    AlUmmahNow.Studio.Demo.DemoEncodeBackend.Seed(encode, Path.GetTempPath());
                    encodePage.Tick();
                }
                // The demo's second channel has no videos: the Videos empty state.
                else if (act == "emptychannel") shell.SelectChannel(shell.Channels.ElementAtOrDefault(1));
                else if (act is "editor" or "editor-titles" or "editor-save-failed") await RunEditorSceneAsync();
                else if (ServerProjectScenes.Is(act)) await ServerProjectScenes.RunAsync(serverProjectVm, act);
                else if (act.StartsWith("captions", StringComparison.Ordinal)) captions.RunScene(act);
                else if (act.StartsWith("comments-", StringComparison.Ordinal)) await comments.RunSceneAsync(act);
                else if (act.StartsWith("playlists", StringComparison.Ordinal))
                {
                    playlistsScene = await playlists.RunSceneAsync(act, demoPlaylists);
                    await Task.Delay(500);
                }
                else if (AlUmmahNow.Studio.Demo.SiteScenes.Is(act))
                {
                    await AlUmmahNow.Studio.Demo.SiteScenes.RunAsync(siteVm, act, localizer.Language);
                    await Task.Delay(400);
                    if (AlUmmahNow.Studio.Demo.SiteScenes.Section(act) is { } section) site.ScrollTo(section);
                }
                else if (SettingsScenes.Is(act))
                {
                    await SettingsScenes.RunAsync(generalVm, teamVm, act);
                    if (SettingsScenes.Section(act) is { } section) general.ScrollTo(section);
                }
                else if (act == "analytics-video" && analyticsVm.TopContent.FirstOrDefault() is { } topContent) await analyticsVm.OpenVideoAsync(topContent.VideoId, topContent.TitleFor(localizer.Language));
                else if (act.StartsWith("posts", StringComparison.Ordinal)) await RunPostsSceneAsync(act);
                else if (DuplicatesScenes.Is(act))
                {
                    await DuplicatesScenes.RunAsync(duplicatesVm, demoDuplicates, act);
                    await Task.Delay(500);
                }
                else if (AlUmmahNow.Studio.Demo.SocialScenes.Is(act))
                {
                    await AlUmmahNow.Studio.Demo.SocialScenes.RunAsync(socialVm, act, localizer.Language);
                    await Task.Delay(400);
                    social.ScrollTo(AlUmmahNow.Studio.Demo.SocialScenes.Section(act));
                }
                else if (act == "reports-save-failed") reports.RunSaveFailedScene();
                else if (act == "reports-video" && insightsVm.VideoStats.FirstOrDefault() is { } top) insightsVm.VideoId = top.VideoId;
                else if (act == "brand-team" && shell.Channels.FirstOrDefault(c => c.Role != ChannelRole.Owner) is { } managed) institutionVm.Switch(managed);
                // A place that has no path on this computer
                else if (act == "brand-save-failed") await institutionVm.DownloadAssetAsync(institutionVm.Library!.Assets[0], () => throw new IOException("not a place with a path"));
                else if (act == "channel-create") Ui.Observe(brand.CreateAsync(), "CreateAsync");
                else if (act == "channel-leave" && shell.Channels.FirstOrDefault(c => c.Role != ChannelRole.Owner) is { } helped)
                {
                    institutionVm.Switch(helped);
                    Ui.Observe(channelActions.LeaveAsync(), "LeaveAsync");
                }
                else if (StudioLiveViewModel.IsDeviceScene(act)) liveVm.ShowDeviceScene(act, localizer);
                else if (StudioLiveViewModel.IsWayScene(act)) await livePage.RunWaySceneAsync(act, id => demoLiveServices?.SimulateEncoderOnAir(id, oldObs: true));
                else if (act == CollaborationScenes.Recording) await livePage.RunRecordingSceneAsync();
                else if (act == CollaborationScenes.Analytics)
                {
                    if (await CollaborationScenes.SharedAsync(collaborationsVm) is { } shared) OpenSharedAnalytics(shared);
                }
                else if (act == CollaborationScenes.General) general.ScrollTo("collaborations");
                else if (LivePlanScenes.Is(act))
                {
                    await LivePlanScenes.RunAsync(liveVm, act, localizer.Language, liveVm.Now);
                    if (act == LivePlanScenes.Tags) livePage.ShowTags();
                }
                else if (act == "live-team" && shell.Channels.FirstOrDefault(c => c.Role != ChannelRole.Owner && c.Can("live.moderate")) is { } liveManaged) shell.SelectChannel(liveManaged);
                else if (act == "live-onair")
                {
                    demoLiveServices?.SimulateEncoderOnAir(oldObs: true);
                    await liveVm.RefreshHealthAsync();
                }
                else if (act == "pageswitch")
                {
                    var order = StudioPages.All.Where(pages.IsVisible).Where(p => p != StudioPages.Uploads).ToList();
                    pageSwitchesWanted = window.PageSwitches + order.Count * 4;
                    for (var round = 0; round < 2; round++)
                    {
                        foreach (var name in order)
                        {
                            foreach (var page in new[] { name, StudioPages.Uploads })
                            {
                                var opening = System.Diagnostics.Stopwatch.StartNew();
                                window.ShowPage(page);
                                await Task.Delay(120);
                                if (opening.ElapsedMilliseconds - 120 > heldMs) (slowestPage, heldMs) = (page, opening.ElapsedMilliseconds - 120);
                            }
                        }
                    }
                }
                else if (act.StartsWith("profile-", StringComparison.Ordinal) || act.StartsWith("layout-", StringComparison.Ordinal) || act == "design" || act.StartsWith("design-", StringComparison.Ordinal)) profileScene = await customization.RunSceneAsync(act, DemoHooks.Thumbs, demoDesign);
                else if (UploadPage.IsUploadScene(act)) await uploads.RunUploadSceneAsync(act);
                else if (act == "preencode")
                {
                    uploadsVm.Start();
                    uploads.ShowQueue();
                }
                else if (YoutubeImportScenes.Is(act))
                {
                    // Move from YouTube: where the demo import stands, then what the creator does on the page
                    await YoutubeImportScenes.RunAsync(youtubeVm, demoYoutube!, act, Path.Combine(Path.GetTempPath(), "aun-demo-takeout-" + localizer.Language));
                    youtubePage.RunScene(act);
                }
                else videos.RunScene(act);

                sceneActed = true;
            }

            var sceneDeadline = launchedAt + 45_000L;
            long? scenePlacedAt = null;
            var sceneStarted = false;
            _sceneTimer = ui.CreateTimer();
            _sceneTimer.Interval = captureShot ? TimeSpan.FromMilliseconds(100) : TimeSpan.FromSeconds(5);
            _sceneTimer.IsRepeating = captureShot;
            _sceneTimer.Tick += (_, _) =>
            {
                if (sceneStarted) return;
                if (captureShot)
                {
                    if (placedPath != null && !File.Exists(placedPath))
                    {
                        if (Environment.TickCount64 < sceneDeadline) return;
                    }
                    else
                    {
                        scenePlacedAt ??= Environment.TickCount64;
                        if (Environment.TickCount64 - scenePlacedAt.Value < 5000L && !ReadyToRunScene()) return;
                    }
                }

                sceneStarted = true;
                _sceneTimer.Stop();
                Ui.Observe(ApplySceneAsync(), "ApplySceneAsync");
            };
            _sceneTimer.Start();
        }

        // CI: the editor scene, then (AUN_EXPORT_TO) a real export of the cut timeline through MediaComposition.
        // With titles, the exported picture is checked where the lower third's box should be.
        async Task RunEditorSceneAsync()
        {
            var files = (DemoHooks.EditorFiles ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries);
            if (scene == "editor-titles")
            {
                // The titles take the brand kit's look: wait for it (and its logo) to arrive.
                for (var i = 0; i < 50 && editorVm.BrandLogo == null; i++) await Task.Delay(100);
                await timeline.RunTitlesSceneAsync(files);
            }
            else
            {
                await timeline.RunSceneAsync(files);
                if (scene == "editor-save-failed") await editorVm.SaveAsync(YoutubeImportScenes.GoneFolder);
            }

            if (DemoHooks.ExportTo is { Length: > 0 } output && await editorVm.ExportAsync(output) is { } exported && scene == "editor-titles")
            {
                try
                {
                    var s = editorVm.Settings;
                    var timelineOfExport = new FlattenedTimeline(editorVm.Timeline.DurationMs, new[] { new FlatTrack("v", "video", false, new[] { new FlatClip("c", "s", exported, 0, editorVm.Timeline.DurationMs, 0, 1, 1) }) });
                    using var stream = await MediaCompositionRenderer.FrameAsync(timelineOfExport, EditorScenes.PreviewMs, s.Width, s.Height, CancellationToken.None);
                    using var picture = new System.Drawing.Bitmap(stream.AsStream());
                    titleInExport = ExportCheck.TitleDrawn(editorVm, (x, y) =>
                    {
                        var c = picture.GetPixel(Math.Clamp(x, 0, picture.Width - 1), Math.Clamp(y, 0, picture.Height - 1));
                        return (c.R, c.G, c.B);
                    }, out var detail);
                    File.AppendAllText(ResultPath + ".titles.txt", "TITLE CHECK " + detail + "\n");
                }
                catch (Exception ex)
                {
                    File.AppendAllText(ResultPath + ".titles.txt", "TITLE CHECK failed: " + LogScrubber.Scrub(ex.ToString()) + "\n");
                    titleInExport = false;
                }
            }
        }

        if (exitAfter > 0)
        {
            var hardSafetyAt = launchedAt + 45_000L;
            long? placedAt = placedPath == null ? launchedAt : null;
            _endTimer = ui.CreateTimer();
            _endTimer.Interval = captureShot ? TimeSpan.FromMilliseconds(200) : TimeSpan.FromSeconds(exitAfter);
            _endTimer.IsRepeating = false;
            var told = DemoHooks.EndWaits();
            var resultWritten = false;
            var triedUpdateScroll = false;
            var scrolledPreencodeQueue = false;
            var readyStreak = 0;
            _endTimer.Tick += (_, _) =>
            {
                if ((!captureHold || resultWritten) && told())
                {
                    _endTimer.Interval = TimeSpan.FromMilliseconds(captureShot ? 50 : 500);
                    _endTimer.Start();
                    return;
                }

                if (resultWritten)
                {
                    WindowsEnd.Trail("exit asked");
                    Exit();
                    return;
                }

                if (captureShot && placedAt == null)
                {
                    if (placedPath != null && !File.Exists(placedPath) && Environment.TickCount64 < hardSafetyAt)
                    {
                        _endTimer.Interval = TimeSpan.FromMilliseconds(100);
                        _endTimer.Start();
                        return;
                    }

                    placedAt = Environment.TickCount64;
                }

                var deadlineAt = (placedAt ?? launchedAt) + (exitAfter * 1000L);
                if (captureShot && Environment.TickCount64 < deadlineAt && (!sceneActed || !updateActed))
                {
                    readyStreak = 0;
                    _endTimer.Interval = TimeSpan.FromMilliseconds(150);
                    _endTimer.Start();
                    return;
                }

                if (captureShot && act == "searchfocus" && sceneActed && !window.SearchHasFocus && Environment.TickCount64 < deadlineAt)
                {
                    window.FocusSearch();
                }

                if (captureHold && updateScene is { IsInSettings: true } && updateViews.IsSectionShown
                    && !settingsPage.IsUpdateCardInView && !triedUpdateScroll)
                {
                    triedUpdateScroll = true;
                    settingsPage.BringUpdatesIntoView();
                    _endTimer.Interval = TimeSpan.FromMilliseconds(captureShot ? 200 : 500);
                    _endTimer.Start();
                    return;
                }

                var snapshot = uploadsVm.Items;
                var uploadsDone = snapshot.Count > 0 && snapshot.All(i => i.Phase == UploadPhase.Done);
                if (captureShot && act == "preencode" && uploadsDone && !scrolledPreencodeQueue)
                {
                    scrolledPreencodeQueue = true;
                    uploads.ShowQueue();
                    _endTimer.Interval = TimeSpan.FromMilliseconds(150);
                    _endTimer.Start();
                    return;
                }

                var preEncoded = snapshot.Select(i => preEncoder.StatusOf(i.Id)?.Outcome).FirstOrDefault(o => o != null);
                var pass = job != null ? job.Status == EncodeStatus.Completed
                    : automation == "shell" ? (act == "nochannel" ? shell.State == ShellState.NoChannel : shell.State == ShellState.Ready && shell.ActiveChannel != null)
                    : automation == "export" ? editorVm.ExportedPath is { } exported && new FileInfo(exported).Length > 0
                    : automation == "preencode" ? preEncoded == RenditionOutcomeKind.Ready
                    : uploadsDone || tabName != "uploads";
                var look = LanternGlass.Look(window.Window.Content);
                var cutOff = pages.Current == StudioPages.Uploads ? LanternGlass.CutOff(uploads.Root)
                    : pages.Current == StudioPages.Live ? LanternGlass.CutOff(livePage.Root)
                    : pages.Current == StudioPages.Customization ? LanternGlass.CutOff(customization.Root)
                    : pages.Current == StudioPages.Timeline ? LanternGlass.CutOff(timeline.Root)
                    : "";
                var (looked, strays) = SystemBrushes.Strays(window.Window.Content);
                // Nothing to read or press lies under a scroll bar
                var underBar = window.Window.Content is FrameworkElement shownPage ? AlUmmahNow.Updates.Views.ScrollRoom.Covered(shownPage) : "";
                pass = pass && strays.Length == 0 && cutOff.Length == 0 && underBar.Length == 0 && videos.CardsAreWhole && LanternGlass.Missing == 0 && LanternGlass.IsPainted && LanternGlass.UnreadableDialogs == 0
                    && (act is not ("edit" or "bulk" or "delete" or "title-edit" or "title-edit-over" or "tags-edit" or "tags-bulk") || LanternGlass.CheckedDialogs > 0)
                    // The editor's tags: what was found in the video, scrolled into view
                    && (!AlUmmahNow.Studio.Demo.TagScenes.IsEditor(act) || videos.Editor?.TagsShown == true) && (!AlUmmahNow.Studio.Demo.TagScenes.IsDialog(act) || TagField.DialogTagsShown)
                    // A title over the cap says so beside its field
                    && (act is not ("title-edit-over" or "title-editor-over") || videos.TitleProblemShown)
                    // Re-upload: the review, and "Find file" with the video's file found by name
                    && (!act.StartsWith("reupload-", StringComparison.Ordinal) || ((act == "reupload-review" ? videos.ReviewShown : videos.FindShown) && LanternGlass.CheckedDialogs > 0))
                    && (!scene.StartsWith("deleted", StringComparison.Ordinal) || videos.DeletedIsShown)
                    // Settings pinned at the bottom of the sidebar, every page above it and reachable (0.1.7: pages under Settings)
                    && (act != "sidebar" || window.SidebarProblem == "")
                    // The app's name, Back and Forward, the search and the bell each have their own place at every width (#265)
                    && (act is not ("header" or "header-sweep") || window.HeaderProblem == "")
                    // Every page of the list as you scroll (0.1.7 stopped at 30 of the owner's 73), as many as its pill counts
                    && (act != "allvideos" || videos.ListIsWhole)
                    // The filter bar: three chips set
                    && (act != "filters-three" || (videos.ChipCount == 3 && videos.BarIsOneLine))
                    && (pages.Current != StudioPages.Videos || act is not ("processing" or "failed" or "scheduled" or "drafts") || (videosVm.Status == StudioContent.Parse(act) && videosVm.Items.Count == videosVm.CountOf(videosVm.Status) && videosVm.Items.All(v => v.StudioStatus == videosVm.Status)))
                    && (scene != "searchfocus" || window.SearchHasFocus)
                    && (act != "pageswitch" || (pageSwitchesWanted > 0 && window.PageSwitches >= pageSwitchesWanted && window.PageOnScreen == StudioPages.Uploads && heldMs < mostHeldMs))
                    && (scene != "searchhover" || window.SearchIsHovered)
                    && (pages.Current != StudioPages.Analytics || !demo || analyticsVm.IsViewingVideo || (analytics.PickedIsReadable == true && analytics.ChartIsSeen))
                    && (scene != "cardhover" || analytics.PickedIsHovered)
                    // The picked post type's tile can be read: its help line was muted ink on the gold fill
                    && (pages.Current != StudioPages.Posts || posts.TypeTileIsReadable != false)
                    && (scene != "avatar" || look.AvatarPictures >= 3)
                    && look.Mirrored == 0 && look.Unreadable == 0
                    && (automation != "shell" || updateViews.IsForced || act == "nochannel" || look.Avatars > 0) && (demo || look.Pictures > 0)
                    && (string.IsNullOrEmpty(DemoHooks.Thumbs) || pages.Current is not (StudioPages.Videos or StudioPages.Analytics) || analyticsVm.IsViewingVideo || look.Pictures > 0)
                    && (!scene.StartsWith("highcontrast", StringComparison.Ordinal) || (LanternGlass.IsHighContrast && looked > 0))
                    && uploads.ScheduleIs(act)
                    && (act is not ("edit" or "bulk" or "delete" or "channels" or "schedulepick" or "schedulesoonpick") || !LanternGlass.IsHighContrast || window.HasPopup);
                var sceneOk = SceneOk();
                pass = pass && sceneOk;
                // The frame must show the page's end, not only have asked for it
                var pageEndOk = !DemoHooks.PageEnd || window.IsPageAtEnd;
                pass = pass && pageEndOk;
                var updateWrong = updateScene?.Wrong(updateViews);
                if (updateWrong == null && updateScene != null && !updateViews.IsPainted) updateWrong = "not the system's colors";
                if (updateWrong == null && captureHold && updateScene is { IsInSettings: true } && updateViews.IsSectionShown && !settingsPage.IsUpdateCardInView)
                    updateWrong = "the Settings card is cut off";
                pass = pass && updateWrong == null;

                var settled = true;
                var timedOut = false;
                var switches = LanternGlass.Switches(window.Window.Content);
                if (captureShot)
                {
                    settled = (placedPath == null || File.Exists(placedPath))
                        && sceneActed
                        && updateActed
                        && pageEndOk
                        && window.Window.Content is FrameworkElement { IsLoaded: true, ActualWidth: > 0, ActualHeight: > 0 } content
                        && LanternGlass.ImagesAreLoaded(content)
                        // Every switch drawn in its state, not still sliding to it (its words change at once)
                        && switches.Moving == 0
                        && (demo ? shell.State == (act == "nochannel" ? ShellState.NoChannel : ShellState.Ready) : shell.State == ShellState.SignedOut)
                        && (act is not ("edit" or "bulk" or "delete" or "title-edit" or "title-edit-over" or "tags-edit" or "tags-bulk" or "channels" or "schedulepick" or "schedulesoonpick" or "accounts" or "signout" or "channel-create" or "channel-leave" or "filters-menu" or "filters-status") || window.HasPopup)
                        && (act is not ("title-edit-over" or "title-editor-over") || videos.TitleProblemShown)
                        && (!AlUmmahNow.Studio.Demo.TagScenes.IsEditor(act) || videos.Editor?.TagsShown == true) && (!AlUmmahNow.Studio.Demo.TagScenes.IsDialog(act) || TagField.DialogTagsShown)
                        && (act != "filters-status" || window.PopupCount >= 2)
                        && (act != "sidebar" || window.SidebarProblem != null)
                        && (act is not ("header" or "header-sweep") || window.HeaderProblem != null)
                        && (!demo || pages.Current switch
                        {
                            StudioPages.Dashboard => sceneOk,
                            _ when CollaborationScenes.Is(act) => sceneOk,
                            StudioPages.Analytics => !analyticsVm.IsLoading && (act != "analytics-video" || (analyticsVm.IsViewingVideo && !analyticsVm.IsVideoLoading && analyticsVm.VideoAnalytics != null)),
                            StudioPages.Uploads => (string.IsNullOrEmpty(DemoHooks.WatchDir) || uploadsDone)
                                && (act != "preencode" || ((string.IsNullOrEmpty(DemoHooks.StageDir) || snapshot.Count >= 5) && uploadsDone)),
                            StudioPages.Videos => !videosVm.IsLoading
                                && (act == "emptychannel" || videosVm.Items.Count > 0)
                                && (act != "search" || videosVm.Items.Count == 1)
                                && (act != "allvideos" || videos.ListIsWhole)
                                && (act is not ("processing" or "failed" or "scheduled" or "drafts") || videosVm.Status == StudioContent.Parse(act))
                                && (act != "private" || videosVm.Items.All(v => !v.IsPublic)),
                            StudioPages.Live => !liveVm.IsLoading && !liveVm.IsLoadingIngest,
                            StudioPages.Comments => comments.IsSettled && (act is not ("comments-blocks" or "comments-menu-own" or "comments-menu-other") || window.HasPopup),
                            StudioPages.Captions => act != "captions-delete" || window.HasPopup,
                            StudioPages.Duplicates => duplicatesPage.IsSettled,
                            StudioPages.YoutubeImport => YoutubeImportScenes.Ok(youtubeVm, act.Length == 0 ? "youtube" : act) && youtubePage.IsSettled && (act != "youtube-cancel" || window.HasPopup),
                            StudioPages.Social => social.IsSettled,
                            StudioPages.Site => site.IsSettled,
                            StudioPages.General => general.IsSettled,
                            StudioPages.Permissions => permissions.IsSettled,
                            StudioPages.Brand => !institutionVm.IsLoading && (institutionVm.Kit.Logo == null || institutionVm.LogoData != null),
                            StudioPages.Customization => profileVm.Load == ProfileLoad.Ready && !profileVm.IsSaving && !profileVm.UploadingAvatar && !profileVm.UploadingCover
                                && ((!act.StartsWith("profile-", StringComparison.Ordinal) && !act.StartsWith("layout-", StringComparison.Ordinal) && !act.StartsWith("design", StringComparison.Ordinal)) || profileScene != null)
                                && (!act.StartsWith("layout-", StringComparison.Ordinal) || (!layoutVm.Sections.IsPublishing && !layoutVm.Tabs.IsSaving))
                                && (!act.StartsWith("design", StringComparison.Ordinal) || (!designVm.IsPublishing && !designVm.PendingSave)),
                            StudioPages.Timeline => timeline.IsSceneSettled,
                            StudioPages.Widgets => widgetsPage.IsSettled,
                            StudioPages.Encode => encodePage.IsSettled
                                && (act != "active" || (encode.Jobs.Count >= 2
                                    && encode.Jobs.Any(j => j.Status == EncodeStatus.Completed)
                                    && encode.Jobs.Any(j => j.Status == EncodeStatus.Running && j.Progress >= 0.6))),
                            _ => true,
                        });

                    if (pass && settled)
                    {
                        readyStreak++;
                        if (readyStreak < 2 && Environment.TickCount64 < deadlineAt)
                        {
                            _endTimer.Interval = TimeSpan.FromMilliseconds(150);
                            _endTimer.Start();
                            return;
                        }

                        if (readyStreak < 2)
                        {
                            timedOut = true;
                            pass = false;
                        }
                    }
                    else
                    {
                        readyStreak = 0;
                        if (Environment.TickCount64 < deadlineAt)
                        {
                            _endTimer.Interval = TimeSpan.FromMilliseconds(150);
                            _endTimer.Start();
                            return;
                        }

                        timedOut = true;
                        pass = false;
                    }
                }

                var updateLine = updateScene == null ? "" : $" update={updateScene.Name}:{updateWrong ?? "ok"}";
                var notificationLine = act.StartsWith("notifications-", StringComparison.Ordinal) ? $" notifications={window.NotificationsCaptureState}" : "";
                var shotLine = captureShot ? $" settled={settled} switches={switches.Switches} movingSwitches={switches.Moving} popups={window.PopupCount} timedOut={timedOut} readyMs={Environment.TickCount64 - (placedAt ?? launchedAt)}" : "";
                var captureLine = captureUpdate ? $" pid={Environment.ProcessId} hwnd={hwnd.ToInt64()} lang={localizer.Language} updatesScrolled={triedUpdateScroll}" : "";
                var result = $"AUTOMATION {tabName} page={pages.Current} upload={pages.IsVisible(StudioPages.Uploads)} analytics={pages.IsVisible(StudioPages.Analytics)} bulkSchedule={uploadsVm.BulkScheduleOn} live={pages.IsVisible(StudioPages.Live)} youtube={pages.IsVisible(StudioPages.YoutubeImport)} duplicates={pages.IsVisible(StudioPages.Duplicates)} ytStep={youtubeVm.Step} pageSwitches={window.PageSwitches}/{pageSwitchesWanted} slowestPage={slowestPage}:{heldMs}ms pageOnScreen={window.PageOnScreen} scene={scene} sceneOk={sceneOk} pageEndOk={pageEndOk}{notificationLine} titles={editorVm.Titles.Count} titleInExport={titleInExport}{updateLine} shell={shell.State} channel={shell.ActiveChannel?.Id} accounts={shell.AccountList.Count} uploads={snapshot.Count} uploadsDone={uploadsDone} encode={job?.Status} encoder={job?.UsedEncoder?.Name} error={job?.Error} searchFocused={window.SearchHasFocus} fieldFocused={window.FieldHasFocus} cardsWhole={videos.CardsAreWhole} searchHovered={window.SearchIsHovered} pickedReadable={analytics.PickedIsReadable} pickedHovered={analytics.PickedIsHovered} chartSeen={analytics.ChartIsSeen} schedule={uploads.ScheduleIs(act)} cutOff='{cutOff}' underBar='{underBar}' pictures={look.Pictures} mirrored={look.Mirrored} avatars={look.Avatars} avatarPictures={look.AvatarPictures} unreadableInitials={look.Unreadable} looked={looked} strays='{strays}' highContrast={LanternGlass.IsHighContrast} painted={LanternGlass.IsPainted} missing={LanternGlass.Missing} unreadableDialogs={LanternGlass.UnreadableDialogs} checkedDialogs={LanternGlass.CheckedDialogs} deletedShown={videos.DeletedIsShown} videoStatus={StudioContent.Wire(videosVm.Status)} videos={videosVm.Items.Count}/{videosVm.CountOf(videosVm.Status)} hasMore={videosVm.HasMore} chips={videos.ChipCount} barOneLine={videos.BarIsOneLine} sidebar='{window.SidebarProblem}' header='{window.HeaderProblem}' headerBounds='{window.HeaderBounds}'{shotLine}{captureLine} RESULT {(pass ? "PASS" : "FAIL")}";
                if (captureHold)
                {
                    // Publish the completed validation before letting the capture script release the window.
                    File.WriteAllText(ResultPath + ".pending", result);
                    File.Move(ResultPath + ".pending", ResultPath, overwrite: true);
                    resultWritten = true;
                    _endTimer.Interval = TimeSpan.FromMilliseconds(captureShot ? 50 : 500);
                    _endTimer.Start();
                    return;
                }

                File.WriteAllText(ResultPath, result);
                Exit();
            };
            _endTimer.Start();
        }
#endif
    }
}

/// <summary>Debugger output (DebugView, Visual Studio).</summary>
internal sealed class DebugLogSink : ILogSink
{
    public void Write(LogEntry entry) => System.Diagnostics.Debug.WriteLine(entry.ToString());
}
