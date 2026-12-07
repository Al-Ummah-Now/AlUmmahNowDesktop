using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Shell;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.Site;

/// <summary>A line on the Site page: an i18n key, whether it is an error, and whether Reload goes with it.</summary>
public sealed record SiteNotice(string Key, bool IsError, bool Conflict = false)
{
    public object[] Args { get; init; } = Array.Empty<object>();

    public string Text(Localizer l) => Args.Length == 0 ? l[Key] : l.Format(Key, Args);
}

/// <summary>One line of the checklist: what to do and whether it is done.</summary>
public sealed record SiteChecklistItem(string Key, bool Done);

/// <summary>
/// Studio → Site, as on the web (<c>components/studio/site/SiteSettingsEditor.tsx</c>, <c>SitePages.tsx</c>,
/// <c>SiteDomains.tsx</c>; wiki AUN-SCHOLAR-SITES §7.1, SS16): the channel's white-label site — checklist, theme, name and
/// logo, languages, menu, About, home, search engines and redirects, saved together (ETag-guarded, a concurrent edit is
/// reported, never lost) or previewed on the real site; its pages (each opened in <see cref="SitePageViewModel"/>); and
/// its own domains while <c>siteDomains</c> is on. Shown to owners and channel admins (<c>channel.edit</c>) of a channel
/// that has a site; the API checks every call again.
/// </summary>
/// <remarks>
/// The web shows the preview in a frame under the page. Studio has no web views, so the preview opens in the browser
/// (the same 10-minute address). Domains: the web's site server passes its calls to admin-api; the apps go through
/// api-videos' <c>/api/sites/channel/:id/domains</c>, which does the same with their own token.
/// </remarks>
public sealed partial class SiteViewModel : ObservableObject
{
    private static readonly Logger Logger = Log.For("site");

    private readonly StudioShellViewModel _shell;
    private readonly IStudioSiteApi _api;
    private readonly string _environment;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private int _loadGeneration;
    private string _savedKey = "";
    private bool _suggesting;
    private bool _slugTouched;
    private CancellationTokenSource? _poll;

    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private bool _loadFailed;

    /// <summary>The channel has a site (and the caller may run it): the nav item shows.</summary>
    [ObservableProperty] private bool _hasSite;

    [ObservableProperty] private StudioSite? _site;

    /// <summary>Bumped when the form's shape changes (a menu item, a redirect, an image); typing alone does not.</summary>
    [ObservableProperty] private int _draftVersion;

    [ObservableProperty] private string? _problem;
    [ObservableProperty] private bool _isDirty;

    /// <summary>What is running: "save", "preview", "logo", "favicon", "create", "open:&lt;id&gt;", "add", "check:&lt;host&gt;" …</summary>
    [ObservableProperty] private string? _busy;

    [ObservableProperty] private SiteNotice? _notice;

    // Pages
    [ObservableProperty] private IReadOnlyList<SitePageSummary> _pages = Array.Empty<SitePageSummary>();
    [ObservableProperty] private int _pagesLimit;
    [ObservableProperty] private bool _pagesLoaded;
    [ObservableProperty] private string _newPageTitle = "";
    [ObservableProperty] private string _newPageSlug = "";
    [ObservableProperty] private SiteNotice? _pagesNotice;
    [ObservableProperty] private SitePageViewModel? _editor;

    // Domains
    [ObservableProperty] private SiteDomainsView? _domains;
    [ObservableProperty] private bool _domainsOff;
    [ObservableProperty] private string _domainHost = "";
    [ObservableProperty] private SiteNotice? _domainsNotice;
    [ObservableProperty] private string? _copiedId;

