using System;
using System.Linq;
using System.Threading.Tasks;
using AlUmmahNow.App.Live;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.Services;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.CoreBridge;

namespace AlUmmahNow.App.Demo
{
    /// <summary>
    /// Every environment variable that scripts an app for CI scenarios and review frames (AUN_DEMO, AUN_AUTOMATION, a
    /// canned catalog and sign-in, ...), and the only place that reads them. A release has none of it: the build constant
    /// <c>DEMO_HOOKS</c> is set by every build but the release workflow's (Directory.Build.props), and without it each
    /// member below is its neutral value and the names are not in the assembly (scripts/no-test-hooks.mjs checks the
    /// artifacts). Only <c>AUN_ENV</c>, which the README tells pre-release testers to set, is read where it is used.
    /// </summary>
    public static class DemoHooks
    {
#if DEMO_HOOKS
        private static string? V(string name) => Environment.GetEnvironmentVariable(name);

        public static bool Demo => V("AUN_DEMO") == "1";
        public static string Automation => V("AUN_AUTOMATION") ?? "";

        /// <summary>
        /// The subtitle font's scenes (<c>caption-…</c>): an Arabic line on two rows in either font, a verse, and English,
        /// with the vowel marks font chosen in all but <c>caption-usual</c> and <c>caption-font-menu</c>.
        /// </summary>
        public static bool IsCaptionScene => Automation.StartsWith("caption-", StringComparison.Ordinal);
        public static string Tab => V("AUN_TAB") ?? "dashboard";
        public static string Scene => V("AUN_SCENE") ?? "";
        public static int ExitAfter => int.TryParse(V("AUN_EXIT_AFTER"), out var s) ? s : 0;
        public static string? Result => V("AUN_RESULT");
        public static string? Theme => V("AUN_THEME");
        public static string? Language => V("AUN_LANG");
        public static string? WindowSize => V("AUN_WINDOW_SIZE");

        /// <summary>CI, Studio: the frame shows the end of the page, where its Save is.</summary>
        public static bool PageEnd => V("AUN_PAGE_END") == "1";

        /// <summary>CI: the display's work area in effective pixels ("WIDTHxHEIGHT"), as a scaled laptop has it (1366x768 at 150%: 911x480).</summary>
        public static string? WorkArea => V("AUN_WORK_AREA");
        public static bool SimulateUploads => V("AUN_SIMULATE_UPLOADS") == "1";
        public static bool StoreShot => V("AUN_STORE_SHOT") == "1";
        public static string? StageDir => V("AUN_STAGE_DIR");
        public static string? WatchDir => V("AUN_WATCH_DIR");
        public static string? EndFile => V("AUN_END_FILE");
        public static bool DiagnosticsOn => V("AUN_DEMO_DIAGNOSTICS") == "on";
        public static string? FeaturesOff => V("AUN_DEMO_FEATURES_OFF");
        /// <summary>CI: <c>owner</c> serves the owner's production shape (a super admin on Unlimited, 73 videos).</summary>
        public static string? DemoChannel => V("AUN_DEMO_CHANNEL");

        /// <summary>CI: GET /api/me/features answers this many milliseconds late, as production does after the window is up.</summary>
        public static int FeaturesDelay => int.TryParse(V("AUN_DEMO_FEATURES_DELAY"), out var ms) && ms > 0 ? ms : 0;
        public static string? Thumbs => V("AUN_DEMO_THUMBS");
        public static string? Today => V("AUN_DEMO_TODAY");
        public static string? Stream => V("AUN_DEMO_STREAM");
        public static string? Role => V("AUN_DEMO_ROLE");
        public static string? Hello => V("AUN_DEMO_HELLO");
        public static string? FixtureMedia => V("AUN_FIXTURE_MEDIA");
        public static string? UpdateScene => V("AUN_DEMO_UPDATE");
        public static string? UpdateAnswer => V("AUN_DEMO_UPDATE_ANSWER");
        public static bool ExpectNoCaption => V("AUN_EXPECT_CAPTION") == "0";
        /// <summary>CI holds the first video open this long, as a busy media stack did, to show and check a slow start.</summary>
        public static int SlowOpenMs => int.TryParse(V("AUN_DEMO_SLOW_OPEN"), out var ms) && ms > 0 ? ms : 0;
        public static bool ExpectHighContrast => V("AUN_EXPECT_HIGH_CONTRAST") == "1";

        /// <summary>Studio: a folder of real whisper models for on-device transcription in CI.</summary>
        public static string? ModelsDir => V("AUN_MODELS_DIR");

        /// <summary>Studio: a demo pre-encode runs on the real encoders and Core packaging (CI).</summary>
        public static bool RealMedia => V("AUN_REAL_MEDIA") == "1";

