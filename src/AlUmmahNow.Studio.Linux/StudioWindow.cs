using AlUmmahNow.App.ViewModels;
using AlUmmahNow.Notifications;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Shell;
using AlUmmahNow.Updates.Views;

namespace AlUmmahNow.Studio.Linux;

/// <summary>
/// The Studio window (Lantern Glass): a sidebar headed by the one identity menu (channels and people)
/// with the pages under it, an icon rail in narrow windows; the page under a night header bar with
/// its title, search and the window controls. Sign-in, loading and error states replace the sidebar
/// and page.
/// </summary>
public sealed class StudioWindow
{
    private static readonly Logger Logger = Log.For("ui");
    private const int SidebarWidth = 264;
    private const int RailWidth = 72;

    private readonly Adw.HeaderBar _headerBar = Adw.HeaderBar.New();

    public void AttachNotifications(NotificationsSession notifications, Action<AlUmmahNow.CoreBridge.NotificationEntry> open)
    {
        _notifications = new NotificationsView(notifications, _l, open);
        _headerBar.PackEnd(_notifications.Button);
    }

    private NotificationsView? _notifications;
    public bool NotificationsVisible => _notifications?.Button.GetVisible() == true;
    public bool NotificationsInboxLoaded => _notifications?.IsInboxLoaded == true;
    public void OpenNotifications() => _notifications?.Button.Popup();

    private readonly Localizer _l;
    private readonly StudioShellViewModel _shell;
    private readonly Gtk.Stack _body = Gtk.Stack.New();
    private readonly Gtk.Stack _pages = Gtk.Stack.New();
    private readonly Gtk.Box _sidebar = Gtk.Box.New(Gtk.Orientation.Vertical, 0);
    private readonly Gtk.ListBox _nav = Gtk.ListBox.New();
    // Settings sits at the foot of the sidebar.
    private readonly Gtk.ListBox _navFooter = Gtk.ListBox.New();
    private readonly Gtk.ScrolledWindow _navScroll = Gtk.ScrolledWindow.New();

    /// <summary>The app's own menu, for CI's scenes.</summary>
    public Gtk.Widget Menu => _navScroll;

    // The page's title sits on the page (as on Windows); the header holds the search, as on the web.
    private readonly Gtk.Label _title = Gtk.Label.New("");
    private readonly Gtk.Box _searchBox = Gtk.Box.New(Gtk.Orientation.Horizontal, 0);
    private Gtk.Entry? _searchText;
    private bool _readySettled;
    private readonly Gtk.MenuButton _identityButton = Gtk.MenuButton.New();
    private readonly Gtk.Box _identityMenu = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
    private readonly Gtk.Popover _identityPopover = Gtk.Popover.New();
    private readonly List<Gtk.Label> _identityNames = new();
    private readonly Dictionary<string, (string Title, Gtk.ListBoxRow Row, Gtk.Label Label)> _pageInfo = new();
    private readonly Dictionary<string, Gdk.Texture> _logos = new();
    private readonly HashSet<string> _logosLoading = new();
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private readonly Gtk.Label _reauthText = Ui.Label("", dim: true);
    private readonly Gtk.Label _errorText = Ui.Label("", dim: true);
    private readonly Gtk.Label _signInError = Ui.Label("", dim: true, start: false);
    private StudioPages? _studioPages;
    private bool _syncingPages;
    private bool _rail;
    private Gtk.Label? _appName;
    private readonly Gtk.Box _root = Gtk.Box.New(Gtk.Orientation.Vertical, 0);
    private readonly Gtk.Box _columns = Gtk.Box.New(Gtk.Orientation.Horizontal, 0);
    private UpdateViews? _updates;
    // Back and Forward beside the app's name (owner 2026-12-07); they follow StudioPages.History.
    private readonly Gtk.Button _back = Gtk.Button.NewFromIconName("aun-go-previous-symbolic");
    private readonly Gtk.Button _forward = Gtk.Button.NewFromIconName("aun-go-next-symbolic");
    private readonly Gtk.Box _history = Gtk.Box.New(Gtk.Orientation.Horizontal, 0);

