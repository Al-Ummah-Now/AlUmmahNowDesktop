using System.ComponentModel;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Site;

namespace AlUmmahNow.Studio.Linux;

/// <summary>
/// Studio → Site, as on the web and on Windows: the address, status and checklist; Theme, Name and logo, Languages,
/// Menu, About, Home, Search engines and Redirects, with Save and Preview always at the bottom; Pages (New page and the
/// list); Domains (own domains with their DNS records, Check now, the main address, Remove). Edit opens the page
/// editor in place: title, address and description per language, the blocks per language, saved versions, and Save page,
/// Publish, Preview and Delete page.
/// </summary>
public sealed class StudioSitePage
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
    private readonly Gtk.Window _window;
    private readonly Action _openChannelDesign;
    private readonly Gtk.Stack _views = Gtk.Stack.New();

    // Settings view
    private readonly Gtk.ScrolledWindow _scroll = Gtk.ScrolledWindow.New();
    private readonly Gtk.Box _page;
    private readonly Gtk.Spinner _loading = Gtk.Spinner.New();
    private readonly Gtk.Box _error = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
    private readonly Gtk.Box _content = Gtk.Box.New(Gtk.Orientation.Vertical, 16);
    private readonly Gtk.Box _header = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
    private readonly Gtk.Box _checklist;
    private readonly Gtk.Box _form = Gtk.Box.New(Gtk.Orientation.Vertical, 16);
    private readonly Dictionary<string, Gtk.Box> _cards = new(StringComparer.Ordinal);
    private readonly Gtk.Box _bar = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
    private readonly Gtk.Button _save;
    private readonly Gtk.Button _preview;
    private readonly Gtk.Label _message = Ui.Label("");
    private readonly Gtk.Button _reload;
    private readonly List<Action> _busyWatchers = new();

    // Pages
    private readonly Gtk.Box _pagesCard;
    private readonly Gtk.Label _pagesHint = Ui.Label("", dim: true);
    private readonly Gtk.Box _pageList = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
    private readonly Gtk.Box _newPage = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
    private readonly Gtk.Entry _newTitle = Gtk.Entry.New();
    private readonly Gtk.Entry _newSlug = Gtk.Entry.New();
    private readonly Gtk.Label _newSlugHint = Ui.Label("", dim: true);
    private readonly Gtk.Button _create;
    private readonly Gtk.Label _pagesNotice = Ui.Label("");

    // Domains
    private readonly Gtk.Box _domainsCard;
    private readonly Gtk.Box _domainsBody = Gtk.Box.New(Gtk.Orientation.Vertical, 12);
    private readonly Gtk.Box _hosts = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
    private readonly Gtk.Box _addDomain = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
    private readonly Gtk.Entry _domainHost = Gtk.Entry.New();
    private readonly Gtk.Button _addDomainButton;
    private readonly Gtk.Label _domainLimit = Ui.Label("", dim: true);
    private readonly Gtk.Box _domainList = Gtk.Box.New(Gtk.Orientation.Vertical, 12);
    private readonly Gtk.Label _recordsHint = Ui.Label("", dim: true);
    private readonly Gtk.Label _domainsNotice = Ui.Label("");

    // Page editor
    private readonly Gtk.ScrolledWindow _editorScroll = Gtk.ScrolledWindow.New();
    private readonly Gtk.Box _editorPage;
    private readonly Gtk.Box _editorBar = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
    private SitePageViewModel? _editor;

    private readonly Dictionary<string, Gdk.Texture?> _images = new(StringComparer.Ordinal);
    private int _imagesLoading;
    private Part _pending;
    private bool _syncing;

    public StudioSitePage(Localizer l, SiteViewModel vm, Gtk.Window window, Action openChannelDesign)
    {
        _l = l;
        _vm = vm;
        _window = window;
        _openChannelDesign = openChannelDesign;
        _vm.Confirm = ConfirmKeys.For(window, l);
        _vm.Language = () => l.Language;
        _vm.CopyText = text => Gdk.Display.GetDefault()?.GetClipboard().SetText(text);

        Root = Gtk.Box.New(Gtk.Orientation.Vertical, 0);
        _views.SetVexpand(true);
        _views.SetHexpand(true);
        Root.Append(_views);

        // ---- Settings view
        _page = Ui.Page(16);
        _scroll.SetChild(_page);
        _scroll.SetVexpand(true);

        _page.Append(Ui.Heading(l["studio.site.title"]));
        _page.Append(Ui.Label(l["studio.site.intro"], dim: true));
        _loading.SetSizeRequest(32, 32);
        _loading.SetHalign(Gtk.Align.Center);
        _page.Append(_loading);
        _error.Append(Ui.Label(l["studio.site.loadFailed"]));
        var retry = Ui.Button(l["studio.site.retry"], () => _ = _vm.LoadAsync());
        retry.SetHalign(Gtk.Align.Start);
        _error.Append(retry);
        _page.Append(_error);
        _page.Append(_content);

        _content.Append(_header);
        (var overview, _checklist) = Section("overview", "studio.site.overview.title", null, null, append: false);
        _content.Append(overview);
        _content.Append(_form);

        // Save and Preview: after the settings, before Pages, as on the web
        _save = Ui.Button(l["studio.site.save"], () => _ = _vm.SaveAsync(), "suggested-action");
        _preview = Ui.Button(l["studio.site.preview"], () => _ = _vm.PreviewAsync());
        Ui.Named(_preview, l["studio.site.previewHint"]);
        _message.SetHexpand(true);
        _message.SetWrap(true);
        _message.SetValign(Gtk.Align.Center);
        _reload = Ui.Button(l["studio.site.reload"], () => _ = _vm.LoadAsync(), "flat");
        _bar.Append(_save);
        _bar.Append(_preview);
        _bar.Append(_message);
        _bar.Append(_reload);
        var barCard = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
        barCard.Append(_bar);
        barCard.Append(Muted(l["studio.site.previewHint"]));
        _content.Append(barCard);
        _cards["save"] = barCard;

        // Pages
        (_pagesCard, var pages) = Section("pages", "studio.site.pages.title", null, null);
        pages.Append(_pagesHint);
        pages.Append(_pageList);
        BuildNewPage();
        pages.Append(_newPage);
        _create = (Gtk.Button)_newPage.GetLastChild()!;
        _pagesNotice.SetWrap(true);
        pages.Append(_pagesNotice);

        // Domains
        (_domainsCard, var domains) = Section("domains", "studio.site.domains.title", "studio.site.domains.intro", null);
        domains.Append(_domainsBody);
        _domainsBody.Append(_hosts);
        _addDomainButton = BuildAddDomain();
        _domainsBody.Append(_addDomain);
        _domainsBody.Append(_domainList);
        _domainsBody.Append(_recordsHint);
        domains.Append(_domainsNotice);

        _views.AddNamed(_scroll, "settings");

        // ---- Page editor view
        _editorPage = Ui.Page(16);
        _editorScroll.SetChild(_editorPage);
        _editorScroll.SetVexpand(true);
        _views.AddNamed(_editorScroll, "editor");

        _vm.PropertyChanged += OnChanged;
        Render(Part.All);
    }

    public Gtk.Box Root { get; }

    /// <summary>The page has its data, its pictures and nothing is running, for CI frames.</summary>
    public bool IsSettled =>
        !_vm.IsLoading && _vm.Busy == null && _pending == Part.None && _imagesLoading == 0
        && (!_vm.HasSite || _vm.PagesLoaded) && (!_vm.HasSite || !_vm.ShowsDomains || _vm.Domains != null)
        && _vm.Editor?.Busy == null;

    private (Gtk.Box Card, Gtk.Box Body) Section(string id, string titleKey, string? introKey, Gtk.Widget? action, bool append = true)
    {
        var card = Ui.Card(12);
        var head = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        var titles = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
        titles.SetHexpand(true);
        titles.Append(Ui.CardTitle(_l[titleKey]));
        if (introKey != null) titles.Append(Ui.Label(_l[introKey], dim: true));
        head.Append(titles);
        if (action != null)
        {
            action.SetValign(Gtk.Align.Start);
            head.Append(action);
        }
        card.Append(head);
        var body = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
        card.Append(body);
        if (append) _content.Append(card);
        _cards[id] = card;
        return (card, body);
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
            nameof(SitePageViewModel.DraftVersion) or nameof(SitePageViewModel.Page) => Part.EditorForm | Part.EditorBar,
            nameof(SitePageViewModel.Busy) => Part.EditorForm | Part.EditorBar,
            nameof(SitePageViewModel.Problem) or nameof(SitePageViewModel.IsDirty) or nameof(SitePageViewModel.Notice) => Part.EditorBar,
            _ => Part.None,
        };
        Queue(part);
    }

    private void Queue(Part part)
    {
        if (part == Part.None) return;
        // Coalesced and after the signal that changed it, so a control is never rebuilt inside its own handler
        var idle = _pending == Part.None;
        _pending |= part;
        if (!idle) return;
        GLib.Functions.IdleAdd(0, () =>
        {
            var parts = _pending;
            _pending = Part.None;
            Render(parts);
            return false;
        });
    }

    private void Render(Part parts)
    {
        if (parts.HasFlag(Part.State))
        {
            _loading.SetSpinning(_vm.IsLoading);
            _loading.SetVisible(_vm.IsLoading);
            _error.SetVisible(_vm.LoadFailed && !_vm.IsLoading);
            _content.SetVisible(!_vm.IsLoading && !_vm.LoadFailed && _vm.HasSite);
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

    private static void Notice(Gtk.Label label, SiteNotice? notice, Localizer l)
    {
        label.RemoveCssClass("error");
        label.RemoveCssClass("success");
        if (notice != null) label.AddCssClass(notice.IsError ? "error" : "success");
        label.SetWrap(true);
        Ui.Status(label, notice?.Text(l));
    }

    private static Gtk.Label Pill(string text, string tone)
    {
        var pill = Gtk.Label.New(text);
        pill.AddCssClass("pill-tag");
        pill.AddCssClass(tone);
        pill.SetMarginStart(0);
        pill.SetMarginEnd(0);
        pill.SetMarginTop(0);
        pill.SetMarginBottom(0);
        pill.SetValign(Gtk.Align.Center);
        return pill;
    }

    private static Gtk.Label Muted(string text)
    {
        var label = Ui.Label(text, dim: true);
        label.AddCssClass("caption");
        return label;
    }

    /// <summary>A host, an address or a path: always left to right.</summary>
    private static Gtk.Label Code(string text)
    {
        var label = Gtk.Label.New(text);
        label.AddCssClass("monospace");
        label.SetSelectable(true);
        label.SetWrap(true);
        label.SetWrapMode(Pango.WrapMode.Char);
        label.SetXalign(0);
        label.SetDirection(Gtk.TextDirection.Ltr);
        return label;
    }

    private Gtk.Entry Entry(string? value, int max, bool? rtl, Action<string> changed, string? placeholder = null)
    {
        var entry = Gtk.Entry.New();
        entry.SetText(value ?? "");
        if (max > 0) entry.SetMaxLength(max);
        if (placeholder != null) entry.SetPlaceholderText(placeholder);
        if (rtl is { } r) Ui.SetTextDirection(entry, r);
        entry.OnChanged += (_, _) =>
        {
            if (!_syncing) changed(entry.GetText());
        };
        return entry;
    }

    private Gtk.Widget TextArea(string? value, bool rtl, int height, string name, Action<string> changed)
    {
        var view = Gtk.TextView.New();
        var buffer = view.GetBuffer();
        view.SetWrapMode(Gtk.WrapMode.WordChar);
        view.SetSizeRequest(-1, height);
        view.SetTopMargin(6);
        view.SetBottomMargin(6);
        view.SetLeftMargin(8);
        view.SetRightMargin(8);
        Ui.SetTextDirection(view, rtl);
        Ui.Say(view, name);
        buffer.SetText(value ?? "", -1);
        buffer.OnChanged += (_, _) =>
        {
            buffer.GetBounds(out var s, out var e);
            changed(buffer.GetText(s, e, false));
        };
        var frame = Gtk.Frame.New(null);
        frame.SetChild(view);
        return frame;
    }

    private Gtk.Box Field(string label, Gtk.Widget control)
    {
        var box = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
        var title = Ui.Label(label);
        box.Append(title);
        box.Append(control);
        Ui.Say(control is Gtk.Frame f && f.GetChild() is { } inner ? inner : control, label);
        return box;
    }

    /// <summary>Two fields side by side (English and Arabic), as the web's two columns.</summary>
    private static Gtk.Box Pair(params Gtk.Widget[] fields)
    {
        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        row.SetHomogeneous(true);
        foreach (var f in fields) row.Append(f);
        return row;
    }

    private static Gtk.DropDown Choice(IReadOnlyList<string> labels, int selected, string name, Action<int> chosen)
    {
        var drop = Gtk.DropDown.NewFromStrings(labels.ToArray());
        drop.SetSelected((uint)Math.Max(0, selected));
        drop.SetHalign(Gtk.Align.Start);
        Ui.Say(drop, name);
        drop.OnNotify += (_, e) =>
        {
            if (e.Pspec.GetName() == "selected") chosen((int)drop.GetSelected());
        };
        return drop;
    }

    /// <summary>A button that runs <paramref name="busyKey"/>'s work: it says <paramref name="busyText"/> meanwhile and is off while anything runs.</summary>
    private Gtk.Button BusyButton(string text, string busyKey, string busyText, Action click, string? css = null)
    {
        var button = Ui.Button(text, click, css);
        void Sync()
        {
            button.SetLabel(_vm.IsBusyWith(busyKey) ? busyText : text);
            button.SetSensitive(_vm.Busy == null);
        }
        Sync();
        _busyWatchers.Add(Sync);
        return button;
    }

    /// <summary>The site's picture at <paramref name="url"/>, shown as it is (no crop).</summary>
    private Gtk.Widget Image(string? url, int width, int height)
    {
        var picture = Gtk.Picture.New();
        picture.SetContentFit(Gtk.ContentFit.Contain);
        picture.SetCanShrink(true);
        picture.SetSizeRequest(width, height);
        picture.SetHalign(Gtk.Align.Start);
        if (string.IsNullOrEmpty(url)) return picture;
        if (_images.TryGetValue(url!, out var known))
        {
            if (known != null) picture.SetPaintable(known);
            return picture;
        }
        _ = LoadImageAsync(url!, picture);
        return picture;
    }

    private async Task LoadImageAsync(string url, Gtk.Picture picture)
    {
        _imagesLoading++;
        try
        {
            var bytes = await _vm.LoadImage(url, CancellationToken.None);
            Gdk.Texture? texture = null;
            if (bytes is { Length: > 0 })
            {
                try
                {
                    texture = Gdk.Texture.NewFromBytes(GLib.Bytes.New(bytes));
                }
                catch (GLib.GException)
                {
                    // Not a picture this computer can read: the space stays empty
                }
            }
            _images[url] = texture;
            if (texture != null) picture.SetPaintable(texture);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or TaskCanceledException)
        {
            _images[url] = null;
        }
        finally
        {
            _imagesLoading--;
        }
    }

    private async Task<string?> PickImageAsync()
    {
        try
        {
            var dialog = Gtk.FileDialog.New();
            dialog.SetTitle(_l["studio.site.pickImage"]);
            var filter = Gtk.FileFilter.New();
            filter.SetName(_l["studio.site.pickImage"]);
            foreach (var ext in SiteRules.ImageExtensions) filter.AddPattern("*" + ext);
            var filters = Gio.ListStore.New(Gtk.FileFilter.GetGType());
            filters.Append(filter);
            dialog.SetFilters(filters);
            var file = await dialog.OpenAsync(_window);
            return file?.GetPath();
        }
        catch (GLib.GException)
        {
            return null; // dismissed
        }
    }

    // ---------------------------------------------------------------- Header and checklist

    private void RenderHeader()
    {
        Ui.Clear(_header);
        Ui.Clear(_checklist);
        if (_vm.Site is not { } site) return;
        var line = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        var address = Ui.Label(_l["studio.site.address"]);
        address.AddCssClass("heading");
        address.SetHexpand(false);
        line.Append(address);
        var host = Code(site.PrimaryHost);
        host.SetHexpand(false);
        line.Append(host);
        line.Append(Pill(_l[_vm.StatusKey], _vm.IsLive ? "good" : site.Settings.Status == "suspended" ? "bad" : "busy"));
        if (_vm.LiveUrl != null)
        {
            var open = Ui.Button(_l["studio.site.open"], _vm.OpenSite, "flat");
            line.Append(open);
        }
        _header.Append(line);

        foreach (var item in _vm.Checklist)
        {
            var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
            var mark = Gtk.Label.New(item.Done ? "✓" : "○");
            mark.AddCssClass(item.Done ? "success" : "dim-label");
            row.Append(mark);
            var text = Ui.Label(_l[item.Key]);
            row.Append(text);
            Ui.Say(row, _l.Format("studio.site.overview.state", _l[item.Key], _l[item.Done ? "studio.site.overview.done" : "studio.site.overview.todo"]));
            _checklist.Append(row);
        }
    }

    // ---------------------------------------------------------------- Settings form

    private void RenderForm()
    {
        Ui.Clear(_form);
        _busyWatchers.Clear();
        if (_vm.Site is not { } site) return;
        _syncing = true;
        try
        {
            _form.Append(ThemeCard(site));
            _form.Append(BrandCard());
            _form.Append(LanguagesCard());
            _form.Append(MenuCard());
            _form.Append(AboutCard());
            _form.Append(HomeCard());
            _form.Append(SeoCard());
            _form.Append(RedirectsCard());
        }
        finally
        {
            _syncing = false;
        }
    }

    private Gtk.Box FormCard(string id, string titleKey, string? hint, out Gtk.Box body)
    {
        var card = Ui.Card(10);
        card.Append(Ui.CardTitle(_l[titleKey]));
        if (hint != null) card.Append(Ui.Label(hint, dim: true));
        body = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
        card.Append(body);
        _cards[id] = card;
        return card;
    }

    private Gtk.Widget ThemeCard(StudioSite site)
    {
        var card = FormCard("theme", "studio.site.theme", null, out var body);
        if (site.UsesChannelDesign)
        {
            var note = Ui.Card(6);
            note.Append(Ui.Label(_l["studio.site.usesChannelDesign"]));
            var edit = Ui.Button(_l["studio.site.editChannelDesign"], _openChannelDesign, "flat");
            edit.SetHalign(Gtk.Align.Start);
            note.Append(edit);
            body.Append(note);
        }
        body.Append(Ui.Label(_l["studio.site.themeHint"], dim: true));
        var grid = Gtk.FlowBox.New();
        grid.SetSelectionMode(Gtk.SelectionMode.None);
        grid.SetHomogeneous(true);
        grid.SetMinChildrenPerLine(1);
        grid.SetMaxChildrenPerLine(2);
        grid.SetColumnSpacing(12);
        grid.SetRowSpacing(12);
        Ui.Say(grid, _l["studio.site.theme"]);
        Gtk.CheckButton? first = null;
        foreach (var theme in site.Themes)
        {
            var tile = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
            tile.AddCssClass("card");
            tile.AddCssClass("aun-pad");
            var radio = Gtk.CheckButton.NewWithLabel(theme.Name(_vm.Lang));
            radio.SetHexpand(true);
            if (first == null) first = radio;
            else radio.SetGroup(first);
            radio.SetActive(_vm.Draft.ThemeRef == theme.Ref);
            var reference = theme.Ref;
            radio.OnToggled += (_, _) =>
            {
                if (!_syncing && radio.GetActive()) _vm.SetTheme(reference);
            };
            tile.Append(radio);
            var version = Muted(theme.Version);
            version.SetDirection(Gtk.TextDirection.Ltr);
            version.SetHexpand(false);
            tile.Append(version);
            grid.Append(tile);
        }
        body.Append(grid);
        return card;
    }

    private Gtk.Widget BrandCard()
    {
        var card = FormCard("brand", "studio.site.brand", _l["studio.site.nameHint"], out var body);
        var channel = _vm.ActiveChannel?.Name;
        body.Append(Pair(
            Field(_l["studio.site.nameEn"], Entry(_vm.Draft.NameEn, SiteRules.NameMax, false, v => _vm.SetName("en", v), channel)),
            Field(_l["studio.site.nameAr"], Entry(_vm.Draft.NameAr, SiteRules.NameMax, true, v => _vm.SetName("ar", v), channel))));
        body.Append(ImageRow("logo", "studio.site.logo", "studio.site.logoHint", _vm.Draft.LogoUrl));
        body.Append(ImageRow("favicon", "studio.site.favicon", "studio.site.faviconHint", _vm.Draft.FaviconUrl));
        return card;
    }

    private Gtk.Widget ImageRow(string kind, string titleKey, string hintKey, string? url)
    {
        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        var titles = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
        titles.SetSizeRequest(200, -1);
        var title = Ui.Label(_l[titleKey]);
        title.AddCssClass("heading");
        titles.Append(title);
        titles.Append(Muted(_l[hintKey]));
        row.Append(titles);
        if (!string.IsNullOrEmpty(url)) row.Append(Image(url, 48, 48));
        var upload = BusyButton(_l["studio.site.upload"], kind, _l["studio.site.uploading"], () => _ = UploadAsync(kind));
        upload.SetValign(Gtk.Align.Center);
        Ui.Say(upload, _l.Join(_l["studio.site.upload"], _l[titleKey]));
        row.Append(upload);
        if (!string.IsNullOrEmpty(url))
        {
            var remove = Ui.Button(_l["studio.site.remove"], () => _vm.RemoveImage(kind), "flat");
            remove.SetValign(Gtk.Align.Center);
            Ui.Say(remove, _l.Join(_l["studio.site.remove"], _l[titleKey]));
            row.Append(remove);
        }
        return row;
    }

    private async Task UploadAsync(string kind)
    {
        if (await PickImageAsync() is { } path) await _vm.UploadImageAsync(kind, path);
    }

    private Gtk.Widget LanguagesCard()
    {
        var card = FormCard("languages", "studio.site.languages", null, out var body);
        var keys = new[] { "studio.site.languagesBoth", "studio.site.languagesBothArFirst", "studio.site.languagesEn", "studio.site.languagesAr" };
        var index = SiteRules.LocaleChoices.ToList().IndexOf(_vm.LocalesChoice);
        body.Append(Choice(keys.Select(k => _l[k]).ToList(), index, _l["studio.site.languages"], i =>
        {
            if (!_syncing) _vm.SetLocales(SiteRules.LocaleChoices[i]);
        }));
        return card;
    }

    private Gtk.Widget MenuCard()
    {
        var card = FormCard("menu", "studio.site.navigation", _l.Plural("studio.site.navigationHint", _vm.Limits.NavigationMax), out var body);
        var items = _vm.Draft.Navigation;
        for (var i = 0; i < items.Count; i++) body.Append(MenuItem(items[i], i, items.Count));
        var add = Ui.Button(_l["studio.site.navAdd"], _vm.AddNav);
        add.SetHalign(Gtk.Align.Start);
        add.SetSensitive(_vm.CanAddNav);
        body.Append(add);
        return card;
    }

    private Gtk.Widget MenuItem(SiteNavItem item, int index, int count)
    {
        var box = Ui.Card(8);
        var head = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        var kinds = _vm.NavKindsFor(item);
        var kind = Choice(kinds.Select(k => _l["studio.site.navKinds." + k]).ToList(), kinds.ToList().IndexOf(item.Kind), _l["studio.site.navigation"], i =>
        {
            if (!_syncing) _vm.SetNavKind(index, kinds[i]);
        });
        kind.SetHexpand(true);
        head.Append(kind);
        var label = _l["studio.site.navKinds." + item.Kind];
        var up = Ui.Button(_l["studio.site.navUp"], () => _vm.MoveNav(index, -1), "flat");
        up.SetSensitive(index > 0);
        Ui.Say(up, _l.Format("studio.site.pages.blockAction", _l["studio.site.navUp"], label));
        head.Append(up);
        var down = Ui.Button(_l["studio.site.navDown"], () => _vm.MoveNav(index, 1), "flat");
        down.SetSensitive(index < count - 1);
        Ui.Say(down, _l.Format("studio.site.pages.blockAction", _l["studio.site.navDown"], label));
        head.Append(down);
        var remove = Ui.Button(_l["studio.site.navRemove"], () => _vm.RemoveNav(index), "flat");
        Ui.Say(remove, _l.Format("studio.site.pages.blockAction", _l["studio.site.navRemove"], label));
        head.Append(remove);
        box.Append(head);

        var en = Entry(item.LabelEn, SiteRules.NavLabelMax, false, v => _vm.SetNavLabel(index, "en", v), _l["studio.site.navLabelEn"]);
        Ui.Say(en, _l["studio.site.navLabelEn"]);
        var ar = Entry(item.LabelAr, SiteRules.NavLabelMax, true, v => _vm.SetNavLabel(index, "ar", v), _l["studio.site.navLabelAr"]);
        Ui.Say(ar, _l["studio.site.navLabelAr"]);
        box.Append(Pair(en, ar));
        if (item.Kind == "url")
        {
            var url = Entry(item.Url, 2000, false, v => _vm.SetNavUrl(index, v), _l["studio.site.navUrl"]);
            Ui.Say(url, _l["studio.site.navUrl"]);
            box.Append(url);
        }
        else if (item.Kind == "page")
        {
            var pages = _vm.SitePages;
            if (pages.Count == 0)
            {
                box.Append(Muted(_l["studio.site.navNoPages"]));
            }
            else
            {
                var at = pages.Select(p => p.Id).ToList().IndexOf(item.PageId ?? "");
                box.Append(Choice(pages.Select(p => p.Title(_vm.Lang)).ToList(), at, _l["studio.site.navPage"], i =>
                {
                    if (!_syncing) _vm.SetNavPage(index, pages[i].Id);
                }));
            }
        }
        return box;
    }

    private Gtk.Widget AboutCard()
    {
        var card = FormCard("about", "studio.site.about", _l["studio.site.aboutHint"], out var body);
        body.Append(Field(_l["studio.site.aboutEn"], TextArea(_vm.Draft.AboutEn, false, 96, _l["studio.site.aboutEn"], v => _vm.SetAbout("en", v))));
        body.Append(Field(_l["studio.site.aboutAr"], TextArea(_vm.Draft.AboutAr, true, 96, _l["studio.site.aboutAr"], v => _vm.SetAbout("ar", v))));
        return card;
    }

    private Gtk.Widget HomeCard()
    {
        var card = FormCard("home", "studio.site.home.title", _l["studio.site.home.hint"], out var body);
        var pages = _vm.SitePages;
        var labels = new List<string> { _l["studio.site.home.none"] };
        labels.AddRange(pages.Select(p => p.Title(_vm.Lang)));
        var at = _vm.Draft.HomePageId == null ? 0 : pages.Select(p => p.Id).ToList().IndexOf(_vm.Draft.HomePageId) + 1;
        body.Append(Field(_l["studio.site.home.page"], Choice(labels, at, _l["studio.site.home.page"], i =>
        {
            if (!_syncing) _vm.SetHomePage(i == 0 ? null : pages[i - 1].Id);
        })));
        return card;
    }

    private Gtk.Widget SeoCard()
    {
        var card = FormCard("seo", "studio.site.seo.title", _l["studio.site.seo.hint"], out var body);
        var title = Field(_l["studio.site.seo.titleTemplate"], Entry(_vm.Draft.Seo.TitleTemplate, SiteRules.SeoTitleMax, null, _vm.SetSeoTitle, _l["studio.site.seo.titlePlaceholder"]));
        title.Append(Muted(_l["studio.site.seo.titleTemplateHint"]));
        body.Append(title);
        body.Append(Field(_l["studio.site.seo.descriptionEn"], TextArea(_vm.Draft.Seo.DescriptionEn, false, 56, _l["studio.site.seo.descriptionEn"], v => _vm.SetSeoDescription("en", v))));
        body.Append(Field(_l["studio.site.seo.descriptionAr"], TextArea(_vm.Draft.Seo.DescriptionAr, true, 56, _l["studio.site.seo.descriptionAr"], v => _vm.SetSeoDescription("ar", v))));
        body.Append(Pair(
            Field(_l["studio.site.seo.google"], Entry(_vm.Draft.Seo.GoogleVerification, SiteRules.VerificationMax, false, v => _vm.SetVerification("google", v))),
            Field(_l["studio.site.seo.bing"], Entry(_vm.Draft.Seo.BingVerification, SiteRules.VerificationMax, false, v => _vm.SetVerification("bing", v)))));
        body.Append(Muted(_l["studio.site.seo.verificationHint"]));
        return card;
    }

    private Gtk.Widget RedirectsCard()
    {
        var card = FormCard("redirects", "studio.site.redirects.title", _l.Plural("studio.site.redirects.hint", SiteRules.RedirectsMax), out var body);
        var list = _vm.Draft.Redirects;
        for (var i = 0; i < list.Count; i++)
        {
            var index = i;
            var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
            var from = Entry(list[i].From, 500, false, v => _vm.SetRedirect(index, v, null), _l["studio.site.redirects.fromPlaceholder"]);
            Ui.Say(from, _l["studio.site.redirects.from"]);
            from.SetHexpand(true);
            var to = Entry(list[i].To, 2000, false, v => _vm.SetRedirect(index, null, v), _l["studio.site.redirects.toPlaceholder"]);
            Ui.Say(to, _l["studio.site.redirects.to"]);
            to.SetHexpand(true);
            row.Append(Field(_l["studio.site.redirects.from"], from));
            row.Append(Field(_l["studio.site.redirects.to"], to));
            ((Gtk.Box)row.GetFirstChild()!).SetHexpand(true);
            ((Gtk.Box)row.GetLastChild()!).SetHexpand(true);
            var remove = Ui.Button(_l["studio.site.redirects.remove"], () => _vm.RemoveRedirect(index), "flat");
            remove.SetValign(Gtk.Align.End);
            row.Append(remove);
            body.Append(row);
        }
        var add = Ui.Button(_l["studio.site.redirects.add"], _vm.AddRedirect);
        add.SetHalign(Gtk.Align.Start);
        add.SetSensitive(_vm.CanAddRedirect);
        body.Append(add);
        return card;
    }

    private void RenderBar()
    {
        _save.SetLabel(_vm.IsBusyWith("save") ? _l["studio.site.saving"] : _l["studio.site.save"]);
        _save.SetSensitive(_vm.CanSave);
        _preview.SetSensitive(_vm.CanPreview);
        _message.RemoveCssClass("error");
        _message.RemoveCssClass("success");
        if (_vm.Problem is { } problem)
        {
            _message.AddCssClass("error");
            Ui.Status(_message, _l[_vm.ProblemKey(problem)]);
        }
        else
        {
            Notice(_message, _vm.Notice, _l);
        }
        _reload.SetVisible(_vm.Problem == null && _vm.Notice?.Conflict == true);
        foreach (var sync in _busyWatchers) sync();
    }

    // ---------------------------------------------------------------- Pages

    private void BuildNewPage()
    {
        var title = Ui.CardTitle(_l["studio.site.pages.add"]);
        _newPage.Append(title);
        _newTitle.SetMaxLength(SiteRules.PageTitleMax);
        Ui.SetTextDirection(_newTitle, _l.IsRtl);
        _newTitle.OnChanged += (_, _) =>
        {
            if (!_syncing) _vm.NewPageTitle = _newTitle.GetText();
        };
        _newPage.Append(Field(_l["studio.site.pages.titleLabel"], _newTitle));
        _newSlug.SetMaxLength(SiteRules.PageSlugMax);
        Ui.SetTextDirection(_newSlug, false);
        _newSlug.OnChanged += (_, _) =>
        {
            if (!_syncing) _vm.TypeNewPageSlug(_newSlug.GetText());
        };
        _newSlug.OnActivate += (_, _) => _ = _vm.CreatePageAsync();
        var slug = Field(_l["studio.site.pages.slug"], _newSlug);
        slug.Append(_newSlugHint);
        _newPage.Append(slug);
        var create = Ui.Button(_l["studio.site.pages.create"], () => _ = _vm.CreatePageAsync(), "suggested-action");
        create.SetHalign(Gtk.Align.Start);
        _newPage.Append(create);
    }

    private void RenderPages()
    {
        _pagesHint.SetText(_l.Plural("studio.site.pages.hint", _vm.PagesLimit > 0 ? _vm.PagesLimit : _vm.Limits.PagesMax));
        Ui.Clear(_pageList);
        if (!_vm.PagesLoaded)
        {
            _pageList.Append(Muted(_l["studio.site.pages.loading"]));
        }
        else if (_vm.Pages.Count == 0)
        {
            _pageList.Append(Ui.Label(_l["studio.site.pages.none"], dim: true));
        }
        foreach (var page in _vm.PagesLoaded ? _vm.Pages : Array.Empty<SitePageSummary>())
        {
            var row = Ui.Card(4);
            var head = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
            var titles = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
            titles.SetHexpand(true);
            var name = Ui.Label(page.Title(_vm.Lang));
            name.AddCssClass("heading");
            titles.Append(name);
            titles.Append(Code("/" + page.Slug + "/"));
            head.Append(titles);
            head.Append(Pill(_l[page.IsPublished ? "studio.site.pages.published" : "studio.site.pages.draft"], page.IsPublished ? "good" : "quiet"));
            var edit = Ui.Button(_l["studio.site.pages.edit"], () => _ = _vm.OpenPageAsync(page.Id));
            edit.SetValign(Gtk.Align.Center);
            edit.SetSensitive(_vm.Busy == null);
            Ui.Say(edit, _l.Format("studio.site.pages.editPage", page.Title(_vm.Lang)));
            head.Append(edit);
            row.Append(head);
            _pageList.Append(row);
        }

        _newPage.SetVisible(_vm.ShowsNewPage);
        _syncing = true;
        try
        {
            if (_newTitle.GetText() != _vm.NewPageTitle) _newTitle.SetText(_vm.NewPageTitle);
            if (_newSlug.GetText() != _vm.NewPageSlug) _newSlug.SetText(_vm.NewPageSlug);
        }
        finally
        {
            _syncing = false;
        }
        _newSlugHint.SetText(_l.Format("studio.site.pages.slugHint", _vm.NewPageSlug.Length > 0 ? _vm.NewPageSlug : "…"));
        _newSlugHint.SetDirection(Gtk.TextDirection.Ltr);
        _create.SetLabel(_vm.IsBusyWith("create") ? _l["studio.site.pages.creating"] : _l["studio.site.pages.create"]);
        _create.SetSensitive(_vm.CanCreatePage);
        Notice(_pagesNotice, _vm.PagesNotice, _l);
    }

    // ---------------------------------------------------------------- Domains

    private Gtk.Button BuildAddDomain()
    {
        _addDomain.Append(Ui.Label(_l["studio.site.domains.addLabel"]));
        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        _domainHost.SetPlaceholderText(_l["studio.site.domains.addHint"]);
        _domainHost.SetHexpand(true);
        Ui.SetTextDirection(_domainHost, false);
        Ui.Say(_domainHost, _l["studio.site.domains.addLabel"]);
        _domainHost.OnChanged += (_, _) =>
        {
            if (!_syncing) _vm.DomainHost = _domainHost.GetText();
        };
        _domainHost.OnActivate += (_, _) => _ = _vm.AddDomainAsync();
        row.Append(_domainHost);
        var add = Ui.Button(_l["studio.site.domains.add"], () => _ = _vm.AddDomainAsync(), "suggested-action");
        row.Append(add);
        _addDomain.Append(row);
        _addDomain.Append(_domainLimit);
        return add;
    }

    private void RenderDomains()
    {
        _domainsCard.SetVisible(_vm.ShowsDomains);
        Notice(_domainsNotice, _vm.DomainsNotice, _l);
        Ui.Clear(_hosts);
        Ui.Clear(_domainList);
        if (_vm.Domains is not { } view)
        {
            _addDomain.SetVisible(false);
            _recordsHint.SetVisible(false);
            if (_vm.ShowsDomains && _vm.DomainsNotice == null) _domainList.Append(Muted(_l["studio.site.domains.loading"]));
            return;
        }
        var busy = _vm.Busy != null;

        if (view.Hosts.Count > 0)
        {
            var heading = Ui.Label(_l["studio.site.domains.primary"]);
            heading.AddCssClass("heading");
            _hosts.Append(heading);
            _hosts.Append(Ui.Label(_l["studio.site.domains.primaryHint"], dim: true));
            foreach (var h in view.Hosts)
            {
                var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
                var host = Code(h.Host);
                host.SetHexpand(false);
                row.Append(host);
                if (h.Primary)
                {
                    row.Append(Pill(_l["studio.site.domains.primary"], "good"));
                }
                else
                {
                    var make = Ui.Button(_l["studio.site.domains.makePrimary"], () => _ = _vm.MakePrimaryAsync(h.Host));
                    make.SetSensitive(!busy);
                    Ui.Say(make, _l.Format("studio.site.domains.makePrimaryNamed", h.Host));
                    row.Append(make);
                }
                _hosts.Append(row);
            }
        }

        // No own domains allowed any more: existing ones stay manageable, nothing to add, no words
        _addDomain.SetVisible(view.Limit > 0);
        _syncing = true;
        try
        {
            if (_domainHost.GetText() != _vm.DomainHost) _domainHost.SetText(_vm.DomainHost);
        }
        finally
        {
            _syncing = false;
        }
        _addDomainButton.SetLabel(_vm.IsBusyWith("add") ? _l["studio.site.domains.adding"] : _l["studio.site.domains.add"]);
        _addDomainButton.SetSensitive(_vm.CanAddDomain);
        _domainLimit.SetText(_l.Plural("studio.site.domains.limit", view.Limit));

        if (view.Domains.Count == 0 && view.Limit > 0) _domainList.Append(Ui.Label(_l["studio.site.domains.none"], dim: true));
        foreach (var d in view.Domains) _domainList.Append(DomainCard(d, busy));
        _recordsHint.SetText(_l["studio.site.domains.recordsHint"]);
        _recordsHint.SetVisible(view.HasPending);
    }

    private Gtk.Widget DomainCard(SiteDomain d, bool busy)
    {
        var card = Ui.Card(10);
        var head = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        var host = Code(d.Host);
        host.AddCssClass("heading");
        host.SetHexpand(false);
        head.Append(host);
        head.Append(Pill(_l["studio.site.domains.status." + d.Status], d.IsLive ? "good" : d.Status == "failed" ? "bad" : "busy"));
        if (d.CheckedAt is { } at) head.Append(Muted(_l.Format("studio.site.domains.checkedAt", _l.DateTime(at))));
        card.Append(head);
        if (!d.IsLive && !string.IsNullOrEmpty(d.Error)) card.Append(Code(d.Error!));
        if (!d.IsLive)
        {
            var title = Ui.Label(_l["studio.site.domains.recordsTitle"]);
            title.AddCssClass("heading");
            card.Append(title);
            var grid = Gtk.Grid.New();
            grid.SetColumnSpacing(12);
            grid.SetRowSpacing(6);
            var col = 0;
            foreach (var key in new[] { "type", "name", "value" })
            {
                var h = Muted(_l["studio.site.domains." + key]);
                grid.Attach(h, col++, 0, 1, 1);
            }
            for (var i = 0; i < d.Records.Count; i++)
            {
                var r = d.Records[i];
                var id = r.Name + "-" + i;
                grid.Attach(Code(r.Type), 0, i + 1, 1, 1);
                grid.Attach(CopyCell(r.Name, id + "-n", _l["studio.site.domains.name"] + " " + r.Name, null), 1, i + 1, 1, 1);
                grid.Attach(CopyCell(r.Value, id + "-v", _l["studio.site.domains.value"] + " " + r.Value, _l["studio.site.domains.purpose." + r.Purpose]), 2, i + 1, 1, 1);
            }
            card.Append(grid);
            if (SiteRules.IsApex(d.Host)) card.Append(Ui.Label(_l["studio.site.domains.apexHint"], dim: true));
        }
        var actions = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        if (!d.IsLive)
        {
            var check = Ui.Button(_vm.IsBusyWith("check:" + d.Host) ? _l["studio.site.domains.checking"] : _l["studio.site.domains.checkNow"], () => _ = _vm.RefreshDomainAsync(d.Host));
            check.SetSensitive(!busy);
            actions.Append(check);
        }
        var remove = Ui.Button(_l["studio.site.domains.remove"], () => _ = _vm.RemoveDomainAsync(d.Host), "flat");
        remove.SetSensitive(!busy);
        Ui.Say(remove, _l.Format("studio.site.domains.removeNamed", d.Host));
        actions.Append(remove);
        card.Append(actions);
        return card;
    }

    private Gtk.Widget CopyCell(string text, string id, string what, string? purpose)
    {
        var box = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
        var line = Gtk.Box.New(Gtk.Orientation.Horizontal, 4);
        var code = Code(text);
        code.SetHexpand(true);
        line.Append(code);
        var copy = Ui.Button(_vm.CopiedId == id ? _l["studio.site.domains.copied"] : _l["studio.site.domains.copy"], () => _vm.Copy(text, id), "flat");
        copy.SetValign(Gtk.Align.Start);
        Ui.Say(copy, _l.Format("studio.site.domains.copyLabel", what));
        line.Append(copy);
        box.Append(line);
        if (purpose != null) box.Append(Muted(purpose));
        return box;
    }

    // ---------------------------------------------------------------- Page editor

    private void RenderEditor()
    {
        if (_editor != null) _editor.PropertyChanged -= OnEditorChanged;
        _editor = _vm.Editor;
        if (_editor == null)
        {
            _views.SetVisibleChildName("settings");
            Ui.Clear(_editorPage);
            return;
        }
        _editor.PropertyChanged += OnEditorChanged;
        _views.SetVisibleChildName("editor");
        _editorScroll.GetVadjustment()?.SetValue(0);
        RenderEditorForm();
        RenderEditorBar();
    }

    private void RenderEditorForm()
    {
        Ui.Clear(_editorPage);
        if (_editor is not { } ed) return;
        _syncing = true;
        try
        {
            var back = Ui.Button(_l["studio.site.pages.back"], _vm.CloseEditor, "flat");
            back.SetHalign(Gtk.Align.Start);
            back.SetSensitive(ed.Busy == null);
            _editorPage.Append(back);
            _editorPage.Append(Ui.Heading(ed.Heading));
            var meta = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
            var slug = Code("/" + ed.Page.Summary.Slug + "/");
            slug.SetHexpand(false);
            meta.Append(slug);
            meta.Append(Pill(_l[ed.IsPublished ? "studio.site.pages.published" : "studio.site.pages.draft"], ed.IsPublished ? "good" : "quiet"));
            _editorPage.Append(meta);

            // Title, address, description
            var fields = Ui.Card(10);
            Ui.Say(fields, _l["studio.site.pages.titleLabel"]);
            var titles = ed.Locales.Select(lang => (Gtk.Widget)Field(
                _l[lang == "en" ? "studio.site.pages.titleEn" : "studio.site.pages.titleAr"],
                Entry(lang == "ar" ? ed.Draft.TitleAr : ed.Draft.TitleEn, SiteRules.PageTitleMax, lang == "ar", v => ed.SetTitle(lang, v)))).ToArray();
            fields.Append(Pair(titles));
            fields.Append(Field(_l["studio.site.pages.slug"], Entry(ed.Draft.Slug, SiteRules.PageSlugMax, false, ed.SetSlug)));
            foreach (var lang in ed.Locales)
            {
                var key = lang == "en" ? "studio.site.pages.descriptionEn" : "studio.site.pages.descriptionAr";
                fields.Append(Field(_l[key], TextArea(lang == "ar" ? ed.Draft.DescriptionAr : ed.Draft.DescriptionEn, lang == "ar", 56, _l[key], v => ed.SetDescription(lang, v))));
            }
            _editorPage.Append(fields);

            // Blocks
            var blocks = Ui.Card(10);
            _cards["blocks"] = blocks;
            blocks.Append(Ui.CardTitle(_l["studio.site.pages.blocksFor"]));
            if (ed.Locales.Count > 1)
            {
                var tabs = Gtk.Box.New(Gtk.Orientation.Horizontal, 6);
                Ui.Say(tabs, _l["studio.site.pages.blocksFor"]);
                Gtk.ToggleButton? first = null;
                foreach (var lang in ed.Locales)
                {
                    var tab = Gtk.ToggleButton.NewWithLabel(_l[lang == "en" ? "studio.site.pages.blocksEn" : "studio.site.pages.blocksAr"]);
                    if (first == null) first = tab;
                    else tab.SetGroup(first);
                    tab.SetActive(ed.Tab == lang);
                    tab.OnToggled += (_, _) =>
                    {
                        if (!_syncing && tab.GetActive()) ed.Tab = lang;
                    };
                    tabs.Append(tab);
                }
                blocks.Append(tabs);
            }
            var list = ed.Blocks;
            for (var i = 0; i < list.Count; i++) blocks.Append(BlockCard(ed, list[i], i, list.Count));
            var add = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
            var types = SiteRules.BlockTypes;
            add.Append(Choice(types.Select(t => _l["studio.site.pages.blockTypes." + t]).ToList(), types.ToList().IndexOf(ed.AddType), _l["studio.site.pages.addBlock"], i =>
            {
                if (!_syncing) ed.AddType = types[i];
            }));
            var addButton = Ui.Button(_l["studio.site.pages.addBlock"], ed.AddBlock);
            addButton.SetSensitive(ed.CanAddBlock);
            add.Append(addButton);
            blocks.Append(add);
            _editorPage.Append(blocks);

            // Saved versions
            var revisions = Ui.Card(8);
            _cards["revisions"] = revisions;
            revisions.Append(Ui.CardTitle(_l["studio.site.pages.revisions"]));
            if (ed.Page.Revisions.Count == 0) revisions.Append(Ui.Label(_l["studio.site.pages.noRevisions"], dim: true));
            for (var i = 0; i < ed.Page.Revisions.Count; i++)
            {
                var index = i;
                var r = ed.Page.Revisions[i];
                var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
                var when = r.SavedAt is { } at ? _l.DateTime(at) : "";
                row.Append(Ui.Label(when));
                var restore = Ui.Button(_l["studio.site.pages.restore"], () => _ = ed.RestoreAsync(index), "flat");
                restore.SetSensitive(ed.Busy == null);
                Ui.Say(restore, _l.Format("studio.site.pages.blockAction", _l["studio.site.pages.restore"], when));
                row.Append(restore);
                revisions.Append(row);
            }
            _editorPage.Append(revisions);
            _editorPage.Append(_editorBar);
        }
        finally
        {
            _syncing = false;
        }
    }

    private Gtk.Widget BlockCard(SitePageViewModel ed, SiteBlock b, int i, int count)
    {
        var card = Ui.Card(8);
        var typeName = _l["studio.site.pages.blockTypes." + b.Type];
        var named = _l.Format("studio.site.pages.blockLabel", typeName, _l.Number(i + 1));
        var head = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        var title = Ui.Label(typeName);
        title.AddCssClass("heading");
        title.SetHexpand(true);
        head.Append(title);
        var up = Ui.Button(_l["studio.site.pages.moveUp"], () => ed.MoveBlock(i, -1), "flat");
        up.SetSensitive(i > 0);
        Ui.Say(up, _l.Format("studio.site.pages.blockAction", _l["studio.site.pages.moveUp"], named));
        head.Append(up);
        var down = Ui.Button(_l["studio.site.pages.moveDown"], () => ed.MoveBlock(i, 1), "flat");
        down.SetSensitive(i < count - 1);
        Ui.Say(down, _l.Format("studio.site.pages.blockAction", _l["studio.site.pages.moveDown"], named));
        head.Append(down);
        var remove = Ui.Button(_l["studio.site.pages.removeBlock"], () => ed.RemoveBlock(i), "flat");
        Ui.Say(remove, _l.Format("studio.site.pages.blockAction", _l["studio.site.pages.removeBlock"], named));
        head.Append(remove);
        card.Append(head);
        var rtl = ed.Tab == "ar";
        switch (b.Type)
        {
            case "markdown":
                card.Append(Field(_l["studio.site.pages.text"], TextArea(b.Text, rtl, 120, _l["studio.site.pages.text"], v => ed.EditBlock(i, x => x.Text = v))));
                break;
            case "image":
            {
                var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
                if (!string.IsNullOrEmpty(b.Url)) row.Append(Image(b.Url, 160, 90));
                var upload = Ui.Button(ed.IsBusyWith("img:" + i) ? _l["studio.site.uploading"] : _l["studio.site.upload"], () => _ = UploadBlockImageAsync(ed, i));
                upload.SetValign(Gtk.Align.Center);
                upload.SetSensitive(ed.Busy == null);
                Ui.Say(upload, _l.Format("studio.site.pages.blockAction", _l["studio.site.upload"], named));
                row.Append(upload);
                card.Append(Field(_l["studio.site.pages.imageUrl"], row));
                card.Append(Field(_l["studio.site.pages.imageAlt"], Entry(b.Alt, 300, rtl, v => ed.EditBlock(i, x => x.Alt = v))));
                card.Append(Field(_l["studio.site.pages.caption"], Entry(b.Caption, 300, rtl, v => ed.EditBlock(i, x => x.Caption = v.Length == 0 ? null : v))));
                break;
            }
            case "video":
                card.Append(Field(_l["studio.site.pages.videoId"], Entry(b.VideoId, 200, false, v => ed.SetVideo(i, v))));
                break;
            case "cta":
                card.Append(Pair(
                    Field(_l["studio.site.pages.ctaLabel"], Entry(b.Label, 80, rtl, v => ed.EditBlock(i, x => x.Label = v))),
                    Field(_l["studio.site.pages.ctaHref"], Entry(b.Href, 2000, false, v => ed.EditBlock(i, x => x.Href = v.Trim())))));
                break;
            case "quote":
                card.Append(Field(_l["studio.site.pages.quote"], TextArea(b.Text, rtl, 72, _l["studio.site.pages.quote"], v => ed.EditBlock(i, x => x.Text = v))));
                card.Append(Field(_l["studio.site.pages.cite"], Entry(b.Cite, 200, rtl, v => ed.EditBlock(i, x => x.Cite = v.Length == 0 ? null : v))));
                break;
            case "posts":
            case "videos":
            {
                var spin = Gtk.SpinButton.NewWithRange(1, SiteRules.CountMax(b.Type), 1);
                spin.SetValue(b.Count);
                spin.SetHalign(Gtk.Align.Start);
                spin.OnValueChanged += (_, _) =>
                {
                    if (!_syncing) ed.SetCount(i, spin.GetValueAsInt());
                };
                var fields = new List<Gtk.Widget> { Field(_l["studio.site.pages.count"], spin) };
                if (b.Type == "videos") fields.Add(Field(_l["studio.site.pages.playlistId"], Entry(b.PlaylistId, 200, false, v => ed.EditBlock(i, x => x.PlaylistId = v.Trim().Length == 0 ? null : v.Trim()))));
                card.Append(Pair(fields.ToArray()));
                break;
            }
        }
        return card;
    }

    private async Task UploadBlockImageAsync(SitePageViewModel ed, int index)
    {
        if (await PickImageAsync() is { } path) await ed.UploadImageAsync(index, path);
    }

    private void RenderEditorBar()
    {
        Ui.Clear(_editorBar);
        if (_editor is not { } ed) return;
        var save = Ui.Button(ed.IsBusyWith("save") ? _l["studio.site.pages.saving"] : _l["studio.site.pages.save"], () => _ = ed.SaveAsync(), "suggested-action");
        save.SetSensitive(ed.CanSave);
        _editorBar.Append(save);
        var publish = Ui.Button(_l[ed.IsPublished ? "studio.site.pages.unpublish" : "studio.site.pages.publish"], () => _ = ed.TogglePublishAsync());
        publish.SetSensitive(ed.CanPublish);
        _editorBar.Append(publish);
        var preview = Ui.Button(_l["studio.site.pages.preview"], () => _ = ed.PreviewAsync());
        preview.SetSensitive(ed.Busy == null);
        _editorBar.Append(preview);
        var delete = Ui.Button(_l["studio.site.pages.delete"], () => _ = ed.DeleteAsync(), "flat");
        delete.SetSensitive(ed.Busy == null);
        _editorBar.Append(delete);
        var message = Ui.Label("");
        message.SetHexpand(true);
        message.SetValign(Gtk.Align.Center);
        if (ed.Problem is { } problem)
        {
            message.AddCssClass("error");
            message.SetWrap(true);
            Ui.Status(message, _l["studio.site.pages.errors." + problem]);
        }
        else
        {
            Notice(message, ed.Notice, _l);
        }
        _editorBar.Append(message);
    }

    // ---------------------------------------------------------------- CI

    /// <summary>The card a CI frame shows, at the top of the page.</summary>
    public void ScrollTo(string section)
    {
        var editor = _vm.Editor != null;
        var scroll = editor ? _editorScroll : _scroll;
        var within = editor ? _editorPage : _page;
        if (!_cards.TryGetValue(section, out var card) || scroll.GetVadjustment() is not { } v) return;
        GLib.Functions.TimeoutAdd(0, 300, () =>
        {
            if (card.ComputeBounds(within, out var at)) v.SetValue(Math.Min(Math.Max(0, at.GetY() - 12), v.GetUpper() - v.GetPageSize()));
            return false;
        });
    }
}