        /// <summary>Studio: the editor scene's source videos, separated by "|".</summary>
        public static string? EditorFiles => V("AUN_EDITOR_FILES");

        /// <summary>CI: the folder "Find file" and "Scan folder to upload again" search (the reupload scenes).</summary>
        public static string? ReuploadDir => V("AUN_REUPLOAD_DIR");

        /// <summary>Studio: the editor scene exports its cut to this file.</summary>
        public static string? ExportTo => V("AUN_EXPORT_TO");

        /// <summary>Windows Studio's desktop widgets in a demo: the file of what is on the desktop (none: only in memory).</summary>
        public static string? WidgetBoard => V("AUN_DEMO_WIDGET_BOARD");

        /// <summary>CI: what goes wrong with the widgets' figures (Studio's DemoWidgets).</summary>
        public static string? WidgetState => V("AUN_DEMO_WIDGET_STATE");

        /// <summary>CI: other monitors for the widgets than there are (Studio's DemoWidgets.Screens).</summary>
        public static string? WidgetScreens => V("AUN_DEMO_WIDGET_SCREENS");

        /// <summary>CI: the account has several channels with figures of their own.</summary>
        public static bool WidgetChannels => V("AUN_DEMO_WIDGET_CHANNELS") == "1";

        /// <summary>The canned catalog of review frames, or null in a normal launch.</summary>
        public static ICatalogClient? Catalog(string language) => Demo ? new DemoCatalogClient(Thumbs, language) : null;

        public static IDiscoveryHomeClient? RankedHome(ICatalogClient catalog) =>
            Demo && (Automation is "ranked-home" or "home-live") ? new DemoDiscoveryHomeClient(catalog) : null;

        public static IViewerSearchClient? ViewerSearch() => Demo ? new DemoViewerSearchClient(Thumbs, Language, Automation == "channel-home-live", Automation) : null;
        public static IEventsClient? ViewerEvents(bool arabic) => Demo ? new DemoViewerEventsClient(arabic) : null;

        /// <summary>CI's watch scenario plays a local fixture, never a remote stream.</summary>
        public static ICatalogClient WithFixtureMedia(ICatalogClient catalog) =>
            FixtureMedia is { Length: > 0 } folder ? new FixtureMediaCatalog(catalog, folder) : catalog;

        /// <summary>The fake sign-in of review frames, or null in a normal launch.</summary>
        public static IAuthSession? Auth() => V("AUN_DEMO_AUTH") is { Length: > 0 } mode ? new DemoAuthSession(mode == "waiting", Automation != "accounts-menu" ? new string[0] : Language == "ar" ? new[] { "مريم الخطيب", "يوسف الحسن" } : new[] { "Maryam Al-Khatib", "Yusuf Al-Hasan" }) : null;

        /// <summary>The fixture live streams of review frames, or null in a normal launch.</summary>
        public static ILiveClient? Live(string language) =>
            V("AUN_DEMO_LIVE") is "1" or "off" ? new DemoLiveClient(FixtureMedia, language, V("AUN_DEMO_LIVE") == "off", V("AUN_DEMO_REMIND") == "fail", Automation == "explore" ? Thumbs : null, Thumbs, Automation) : null;

        /// <summary>The page of a channel's scene (<c>channel-live</c>, <c>channel-home-live</c>, ...); null when it is none of these.</summary>
        public static Route? ChannelRoute(string automation) => !Demo ? null : automation switch
        {
            "channel-live" => new Route.Channel("demo-channel", "videos"),
            "channel-live-tab" or "channel-upcoming" => new Route.Channel("demo-channel", "live"),
            "channel-no-live" => new Route.Channel("demo-channel", "videos"),
            "channel-home-live" => new Route.Channel("demo-channel", "home"),
            _ => null,
        };

        /// <summary>Whether a channel's scene shows what it is for; null when it is none of these.</summary>
        public static bool? ChannelPassed(string automation, ViewerBrowsePageViewModel? page) => ChannelRoute(automation) == null ? null
            : page is { Live: { IsReady: true, HasFailed: false } live } && page.Rows.Count + page.LiveGroups.Count > 0 && automation switch
            {
                "channel-live" => page.LiveNow.Count == 1 && page.Tabs.Any(tab => tab.Id == "live"),
                "channel-live-tab" => page.LiveNow.Count == 0 && page.LiveGroups.Count == 3,
                "channel-upcoming" => page.LiveGroups.Count == 1 && live.Coming.Count == 2,
                "channel-no-live" => page.LiveNow.Count == 0 && page.Tabs.All(tab => tab.Id != "live"),
                _ => page.LiveNow.Count == 0 && live.OnAir.Count == 1 && page.Rows.Any(row => row.Live is { IsOnAir: true }) && page.Rows.Any(row => row.Item?.Type == "post"),
            };