    public StudioWindow(Adw.Application app, Localizer l, StudioShellViewModel shell, string? banner)
    {
        _l = l;
        _shell = shell;
        Window = Adw.ApplicationWindow.New(app);
        // A minimum size instead of a phone layout: nothing clips or truncates at any size it can take.
        Window.SetSizeRequest(StudioWindowSize.MinWidth, StudioWindowSize.MinHeight);
        var (width, height) = StudioWindowSize.Initial(AlUmmahNow.App.Demo.DemoHooks.WindowSize);
        // On a display smaller than the minimum (1366x768 at 150% is 911x512 logical pixels) the window fits it, as on
        // Windows: a larger minimum put the bottom of the sidebar, Settings, off the screen.
        if (DisplaySize() is { } display)
        {
            var (minWidth, minHeight, fitWidth, fitHeight) = StudioWindowSize.Fit(width, height, display.Width, display.Height);
            Window.SetSizeRequest(minWidth, minHeight);
            (width, height) = (fitWidth, fitHeight);
        }

        Window.SetDefaultSize(width, height);
        Window.SetTitle(l["studio.name"]);

        // One header across the window, as on the web (the gradient spans the whole width): the app's
        // icon and name at the start, the page title, search and the window controls.
        var appName = Gtk.Label.New(l["studio.name"]);
        appName.AddCssClass("caption-heading");
        appName.SetEllipsize(Pango.EllipsizeMode.End);
        // The videos app's icon (the owner's art, as is) beside the name.
        var brand = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        // A fixed 22 px image (a Gtk.Picture would ask for the art's full 180 px and stretch the header).
        var icon = Gtk.Image.NewFromPaintable(Gdk.Texture.NewFromBytes(GLib.Bytes.New(ReadAll(StudioTheme.AppIcon()))));
        icon.SetPixelSize(22);
        icon.AddCssClass("app-icon");
        brand.Append(icon);
        brand.Append(appName);
        brand.SetMarginStart(6);
        _appName = appName;
        _sidebar.AddCssClass("studio-sidebar");
        _sidebar.SetSizeRequest(SidebarWidth, -1);

        _identityMenu.SetMarginStart(4);
        _identityMenu.SetMarginEnd(4);
        _identityMenu.SetMarginTop(4);
        _identityMenu.SetMarginBottom(4);
        // As wide as the identity button above it, so the open menu stays over the sidebar and never covers the page.
        _identityMenu.SetSizeRequest(SidebarWidth - 40, -1);
        _identityPopover.SetChild(_identityMenu);
        _identityPopover.AddCssClass("glass");
        _identityPopover.SetHasArrow(false);
        _identityButton.SetPopover(_identityPopover);
        _identityButton.AddCssClass("identity");
        // Measured again once it is on screen, in the theme's own font.
        _identityButton.OnMap += (_, _) => FitButtonName();
        _identityButton.SetMarginStart(10);
        _identityButton.SetMarginEnd(10);
        _identityButton.SetMarginTop(12);
        _sidebar.Append(_identityButton);

        foreach (var list in new[] { _nav, _navFooter })
        {
            list.AddCssClass("navigation-sidebar");
            list.AddCssClass("studio-nav");
            list.SetSelectionMode(Gtk.SelectionMode.Single);
            // GTK selects every row the keyboard's focus reaches, and a selected row opens its page: Tab to the page's own
            // controls opened all the pages on the way, up to Settings. So only the current page's row can be selected
            // (ShowPage), and a click, Enter or Space opens another.
            list.OnRowActivated += (_, e) => ShowPage(e.Row.GetName());
            list.SetMarginStart(8);
            list.SetMarginEnd(8);
            var other = list == _nav ? _navFooter : _nav;
            list.OnRowSelected += (_, e) =>
            {
                if (e.Row?.GetName() is not { Length: > 0 } name || !_pageInfo.TryGetValue(name, out var p)) return;
                other.UnselectAll();
                if (!_syncingPages && _studioPages is { } pages)
                {
                    pages.Select(name);
                    if (pages.Current != name) { ApplyPages(); return; }
                }
                _pages.SetVisibleChildName(name);
                _title.SetText(p.Title);
            };
        }

        _nav.SetMarginTop(12);
        _navFooter.SetMarginBottom(12);
        // The pages scroll in the room above Settings, which stays at the very bottom, as in web Studio's sidebar. In a
        // plain box, a window shorter than the list (1366x768 at 150%) pushed Settings off the bottom of the window.
        _nav.SetValign(Gtk.Align.Start);
        _navScroll.SetPolicy(Gtk.PolicyType.Never, Gtk.PolicyType.Automatic);
        _navScroll.SetVexpand(true);
        _navScroll.SetChild(_nav);
        _sidebar.Append(_navScroll);
        _navFooter.SetVexpand(false);
        _sidebar.Append(_navFooter);

        // The header: the app's icon and name, the search pill (the web's .ah-search), the window controls.
        var header = _headerBar;
        header.AddCssClass("night");
        header.PackStart(brand);
        header.PackStart(HistoryButtons());
        BuildSearch(l["studio.videos.search"]);
        header.SetTitleWidget(_searchBox);
        var content = Adw.ToolbarView.New();
        if (!string.IsNullOrEmpty(banner))
        {
            var b = Adw.Banner.New(banner!);
            b.SetRevealed(true);
            content.AddTopBar(b);
        }

        BuildStates();
        // Each page has its own width: a GTK Stack is otherwise as wide as its widest page, hidden or not.
        _pages.SetHhomogeneous(false);
        _body.SetHhomogeneous(false);
        _body.SetVexpand(true);
        _body.SetHexpand(true);
        _body.AddCssClass("studio-content");
        _title.AddCssClass("title-1");
        _title.SetXalign(0);
        _title.SetSizeRequest(-1, Ui.PageTitleLine);
        _title.SetMarginStart(28);
        _title.SetMarginEnd(28);
        _title.SetMarginTop(20);
        _title.SetMarginBottom(4);
        var page = Gtk.Box.New(Gtk.Orientation.Vertical, 0);
        page.AddCssClass("studio-content");
        page.Append(_title);
        page.Append(_body);
        content.SetContent(page);
        content.SetHexpand(true);

        _columns.SetVexpand(true);
        _columns.Append(_sidebar);
        _columns.Append(content);
        _root.Append(header);
        _root.Append(_columns);
        Window.SetContent(_root);

        // After each layout, when the window has its new width: "default-width" arrives while GetWidth is still the old one,
        // so a window that snapped to half the screen in one step kept the full sidebar and the page was cut off.
        Window.OnRealize += (_, _) => Window.GetSurface()!.OnLayout += (_, _) =>
        {
            if (Window.GetWidth() is > 0 and var actual) SetRail(StudioWindowSize.IsRail(actual));
        };
        SetRail(StudioWindowSize.IsRail(width));

        // Ctrl+K or "/" jump into the search. Bubble phase: a field you're typing in takes "/" first.
        var shortcuts = Gtk.ShortcutController.New();
        shortcuts.SetScope(Gtk.ShortcutScope.Managed);
        shortcuts.AddShortcut(Gtk.Shortcut.New(Gtk.ShortcutTrigger.ParseString("<Control>k|slash|KP_Divide"), Gtk.CallbackAction.New((_, _) => FocusSearch())));
        // Alt+Left and Alt+Right: Back and Forward, as in a browser (the keys do not swap in Arabic, as in GNOME Web).
        shortcuts.AddShortcut(Gtk.Shortcut.New(Gtk.ShortcutTrigger.ParseString("<Alt>Left|<Alt>KP_Left"), Gtk.CallbackAction.New((_, _) => GoBack())));
        shortcuts.AddShortcut(Gtk.Shortcut.New(Gtk.ShortcutTrigger.ParseString("<Alt>Right|<Alt>KP_Right"), Gtk.CallbackAction.New((_, _) => GoForward())));
        Window.AddController(shortcuts);
        // The window opens at rest, as the web does (GTK would focus the first field, the search).
        Window.OnShow += (_, _) => GLib.Functions.IdleAdd(GLib.Constants.PRIORITY_LOW, () =>
        {
            Settle();
            return false;
        });

        _shell.PropertyChanged += (_, _) => Render();
        Render();
    }

