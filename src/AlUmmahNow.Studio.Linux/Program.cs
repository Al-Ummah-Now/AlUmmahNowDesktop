using AlUmmahNow.App.ViewModels;
using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Demo;
using AlUmmahNow.App.Services;
using AlUmmahNow.App.Updates;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Duplicates;
using AlUmmahNow.CoreBridge.PlaylistSuggest;
using AlUmmahNow.CoreBridge.Native.PlaylistSuggest;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Native;
using AlUmmahNow.CoreBridge.Native.Duplicates;
using AlUmmahNow.CoreBridge.Native.Studio;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Platform.Linux;
using AlUmmahNow.Studio.Collaborations;
#if DEMO_HOOKS
using AlUmmahNow.Studio.Demo;
#endif
using AlUmmahNow.Studio.Encode;
using AlUmmahNow.Studio.Linux;
using AlUmmahNow.Studio.Shell;
using AlUmmahNow.Studio.Upload;
using AlUmmahNow.Studio.Videos;
using AlUmmahNow.Studio.Analytics;
using AlUmmahNow.Studio.Dashboard;
using AlUmmahNow.Studio.Duplicates;
using AlUmmahNow.Updates.Views;
using AlUmmahNow.Studio.Captions;
using AlUmmahNow.Studio.Comments;
using AlUmmahNow.Studio.Social;
using AlUmmahNow.Studio.Site;
using AlUmmahNow.Studio.Institution;
using AlUmmahNow.Studio.Playlists;
using AlUmmahNow.Studio.Settings;
using AlUmmahNow.Studio.Live;
using AlUmmahNow.Studio.Posts;
using AlUmmahNow.Studio.Customization;
using AlUmmahNow.Studio.Customization.Design;
using AlUmmahNow.Studio.Engines;
using AlUmmahNow.Studio.Timeline;
using AlUmmahNow.Studio.YoutubeImport;

// Settings and logs follow the XDG base directories.
string XdgDir(string variable, string fallback)
{
    var value = Environment.GetEnvironmentVariable(variable);
    return Path.Combine(string.IsNullOrEmpty(value) ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), fallback) : value, AppBrand.LinuxStudioName);
}

var configDir = XdgDir("XDG_CONFIG_HOME", ".config");
var stateDir = XdgDir("XDG_STATE_HOME", Path.Combine(".local", "state"));
var dataDir = XdgDir("XDG_DATA_HOME", Path.Combine(".local", "share"));
var version = UpdateText.VersionOf(System.Reflection.Assembly.GetExecutingAssembly());
var crashReports = DesktopCrashReports.Start(AppBrand.Name + " Studio", version, stateDir, Path.Combine(configDir, "settings.json"), AppLanguage.Resolve(AppLanguage.Device, AppLanguage.LinuxPrimary()));
// GirCore catches exceptions from GTK callbacks before they reach AppDomain.
GLib.UnhandledException.SetHandler(exception =>
{
    crashReports.Capture(exception);
    Log.For("app").Error("unhandled GTK callback", exception);
    Environment.Exit(1);
});
Log.AddSink(TextWriterLogSink.StandardError());
Log.AddSink(new FileLogSink(Path.Combine(stateDir, "logs", "studio.log")));
var log = Log.For("app");

Adw.Module.Initialize();
Gst.Module.Initialize();
var gstArgs = Array.Empty<string>();
Gst.Functions.Init(ref gstArgs);
GesTimelineRenderer.TryInit();

var automation = DemoHooks.Automation;
var tabName = DemoHooks.Tab;
var scene = DemoHooks.Scene;
var exitAfter = DemoHooks.ExitAfter;
// CI and screenshots only: canned accounts and data, nothing sent to a server.
var demo = DemoHooks.Demo;

var environment = AppEnvironment.Resolve(Environment.GetEnvironmentVariable("AUN_ENV"), AppEnvironment.BuildDefault);
var tenant = new BrandTenant(AppBrand.Current, environment.Hosts);
log.Info($"{AppBrand.Name} Studio {version} for Linux, environment {environment.Name}, core {CoreRuntime.VersionOrNone()}");

var settingsStore = new SettingsStore(Path.Combine(configDir, "settings.json"));
var settings = settingsStore.Load();
if (demo && scene == "diagnostics") settings.TelemetryEnabled = DemoHooks.DiagnosticsOn;
// A forced theme is the one Settings shows as chosen.
if (DemoHooks.Theme is "dark" or "light") settings.Theme = DemoHooks.Theme == "light" ? ThemePreference.Light : ThemePreference.Dark;
// The saved language (Settings), following the device by default; CI and screenshots force one with AUN_LANG.
var localizer = new Localizer { PrimaryLanguage = AppLanguage.LinuxPrimary };
// The language scene is about the saved choice: there AUN_LANG is only the device's language.
var savedLanguage = DemoHooks.Automation == "language";
if ((DemoHooks.Demo || savedLanguage) && DemoHooks.Language is { Length: > 0 } demoLanguage) localizer.PrimaryLanguage = () => demoLanguage;
localizer.Language = !savedLanguage && DemoHooks.Language is { Length: > 0 } lang ? lang : localizer.ResolveLanguage(settings.Language);

var userAgent = AppBrand.Token + "StudioLinux/" + version;
// Opt-in usage diagnostics (Settings → Diagnostics); demo mode never reports.
var telemetry = demo ? NullTelemetryService.Instance
    : CoreTelemetryService.Start(tenant, userAgent, version, localizer.Language, Path.Combine(stateDir, "telemetry.json"), settings.TelemetryEnabled);
