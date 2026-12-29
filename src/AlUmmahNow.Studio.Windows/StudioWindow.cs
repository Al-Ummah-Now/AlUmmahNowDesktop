using AlUmmahNow.App.ViewModels;
using AlUmmahNow.Notifications;
using AlUmmahNow.App.Theme;
using AlUmmahNow.Contrast;
using System.Runtime.InteropServices;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Passkeys;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Shell;
using AlUmmahNow.Updates.Views;
using AlUmmahNow.Windowing;
using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace AlUmmahNow.Studio.WindowsApp;

/// <summary>
/// The Studio window (Lantern Glass): Mica window; a night title bar with the lantern string, the app
/// name, video search and the caption buttons; an Acrylic sidebar headed by the one identity menu
/// (channels and people) with the pages under it, an icon rail in narrow windows; the page with its
/// title. Sign-in, loading and error states replace the sidebar and page.
/// </summary>
internal sealed class StudioWindow
{
    private static readonly Logger Logger = Log.For("ui");
    private const double SidebarWidth = 264;
    private const double RailWidth = 72;

    private readonly Grid _headerRow = new() { Padding = new Thickness(14, 0, 0, 0) };

    public void AttachNotifications(NotificationsSession notifications, Action<AlUmmahNow.CoreBridge.NotificationEntry> open)
    {
        var button = HistoryButton("\uEA8F", _l["notifications.title"], _l["notifications.title"], "NotificationsBell", "", null);
        button.Width = 64;
        button.Margin = new Thickness(4, 0, 6, 0);
        button.HorizontalAlignment = HorizontalAlignment.Right;
        button.VerticalAlignment = VerticalAlignment.Center;
        button.IsEnabled = true;
        _notifications = new NotificationsView(button, notifications, _l, open);
        Grid.SetColumn(button, 2);
        _headerRow.Children.Add(button);
        button.SizeChanged += (_, _) => UpdatePassthrough();
        notifications.Changed += () =>
        {
            SizeSearch();
            UpdatePassthrough();
        };
    }

    private NotificationsView? _notifications;
    public bool NotificationsVisible => _notifications?.Button.Visibility == Visibility.Visible;
    public bool NotificationsInboxLoaded => _notifications?.IsInboxLoaded == true;
    public bool CanOpenNotifications => _notifications?.CanShow == true;
    public string NotificationsCaptureState => _notifications?.CaptureState ?? "missing";
    public void OpenNotifications() => _notifications?.Show();