    /// <summary>The update bar under the header, and the screen of an unsupported version in place of everything under it.</summary>
    public void UseUpdates(UpdateViews updates)
    {
        _updates = updates;
        _root.InsertChildAfter(updates.Bar, _root.GetFirstChild());
        _root.Append(updates.Forced);
        updates.ForcedChanged += ApplyForced;
        ApplyForced();
    }

    private void ApplyForced()
    {
        if (_updates is not { } updates) return;
        _identityPopover.Popdown();
        _columns.SetVisible(!updates.IsForced);
        Render();
        if (updates.IsForced) updates.FocusForced();
    }

    /// <summary>CI: whether the header search has keyboard focus (it must not when the window opens).</summary>
    public bool SearchHasFocus => Window.GetFocus() is { } f && (f == _searchText || f.IsAncestor(_searchBox));

    /// <summary>CI: whether any text field has keyboard focus (none may when the window opens).</summary>
    public bool FieldHasFocus => Window.GetFocus() is Gtk.Text or Gtk.Entry or Gtk.TextView or Gtk.SpinButton;

    /// <summary>Moves focus off the header search to the current page in the sidebar (already a tab stop).</summary>
    /// <summary>
    /// The window opens at rest, as the web does: GTK focuses the first field it finds (the header search,
    /// or a page's own search). Focus moves to the current page in the sidebar, which is already a tab stop.
    /// </summary>
    private void Settle()
    {
        if (!SearchHasFocus && !FieldHasFocus) return;
        if (_nav.GetSelectedRow() is { } row) row.GrabFocus();
        else Window.SetFocus(null);
    }

    /// <summary>
    /// Back and Forward, linked, after the app's name: the night header's flat icon buttons, insensitive (dimmed) while
    /// there is no page to go to. go-previous and go-next turn with the reading direction (in Arabic Back points right).
    /// </summary>
    private Gtk.Box HistoryButtons()
    {
        var box = _history;
        box.AddCssClass("linked");
        box.AddCssClass("history");
        box.SetValign(Gtk.Align.Center);
        box.SetMarginStart(6);
        foreach (var (button, name, tip, go) in new[]
        {
            (_back, _l["studio.nav.back"], _l["studio.nav.back.tip"], (Func<bool>)GoBack),
            (_forward, _l["studio.nav.forward"], _l["studio.nav.forward.tip"], (Func<bool>)GoForward),
        })
        {
            button.SetTooltipText(tip);
            Ui.Say(button, name);
            button.SetSensitive(false);
            button.OnClicked += (_, _) => go();
            box.Append(button);
        }

        _back.SetName("NavBackButton");
        _forward.SetName("NavForwardButton");
        return box;
    }

    /// <summary>Back and Forward are sensitive while there is a page to go to.</summary>
    private void RenderHistory()
    {
        _back.SetSensitive(_studioPages?.CanGoBack == true);
        _forward.SetSensitive(_studioPages?.CanGoForward == true);
    }

    /// <summary>Back (the header button, Alt+Left, a CI scene): the previous page shown. False when there is none.</summary>
    public bool GoBack() => _studioPages?.GoBack() == true;

    /// <summary>Forward (the header button, Alt+Right, a CI scene): the next page shown. False when there is none.</summary>
    public bool GoForward() => _studioPages?.GoForward() == true;

    /// <summary>CI: whether Back and Forward are sensitive.</summary>
    public (bool Back, bool Forward) HistoryEnabled => (_back.GetSensitive(), _forward.GetSensitive());

    /// <summary>The header search takes the keyboard (Control+K, "/", and a CI scene).</summary>
    public bool FocusSearch() => _searchBox.GetVisible() && _searchText != null && _searchText.GrabFocus();

