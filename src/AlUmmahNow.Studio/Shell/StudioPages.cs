using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Analytics;

namespace AlUmmahNow.Studio.Shell;

/// <summary>
/// Which Studio pages exist for this person (owner rule 2026-11-16, "Hidden when off"). A page whose feature is
/// off, unconfigured or outside the creator tier is not in the navigation at all: no disabled tab, no explanation.
/// Upload follows GET /api/me/features <c>upload</c>; Analytics hides when the API answers 404 <c>feature_off</c> or 402.
/// The platform windows apply <see cref="IsVisible"/> to each tab and show <see cref="Current"/>.
/// </summary>
public sealed class StudioPages
{
    public const string Dashboard = "dashboard";
    public const string Uploads = "uploads";
    public const string Videos = "videos";
    public const string Live = "live";

    /// <summary>Move from YouTube (web Content → Move from YouTube): <c>youtubeImport</c> on, and the right to upload.</summary>
    public const string YoutubeImport = "youtube";
    public const string Captions = "captions";
    public const string Analytics = "analytics";

    /// <summary>Deeper reports (E19 19.6): one video, retention, tables and CSV exports. Shown with Analytics.</summary>
    public const string Reports = "reports";

    /// <summary>Comments (web Studio → Comments): for roles that can moderate the channel's comments.</summary>
    public const string Comments = "comments";

    /// <summary>The channel's playlists (web Manage Playlists), for those who can manage them.</summary>
    public const string Playlists = "playlists";

    /// <summary>The channel's community posts (web Content → Posts), for those who can manage them.</summary>
    public const string Posts = "posts";

    /// <summary>Duplicate video review, bulk exact cleanup and Trash (web Content → Duplicates).</summary>
    public const string Duplicates = "duplicates";

    /// <summary>The channel's Customization (web Customization → Profile), for those with channel.edit.</summary>
    public const string Customization = "customization";

    /// <summary>Social (web Studio → Social): auto-post, feeds and webhooks, for owners and channel admins while socialAutopost is on.</summary>
    public const string Social = "social";

    /// <summary>Site (web Studio → Site): owners and channel admins of a channel that has a white-label site.</summary>
    public const string Site = "site";

    /// <summary>Settings → General (web): ownership, Move channel, upload limits and defaults, Delete channel.</summary>
    public const string General = "general";

    /// <summary>Settings → Permissions (web): the channel's team and its activity.</summary>
    public const string Permissions = "permissions";

    /// <summary>Channels and brand kit (E19 19.9).</summary>
    public const string Brand = "brand";
    public const string Encode = "encode";
    public const string Timeline = "timeline";

    /// <summary>Desktop widgets: Windows only (<see cref="HasWidgets"/>), for those who can see the analytics or the live streams of a channel.</summary>
    public const string Widgets = "widgets";

    /// <summary>Studio settings (Light/Dark, language, accounts, passkeys, watched folder): always there.</summary>
    public const string Settings = "settings";

    /// <summary>
    /// Navigation order: the web's (lib/studio/nav.ts: Dashboard, Content (Videos, Live, Move from YouTube, Posts), Analytics, Comments, Playlists, Customisation, Social, Site, …, Settings with General, Permissions and Brand kit),
    /// Upload first after Dashboard as the web rail's Upload button, and the desktop's own tools (Captions, Encode, Editor, Desktop widgets) before Brand
    /// and Settings.
    /// </summary>
    public static readonly IReadOnlyList<string> All = new[] { Dashboard, Uploads, Videos, Live, YoutubeImport, Posts, Duplicates, Analytics, Reports, Comments, Playlists, Customization, Social, Site, Captions, Encode, Timeline, Widgets, General, Permissions, Brand, Settings };

    private readonly StudioShellViewModel _shell;
    private readonly AnalyticsViewModel _analytics;
    private string _shown;
    private AlUmmahNow.Studio.Site.SiteViewModel? _site;