    private readonly Localizer _l;
    private readonly StudioShellViewModel _shell;
    private readonly FlowDirection _direction;
    private readonly Grid _body = new();
    private readonly Grid _studio = new();
    private readonly Border _sidebar;
    private readonly ListView _nav = new() { SelectionMode = ListViewSelectionMode.Single, IsItemClickEnabled = false };
    // Settings sits at the foot of the sidebar.
    private readonly ListView _navFooter = new() { SelectionMode = ListViewSelectionMode.Single, IsItemClickEnabled = false };
    private readonly ContentControl _page = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly TextBlock _pageTitle = new() { FontSize = 26, FontWeight = Microsoft.UI.Text.FontWeights.Bold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Dictionary<string, (FrameworkElement Page, string Title, ListViewItem Item, TextBlock Label)> _pages = new();
    private readonly Button _identityButton = new() { HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly Flyout _identityFlyout = new() { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft };
    private readonly Border _search;
    private TextBox? _searchText;
    private bool _readySettled;
    private bool _keepSearchFocus;
    private readonly Grid _titleBar = new() { Height = 48 };
    // Back and Forward beside the app's name (owner 2026-12-07); they follow StudioPages.History.
    private Button _back = null!;
    private Button _forward = null!;
    private TextBlock _name = null!;
    private readonly StackPanel _app = new() { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _history = new() { Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
    private readonly List<ListViewItem> _order = new();
    private StudioPages? _studioPages;
    private bool _syncingPages;
    private bool _rail;
    private readonly StackPanel _notices = new();
    private readonly Grid _root;
    private UpdateViews? _updates;
    // The web Fawanees header's colours for the app's theme (Light or Dark), from the registry's web tokens.
    private readonly FawaneesHeader _header = FawaneesHeader.For(Application.Current.RequestedTheme == ApplicationTheme.Dark);

    public StudioWindow(Localizer l, StudioShellViewModel shell, string? banner)
    {
        _l = l;
        _shell = shell;
        _direction = l.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

        Window = new Window { Title = l["studio.name"], SystemBackdrop = new MicaBackdrop() };
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(Window);
        WindowLayout.Apply(hwnd, l.IsRtl);

        _search = SearchPill(l["studio.videos.search"], text =>
        {
            ShowPage(StudioPages.Videos);
            SearchRequested?.Invoke(this, text);
        });

        BuildTitleBar();
        _identityButton.Flyout = _identityFlyout;
        _identityButton.Style = IdentityButtonStyle();
        AutomationProperties.SetAutomationId(_identityButton, "IdentityMenu");
        _identityFlyout.FlyoutPresenterStyle = MenuStyle();

        foreach (var list in new[] { _nav, _navFooter })
        {
            var other = list == _nav ? _navFooter : _nav;
            list.SelectionChanged += (_, _) =>
            {
                if (list.SelectedItem is not ListViewItem { Tag: string name } || !_pages.TryGetValue(name, out var p)) return;
                other.SelectedItem = null;
                if (!_syncingPages && _studioPages is { } pages)
                {
                    pages.Select(name);
                    if (pages.Current != name) { ApplyPages(); return; }
                }
                // One scroll host per page, made once: a page is a XAML child of its host for good. A new host on
                // every visit threw "Element is already the child of another element" (COMException) when the page
                // came back while its previous host still held it, which closed Studio (Upload, 0.1.7).
                var host = HostOf(name, p.Page);
                if (!ReferenceEquals(_page.Content, host)) _page.Content = host;
                _pageTitle.Text = p.Title;
                PageSwitches++;
            };
        }

        var side = new Grid { Padding = new Thickness(10, 12, 10, 12) };
        side.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        side.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        side.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(_navFooter, 2);
        side.Children.Add(_navFooter);
        side.Children.Add(LanternGlass.WithGlow(_identityButton, 12, 0.28f, 22f));
        Grid.SetRow(_nav, 1);
        _nav.Margin = new Thickness(0, 14, 0, 0);
        side.Children.Add(_nav);
        _sidebar = new Border
        {
            Background = LanternGlass.Res("StudioSidebarBrush"),
            BorderBrush = LanternGlass.Res("StudioEdgeBrush"),
            BorderThickness = new Thickness(0, 0, 1, 0),
            Child = side,
            Width = SidebarWidth,
        };

        var main = new Grid();
        main.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        main.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var heading = new Border { Padding = new Thickness(28, 20, 28, 10), Child = _pageTitle };
        AutomationProperties.SetHeadingLevel(_pageTitle, AutomationHeadingLevel.Level1);
        main.Children.Add(heading);
        Grid.SetRow(_page, 1);
        main.Children.Add(_page);

        _studio.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _studio.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _studio.Children.Add(_sidebar);
        Grid.SetColumn(main, 1);
        _studio.Children.Add(main);

        var root = _root = new Grid { FlowDirection = _direction, Background = LanternGlass.Res("StudioPageBrush") };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.Children.Add(_titleBar);
        if (!string.IsNullOrEmpty(banner))
        {
            var info = new InfoBar { IsOpen = true, IsClosable = false, Severity = InfoBarSeverity.Informational, Message = banner };
            _notices.Children.Add(info);
        }

        Grid.SetRow(_notices, 1);
        root.Children.Add(_notices);

        Grid.SetRow(_body, 2);
        root.Children.Add(_body);
        // Every brush follows high contrast itself: no box behind a text, which hid the selected page's highlight
        root.HighContrastAdjustment = ElementHighContrastAdjustment.None;
        Window.Content = root;

        // The window opens at rest, as the web does: WinUI focuses the first field (the search), so focus
        // moves to the page list once, which is already a tab stop (Tab order unchanged).
        root.Loaded += (_, _) => Window.DispatcherQueue.TryEnqueue(Settle);
        // Ctrl+K or "/" jump into the search; "/" only when you're not typing in a field.
        root.KeyboardAcceleratorPlacementMode = Microsoft.UI.Xaml.Input.KeyboardAcceleratorPlacementMode.Hidden;
        var ctrlK = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = global::Windows.System.VirtualKey.K, Modifiers = global::Windows.System.VirtualKeyModifiers.Control };
        ctrlK.Invoked += (_, e) => e.Handled = FocusSearch();
        root.KeyboardAccelerators.Add(ctrlK);
        foreach (var key in new[] { (global::Windows.System.VirtualKey)191, global::Windows.System.VirtualKey.Divide })
        {
            var slash = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = key };
            slash.Invoked += (_, e) => e.Handled = !Typing() && FocusSearch();
            root.KeyboardAccelerators.Add(slash);
        }

        // Alt+Left and Alt+Right: Back and Forward, as in a browser (the keys do not swap in Arabic, as in Edge).
        foreach (var (key, forward) in new[] { (global::Windows.System.VirtualKey.Left, false), (global::Windows.System.VirtualKey.Right, true) })
        {
            var go = new Microsoft.UI.Xaml.Input.KeyboardAccelerator { Key = key, Modifiers = global::Windows.System.VirtualKeyModifiers.Menu };
            go.Invoked += (_, e) => e.Handled = forward ? GoForward() : GoBack();
            root.KeyboardAccelerators.Add(go);
        }

        Window.ExtendsContentIntoTitleBar = true;
        Window.SetTitleBar(_titleBar);
        var titleBar = Window.AppWindow.TitleBar;
        titleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        PaintCaption(titleBar);
        SystemBrushes.Painted += () =>
        {
            PaintCaption(titleBar);
            RenderIdentity();
        };

        // A minimum size instead of a phone layout: nothing clips or truncates at any size it can take.
        // Never larger than the display it opens on (work area, physical pixels): at 150% a laptop's is smaller than the minimum.
        var scale = GetDpiForWindow(hwnd) / 96.0;
        var work = DisplayArea.GetFromWindowId(Window.AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        var (initialWidth, initialHeight) = StudioWindowSize.Initial(AlUmmahNow.App.Demo.DemoHooks.WindowSize);
        // CI: a scaled laptop's work area (1366x768 at 150% is 911x480 effective pixels) on the runner's 100% display.
        var (workWidth, workHeight) = StudioWindowSize.Parse(AlUmmahNow.App.Demo.DemoHooks.WorkArea) is { } simulated
            ? ((double)simulated.Width, (double)simulated.Height)
            : (work.Width / scale, work.Height / scale);
        var (minWidth, minHeight, width, height) = StudioWindowSize.Fit(initialWidth, initialHeight, workWidth, workHeight);
        if (Window.AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = (int)Math.Ceiling(minWidth * scale);
            presenter.PreferredMinimumHeight = (int)Math.Ceiling(minHeight * scale);
        }

        var size = new global::Windows.Graphics.SizeInt32(Math.Min((int)Math.Ceiling(width * scale), work.Width), Math.Min((int)Math.Ceiling(height * scale), work.Height));
        Window.AppWindow.Resize(size);
        // Where Windows placed it, unless that runs off the display: then in its middle
        var at = Window.AppWindow.Position;
        if (at.X < work.X || at.Y < work.Y || at.X + size.Width > work.X + work.Width || at.Y + size.Height > work.Y + work.Height)
            Window.AppWindow.Move(new global::Windows.Graphics.PointInt32(work.X + (work.Width - size.Width) / 2, work.Y + (work.Height - size.Height) / 2));
        Window.SizeChanged += (_, e) => SetRail(StudioWindowSize.IsRail(e.Size.Width));
        SetRail(StudioWindowSize.IsRail(width));

        _shell.PropertyChanged += (_, _) => Render();
        Render();
    }

    /// <summary>The caption buttons over the header band, which is night blue in Light and Dark, so their glyphs are always light.</summary>
    private void PaintCaption(AppWindowTitleBar bar)
    {
        var high = LanternGlass.IsHighContrast;
        Color C(Rgba color, HighContrastRole role) => high ? SystemBrushes.ColorOf(role) : LanternGlass.C(color);
        bar.ButtonBackgroundColor = Colors.Transparent;
        bar.ButtonInactiveBackgroundColor = Colors.Transparent;
        // The web header's icon, hover and pressed colours (nav-icon, nav-hover, nav-active-*).
        bar.ButtonForegroundColor = C(_header.Icon, HighContrastRole.Text);
        bar.ButtonInactiveForegroundColor = C(_header.Icon, HighContrastRole.Text);
        bar.ButtonHoverBackgroundColor = C(_header.Hover, HighContrastRole.Highlight);
        bar.ButtonHoverForegroundColor = C(_header.Text, HighContrastRole.HighlightText);
        bar.ButtonPressedBackgroundColor = C(_header.ActiveBackground, HighContrastRole.Highlight);
        bar.ButtonPressedForegroundColor = C(_header.ActiveText, HighContrastRole.HighlightText);
    }

    public Window Window { get; }

    /// <summary>The update bar under the header, and the screen of an unsupported version in place of everything under it.</summary>
    public void UseUpdates(UpdateViews updates)
    {
        _updates = updates;
        _notices.Children.Insert(0, updates.Bar);
        Grid.SetRow(updates.Forced, 1);
        Grid.SetRowSpan(updates.Forced, 2);
        _root.Children.Add(updates.Forced);
        updates.ForcedChanged += ApplyForced;
        ApplyForced();
    }

    private void ApplyForced()
    {
        if (_updates is not { } updates) return;
        _identityFlyout.Hide();
        _notices.Visibility = _body.Visibility = updates.IsForced ? Visibility.Collapsed : Visibility.Visible;
        Render();
        if (updates.IsForced) updates.FocusForced();
    }

    /// <summary>CI: whether the header search has keyboard focus (it must not when the window opens).</summary>
    public bool SearchHasFocus => _searchText?.XamlRoot is { } r && ReferenceEquals(Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(r), _searchText);

    /// <summary>CI: whether a dialog or a menu is open.</summary>
    public bool HasPopup => Window.Content?.XamlRoot is { } r && VisualTreeHelper.GetOpenPopupsForXamlRoot(r).Count > 0;

    /// <summary>How many popups are open (a menu with its submenu open counts two).</summary>
    public int PopupCount => Window.Content?.XamlRoot is { } r ? VisualTreeHelper.GetOpenPopupsForXamlRoot(r).Count : 0;

    /// <summary>CI: whether the pointer is over the header search.</summary>
    public bool SearchIsHovered { get; private set; }

    /// <summary>Moves focus off the header search when the window (or the signed-in Studio) first appears.</summary>
    /// <summary>CI: whether any text field has keyboard focus (none may when the window opens).</summary>
    public bool FieldHasFocus => Typing();

    private void Settle()
    {
        if (_keepSearchFocus) return;
        // The header search, or a page's own field (WinUI focuses the first one it finds).
        if (!SearchHasFocus && !Typing()) return;
        if (_nav.SelectedItem is ListViewItem selected) selected.Focus(FocusState.Programmatic);
        else _nav.Focus(FocusState.Programmatic);
    }

    private bool Typing() => Window.Content?.XamlRoot is { } r && Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(r) is TextBox or PasswordBox or RichEditBox or AutoSuggestBox;

    /// <summary>CI: whether the header search is visible and laid out so it can take keyboard focus.</summary>
    public bool CanFocusSearch => _search.Visibility == Visibility.Visible && _searchText is { IsLoaded: true, ActualWidth: > 0 };

    /// <summary>The header search takes the keyboard (Control+K, "/", and a CI scene).</summary>
    public bool FocusSearch()
    {
        if (_search.Visibility != Visibility.Visible || _searchText is not { IsLoaded: true }) return false;
        _keepSearchFocus = true;
        return _searchText.Focus(FocusState.Keyboard);
    }

    /// <summary>The title-bar search was submitted: the Videos page searches for the text.</summary>
    public event EventHandler<string>? SearchRequested;

    /// <summary>The other language was chosen on the sign-in screen.</summary>
    public event EventHandler? LanguageSwitched;

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    private void BuildTitleBar()
    {
        _titleBar.Children.Add(LanternGlass.NightBand(_header));
        var row = _headerRow;
        // The app's name with Back and Forward and the bell take their own width; the search has the room between them
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        // Room for the caption buttons (138 px at 100 %), on whichever side Windows draws them.
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(146) });
        var app = _app;
        // The videos app's icon (the owner's art, as is).
        var icon = new Image { Width = 22, Height = 22 };
        var bitmap = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage { DecodePixelWidth = 44 };
        Ui.LoadBitmap(bitmap, StudioTheme.AppIcon, "load title bar icon");
        icon.Source = bitmap;
        app.Children.Add(icon);
        app.Children.Add(_name = new TextBlock { Text = _l["studio.name"], Foreground = LanternGlass.Brush(LanternGlass.C(_header.Text), HighContrastRole.Text), FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center });
        var history = _history;
        _back = HistoryButton("\uE72B", _l["studio.nav.back"], _l["studio.nav.back.tip"], "NavBackButton", "Alt+Left", () => GoBack());
        _forward = HistoryButton("\uE72A", _l["studio.nav.forward"], _l["studio.nav.forward.tip"], "NavForwardButton", "Alt+Right", () => GoForward());
        history.Children.Add(_back);
        history.Children.Add(_forward);
        app.Children.Add(history);
        row.Children.Add(app);
        Grid.SetColumn(_search, 1);
        row.Children.Add(_search);
        _titleBar.Children.Add(row);
        // The search box and Back and Forward take clicks; the rest of the band drags the window.
        _search.SizeChanged += (_, _) => UpdatePassthrough();
        history.SizeChanged += (_, _) => UpdatePassthrough();
        _titleBar.SizeChanged += (_, _) =>
        {
            SizeSearch();
            UpdatePassthrough();
        };
        app.SizeChanged += (_, _) => SizeSearch();
        RenderHistory();
    }

    /// <summary>
    /// Back or Forward on the night band: a 36 px square button in the header's icon colour, nav-hover on hover and
    /// nav-active on press, as the caption buttons beside it; greyed while there is no page to go to. The arrow turns
    /// with the reading direction (in Arabic Back points right). Disabled, the arrow is the icon colour at 40 % alpha,
    /// and the system's GrayText in high contrast: no opacity, which high contrast does not allow.
    /// </summary>
    private Button HistoryButton(string glyph, string name, string tip, string id, string keys, Action? click)
    {
        var h = _header;
        var clear = new SolidColorBrush(Colors.Transparent);
        var icon = LanternGlass.Brush(LanternGlass.C(h.Icon), HighContrastRole.Text);
        var button = new Button
        {
            Width = 36,
            Height = 32,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(6),
            Background = clear,
            BorderThickness = new Thickness(0),
            Foreground = icon,
            IsEnabled = false,
            Content = new FontIcon { Glyph = glyph, FontSize = 14, MirroredWhenRightToLeft = true },
        };
        button.Resources["ButtonBackgroundPointerOver"] = LanternGlass.Brush(LanternGlass.C(h.Hover), HighContrastRole.Highlight);
        button.Resources["ButtonBackgroundPressed"] = LanternGlass.Brush(LanternGlass.C(h.ActiveBackground), HighContrastRole.Highlight);
        button.Resources["ButtonBackgroundDisabled"] = clear;
        button.Resources["ButtonForegroundPointerOver"] = LanternGlass.Brush(LanternGlass.C(h.Text), HighContrastRole.HighlightText);
        button.Resources["ButtonForegroundPressed"] = LanternGlass.Brush(LanternGlass.C(h.ActiveText), HighContrastRole.HighlightText);
        button.Resources["ButtonForegroundDisabled"] = SystemBrushes.Disabled(LanternGlass.C(h.Icon.WithAlpha(0.4)));
        button.Resources["ButtonBorderBrushPointerOver"] = clear;
        button.Resources["ButtonBorderBrushPressed"] = clear;
        button.Resources["ButtonBorderBrushDisabled"] = clear;
        AutomationProperties.SetName(button, name);
        AutomationProperties.SetAutomationId(button, id);
        AutomationProperties.SetAcceleratorKey(button, keys);
        ToolTipService.SetToolTip(button, tip);
        if (click != null) button.Click += (_, _) => click();
        return button;
    }

    /// <summary>Back and Forward are enabled while there is a page to go to; greyed (GrayText in high contrast) when not.</summary>
    private void RenderHistory()
    {
        if (_back == null) return;
        _back.IsEnabled = _studioPages?.CanGoBack == true;
        _forward.IsEnabled = _studioPages?.CanGoForward == true;
    }

    /// <summary>Back (the header button, Alt+Left, a CI scene): the previous page shown. False when there is none.</summary>
    public bool GoBack() => _studioPages?.GoBack() == true;

    /// <summary>Forward (the header button, Alt+Right, a CI scene): the next page shown. False when there is none.</summary>
    public bool GoForward() => _studioPages?.GoForward() == true;

    /// <summary>CI: whether Back and Forward are enabled.</summary>
    public (bool Back, bool Forward) HistoryEnabled => (_back.IsEnabled, _forward.IsEnabled);

    /// <summary>
    /// The web header's search field (<c>.ah-search</c>), shape and colour: a 40 px pill with a 1 px
    /// nav-search-border (2 px upload-focus ring while typing), the text 15 px with 16 px at its start,
    /// and a 52 px search button at its end behind a 1 px divider, nav-icon with nav-hover on hover.
    /// </summary>
    private Border SearchPill(string label, Action<string> submit)
    {
        var h = _header;
        var border = LanternGlass.Brush(LanternGlass.C(h.SearchBorder), HighContrastRole.Text);
        var text = new TextBox
        {
            PlaceholderText = label,
            // Empty, it has no direction to detect: in Arabic the caret was at the far end, away from the placeholder
            TextReadingOrder = TextReadingOrder.UseFlowDirection,
            TextAlignment = TextAlignment.Start,
            // The style sets its own, over the field's resources
            PlaceholderForeground = LanternGlass.Brush(LanternGlass.C(h.SearchPlaceholder), HighContrastRole.Text),
            FontSize = FawaneesHeader.SearchFontSize,
            VerticalAlignment = VerticalAlignment.Center,
            Padding = new Thickness(FawaneesHeader.SearchTextInset, 0, 8, 0),
            BorderThickness = new Thickness(0),
            MinHeight = 0,
        };
        // Lightweight styling: no box of its own; the pill draws the field.
        var clear = new SolidColorBrush(Colors.Transparent);
        foreach (var state in new[] { "", "PointerOver", "Focused" })
        {
            text.Resources["TextControlBackground" + state] = clear;
            text.Resources["TextControlBorderBrush" + state] = clear;
            text.Resources["TextControlForeground" + state] = LanternGlass.Brush(LanternGlass.C(h.SearchText), HighContrastRole.Text);
            // Hovered and focused, the template takes these; at rest the property above
            text.Resources["TextControlPlaceholderForeground" + state] = LanternGlass.Brush(LanternGlass.C(h.SearchPlaceholder), HighContrastRole.Text);
        }

        text.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(0);
        AutomationProperties.SetName(text, label);
        AutomationProperties.SetAutomationId(text, "TitleSearch");
        AutomationProperties.SetAcceleratorKey(text, "Control+K");
        _searchText = text;
        text.PointerEntered += (_, _) => SearchIsHovered = true;
        text.PointerExited += (_, _) => SearchIsHovered = false;
        text.KeyDown += (_, e) =>
        {
            if (e.Key != global::Windows.System.VirtualKey.Enter) return;
            e.Handled = true;
            submit(text.Text);
        };

        var go = new Button
        {
            Width = FawaneesHeader.SearchButtonWidth,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(0),
            Background = clear,
            BorderThickness = new Thickness(1, 0, 0, 0),
            BorderBrush = border,
            Foreground = LanternGlass.Brush(LanternGlass.C(h.Icon), HighContrastRole.Text),
            Content = new FontIcon { Glyph = "\uE721", FontSize = 18 },
        };
        go.Resources["ButtonBackgroundPointerOver"] = LanternGlass.Brush(LanternGlass.C(h.Hover), HighContrastRole.Window);
        go.Resources["ButtonBackgroundPressed"] = LanternGlass.Brush(LanternGlass.C(h.Hover), HighContrastRole.Window);
        go.Resources["ButtonForegroundPointerOver"] = LanternGlass.Brush(LanternGlass.C(h.Icon), HighContrastRole.Text);
        go.Resources["ButtonForegroundPressed"] = LanternGlass.Brush(LanternGlass.C(h.Icon), HighContrastRole.Text);
        go.Resources["ButtonBorderBrushPointerOver"] = border;
        go.Resources["ButtonBorderBrushPressed"] = border;
        AutomationProperties.SetName(go, label);
        go.Click += (_, _) => submit(text.Text);

        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(text);
        Grid.SetColumn(go, 1);
        row.Children.Add(go);
        var pill = new Border
        {
            Height = FawaneesHeader.SearchHeight,
            Width = FawaneesHeader.SearchMaxWidth,
            // SizeSearch places it
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            // --r-pill (999px) on a 40 px field: half the height rounds the ends fully.
            CornerRadius = new CornerRadius(Math.Min(h.SearchRadius, FawaneesHeader.SearchHeight / 2)),
            Background = LanternGlass.Brush(LanternGlass.C(h.SearchBackground), HighContrastRole.Window),
            BorderBrush = border,
            BorderThickness = new Thickness(1),
            Child = row,
        };
        text.GotFocus += (_, _) =>
        {
            pill.BorderBrush = LanternGlass.Brush(LanternGlass.C(h.SearchFocus), HighContrastRole.Highlight);
            pill.BorderThickness = new Thickness(2);
        };
        text.LostFocus += (_, _) =>
        {
            pill.BorderBrush = border;
            pill.BorderThickness = new Thickness(1);
        };
        return pill;
    }

    private void UpdatePassthrough()
    {
        if (_titleBar.XamlRoot == null) return;
        InputNonClientPointerSource.GetForWindowId(Window.AppWindow.Id).SetRegionRects(NonClientRegionKind.Passthrough, PassthroughRects().ToArray());
    }

    /// <summary>Where the header's controls are, in client pixels: these take clicks, the rest of the band drags the window.</summary>
    private List<global::Windows.Graphics.RectInt32> PassthroughRects()
    {
        var rects = new List<global::Windows.Graphics.RectInt32>();
        if (_titleBar.XamlRoot is not { } root) return rects;
        // Only what is shown takes clicks: on the sign-in screen the search, Back and Forward are hidden and the band drags.
        var shown = _search.Visibility == Visibility.Visible ? new FrameworkElement[] { _search, _back, _forward } : Array.Empty<FrameworkElement>();
        if (_notifications?.Button is { Visibility: Visibility.Visible } bell) shown = shown.Append(bell).ToArray();
        foreach (var element in shown)
        {
            if (element is not { ActualWidth: > 0 } || element.XamlRoot == null) continue;
            var bounds = element.TransformToVisual(null).TransformBounds(new global::Windows.Foundation.Rect(0, 0, element.ActualWidth, element.ActualHeight));
            // Under a RightToLeft root, XAML x runs from the window's right edge, but non-client regions are in
            // client pixels from the left: mirror it, or in Arabic the passthrough sits 132 px off the search box
            // (a dead strip beside it, and the box's far end drags the window instead of taking clicks).
            var x = bounds.X;
            if (_direction == FlowDirection.RightToLeft && root.Content is FrameworkElement content) x = content.ActualWidth - bounds.X - bounds.Width;
            var s = root.RasterizationScale;
            rects.Add(new global::Windows.Graphics.RectInt32((int)Math.Round(x * s), (int)Math.Round(bounds.Y * s), (int)Math.Round(bounds.Width * s), (int)Math.Round(bounds.Height * s)));
        }

        return rects;
    }

    private void SetRail(bool rail)
    {
        _rail = rail;
        _sidebar.Width = rail ? RailWidth : SidebarWidth;
        foreach (var p in _pages.Values) p.Label.Visibility = rail ? Visibility.Collapsed : Visibility.Visible;
        SizeSearch();
        RenderIdentity();
    }

    /// <summary>
    /// Gives the header's parts their room (<see cref="HeaderFit"/>). The search's column begins where the name and Back and
    /// Forward end, so it can't lie over them whatever its width.
    /// </summary>
    private void SizeSearch()
    {
        if (_titleBar.ActualWidth <= 0) return;
        // The name's whole width, also while it is away
        if (_name.Visibility == Visibility.Collapsed)
        {
            _name.Visibility = Visibility.Visible;
            _name.Measure(new global::Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        }

        // Signed out there is no search to make room for
        if (_search.Visibility == Visibility.Collapsed) return;
        // A row of a horizontal panel measures its children at their own width, also when the panel itself is cut
        var lead = _app.Children.Where(c => c != _name && c.Visibility == Visibility.Visible).Select(c => c.DesiredSize.Width).ToList();
        if (lead.Sum() <= 0) return;
        var fit = HeaderFit.For(
            _titleBar.ActualWidth - _headerRow.Padding.Left - _headerRow.ColumnDefinitions[^1].Width.Value,
            lead.Sum() + (_app.Spacing * (lead.Count - 1)),
            _name.DesiredSize.Width + _app.Spacing,
            _notifications?.Button is { Visibility: Visibility.Visible } bell ? bell.Width + bell.Margin.Left + bell.Margin.Right : 0,
            _rail ? FawaneesHeader.SearchNarrowWidth : FawaneesHeader.SearchMaxWidth);
        _name.Visibility = fit.ShowName ? Visibility.Visible : Visibility.Collapsed;
        var margin = new Thickness(fit.SearchOffset, 0, 0, 0);
        if (_search.Width == fit.SearchWidth && _search.Margin == margin) return;
        _search.Width = fit.SearchWidth;
        _search.Margin = margin;
        // A search that only moved has no SizeChanged, and its click region must follow it once it is laid out
        _titleBar.LayoutUpdated -= PassthroughOnceLaidOut;
        _titleBar.LayoutUpdated += PassthroughOnceLaidOut;
    }

    private void PassthroughOnceLaidOut(object? sender, object e)
    {
        _titleBar.LayoutUpdated -= PassthroughOnceLaidOut;
        UpdatePassthrough();
    }

    public void AddPage(string name, string title, Symbol icon, FrameworkElement page)
    {
        var label = new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center, FontSize = 14 };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, Padding = new Thickness(4, 0, 4, 0) };
        // The lines of a list begin where its text does; the other icons are the same in both directions
        row.Children.Add(icon == Symbol.List ? (IconElement)new FontIcon { Glyph = "\uE14C", FontSize = 20, MirroredWhenRightToLeft = true } : new SymbolIcon(icon));
        row.Children.Add(label);
        var item = new ListViewItem { Content = row, Tag = name, MinHeight = 42, Padding = new Thickness(10, 0, 10, 0), CornerRadius = new CornerRadius(8) };
        AutomationProperties.SetAutomationId(item, "Page_" + name);
        AutomationProperties.SetName(item, title);
        ToolTipService.SetToolTip(item, title);
        label.Visibility = _rail ? Visibility.Collapsed : Visibility.Visible;
        _pages[name] = (page, title, item, label);
        if (name == StudioPages.Settings)
        {
            _navFooter.Items.Add(item);
        }
        else
        {
            _order.Add(item);
            _nav.Items.Add(item);
        }
    }