IStudioAccounts accounts;
IApiTransport transport;
Func<string, IUploadService> uploadServiceFor;
ICaptionsApi captionsApi;
IInstitutionApi institutionApi;
IInsightsApi insightsApi;
IStudioAnalyticsApi analyticsApi;
IStudioLiveApi liveApi;
IStudioDashboardApi dashboardApi;
IStudioProfileApi profileApi;
IStudioLayoutApi layoutApi;
IStudioDesignApi designApi;
IYoutubeImportApi youtubeApi;
IImportUploadApi youtubeUploads;
IOnDeviceTranscriber transcriber;
IRenditionsApi renditionsApi;
IStudioCommentsApi commentsApi;
IStudioPlaylistsApi playlistsApi;
IStudioChannelsApi channelsApi;
IStudioPostsApi postsApi;
IStudioSourcesApi sourcesApi;
IStudioSocialApi socialApi;
IStudioSiteApi siteApi;
IStudioChannelSettingsApi channelSettingsApi;
IStudioProjectsApi projectsApi;
IDuplicatesApi duplicatesApi;
IPlaylistSuggestApi playlistSuggestApi;
// Media work always runs on Core and this machine's GStreamer: probing, the HLS ladder and packaging (D11), whisper
// models (D10) and the edit list (19.5). Demo mode only swaps the server for canned data.
var probe = new CoreMediaProbe();
var modelsDir = DemoHooks.ModelsDir is { Length: > 0 } md ? md : Path.Combine(dataDir, "models");
// AUN_REAL_MEDIA=1 runs a demo pre-encode on the real encoder and packaging (CI); otherwise demo media is simulated.
var realMedia = !demo || DemoHooks.RealMedia;
VideoEditServices editServices;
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
    accounts = new DemoAccounts(localizer.Language);
    transport = new DemoTransport(DemoTransport.FeaturesOff(DemoHooks.FeaturesOff), DemoHooks.Thumbs, localizer.Language, withDeleted: scene.StartsWith("deleted", StringComparison.Ordinal), owner: DemoHooks.DemoChannel == "owner", noChannels: scene == "nochannel");
    uploadServiceFor = account => new SimulatedUploadService(account, TimeSpan.FromMilliseconds(250));
    var demoServices = new DemoStudioServices(localizer.Language);
    demoLiveServices = demoServices;
    captionsApi = demoServices;
    institutionApi = demoServices;
    insightsApi = demoServices;
    analyticsApi = new DemoStudioAnalytics(DemoTransport.FeaturesOff(DemoHooks.FeaturesOff), localizer.Language, DemoClock.Today, DemoHooks.Thumbs);
    liveApi = demoServices;
    dashboardApi = new DemoStudioDashboard(localizer.Language, empty: scene == "dashboard-welcome", now: DemoClock.Now);
    profileApi = new DemoStudioProfile(localizer.Language, DemoHooks.Thumbs);
    layoutApi = new DemoStudioLayout(localizer.Language, DemoHooks.Thumbs);
    designApi = demoDesign = new DemoStudioDesign(localizer.Language);
    renditionsApi = demoServices;
    commentsApi = new DemoStudioComments(localizer.Language) { TooOften = scene == "comments-too-often" };
    var demoTransport = (DemoTransport)transport;
    demoPlaylists = new DemoStudioPlaylists(demoTransport.ThumbnailFor);
    playlistsApi = demoPlaylists;
    channelsApi = new DemoStudioChannels();
    postsApi = new DemoStudioPosts(localizer.Language, () => AlUmmahNow.App.Demo.DemoClock.Now);
    sourcesApi = new DemoStudioSources();
    editServices = new VideoEditServices(new DemoVideoEdit((DemoTransport)transport) { Captions = demoServices }, demoServices, demoServices,
        new DemoStudioCollaborations(demoTransport.ThumbnailFor, scene));
    demoYoutube = new DemoYoutubeImport(localizer.Language, scene, DemoHooks.Thumbs, DemoClock.Now);
    youtubeApi = demoYoutube;
    youtubeUploads = demoYoutube;
    socialApi = new DemoStudioSocial(localizer.Language, thumbnail: demoTransport.ThumbnailFor);
    siteApi = new DemoStudioSite(localizer.Language);
    channelSettingsApi = new DemoStudioChannelSettings(localizer.Language);
    projectsApi = new DemoStudioProjects(localizer.Language);
    demoDuplicates = new DemoDuplicatesApi(demoTransport.ThumbnailFor, scene);
    duplicatesApi = demoDuplicates;
    playlistSuggestApi = new DemoPlaylistSuggestApi(demoTransport.ThumbnailFor, localizer.Language, scene);
    // Screenshots show an installed model without downloading one; AUN_MODELS_DIR uses real models.
    transcriber = DemoHooks.ModelsDir is { Length: > 0 } ? new CoreOnDeviceTranscriber(modelsDir) : new DemoTranscriber();
}
else
#endif
{
    var core = new CoreStudioAccounts(tenant, environment.StudioClientId, new LibSecretStore(AppBrand.LinuxStudioName), new ShellBrowserLauncher(), localizer["auth.browser.done"]);
    accounts = core;
    var coreTransport = new CoreApiTransport(core, environment.VideosApi, userAgent, () => localizer.Language);
    transport = coreTransport;
    uploadServiceFor = account => new CoreUploadService(core, tenant, userAgent, Path.Combine(stateDir, "uploads"), account);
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
    preEncoder = new PreEncodeCoordinator(() => new LocalRenditionJob(demoMedia, demoMedia, demoMedia, renditionsApi), Path.Combine(stateDir, "demo-renditions"));
}
else
#endif
{
    var packaging = new CoreRenditionPackaging();
    var rungEncoder = new GStreamerRungEncoder();
    preEncoder = new PreEncodeCoordinator(() => new LocalRenditionJob(probe, rungEncoder, packaging, renditionsApi) { EncoderName = $"{AppBrand.Name} Studio {version} (Linux)" }, Path.Combine(stateDir, "renditions"));
}

var api = new StudioApiClient(transport);
// Review frames, scene "active": a demo queue with one finished and one running job.
#if DEMO_HOOKS
var encode = demo && scene == "active"
    ? new EncodeQueue(new AlUmmahNow.Studio.Demo.DemoEncodeBackend("vaapih264enc"), AlUmmahNow.Studio.Demo.DemoEncodeBackend.Clock())
    : new EncodeQueue(new GStreamerEncodeBackend());
#else
var encode = new EncodeQueue(new GStreamerEncodeBackend());
#endif

// The check for a new version: none in a demo, or in a build that is no release.
var updateInstall = demo ? UpdateInstall.Development : UpdateInstalls.OnLinux(UpdateInstalls.IsReleaseBuild, File.Exists("/.flatpak-info"), AppContext.BaseDirectory, UpdateApp.Studio);

// Arabic text in Noto Sans Arabic, before GTK draws any (#190).
AlUmmahNow.Updates.Views.ArabicFont.Apply();
var app = Adw.Application.New(AppBrand.LinuxStudioId, Gio.ApplicationFlags.NonUnique);
var exitCode = 0;