    public Adw.ApplicationWindow Window { get; }

    private static byte[] ReadAll(Stream s)
    {
        using (s)
        using (var m = new MemoryStream())
        {
            s.CopyTo(m);
            return m.ToArray();
        }
    }

    /// <summary>The header's search was submitted: the Videos page searches for the text.</summary>
    public event EventHandler<string>? SearchRequested;

    /// <summary>The other language was chosen on the sign-in screen.</summary>
    public event EventHandler? LanguageSwitched;

    /// <summary>
    /// The web header's search field (<c>.ah-search</c>), shape and colour (StudioStyle.HeaderCss): a 40 px
    /// pill, the text 15 px with 16 px at its start, a 52 px search button at its end behind a divider.
    /// </summary>
    private void BuildSearch(string label)
    {
        var text = Gtk.Entry.New();
        text.SetPlaceholderText(label);
        text.SetHexpand(true);
        text.SetValign(Gtk.Align.Center);
        Ui.Named(text, label);
        var go = Gtk.Button.NewFromIconName("aun-system-search-symbolic");
        Ui.Named(go, label);
        void Submit()
        {
            ShowPage(StudioPages.Videos);
            SearchRequested?.Invoke(this, text.GetText());
        }

        text.OnActivate += (_, _) => Submit();
        _searchText = text;
        go.OnClicked += (_, _) => Submit();
        _searchBox.AddCssClass("header-search");
        _searchBox.SetOverflow(Gtk.Overflow.Hidden);
        _searchBox.SetSizeRequest((int)FawaneesHeader.SearchMaxWidth, (int)FawaneesHeader.SearchHeight);
        _searchBox.SetValign(Gtk.Align.Center);
        // Its own width (640, or 480 in the rail), centred: the entry's expand must not stretch it across the header.
        _searchBox.SetHalign(Gtk.Align.Center);
        _searchBox.SetHexpand(false);
        _searchBox.Append(text);
        _searchBox.Append(go);
    }

    /// <summary>The first display's size in logical pixels, or null when GDK has none.</summary>
    private static (int Width, int Height)? DisplaySize()
    {
        if (Gdk.Display.GetDefault()?.GetMonitors() is not { } monitors || monitors.GetNItems() == 0) return null;
        if (monitors.GetObject(0) is not Gdk.Monitor monitor) return null;
        monitor.GetGeometry(out var area);
        return area.Width > 0 && area.Height > 0 ? (area.Width, area.Height) : null;
    }

    private void SetRail(bool rail)
    {
        if (rail == _rail && _sidebar.GetWidth() > 0) return;
        _rail = rail;
        _searchBox.SetSizeRequest((int)(rail ? FawaneesHeader.SearchNarrowWidth : FawaneesHeader.SearchMaxWidth), (int)FawaneesHeader.SearchHeight);
        _sidebar.SetSizeRequest(rail ? RailWidth : SidebarWidth, -1);

        foreach (var p in _pageInfo.Values) ShowLabel(p.Label);
        _identityButton.SetMarginStart(rail ? 8 : 10);
        _identityButton.SetMarginEnd(rail ? 8 : 10);
        RenderIdentity();
    }

    public void AddPage(string name, string title, string icon, Gtk.Widget page)
    {
        // Each page scrolls itself (its root is a ScrolledWindow).
        _pages.AddNamed(page, name);
        var row = Gtk.ListBoxRow.New();
        row.SetName(name);
        var box = Gtk.Box.New(Gtk.Orientation.Horizontal, 14);
        box.Append(Gtk.Image.NewFromIconName(icon));
        var label = Gtk.Label.New(title);
        label.SetXalign(0);
        box.Append(label);
        ShowLabel(label);
        row.SetChild(box);
        row.SetTooltipText(title);
        row.SetSelectable(false);
        (name == StudioPages.Settings ? _navFooter : _nav).Append(row);
        _pageInfo[name] = (title, row, label);
    }

    public bool IsRail => _rail;

    /// <summary>CI: the sidebar is the one for the window's width now, also after the desktop resized it in one step.</summary>
    public bool RailFollowsWidth => _rail == StudioWindowSize.IsRail(Window.GetWidth());

    /// <summary>In the rail every page's icon is in the middle of its row; true without a rail (CI's scenarios ask).</summary>
    public bool RailIsCentered => !_rail || (_pageInfo.Values.Any(p => p.Row.GetVisible()) && _pageInfo.Values.Where(p => p.Row.GetVisible()).All(p =>
        p.Label.GetPrevSibling() is { } icon && icon.ComputeBounds(p.Row, out var at) && at.GetWidth() > 0
        && Math.Abs(at.GetX() + (at.GetWidth() / 2) - (p.Row.GetWidth() / 2.0)) <= 1));