    private IEnumerable<ListViewItem> NavItems => _nav.Items.Concat(_navFooter.Items).OfType<ListViewItem>();

    private readonly Dictionary<string, ScrollViewer> _hosts = new();

    /// <summary>The page's scroll host: the same one every time (it also keeps the page's scroll position).</summary>
    private ScrollViewer HostOf(string name, FrameworkElement page)
    {
        if (!_hosts.TryGetValue(name, out var host))
        {
            host = new ScrollViewer { Content = page, HorizontalScrollMode = ScrollMode.Disabled, Padding = new Thickness(12, 0, 12, 24) };
            _hosts[name] = host;
        }

        return host;
    }

    /// <summary>CI: how many times a page was opened (a click or <see cref="ShowPage"/>), and the one on screen.</summary>
    public int PageSwitches { get; private set; }

    public string? PageOnScreen => _hosts.FirstOrDefault(h => ReferenceEquals(h.Value, _page.Content)).Key;

    /// <summary>
    /// CI: the end of the page is on screen. Read from the page's host, which is what scrolls: a ScrollViewer inside it
    /// (Posts, Playlists) is as tall as its content and has nothing to scroll.
    /// </summary>
    public bool IsPageAtEnd => _page.Content is ScrollViewer { ActualHeight: > 0 } host && host.ScrollableHeight - host.VerticalOffset <= 1;