app.OnActivate += (_, _) =>
{
#if DEMO_HOOKS
    if (DemoHooks.Demo && Environment.GetEnvironmentVariable("AUN_TEST_CRASH") == "1")
        throw new InvalidOperationException("Crash reporter launch test");
#endif
    Gtk.Widget.SetDefaultDirection(localizer.IsRtl ? Gtk.TextDirection.Rtl : Gtk.TextDirection.Ltr);
    // Light or Dark (no "System"): the saved choice, Dark by default; CI and screenshots force one with AUN_THEME=dark|light.
    var theme = DemoHooks.Theme;
    if (theme is not ("dark" or "light")) theme = settings.Theme == ThemePreference.Light ? "light" : "dark";
    Adw.StyleManager.GetDefault().SetColorScheme(theme == "dark" ? Adw.ColorScheme.ForceDark : Adw.ColorScheme.ForceLight);
    // The view-model posts its updates to the GTK main loop's synchronization context.
    var profileClient = new ProfileClient(transport);
    var shell = new StudioShellViewModel(accounts, api, new FeaturesClient(transport),
            profiles: profileClient, language: localizer.Language,
            knownNames: settings.AccountNames, saveNames: names =>
            {
                settings.AccountNames = names.ToDictionary(kv => kv.Key, kv => kv.Value);
                settingsStore.Save(settings);
            });
    var uploadsVm = new UploadsViewModel(shell, api, uploadServiceFor, Path.Combine(stateDir, demo ? "demo" : "studio"),
        demo ? () => AlUmmahNow.App.Demo.DemoClock.Now : null)
    {
        PreEncoder = preEncoder,
        // Pause new uploads holds the Encode page's queue too
        Encodes = encode,
        // The form's thumbnails, templates and AI category (web videoUpload parity)
        Thumbnails = editServices.Edit,
        Frames = new GstFrameGrabber(),
        TemplatesApi = channelSettingsApi,
        FormApi = editServices.Edit as IUploadFormApi,
        TagsApi = editServices.Edit as ITagsApi,
        // Whether a file was uploaded before: the resume endpoint, as the web asks it
        UploadCheck = youtubeUploads,
        DubUpload = youtubeUploads as IDubUploadApi,
        DubAudioEncoder = new GStreamerEncodeBackend(),
        // The Tools importer's transcription step and Settings → Upload speed
        Transcriber = transcriber,
        CaptionsApi = captionsApi,
        CollaborationsApi = editServices.Collaborations,
        Speeds = UploadSpeeds.From(settings.UploadSpeeds),
    };
    var padCss = Gtk.CssProvider.New();
    padCss.LoadFromString(".aun-pad { padding: 12px 14px; }");
    Gtk.StyleContext.AddProviderForDisplay(Gdk.Display.GetDefault()!, padCss, 600);
    var banner = demo ? localizer["studio.shell.demo"] : environment.Name != "prod" ? localizer.Format("studio.shell.environment", environment.Name.ToUpperInvariant()) : null;
    // Review and store screenshots (AUN_STORE_SHOT=1, as on Windows) show the demo data without the notice:
    // real users never see it.
    if (demo && DemoHooks.StoreShot) banner = null;
    StudioStyle.Apply();
    var window = new StudioWindow(app, localizer, shell, banner);
    // The window is built in one language: it starts again in the other, which on the sign-in screen interrupts nothing.
    window.LanguageSwitched += (_, _) =>
    {
        settings.Language = localizer.OtherLanguage;
        settingsStore.Save(settings);
        SettingsPage.Restart();
    };

    uploadsVm.Watch(DemoHooks.WatchDir is { Length: > 0 } dir ? dir : settings.WatchFolder);
    var uploads = new UploadPage(localizer, uploadsVm, shell, window.Window, path =>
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
    var collaborations = new CollaborationsView(localizer, collaborationsVm, window.Window, webHost, url =>
    {
        if (!demo) browser.Open(new Uri(url));
    }, demo ? () => AlUmmahNow.App.Demo.DemoClock.Now : null)
    {
        OpenAnalytics = OpenSharedAnalytics,
        AnalyticsExist = () => pages.IsVisible(StudioPages.Analytics),
    };
    void OpenSharedAnalytics(AlUmmahNow.CoreBridge.Studio.Collaboration row)
    {
        _ = analyticsVm.OpenSharedVideoAsync(row, CollaborationWords.Title(localizer, row));
        window.ShowPage(StudioPages.Analytics);
    }
    analyticsVm.SharedVideoClosed += (_, _) => window.ShowPage(StudioPages.Videos);
    var videos = new VideosPage(localizer, videosVm, uploadsVm, window.Window, collaborations) { OpenUpload = () => window.ShowPage(StudioPages.Uploads) };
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
    var encodePage = new EncodePage(localizer, encode, window.Window);
    var titlePainter = new CairoTitlePainter();
    var editorVm = new EditorViewModel(new CoreEdlEditing(), probe, new GesTimelineRenderer(), painter: titlePainter);
    var serverProjectVm = new ServerProjectViewModel(shell, api, projectsApi, editorVm, language: () => localizer.Language)
    {
        OpenDraftVideo = id =>
        {
            if (shell.ActiveChannel is not { } ch) return;
            window.ShowPage(StudioPages.Videos);
            _ = videos.EditAsync(api, ch.Id, id);
        },
    };
    videos.OpenTimeline = video =>
    {
        window.ShowPage(StudioPages.Timeline);
        _ = serverProjectVm.OpenVideoAsync(video);
    };
    var timeline = new TimelinePage(localizer, editorVm, uploadsVm, window.Window, titlePainter, serverProjectVm);
    var captionsVm = new CaptionsViewModel(shell, api, captionsApi, transcriber);
    var captions = new CaptionsPage(localizer, captionsVm, window.Window);
    var insightsVm = new InsightsViewModel(shell, api, insightsApi, demo ? () => AlUmmahNow.App.Demo.DemoClock.Now : null);
    var reports = new InsightsPage(localizer, insightsVm, window.Window);
    var commentsVm = new CommentsViewModel(shell, commentsApi);
    var comments = new CommentsPage(localizer, commentsVm, window.Window, environment.ShortLinkHost,
        url => new ShellBrowserLauncher().Open(new Uri(url)), demo ? () => AlUmmahNow.App.Demo.DemoClock.Now : null);
    videosVm.PlaylistJobs = playlistsApi;
    var playlistsVm = new PlaylistsViewModel(shell, playlistsApi, api, duplicatesApi: duplicatesApi, suggestApi: playlistSuggestApi);
    if (demo) playlistsVm.Now = () => AlUmmahNow.App.Demo.DemoClock.Now;
    var playlists = new PlaylistsPage(localizer, playlistsVm, window.Window, environment.ShortLinkHost, url => new ShellBrowserLauncher().Open(new Uri(url)));
    var duplicatesVm = new DuplicatesViewModel(shell, duplicatesApi);
    var duplicatesPage = new DuplicatesPage(localizer, duplicatesVm, window.Window);
    // A video's "Possible duplicate" opens Duplicates at that group's comparison
    videos.OpenDuplicates = groupId =>
    {
        window.ShowPage(StudioPages.Duplicates);
        if (groupId != null) _ = duplicatesVm.OpenGroupAsync(groupId);
    };
    var socialVm = new SocialViewModel(shell, socialApi)
    {
        // A network's sign-in page, a profile or a posted item; the demo never opens anything
        OpenUrl = url =>
        {
            if (!demo && Uri.TryCreate(url, UriKind.Absolute, out var uri)) browser.Open(uri);
        },
    };
    var social = new SocialPage(localizer, socialVm, window.Window, lang =>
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
            if (!demo) new ShellBrowserLauncher().Open(new Uri(url));
        },
    };
#if DEMO_HOOKS
    if (demo) siteVm.LoadImage = (url, _) => Task.FromResult(DemoStudioSite.ImageBytes(url));
#endif
    var site = new StudioSitePage(localizer, siteVm, window.Window, () => window.ShowPage(StudioPages.Brand));
    pages.Watch(siteVm);
    var institutionVm = new InstitutionViewModel(shell, institutionApi);
    var brand = new BrandPage(localizer, institutionVm, window.Window);
    var liveVm = new StudioLiveViewModel(shell, liveApi, demo ? () => AlUmmahNow.App.Demo.DemoClock.Now : null) { TagsApi = editServices.Edit as ITagsApi, CollaborationsApi = editServices.Collaborations };
    liveVm.Files = new PremiereUploads(shell, uploadsVm, liveApi, api, Path.Combine(stateDir, demo ? "demo" : "studio"),
        demo ? () => AlUmmahNow.App.Demo.DemoClock.Now : null);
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
        _ = videos.EditAsync(api, ch.Id, id);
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
        window.Window,
        () =>
        {
            if (shell.ActiveAccount is { } active) _ = shell.SignOutAsync(active.UserId);
        });
    window.AttachNotifications(notifications, item => _ = NotificationNavigation.OpenAsync(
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
        }));
    app.OnShutdown += (_, _) =>
    {
        videosProfileView.Dispose();
        videosProfiles.Dispose();
        notifications.Dispose();
    };
    var liveSource = demo ? null : new GstLiveSource();
    liveVm.RememberedInputs = () => new(settings.LiveCamera, settings.LiveMicrophone);
    liveVm.RememberInputs = chosen =>
    {
        (settings.LiveCamera, settings.LiveMicrophone) = (chosen.Camera, chosen.Microphone);
        settingsStore.Save(settings);
    };
    if (liveSource != null) liveVm.AttachDevice(liveSource, Path.Combine(stateDir, "live.checkpoint"));
    var livePage = new LivePage(localizer, liveVm, window.Window, liveSource);
    pages.BeforeLeavingLive = liveVm.LeaveDeviceAsync;
    async void QuitStudio()
    {
        if (await liveVm.LeaveDeviceAsync()) app.Quit();
    }
    window.Window.OnCloseRequest += (_, _) =>
    {
        if (!liveVm.DeviceOpen) return false;
        QuitStudio();
        return true;
    };
    var postsVm = new PostsViewModel(shell, postsApi, demo ? () => AlUmmahNow.App.Demo.DemoClock.Now : null, () => localizer.Language, sourcesApi);
    var posts = new PostsPage(localizer, postsVm, window.Window, environment.ShortLinkHost, url => new ShellBrowserLauncher().Open(new Uri(url)));
    var profileVm = new ProfileViewModel(shell, profileApi, environment.ShortLinkHost, () => localizer.Language);
    void OpenUrl(string url) => new ShellBrowserLauncher().Open(new Uri(url));
    var layoutVm = new LayoutViewModel(shell, layoutApi, environment.ShortLinkHost, () => localizer.Language);
    var layoutView = new LayoutView(localizer, layoutVm, window.Window, OpenUrl);
    // Review frames keep the published note (Undo publish) until they are taken
    var designVm = new DesignViewModel(shell, designApi, layoutApi, institutionApi, localizer, environment.Site,
        demo ? (Func<TimeSpan, CancellationToken, Task>)((t, ct) => t == DesignViewModel.PublishedNoteTime ? Task.Delay(Timeout.Infinite, ct) : Task.Delay(t, ct)) : null);
    var designView = new DesignView(localizer, designVm, window.Window, OpenUrl);
    var customization = new CustomizationPage(localizer, profileVm, layoutView, designView, window.Window, OpenUrl);
    EditorBrand.Attach(institutionVm, editorVm);
    var channelActions = new ChannelActionsViewModel(shell, channelsApi);
    window.UseChannelActions(channelActions);
    brand.UseChannelActions(channelActions, environment.ShortLinkHost, url => new ShellBrowserLauncher().Open(new Uri(url)));
    var uploadDefaultsVm = new UploadDefaultsViewModel(shell, channelSettingsApi) { TagsApi = editServices.Edit as ITagsApi };
    var generalVm = new GeneralViewModel(shell, channelSettingsApi, uploadDefaultsVm);
    var teamVm = new TeamViewModel(shell, channelSettingsApi);
    var general = new StudioGeneralPage(localizer, generalVm, window.Window, () => window.ShowPage(StudioPages.Permissions), collaborations);
    var permissions = new StudioPermissionsPage(localizer, teamVm, window.Window, demo ? () => AlUmmahNow.App.Demo.DemoClock.Now : null);
    // The web's order (StudioPages.All): Dashboard, Upload, Videos, Live, Analytics, Reports, Comments, Playlists, Customization, Social, Site, desktop tools, General, Permissions, Brand, Settings.
    window.AddPage(StudioPages.Dashboard, localizer["studio.tab.dashboard"], "aun-go-home-symbolic", dashboard.Root);
    window.AddPage(StudioPages.Uploads, localizer["studio.tab.upload"], "aun-document-send-symbolic", uploads.Root);
    window.AddPage(StudioPages.Videos, localizer["studio.tab.videos"], "aun-view-list-symbolic", videos.Root);
    uploadsVm.OpenTerms = () => youtubeLinks.Open(youtubeLinks.Terms());
    var youtubePage = new YoutubeImportPage(localizer, youtubeVm, window.Window, youtubeLinks, () => window.ShowPage(StudioPages.Videos));
    window.AddPage(StudioPages.Live, localizer["studio.tab.live"], "aun-camera-video-symbolic", livePage.Root);
    window.AddPage(StudioPages.YoutubeImport, localizer["studio.tab.youtube"], "aun-folder-download-symbolic", youtubePage.Root);
    window.AddPage(StudioPages.Posts, localizer["studio.tab.posts"], "aun-mail-message-new-symbolic", posts.Root);
    window.AddPage(StudioPages.Duplicates, localizer["studio.tab.duplicates"], "aun-edit-copy-symbolic", duplicatesPage.Root);
    window.AddPage(StudioPages.Analytics, localizer["studio.tab.analytics"], "aun-power-profile-performance-symbolic", analytics.Root);
    window.AddPage(StudioPages.Reports, localizer["studio.tab.reports"], "aun-x-office-spreadsheet-symbolic", reports.Root);
    window.AddPage(StudioPages.Comments, localizer["studio.tab.comments"], "aun-mail-unread-symbolic", comments.Root);
    window.AddPage(StudioPages.Playlists, localizer["studio.tab.playlists"], "aun-view-list-bullet-symbolic", playlists.Root);
    window.AddPage(StudioPages.Customization, localizer["studio.tab.customization"], "aun-applications-graphics-symbolic", customization.Root);
    window.AddPage(StudioPages.Social, localizer["studio.tab.social"], "aun-emblem-shared-symbolic", social.Root);
    window.AddPage(StudioPages.Site, localizer["studio.tab.site"], "aun-web-browser-symbolic", site.Root);
    window.AddPage(StudioPages.Captions, localizer["studio.tab.captions"], "aun-media-view-subtitles-symbolic", captions.Root);
    window.AddPage(StudioPages.Encode, localizer["studio.tab.encode"], "aun-video-x-generic-symbolic", encodePage.Root);
    window.AddPage(StudioPages.Timeline, localizer["studio.tab.timeline"], "aun-edit-cut-symbolic", timeline.Root);
    window.AddPage(StudioPages.General, localizer["studio.tab.general"], "aun-preferences-system-symbolic", general.Root);
    window.AddPage(StudioPages.Permissions, localizer["studio.tab.permissions"], "aun-system-users-symbolic", permissions.Root);
    window.AddPage(StudioPages.Brand, localizer["studio.tab.brand"], "aun-applications-graphics-symbolic", brand.Root);
    async Task<string?> ChooseFolderAsync()
    {
        try
        {
            var dialog = Gtk.FileDialog.New();
            dialog.SetTitle(localizer["studio.upload.pickFolder"]);
            var folder = await dialog.SelectFolderAsync(window.Window);
            return folder?.GetPath();
        }
        catch (GLib.GException)
        {
            return null;
        }
    }

    bool IsBusy() => uploadsVm.IsWorking || encode.IsBusy || liveVm.DeviceProtected;
    var updateScene = UpdateScene.FromEnvironment(localizer, UpdateInstall.Deb, IsBusy);
    var updateStore = new UpdateStore(Path.Combine(stateDir, "updates.json"));
    var updates = updateScene?.Service ?? new UpdateService(
        new CoreUpdateChecker(tenant, "studio", "linux", version, userAgent, updateStore.Load().Core),
        updateStore, updateInstall, version, IsBusy, new DownloadPageDelivery(new ShellBrowserLauncher()));
    var updateViews = new UpdateViews(updates, new UpdateText(localizer, UpdateApp.Studio, updates), window.Window, UpdateText.Icon(UpdateApp.Studio), QuitStudio);
    window.UseUpdates(updateViews);
    var settingsPage = new SettingsPage(localizer, settings, settingsStore, shell, uploadsVm, ChooseFolderAsync, window.SignOut, updates.InstalledVersion, updateViews, telemetry);
    window.AddPage(StudioPages.Settings, localizer["studio.tab.settings"], "aun-emblem-system-symbolic", settingsPage.Root);
    window.UsePages(pages);
    window.SearchRequested += (_, q) => videos.SearchFor(q);