    /// <summary>
    /// CI: what is wrong with the sidebar, or "" — Settings whole at its very bottom, and every page above Settings, in the
    /// list that scrolls above it, reachable by scrolling (the owner saw Analytics and other pages under Settings, 0.1.7).
    /// Tab does not change the page.
    /// </summary>
    public string SidebarProblem()
    {
        var problems = new List<string>();
        var height = _sidebar.GetHeight();
        if (!_navScroll.ComputeBounds(_sidebar, out var list) || !_navFooter.ComputeBounds(_sidebar, out var footer) || height <= 0) return "not laid out";
        if (footer.GetY() + footer.GetHeight() > height + 0.5) problems.Add($"Settings cut off ({(int)Math.Round(footer.GetY() + footer.GetHeight())} > {height})");
        if (height - (footer.GetY() + footer.GetHeight()) > 24) problems.Add("Settings not at the bottom");
        if (list.GetY() + list.GetHeight() > footer.GetY() + 0.5) problems.Add("the pages run under Settings");
        var scroll = _navScroll.GetVadjustment();
        foreach (var (name, (_, row, _)) in _pageInfo)
        {
            if (name == StudioPages.Settings || !row.GetVisible()) continue;
            if (row.GetParent() != _nav || !row.ComputeBounds(_nav, out var at)) problems.Add(name + " is not in the page list");
            else if (scroll != null && at.GetY() + at.GetHeight() > scroll.GetUpper() + 0.5) problems.Add(name + " can't be scrolled to");
        }

        var focus = Window.GetFocus();
        var page = SelectedPage;
        foreach (var pages in new[] { _nav, _navFooter })
        {
            while (pages.ChildFocus(Gtk.DirectionType.TabForward))
            {
                if (SelectedPage != page) problems.Add($"Tab opens {page = SelectedPage}");
            }
        }

        Window.SetFocus(focus);
        return string.Join("; ", problems);
    }

    /// <summary>A page's name beside its icon; in the rail the icon is alone, in the middle of its row.</summary>
    private void ShowLabel(Gtk.Label label)
    {
        label.SetVisible(!_rail);
        label.GetParent()!.SetHalign(_rail ? Gtk.Align.Center : Gtk.Align.Fill);
    }

    private string? SelectedPage => _nav.GetSelectedRow()?.GetName() ?? _navFooter.GetSelectedRow()?.GetName();

    /// <summary>Signs an account out after the in-app confirmation (Settings).</summary>
    public Task SignOut(StudioAccount account) => SignOutAsync(account);

    public void ShowPage(string name)
    {
        var info = _pageInfo.TryGetValue(name, out var p) && p.Row.GetVisible() ? p : _pageInfo.Values.FirstOrDefault(v => v.Row.GetVisible());
        if (info.Row == null) return;
        var list = info.Row.GetParent() == _navFooter ? _navFooter : _nav;
        foreach (var other in _pageInfo.Values) other.Row.SetSelectable(other.Row == info.Row);
        list.SelectRow(info.Row);
    }

    /// <summary>Hidden-when-off pages: a page whose feature is off leaves the sidebar, and the window shows <see cref="StudioPages.Current"/>.</summary>
    public void UsePages(StudioPages pages)
    {
        _studioPages = pages;
        pages.Changed += (_, _) => ApplyPages();
        ApplyPages();
    }

    private void ApplyPages()
    {
        if (_studioPages is not { } pages) return;
        RenderHistory();
        _syncingPages = true;
        try
        {
            foreach (var (name, info) in _pageInfo) info.Row.SetVisible(pages.IsVisible(name));
            if (SelectedPage != pages.Current) ShowPage(pages.Current);
        }
        finally
        {
            _syncingPages = false;
        }
    }

    /// <summary>For CI screenshots: open the identity menu (formerly the "Acting as" picker).</summary>
    public void OpenChannelPicker() => _identityButton.Popup();

    /// <summary>For CI screenshots: open the identity menu (formerly the account menu).</summary>
    public void OpenAccountMenu() => _identityButton.Popup();

    /// <summary>CI: with the menu open, every name in it and on the button that opens it is shown to its end, in no more room than its lines take.</summary>
    public bool IdentityNamesAreWhole => _identityNames.Count > 1 && _identityNames.All(n =>
        n.GetMapped() && !n.GetLayout().IsEllipsized() && n.GetHeight() <= (n.GetLayout().GetLineCount() * MenuNameLine) + 2);

    /// <summary>
    /// A menu button asks its child for a height without saying how wide it will be, so a label that may wrap asks for two
    /// lines even when its name fits on one. The name on the button may wrap only when it is wider than its room.
    /// </summary>
    private void FitButtonName()
    {
        if (_rail || _identityNames.FirstOrDefault() is not { } name) return;
        name.SetWrap(false);
        name.SetEllipsize(Pango.EllipsizeMode.None);
        name.SetMaxWidthChars(-1);
        name.Measure(Gtk.Orientation.Horizontal, -1, out _, out var natural, out _, out _);
        name.SetEllipsize(Pango.EllipsizeMode.End);
        name.SetMaxWidthChars(MenuNameChars);
        var wraps = natural > ButtonNameRoom;
        name.SetWrap(wraps);
        // GTK keeps room for all the lines a cut name may have, also when it does not wrap.
        name.SetLines(wraps ? 2 : -1);
    }

    /// <summary>For CI screenshots: show the sign-out confirmation for the active account.</summary>
    public void AskSignOut()
    {
        if (_shell.ActiveAccount is { } a) _ = SignOutAsync(a);
    }

