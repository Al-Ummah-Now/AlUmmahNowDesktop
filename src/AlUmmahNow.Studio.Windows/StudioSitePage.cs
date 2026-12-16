using System.ComponentModel;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Site;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace AlUmmahNow.Studio.WindowsApp;

/// <summary>
/// Studio → Site, as on the web and on Linux: the address, status and checklist; Theme, Name and logo, Languages,
/// Menu, About, Home, Search engines and Redirects, then Save and Preview; Pages (New page and the list); Domains (own
/// domains with their DNS records, Check now, the main address, Remove). Edit opens the page editor in place: title,
/// address and description per language, the blocks per language, saved versions, and Save page, Publish, Preview and
/// Delete page.
/// </summary>
internal sealed class StudioSitePage
{
    [Flags]
    private enum Part
    {
        None = 0,
        State = 1,
        Header = 2,
        Form = 4,
        Bar = 8,
        Pages = 16,
        Domains = 32,
        Editor = 64,
        EditorForm = 128,
        EditorBar = 256,
        All = 511,
    }

    private readonly Localizer _l;
    private readonly SiteViewModel _vm;
    private readonly Func<Task<string?>> _pickImage;
    private readonly Action _openChannelDesign;
    private readonly DispatcherQueue _queue;

    private readonly StackPanel _settings = new() { Spacing = 16 };
    private readonly ProgressRing _loading = new() { IsActive = false, Width = 32, Height = 32, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly StackPanel _error = new() { Spacing = 8, Visibility = Visibility.Collapsed };
    private readonly StackPanel _content = new() { Spacing = 16 };
    private readonly StackPanel _header = new() { Spacing = 8 };
    private readonly StackPanel _checklist = new() { Spacing = 4 };
    private readonly StackPanel _form = new() { Spacing = 16 };
    private readonly Dictionary<string, FrameworkElement> _cards = new(StringComparer.Ordinal);
    private readonly Button _save;
    private readonly Button _preview;
    private readonly TextBlock _message = Notice();
    private readonly Button _reload;
    private readonly List<Action> _busyWatchers = new();

    // Pages
    private readonly TextBlock _pagesHint = Ui.Text("", dim: true);
    private readonly StackPanel _pageList = new() { Spacing = 8 };
    private readonly StackPanel _newPage = new() { Spacing = 8 };
    private readonly TextBox _newTitle = new() { MaxLength = SiteRules.PageTitleMax };
    private readonly TextBox _newSlug = new() { MaxLength = SiteRules.PageSlugMax, FlowDirection = FlowDirection.LeftToRight };
    private readonly TextBlock _newSlugHint = Muted("");
    private readonly Button _create;
    private readonly TextBlock _pagesNotice = Notice();

    // Domains
    private readonly FrameworkElement _domainsCard;
    private readonly StackPanel _hosts = new() { Spacing = 6 };
    private readonly StackPanel _addDomain = new() { Spacing = 6 };
    private readonly TextBox _domainHost = new() { FlowDirection = FlowDirection.LeftToRight, MinWidth = 280 };
    private readonly Button _addDomainButton;
    private readonly TextBlock _domainLimit = Muted("");
    private readonly StackPanel _domainList = new() { Spacing = 12 };
    private readonly TextBlock _recordsHint = Muted("");
    private readonly TextBlock _domainsNotice = Notice();

    // Page editor
    private readonly StackPanel _editorPage = new() { Spacing = 16, Visibility = Visibility.Collapsed };
    private readonly StackPanel _editorBar = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    private readonly TextBlock _editorMessage = Notice();
    private SitePageViewModel? _editor;

    private readonly Dictionary<string, BitmapImage?> _images = new(StringComparer.Ordinal);
    private int _imagesLoading;
    private Part _pending;
    private bool _syncing;

    public StudioSitePage(Localizer l, SiteViewModel vm, Func<XamlRoot?> root, Func<Task<string?>> pickImage, Action openChannelDesign)
    {
        _l = l;
        _vm = vm;
        _pickImage = pickImage;
        _openChannelDesign = openChannelDesign;
        _queue = DispatcherQueue.GetForCurrentThread();
        _vm.Confirm = ConfirmKeys.For(root, l);
        _vm.Language = () => l.Language;
        _vm.CopyText = Copy;
        Root = new StackPanel { Spacing = 16, Padding = new Thickness(20) };
        AutomationProperties.SetAutomationId(Root, "SitePage");
        Root.Children.Add(_settings);
        Root.Children.Add(_editorPage);
        AutomationProperties.SetAutomationId(_editorPage, "SitePageEditor");

        _settings.Children.Add(Ui.Heading(l["studio.site.title"]));
        _settings.Children.Add(Ui.Text(l["studio.site.intro"], dim: true));
        _settings.Children.Add(_loading);
        _error.Children.Add(Ui.Text(l["studio.site.loadFailed"]));
        _error.Children.Add(Ui.Button(l["studio.site.retry"], () => _vm.LoadAsync(), id: "SiteRetry"));
        _settings.Children.Add(_error);
        _settings.Children.Add(_content);

        _content.Children.Add(_header);
        Section("overview", "studio.site.overview.title", null, "SiteOverview", out var overviewBody);
        overviewBody.Children.Add(_checklist);
        _content.Children.Add(_form);

        // Save and Preview: after the settings, before Pages, as on the web
        _save = Ui.Button(l["studio.site.save"], () => _vm.SaveAsync(), accent: true, id: "SiteSave");
        _preview = Ui.Button(l["studio.site.preview"], () => _vm.PreviewAsync(), id: "SitePreview");
        ToolTipService.SetToolTip(_preview, l["studio.site.previewHint"]);
        _reload = Ui.Button(l["studio.site.reload"], () => _vm.LoadAsync(), id: "SiteReload");
        var bar = new Grid { ColumnSpacing = 8 };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.Children.Add(_save);
        Grid.SetColumn(_preview, 1);
        bar.Children.Add(_preview);
        _message.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetAutomationId(_message, "SiteMessage");
        AutomationProperties.SetLiveSetting(_message, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        Grid.SetColumn(_message, 2);
        bar.Children.Add(_message);
        Grid.SetColumn(_reload, 3);
        bar.Children.Add(_reload);
        var barPanel = new StackPanel { Spacing = 6 };
        barPanel.Children.Add(bar);
        barPanel.Children.Add(Muted(l["studio.site.previewHint"]));
        _content.Children.Add(barPanel);
        _cards["save"] = barPanel;

        // Pages
        Section("pages", "studio.site.pages.title", null, "SitePages", out var pages);
        pages.Children.Add(_pagesHint);
        pages.Children.Add(_pageList);
        _create = BuildNewPage();
        pages.Children.Add(_newPage);
        pages.Children.Add(_pagesNotice);

        // Domains
        _domainsCard = Section("domains", "studio.site.domains.title", "studio.site.domains.intro", "SiteDomains", out var domains);
        domains.Children.Add(_hosts);
        _addDomainButton = BuildAddDomain();
        domains.Children.Add(_addDomain);
        domains.Children.Add(_domainList);
        domains.Children.Add(_recordsHint);
        domains.Children.Add(_domainsNotice);

        _vm.PropertyChanged += OnChanged;
        Render(Part.All);
    }

    public StackPanel Root { get; }

    /// <summary>The page has its data, its pictures and nothing is running, for CI frames.</summary>
    public bool IsSettled =>
        !_vm.IsLoading && _vm.Busy == null && _pending == Part.None && _imagesLoading == 0
        && (!_vm.HasSite || _vm.PagesLoaded) && (!_vm.HasSite || !_vm.ShowsDomains || _vm.Domains != null)
        && _vm.Editor?.Busy == null;

    private FrameworkElement Section(string key, string titleKey, string? introKey, string id, out StackPanel body)
    {
        body = new StackPanel { Spacing = 10 };
        var all = new StackPanel { Spacing = 12 };
        var titles = new StackPanel { Spacing = 4 };
        var title = new TextBlock { Text = _l[titleKey], Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] };
        AutomationProperties.SetHeadingLevel(title, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        titles.Children.Add(title);
        if (introKey != null) titles.Children.Add(Ui.Text(_l[introKey], dim: true));
        all.Children.Add(titles);
        all.Children.Add(body);
        var card = LanternGlass.Card(all);
        AutomationProperties.SetAutomationId(card, id);
        _content.Children.Add(card);
        _cards[key] = card;
        return card;
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        var part = e.PropertyName switch
        {
            nameof(SiteViewModel.IsLoading) or nameof(SiteViewModel.LoadFailed) or nameof(SiteViewModel.HasSite) => Part.State,
            nameof(SiteViewModel.Site) => Part.Header | Part.Form | Part.Bar | Part.Pages,
            nameof(SiteViewModel.DraftVersion) => Part.Form,
            nameof(SiteViewModel.Problem) or nameof(SiteViewModel.IsDirty) or nameof(SiteViewModel.Notice) => Part.Bar,
            nameof(SiteViewModel.Busy) => Part.Bar | Part.Pages | Part.Domains,
            nameof(SiteViewModel.Pages) or nameof(SiteViewModel.PagesLoaded) or nameof(SiteViewModel.PagesLimit) or nameof(SiteViewModel.PagesNotice)
                or nameof(SiteViewModel.NewPageSlug) or nameof(SiteViewModel.NewPageTitle) or nameof(SiteViewModel.CanCreatePage) => Part.Pages,
            nameof(SiteViewModel.Domains) or nameof(SiteViewModel.DomainsNotice) or nameof(SiteViewModel.CopiedId) or nameof(SiteViewModel.ShowsDomains)
                or nameof(SiteViewModel.CanAddDomain) => Part.Domains,
            nameof(SiteViewModel.Editor) => Part.Editor,
            null => Part.All,
            _ => Part.None,
        };
        Queue(part);
    }

    private void OnEditorChanged(object? sender, PropertyChangedEventArgs e)
    {
        var part = e.PropertyName switch
        {
            nameof(SitePageViewModel.DraftVersion) or nameof(SitePageViewModel.Page) or nameof(SitePageViewModel.Busy) => Part.EditorForm | Part.EditorBar,
            nameof(SitePageViewModel.Problem) or nameof(SitePageViewModel.IsDirty) or nameof(SitePageViewModel.Notice) => Part.EditorBar,
            _ => Part.None,
        };
        Queue(part);
    }

    private void Queue(Part part)
    {
        if (part == Part.None) return;
        // Coalesced and after the event that changed it, so a combo box is never rebuilt inside its own handler
        var first = _pending == Part.None;
        _pending |= part;
        if (!first) return;
        _queue.TryEnqueue(() =>
        {
            var parts = _pending;
            _pending = Part.None;
            Render(parts);
        });
    }

    private void Render(Part parts)
    {
        if (parts.HasFlag(Part.State))
        {
            _loading.IsActive = _vm.IsLoading;
            _loading.Visibility = _vm.IsLoading ? Visibility.Visible : Visibility.Collapsed;
            _error.Visibility = _vm.LoadFailed && !_vm.IsLoading ? Visibility.Visible : Visibility.Collapsed;
            _content.Visibility = !_vm.IsLoading && !_vm.LoadFailed && _vm.HasSite ? Visibility.Visible : Visibility.Collapsed;
        }
        if (parts.HasFlag(Part.Header)) RenderHeader();
        if (parts.HasFlag(Part.Form)) RenderForm();
        if (parts.HasFlag(Part.Bar)) RenderBar();
        if (parts.HasFlag(Part.Pages)) RenderPages();
        if (parts.HasFlag(Part.Domains)) RenderDomains();
        if (parts.HasFlag(Part.Editor)) RenderEditor();
        if (parts.HasFlag(Part.EditorForm)) RenderEditorForm();
        if (parts.HasFlag(Part.EditorBar)) RenderEditorBar();
    }

    // ---------------------------------------------------------------- Small parts

    private static TextBlock Notice() => new() { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };

    private void Show(TextBlock line, SiteNotice? notice)
    {
        line.Foreground = notice is { IsError: true } ? Ui.Brush("SystemFillColorCriticalBrush") : Ui.Brush("SystemFillColorSuccessBrush");
        Ui.Status(line, notice?.Text(_l));
    }

    private static void Copy(string text)
    {
        try
        {
            var package = new global::Windows.ApplicationModel.DataTransfer.DataPackage();
            package.SetText(text);
            global::Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
        }
        catch (Exception)
        {
        }
    }

    private static Border Pill(string text, string tone, string? id = null)
    {
        var brush = Ui.Brush(tone switch
        {
            "good" => "SystemFillColorSuccessBrush",
            "bad" => "SystemFillColorCriticalBrush",
            "busy" => "SystemFillColorCautionBrush",
            _ => "TextFillColorSecondaryBrush",
        });
        var label = new TextBlock { Text = text, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = brush };
        if (id != null) AutomationProperties.SetAutomationId(label, id);
        return new Border
        {
            Child = label,
            Padding = new Thickness(10, 2, 10, 2), CornerRadius = new CornerRadius(999), BorderThickness = new Thickness(1), BorderBrush = brush,
            Background = LanternGlass.Res("StudioSelectedBrush"), VerticalAlignment = VerticalAlignment.Center,
        };
    }

    private static TextBlock Muted(string text) => new()
    {
        Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = LanternGlass.Res("StudioMutedBrush"),
        TextReadingOrder = TextReadingOrder.DetectFromContent, VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>A host, an address or a path: always left to right.</summary>
    private static TextBlock Code(string text, string? id = null)
    {
        var block = new TextBlock
        {
            Text = text, FlowDirection = FlowDirection.LeftToRight, TextWrapping = TextWrapping.WrapWholeWords, IsTextSelectionEnabled = true,
            FontFamily = new FontFamily("Cascadia Mono, Consolas"), VerticalAlignment = VerticalAlignment.Center,
        };
        if (id != null) AutomationProperties.SetAutomationId(block, id);
        return block;
    }

    private TextBox Entry(string? value, int max, bool? rtl, Action<string> changed, string name, string? placeholder = null, string? id = null)
    {
        var box = new TextBox { Text = value ?? "", PlaceholderText = placeholder ?? "" };
        if (max > 0) box.MaxLength = max;
        if (rtl is { } r) box.FlowDirection = r ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        AutomationProperties.SetName(box, name);
        if (id != null) AutomationProperties.SetAutomationId(box, id);
        box.TextChanged += (_, _) =>
        {
            if (!_syncing) changed(box.Text);
        };
        return box;
    }

    private TextBox TextArea(string? value, bool rtl, double height, string name, Action<string> changed, int max = 0, string? id = null)
    {
        var box = Entry(value, max, rtl, changed, name, id: id);
        box.AcceptsReturn = true;
        box.TextWrapping = TextWrapping.Wrap;
        box.MinHeight = height;
        return box;
    }

    private static StackPanel Field(string label, FrameworkElement control)
    {
        var box = new StackPanel { Spacing = 4 };
        box.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap });
        box.Children.Add(control);
        if (string.IsNullOrEmpty(AutomationProperties.GetName(control))) AutomationProperties.SetName(control, label);
        return box;
    }

    /// <summary>Fields side by side (English and Arabic), as the web's two columns.</summary>
    private static Grid Pair(params FrameworkElement[] fields)
    {
        var grid = new Grid { ColumnSpacing = 12 };
        for (var i = 0; i < fields.Length; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(fields[i], i);
            grid.Children.Add(fields[i]);
        }
        return grid;
    }

    private ComboBox Choice(IEnumerable<string> items, int selected, string name, Action<int> chosen, string? id = null)
    {
        var box = new ComboBox { MinWidth = 200 };
        foreach (var i in items) box.Items.Add(i);
        box.SelectedIndex = selected;
        AutomationProperties.SetName(box, name);
        if (id != null) AutomationProperties.SetAutomationId(box, id);
        box.SelectionChanged += (_, _) =>
        {
            if (!_syncing && box.SelectedIndex >= 0) chosen(box.SelectedIndex);
        };
        return box;
    }

    private Button Push(string text, Action click, string? name = null, string? id = null, bool accent = false)
    {
        var b = Ui.Button(text, click, accent, name, id);
        b.VerticalAlignment = VerticalAlignment.Center;
        return b;
    }

    /// <summary>A button that runs <paramref name="busyKey"/>'s work: it says <paramref name="busyText"/> meanwhile and is off while anything runs.</summary>
    private Button BusyButton(string text, string busyKey, string busyText, Action click, string name, string id)
    {
        var button = Push(text, click, name, id);
        void Sync()
        {
            button.Content = _vm.IsBusyWith(busyKey) ? busyText : text;
            button.IsEnabled = _vm.Busy == null;
        }
        Sync();
        _busyWatchers.Add(Sync);
        return button;
    }

    /// <summary>The site's picture at <paramref name="url"/>, shown as it is (no crop).</summary>
    private Image Picture(string? url, double width, double height)
    {
        // The owner's picture as it is: never mirrored in Arabic
        var image = new Image { Width = width, Height = height, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left, FlowDirection = FlowDirection.LeftToRight };
        AutomationProperties.SetAccessibilityView(image, AccessibilityView.Raw);
        if (string.IsNullOrEmpty(url)) return image;
        if (_images.TryGetValue(url!, out var known))
        {
            image.Source = known;
            return image;
        }
        Ui.Observe(LoadImageAsync(url!, image), "LoadImageAsync");
        return image;
    }

    private async Task LoadImageAsync(string url, Image image)
    {
        _imagesLoading++;
        try
        {
            var bytes = await _vm.LoadImage(url, CancellationToken.None);
            BitmapImage? bitmap = null;
            if (bytes is { Length: > 0 })
            {
                try
                {
                    bitmap = new BitmapImage();
                    using var stream = new MemoryStream(bytes);
                    await bitmap.SetSourceAsync(stream.AsRandomAccessStream());
                }
                catch (Exception)
                {
                    // Not a picture this computer can read: the space stays empty
                    bitmap = null;
                }
            }
            _images[url] = bitmap;
            image.Source = bitmap;
        }
        catch (Exception)
        {
            _images[url] = null;
        }
        finally
        {
            _imagesLoading--;
        }
    }

    // ---------------------------------------------------------------- Header and checklist

    private void RenderHeader()
    {
        _header.Children.Clear();
        _checklist.Children.Clear();
        if (_vm.Site is not { } site) return;
        var line = Ui.Row();
        line.Children.Add(new TextBlock { Text = _l["studio.site.address"], FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        line.Children.Add(Code(site.PrimaryHost, "SiteHost"));
        line.Children.Add(Pill(_l[_vm.StatusKey], _vm.IsLive ? "good" : site.Settings.Status == "suspended" ? "bad" : "busy", "SiteStatus"));
        if (_vm.LiveUrl != null)
        {
            var open = new HyperlinkButton { Content = _l["studio.site.open"], VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetAutomationId(open, "SiteOpen");
            open.Click += (_, _) => _vm.OpenSite();
            line.Children.Add(open);
        }
        _header.Children.Add(line);

        foreach (var item in _vm.Checklist)
        {
            var row = Ui.Row();
            row.Children.Add(new TextBlock
            {
                Text = item.Done ? "✓" : "○",
                Foreground = item.Done ? Ui.Brush("SystemFillColorSuccessBrush") : LanternGlass.Res("StudioMutedBrush"),
            });
            var text = new TextBlock { Text = _l[item.Key], TextWrapping = TextWrapping.Wrap };
            AutomationProperties.SetName(text, _l.Format("studio.site.overview.state", _l[item.Key], _l[item.Done ? "studio.site.overview.done" : "studio.site.overview.todo"]));
            AutomationProperties.SetAutomationId(text, "SiteCheck-" + item.Key.Substring(item.Key.LastIndexOf('.') + 1));
            row.Children.Add(text);
            _checklist.Children.Add(row);
        }
    }

    // ---------------------------------------------------------------- Settings form

    private void RenderForm()
    {
        _form.Children.Clear();
        _busyWatchers.Clear();
        if (_vm.Site is not { } site) return;
        _syncing = true;
        try
        {
            _form.Children.Add(ThemeCard(site));
            _form.Children.Add(BrandCard());
            _form.Children.Add(LanguagesCard());
            _form.Children.Add(MenuCard());
            _form.Children.Add(AboutCard());
            _form.Children.Add(HomeCard());
            _form.Children.Add(SeoCard());
            _form.Children.Add(RedirectsCard());
        }
        finally
        {
            _syncing = false;
        }
    }

    private FrameworkElement FormCard(string key, string titleKey, string? hint, string id, out StackPanel body)
    {
        var all = new StackPanel { Spacing = 10 };
        var title = new TextBlock { Text = _l[titleKey], Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] };
        AutomationProperties.SetHeadingLevel(title, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        all.Children.Add(title);
        if (hint != null) all.Children.Add(Ui.Text(hint, dim: true));
        body = new StackPanel { Spacing = 10 };
        all.Children.Add(body);
        var card = LanternGlass.Card(all);
        AutomationProperties.SetAutomationId(card, id);
        _cards[key] = card;
        return card;
    }

    private FrameworkElement ThemeCard(StudioSite site)
    {
        var card = FormCard("theme", "studio.site.theme", null, "SiteTheme", out var body);
        if (site.UsesChannelDesign)
        {
            var note = Ui.Card(6);
            note.Children.Add(Ui.Text(_l["studio.site.usesChannelDesign"]));
            var edit = new HyperlinkButton { Content = _l["studio.site.editChannelDesign"], Padding = new Thickness(0) };
            edit.Click += (_, _) => _openChannelDesign();
            note.Children.Add(edit);
            body.Children.Add(note);
        }
        body.Children.Add(Ui.Text(_l["studio.site.themeHint"], dim: true));
        var grid = new Grid { ColumnSpacing = 12, RowSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        AutomationProperties.SetName(grid, _l["studio.site.theme"]);
        var i = 0;
        foreach (var theme in site.Themes)
        {
            if (i % 2 == 0) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var tile = new Grid { ColumnSpacing = 8 };
            tile.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            tile.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var radio = new RadioButton { Content = theme.Name(_vm.Lang), GroupName = "SiteTheme", IsChecked = _vm.Draft.ThemeRef == theme.Ref };
            AutomationProperties.SetAutomationId(radio, "SiteTheme-" + theme.Id);
            var reference = theme.Ref;
            radio.Checked += (_, _) =>
            {
                if (!_syncing) _vm.SetTheme(reference);
            };
            tile.Children.Add(radio);
            var version = Muted(theme.Version);
            version.FlowDirection = FlowDirection.LeftToRight;
            Grid.SetColumn(version, 1);
            tile.Children.Add(version);
            var framed = LanternGlass.Card(tile);
            Grid.SetRow(framed, i / 2);
            Grid.SetColumn(framed, i % 2);
            grid.Children.Add(framed);
            i++;
        }
        body.Children.Add(grid);
        return card;
    }

    private FrameworkElement BrandCard()
    {
        var card = FormCard("brand", "studio.site.brand", _l["studio.site.nameHint"], "SiteBrand", out var body);
        var channel = _vm.ActiveChannel?.Name;
        body.Children.Add(Pair(
            Field(_l["studio.site.nameEn"], Entry(_vm.Draft.NameEn, SiteRules.NameMax, false, v => _vm.SetName("en", v), _l["studio.site.nameEn"], channel, "SiteNameEn")),
            Field(_l["studio.site.nameAr"], Entry(_vm.Draft.NameAr, SiteRules.NameMax, true, v => _vm.SetName("ar", v), _l["studio.site.nameAr"], channel, "SiteNameAr"))));
        body.Children.Add(ImageRow("logo", "studio.site.logo", "studio.site.logoHint", _vm.Draft.LogoUrl));
        body.Children.Add(ImageRow("favicon", "studio.site.favicon", "studio.site.faviconHint", _vm.Draft.FaviconUrl));
        return card;
    }

    private FrameworkElement ImageRow(string kind, string titleKey, string hintKey, string? url)
    {
        var row = Ui.Row(12);
        var titles = new StackPanel { Spacing = 2, Width = 220 };
        titles.Children.Add(new TextBlock { Text = _l[titleKey], FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        titles.Children.Add(Muted(_l[hintKey]));
        row.Children.Add(titles);
        if (!string.IsNullOrEmpty(url)) row.Children.Add(Picture(url, 48, 48));
        var id = kind == "favicon" ? "SiteFavicon" : "SiteLogo";
        row.Children.Add(BusyButton(_l["studio.site.upload"], kind, _l["studio.site.uploading"], () => Ui.Observe(UploadAsync(kind), "UploadAsync"), _l.Join(_l["studio.site.upload"], _l[titleKey]), id + "Upload"));
        if (!string.IsNullOrEmpty(url)) row.Children.Add(Push(_l["studio.site.remove"], () => _vm.RemoveImage(kind), _l.Join(_l["studio.site.remove"], _l[titleKey]), id + "Remove"));
        return row;
    }

    private async Task UploadAsync(string kind)
    {
        if (await _pickImage() is { } path) await _vm.UploadImageAsync(kind, path);
    }

    private FrameworkElement LanguagesCard()
    {
        var card = FormCard("languages", "studio.site.languages", null, "SiteLanguages", out var body);
        var keys = new[] { "studio.site.languagesBoth", "studio.site.languagesBothArFirst", "studio.site.languagesEn", "studio.site.languagesAr" };
        var index = SiteRules.LocaleChoices.ToList().IndexOf(_vm.LocalesChoice);
        body.Children.Add(Choice(keys.Select(k => _l[k]), index, _l["studio.site.languages"], i => _vm.SetLocales(SiteRules.LocaleChoices[i]), "SiteLocales"));
        return card;
    }

    private FrameworkElement MenuCard()
    {
        var card = FormCard("menu", "studio.site.navigation", _l.Plural("studio.site.navigationHint", _vm.Limits.NavigationMax), "SiteMenu", out var body);
        var items = _vm.Draft.Navigation;
        for (var i = 0; i < items.Count; i++) body.Children.Add(MenuItem(items[i], i, items.Count));
        var add = Push(_l["studio.site.navAdd"], _vm.AddNav, id: "SiteMenuAdd");
        add.IsEnabled = _vm.CanAddNav;
        body.Children.Add(add);
        return card;
    }

    private FrameworkElement MenuItem(SiteNavItem item, int index, int count)
    {
        var box = Ui.Card(8);
        AutomationProperties.SetAutomationId(box, "SiteMenuItem-" + index);
        var head = new Grid { ColumnSpacing = 8 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var kinds = _vm.NavKindsFor(item);
        head.Children.Add(Choice(kinds.Select(k => _l["studio.site.navKinds." + k]), kinds.ToList().IndexOf(item.Kind), _l["studio.site.navigation"], i => _vm.SetNavKind(index, kinds[i]), "SiteMenuKind-" + index));
        var label = _l["studio.site.navKinds." + item.Kind];
        var actions = Ui.Row(4);
        var up = Push(_l["studio.site.navUp"], () => _vm.MoveNav(index, -1), _l.Format("studio.site.pages.blockAction", _l["studio.site.navUp"], label));
        up.IsEnabled = index > 0;
        actions.Children.Add(up);
        var down = Push(_l["studio.site.navDown"], () => _vm.MoveNav(index, 1), _l.Format("studio.site.pages.blockAction", _l["studio.site.navDown"], label));
        down.IsEnabled = index < count - 1;
        actions.Children.Add(down);
        actions.Children.Add(Push(_l["studio.site.navRemove"], () => _vm.RemoveNav(index), _l.Format("studio.site.pages.blockAction", _l["studio.site.navRemove"], label)));
        Grid.SetColumn(actions, 1);
        head.Children.Add(actions);
        box.Children.Add(head);
        box.Children.Add(Pair(
            Entry(item.LabelEn, SiteRules.NavLabelMax, false, v => _vm.SetNavLabel(index, "en", v), _l["studio.site.navLabelEn"], _l["studio.site.navLabelEn"]),
            Entry(item.LabelAr, SiteRules.NavLabelMax, true, v => _vm.SetNavLabel(index, "ar", v), _l["studio.site.navLabelAr"], _l["studio.site.navLabelAr"])));
        if (item.Kind == "url")
        {
            box.Children.Add(Entry(item.Url, 2000, false, v => _vm.SetNavUrl(index, v), _l["studio.site.navUrl"], _l["studio.site.navUrl"], "SiteMenuUrl-" + index));
        }
        else if (item.Kind == "page")
        {
            var pages = _vm.SitePages;
            if (pages.Count == 0) box.Children.Add(Muted(_l["studio.site.navNoPages"]));
            else box.Children.Add(Choice(pages.Select(p => p.Title(_vm.Lang)), pages.Select(p => p.Id).ToList().IndexOf(item.PageId ?? ""), _l["studio.site.navPage"], i => _vm.SetNavPage(index, pages[i].Id), "SiteMenuPage-" + index));
        }
        return box;
    }

    private FrameworkElement AboutCard()
    {
        var card = FormCard("about", "studio.site.about", _l["studio.site.aboutHint"], "SiteAbout", out var body);
        body.Children.Add(Field(_l["studio.site.aboutEn"], TextArea(_vm.Draft.AboutEn, false, 96, _l["studio.site.aboutEn"], v => _vm.SetAbout("en", v), SiteRules.AboutMax, "SiteAboutEn")));
        body.Children.Add(Field(_l["studio.site.aboutAr"], TextArea(_vm.Draft.AboutAr, true, 96, _l["studio.site.aboutAr"], v => _vm.SetAbout("ar", v), SiteRules.AboutMax, "SiteAboutAr")));
        return card;
    }

    private FrameworkElement HomeCard()
    {
        var card = FormCard("home", "studio.site.home.title", _l["studio.site.home.hint"], "SiteHome", out var body);
        var pages = _vm.SitePages;
        var labels = new List<string> { _l["studio.site.home.none"] };
        labels.AddRange(pages.Select(p => p.Title(_vm.Lang)));
        var at = _vm.Draft.HomePageId == null ? 0 : pages.Select(p => p.Id).ToList().IndexOf(_vm.Draft.HomePageId) + 1;
        body.Children.Add(Field(_l["studio.site.home.page"], Choice(labels, at, _l["studio.site.home.page"], i => _vm.SetHomePage(i == 0 ? null : pages[i - 1].Id), "SiteHomePage")));
        return card;
    }

    private FrameworkElement SeoCard()
    {
        var card = FormCard("seo", "studio.site.seo.title", _l["studio.site.seo.hint"], "SiteSeo", out var body);
        var title = Field(_l["studio.site.seo.titleTemplate"], Entry(_vm.Draft.Seo.TitleTemplate, SiteRules.SeoTitleMax, null, _vm.SetSeoTitle, _l["studio.site.seo.titleTemplate"], _l["studio.site.seo.titlePlaceholder"], "SiteSeoTitle"));
        title.Children.Add(Muted(_l["studio.site.seo.titleTemplateHint"]));
        body.Children.Add(title);
        body.Children.Add(Field(_l["studio.site.seo.descriptionEn"], TextArea(_vm.Draft.Seo.DescriptionEn, false, 56, _l["studio.site.seo.descriptionEn"], v => _vm.SetSeoDescription("en", v), 300, "SiteSeoDescriptionEn")));
        body.Children.Add(Field(_l["studio.site.seo.descriptionAr"], TextArea(_vm.Draft.Seo.DescriptionAr, true, 56, _l["studio.site.seo.descriptionAr"], v => _vm.SetSeoDescription("ar", v), 300, "SiteSeoDescriptionAr")));
        body.Children.Add(Pair(
            Field(_l["studio.site.seo.google"], Entry(_vm.Draft.Seo.GoogleVerification, SiteRules.VerificationMax, false, v => _vm.SetVerification("google", v), _l["studio.site.seo.google"], id: "SiteSeoGoogle")),
            Field(_l["studio.site.seo.bing"], Entry(_vm.Draft.Seo.BingVerification, SiteRules.VerificationMax, false, v => _vm.SetVerification("bing", v), _l["studio.site.seo.bing"], id: "SiteSeoBing"))));
        body.Children.Add(Muted(_l["studio.site.seo.verificationHint"]));
        return card;
    }

    private FrameworkElement RedirectsCard()
    {
        var card = FormCard("redirects", "studio.site.redirects.title", _l.Plural("studio.site.redirects.hint", SiteRules.RedirectsMax), "SiteRedirects", out var body);
        var list = _vm.Draft.Redirects;
        for (var i = 0; i < list.Count; i++)
        {
            var index = i;
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var from = Field(_l["studio.site.redirects.from"], Entry(list[i].From, 500, false, v => _vm.SetRedirect(index, v, null), _l["studio.site.redirects.from"], _l["studio.site.redirects.fromPlaceholder"], "SiteRedirectFrom-" + i));
            row.Children.Add(from);
            var to = Field(_l["studio.site.redirects.to"], Entry(list[i].To, 2000, false, v => _vm.SetRedirect(index, null, v), _l["studio.site.redirects.to"], _l["studio.site.redirects.toPlaceholder"], "SiteRedirectTo-" + i));
            Grid.SetColumn(to, 1);
            row.Children.Add(to);
            var remove = Push(_l["studio.site.redirects.remove"], () => _vm.RemoveRedirect(index), id: "SiteRedirectRemove-" + i);
            remove.VerticalAlignment = VerticalAlignment.Bottom;
            Grid.SetColumn(remove, 2);
            row.Children.Add(remove);
            body.Children.Add(row);
        }
        var add = Push(_l["studio.site.redirects.add"], _vm.AddRedirect, id: "SiteRedirectAdd");
        add.IsEnabled = _vm.CanAddRedirect;
        body.Children.Add(add);
        return card;
    }

    private void RenderBar()
    {
        _save.Content = _vm.IsBusyWith("save") ? _l["studio.site.saving"] : _l["studio.site.save"];
        _save.IsEnabled = _vm.CanSave;
        _preview.IsEnabled = _vm.CanPreview;
        if (_vm.Problem is { } problem)
        {
            _message.Foreground = Ui.Brush("SystemFillColorCriticalBrush");
            Ui.Status(_message, _l[_vm.ProblemKey(problem)]);
        }
        else
        {
            Show(_message, _vm.Notice);
        }
        _reload.Visibility = _vm.Problem == null && _vm.Notice?.Conflict == true ? Visibility.Visible : Visibility.Collapsed;
        foreach (var sync in _busyWatchers) sync();
    }

    // ---------------------------------------------------------------- Pages

    private Button BuildNewPage()
    {
        _newPage.Children.Add(new TextBlock { Text = _l["studio.site.pages.add"], FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        _newTitle.FlowDirection = _l.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        AutomationProperties.SetAutomationId(_newTitle, "SiteNewPageTitle");
        _newTitle.TextChanged += (_, _) =>
        {
            if (!_syncing) _vm.NewPageTitle = _newTitle.Text;
        };
        _newPage.Children.Add(Field(_l["studio.site.pages.titleLabel"], _newTitle));
        AutomationProperties.SetAutomationId(_newSlug, "SiteNewPageSlug");
        _newSlug.TextChanged += (_, _) =>
        {
            if (!_syncing) _vm.TypeNewPageSlug(_newSlug.Text);
        };
        var slug = Field(_l["studio.site.pages.slug"], _newSlug);
        _newSlugHint.FlowDirection = FlowDirection.LeftToRight;
        _newSlugHint.HorizontalAlignment = _l.IsRtl ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        slug.Children.Add(_newSlugHint);
        _newPage.Children.Add(slug);
        var create = Push(_l["studio.site.pages.create"], () => Ui.Observe(_vm.CreatePageAsync(), "CreatePageAsync"), id: "SiteNewPageCreate", accent: true);
        create.HorizontalAlignment = HorizontalAlignment.Left;
        _newPage.Children.Add(create);
        return create;
    }

    private void RenderPages()
    {
        _pagesHint.Text = _l.Plural("studio.site.pages.hint", _vm.PagesLimit > 0 ? _vm.PagesLimit : _vm.Limits.PagesMax);
        _pageList.Children.Clear();
        if (!_vm.PagesLoaded) _pageList.Children.Add(Muted(_l["studio.site.pages.loading"]));
        else if (_vm.Pages.Count == 0) _pageList.Children.Add(Ui.Text(_l["studio.site.pages.none"], dim: true));
        foreach (var page in _vm.PagesLoaded ? _vm.Pages : Array.Empty<SitePageSummary>())
        {
            var head = new Grid { ColumnSpacing = 8 };
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var titles = new StackPanel { Spacing = 2 };
            titles.Children.Add(new TextBlock { Text = page.Title(_vm.Lang), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            titles.Children.Add(Code("/" + page.Slug + "/"));
            head.Children.Add(titles);
            var pill = Pill(_l[page.IsPublished ? "studio.site.pages.published" : "studio.site.pages.draft"], page.IsPublished ? "good" : "quiet", "SitePageStatus-" + page.Id);
            Grid.SetColumn(pill, 1);
            head.Children.Add(pill);
            var edit = Push(_l["studio.site.pages.edit"], () => Ui.Observe(_vm.OpenPageAsync(page.Id), "OpenPageAsync"), _l.Format("studio.site.pages.editPage", page.Title(_vm.Lang)), "SitePageEdit-" + page.Id);
            edit.IsEnabled = _vm.Busy == null;
            Grid.SetColumn(edit, 2);
            head.Children.Add(edit);
            var row = Ui.Card(4);
            row.Children.Add(head);
            _pageList.Children.Add(row);
        }

        _newPage.Visibility = _vm.ShowsNewPage ? Visibility.Visible : Visibility.Collapsed;
        _syncing = true;
        try
        {
            if (_newTitle.Text != _vm.NewPageTitle) _newTitle.Text = _vm.NewPageTitle;
            if (_newSlug.Text != _vm.NewPageSlug) _newSlug.Text = _vm.NewPageSlug;
        }
        finally
        {
            _syncing = false;
        }
        _newSlugHint.Text = _l.Format("studio.site.pages.slugHint", _vm.NewPageSlug.Length > 0 ? _vm.NewPageSlug : "…");
        _create.Content = _vm.IsBusyWith("create") ? _l["studio.site.pages.creating"] : _l["studio.site.pages.create"];
        _create.IsEnabled = _vm.CanCreatePage;
        Show(_pagesNotice, _vm.PagesNotice);
    }

    // ---------------------------------------------------------------- Domains

    private Button BuildAddDomain()
    {
        _addDomain.Children.Add(new TextBlock { Text = _l["studio.site.domains.addLabel"] });
        var row = Ui.Row();
        _domainHost.PlaceholderText = _l["studio.site.domains.addHint"];
        AutomationProperties.SetName(_domainHost, _l["studio.site.domains.addLabel"]);
        AutomationProperties.SetAutomationId(_domainHost, "SiteDomainHost");
        _domainHost.TextChanged += (_, _) =>
        {
            if (!_syncing) _vm.DomainHost = _domainHost.Text;
        };
        row.Children.Add(_domainHost);
        var add = Push(_l["studio.site.domains.add"], () => Ui.Observe(_vm.AddDomainAsync(), "AddDomainAsync"), id: "SiteDomainAdd", accent: true);
        row.Children.Add(add);
        _addDomain.Children.Add(row);
        _addDomain.Children.Add(_domainLimit);
        return add;
    }

    private void RenderDomains()
    {
        _domainsCard.Visibility = _vm.ShowsDomains ? Visibility.Visible : Visibility.Collapsed;
        Show(_domainsNotice, _vm.DomainsNotice);
        _hosts.Children.Clear();
        _domainList.Children.Clear();
        if (_vm.Domains is not { } view)
        {
            _addDomain.Visibility = Visibility.Collapsed;
            _recordsHint.Visibility = Visibility.Collapsed;
            if (_vm.ShowsDomains && _vm.DomainsNotice == null) _domainList.Children.Add(Muted(_l["studio.site.domains.loading"]));
            return;
        }
        var busy = _vm.Busy != null;

        if (view.Hosts.Count > 0)
        {
            _hosts.Children.Add(new TextBlock { Text = _l["studio.site.domains.primary"], FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            _hosts.Children.Add(Ui.Text(_l["studio.site.domains.primaryHint"], dim: true));
            foreach (var h in view.Hosts)
            {
                var row = Ui.Row();
                row.Children.Add(Code(h.Host));
                if (h.Primary)
                {
                    row.Children.Add(Pill(_l["studio.site.domains.primary"], "good", "SitePrimaryHost"));
                }
                else
                {
                    var make = Push(_l["studio.site.domains.makePrimary"], () => Ui.Observe(_vm.MakePrimaryAsync(h.Host), "MakePrimaryAsync"), _l.Format("studio.site.domains.makePrimaryNamed", h.Host), "SiteMakePrimary-" + h.Host);
                    make.IsEnabled = !busy;
                    row.Children.Add(make);
                }
                _hosts.Children.Add(row);
            }
        }

        // No own domains allowed any more: existing ones stay manageable, nothing to add, no words
        _addDomain.Visibility = view.Limit > 0 ? Visibility.Visible : Visibility.Collapsed;
        _syncing = true;
        try
        {
            if (_domainHost.Text != _vm.DomainHost) _domainHost.Text = _vm.DomainHost;
        }
        finally
        {
            _syncing = false;
        }
        _addDomainButton.Content = _vm.IsBusyWith("add") ? _l["studio.site.domains.adding"] : _l["studio.site.domains.add"];
        _addDomainButton.IsEnabled = _vm.CanAddDomain;
        _domainLimit.Text = _l.Plural("studio.site.domains.limit", view.Limit);

        if (view.Domains.Count == 0 && view.Limit > 0) _domainList.Children.Add(Ui.Text(_l["studio.site.domains.none"], dim: true));
        foreach (var d in view.Domains) _domainList.Children.Add(DomainCard(d, busy));
        _recordsHint.Text = _l["studio.site.domains.recordsHint"];
        _recordsHint.Visibility = view.HasPending ? Visibility.Visible : Visibility.Collapsed;
    }

    private FrameworkElement DomainCard(SiteDomain d, bool busy)
    {
        var card = Ui.Card(10);
        AutomationProperties.SetAutomationId(card, "SiteDomain-" + d.Host);
        var head = Ui.Row();
        var host = Code(d.Host);
        host.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        head.Children.Add(host);
        head.Children.Add(Pill(_l["studio.site.domains.status." + d.Status], d.IsLive ? "good" : d.Status == "failed" ? "bad" : "busy", "SiteDomainStatus-" + d.Host));
        if (d.CheckedAt is { } at) head.Children.Add(Muted(_l.Format("studio.site.domains.checkedAt", _l.DateTime(at))));
        card.Children.Add(head);
        if (!d.IsLive && !string.IsNullOrEmpty(d.Error)) card.Children.Add(Code(d.Error!));
        if (!d.IsLive)
        {
            card.Children.Add(new TextBlock { Text = _l["studio.site.domains.recordsTitle"], FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            var grid = new Grid { ColumnSpacing = 12, RowSpacing = 6 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.4, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var col = 0;
            foreach (var key in new[] { "type", "name", "value" })
            {
                var h = Muted(_l["studio.site.domains." + key]);
                Grid.SetColumn(h, col++);
                grid.Children.Add(h);
            }
            for (var i = 0; i < d.Records.Count; i++)
            {
                var r = d.Records[i];
                var id = r.Name + "-" + i;
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var type = Code(r.Type);
                Grid.SetRow(type, i + 1);
                grid.Children.Add(type);
                var name = CopyCell(r.Name, id + "-n", _l["studio.site.domains.name"] + " " + r.Name, null);
                Grid.SetRow(name, i + 1);
                Grid.SetColumn(name, 1);
                grid.Children.Add(name);
                var value = CopyCell(r.Value, id + "-v", _l["studio.site.domains.value"] + " " + r.Value, _l["studio.site.domains.purpose." + r.Purpose]);
                Grid.SetRow(value, i + 1);
                Grid.SetColumn(value, 2);
                grid.Children.Add(value);
            }
            card.Children.Add(grid);
            if (SiteRules.IsApex(d.Host)) card.Children.Add(Ui.Text(_l["studio.site.domains.apexHint"], dim: true));
        }
        var actions = Ui.Row();
        if (!d.IsLive)
        {
            var check = Push(_vm.IsBusyWith("check:" + d.Host) ? _l["studio.site.domains.checking"] : _l["studio.site.domains.checkNow"], () => Ui.Observe(_vm.RefreshDomainAsync(d.Host), "RefreshDomainAsync"), id: "SiteDomainCheck-" + d.Host);
            check.IsEnabled = !busy;
            actions.Children.Add(check);
        }
        var remove = Push(_l["studio.site.domains.remove"], () => Ui.Observe(_vm.RemoveDomainAsync(d.Host), "RemoveDomainAsync"), _l.Format("studio.site.domains.removeNamed", d.Host), "SiteDomainRemove-" + d.Host);
        remove.IsEnabled = !busy;
        actions.Children.Add(remove);
        card.Children.Add(actions);
        return card;
    }

    private FrameworkElement CopyCell(string text, string id, string what, string? purpose)
    {
        var box = new StackPanel { Spacing = 2 };
        var line = new Grid { ColumnSpacing = 4 };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line.Children.Add(Code(text));
        var copy = Push(_vm.CopiedId == id ? _l["studio.site.domains.copied"] : _l["studio.site.domains.copy"], () => _vm.Copy(text, id), _l.Format("studio.site.domains.copyLabel", what), "SiteCopy-" + id);
        copy.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetColumn(copy, 1);
        line.Children.Add(copy);
        box.Children.Add(line);
        if (purpose != null) box.Children.Add(Muted(purpose));
        return box;
    }

    // ---------------------------------------------------------------- Page editor

    private void RenderEditor()
    {
        if (_editor != null) _editor.PropertyChanged -= OnEditorChanged;
        _editor = _vm.Editor;
        _settings.Visibility = _editor == null ? Visibility.Visible : Visibility.Collapsed;
        _editorPage.Visibility = _editor == null ? Visibility.Collapsed : Visibility.Visible;
        if (_editor == null)
        {
            _editorPage.Children.Clear();
            return;
        }
        _editor.PropertyChanged += OnEditorChanged;
        RenderEditorForm();
        RenderEditorBar();
        Root.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0, AnimationDesired = false });
    }

    private void RenderEditorForm()
    {
        _editorPage.Children.Clear();
        if (_editor is not { } ed) return;
        _syncing = true;
        try
        {
            var back = new HyperlinkButton { Content = _l["studio.site.pages.back"], Padding = new Thickness(0), IsEnabled = ed.Busy == null };
            AutomationProperties.SetAutomationId(back, "SitePageBack");
            back.Click += (_, _) => _vm.CloseEditor();
            _editorPage.Children.Add(back);
            _editorPage.Children.Add(Ui.Heading(ed.Heading));
            var meta = Ui.Row();
            meta.Children.Add(Code("/" + ed.Page.Summary.Slug + "/"));
            meta.Children.Add(Pill(_l[ed.IsPublished ? "studio.site.pages.published" : "studio.site.pages.draft"], ed.IsPublished ? "good" : "quiet", "SitePageEditorStatus"));
            _editorPage.Children.Add(meta);

            // Title, address, description
            var fields = new StackPanel { Spacing = 10 };
            AutomationProperties.SetName(fields, _l["studio.site.pages.titleLabel"]);
            fields.Children.Add(Pair(ed.Locales.Select(lang => (FrameworkElement)Field(
                _l[lang == "en" ? "studio.site.pages.titleEn" : "studio.site.pages.titleAr"],
                Entry(lang == "ar" ? ed.Draft.TitleAr : ed.Draft.TitleEn, SiteRules.PageTitleMax, lang == "ar", v => ed.SetTitle(lang, v),
                    _l[lang == "en" ? "studio.site.pages.titleEn" : "studio.site.pages.titleAr"], id: "SitePageTitle-" + lang))).ToArray()));
            fields.Children.Add(Field(_l["studio.site.pages.slug"], Entry(ed.Draft.Slug, SiteRules.PageSlugMax, false, ed.SetSlug, _l["studio.site.pages.slug"], id: "SitePageSlug")));
            foreach (var lang in ed.Locales)
            {
                var key = lang == "en" ? "studio.site.pages.descriptionEn" : "studio.site.pages.descriptionAr";
                fields.Children.Add(Field(_l[key], TextArea(lang == "ar" ? ed.Draft.DescriptionAr : ed.Draft.DescriptionEn, lang == "ar", 56, _l[key], v => ed.SetDescription(lang, v), SiteRules.PageDescriptionMax, "SitePageDescription-" + lang)));
            }
            _editorPage.Children.Add(LanternGlass.Card(fields));

            // Blocks
            var blocks = new StackPanel { Spacing = 10 };
            var blocksTitle = new TextBlock { Text = _l["studio.site.pages.blocksFor"], Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] };
            AutomationProperties.SetHeadingLevel(blocksTitle, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
            blocks.Children.Add(blocksTitle);
            if (ed.Locales.Count > 1)
            {
                var tabs = Ui.Row(6);
                AutomationProperties.SetName(tabs, _l["studio.site.pages.blocksFor"]);
                foreach (var lang in ed.Locales)
                {
                    var tab = new RadioButton { Content = _l[lang == "en" ? "studio.site.pages.blocksEn" : "studio.site.pages.blocksAr"], GroupName = "SitePageTab", IsChecked = ed.Tab == lang };
                    AutomationProperties.SetAutomationId(tab, "SitePageTab-" + lang);
                    tab.Checked += (_, _) =>
                    {
                        if (!_syncing) ed.Tab = lang;
                    };
                    tabs.Children.Add(tab);
                }
                blocks.Children.Add(tabs);
            }
            var list = ed.Blocks;
            for (var i = 0; i < list.Count; i++) blocks.Children.Add(BlockCard(ed, list[i], i, list.Count));
            var add = Ui.Row();
            var types = SiteRules.BlockTypes;
            add.Children.Add(Choice(types.Select(t => _l["studio.site.pages.blockTypes." + t]), types.ToList().IndexOf(ed.AddType), _l["studio.site.pages.addBlock"], i => ed.AddType = types[i], "SitePageBlockType"));
            var addButton = Push(_l["studio.site.pages.addBlock"], ed.AddBlock, id: "SitePageBlockAdd");
            addButton.IsEnabled = ed.CanAddBlock;
            add.Children.Add(addButton);
            blocks.Children.Add(add);
            var blocksCard = LanternGlass.Card(blocks);
            AutomationProperties.SetAutomationId(blocksCard, "SitePageBlocks");
            _cards["blocks"] = blocksCard;
            _editorPage.Children.Add(blocksCard);

            // Saved versions
            var revisions = new StackPanel { Spacing = 8 };
            var revisionsTitle = new TextBlock { Text = _l["studio.site.pages.revisions"], Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] };
            AutomationProperties.SetHeadingLevel(revisionsTitle, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
            revisions.Children.Add(revisionsTitle);
            if (ed.Page.Revisions.Count == 0) revisions.Children.Add(Ui.Text(_l["studio.site.pages.noRevisions"], dim: true));
            for (var i = 0; i < ed.Page.Revisions.Count; i++)
            {
                var index = i;
                var r = ed.Page.Revisions[i];
                var row = Ui.Row();
                var when = r.SavedAt is { } at ? _l.DateTime(at) : "";
                row.Children.Add(new TextBlock { Text = when, VerticalAlignment = VerticalAlignment.Center });
                var restore = Push(_l["studio.site.pages.restore"], () => Ui.Observe(ed.RestoreAsync(index), "RestoreAsync"), _l.Format("studio.site.pages.blockAction", _l["studio.site.pages.restore"], when), "SitePageRestore-" + i);
                restore.IsEnabled = ed.Busy == null;
                row.Children.Add(restore);
                revisions.Children.Add(row);
            }
            var revisionsCard = LanternGlass.Card(revisions);
            _cards["revisions"] = revisionsCard;
            _editorPage.Children.Add(revisionsCard);
            _editorPage.Children.Add(_editorBar);
        }
        finally
        {
            _syncing = false;
        }
    }

    private FrameworkElement BlockCard(SitePageViewModel ed, SiteBlock b, int i, int count)
    {
        var card = Ui.Card(8);
        AutomationProperties.SetAutomationId(card, "SitePageBlock-" + i);
        var typeName = _l["studio.site.pages.blockTypes." + b.Type];
        var named = _l.Format("studio.site.pages.blockLabel", typeName, _l.Number(i + 1));
        var head = new Grid { ColumnSpacing = 8 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(new TextBlock { Text = typeName, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        var actions = Ui.Row(4);
        var up = Push(_l["studio.site.pages.moveUp"], () => ed.MoveBlock(i, -1), _l.Format("studio.site.pages.blockAction", _l["studio.site.pages.moveUp"], named));
        up.IsEnabled = i > 0;
        actions.Children.Add(up);
        var down = Push(_l["studio.site.pages.moveDown"], () => ed.MoveBlock(i, 1), _l.Format("studio.site.pages.blockAction", _l["studio.site.pages.moveDown"], named));
        down.IsEnabled = i < count - 1;
        actions.Children.Add(down);
        actions.Children.Add(Push(_l["studio.site.pages.removeBlock"], () => ed.RemoveBlock(i), _l.Format("studio.site.pages.blockAction", _l["studio.site.pages.removeBlock"], named)));
        Grid.SetColumn(actions, 1);
        head.Children.Add(actions);
        card.Children.Add(head);
        var rtl = ed.Tab == "ar";
        switch (b.Type)
        {
            case "markdown":
                card.Children.Add(Field(_l["studio.site.pages.text"], TextArea(b.Text, rtl, 120, _l["studio.site.pages.text"], v => ed.EditBlock(i, x => x.Text = v), SiteRules.MarkdownMax)));
                break;
            case "image":
            {
                var row = Ui.Row(12);
                if (!string.IsNullOrEmpty(b.Url)) row.Children.Add(Picture(b.Url, 160, 90));
                var upload = Push(ed.IsBusyWith("img:" + i) ? _l["studio.site.uploading"] : _l["studio.site.upload"], () => Ui.Observe(UploadBlockImageAsync(ed, i), "UploadBlockImageAsync"), _l.Format("studio.site.pages.blockAction", _l["studio.site.upload"], named));
                upload.IsEnabled = ed.Busy == null;
                row.Children.Add(upload);
                card.Children.Add(Field(_l["studio.site.pages.imageUrl"], row));
                card.Children.Add(Field(_l["studio.site.pages.imageAlt"], Entry(b.Alt, 300, rtl, v => ed.EditBlock(i, x => x.Alt = v), _l["studio.site.pages.imageAlt"])));
                card.Children.Add(Field(_l["studio.site.pages.caption"], Entry(b.Caption, 300, rtl, v => ed.EditBlock(i, x => x.Caption = v.Length == 0 ? null : v), _l["studio.site.pages.caption"])));
                break;
            }
            case "video":
                card.Children.Add(Field(_l["studio.site.pages.videoId"], Entry(b.VideoId, 200, false, v => ed.SetVideo(i, v), _l["studio.site.pages.videoId"])));
                break;
            case "cta":
                card.Children.Add(Pair(
                    Field(_l["studio.site.pages.ctaLabel"], Entry(b.Label, 80, rtl, v => ed.EditBlock(i, x => x.Label = v), _l["studio.site.pages.ctaLabel"])),
                    Field(_l["studio.site.pages.ctaHref"], Entry(b.Href, 2000, false, v => ed.EditBlock(i, x => x.Href = v.Trim()), _l["studio.site.pages.ctaHref"]))));
                break;
            case "quote":
                card.Children.Add(Field(_l["studio.site.pages.quote"], TextArea(b.Text, rtl, 72, _l["studio.site.pages.quote"], v => ed.EditBlock(i, x => x.Text = v), 2000)));
                card.Children.Add(Field(_l["studio.site.pages.cite"], Entry(b.Cite, 200, rtl, v => ed.EditBlock(i, x => x.Cite = v.Length == 0 ? null : v), _l["studio.site.pages.cite"])));
                break;
            case "posts":
            case "videos":
            {
                var number = new NumberBox
                {
                    Value = b.Count, Minimum = 1, Maximum = SiteRules.CountMax(b.Type), SmallChange = 1,
                    SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Inline, HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 140,
                };
                AutomationProperties.SetName(number, _l["studio.site.pages.count"]);
                number.ValueChanged += (_, e) =>
                {
                    if (!_syncing && !double.IsNaN(e.NewValue)) ed.SetCount(i, (int)Math.Round(e.NewValue));
                };
                var parts = new List<FrameworkElement> { Field(_l["studio.site.pages.count"], number) };
                if (b.Type == "videos") parts.Add(Field(_l["studio.site.pages.playlistId"], Entry(b.PlaylistId, 200, false, v => ed.EditBlock(i, x => x.PlaylistId = v.Trim().Length == 0 ? null : v.Trim()), _l["studio.site.pages.playlistId"])));
                card.Children.Add(Pair(parts.ToArray()));
                break;
            }
        }
        return card;
    }

    private async Task UploadBlockImageAsync(SitePageViewModel ed, int index)
    {
        if (await _pickImage() is { } path) await ed.UploadImageAsync(index, path);
    }

    private void RenderEditorBar()
    {
        _editorBar.Children.Clear();
        if (_editor is not { } ed) return;
        var save = Push(ed.IsBusyWith("save") ? _l["studio.site.pages.saving"] : _l["studio.site.pages.save"], () => Ui.Observe(ed.SaveAsync(), "SaveAsync"), id: "SitePageSave", accent: true);
        save.IsEnabled = ed.CanSave;
        _editorBar.Children.Add(save);
        var publish = Push(_l[ed.IsPublished ? "studio.site.pages.unpublish" : "studio.site.pages.publish"], () => Ui.Observe(ed.TogglePublishAsync(), "TogglePublishAsync"), id: "SitePagePublish");
        publish.IsEnabled = ed.CanPublish;
        _editorBar.Children.Add(publish);
        var preview = Push(_l["studio.site.pages.preview"], () => Ui.Observe(ed.PreviewAsync(), "PreviewAsync"), id: "SitePagePreview");
        preview.IsEnabled = ed.Busy == null;
        _editorBar.Children.Add(preview);
        var delete = Push(_l["studio.site.pages.delete"], () => Ui.Observe(ed.DeleteAsync(), "DeleteAsync"), id: "SitePageDelete");
        delete.IsEnabled = ed.Busy == null;
        _editorBar.Children.Add(delete);
        if (ed.Problem is { } problem)
        {
            _editorMessage.Foreground = Ui.Brush("SystemFillColorCriticalBrush");
            Ui.Status(_editorMessage, _l["studio.site.pages.errors." + problem]);
        }
        else
        {
            Show(_editorMessage, ed.Notice);
        }
        _editorMessage.VerticalAlignment = VerticalAlignment.Center;
        _editorMessage.MaxWidth = 420;
        AutomationProperties.SetAutomationId(_editorMessage, "SitePageMessage");
        _editorBar.Children.Add(_editorMessage);
    }

    // ---------------------------------------------------------------- CI

    /// <summary>The card a CI frame shows, at the top of the page.</summary>
    public void ScrollTo(string section)
    {
        if (_cards.TryGetValue(section, out var card)) card.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0, AnimationDesired = false });
    }
}