#if DEMO_HOOKS
    bool? titleInExport = null;
    async Task RunLivePlanAsync()
    {
        await LivePlanScenes.RunAsync(liveVm, scene, localizer.Language, liveVm.Now);
        if (scene == LivePlanScenes.Tags) livePage.ShowTags();
    }

    bool? playlistsScene = null;
    async Task RunPlaylistsSceneAsync() => playlistsScene = await playlists.RunSceneAsync(scene, demoPlaylists);
    async Task RunSharedAnalyticsAsync()
    {
        if (await CollaborationScenes.SharedAsync(collaborationsVm) is { } shared) OpenSharedAnalytics(shared);
    }
    bool? postsScene = null;
    async Task RunPostsSceneAsync() => postsScene = await posts.RunSceneAsync(scene);
    bool? profileScene = null;
    async Task RunProfileSceneAsync() => profileScene = await customization.RunSceneAsync(scene, DemoHooks.Thumbs, demoDesign);

    // Studio screens (E19): the scene's data actually rendered, not only the shell.
    bool SceneOk() => tabName switch
    {
        StudioPages.Dashboard => dashboardVm.HasLoaded && !dashboardVm.IsLoading,
        StudioPages.Live => scene switch
        {
            "live-team" => !liveVm.CanManage && liveVm.Streams.Count > 0,
            _ when StudioLiveViewModel.IsDeviceScene(scene) => liveVm.SceneFrame != null && livePage.DeviceFits,
            _ when LivePlanScenes.Is(scene) => LivePlanScenes.Ok(liveVm, scene),
            CollaborationScenes.Recording => CollaborationScenes.RecordingOk(liveVm) && livePage.CollaboratorsShown,
            _ when StudioLiveViewModel.IsWayScene(scene) => liveVm.WaySceneOk(scene) && livePage.DeviceFits,
            "live-onair" => liveVm.Phase == StudioGoLivePhase.Live && liveVm.IsSignalArriving && liveVm.StreamState?.BitrateKbps > 0
                && (!shell.Features.IsOn(UserFeatures.LiveChat) || (liveVm.Chat.IsVisible && liveVm.Chat.Messages.Count >= 3 && liveVm.Chat.PinnedMessage != null && liveVm.Chat.HeldMessages.Count >= 1)),
            _ => liveVm.Ingest != null && !liveVm.IsKeyRevealed && liveVm.Phase == StudioGoLivePhase.Ready
                && (!shell.Features.IsOn(UserFeatures.LiveChat) || (liveVm.Chat.IsVisible && liveVm.Chat.Messages.Count >= 3 && liveVm.Chat.PinnedMessage != null && liveVm.Chat.HeldMessages.Count >= 1)),
        },
        StudioPages.Posts => scene.Length == 0 ? postsVm.Items.Count > 0 : postsScene == true,
        StudioPages.Duplicates => DuplicatesScenes.Ok(duplicatesVm, scene.Length == 0 ? "duplicates" : scene),
        StudioPages.YoutubeImport => YoutubeImportScenes.Ok(youtubeVm, scene.Length == 0 ? "youtube" : scene) && (scene != "youtube-cancel" || youtubePage.CancelAsked),
        StudioPages.Captions => CaptionScenes.Ok(captionsVm, scene) && (scene != "captions-menu" || captions.MenuShown) && (scene != "captions-delete" || captions.DeleteAsked),
        StudioPages.Analytics => scene == CollaborationScenes.Analytics ? CollaborationScenes.AnalyticsOk(analyticsVm) : scene == "analytics-video" ? analyticsVm.IsViewingVideo && analyticsVm.VideoAnalytics != null && analyticsVm.VideoRetention != null : !analyticsVm.IsLoading,
        StudioPages.Reports => scene == "reports-video" ? insightsVm.Retention != null : insightsVm.Summary != null,
        StudioPages.Comments => comments.IsSettled && commentsVm.Items.Count > 0 && (scene switch
        {
            "comments-held" => commentsVm.Tab == StudioCommentTab.Held,
            "comments-changed" => commentsVm.NoticeKey == "studio.comments.textChanged",
            "comments-removed" => commentsVm.Tab == StudioCommentTab.Removed,
            "comments-reply" => commentsVm.ReplyingTo != null && commentsVm.ReplyText.Length > 0,
            "comments-too-often" => commentsVm.ReplyProblem == SendPause.TextKey && commentsVm.ReplyText.Length > 0,
            "comments-bulk" => commentsVm.Selected.Count == 2,
            "comments-filtered" => commentsVm.Target != null,
            "comments-blocks" => comments.BlocksShown && commentsVm.Blocks?.Count > 0 && comments.BlocksFit,
            "comments-menu-own" or "comments-menu-other" => comments.MenuShown,
            _ => commentsVm.Tab == StudioCommentTab.Inbox,
        }),
        StudioPages.Site => site.IsSettled && SiteScenes.Ok(siteVm, scene),
        StudioPages.Playlists => scene.Length == 0 ? playlistsVm.Items.Count > 0 : playlistsScene == true,
        StudioPages.Videos when CollaborationScenes.IsField(scene) || CollaborationScenes.IsTab(scene) => videos.CollaborationSceneOk(scene),
        StudioPages.General => general.IsSettled && (scene != CollaborationScenes.General || collaborationsVm.ShowsSettings) && SettingsScenes.GeneralOk(generalVm, scene.Length == 0 ? null : scene),
        StudioPages.Permissions => permissions.IsSettled && SettingsScenes.PermissionsOk(teamVm, scene.Length == 0 ? null : scene),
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
        StudioPages.Social => social.IsSettled && SocialScenes.Ok(socialVm, scene),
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
    void SyncLiveActive()
    {
        youtubeVm.SetActive(pages.Current == StudioPages.YoutubeImport);
        var onLive = pages.Current == StudioPages.Live;
        liveVm.IsTabSelected = onLive;
        liveVm.IsPageActive = onLive && (!window.Window.GetMapped() || window.Window.IsActive);
    }
    pages.Changed += (_, _) => SyncLiveActive();
    // Pending domains are checked again only while Site is on screen.
    pages.Changed += (_, _) => siteVm.IsShown = pages.Current == StudioPages.Site;
    siteVm.IsShown = pages.Current == StudioPages.Site;
    var keepCurrent = new KeepCurrent(pages, dashboardVm, videosVm, uploadsVm, () => window.Window.GetMapped());
    window.Window.Present();
    SyncLiveActive();
    // Features are re-read when Studio comes back to the foreground (at most once a minute).
    window.Window.OnNotify += (sender, e) =>
    {
        if (e.Pspec.GetName() == "is-active")
        {
            SyncLiveActive();
            if (!window.Window.IsActive) return;
            _ = shell.RefreshFeaturesAsync();
            uploadsVm.CameBack();
            keepCurrent.CameBack();
        }
    };

    GLib.Functions.TimeoutAdd(0, 300, () =>
    {
        uploadsVm.Tick();
        encodePage.Tick();
        liveVm.Tick();
        keepCurrent.Tick();
        return true;
    });
    var closing = new CancellationTokenSource();
    _ = updates.RunAsync(closing.Token);
    app.OnShutdown += (_, _) =>
    {
        closing.Cancel();
        timeline.Dispose();
        duplicatesVm.Dispose();
        serverProjectVm.Dispose();
        liveVm.ClearCopiedSecret();
        uploadsVm.Dispose();
    };

    _ = shell.InitializeAsync();
    // CI screenshots: stage a folder on the Upload page.
    if (DemoHooks.StageDir is { Length: > 0 } stageDir) uploadsVm.AddFolder(stageDir, recursive: false);

#if DEMO_HOOKS
    EncodeJob? automationJob = null;
    if (automation.StartsWith("encode:", StringComparison.Ordinal))
    {
        var source = automation.Substring(7);
        automationJob = encode.Add(new EncodeRequest(source, source + ".out.mp4", EncodePreset.Lecture));
    }
#endif

    if (updateScene != null)
    {
        GLib.Functions.TimeoutAdd(0, 6000, () =>
        {
            if (updateScene.IsInSettings) window.ShowPage(StudioPages.Settings);
            _ = updateScene.ActAsync(updateViews);
            return false;
        });
    }

#if DEMO_HOOKS
    // Again and again: the page grows as it loads and as its scene plays
    if (DemoHooks.PageEnd)
    {
        GLib.Functions.TimeoutAdd(0, 300, () =>
        {
            Gtk.ScrolledWindow? page = null;
            void Find(Gtk.Widget widget)
            {
                if (!widget.GetMapped()) return;
                if (widget is Gtk.ScrolledWindow s && (page == null || s.GetWidth() * s.GetHeight() > page.GetWidth() * page.GetHeight())) page = s;
                for (var child = widget.GetFirstChild(); child != null; child = child.GetNextSibling()) Find(child);
            }

            Find(window.Window);
            if (page?.GetVadjustment() is { } v) v.SetValue(v.GetUpper() - v.GetPageSize());
            return true;
        });
    }

    if (scene.Length > 0)
    {
        GLib.Functions.TimeoutAdd(0, 4000, () =>
        {
            if (scene == "accounts") window.OpenAccountMenu();
            else if (scene == "channels") window.OpenChannelPicker();
            else if (scene == "channels-long")
            {
                // Acting as the channel with the longest name: on the button, and in its row beside the tick
                shell.SelectChannel(shell.Channels.OrderByDescending(c => c.Name.Length).First());
                GLib.Functions.TimeoutAdd(0, 1500, () =>
                {
                    window.OpenChannelPicker();
                    return false;
                });
            }
            else if (scene == "notifications-open") window.OpenNotifications();
            else if (scene.StartsWith("captions", StringComparison.Ordinal)) captions.RunScene(scene);
            else if (scene.StartsWith("comments-", StringComparison.Ordinal)) _ = comments.RunSceneAsync(scene);
            else if (scene.StartsWith("playlists", StringComparison.Ordinal)) _ = RunPlaylistsSceneAsync();
            else if (SettingsScenes.Is(scene)) _ = RunSettingsSceneAsync();
            else if (scene == "analytics-video" && analyticsVm.TopContent.FirstOrDefault() is { } topContent) _ = analyticsVm.OpenVideoAsync(topContent.VideoId, topContent.TitleFor(localizer.Language));
            else if (scene.StartsWith("posts", StringComparison.Ordinal)) _ = RunPostsSceneAsync();
            else if (DuplicatesScenes.Is(scene)) _ = DuplicatesScenes.RunAsync(duplicatesVm, demoDuplicates, scene);
            else if (SocialScenes.Is(scene))
            {
                _ = RunSocialSceneAsync();
                async Task RunSocialSceneAsync()
                {
                    // The page has its accounts first, as a person would see it before they act
                    for (var i = 0; i < 100 && (socialVm.IsLoading || socialVm.Accounts.Count == 0); i++) await Task.Delay(100);
                    await SocialScenes.RunAsync(socialVm, scene, localizer.Language);
                    await Task.Delay(400);
                    social.ScrollTo(SocialScenes.Section(scene));
                }
            }
            else if (scene == "reports-save-failed") reports.RunSaveFailedScene();
            else if (scene == "reports-video" && insightsVm.VideoStats.FirstOrDefault() is { } top) insightsVm.VideoId = top.VideoId;
            else if (tabName == StudioPages.Customization) _ = RunProfileSceneAsync();
            else if (scene == "brand-team" && shell.Channels.FirstOrDefault(c => c.Role != ChannelRole.Owner) is { } managed) institutionVm.Switch(managed);
            else if (scene == "brand-save-failed") _ = RunBrandSaveSceneAsync();
            else if (scene == "channel-create") _ = brand.CreateAsync();
            else if (scene == "channel-leave" && shell.Channels.FirstOrDefault(c => c.Role != ChannelRole.Owner) is { } helped)
            {
                institutionVm.Switch(helped);
                _ = channelActions.LeaveAsync();
            }
            else if (scene == "nochannel") { }
            else if (StudioLiveViewModel.IsDeviceScene(scene)) liveVm.ShowDeviceScene(scene, localizer);
            else if (StudioLiveViewModel.IsWayScene(scene)) _ = livePage.RunWaySceneAsync(scene, id => demoLiveServices?.SimulateEncoderOnAir(id, oldObs: true));
            else if (LivePlanScenes.Is(scene)) _ = RunLivePlanAsync();
            else if (scene == CollaborationScenes.Recording) _ = livePage.RunRecordingSceneAsync();
            else if (scene == CollaborationScenes.Analytics) _ = RunSharedAnalyticsAsync();
            else if (scene == CollaborationScenes.General) general.ScrollTo("collaborations");
            else if (scene == "live-team" && shell.Channels.FirstOrDefault(c => c.Role != ChannelRole.Owner && c.Can("live.moderate")) is { } liveManaged) shell.SelectChannel(liveManaged);
            else if (scene == "live-onair")
            {
                demoLiveServices?.SimulateEncoderOnAir(oldObs: true);
                _ = liveVm.RefreshHealthAsync();
            }
            // The uploads card fits under the drop zone, so the page stays at the top: the frame shows the whole page head.
            else if (scene == "preencode") uploadsVm.Start();
            else if (UploadPage.IsUploadScene(scene)) _ = uploads.RunUploadSceneAsync(scene);
            else if (scene == "signout") window.AskSignOut();
            else if (scene == "searchfocus") window.FocusSearch();
            else if (scene is "schedulepick" or "schedulesoon" or "schedulesoonpick" || (scene == "scheduled" && pages.Current == StudioPages.Uploads)) uploads.RunScene(scene);
            else if (scene == "active") AlUmmahNow.Studio.Demo.DemoEncodeBackend.Seed(encode, Path.GetTempPath());
            // The demo's second channel has no videos: the Videos empty state.
            else if (scene == "emptychannel") shell.SelectChannel(shell.Channels.ElementAtOrDefault(1));
            else if (SiteScenes.Is(scene))
            {
                _ = RunSiteSceneAsync();
                async Task RunSiteSceneAsync()
                {
                    // The site, its pages and (Domains) its own domains are read first
                    for (var i = 0; i < 100 && (siteVm.IsLoading || !siteVm.HasSite || !siteVm.PagesLoaded || (scene == "site-domains" && siteVm.Domains == null)); i++) await Task.Delay(100);
                    await SiteScenes.RunAsync(siteVm, scene, localizer.Language);
                    await Task.Delay(400);
                    if (SiteScenes.Section(scene) is { } section) site.ScrollTo(section);
                }
            }
            else if (scene is "editor" or "editor-titles" or "editor-save-failed") _ = RunEditorSceneAsync();
            else if (ServerProjectScenes.Is(scene)) _ = ServerProjectScenes.RunAsync(serverProjectVm, scene);
            else if (YoutubeImportScenes.Is(scene)) _ = RunYoutubeSceneAsync();
            else if (scene is not ("dashboard-welcome" or "dashboard-invite")) videos.RunScene(scene);
            return false;
        });
    }

    // Move from YouTube: where the demo import stands, then what the creator does on the page.
    async Task RunYoutubeSceneAsync()
    {
        await YoutubeImportScenes.RunAsync(youtubeVm, demoYoutube!, scene, Path.Combine(Path.GetTempPath(), "aun-demo-takeout-" + localizer.Language));
        youtubePage.RunScene(scene);
    }

    // CI: a Settings scene once its page has loaded, then the section it shows scrolled into view.
    async Task RunSettingsSceneAsync()
    {
        for (var i = 0; i < 50 && (generalVm.IsLoading || teamVm.IsLoading || (SettingsScenes.PageOf(scene) == StudioPages.General && !uploadDefaultsVm.Loaded)); i++) await Task.Delay(100);
        await SettingsScenes.RunAsync(generalVm, teamVm, scene);
        if (SettingsScenes.Section(scene) is { } section) general.ScrollTo(section);
    }

    // CI: a shared file for a place that has no path on this computer, as a phone or a server in the file dialog.
    async Task RunBrandSaveSceneAsync()
    {
        for (var i = 0; i < 100 && institutionVm.Library is not { Assets.Count: > 0 }; i++) await Task.Delay(100);
        await institutionVm.DownloadAssetAsync(institutionVm.Library!.Assets[0], () => throw new IOException("not a place with a path"));
    }

    // CI: the editor scene, then (AUN_EXPORT_TO) a real export of the cut timeline through GES. With titles, the
    // exported picture is checked where the lower third's box should be.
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
                // The box where the lower third is, and none at the same place before it comes in; each picture must
                // be the frame asked for (#135: a frame left from before the seek showed no title).
                var drawn = await CheckAsync(exported, EditorScenes.PreviewMs, ".frame.png", ExportCheck.TitleDrawn);
                var absent = await CheckAsync(exported, EditorScenes.BeforeTitlesMs, ".before.png", ExportCheck.TitleAbsent);
                titleInExport = drawn && absent;
            }
            catch (Exception ex)
            {
                Log.For("automation").Error("title check failed", ex);
                titleInExport = false;
            }
        }
    }

    async Task<bool> CheckAsync(string exported, long ms, string keepAs, ExportFrameCheck check)
    {
        var s = editorVm.Settings;
        var (frame, frameMs) = await TimelinePage.FrameOfAsync(exported, editorVm.Timeline.DurationMs, ms, s.Width, s.Height);
        // The checked picture, kept beside the export for the CI artifact.
        File.Copy(frame, Path.ChangeExtension(exported, keepAs), overwrite: true);
        using var picture = new Cairo.ImageSurface(frame);
        var seen = check(editorVm, (x, y) => Pixel(picture, x, y), out var detail);
        var timed = ExportCheck.FrameIsAt(ms, frameMs);
        Log.For("automation").Info($"TITLE CHECK at {ms} ms (frame at {frameMs} ms): {detail}{(timed ? "" : "; WRONG FRAME")}");
        return seen && timed;
    }

    static (byte R, byte G, byte B) Pixel(Cairo.ImageSurface surface, int x, int y)
    {
        surface.Flush();
        var data = surface.GetData();
        var i = (Math.Clamp(y, 0, surface.Height - 1) * surface.Stride) + (Math.Clamp(x, 0, surface.Width - 1) * 4);
        // ARGB32 in native (little-endian) order: B, G, R, A.
        return (data[i + 2], data[i + 1], data[i]);
    }

    if (exitAfter > 0)
    {
        GLib.Functions.TimeoutAdd(0, (uint)exitAfter * 1000, () =>
        {
            var items = uploadsVm.Items;
            var uploadsDone = items.Count > 0 && items.All(i => i.Phase == UploadPhase.Done);
            var encoded = automationJob == null || automationJob.Status == EncodeStatus.Completed;
            var preEncoded = items.Select(i => preEncoder.StatusOf(i.Id)?.Outcome).FirstOrDefault(o => o != null);
            var pass = automation.StartsWith("encode:", StringComparison.Ordinal) ? encoded
                : automation == "shell" ? (scene == "nochannel" ? shell.State == ShellState.NoChannel : shell.State == ShellState.Ready && shell.ActiveChannel != null)
                : automation == "export" ? editorVm.ExportedPath is { } exported && new FileInfo(exported).Length > 0
                : automation == "preencode" ? preEncoded == RenditionOutcomeKind.Ready
                : uploadsDone || tabName != "uploads";
            // The screen of an unsupported version is in place of the sidebar
            pass = pass && uploads.ScheduleIs(scene) && (updateViews.IsForced || scene == "nochannel" || (window.RailIsCentered && window.RailFollowsWidth)) && (scene != "searchfocus" || window.SearchHasFocus) && (!scene.StartsWith("deleted", StringComparison.Ordinal) || videos.DeletedIsShown)
                // Every page of the list as you scroll (0.1.7 stopped at 30 of the owner's 73), as many as its pill counts
                && (scene != "allvideos" || videos.ListIsWhole)
                // Re-upload: the review, and "Find file" with the video's file found by name
                && (scene is not ("channels" or "channels-long") || window.IdentityNamesAreWhole)
                && (scene != "notifications-badge" || window.NotificationsVisible)
                && (scene != "notifications-open" || window.NotificationsInboxLoaded)
                && (!scene.StartsWith("reupload-", StringComparison.Ordinal) || (scene == "reupload-review" ? videos.ReviewShown : videos.FindShown))
                // The filter bar: three chips set, with videos left to show
                && (scene != "filters-three" || (videos.ChipCount == 3 && videos.BarIsOneLine))
                // The editor's captions: both tracks of a language and an import waiting, scrolled into view
                && (scene != "subtitle-tracks" || videos.Editor?.SubtitleTracksShown == true)
                // The editor's tags: what was found in the video, scrolled into view
                && (!AlUmmahNow.Studio.Demo.TagScenes.IsEditor(scene) || videos.Editor?.TagsShown == true)
                // A title over the cap says so beside its field
                && (scene is not ("title-edit-over" or "title-editor-over") || videos.TitleProblemShown);
            // Settings pinned at the bottom of the sidebar, every page above it and reachable (0.1.7: pages under Settings)
            var sidebarProblem = window.SidebarProblem();
            pass = pass && (scene != "sidebar" || sidebarProblem.Length == 0);
            var sceneOk = SceneOk();
            pass = pass && sceneOk;
            var updateWrong = updateScene?.Wrong(updateViews);
            pass = pass && updateWrong == null;
            // No icon on screen is the theme's "image missing" page (the likes heart was, pale in light mode).
            var missingIcons = AlUmmahNow.Updates.Views.Icons.Missing(window.Window);
            pass = pass && missingIcons.Length == 0;
            // Nothing to read or press lies under a scroll bar
            var underBar = AlUmmahNow.Updates.Views.ScrollRoom.Covered(window.Window, window.Menu);
            pass = pass && underBar.Length == 0;
            if (updateScene != null) Log.For("automation").Info($"UPDATE {updateScene.Name} {updateWrong ?? "ok"}");
            Log.For("automation").Info($"AUTOMATION {tabName} page={pages.Current} upload={pages.IsVisible(StudioPages.Uploads)} analytics={pages.IsVisible(StudioPages.Analytics)} bulkSchedule={uploadsVm.BulkScheduleOn} live={pages.IsVisible(StudioPages.Live)} youtube={pages.IsVisible(StudioPages.YoutubeImport)} duplicates={pages.IsVisible(StudioPages.Duplicates)} ytStep={youtubeVm.Step} scene={scene} sceneOk={sceneOk} titles={editorVm.Titles.Count} titleInExport={titleInExport} shell={shell.State} channel={shell.ActiveChannel?.Id} accounts={shell.AccountList.Count} uploads={items.Count} uploadsDone={uploadsDone} encode={automationJob?.Status} encoder={automationJob?.UsedEncoder?.Name} error={automationJob?.Error} schedule={uploads.ScheduleIs(scene)} everyText={uploads.ScheduleEveryText} searchFocused={window.SearchHasFocus} fieldFocused={window.FieldHasFocus} rail={window.IsRail} railCentered={window.RailIsCentered} videoStatus={StudioContent.Wire(videosVm.Status)} videos={videosVm.Items.Count}/{videosVm.CountOf(videosVm.Status)} hasMore={videosVm.HasMore} chips={videos.ChipCount} barOneLine={videos.BarIsOneLine} sidebar='{sidebarProblem}' missingIcons='{missingIcons}' underBar='{underBar}' RESULT {(pass ? "PASS" : "FAIL")}");
            exitCode = pass ? 0 : 3;
            app.Quit();
            return false;
        });
    }
#endif
};

var rc = app.RunWithSynchronizationContext(null);
return rc != 0 ? rc : exitCode;