    /// <summary>CI: scrolls the page on screen to its end.</summary>
    public void ScrollPageToEnd()
    {
        if (!IsPageAtEnd && _page.Content is ScrollViewer host) host.ChangeView(null, host.ScrollableHeight, null, disableAnimation: true);
    }

    /// <summary>CI: what <see cref="CheckSidebarAsync"/> found wrong with the sidebar, "" when nothing, null before it ran.</summary>
    public string? SidebarProblem { get; private set; }

    /// <summary>
    /// CI: Settings is whole at the very bottom of the sidebar, and every page is above it, in the list that scrolls above
    /// it, and reachable: each is scrolled into view in turn and must then sit inside the list and above Settings (the
    /// owner saw Analytics and other pages under Settings, 0.1.7).
    /// </summary>
    public async Task CheckSidebarAsync()
    {
        // After the account's features are in: the sidebar is rebuilt when they arrive
        for (var i = 0; i < 50 && _studioPages?.IsVisible(StudioPages.Uploads) != true; i++) await Task.Delay(100);
        await Task.Delay(300);
        var problems = new List<string>();
        double Top(FrameworkElement e) => e.TransformToVisual(_sidebar).TransformPoint(new global::Windows.Foundation.Point(0, 0)).Y;
        var settings = _navFooter.Items.OfType<ListViewItem>().FirstOrDefault();
        var height = _sidebar.ActualHeight;
        if (settings is not { ActualHeight: > 0 } || height <= 0)
        {
            SidebarProblem = "not laid out";
            return;
        }

        var settingsTop = Top(settings);
        if (settingsTop + settings.ActualHeight > height + 0.5) problems.Add($"Settings cut off ({(int)Math.Round(settingsTop + settings.ActualHeight)} > {(int)Math.Round(height)})");
        if (height - (settingsTop + settings.ActualHeight) > 40) problems.Add("Settings not at the bottom");
        var items = _nav.Items.OfType<ListViewItem>().ToList();
        foreach (var item in items)
        {
            _nav.ScrollIntoView(item);
            await Task.Delay(150);
            if (item.ActualHeight <= 0)
            {
                problems.Add(item.Tag + " has no size");
                continue;
            }

            var top = Top(item);
            var bottom = top + item.ActualHeight;
            var listTop = Top(_nav);
            var listBottom = listTop + _nav.ActualHeight;
            if (top < listTop - 0.5 || bottom > listBottom + 0.5) problems.Add($"{item.Tag} outside the page list ({(int)Math.Round(top)}-{(int)Math.Round(bottom)}, list {(int)Math.Round(listTop)}-{(int)Math.Round(listBottom)})");
            if (bottom > Top(settings) + 0.5) problems.Add($"{item.Tag} under Settings ({(int)Math.Round(bottom)} > {(int)Math.Round(Top(settings))})");
        }

        if (items.Count > 0) _nav.ScrollIntoView(items[0]);
        // Every page the account has is in the list
        if (_studioPages is { } pages)
        {
            foreach (var name in StudioPages.All.Where(n => n != StudioPages.Settings && pages.IsVisible(n)))
            {
                if (!items.Any(i => (string)i.Tag == name)) problems.Add(name + " missing");
            }
        }

        SidebarProblem = string.Join("; ", problems);
    }