    /// <summary>
    /// A sign-in or status state (Lantern Glass): the app's lantern icon in a gold glow, the title and
    /// text, and the action(s) in the card's footer, end-aligned.
    /// </summary>
    private Gtk.Widget Hero(string title, Gtk.Label body, Gtk.Widget? actions, Gtk.Widget? extra = null)
    {
        var content = Gtk.Box.New(Gtk.Orientation.Vertical, 12);
        // A fixed 112 px image: a Gtk.Picture grows with the card and filled the whole sign-in card.
        var icon = Gtk.Image.NewFromPaintable(Gdk.Texture.NewFromBytes(GLib.Bytes.New(ReadAll(StudioTheme.AppIcon()))));
        icon.SetPixelSize(112);
        icon.SetHalign(Gtk.Align.Center);
        icon.AddCssClass("hero-icon");
        icon.SetOverflow(Gtk.Overflow.Hidden);
        content.Append(icon);
        var heading = Gtk.Label.New(title);
        heading.AddCssClass("title-2");
        heading.SetWrap(true);
        heading.SetJustify(Gtk.Justification.Center);
        content.Append(heading);
        body.SetJustify(Gtk.Justification.Center);
        body.SetHalign(Gtk.Align.Center);
        body.SetXalign(0.5f);
        content.Append(body);
        if (extra != null) content.Append(extra);
        var card = Ui.Card(content, actions);
        card.AddCssClass("hero-card");
        card.SetSizeRequest(500, -1);
        card.SetHalign(Gtk.Align.Center);
        card.SetValign(Gtk.Align.Center);
        var stage = Gtk.Box.New(Gtk.Orientation.Vertical, 0);
        stage.AddCssClass("hero-stage");
        stage.SetVexpand(true);
        stage.Append(card);
        // Centred in the stage at its own height.
        card.SetVexpand(true);
        card.SetValign(Gtk.Align.Center);
        return stage;
    }

    private static Gtk.Widget Waiting()
    {
        var spinner = Gtk.Spinner.New();
        spinner.Start();
        spinner.SetSizeRequest(32, 32);
        spinner.SetHalign(Gtk.Align.Center);
        return spinner;
    }

    private void BuildStates()
    {
        var signIn = Ui.Button(_l["auth.signIn"], () => _ = _shell.SignInAsync(SignInMode.Default), "suggested-action");
        _signInError.SetJustify(Gtk.Justification.Center);
        // The other language by its own name, in the corner: before signing in there is no menu and no Settings.
        var language = Ui.Button(_l.OtherLanguageName, () => LanguageSwitched?.Invoke(this, EventArgs.Empty));
        language.SetHalign(Gtk.Align.End);
        language.SetValign(Gtk.Align.Start);
        language.SetMarginTop(16);
        language.SetMarginEnd(16);
        var signInStage = Gtk.Overlay.New();
        signInStage.SetChild(Hero(_l["studio.shell.signInTitle"], Ui.Label(_l["studio.shell.signInBody"], dim: true), signIn, _signInError));
        signInStage.AddOverlay(language);
        _body.AddNamed(signInStage, "signin");
        _body.AddNamed(Hero(_l["auth.signingIn"], Ui.Label("", dim: true), null, Waiting()), "signingin");
        _body.AddNamed(Hero(_l["studio.shell.loading"], Ui.Label("", dim: true), null, Waiting()), "loading");
        _body.AddNamed(Hero(_l["studio.shell.noChannelTitle"], Ui.Label(_l["studio.shell.noChannelBody"], dim: true), Ui.Button(_l["studio.shell.retry"], () => _ = _shell.RetryAsync(), "suggested-action")), "nochannel");
        _body.AddNamed(Hero(_l["studio.shell.errorTitle"], _errorText, Ui.Button(_l["studio.shell.retry"], () => _ = _shell.RetryAsync(), "suggested-action")), "error");
        _body.AddNamed(Hero(_l["studio.shell.reauthTitle"], _reauthText, Ui.Button(_l["auth.signIn"], () => _ = _shell.SignInAsync(SignInMode.Default), "suggested-action")), "reauth");
        _body.AddNamed(_pages, "studio");
    }

    private ChannelActionsViewModel? _channelActions;

    /// <summary>"No channel yet" becomes the web's first-channel form (StudioNoChannel): a name and Create channel.</summary>
    public void UseChannelActions(ChannelActionsViewModel actions)
    {
        _channelActions = actions;
        if (_body.GetChildByName("nochannel") is { } old) _body.Remove(old);
        var form = FirstChannelForm(actions);
        _body.AddNamed(Hero(_l["studio.noChannel.title"], Ui.Label(_l["studio.noChannel.body"], dim: true), form), "nochannel");
        // A card's footer puts its buttons at the end. A form is no row of buttons: it stands in the middle, under the title.
        form.SetHalign(Gtk.Align.Center);
        Render();
    }