    public StudioPages(StudioShellViewModel shell, AnalyticsViewModel analytics, string requested = Dashboard)
    {
        _shell = shell;
        _analytics = analytics;
        Wanted = All.Contains(requested) ? requested : Dashboard;
        History = new PageHistory(Wanted);
        Current = Resolve(Wanted);
        _shown = Shown();
        _shell.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(StudioShellViewModel.Features)) Update();
        };
        // Role-based pages follow the active channel
        _shell.ChannelChanged += (_, _) => Update();
        _analytics.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AnalyticsViewModel.IsHidden)) Update();
        };
    }

    /// <summary>Site follows <paramref name="site"/>: it shows once the channel's site is read, and leaves with it.</summary>
    public void Watch(AlUmmahNow.Studio.Site.SiteViewModel site)
    {
        _site = site;
        site.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AlUmmahNow.Studio.Site.SiteViewModel.HasSite)) Update();
        };
        Update();
    }

    /// <summary>The page last chosen (startup tab, a click). It comes back when it reappears.</summary>
    public string Wanted { get; private set; }

    /// <summary>The page on screen: <see cref="Wanted"/>, or the first visible page while it is hidden.</summary>
    public string Current { get; private set; }

    /// <summary>Raised on the UI thread when a page appears or disappears, or <see cref="Current"/> moves.</summary>
    public event EventHandler? Changed;

    /// <summary>
    /// Shown when the feature is on and the role on the active channel holds what the web nav asks
    /// (lib/studio/nav.ts): Upload video.upload, Videos video.view_private, Live live.manage or live.moderate,
    /// Analytics and Reports analytics.view, Captions video.edit, General channel.view_private, Permissions members.view. Brand kit, the local tools and Settings are for every role.
    /// </summary>
    public bool IsVisible(string page) => page switch
    {
        Dashboard => Can("video.view_private") || Can("comment.moderate"),
        Uploads => _shell.Features.IsOn(UserFeatures.Upload) && Can("video.upload"),
        Videos => Can("video.view_private"),
        Live => (_shell.Features.IsOn(UserFeatures.Live) || _shell.Features.IsOn(UserFeatures.LivePremieres)) && (Can("live.manage") || Can("live.moderate")),
        YoutubeImport => _shell.Features.IsOn(UserFeatures.YoutubeImport) && Can("video.upload"),
        Posts => Can("post.manage"),
        Duplicates => _shell.Features.IsOn(UserFeatures.StudioDuplicates) && Can("video.view_private"),
        Captions => Can("video.edit"),
        Analytics or Reports => !_analytics.IsHidden && Can("analytics.view"),
        Comments => Can("comment.moderate"),
        Playlists => Can("playlist.manage"),
        Customization => Can("channel.edit"),
        Social => _shell.Features.IsOn(UserFeatures.SocialAutopost) && Can("channel.edit"),
        // Only once the channel's site has been read (web nav: channel.edit and the channel has a site)
        Site => _site?.HasSite == true && Can("channel.edit"),
        // Of any of the account's channels: the widgets can show another than the one open
        Widgets => HasWidgets && (_shell.Channels.Count == 0 || _shell.Channels.Any(c => c.Can("analytics.view") || c.Can("live.manage") || c.Can("live.moderate"))),
        General => Can("channel.view_private"),
        Permissions => Can("members.view"),
        _ => true,
    };

    /// <summary>This Studio can put widgets on the desktop. Elsewhere the page is not there at all.</summary>
    public bool HasWidgets
    {
        get => _hasWidgets;
        set
        {
            _hasWidgets = value;
            Update();
        }
    }

    private bool _hasWidgets;

    // Before a channel is chosen (signed out, loading) the pages are as for an owner: the shell covers them anyway.
    private bool Can(string capability) => _shell.ActiveChannel?.Can(capability) ?? true;

    /// <summary><paramref name="requested"/> when it is visible, else the first visible page (Settings is always there).</summary>
    public string Resolve(string requested) => IsVisible(requested) ? requested : All.First(IsVisible);

    public Func<Task<bool>>? BeforeLeavingLive { get; set; }

    private bool DeferLiveExit(Action resume)
    {
        if (Current != Live || BeforeLeavingLive == null) return false;
        var allowed = BeforeLeavingLive();
        if (allowed.IsCompletedSuccessfully) return !allowed.Result;
        _ = ResumeAsync();
        return true;

        async Task ResumeAsync()
        {
            if (await allowed && Current == Live) resume();
        }
    }

    /// <summary>The person (or automation) opened <paramref name="page"/>: it joins <see cref="History"/>.</summary>
    public void Select(string page)
    {
        if (!All.Contains(page) || (page != Live && DeferLiveExit(() => Select(page)))) return;
        // While the page asked for is hidden another stood in for it: Back returns to the one the person saw.
        if (Current != Wanted) History.Visit(Current);
        Wanted = page;
        History.Visit(page);
        Update();
    }

    /// <summary>The pages visited, for the header's Back and Forward.</summary>
    public PageHistory History { get; }

    /// <summary>Whether Back has a page to open: an earlier one that is shown now and is not the one on screen.</summary>
    public bool CanGoBack => History.BackTarget(IsVisible, Current) != null;

    /// <summary>Whether Forward has a page to open: a later one that is shown now and is not the one on screen.</summary>
    public bool CanGoForward => History.ForwardTarget(IsVisible, Current) != null;

    /// <summary>
    /// Back (the header button, Alt+Left): the previous page that is shown now. It moves <see cref="Current"/> and raises
    /// <see cref="Changed"/>, which the windows follow; nothing is added to <see cref="History"/>. False when there is none.
    /// </summary>
    public bool GoBack() => CanGoBack && !DeferLiveExit(() => GoBack()) && Go(History.Back(IsVisible, Current));

    /// <summary>Forward (the header button, Alt+Right): the next page that is shown now, as <see cref="GoBack"/>.</summary>
    public bool GoForward() => CanGoForward && !DeferLiveExit(() => GoForward()) && Go(History.Forward(IsVisible, Current));

    private bool Go(string? page)
    {
        if (page == null) return false;
        Wanted = page;
        Update();
        return true;
    }

    // Back and Forward are part of what the windows show: a move in the history redraws their buttons too.
    private string Shown() => Current + "|" + string.Join(",", All.Where(IsVisible)) + "|" + CanGoBack + "," + CanGoForward;

    /// <summary>Raises <see cref="Changed"/> only when a page appeared or disappeared, or <see cref="Current"/> moved.</summary>
    private void Update()
    {
        Current = Resolve(Wanted);
        var shown = Shown();
        if (shown == _shown) return;
        _shown = shown;
        if (Current != Analytics) _analytics.LeaveSharedVideo();
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