    /// <summary>CI: what <see cref="CheckHeaderAsync"/> found wrong with the header, "" when nothing, null before it ran.</summary>
    public string? HeaderProblem { get; private set; }

    /// <summary>CI: where the header's parts were at each width <see cref="CheckHeaderAsync"/> looked at.</summary>
    public string HeaderBounds { get; private set; } = "";

    /// <summary>The window widths the header is checked at: a 1280 px display at 200 % (640) up to a wide window, and back up after the narrowest.</summary>
    private static readonly int[] HeaderWidths = { 1600, 1440, 1280, 1200, 1199, 1100, 1024, 960, 911, 853, 800, 768, 720, 683, 640, 768, 911, 1024, 1440 };

    /// <summary>
    /// CI: the header's parts, as laid out, never lie over one another or under the caption buttons, the texts are whole,
    /// and each control takes clicks where it is drawn (#265: the search box covered the end of the app's name). At the
    /// window's own width, or with <paramref name="sweep"/> at every width of <see cref="HeaderWidths"/>.
    /// </summary>
    public async Task CheckHeaderAsync(bool sweep)
    {
        for (var i = 0; i < 50 && (_studioPages?.IsVisible(StudioPages.Uploads) != true || !NotificationsVisible); i++) await Task.Delay(100);
        await Task.Delay(300);
        var problems = new List<string>();
        var bounds = new List<string>();
        var size = Window.AppWindow.Size;
        var scale = _titleBar.XamlRoot.RasterizationScale;
        foreach (var width in sweep ? HeaderWidths : new[] { (int)Math.Round(size.Width / scale) })
        {
            if (sweep)
            {
                Window.AppWindow.Resize(new global::Windows.Graphics.SizeInt32((int)Math.Round(width * scale), size.Height));
                await Task.Delay(150);
                // Windows holds a window to its minimum size: that width was not looked at
                if (Math.Abs(Window.AppWindow.Size.Width - width * scale) > 1) problems.Add($"{width}: the window is {Px(Window.AppWindow.Size.Width / scale)}");
            }

            var (wrong, where) = LookAtHeader();
            problems.AddRange(wrong.Select(w => $"{width}: {w}"));
            bounds.Add($"{width}[{where}]");
        }

        if (sweep)
        {
            Window.AppWindow.Resize(size);
            await Task.Delay(150);
        }

        HeaderBounds = string.Join(" ", bounds);
        HeaderProblem = string.Join("; ", problems);
    }

    private static int Px(double x) => (int)Math.Round(x);