    private Gtk.Widget FirstChannelForm(ChannelActionsViewModel a)
    {
        var form = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
        form.SetHalign(Gtk.Align.Center);
        form.SetSizeRequest(320, -1);
        var name = Gtk.Entry.New();
        name.SetMaxLength(StudioChannelsClient.MaxNameLength);
        name.SetText(a.NewName);
        name.OnChanged += (_, _) => a.NewName = name.GetText();
        name.OnActivate += (_, _) =>
        {
            if (a.CanCreate) _ = a.CreateAsync();
        };
        form.Append(Ui.LabelledAbove(_l["studio.noChannel.nameLabel"], name));
        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        row.SetHalign(Gtk.Align.Center);
        var create = Ui.Button(_l["studio.noChannel.create"], () => _ = a.CreateAsync(), "suggested-action");
        row.Append(create);
        row.Append(Ui.Button(_l["studio.shell.retry"], () => _ = _shell.RetryAsync()));
        form.Append(row);
        var error = Ui.Label("", start: false);
        error.AddCssClass("error");
        error.SetJustify(Gtk.Justification.Center);
        form.Append(error);
        void Sync()
        {
            create.SetSensitive(a.CanCreate);
            if (name.GetText() != a.NewName) name.SetText(a.NewName);
            Ui.Status(error, a.CreateError(_l));
        }
        a.PropertyChanged += (_, _) => Sync();
        Sync();
        return form;
    }

    private void Render()
    {
        var state = _shell.State;
        _body.SetVisibleChildName(state switch
        {
            ShellState.SignedOut => "signin",
            ShellState.SigningIn => "signingin",
            ShellState.Loading => "loading",
            ShellState.NoChannel => "nochannel",
            ShellState.Error => "error",
            ShellState.NeedsReauth => "reauth",
            _ => "studio",
        });
        var ready = state == ShellState.Ready;
        _sidebar.SetVisible(ready);
        // Back and Forward come and go with the search: not on the sign-in, loading or error screens, or a forced update.
        _searchBox.SetVisible(ready && _updates?.IsForced != true);
        _history.SetVisible(_searchBox.GetVisible());
        if (ready && !_readySettled)
        {
            // The signed-in Studio replaces the sign-in state: settle once its widgets exist.
            _readySettled = true;
            GLib.Functions.IdleAdd(GLib.Constants.PRIORITY_LOW, () =>
            {
                Settle();
                return false;
            });
        }
        _title.SetVisible(ready);
        if (!ready) _title.SetText(_l["studio.name"]);
        else if (SelectedPage is { } name && _pageInfo.TryGetValue(name, out var p)) _title.SetText(p.Title);
        _signInError.SetText(_shell.ErrorKey is { } k && state == ShellState.SignedOut ? _l[k] : "");
        _errorText.SetText(_shell.ErrorKey is { } e ? _l[e] : "");
        _reauthText.SetText(_l.Format("studio.shell.reauthBody", Localizer.Isolate(_shell.ActiveAccountName ?? "")));
        RenderIdentity();
    }

    /// <summary>The sidebar button (the acting identity) and the one identity menu it opens.</summary>
    private void RenderIdentity()
    {
        string T(string k) => _l[k];
        var channels = IdentityMenu.Channels(_shell.Channels, _shell.ActiveChannel, T, _l.Separator);
        var people = IdentityMenu.Accounts(_shell.AccountList, _shell.ActiveAccount, a => _shell.NameOf(a), T, _l.Separator);
        var current = IdentityMenu.Current(channels, people);
        _identityButton.SetVisible(current != null);
        _identityNames.Clear();
        if (current == null) return;

        Ui.Named(_identityButton, _l.Format(ActingAs.ButtonNameKey, current.Name));
        var face = Row(current, 36);
        if (_rail)
        {
            // The rail shows the logo only.
            while (face.GetLastChild() is { } last && last != face.GetFirstChild()) face.Remove(last);
        }
        else
        {
            var chevron = Gtk.Image.NewFromIconName("aun-pan-down-symbolic");
            chevron.AddCssClass("dim-label");
            face.Append(chevron);
        }

        _identityButton.SetChild(face);
        FitButtonName();

        Ui.Clear(_identityMenu);
        if (channels.Count > 0)
        {
            _identityMenu.Append(Heading(_l[IdentityMenu.ChannelsHeadingKey]));
            foreach (var r in channels)
            {
                var channel = _shell.Channels.First(c => c.Id == r.Id);
                _identityMenu.Append(MenuRow(r, () => _shell.SelectChannel(channel)));
            }
        }

        if (people.Count > 0)
        {
            _identityMenu.Append(Gtk.Separator.New(Gtk.Orientation.Horizontal));
            _identityMenu.Append(Heading(_l[IdentityMenu.AccountsHeadingKey]));
            foreach (var r in people)
            {
                var row = MenuRow(r, () => _ = _shell.SwitchAccountAsync(r.Id));
                Ui.Named(row, _l.Format("studio.shell.switchTo", r.Name));
                _identityMenu.Append(row);
            }
        }

        _identityMenu.Append(Gtk.Separator.New(Gtk.Orientation.Horizontal));
        _identityMenu.Append(MenuAction(_l["settings.themeAndLanguage"], "aun-preferences-system-symbolic", () => ShowPage(StudioPages.Settings)));
        _identityMenu.Append(MenuAction(_l["studio.shell.addAccount"], "aun-list-add-symbolic", () => _ = _shell.SignInAsync(SignInMode.AddAccount)));
        if (_shell.ActiveAccount is { } active)
        {
            var signOut = MenuAction(_l.Format("studio.shell.signOutOf", _shell.NameOf(active).Replace(' ', '\u00A0')), "aun-system-log-out-symbolic", () => _ = SignOutAsync(active));
            signOut.AddCssClass("danger");
            _identityMenu.Append(signOut);
        }
    }

    private const int MenuNameChars = 16;