    public SiteViewModel(StudioShellViewModel shell, IStudioSiteApi api, string environment = "prod", Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _shell = shell;
        _api = api;
        _environment = environment;
        _delay = delay ?? ((t, ct) => Task.Delay(t, ct));
        _shell.ChannelChanged += (_, _) => OnChannelChanged();
        _shell.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(StudioShellViewModel.Features)) return;
            OnPropertyChanged(nameof(ShowsDomains));
            if (!ShowsDomains) StopPolling();
            // The features can arrive after the site: Domains is read once they say it is on
            else if (HasSite && Domains == null) _ = LoadDomainsAsync();
        };
    }

    /// <summary>Asks before Remove (a domain) and Delete page, by i18n key ("&lt;key&gt;.heading", "&lt;key&gt;", "&lt;key&gt;.ok").</summary>
    public Func<string, object[], Task<bool>> Confirm { get; set; } = (_, _) => Task.FromResult(false);

    /// <summary>Opens the preview or the live site in the browser.</summary>
    public Action<string> OpenUrl { get; set; } = _ => { };

    public Action<string> CopyText { get; set; } = _ => { };

    /// <summary>The page language.</summary>
    public Func<string> Language { get; set; } = () => "ar";

    /// <summary>Reads a chosen image file (tests give their own).</summary>
    public Func<string, byte[]> ReadFile { get; set; } = File.ReadAllBytes;

    /// <summary>The picture at an image address (logo, icon, an image block), or null; <see cref="SiteImages.FetchAsync"/> by default.</summary>
    public Func<string, CancellationToken, Task<byte[]?>> LoadImage { get; set; } = SiteImages.FetchAsync;

    /// <summary>Whether the Site page is on screen: pending domains are checked again only while it is.</summary>
    public bool IsShown { get; set; } = true;

    public StudioChannel? ActiveChannel => _shell.ActiveChannel;

    public string Lang => Language() == "ar" ? "ar" : "en";

    /// <summary>Owners and channel admins (<c>channel.edit</c>), as the web's nav item.</summary>
    public bool IsAvailable => _shell.ActiveChannel?.Can("channel.edit") == true;

    public SiteDraft Draft { get; private set; } = new();

    public SiteSettings? Saved => Site?.Settings;

    public SiteLimits Limits => Saved?.Limits ?? new SiteLimits();

    /// <summary>Own domains: the feature is on for this channel's site and the API has not said it is off.</summary>
    public bool ShowsDomains => _shell.Features.IsOn(UserFeatures.SiteDomains) && !DomainsOff;

    public bool CanSave => IsDirty && Problem == null && Busy == null;

    public bool CanPreview => Problem == null && Busy == null;

    public bool CanAddNav => Draft.Navigation.Count < Limits.NavigationMax;

    public bool CanAddRedirect => Draft.Redirects.Count < SiteRules.RedirectsMax;

    public string StatusKey => Saved?.Status switch
    {
        "live" => "studio.site.statusLive",
        "suspended" => "studio.site.statusSuspended",
        _ => "studio.site.statusSetup",
    };

    public bool IsLive => Saved?.Status == "live";

    /// <summary>The live site in the page language: <c>https://host/lang/</c>.</summary>
    public string? LiveUrl => IsLive && Site is { PrimaryHost.Length: > 0 } s && Uri.CheckHostName(s.PrimaryHost) == UriHostNameType.Dns ? "https://" + s.PrimaryHost + "/" + Lang + "/" : null;

    /// <summary>The web's checklist, from the saved settings: logo, About, a page, the home, and an own domain when the plan has them.</summary>
    public IReadOnlyList<SiteChecklistItem> Checklist
    {
        get
        {
            if (Saved is not { } s) return Array.Empty<SiteChecklistItem>();
            var items = new List<SiteChecklistItem>
            {
                new("studio.site.overview.logo", !string.IsNullOrEmpty(s.Values.LogoUrl)),
                new("studio.site.overview.about", !string.IsNullOrEmpty(s.Values.AboutEn) || !string.IsNullOrEmpty(s.Values.AboutAr)),
                new("studio.site.overview.page", SitePages.Count > 0),
                new("studio.site.overview.home", !string.IsNullOrEmpty(s.Values.HomePageId)),
            };
            if (s.Limits.CustomDomainsMax > 0) items.Add(new("studio.site.overview.domain", s.HasCustomHost));
            return items;
        }
    }

    /// <summary>The site's pages for the menu and home pickers (the settings' list, as the web uses).</summary>
    public IReadOnlyList<SitePageSummary> SitePages => Saved?.Pages ?? Array.Empty<SitePageSummary>();

    /// <summary>The kinds a menu item may take: Page only while there are pages (or it already is one).</summary>
    public IReadOnlyList<string> NavKindsFor(SiteNavItem item) =>
        SiteRules.NavKinds.Where(k => k != "page" || SitePages.Count > 0 || item.Kind == "page").ToList();

    public bool IsBusyWith(string what) => Busy == what;

    private static string? Code(Exception e) => e is StudioApiException api ? api.Code : null;

    private static int? Status(Exception e) => e is StudioApiException api ? api.Status : null;

    partial void OnBusyChanged(string? value)
    {
        OnPropertyChanged(nameof(CanSave));
        OnPropertyChanged(nameof(CanPreview));
        OnPropertyChanged(nameof(CanCreatePage));
    }

    partial void OnProblemChanged(string? value)
    {
        OnPropertyChanged(nameof(CanSave));
        OnPropertyChanged(nameof(CanPreview));
    }

    partial void OnIsDirtyChanged(bool value) => OnPropertyChanged(nameof(CanSave));

    partial void OnDomainsOffChanged(bool value) => OnPropertyChanged(nameof(ShowsDomains));

    partial void OnNewPageTitleChanged(string value)
    {
        if (!_slugTouched)
        {
            _suggesting = true;
            NewPageSlug = SiteRules.SuggestSlug(value);
            _suggesting = false;
        }
        OnPropertyChanged(nameof(CanCreatePage));
    }

    partial void OnNewPageSlugChanged(string value)
    {
        if (!_suggesting) _slugTouched = true;
        OnPropertyChanged(nameof(CanCreatePage));
    }

    partial void OnPagesChanged(IReadOnlyList<SitePageSummary> value)
    {
        OnPropertyChanged(nameof(CanCreatePage));
        OnPropertyChanged(nameof(ShowsNewPage));
    }

    partial void OnPagesLimitChanged(int value) => OnPropertyChanged(nameof(ShowsNewPage));

    partial void OnPagesLoadedChanged(bool value) => OnPropertyChanged(nameof(ShowsNewPage));

    private void OnChannelChanged()
    {
        StopPolling();
        Interlocked.Increment(ref _loadGeneration);
        IsLoading = false;
        Site = null;
        Draft = new SiteDraft();
        _savedKey = Draft.Key();
        Pages = Array.Empty<SitePageSummary>();
        PagesLoaded = false;
        Domains = null;
        DomainsOff = false;
        Editor = null;
        Notice = null;
        PagesNotice = null;
        DomainsNotice = null;
        HasSite = false;
        OnPropertyChanged(nameof(ActiveChannel));
        OnPropertyChanged(nameof(IsAvailable));
        if (IsAvailable) _ = LoadAsync();
    }

    public async Task LoadAsync()
    {
        if (_shell.ActiveAccount == null || _shell.ActiveChannel is not { } channel || !IsAvailable)
        {
            HasSite = false;
            return;
        }
        var gen = Interlocked.Increment(ref _loadGeneration);
        IsLoading = true;
        LoadFailed = false;
        try
        {
            var site = await _api.SiteAsync(channel.Id);
            if (gen != _loadGeneration) return;
            if (site == null)
            {
                Site = null;
                HasSite = false;
                return;
            }
            Apply(site);
            HasSite = true;
            Notice = null;
            _ = LoadPagesAsync();
            _ = LoadDomainsAsync();
        }
        catch (Exception e)
        {
            if (gen != _loadGeneration) return;
            Logger.Warn("Site settings failed", e);
            LoadFailed = true;
        }
        finally
        {
            if (gen == _loadGeneration) IsLoading = false;
        }
    }

    private void Apply(StudioSite site)
    {
        Site = site;
        Draft = site.Settings.Values.Copy();
        _savedKey = Draft.Key();
        Edited(structural: true);
        OnPropertyChanged(nameof(Checklist));
        OnPropertyChanged(nameof(StatusKey));
        OnPropertyChanged(nameof(LiveUrl));
    }

    /// <summary>After any change to <see cref="Draft"/>: the first problem, whether it differs from the saved settings.</summary>
    public void Edited(bool structural = false)
    {
        Problem = Site == null ? null : SiteRules.SettingsProblem(Draft, Limits, Site.Themes.Select(t => t.Ref));
        IsDirty = Draft.Key() != _savedKey;
        if (structural) DraftVersion++;
        OnPropertyChanged(nameof(CanAddNav));
        OnPropertyChanged(nameof(CanAddRedirect));
    }

    // ---------------------------------------------------------------- Settings

    public void SetTheme(string reference)
    {
        Draft.ThemeRef = reference;
        Edited(structural: true);
    }

    public void SetName(string lang, string value)
    {
        if (lang == "ar") Draft.NameAr = value;
        else Draft.NameEn = value;
        Edited();
    }

    public void RemoveImage(string kind)
    {
        if (kind == "favicon") Draft.FaviconUrl = null;
        else Draft.LogoUrl = null;
        Edited(structural: true);
    }

    /// <summary>Logo or browser icon: through the channel image upload, used as it is (no crop, no overlay).</summary>
    public async Task UploadImageAsync(string kind, string path)
    {
        if (_shell.ActiveChannel is not { } channel || Busy != null) return;
        var url = await UploadAsync(channel.Id, path, kind, notice => Notice = notice);
        if (url == null) return;
        if (kind == "favicon") Draft.FaviconUrl = url;
        else Draft.LogoUrl = url;
        Edited(structural: true);
    }

    /// <summary>Reads, checks and uploads one image; null (and a notice) when it could not.</summary>
    internal async Task<string?> UploadAsync(string channelId, string path, string busy, Action<SiteNotice> fail)
    {
        var type = SiteRules.ImageType(path);
        if (type == null)
        {
            fail(new SiteNotice("studio.site.errors.image_url_invalid", true));
            return null;
        }
        byte[] bytes;
        try
        {
            bytes = ReadFile(path);
        }
        catch (Exception e)
        {
            Logger.Warn("Site image could not be read", e);
            fail(new SiteNotice("studio.site.errors.image_url_invalid", true));
            return null;
        }
        if (bytes.Length == 0 || bytes.LongLength > SiteRules.ImageMaxBytes)
        {
            fail(new SiteNotice(bytes.Length == 0 ? "studio.site.errors.image_url_invalid" : "studio.site.imageTooLarge", true));
            return null;
        }
        Busy = busy;
        try
        {
            return await _api.UploadImageAsync(channelId, Path.GetFileName(path), type, bytes);
        }
        catch (Exception e)
        {
            Logger.Warn("Site image upload failed", e);
            fail(new SiteNotice("studio.site.errors.image_url_invalid", true));
            return null;
        }
        finally
        {
            Busy = null;
        }
    }

    /// <summary>One of the four Languages choices ("en,ar", "ar,en", "en", "ar").</summary>
    public void SetLocales(string choice)
    {
        Draft.Locales = choice.Split(',').Where(x => x.Length > 0).ToList();
        Edited(structural: true);
    }

    public string LocalesChoice => string.Join(",", Draft.Locales);

    public void AddNav()
    {
        if (!CanAddNav) return;
        Draft.Navigation.Add(new SiteNavItem { Id = SiteRules.NewNavId(Draft.Navigation), Kind = "videos" });
        Edited(structural: true);
    }

    /// <summary>A new kind keeps its labels; a link starts at <c>https://</c>, a page at the first page (as the web).</summary>
    public void SetNavKind(int index, string kind)
    {
        if (index < 0 || index >= Draft.Navigation.Count) return;
        var item = Draft.Navigation[index];
        if (item.Kind == kind) return;
        item.Url = kind == "url" ? item.Url ?? "https://" : null;
        item.PageId = kind == "page" ? item.PageId ?? SitePages.FirstOrDefault()?.Id : null;
        item.Kind = kind;
        Edited(structural: true);
    }

    public void SetNavLabel(int index, string lang, string value)
    {
        if (index < 0 || index >= Draft.Navigation.Count) return;
        if (lang == "ar") Draft.Navigation[index].LabelAr = value;
        else Draft.Navigation[index].LabelEn = value;
        Edited();
    }

    public void SetNavUrl(int index, string value)
    {
        if (index < 0 || index >= Draft.Navigation.Count) return;
        Draft.Navigation[index].Url = value;
        Edited();
    }

    public void SetNavPage(int index, string pageId)
    {
        if (index < 0 || index >= Draft.Navigation.Count) return;
        Draft.Navigation[index].PageId = pageId;
        Edited();
    }

    public void MoveNav(int index, int by)
    {
        var to = index + by;
        if (index < 0 || index >= Draft.Navigation.Count || to < 0 || to >= Draft.Navigation.Count) return;
        var item = Draft.Navigation[index];
        Draft.Navigation.RemoveAt(index);
        Draft.Navigation.Insert(to, item);
        Edited(structural: true);
    }

    public void RemoveNav(int index)
    {
        if (index < 0 || index >= Draft.Navigation.Count) return;
        Draft.Navigation.RemoveAt(index);
        Edited(structural: true);
    }

    public void SetAbout(string lang, string value)
    {
        if (lang == "ar") Draft.AboutAr = value;
        else Draft.AboutEn = value;
        Edited();
    }

    /// <summary>The page shown above the Home sections; "" or null for none.</summary>
    public void SetHomePage(string? pageId)
    {
        Draft.HomePageId = string.IsNullOrEmpty(pageId) ? null : pageId;
        Edited(structural: true);
    }

    public void SetSeoTitle(string value)
    {
        Draft.Seo.TitleTemplate = value.Length == 0 ? null : value;
        Edited();
    }

    public void SetSeoDescription(string lang, string value)
    {
        if (lang == "ar") Draft.Seo.DescriptionAr = value;
        else Draft.Seo.DescriptionEn = value;
        Edited();
    }

    /// <summary>Google or Bing ("google", "bing"): trimmed, empty for none.</summary>
    public void SetVerification(string engine, string value)
    {
        var v = value.Trim();
        if (engine == "bing") Draft.Seo.BingVerification = v.Length == 0 ? null : v;
        else Draft.Seo.GoogleVerification = v.Length == 0 ? null : v;
        Edited();
    }

    public void AddRedirect()
    {
        if (!CanAddRedirect) return;
        Draft.Redirects.Add(new SiteRedirect { From = "/", To = "/" });
        Edited(structural: true);
    }

    public void SetRedirect(int index, string? from, string? to)
    {
        if (index < 0 || index >= Draft.Redirects.Count) return;
        if (from != null) Draft.Redirects[index].From = from;
        if (to != null) Draft.Redirects[index].To = to;
        Edited();
    }

    public void RemoveRedirect(int index)
    {
        if (index < 0 || index >= Draft.Redirects.Count) return;
        Draft.Redirects.RemoveAt(index);
        Edited(structural: true);
    }

    public string ProblemKey(string problem) => "studio.site.errors." + problem;

    public async Task SaveAsync()
    {
        if (_shell.ActiveChannel is not { } channel || Site is not { } site || !CanSave) return;
        Busy = "save";
        Notice = null;
        try
        {
            var (saved, etag) = await _api.SaveAsync(channel.Id, Draft, site.Etag);
            var primary = saved.Hosts.FirstOrDefault(h => h.Primary)?.Host ?? site.PrimaryHost;
            Apply(new StudioSite { Settings = saved, Etag = etag, PrimaryHost = primary, Themes = site.Themes, UsesChannelDesign = site.UsesChannelDesign });
            Notice = new SiteNotice("studio.site.saved", false);
        }
        catch (Exception e)
        {
            Logger.Warn("Site settings save failed", e);
            var code = Code(e);
            Notice = Status(e) == 412 || code == "changed_elsewhere"
                ? new SiteNotice("studio.site.conflict", true, Conflict: true)
                : new SiteNotice(code != null && SiteRules.SettingsProblems.Contains(code) ? ProblemKey(code) : "studio.site.error", true);
        }
        finally
        {
            Busy = null;
        }
    }

    /// <summary>The unsaved settings on the real site for 10 minutes, in the browser.</summary>
    public async Task PreviewAsync()
    {
        if (_shell.ActiveChannel is not { } channel || !CanPreview) return;
        Busy = "preview";
        try
        {
            var url = await _api.PreviewAsync(channel.Id, Draft);
            OpenUrl(url);
            Notice = new SiteNotice("studio.site.previewOpened", false);
        }
        catch (Exception e)
        {
            Logger.Warn("Site preview failed", e);
            Notice = new SiteNotice("studio.site.error", true);
        }
        finally
        {
            Busy = null;
        }
    }

    public void OpenSite()
    {
        if (LiveUrl is { } url) OpenUrl(url);
    }

    // ---------------------------------------------------------------- Pages

    public bool ShowsNewPage => PagesLoaded && Pages.Count < PagesLimit;

    public bool CanCreatePage => Busy == null && !string.IsNullOrWhiteSpace(NewPageTitle) && NewPageSlug.Length > 0 && Pages.Count < PagesLimit;

    /// <summary>The address a person types: lowercase, as the web keeps it.</summary>
    public void TypeNewPageSlug(string value) => NewPageSlug = value.ToLowerInvariant();

    public async Task LoadPagesAsync()
    {
        if (_shell.ActiveChannel is not { } channel) return;
        var gen = _loadGeneration;
        try
        {
            var (pages, limit) = await _api.PagesAsync(channel.Id);
            if (gen != _loadGeneration) return;
            PagesLimit = limit;
            Pages = pages;
            PagesLoaded = true;
        }
        catch (Exception e)
        {
            if (gen != _loadGeneration) return;
            Logger.Warn("Site pages failed", e);
            PagesNotice = new SiteNotice("studio.site.pages.errors.generic", true);
        }
    }

    public static string PageErrorKey(string? code) =>
        code != null && SiteRules.PageProblems.Contains(code) ? "studio.site.pages.errors." + code : "studio.site.pages.errors.generic";

    /// <summary>New page: the title in the page language and the address; it opens in the block editor.</summary>
    public async Task CreatePageAsync()
    {
        if (_shell.ActiveChannel is not { } channel || !CanCreatePage) return;
        Busy = "create";
        PagesNotice = null;
        try
        {
            var created = await _api.CreatePageAsync(channel.Id, NewPageSlug, Lang, NewPageTitle.Trim());
            _slugTouched = false;
            _suggesting = true;
            NewPageTitle = "";
            NewPageSlug = "";
            _suggesting = false;
            Pages = Pages.Concat(new[] { created.Page.Summary }).ToList();
            OpenEditor(channel.Id, created);
        }
        catch (Exception e)
        {
            Logger.Warn("Site page create failed", e);
            PagesNotice = new SiteNotice(PageErrorKey(Code(e)), true);
        }
        finally
        {
            Busy = null;
        }
    }

    public async Task OpenPageAsync(string pageId)
    {
        if (_shell.ActiveChannel is not { } channel || Busy != null) return;
        Busy = "open:" + pageId;
        PagesNotice = null;
        try
        {
            OpenEditor(channel.Id, await _api.PageAsync(channel.Id, pageId));
        }
        catch (Exception e)
        {
            Logger.Warn("Site page open failed", e);
            PagesNotice = new SiteNotice("studio.site.pages.loadFailed", true);
        }
        finally
        {
            Busy = null;
        }
    }

    private void OpenEditor(string channelId, SitePageResult page)
    {
        var locales = (Saved?.Values.Locales.Count ?? 0) > 0 ? Saved!.Values.Locales : SiteRules.Locales.ToList();
        Editor = new SitePageViewModel(this, _api, channelId, page, locales);
    }

    /// <summary>Back to Site: the settings, pages and domains are read again, as the web's page load does.</summary>
    public void CloseEditor()
    {
        Editor = null;
        _ = LoadAsync();
    }

    // ---------------------------------------------------------------- Domains

    public static string DomainErrorKey(string? code) =>
        code != null && SiteRules.DomainErrors.Contains(code) ? "studio.site.domains.errors." + code : "studio.site.domains.errors.generic";

    private static bool IsOff(string? code) => code == "feature_off" || code == "saas_unavailable";

    private SiteNotice DomainError(string? code) => new(DomainErrorKey(code), true)
    {
        Args = code == "domain_test_only" ? new object[] { SiteRules.TestDomainSuffix(_environment) ?? SiteRules.TestDomainSuffix("qa")! } : Array.Empty<object>(),
    };

    /// <summary>A refusal saying own domains are off hides the section (wiki "Hidden when off"), with no words.</summary>
    private void TurnOff()
    {
        DomainsOff = true;
        StopPolling();
        _ = _shell.RefreshFeaturesAsync(force: true);
    }

    public bool CanAddDomain => Domains is { } d && d.Limit > 0 && d.Domains.Count < d.Limit && Busy == null && DomainHost.Trim().Length > 0;

    partial void OnDomainHostChanged(string value) => OnPropertyChanged(nameof(CanAddDomain));

    partial void OnDomainsChanged(SiteDomainsView? value)
    {
        OnPropertyChanged(nameof(CanAddDomain));
        if (value?.HasPending == true) StartPolling();
    }

    public async Task LoadDomainsAsync()
    {
        if (_shell.ActiveChannel is not { } channel || !ShowsDomains) return;
        var gen = _loadGeneration;
        try
        {
            var view = await _api.DomainsAsync(channel.Id);
            if (gen != _loadGeneration) return;
            Domains = view;
        }
        catch (Exception e)
        {
            if (gen != _loadGeneration) return;
            if (IsOff(Code(e)))
            {
                TurnOff();
                return;
            }
            Logger.Warn("Site domains failed", e);
            DomainsNotice = DomainError(Code(e));
        }
    }

    public async Task AddDomainAsync()
    {
        if (_shell.ActiveChannel is not { } channel || !CanAddDomain) return;
        Busy = "add";
        DomainsNotice = null;
        try
        {
            var domain = await _api.AddDomainAsync(channel.Id, DomainHost.Trim());
            DomainHost = "";
            Domains = Domains?.With(domain);
        }
        catch (Exception e)
        {
            if (IsOff(Code(e)))
            {
                TurnOff();
                return;
            }
            Logger.Warn("Site domain add failed", e);
            DomainsNotice = DomainError(Code(e));
        }
        finally
        {
            Busy = null;
        }
    }

    /// <summary>Check now (or the quiet check every 30 s while one is pending); a domain that went live reloads the hosts.</summary>
    public async Task RefreshDomainAsync(string host, bool quiet = false)
    {
        if (_shell.ActiveChannel is not { } channel) return;
        if (!quiet)
        {
            if (Busy != null) return;
            Busy = "check:" + host;
        }
        try
        {
            var domain = await _api.RefreshDomainAsync(channel.Id, host);
            Domains = Domains?.With(domain);
            if (domain.IsLive) await LoadDomainsAsync();
        }
        catch (Exception e)
        {
            Logger.Warn("Site domain check failed", e);
            if (!quiet) DomainsNotice = DomainError(Code(e));
        }
        finally
        {
            if (!quiet) Busy = null;
        }
    }

    public async Task MakePrimaryAsync(string host)
    {
        if (_shell.ActiveChannel is not { } channel || Busy != null) return;
        Busy = "primary:" + host;
        DomainsNotice = null;
        try
        {
            Domains = await _api.MakePrimaryAsync(channel.Id, host);
        }
        catch (Exception e)
        {
            Logger.Warn("Site main address failed", e);
            DomainsNotice = DomainError(Code(e));
        }
        finally
        {
            Busy = null;
        }
    }

    public async Task RemoveDomainAsync(string host)
    {
        if (_shell.ActiveChannel is not { } channel || Busy != null) return;
        if (!await Confirm("studio.site.domains.removeConfirm", new object[] { host })) return;
        Busy = "remove:" + host;
        DomainsNotice = null;
        try
        {
            Domains = await _api.RemoveDomainAsync(channel.Id, host);
        }
        catch (Exception e)
        {
            Logger.Warn("Site domain remove failed", e);
            DomainsNotice = DomainError(Code(e));
        }
        finally
        {
            Busy = null;
        }
    }

    /// <summary>Copies a DNS record's name or value; <see cref="CopiedId"/> says "Copied" on that button for 2 s.</summary>
    public void Copy(string text, string id)
    {
        CopyText(text);
        CopiedId = id;
        _ = ForgetCopiedAsync(id);
    }

    private async Task ForgetCopiedAsync(string id)
    {
        try
        {
            await _delay(TimeSpan.FromSeconds(2), CancellationToken.None);
        }
        catch (OperationCanceledException)
        {
        }
        if (CopiedId == id) CopiedId = null;
    }

    private void StartPolling()
    {
        if (_poll != null) return;
        var cts = new CancellationTokenSource();
        _poll = cts;
        _ = PollAsync(cts);
    }

    private async Task PollAsync(CancellationTokenSource cts)
    {
        try
        {
            while (!cts.IsCancellationRequested)
            {
                await _delay(SiteRules.DomainPollEvery, cts.Token);
                if (cts.IsCancellationRequested || Domains is not { HasPending: true } view) break;
                if (!IsShown) continue;
                foreach (var d in view.Domains.Where(x => x.IsPending).ToList()) await RefreshDomainAsync(d.Host, quiet: true);
            }
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (_poll == cts) _poll = null;
            cts.Dispose();
        }
    }

    private void StopPolling()
    {
        var poll = _poll;
        _poll = null;
        try
        {
            poll?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
    }
}

/// <summary>
/// The site's own pictures (logo, icon, image blocks) for the page to show, as the web shows them: https only, at most
/// <see cref="MaxBytes"/>, kept for the session by address.
/// </summary>
public static class SiteImages
{
    public const int MaxBytes = 5 * 1024 * 1024;

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private static readonly Dictionary<string, byte[]> Cache = new(StringComparer.Ordinal);
    private static readonly Logger Logger = Log.For("site");

    public static async Task<byte[]?> FetchAsync(string url, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https" || !string.IsNullOrEmpty(uri.UserInfo)) return null;
        lock (Cache)
        {
            if (Cache.TryGetValue(url, out var hit)) return hit;
        }
        try
        {
            using var response = await Http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > MaxBytes) return null;
            using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var copy = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
            {
                if (copy.Length + read > MaxBytes) return null;
                copy.Write(buffer, 0, read);
            }
            var bytes = copy.ToArray();
            lock (Cache) Cache[url] = bytes;
            return bytes;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException)
        {
            Logger.Warn("Site image could not be loaded", e);
            return null;
        }
    }
}