        /// <summary>The Subscriptions pages' scenes (<see cref="DemoSubscriptions"/>).</summary>
        public static bool IsSubscriptionsScene => Demo && DemoSubscriptions.IsScene(Automation);

        public static Task OpenSubscriptionsAsync(ViewerSubscriptionsViewModel subscriptions, Navigator navigator) =>
            DemoSubscriptions.OpenAsync(Automation, subscriptions, navigator);

        public static bool? SubscriptionsPassed(ViewerSubscriptionsViewModel? subscriptions, Navigator navigator) =>
            Demo ? DemoSubscriptions.Passed(Automation, subscriptions, navigator) : null;

        /// <summary>The page of a scene with several channels on a video; null when it is none of these.</summary>
        public static Route? CollaborationRoute(string automation, string shorts, bool arabic) => DemoCollaborations.RouteOf(automation, shorts, arabic);

        /// <summary>The scene opens the list of a video's channels.</summary>
        public static bool OpensChannelList(string automation) => DemoCollaborations.OpensList(automation);

        /// <summary>Whether such a scene shows what it is for; null when it is none of these.</summary>
        public static bool? CollaborationPassed(string automation, Credits.CreditedChannelsViewModel? credit, bool isListOpen) => DemoCollaborations.Passed(automation, credit, isListOpen);

        /// <summary>Whether Home's row of Shorts is as its scene has it; null when the scene is about something else.</summary>
        public static bool? HomeShortsPassed(string automation, HomeShortsViewModel shorts) => !Demo ? null : automation switch
        {
            "home" => shorts.Cards.Count == HomeShortsViewModel.Most,
            "shorts-few" or "shorts-failed" => !shorts.IsVisible,
            "shorts-loading" => shorts.IsLoading,
            _ => null,
        };

        /// <summary>Whether the menu's Shorts opened as its scene has it: the newest, with nothing behind; null in another scene.</summary>
        public static bool? ShortsMenuPassed(string automation, Navigator navigator) => !Demo ? null : automation switch
        {
            "shorts-menu" => !navigator.CanGoBack && navigator.Current is Route.PlaybackQueue { IsShorts: true, Index: 0, Items: { Count: > 1 } },
            "shorts-menu-failed" => !navigator.CanGoBack && navigator.Current is Route.NewestShorts,
            _ => null,
        };

        /// <summary>The Short a scene opens in the tall player, or its page of blocked channels; null when it is none of these.</summary>
        public static Route? ShortsRoute(string automation, string shorts, string playlist, string language) =>
            Demo ? BlocksAutomation.RouteOf(automation) ?? ShortsAutomation.RouteOf(automation, shorts, playlist, language) : null;

        /// <summary>The scene ends with a Short that plays.</summary>
        public static bool PlaysShort(string automation) => Demo && (ShortsAutomation.Plays(automation) || BlocksAutomation.Plays(automation));

        /// <summary>The blocked channels of review frames, or null in a normal launch.</summary>
        public static IViewerBlocksClient? ViewerBlocks(AppSettings settings) => Demo ? BlocksAutomation.Client(Automation, Thumbs, settings) : null;

        /// <summary>What a scene of blocked channels does in the window, once its page is there.</summary>
        public static Task BlocksActAsync(string automation, AuthViewModel auth, IBlocksStage stage) =>
            Demo ? BlocksAutomation.ActAsync(automation, auth, stage) : Task.CompletedTask;

        /// <summary>Whether such a scene shows what it is for; null when it is none of these.</summary>
        public static bool? BlocksPassed(string automation, Navigator navigator, IBlocksStage stage) =>
            Demo ? BlocksAutomation.Passed(automation, navigator, stage) : null;

        /// <summary>What the scene does in the window, once its page is there.</summary>
        public static Task ShortsActAsync(string automation, HomeShortsViewModel shorts, Navigator navigator, IShortsStage stage) =>
            Demo ? ShortsAutomation.ActAsync(automation, shorts, navigator, stage) : Task.CompletedTask;

        /// <summary>Whether the tall player, or the page that was come back to, is as its scene has it; null in another scene.</summary>
        public static bool? TallPlayerPassed(string automation, Navigator navigator, IShortsStage stage, WatchViewModel? watch) =>
            Demo ? ShortsAutomation.Passed(automation, navigator, stage, watch) : null;