    private (List<string> Wrong, string Where) LookAtHeader()
    {
        var wrong = new List<string>();
        var parts = new List<(string Name, FrameworkElement Element)> { ("name", _name), ("back", _back), ("forward", _forward), ("search", _search) };
        if (_notifications?.Button is { } bell) parts.Add(("bell", bell));
        // From the reading direction's start, in both languages
        var laid = parts.Where(p => p.Element is { Visibility: Visibility.Visible, ActualWidth: > 0 })
            .Select(p => (p.Name, Rect: p.Element.TransformToVisual(_titleBar).TransformBounds(new global::Windows.Foundation.Rect(0, 0, p.Element.ActualWidth, p.Element.ActualHeight))))
            .OrderBy(p => p.Rect.Left).ToList();
        var bar = Window.AppWindow.TitleBar;
        var captions = _titleBar.ActualWidth - Math.Max(bar.LeftInset, bar.RightInset) / _titleBar.XamlRoot.RasterizationScale;
        foreach (var needed in new[] { "back", "forward", "search", "bell" })
        {
            if (!laid.Any(p => p.Name == needed)) wrong.Add(needed + " is not there");
        }

        for (var i = 0; i < laid.Count; i++)
        {
            if (laid[i].Rect.Left < -0.5) wrong.Add($"{laid[i].Name} starts outside the window");
            if (laid[i].Rect.Right > captions + 0.5) wrong.Add($"{laid[i].Name} is under the caption buttons ({Px(laid[i].Rect.Right)} > {Px(captions)})");
            for (var j = i + 1; j < laid.Count; j++)
            {
                if (laid[j].Rect.Left < laid[i].Rect.Right - 0.5) wrong.Add($"{laid[j].Name} covers {laid[i].Name} ({Px(laid[j].Rect.Left)} < {Px(laid[i].Rect.Right)})");
            }
        }

        // Whole texts: the app's name when it is shown, and the search's own words
        static double Width(string text, double fontSize)
        {
            var whole = new TextBlock { Text = text, FontSize = fontSize };
            whole.Measure(new global::Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            return whole.DesiredSize.Width;
        }

        if (_name.Visibility == Visibility.Visible && _name.ActualWidth < Width(_name.Text, _name.FontSize) - 1) wrong.Add("name is cut");
        if (_searchText is { } text && text.ActualWidth - text.Padding.Left - text.Padding.Right < Width(text.PlaceholderText, text.FontSize) - 1) wrong.Add("the search's words are cut");
        // Windows sends clicks to the controls only in these regions: they follow the controls, also when one only moves
        var regions = InputNonClientPointerSource.GetForWindowId(Window.AppWindow.Id).GetRegionRects(NonClientRegionKind.Passthrough);
        foreach (var r in PassthroughRects())
        {
            if (!regions.Any(g => Math.Abs(g.X - r.X) <= 1 && Math.Abs(g.Width - r.Width) <= 1)) wrong.Add($"no clicks at {r.X}-{r.X + r.Width}");
        }

        return (wrong, string.Join(",", laid.Select(p => $"{p.Name}={Px(p.Rect.Left)}-{Px(p.Rect.Right)}")) + $",captions={Px(captions)}");
    }

    /// <summary>Signs an account out after the in-app confirmation (Settings).</summary>
    public Task SignOut(StudioAccount account) => SignOutAsync(account);

    public void ShowPage(string name)
    {
        var items = NavItems.ToList();
        var item = items.FirstOrDefault(i => (string)i.Tag == name && i.Visibility == Visibility.Visible)
            ?? items.FirstOrDefault(i => i.Visibility == Visibility.Visible);
        if (item == null) return;
        if (_navFooter.Items.Contains(item)) _navFooter.SelectedItem = item;
        else _nav.SelectedItem = item;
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
            // A page whose feature is off leaves the list entirely (a collapsed item would still reach UI Automation).
            // The list changes in place: only the pages that left are removed and only those that came back are inserted.
            // It was cleared and filled again, and putting back the selected page selected it again, which opened it in
            // the middle of the loop; that threw (0.1.7, a page can't go into a second scroll host) and the loop stopped
            // there, so when the account's features arrived every page after the selected one was gone from the sidebar.
            var visible = _order.Where(i => i.Tag is not string name || pages.IsVisible(name)).ToList();
            foreach (var gone in _nav.Items.OfType<ListViewItem>().Where(i => !visible.Contains(i)).ToList())
            {
                _nav.Items.Remove(gone);
                // A page that comes back later comes back unselected
                gone.IsSelected = false;
            }

            for (var i = 0; i < visible.Count; i++)
            {
                if (i < _nav.Items.Count && ReferenceEquals(_nav.Items[i], visible[i])) continue;
                visible[i].IsSelected = false;
                _nav.Items.Insert(i, visible[i]);
            }

            var selected = (_nav.SelectedItem ?? _navFooter.SelectedItem) as ListViewItem;
            if (selected?.Tag as string != pages.Current) ShowPage(pages.Current);
        }
        catch (Exception ex)
        {
            // Raised from a channel switch: a page that cannot be shown must not stop the switch reaching the others.
            Logger.Error("could not show the pages", ex);
        }
        finally
        {
            _syncingPages = false;
        }
    }

    /// <summary>For CI screenshots: open the identity menu (formerly the account menu).</summary>
    public void OpenAccountMenu() => _identityFlyout.ShowAt(_identityButton);

    /// <summary>For CI screenshots: open the identity menu (formerly the "Acting as" picker).</summary>
    public void OpenChannelPicker() => _identityFlyout.ShowAt(_identityButton);

    private ChannelActionsViewModel? _channelActions;
    private FrameworkElement? _noChannelView;

    /// <summary>"No channel yet" becomes the web's first-channel form (StudioNoChannel): a name and Create channel.</summary>
    public void UseChannelActions(ChannelActionsViewModel actions)
    {
        _channelActions = actions;
        _noChannelView = null;
        Render();
    }

    /// <summary>A card's footer puts its buttons at the end. A form is no row of buttons: it stands in the middle, under the title.</summary>
    private FrameworkElement FirstChannel(ChannelActionsViewModel a)
    {
        var form = FirstChannelForm(a);
        var view = Status(_l["studio.noChannel.title"], _l["studio.noChannel.body"], form);
        form.HorizontalAlignment = HorizontalAlignment.Center;
        return view;
    }