    /// <summary>The sidebar without the button's margins and padding (10 each side), the logo, the chevron and the gaps.</summary>
    private const int ButtonNameRoom = SidebarWidth - 20 - 20 - 36 - 10 - 10 - 16;

    /// <summary>Line boxes of the account menu (glass.css .menu-*), identical for both scripts.</summary>
    private const int MenuNameLine = 20, MenuTagLine = 18, MenuActionLine = 22, MenuHeadingLine = 18;

    private static Gtk.Label Heading(string text)
    {
        var heading = Gtk.Label.New(text);
        heading.SetXalign(0);
        heading.AddCssClass("identity-heading");
        heading.AddCssClass("menu-heading");
        heading.SetSizeRequest(-1, MenuHeadingLine);
        return heading;
    }

    private Gtk.Button MenuRow(IdentityRow r, Action pick)
    {
        var row = Row(r, 32);
        if (r.IsActive)
        {
            var check = Gtk.Image.NewFromIconName("aun-object-select-symbolic");
            check.AddCssClass("check");
            row.Append(check);
        }

        var button = Gtk.Button.New();
        button.SetChild(row);
        button.AddCssClass("flat");
        button.AddCssClass("identity-row");
        if (r.IsActive) button.AddCssClass("active");
        Ui.Named(button, r.AccessibleName);
        button.OnClicked += (_, _) =>
        {
            _identityPopover.Popdown();
            pick();
        };
        return button;
    }

    private Gtk.Button MenuAction(string text, string icon, Action click)
    {
        var box = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        var image = Gtk.Image.NewFromIconName(icon);
        image.SetSizeRequest(32, -1);
        box.Append(image);
        // Wraps to the menu's width instead of cutting the account name short («تسجيل الخروج من Ami…»); a small natural
        // width keeps a long name from widening the menu past the sidebar. The sign-out item joins the name's words with
        // no-break spaces, so the name moves to the next line whole ("Sign out of" / "Noor Channel").
        var label = Gtk.Label.New(text);
        label.SetXalign(0);
        label.SetWrap(true);
        label.BreakWithoutHyphen();
        label.SetMaxWidthChars(12);
        label.SetHexpand(true);
        // A fixed 22 px per line (glass.css .menu-action), so the wrapped sign-out item is as tall in Arabic as in English.
        label.AddCssClass("menu-action");
        label.SetSizeRequest(-1, MenuActionLine);
        box.Append(label);
        var button = Gtk.Button.New();
        button.SetChild(box);
        button.AddCssClass("flat");
        button.AddCssClass("identity-row");
        button.OnClicked += (_, _) =>
        {
            _identityPopover.Popdown();
            click();
        };
        return button;
    }

    /// <summary>Logo (initials until the picture loads), name and the small tag ("Channel", "Personal").</summary>
    private Gtk.Box Row(IdentityRow r, int logoSize)
    {
        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 10);
        var logo = Ui.Avatar(r.Initials, r.AvatarUrl is { Length: > 0 } url && _logos.TryGetValue(url, out var texture) ? texture : null, logoSize, r.Kind == IdentityKind.Account);
        if (r.AvatarUrl is { Length: > 0 } u && !_logos.ContainsKey(u)) _ = LoadLogoAsync(u);

        row.Append(logo);
        var text = Gtk.Box.New(Gtk.Orientation.Vertical, 0);
        text.SetValign(Gtk.Align.Center);
        text.SetHexpand(true);
        var name = Gtk.Label.New(r.Name);
        name.SetXalign(0);
        // The name has all the row leaves it. A longer one goes on to a second line, and only then is cut short.
        name.SetWrap(true);
        name.SetWrapMode(Pango.WrapMode.Word);
        name.SetLines(2);
        name.SetEllipsize(Pango.EllipsizeMode.End);
        // Natural width capped so a long name does not widen the menu past the sidebar.
        name.SetMaxWidthChars(MenuNameChars);
        name.AddCssClass("heading");
        name.AddCssClass("menu-name");
        name.SetSizeRequest(-1, MenuNameLine);
        _identityNames.Add(name);
        var tag = Gtk.Label.New(r.Tag);
        tag.SetXalign(0);
        tag.AddCssClass("identity-tag");
        tag.AddCssClass("menu-tag");
        tag.SetSizeRequest(-1, MenuTagLine);
        text.Append(name);
        text.Append(tag);
        row.Append(text);
        return row;
    }

    private async Task LoadLogoAsync(string url)
    {
        if (!_logosLoading.Add(url)) return;
        try
        {
            var data = await Http.GetByteArrayAsync(url);
            _logos[url] = Gdk.Texture.NewFromBytes(GLib.Bytes.New(data));
            RenderIdentity();
        }
        catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException || ex is GLib.GException)
        {
            // A logo that doesn't load leaves the initials.
            Logger.Warn("identity logo did not load", ex);
        }
    }

    private async Task SignOutAsync(StudioAccount account)
    {
        var ok = await Confirm.AskAsync(Window, _l.Format("studio.shell.signOutTitle", Localizer.Isolate(_shell.NameOf(account))), _l["studio.shell.signOutBody"], _l["auth.signOut"], _l["common.cancel"]);
        if (!ok) return;
        try
        {
            await _shell.SignOutAsync(account.UserId);
        }
        catch (Exception ex) when (ex is IOException || ex is InvalidOperationException)
        {
            Logger.Error("sign-out failed", ex);
        }
    }
}