        /// <summary>The demo viewer library (Watch later + personal playlists) for review frames, or null in a normal launch.</summary>
        public static DemoViewerLibraryApi? ViewerLibrary(string language)
        {
            if (!Demo) return null;
            var off = (FeaturesOff ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
            var duplicatesOff = false;
            foreach (var k in off)
            {
                if (string.Equals(k.Trim(), "duplicates", StringComparison.Ordinal)) duplicatesOff = true;
            }
            return new DemoViewerLibraryApi(Thumbs, language, featureOn: !duplicatesOff);
        }

        /// <summary>Whether a CI scenario that waits for the script's file still waits.</summary>
        public static Func<bool> EndWaits() => AutomationEnd.FromEnvironment().Waits;

        public static Route? LiveRoute(string automation) => LiveAutomation.RouteOf(automation);

        public static Task LiveActAsync(string automation, Func<LiveWatchViewModel?> page, AuthViewModel auth) => LiveAutomation.ActAsync(automation, page, auth);

        public static bool? LivePassed(string automation, LiveListViewModel list, LiveWatchViewModel? page, AuthViewModel auth, double furthest) =>
            LiveAutomation.Passed(automation, list, page, auth, furthest);
#else
        public static bool Demo => false;
        public static string Automation => "";
        public static bool IsCaptionScene => false;
        public static string Tab => "dashboard";
        public static string Scene => "";
        public static int ExitAfter => 0;
        public static string? Result => null;
        public static bool PageEnd => false;
        public static string? Theme => null;
        public static string? Language => null;
        public static string? WindowSize => null;
        public static string? WorkArea => null;
        public static bool SimulateUploads => false;
        public static bool StoreShot => false;
        public static string? StageDir => null;
        public static string? WatchDir => null;
        public static string? EndFile => null;
        public static bool DiagnosticsOn => false;
        public static string? FeaturesOff => null;
        public static string? DemoChannel => null;
        public static int FeaturesDelay => 0;
        public static string? Thumbs => null;
        public static string? Today => null;
        public static string? Stream => null;
        public static string? Role => null;
        public static string? Hello => null;
        public static string? FixtureMedia => null;
        public static string? UpdateScene => null;
        public static string? UpdateAnswer => null;
        public static bool ExpectNoCaption => false;
        public static int SlowOpenMs => 0;
        public static bool ExpectHighContrast => false;
        public static string? ModelsDir => null;
        public static bool RealMedia => false;
        public static string? EditorFiles => null;
        public static string? ReuploadDir => null;
        public static string? ExportTo => null;
        public static string? WidgetBoard => null;
        public static string? WidgetState => null;
        public static string? WidgetScreens => null;

        public static ICatalogClient? Catalog(string language) => null;
        public static IDiscoveryHomeClient? RankedHome(ICatalogClient catalog) => null;
        public static IViewerSearchClient? ViewerSearch() => null;
        public static IEventsClient? ViewerEvents(bool arabic) => null;
        public static ICatalogClient WithFixtureMedia(ICatalogClient catalog) => catalog;
        public static IAuthSession? Auth() => null;
        public static ILiveClient? Live(string language) => null;
        public static FailClosedViewerLibraryApi? ViewerLibrary(string language) => null;
        public static Func<bool> EndWaits() => () => false;
        public static Route? ChannelRoute(string automation) => null;
        public static bool? ChannelPassed(string automation, ViewerBrowsePageViewModel? page) => null;
        public static bool IsSubscriptionsScene => false;
        public static Task OpenSubscriptionsAsync(ViewerSubscriptionsViewModel subscriptions, Navigator navigator) => Task.CompletedTask;
        public static bool? SubscriptionsPassed(ViewerSubscriptionsViewModel? subscriptions, Navigator navigator) => null;
        public static Route? LiveRoute(string automation) => null;
        public static bool? HomeShortsPassed(string automation, HomeShortsViewModel shorts) => null;
        public static bool? ShortsMenuPassed(string automation, Navigator navigator) => null;
        public static Route? ShortsRoute(string automation, string shorts, string playlist, string language) => null;
        public static bool PlaysShort(string automation) => false;
        public static IViewerBlocksClient? ViewerBlocks(AppSettings settings) => null;
        public static Route? CollaborationRoute(string automation, string shorts, bool arabic) => null;
        public static bool OpensChannelList(string automation) => false;
        public static bool? CollaborationPassed(string automation, Credits.CreditedChannelsViewModel? credit, bool isListOpen) => null;
        public static Task LiveActAsync(string automation, Func<LiveWatchViewModel?> page, AuthViewModel auth) => Task.CompletedTask;
        public static bool? LivePassed(string automation, LiveListViewModel list, LiveWatchViewModel? page, AuthViewModel auth, double furthest) => null;
#endif
    }
}