    private FrameworkElement FirstChannelForm(ChannelActionsViewModel a)
    {
        var form = new StackPanel { Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center, MinWidth = 320 };
        var name = new TextBox
        {
            Header = _l["studio.noChannel.nameLabel"], MaxLength = StudioChannelsClient.MaxNameLength, Text = a.NewName,
            TextReadingOrder = TextReadingOrder.DetectFromContent,
        };
        AutomationProperties.SetAutomationId(name, "FirstChannelName");
        name.TextChanged += (_, _) => a.NewName = name.Text;
        form.Children.Add(name);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
        var create = Action(_l["studio.noChannel.create"], () => Ui.Observe(a.CreateAsync(), "CreateAsync"), primary: true, id: "FirstChannelCreate");
        row.Children.Add(create);
        row.Children.Add(Action(_l["studio.shell.retry"], () => Ui.Observe(_shell.RetryAsync(), "RetryAsync")));
        form.Children.Add(row);
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Foreground = LanternGlass.Res("StudioDangerBrush"), Visibility = Visibility.Collapsed };
        form.Children.Add(error);
        void Sync()
        {
            create.IsEnabled = a.CanCreate;
            if (name.Text != a.NewName) name.Text = a.NewName;
            error.Text = a.CreateError(_l) ?? "";
            error.Visibility = a.CreateErrorKey != null ? Visibility.Visible : Visibility.Collapsed;
        }
        a.PropertyChanged += (_, _) => Sync();
        name.KeyDown += (_, e) =>
        {
            if (e.Key == global::Windows.System.VirtualKey.Enter && a.CanCreate) Ui.Observe(a.CreateAsync(), "CreateAsync");
        };
        Sync();
        return form;
    }

    /// <summary>For CI screenshots: show the sign-out confirmation for the active account.</summary>
    public void AskSignOut()
    {
        if (_shell.ActiveAccount is { } a) Ui.Observe(SignOutAsync(a), "SignOutAsync");
    }

    private void Render()
    {
        _body.Children.Clear();
        _body.Children.Add(_shell.State switch
        {
            ShellState.SignedOut => WithLanguage(Status(_l["studio.shell.signInTitle"], _shell.PasskeysAvailable ? _l["passkey.intro"] : _l["studio.shell.signInBody"], SignInActions(), _shell.ErrorKey is { } k ? _l[k] : null)),
            ShellState.SigningIn => Status(_l["auth.signingIn"], null, new ProgressRing { IsActive = true }),
            ShellState.Loading => Status(_l["studio.shell.loading"], null, new ProgressRing { IsActive = true }),
            ShellState.NoChannel => _channelActions != null
                ? _noChannelView ??= FirstChannel(_channelActions)
                : Status(_l["studio.shell.noChannelTitle"], _l["studio.shell.noChannelBody"], Action(_l["studio.shell.retry"], () => Ui.Observe(_shell.RetryAsync(), "RetryAsync"))),
            ShellState.Error => Status(_l["studio.shell.errorTitle"], _shell.ErrorKey is { } e ? _l[e] : null, Action(_l["studio.shell.retry"], () => Ui.Observe(_shell.RetryAsync(), "RetryAsync"))),
            ShellState.NeedsReauth => Status(_l["studio.shell.reauthTitle"], _l.Format("studio.shell.reauthBody", Localizer.Isolate(_shell.ActiveAccountName ?? "")), SignInActions()),
            _ => _studio,
        });
        // Back and Forward come and go with the search: not on the sign-in, loading or error screens, or a forced update.
        _search.Visibility = _history.Visibility = _shell.State == ShellState.Ready && _updates?.IsForced != true ? Visibility.Visible : Visibility.Collapsed;
        UpdatePassthrough();
        if (_shell.State == ShellState.Ready && !_readySettled)
        {
            // The signed-in Studio replaces the sign-in state: settle once its controls exist.
            _readySettled = true;
            Window.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, Settle);
        }
        RenderIdentity();
    }

    /// <summary>
    /// A sign-in or status state (Lantern Glass): the app's lantern icon in a gold glow, the title and
    /// text, a spinner while waiting, and the action(s) in the card's footer, end-aligned.
    /// </summary>
    private static FrameworkElement Status(string title, string? body, FrameworkElement action, string? note = null)
    {
        var panel = new StackPanel { Spacing = 14, HorizontalAlignment = HorizontalAlignment.Stretch };
        var icon = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage { DecodePixelWidth = 224 };
        Ui.LoadBitmap(icon, StudioTheme.AppIcon, "load status icon");
        var lantern = LanternGlass.Picture(icon, new CornerRadius(56));
        lantern.Width = 112;
        lantern.Height = 112;
        lantern.BorderThickness = new Thickness(3);
        lantern.BorderBrush = LanternGlass.Brush(Color.FromArgb(0x99, LanternGlass.GoldEdge.R, LanternGlass.GoldEdge.G, LanternGlass.GoldEdge.B), HighContrastRole.Text);
        lantern.HorizontalAlignment = HorizontalAlignment.Center;
        panel.Children.Add(LanternGlass.WithGlow(lantern, 56, 0.6f, 40f));
        var heading = new TextBlock { Text = title, FontSize = 22, FontWeight = Microsoft.UI.Text.FontWeights.Bold, TextWrapping = TextWrapping.Wrap, HorizontalAlignment = HorizontalAlignment.Center, TextAlignment = TextAlignment.Center };
        AutomationProperties.SetHeadingLevel(heading, AutomationHeadingLevel.Level1);
        panel.Children.Add(heading);
        if (!string.IsNullOrEmpty(body)) panel.Children.Add(new TextBlock { Text = body, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Foreground = LanternGlass.Res("StudioMutedBrush") });
        if (!string.IsNullOrEmpty(note))
        {
            var n = new TextBlock { Text = note, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Foreground = LanternGlass.Res("StudioDangerBrush") };
            AutomationProperties.SetLiveSetting(n, AutomationLiveSetting.Assertive);
            panel.Children.Add(n);
        }

        // A spinner is part of the card; buttons go in its footer.
        var waiting = action is ProgressRing;
        if (waiting)
        {
            action.HorizontalAlignment = HorizontalAlignment.Center;
            panel.Children.Add(action);
        }

        var card = LanternGlass.Card(panel, waiting ? null : action, 18);
        card.Width = 520;
        card.HorizontalAlignment = HorizontalAlignment.Center;
        card.VerticalAlignment = VerticalAlignment.Center;
        var stage = new Grid
        {
            Background = LanternGlass.Stage(),
        };
        // The owner's lantern string hangs over the sign-in stage (the header itself has no art, as on the web).
        var art = new Image { Stretch = Stretch.UniformToFill, VerticalAlignment = VerticalAlignment.Top, Height = 150, Opacity = 0.9, IsHitTestVisible = false };
        var bitmap = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage();
        Ui.LoadBitmap(bitmap, StudioTheme.LanternString, "load sign-in artwork");
        art.Source = bitmap;
        stage.Children.Add(art);
        stage.Children.Add(card);
        return stage;
    }

    /// <summary>The other language by its own name, in the corner: before signing in there is no menu and no Settings.</summary>
    private FrameworkElement WithLanguage(FrameworkElement signIn)
    {
        var language = Action(_l.OtherLanguageName, () => LanguageSwitched?.Invoke(this, EventArgs.Empty), id: "LanguageSwitch");
        language.HorizontalAlignment = HorizontalAlignment.Right;
        language.VerticalAlignment = VerticalAlignment.Top;
        language.Margin = new Thickness(16);
        var stage = new Grid();
        stage.Children.Add(signIn);
        stage.Children.Add(language);
        return stage;
    }

    /// <summary>
    /// "Sign in with a passkey" (the Windows security sheet, no browser) with "Sign in another way"
    /// (the browser sign-in) under it; only the browser button where Windows has no passkey API.
    /// </summary>
    private FrameworkElement SignInActions()
    {
        if (!_shell.PasskeysAvailable) return Action(_l["auth.signIn"], () => Ui.Observe(_shell.SignInAsync(SignInMode.Default), "SignInAsync"), primary: true, id: "SignIn");
        var passkey = Action(_l["passkey.signIn"], () => Ui.Observe(SignInWithPasskeyAsync(), "SignInWithPasskeyAsync"), primary: true, id: "SignInPasskey");
        passkey.IsEnabled = !_shell.PasskeyBusy;
        passkey.HorizontalAlignment = HorizontalAlignment.Center;
        passkey.Loaded += (_, _) => passkey.Focus(FocusState.Programmatic);
        var other = new HyperlinkButton { Content = _l["passkey.otherWay"], HorizontalAlignment = HorizontalAlignment.Center, IsEnabled = !_shell.PasskeyBusy };
        AutomationProperties.SetAutomationId(other, "SignIn");
        AutomationProperties.SetName(other, _l["passkey.otherWay"]);
        other.Click += (_, _) => Ui.Observe(_shell.SignInAsync(SignInMode.Default), "SignInAsync");
        // In the card's footer, in Windows order: the passkey (primary) first, the other way after it, as
        // ContentDialog places Primary before Close. The root's FlowDirection mirrors this in Arabic, so the
        // passkey is on the left in English and on the right in Arabic.
        passkey.HorizontalAlignment = HorizontalAlignment.Stretch;
        other.HorizontalAlignment = HorizontalAlignment.Stretch;
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        panel.Children.Add(passkey);
        panel.Children.Add(other);
        return panel;
    }

    private async Task SignInWithPasskeyAsync()
    {
        var outcome = await _shell.SignInWithPasskeyAsync();
        await ShowPasskeyOutcomeAsync(outcome);
    }

    /// <summary>"Add a passkey" from the identity menu; asks in-app before a step-up browser sign-in.</summary>
    public async Task AddPasskeyAsync()
    {
        var outcome = await _shell.AddPasskeyAsync(_ => OnUiAsync(() => Window.Content?.XamlRoot is { } root
            ? Confirm.AskAsync(root, _direction, _l["passkey.stepUp.title"], _l["passkey.stepUp.body"], _l["passkey.stepUp.continue"], _l["common.cancel"], destructive: false)
            : Task.FromResult(false)));
        if (Window.Content?.XamlRoot is not { } xamlRoot) return;
        if (outcome == PasskeyOutcome.Done) await Confirm.TellAsync(xamlRoot, _direction, _l["passkey.add"], _l["passkey.added"], _l["passkey.ok"]);
        else await ShowPasskeyOutcomeAsync(outcome);
    }

    /// <summary>One in-app dialog; closing the Windows sheet shows nothing.</summary>
    private async Task ShowPasskeyOutcomeAsync(PasskeyOutcome outcome)
    {
        if (outcome.MessageKey is not { } key || Window.Content?.XamlRoot is not { } root) return;
        if (!outcome.OfferOtherWay)
        {
            await Confirm.TellAsync(root, _direction, _l["passkey.error.title"], _l.Format(key, PasskeyOutcome.MaxPasskeys), _l["passkey.ok"]);
            return;
        }

        if (await Confirm.AskAsync(root, _direction, _l["passkey.error.title"], _l.Format(key, PasskeyOutcome.MaxPasskeys), _l["passkey.otherWay"], _l["passkey.ok"], destructive: false)) await _shell.SignInAsync(SignInMode.Default);
    }

    private Task<bool> OnUiAsync(Func<Task<bool>> show)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var queued = Window.DispatcherQueue.TryEnqueue(() => Ui.Observe(ShowOnUiAsync(), "show passkey confirmation"));
        if (!queued) tcs.TrySetResult(false);
        return tcs.Task;

        async Task ShowOnUiAsync()
        {
            try
            {
                tcs.TrySetResult(await show());
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        }
    }

    private static Button Action(string text, Action click, bool primary = false, string? id = null)
    {
        var b = new Button { Content = text };
        if (primary) b.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
        if (id != null) AutomationProperties.SetAutomationId(b, id);
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>The sidebar button (the acting identity) and the one identity menu it opens.</summary>
    private void RenderIdentity()
    {
        string T(string k) => _l[k];
        var channels = IdentityMenu.Channels(_shell.Channels, _shell.ActiveChannel, T, _l.Separator);
        var people = IdentityMenu.Accounts(_shell.AccountList, _shell.ActiveAccount, a => _shell.NameOf(a), T, _l.Separator);
        var current = IdentityMenu.Current(channels, people);
        _identityButton.Visibility = current == null ? Visibility.Collapsed : Visibility.Visible;
        if (current == null) return;

        AutomationProperties.SetName(_identityButton, _l.Format(ActingAs.ButtonNameKey, current.Name));
        ToolTipService.SetToolTip(_identityButton, current.AccessibleName);
        var face = LanternGlass.Avatar(current.Initials, current.AvatarUrl, 36, current.Kind == IdentityKind.Account);
        if (_rail)
        {
            _identityButton.Padding = new Thickness(6);
            _identityButton.Content = face;
        }
        else
        {
            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(face);
            var text = NameAndTag(current, 14);
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            var chevron = new FontIcon { Glyph = "", FontSize = 12, Foreground = LanternGlass.Res("StudioMutedBrush"), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(chevron, 2);
            row.Children.Add(chevron);
            _identityButton.Padding = new Thickness(10);
            _identityButton.Content = row;
        }

        var menu = new StackPanel { Spacing = 2, MinWidth = 300, MaxWidth = 360 };
        if (channels.Count > 0)
        {
            menu.Children.Add(MenuHeading(_l[IdentityMenu.ChannelsHeadingKey]));
            foreach (var r in channels)
            {
                var channel = _shell.Channels.First(c => c.Id == r.Id);
                menu.Children.Add(MenuRow(r, () => _shell.SelectChannel(channel)));
            }
        }

        if (people.Count > 0)
        {
            menu.Children.Add(Separator());
            menu.Children.Add(MenuHeading(_l[IdentityMenu.AccountsHeadingKey]));
            foreach (var r in people)
            {
                var row = MenuRow(r, () => Ui.Observe(_shell.SwitchAccountAsync(r.Id), "SwitchAccountAsync"));
                AutomationProperties.SetName(row, _l.Join(_l.Format("studio.shell.switchTo", r.Name), r.Tag));
                menu.Children.Add(row);
            }
        }

        menu.Children.Add(Separator());
        menu.Children.Add(MenuAction(_l["settings.themeAndLanguage"], "\uE790", "ThemeAndLanguage", () => ShowPage(StudioPages.Settings)));
        menu.Children.Add(MenuAction(_l["studio.shell.addAccount"], "", null, () => Ui.Observe(_shell.SignInAsync(SignInMode.AddAccount), "SignInAsync")));
        var active = _shell.ActiveAccount;
        if (_shell.PasskeysAvailable && active != null && !active.NeedsReauth)
        {
            var passkey = MenuAction(_l["passkey.add"], "", "AddPasskey", () => Ui.Observe(AddPasskeyAsync(), "AddPasskeyAsync"));
            passkey.IsEnabled = !_shell.PasskeyBusy;
            menu.Children.Add(passkey);
        }

        if (active != null)
        {
            var signOut = MenuAction(_l.Format("studio.shell.signOutOf", _shell.NameOf(active)), "", "SignOut", () => Ui.Observe(SignOutAsync(active), "SignOutAsync"));
            signOut.Foreground = LanternGlass.Res("StudioDangerBrush");
            menu.Children.Add(signOut);
        }

        _identityFlyout.Content = menu;
    }

    private static StackPanel NameAndTag(IdentityRow r, double size)
    {
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = r.Name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, FontSize = size, TextTrimming = TextTrimming.CharacterEllipsis });
        text.Children.Add(new TextBlock { Text = r.Tag, FontSize = 12, Foreground = LanternGlass.Res("StudioMutedBrush"), TextTrimming = TextTrimming.CharacterEllipsis });
        return text;
    }

    private Button MenuRow(IdentityRow r, Action pick)
    {
        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(LanternGlass.Avatar(r.Initials, r.AvatarUrl, 32, r.Kind == IdentityKind.Account));
        var text = NameAndTag(r, 13.5);
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        if (r.IsActive)
        {
            var check = new FontIcon { Glyph = "", FontSize = 14, Foreground = LanternGlass.Brush(LanternGlass.Gold, HighContrastRole.Text), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(check, 2);
            row.Children.Add(check);
        }

        var b = new Button
        {
            Content = row,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(8, 6, 8, 6),
            CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(r.IsActive ? 1 : 0),
            BorderBrush = LanternGlass.Res("StudioEdgeBrush"),
            Background = r.IsActive ? LanternGlass.Res("StudioSelectedBrush") : new SolidColorBrush(Colors.Transparent),
        };
        AutomationProperties.SetName(b, r.AccessibleName);
        AutomationProperties.SetAutomationId(b, "Identity_" + r.Id);
        b.Click += (_, _) =>
        {
            _identityFlyout.Hide();
            pick();
        };
        return b;
    }

    private Button MenuAction(string text, string glyph, string? id, Action click)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        // Only the arrow out of the door has a direction
        row.Children.Add(new FontIcon { Glyph = glyph, FontSize = 15, Width = 32, MirroredWhenRightToLeft = glyph == "\uF3B1" });
        row.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        var b = new Button
        {
            Content = row,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            Padding = new Thickness(8, 8, 8, 8),
            CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Colors.Transparent),
        };
        AutomationProperties.SetName(b, text);
        if (id != null) AutomationProperties.SetAutomationId(b, id);
        b.Click += (_, _) =>
        {
            _identityFlyout.Hide();
            click();
        };
        return b;
    }

    private static TextBlock MenuHeading(string text) => new()
    {
        Text = text,
        FontSize = 12,
        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        Foreground = LanternGlass.Res("StudioMutedBrush"),
        Margin = new Thickness(10, 6, 10, 2),
    };

    private static Border Separator() => new() { Height = 1, Margin = new Thickness(6, 6, 6, 6), Background = LanternGlass.Res("StudioEdgeBrush") };

    private static Style IdentityButtonStyle()
    {
        var style = new Style(typeof(Button)) { BasedOn = (Style)Application.Current.Resources["DefaultButtonStyle"] };
        style.Setters.Add(new Setter(Control.BackgroundProperty, LanternGlass.Res("StudioCardBrush")));
        style.Setters.Add(new Setter(Control.BorderBrushProperty, LanternGlass.Res("StudioEdgeBrush")));
        style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
        style.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(12)));
        return style;
    }

    /// <summary>A menu in Lantern Glass, as the dialogs.</summary>
    internal static Style MenuStyle()
    {
        var style = new Style(typeof(FlyoutPresenter));
        style.Setters.Add(new Setter(Control.BackgroundProperty, LanternGlass.Res("StudioMenuBrush")));
        style.Setters.Add(new Setter(Control.BorderBrushProperty, LanternGlass.Res("StudioEdgeStrongBrush")));
        style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(1)));
        style.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(14)));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(8)));
        style.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty, 400.0));
        return style;
    }

    private async Task SignOutAsync(StudioAccount account)
    {
        if (Window.Content?.XamlRoot is not { } root) return;
        var ok = await Confirm.AskAsync(root, _direction, _l.Format("studio.shell.signOutTitle", Localizer.Isolate(_shell.NameOf(account))), _l["studio.shell.signOutBody"], _l["auth.signOut"], _l["common.cancel"]);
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
