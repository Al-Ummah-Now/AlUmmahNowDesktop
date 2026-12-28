using AlUmmahNow.Updates.Views;
using System.ComponentModel;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Customization;
#if DEMO_HOOKS
using AlUmmahNow.Studio.Demo;
#endif
using AlUmmahNow.Studio.Shell;

namespace AlUmmahNow.Studio.Linux;

/// <summary>
/// Customization → Layout (web LayoutTab): Sections (add, edit, delete and reorder the channel page's sections, then
/// publish the order) or Tabs (show, hide, order, and the tab the page opens on), and Preview channel page.
/// </summary>
public sealed class LayoutView
{
    private readonly Localizer _l;
    private readonly LayoutViewModel _vm;
    private readonly Gtk.Window _window;
    private readonly Action<string> _open;
    private readonly Gtk.ToggleButton _sectionsButton;
    private readonly Gtk.ToggleButton _tabsButton;
    private readonly Gtk.Stack _views = Gtk.Stack.New();
    private readonly SectionsList _sections;
    private readonly TabsList _tabs;
    private bool _syncing;

    public LayoutView(Localizer l, LayoutViewModel vm, Gtk.Window window, Action<string> open)
    {
        _l = l;
        _vm = vm;
        _window = window;
        _open = open;
        vm.Sections.Confirm = ConfirmKeys.For(window, l);

        var page = Ui.Page(16);
        page.Append(Ui.Label(l["studio.layout.intro"], dim: true));

        // Sections | Tabs, and Preview channel page
        var top = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        var views = Gtk.Box.New(Gtk.Orientation.Horizontal, 0);
        views.AddCssClass("linked");
        Ui.Say(views, l["studio.layout.viewsLabel"]);
        _sectionsButton = Gtk.ToggleButton.NewWithLabel(l["studio.layout.sections"]);
        _tabsButton = Gtk.ToggleButton.NewWithLabel(l["studio.layout.tabs"]);
        _tabsButton.SetGroup(_sectionsButton);
        _sectionsButton.OnToggled += (_, _) =>
        {
            if (!_syncing && _sectionsButton.GetActive()) vm.View = "sections";
        };
        _tabsButton.OnToggled += (_, _) =>
        {
            if (!_syncing && _tabsButton.GetActive()) vm.View = "tabs";
        };
        views.Append(_sectionsButton);
        views.Append(_tabsButton);
        top.Append(views);
        var spacer = Gtk.Box.New(Gtk.Orientation.Horizontal, 0);
        spacer.SetHexpand(true);
        top.Append(spacer);
        var preview = Gtk.Button.New();
        var previewContent = Gtk.Box.New(Gtk.Orientation.Horizontal, 6);
        previewContent.Append(Gtk.Image.NewFromIconName("adw-external-link-symbolic"));
        previewContent.Append(Gtk.Label.New(l["studio.layout.preview"]));
        preview.SetChild(previewContent);
        preview.AddCssClass("flat");
        Ui.Say(preview, l["studio.layout.preview"]);
        preview.OnClicked += (_, _) =>
        {
            if (vm.PreviewUrl is { } url) open(url);
        };
        top.Append(preview);
        page.Append(top);

        _sections = new SectionsList(l, vm.Sections, window);
        _tabs = new TabsList(l, vm.Tabs);
        _views.AddNamed(_sections.Root, "sections");
        _views.AddNamed(_tabs.Root, "tabs");
        _views.SetVhomogeneous(false);
        page.Append(_views);

        var scroll = Gtk.ScrolledWindow.New();
        scroll.SetPolicy(Gtk.PolicyType.Never, Gtk.PolicyType.Automatic);
        scroll.SetVexpand(true);
        scroll.SetChild(page);
        Root = scroll;

        vm.PropertyChanged += (_, _) => Render();
        Render();
    }

    public Gtk.Widget Root { get; }

    public LayoutViewModel Vm => _vm;

    public SectionsList Sections => _sections;

#if DEMO_HOOKS
    /// <summary>
    /// Review frames: layout-sections (the list), layout-moved (an order not yet published), layout-tabs (a tab shown
    /// and another the default), layout-add (the cards), layout-form (recommended channels being picked),
    /// layout-errors (a form sent empty), layout-edit (picked videos, in order).
    /// </summary>
    public async Task<bool> RunSceneAsync(string scene)
    {
        _vm.IsShown = true;
        if (scene == "layout-tabs")
        {
            _vm.View = "tabs";
            if (!await LayoutScenes.UntilAsync(() => _vm.Tabs.Load == LayoutLoad.Ready)) return false;
            return LayoutScenes.Tabs(_vm.Tabs);
        }

        if (!await LayoutScenes.UntilAsync(() => _vm.Sections.Load == LayoutLoad.Ready)) return false;
        switch (scene)
        {
            case "layout-moved":
                return LayoutScenes.Moved(_vm.Sections);
            case AlUmmahNow.Studio.Demo.CollaborationScenes.Layout:
                return _vm.Sections.Sections.Any(s => s.Type == ChannelSectionTypes.Collaborations);
            case "layout-add":
                _ = _sections.AddAsync(wait: false);
                await Task.Delay(100);
                return _sections.Dialog != null && _sections.Dialog.Form == null;
            case "layout-form":
            case "layout-errors":
            {
                _ = _sections.AddAsync(wait: false);
                await Task.Delay(100);
                var form = _sections.Dialog?.Choose(scene == "layout-form" ? ChannelSectionTypes.FeaturedChannels : ChannelSectionTypes.MultiplePlaylists);
                return form != null && await (scene == "layout-form" ? LayoutScenes.FormAsync(form, _l.IsRtl) : LayoutScenes.ErrorsAsync(_vm.Sections, form));
            }
            case "layout-edit":
            {
                var section = _vm.Sections.Sections.FirstOrDefault(s => s.Type == ChannelSectionTypes.FeaturedVideos);
                if (section == null) return false;
                _ = _sections.EditAsync(section, wait: false);
                await Task.Delay(100);
                return _sections.Dialog?.Form is { } form && await LayoutScenes.EditAsync(form);
            }
            default:
                return _vm.Sections.Sections.Count > 0;
        }
    }
#endif

    private void Render()
    {
        _syncing = true;
        _sectionsButton.SetActive(!_vm.ShowsTabs);
        _tabsButton.SetActive(_vm.ShowsTabs);
        _views.SetVisibleChildName(_vm.ShowsTabs ? "tabs" : "sections");
        _syncing = false;
    }

    /// <summary>A section's icon (the web's lucide icon, as an Adwaita one).</summary>
    public static string IconOf(string labelKey) => labelKey switch
    {
        ChannelSectionTypes.Spotlight => "aun-camera-video-symbolic",
        ChannelSectionTypes.FeaturedVideos => "aun-starred-symbolic",
        ChannelSectionTypes.RecentUploads => "aun-document-open-recent-symbolic",
        ChannelSectionTypes.PopularUploads => "aun-power-profile-performance-symbolic",
        ChannelSectionTypes.Shorts or "shorts_popular" => "aun-phone-symbolic",
        ChannelSectionTypes.LiveStreams => "aun-media-record-symbolic",
        "live_streams_past" => "aun-media-playlist-repeat-symbolic",
        ChannelSectionTypes.Collaborations => "aun-emblem-shared-symbolic",
        ChannelSectionTypes.LikedVideos => "aun-emblem-favorite-symbolic",
        ChannelSectionTypes.SinglePlaylist => "aun-view-list-symbolic",
        ChannelSectionTypes.MultiplePlaylists => "aun-view-grid-symbolic",
        ChannelSectionTypes.CreatedPlaylists => "aun-folder-symbolic",
        ChannelSectionTypes.FeaturedChannels => "aun-video-display-symbolic",
        ChannelSectionTypes.SubscribedChannels => "aun-system-users-symbolic",
        ChannelSectionTypes.CommunityPosts => "aun-user-available-symbolic",
        _ => "aun-starred-symbolic",
    };
}

/// <summary>Layout → Sections.</summary>
public sealed class SectionsList
{
    private readonly Localizer _l;
    private readonly SectionsViewModel _vm;
    private readonly Gtk.Window _window;
    private readonly Gtk.Label _loading;
    private readonly Gtk.Box _failed = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
    private readonly Gtk.Box _ready = Gtk.Box.New(Gtk.Orientation.Vertical, 12);
    private readonly Gtk.Button _publish;
    private readonly Gtk.Label _note = Ui.Label("");
    private readonly Gtk.Label _unpublished = Ui.Label("", dim: true);
    private readonly Gtk.Label _error = Ui.Label("");
    private readonly Gtk.Label _count = Ui.Label("", dim: true);
    private readonly Gtk.Box _list = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
    private readonly Gtk.Button _add;
    private readonly Gtk.Label _max;

    public SectionsList(Localizer l, SectionsViewModel vm, Gtk.Window window)
    {
        _l = l;
        _vm = vm;
        _window = window;
        Root = Gtk.Box.New(Gtk.Orientation.Vertical, 12);
        _loading = Ui.Label(l["state.loading"], dim: true);
        Root.Append(_loading);
        _failed.Append(Ui.Label(l["studio.sections.loadFailed"]));
        var retry = Ui.Button(l["studio.shell.retry"], () => _ = vm.RetryAsync());
        retry.SetHalign(Gtk.Align.Start);
        _failed.Append(retry);
        Root.Append(_failed);
        Root.Append(_ready);

        var text = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
        text.Append(Ui.Heading(l["studio.sections.title"]));
        text.Append(Ui.Label(l.Format("studio.sections.description", l.Plural("studio.sections.sectionCount", SectionRules.MaxSections)), dim: true));
        _ready.Append(text);
        _ready.Append(_count);
        _ready.Append(_list);
        _add = Ui.Button(l["studio.sections.addSection"], () => _ = AddAsync());
        Ui.Named(_add, l["studio.sections.addSection"]);
        _ready.Append(_add);
        _max = Ui.Label(l["studio.sections.maxReached"]);
        _ready.Append(_max);

        // Publish ends the tab, with what is waiting and how it went beside it
        _note.AddCssClass("success");
        _error.AddCssClass("error");
        var said = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
        said.Append(_unpublished);
        said.Append(_note);
        said.Append(_error);
        _publish = Ui.Button(l["studio.sections.publish"], () => _ = vm.PublishAsync());
        _ready.Append(Ui.PageSave(_publish, said));

        vm.PropertyChanged += (_, _) => Render();
        vm.Sections.CollectionChanged += (_, _) => Rows();
        Rows();
        Render();
    }

    public Gtk.Box Root { get; }

    /// <summary>The section dialog open now (review scenes).</summary>
    public SectionDialog? Dialog { get; private set; }

    private void Render()
    {
        _loading.SetVisible(_vm.Load == LayoutLoad.Loading);
        _failed.SetVisible(_vm.Load == LayoutLoad.Error);
        _ready.SetVisible(_vm.Load == LayoutLoad.Ready);
        _publish.SetLabel(_vm.IsPublishing ? _l["studio.sections.publishing"] : _l["studio.sections.publish"]);
        _publish.SetSensitive(_vm.HasChanges && !_vm.IsPublishing);
        if (_vm.HasChanges) _publish.AddCssClass("suggested-action");
        else _publish.RemoveCssClass("suggested-action");
        Ui.Status(_note, _vm.NoteKey is { } n ? _l[n] : null);
        Ui.Status(_error, _vm.ErrorKey is { } e ? _l[e] : null);
        var max = _l.Plural("studio.sections.sectionCount", SectionRules.MaxSections);
        var count = _vm.Sections.Count == 0 ? _l.Format("studio.sections.noneUsed", max) : _l.Format("studio.sections.used", _vm.Sections.Count, max);
        _count.SetText(count);
        Ui.Status(_unpublished, _vm.HasChanges ? _l["studio.sections.unpublishedChanges"] : null);
        _add.SetVisible(_vm.CanAdd);
        _max.SetVisible(_vm.MaxReached);
    }

    private void Rows()
    {
        Ui.Clear(_list);
        if (_vm.Sections.Count == 0)
        {
            var empty = Ui.Card(8);
            var text = Ui.Label(_l["studio.sections.empty"], dim: true, start: false);
            text.SetWrap(true);
            empty.Append(text);
            _list.Append(empty);
        }

        for (var i = 0; i < _vm.Sections.Count; i++) _list.Append(Row(i, _vm.Sections[i]));
        Render();
    }

    private Gtk.Widget Row(int index, ChannelSection section)
    {
        var labelKey = SectionRules.LabelKey(section);
        var typeLabel = _l["studio.sections.type." + labelKey];
        var title = SectionRules.ResolveTitle(section.TitleIn(_l.Language), typeLabel);
        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        row.AddCssClass("card");
        row.SetMarginBottom(0);
        row.SetSpacing(12);
        var inner = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        inner.SetMarginStart(12);
        inner.SetMarginEnd(12);
        inner.SetMarginTop(10);
        inner.SetMarginBottom(10);
        inner.SetHexpand(true);
        row.Append(inner);

        if (SectionRules.IsPinned(section))
        {
            var pin = Gtk.Image.NewFromIconName("aun-view-pin-symbolic");
            pin.SetTooltipText(_l["studio.sections.pinnedFirst"]);
            Ui.Say(pin, _l["studio.sections.pinnedFirst"]);
            pin.SetSizeRequest(68, -1);
            inner.Append(pin);
        }
        else
        {
            var moves = Gtk.Box.New(Gtk.Orientation.Horizontal, 2);
            var up = Icon("aun-go-up-symbolic", _l.Format("studio.sections.form.moveUp", title), () => _vm.Move(index, -1));
            up.SetSensitive(_vm.CanMove(index, -1));
            var down = Icon("aun-go-down-symbolic", _l.Format("studio.sections.form.moveDown", title), () => _vm.Move(index, 1));
            down.SetSensitive(_vm.CanMove(index, 1));
            moves.Append(up);
            moves.Append(down);
            inner.Append(moves);
        }

        var icon = Gtk.Image.NewFromIconName(LayoutView.IconOf(labelKey));
        icon.SetPixelSize(20);
        icon.AddCssClass("accent");
        inner.Append(icon);

        var text = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
        text.SetHexpand(true);
        var line = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        var name = Gtk.Label.New(title);
        name.SetXalign(0);
        name.SetEllipsize(Pango.EllipsizeMode.End);
        name.AddCssClass("heading");
        line.Append(name);
        if (section.IsHidden)
        {
            var badge = Gtk.Label.New(_l["studio.sections.hidden"]);
            badge.AddCssClass("dim-label");
            badge.AddCssClass("caption");
            var hint = _l["studio.sections.hint." + (section.EmptyHint ?? "noContent")];
            badge.SetTooltipText(hint);
            line.Append(badge);
        }

        text.Append(line);
        var (key, n) = SectionRules.Summary(section);
        var summary = n > 0 ? _l.Format(key, n) : _l[key];
        text.Append(Ui.Label(title != typeLabel ? _l.Format("studio.sections.join", typeLabel, summary) : summary, dim: true));
        if (section.IsHidden)
        {
            var hint = Ui.Label(_l["studio.sections.hint." + (section.EmptyHint ?? "noContent")], dim: true);
            hint.SetWrap(true);
            hint.AddCssClass("caption");
            text.Append(hint);
        }

        inner.Append(text);
        inner.Append(Icon("aun-document-edit-symbolic", _l.Format("studio.sections.editNamed", title), () => _ = EditAsync(section)));
        var delete = Icon("aun-user-trash-symbolic", _l.Format("studio.sections.deleteNamed", title), () => _ = _vm.DeleteAsync(section));
        delete.AddCssClass("destructive-action");
        inner.Append(delete);
        return row;
    }

    private static Gtk.Button Icon(string icon, string name, Action click)
    {
        var button = Gtk.Button.NewFromIconName(icon);
        button.AddCssClass("flat");
        button.SetValign(Gtk.Align.Center);
        button.SetTooltipText(name);
        Ui.Say(button, name);
        button.OnClicked += (_, _) => click();
        return button;
    }

    /// <summary>Add section: the cards, then the chosen type's settings.</summary>
    public Task AddAsync(bool wait = true)
    {
        Dialog = new SectionDialog(_l, _vm, null);
        var shown = Dialog.ShowAsync(_window);
        return wait ? shown : Task.CompletedTask;
    }

    /// <summary>Edit section: its settings.</summary>
    public Task EditAsync(ChannelSection section, bool wait = true)
    {
        Dialog = new SectionDialog(_l, _vm, section);
        var shown = Dialog.ShowAsync(_window);
        return wait ? shown : Task.CompletedTask;
    }
}

/// <summary>Add section (the cards, then the form) or Edit section (the form).</summary>
public sealed class SectionDialog
{
    private readonly Localizer _l;
    private readonly SectionsViewModel _vm;
    private readonly Adw.Dialog _dialog = Adw.Dialog.New();
    private readonly Gtk.Box _body = Gtk.Box.New(Gtk.Orientation.Vertical, 16);
    private readonly Gtk.Label _title = Gtk.Label.New("");
    private readonly Gtk.Label _lede = Ui.Label("", dim: true);
    private readonly TaskCompletionSource _closed = new();
    private readonly bool _editing;

    public SectionDialog(Localizer l, SectionsViewModel vm, ChannelSection? section)
    {
        _l = l;
        _vm = vm;
        _editing = section != null;
        _dialog.SetContentWidth(680);
        _dialog.SetContentHeight(720);
        _title.AddCssClass("title-3");
        _title.SetXalign(0);
        _title.SetWrap(true);
        _lede.SetWrap(true);
        var page = Ui.Page(12);
        page.Append(_title);
        page.Append(_lede);
        page.Append(_body);
        var scroll = Gtk.ScrolledWindow.New();
        scroll.SetPolicy(Gtk.PolicyType.Never, Gtk.PolicyType.Automatic);
        scroll.SetVexpand(true);
        scroll.SetChild(page);
        var toolbar = Adw.ToolbarView.New();
        toolbar.AddTopBar(Adw.HeaderBar.New());
        toolbar.SetContent(scroll);
        _dialog.SetChild(toolbar);
        _dialog.OnClosed += (_, _) => _closed.TrySetResult();
        if (section != null && vm.EditForm(section) is { } form) ShowForm(form);
        else Cards();
    }

    /// <summary>The form on screen (review scenes and tests).</summary>
    public SectionFormViewModel? Form { get; private set; }

    public Task ShowAsync(Gtk.Widget parent)
    {
        _dialog.Present(parent);
        return _closed.Task;
    }

    public void Close() => _dialog.Close();

    private void Cards()
    {
        Form = null;
        _dialog.SetTitle(_l["studio.sections.addChannelSection"]);
        _title.SetText(_l["studio.sections.addChannelSection"]);
        _lede.SetText(_l["studio.sections.chooseSectionType"]);
        Ui.Clear(_body);
        foreach (var (group, choices) in _vm.Choices())
        {
            var box = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
            var heading = Ui.Heading(_l["studio.sections.group." + group]);
            box.Append(heading);
            var grid = Gtk.FlowBox.New();
            grid.SetSelectionMode(Gtk.SelectionMode.None);
            grid.SetHomogeneous(true);
            grid.SetMinChildrenPerLine(1);
            grid.SetMaxChildrenPerLine(2);
            grid.SetColumnSpacing(8);
            grid.SetRowSpacing(8);
            foreach (var choice in choices) grid.Append(Card(choice));
            box.Append(grid);
            _body.Append(box);
        }
    }

    private Gtk.Widget Card(SectionChoice choice)
    {
        var key = choice.Card.Key;
        var button = Gtk.Button.New();
        button.AddCssClass("card");
        var content = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        content.SetMarginStart(10);
        content.SetMarginEnd(10);
        content.SetMarginTop(10);
        content.SetMarginBottom(10);
        var icon = Gtk.Image.NewFromIconName(LayoutView.IconOf(key));
        icon.SetPixelSize(22);
        icon.AddCssClass("accent");
        icon.SetValign(Gtk.Align.Start);
        content.Append(icon);
        var text = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
        text.SetHexpand(true);
        var title = Gtk.Label.New(_l["studio.sections.type." + key]);
        title.SetXalign(0);
        title.AddCssClass("heading");
        text.Append(title);
        var desc = Ui.Label(choice.Available ? _l["studio.sections.desc." + key] : _l["studio.sections.alreadyAdded"], dim: true);
        desc.SetWrap(true);
        text.Append(desc);
        var isPrivate = SectionRules.ConsentRequired.Contains(choice.Card.Type);
        if (isPrivate)
        {
            var tag = Gtk.Box.New(Gtk.Orientation.Horizontal, 4);
            tag.Append(Gtk.Image.NewFromIconName("aun-channel-secure-symbolic"));
            var tagText = Gtk.Label.New(_l["studio.sections.privateData"]);
            tagText.AddCssClass("caption");
            tag.Append(tagText);
            text.Append(tag);
        }

        content.Append(text);
        button.SetChild(content);
        button.SetSensitive(choice.Available);
        // The name is everything the card shows
        var name = _l.Format("studio.sections.join", _l["studio.sections.type." + key], choice.Available ? _l["studio.sections.desc." + key] : _l["studio.sections.alreadyAdded"]);
        if (isPrivate) name = _l.Format("studio.sections.join", name, _l["studio.sections.privateData"]);
        Ui.Say(button, name);
        button.OnClicked += (_, _) =>
        {
            if (_vm.NewForm(choice) is { } form) ShowForm(form);
        };
        return button;
    }

    /// <summary>Opens a card's form (review scenes).</summary>
    public SectionFormViewModel? Choose(string labelKey)
    {
        var choice = _vm.Choices().SelectMany(g => g.Choices).FirstOrDefault(c => c.Card.Key == labelKey && c.Available)
            ?? _vm.Choices().SelectMany(g => g.Choices).FirstOrDefault(c => c.Card.Type == labelKey && c.Available);
        if (choice != null && _vm.NewForm(choice) is { } form) ShowForm(form);
        return Form;
    }

    private void ShowForm(SectionFormViewModel form)
    {
        Form = form;
        var heading = _editing ? _l["studio.sections.editSection"] : _l["studio.sections.type." + form.LabelKey];
        _dialog.SetTitle(heading);
        _title.SetText(heading);
        _lede.SetText(_editing ? "" : _l["studio.sections.desc." + form.LabelKey]);
        _lede.SetVisible(!_editing);
        Ui.Clear(_body);
        _body.Append(new SectionFormView(_l, form, async () =>
        {
            if (await _vm.SubmitAsync(form)) Close();
        }, () =>
        {
            if (_editing) Close();
            else Cards();
        }, _editing ? _l["common.cancel"] : _l["studio.sections.back"]).Root);
        foreach (var picker in form.Pickers) _ = picker.OpenAsync();
    }
}

/// <summary>The settings of a section (web SectionForm).</summary>
public sealed class SectionFormView
{
    private readonly Localizer _l;
    private readonly SectionFormViewModel _vm;
    private readonly Gtk.Entry _title = Gtk.Entry.New();
    private readonly Gtk.Label _titleNote = Ui.Label("", dim: true);
    private readonly Dictionary<string, Gtk.Label> _errors = new();
    private readonly Gtk.CheckButton? _consent;
    private readonly Gtk.DropDown? _count;
    private readonly Gtk.Box? _countRow;
    private readonly Gtk.Label _server = Ui.Label("");
    private readonly Gtk.Button _submit;
    private readonly Gtk.Button _cancel;
    private IReadOnlyList<int> _countChoices = Array.Empty<int>();
    private bool _syncing;

    public SectionFormView(Localizer l, SectionFormViewModel vm, Func<Task> submit, Action cancel, string cancelLabel)
    {
        _l = l;
        _vm = vm;
        Root = Gtk.Box.New(Gtk.Orientation.Vertical, 18);

        if (vm.ShowsTitle)
        {
            var label = Gtk.Label.NewWithMnemonic(l["studio.sections.form.sectionTitle"] + (vm.NeedsTitle ? " *" : ""));
            label.SetXalign(0);
            label.AddCssClass("heading");
            label.SetMnemonicWidget(_title);
            _title.SetMaxLength(SectionRules.MaxTitle);
            _title.SetText(vm.Title);
            _title.SetPlaceholderText(vm.NeedsTitle ? "" : l["studio.sections.type." + vm.LabelKey]);
            Ui.Say(_title, l["studio.sections.form.sectionTitle"]);
            _title.OnChanged += (_, _) =>
            {
                if (!_syncing) vm.Title = _title.GetText();
            };
            var box = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
            box.Append(label);
            box.Append(_title);
            box.Append(_titleNote);
            Root.Append(box);
        }

        if (vm.Videos is { } videos) Root.Append(Fieldset(l["studio.sections.form.pickVideos"], null, "videos", new PickerView(l, videos, l["studio.sections.form.videos"]).Root));
        if (vm.IsSpotlight)
        {
            Root.Append(Fieldset(l["studio.sections.form.spotlightTrailer"], l["studio.sections.form.spotlightTrailerHint"], "spotlight",
                new PickerView(l, vm.Trailer!, l["studio.sections.form.spotlightTrailer"]).Root));
            Root.Append(Fieldset(l["studio.sections.form.spotlightReturning"], l["studio.sections.form.spotlightReturningHint"], null,
                new PickerView(l, vm.Returning!, l["studio.sections.form.spotlightReturning"]).Root));
        }

        if (vm.Playlists is { } playlists)
        {
            Root.Append(Fieldset(vm.Playlists.Single ? l["studio.sections.form.pickPlaylist"] : l["studio.sections.form.pickPlaylists"], null, "playlists",
                new PickerView(l, playlists, l["studio.sections.form.playlists"]).Root));
        }

        if (vm.Channels is { } channels) Root.Append(Fieldset(l["studio.sections.form.channels"], null, "channels", new PickerView(l, channels, l["studio.sections.form.channels"]).Root));

        if (vm.ShowsShortsSort)
        {
            Root.Append(Choice(l["studio.sections.form.sort"], vm.ShortsSort, new[] { ("latest", l["studio.sections.form.sortLatest"]), ("popular", l["studio.sections.form.sortPopular"]) },
                v => vm.ShortsSort = v, vm.ShortsSortEnabled));
        }

        if (vm.ShowsPostMode)
        {
            Root.Append(Choice(l["studio.sections.form.postMode"], vm.PostMode, new[] { ("latest", l["studio.sections.form.postLatest"]), ("pinned", l["studio.sections.form.postPinned"]) },
                v => vm.PostMode = v, true));
        }

        if (vm.ShowsCount || vm.ShowsPostMode)
        {
            _count = Gtk.DropDown.NewFromStrings(Array.Empty<string>());
            _count.OnNotify += (_, a) =>
            {
                if (_syncing || a.Pspec.GetName() != "selected") return;
                var i = (int)_count.GetSelected();
                if (i >= 0 && i < _countChoices.Count) vm.ItemCount = _countChoices[i];
            };
            var label = Gtk.Label.New(l[vm.CountLabelKey]);
            label.SetXalign(0);
            label.AddCssClass("heading");
            Ui.Say(_count, l[vm.CountLabelKey]);
            _countRow = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
            _countRow.Append(label);
            _count.SetHalign(Gtk.Align.Start);
            _countRow.Append(_count);
            Root.Append(_countRow);
        }

        if (vm.NeedsConsent)
        {
            var card = Ui.Card(6);
            _consent = Gtk.CheckButton.NewWithLabel(l["studio.sections.form.consentLabel"]);
            _consent.SetActive(vm.Consent);
            _consent.SetSensitive(vm.CanGrantConsent);
            _consent.OnToggled += (_, _) =>
            {
                if (!_syncing) vm.Consent = _consent.GetActive();
            };
            card.Append(_consent);
            var text = Ui.Label(l[vm.ConsentTextKey], dim: true);
            text.SetWrap(true);
            text.SetMarginStart(28);
            card.Append(text);
            card.Append(Error("consent"));
            Root.Append(card);
        }

        _server.AddCssClass("error");
        _server.SetWrap(true);
        Root.Append(_server);

        var actions = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        actions.SetHalign(Gtk.Align.End);
        _cancel = Ui.Button(cancelLabel, cancel);
        _submit = Ui.Button(l[vm.SubmitKey], () => _ = submit(), "suggested-action");
        actions.Append(_cancel);
        actions.Append(_submit);
        Root.Append(Gtk.Separator.New(Gtk.Orientation.Horizontal));
        Root.Append(actions);

        vm.PropertyChanged += OnChanged;
        Render();
    }

    public Gtk.Box Root { get; }

    private void OnChanged(object? sender, PropertyChangedEventArgs e) => Render();

    private Gtk.Label Error(string field)
    {
        var label = Ui.Label("");
        label.AddCssClass("error");
        label.SetWrap(true);
        Ui.Status(label, null);
        _errors[field] = label;
        return label;
    }

    private Gtk.Widget Fieldset(string legend, string? hint, string? errorField, Gtk.Widget picker)
    {
        var box = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        var heading = Gtk.Label.New(legend);
        heading.SetXalign(0);
        heading.AddCssClass("heading");
        box.Append(heading);
        if (hint != null)
        {
            var h = Ui.Label(hint, dim: true);
            h.SetWrap(true);
            box.Append(h);
        }

        box.Append(picker);
        if (errorField != null) box.Append(Error(errorField));
        return box;
    }

    private static Gtk.Widget Choice(string legend, string value, (string Value, string Label)[] options, Action<string> set, bool enabled)
    {
        var box = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
        var heading = Gtk.Label.New(legend);
        heading.SetXalign(0);
        heading.AddCssClass("heading");
        box.Append(heading);
        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        Gtk.CheckButton? first = null;
        foreach (var (optionValue, optionLabel) in options)
        {
            var radio = Gtk.CheckButton.NewWithLabel(optionLabel);
            if (first != null) radio.SetGroup(first);
            first ??= radio;
            radio.SetActive(optionValue == value);
            radio.SetSensitive(enabled);
            radio.OnToggled += (_, _) =>
            {
                if (radio.GetActive()) set(optionValue);
            };
            row.Append(radio);
        }

        Ui.Say(row, legend);
        box.Append(row);
        return box;
    }

    private void Render()
    {
        _syncing = true;
        if (_title.GetText() != _vm.Title) _title.SetText(_vm.Title);
        var titleError = _vm.ErrorOf("title");
        _titleNote.SetText(titleError != null ? _l[titleError] : _l[_vm.NeedsTitle ? "studio.sections.form.titleRequiredHint" : "studio.sections.form.titleOptional"]);
        if (titleError != null)
        {
            _titleNote.AddCssClass("error");
            _titleNote.RemoveCssClass("dim-label");
            _title.AddCssClass("error");
        }
        else
        {
            _titleNote.RemoveCssClass("error");
            _titleNote.AddCssClass("dim-label");
            _title.RemoveCssClass("error");
        }

        foreach (var (field, label) in _errors) Ui.Status(label, _vm.ErrorOf(field) is { } k ? _l[k] : null);
        if (_count != null && _countRow != null)
        {
            _countRow.SetVisible(_vm.ShowsCount);
            if (!_countChoices.SequenceEqual(_vm.CountChoices))
            {
                _countChoices = _vm.CountChoices;
                _count.SetModel(Gtk.StringList.New(_countChoices.Select(n => _l.Number(n)).ToArray()));
            }

            var index = _countChoices.ToList().IndexOf(_vm.ItemCount);
            if (index >= 0 && _count.GetSelected() != (uint)index) _count.SetSelected((uint)index);
        }

        if (_consent != null && _consent.GetActive() != _vm.Consent) _consent.SetActive(_vm.Consent);
        Ui.Status(_server, _vm.ServerErrorKey is { } s ? _l[s] : null);
        _submit.SetLabel(_l[_vm.SubmitKey]);
        _submit.SetSensitive(!_vm.IsSaving);
        _cancel.SetSensitive(!_vm.IsSaving);
        _syncing = false;
    }
}

/// <summary>A picker: the picked items in order (move, remove), the count, the search and its list, and (videos) a link.</summary>
public sealed class PickerView
{
    private const int ThumbWidth = 64;
    private const int ThumbHeight = 36;

    private readonly Localizer _l;
    private readonly PickerViewModel _vm;
    private readonly Gtk.Box _selected = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
    private readonly Gtk.Label _count = Ui.Label("", dim: true);
    private readonly Gtk.SearchEntry _search = Gtk.SearchEntry.New();
    private readonly Gtk.Box _options = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
    private readonly Gtk.Label _empty;
    private readonly Gtk.Box _failed = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
    private readonly Gtk.Button _more;
    private readonly Gtk.Label _loading;
    private readonly Gtk.Entry? _paste;
    private readonly Gtk.Button? _addPasted;
    private readonly Gtk.Label? _pasteError;
    private bool _syncing;

    public PickerView(Localizer l, PickerViewModel vm, string listLabel)
    {
        _l = l;
        _vm = vm;
        Root = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        Ui.Say(_selected, listLabel);
        Root.Append(_selected);
        Root.Append(_count);

        _search.SetPlaceholderText(l[vm.SearchKey]);
        Ui.Say(_search, l[vm.SearchKey]);
        _search.OnSearchChanged += (_, _) =>
        {
            if (!_syncing) vm.Query = _search.GetText();
        };
        Root.Append(_search);
        if (vm.Kind == PickerKind.Channel)
        {
            var hint = Ui.Label(l["studio.sections.form.searchChannelsHint"], dim: true);
            hint.SetWrap(true);
            hint.AddCssClass("caption");
            Root.Append(hint);
        }

        var frame = Gtk.ScrolledWindow.New();
        frame.SetPolicy(Gtk.PolicyType.Never, Gtk.PolicyType.Automatic);
        frame.SetMinContentHeight(160);
        frame.SetMaxContentHeight(240);
        frame.SetPropagateNaturalHeight(true);
        frame.AddCssClass("card");
        var list = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
        list.SetMarginStart(4);
        list.SetMarginEnd(4);
        list.SetMarginTop(4);
        list.SetMarginBottom(4);
        Ui.Say(_options, listLabel);
        list.Append(_options);
        _loading = Ui.Label(l["studio.sections.form.loading"], dim: true);
        list.Append(_loading);
        _empty = Ui.Label(l[vm.EmptyKey], dim: true);
        list.Append(_empty);
        _failed.Append(Ui.Label(l["studio.sections.form.loadFailed"]));
        _failed.Append(Ui.Button(l["studio.shell.retry"], () => _ = vm.ReloadAsync()));
        list.Append(_failed);
        _more = Ui.Button(l["studio.sections.form.loadMore"], () => _ = vm.MoreAsync());
        _more.AddCssClass("flat");
        list.Append(_more);
        ScrollRoom.List(frame, list);
        Root.Append(frame);

        if (vm.Kind == PickerKind.Video)
        {
            var label = Gtk.Label.NewWithMnemonic(l["studio.sections.form.pasteVideo"]);
            label.SetXalign(0);
            _paste = Gtk.Entry.New();
            _paste.SetHexpand(true);
            _paste.SetDirection(Gtk.TextDirection.Ltr);
            label.SetMnemonicWidget(_paste);
            Ui.Say(_paste, l["studio.sections.form.pasteVideo"]);
            _paste.OnChanged += (_, _) =>
            {
                if (!_syncing) vm.Paste = _paste.GetText();
            };
            _paste.OnActivate += (_, _) => _ = vm.AddPastedAsync();
            _addPasted = Ui.Button(l["studio.sections.form.addPasted"], () => _ = vm.AddPastedAsync());
            var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
            row.Append(_paste);
            row.Append(_addPasted);
            _pasteError = Ui.Label("");
            _pasteError.AddCssClass("error");
            Root.Append(label);
            Root.Append(row);
            Root.Append(_pasteError);
        }

        vm.PropertyChanged += (_, _) => Render();
        vm.Selected.CollectionChanged += (_, _) =>
        {
            Selected();
            Options();
        };
        vm.Options.CollectionChanged += (_, _) => Options();
        Selected();
        Options();
        Render();
    }

    public Gtk.Box Root { get; }

    private Gtk.Widget Picture(SectionItem item)
    {
        if (item.Round) return Ui.Avatar(Initials.For(item.Label), null, 32, person: false);
        return Ui.Thumbnail(item.ThumbnailUrl, ThumbWidth, ThumbHeight);
    }

    private void Selected()
    {
        Ui.Clear(_selected);
        _selected.SetVisible(_vm.Selected.Count > 0);
        for (var i = 0; i < _vm.Selected.Count; i++)
        {
            var index = i;
            var item = _vm.Selected[i];
            var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
            row.AddCssClass("card");
            var inner = Gtk.Box.New(Gtk.Orientation.Horizontal, 10);
            inner.SetMarginStart(8);
            inner.SetMarginEnd(8);
            inner.SetMarginTop(6);
            inner.SetMarginBottom(6);
            inner.SetHexpand(true);
            inner.Append(Picture(item));
            var name = Gtk.Label.New(item.Label);
            name.SetXalign(0);
            name.SetHexpand(true);
            name.SetEllipsize(Pango.EllipsizeMode.End);
            inner.Append(name);
            if (!_vm.Single)
            {
                var up = Button("aun-go-up-symbolic", _l.Format("studio.sections.form.moveUp", item.Label), () => _vm.MoveUp(index));
                up.SetSensitive(index > 0);
                var down = Button("aun-go-down-symbolic", _l.Format("studio.sections.form.moveDown", item.Label), () => _vm.MoveDown(index));
                down.SetSensitive(index < _vm.Selected.Count - 1);
                inner.Append(up);
                inner.Append(down);
            }

            inner.Append(Button("aun-window-close-symbolic", _l.Format("studio.sections.form.remove", item.Label), () => _vm.Remove(index)));
            row.Append(inner);
            _selected.Append(row);
        }
    }

    private static Gtk.Button Button(string icon, string name, Action click)
    {
        var button = Gtk.Button.NewFromIconName(icon);
        button.AddCssClass("flat");
        button.SetValign(Gtk.Align.Center);
        button.SetTooltipText(name);
        Ui.Say(button, name);
        button.OnClicked += (_, _) => click();
        return button;
    }

    private void Options()
    {
        Ui.Clear(_options);
        foreach (var item in _vm.Options)
        {
            var selected = _vm.IsSelected(item);
            var button = Gtk.Button.New();
            button.AddCssClass("flat");
            var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 10);
            row.Append(Picture(item));
            var text = Gtk.Box.New(Gtk.Orientation.Vertical, 0);
            text.SetHexpand(true);
            var name = Gtk.Label.New(item.Label);
            name.SetXalign(0);
            name.SetEllipsize(Pango.EllipsizeMode.End);
            text.Append(name);
            var line = item.Subtitle?.StartsWith('@') == true ? Localizer.Handle(item.Subtitle) : item.Subtitle;
            var subtitle = selected && _vm.Kind == PickerKind.Channel
                ? (string.IsNullOrEmpty(line) ? _l["studio.sections.form.alreadyAdded"] : _l.Format("studio.sections.join", _l["studio.sections.form.alreadyAdded"], line))
                : line;
            if (!string.IsNullOrEmpty(subtitle))
            {
                var sub = Ui.Label(subtitle!, dim: true);
                sub.AddCssClass("caption");
                sub.SetDirection(subtitle!.StartsWith('@') ? Gtk.TextDirection.Ltr : Gtk.TextDirection.None);
                text.Append(sub);
            }

            row.Append(text);
            if (selected)
            {
                var check = Gtk.Image.NewFromIconName("aun-object-select-symbolic");
                check.AddCssClass("accent");
                row.Append(check);
            }

            button.SetChild(row);
            button.SetSensitive(!_vm.IsDisabled(item));
            var spoken = string.IsNullOrEmpty(subtitle) ? item.Label : _l.Format("studio.sections.join", item.Label, subtitle!);
            Ui.Say(button, selected ? _l.Format("studio.sections.join", _l["studio.sections.form.picked"], spoken) : spoken);
            button.OnClicked += (_, _) => _vm.Toggle(item);
            _options.Append(button);
        }

        Render();
    }

    private void Render()
    {
        _syncing = true;
        if (_search.GetText() != _vm.Query) _search.SetText(_vm.Query);
        _count.SetVisible(_vm.ShowsCount);
        _count.SetText(_vm.Full ? _l["studio.sections.form.maxReached"] : _l.Format("studio.sections.form.selectedCount", _vm.Selected.Count, _vm.Max));
        _loading.SetVisible(_vm.IsLoading);
        _empty.SetVisible(!_vm.IsLoading && !_vm.LoadFailed && _vm.Options.Count == 0);
        _failed.SetVisible(_vm.LoadFailed);
        _more.SetVisible(_vm.HasMore && !_vm.IsLoading);
        if (_paste != null)
        {
            if (_paste.GetText() != _vm.Paste) _paste.SetText(_vm.Paste);
            _addPasted!.SetSensitive(_vm.CanAddPasted);
            Ui.Status(_pasteError!, _vm.PasteError ? _l["studio.sections.form.pastedNotFound"] : null);
        }

        _syncing = false;
    }
}

/// <summary>Layout → Tabs (web TabManagement).</summary>
public sealed class TabsList
{
    private readonly Localizer _l;
    private readonly TabsViewModel _vm;
    private readonly Gtk.Label _loading;
    private readonly Gtk.Box _failed = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
    private readonly Gtk.Box _ready = Gtk.Box.New(Gtk.Orientation.Vertical, 12);
    private readonly Gtk.Button _save;
    private readonly Gtk.Label _note = Ui.Label("");
    private readonly Gtk.Label _info;
    private readonly Gtk.Box _list = Gtk.Box.New(Gtk.Orientation.Vertical, 8);

    public TabsList(Localizer l, TabsViewModel vm)
    {
        _l = l;
        _vm = vm;
        Root = Gtk.Box.New(Gtk.Orientation.Vertical, 12);
        _loading = Ui.Label(l["state.loading"], dim: true);
        Root.Append(_loading);
        var failed = Ui.Label(l["studio.tabs.loadFailed"]);
        failed.SetWrap(true);
        _failed.Append(failed);
        var retry = Ui.Button(l["studio.shell.retry"], () => _ = vm.RetryAsync());
        retry.SetHalign(Gtk.Align.Start);
        _failed.Append(retry);
        Root.Append(_failed);
        Root.Append(_ready);

        var text = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
        text.Append(Ui.Heading(l["studio.tabs.title"]));
        var description = Ui.Label(l["studio.tabs.description"], dim: true);
        description.SetWrap(true);
        text.Append(description);
        _ready.Append(text);
        _ready.Append(_list);

        // Save ends the tab, with how it went beside it
        _info = Ui.Label(l["studio.tabs.defaultMustBeVisible"], dim: true);
        var said = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
        said.Append(_info);
        said.Append(_note);
        _save = Ui.Button(l["studio.tabs.saveChanges"], () => _ = vm.SaveAsync());
        _ready.Append(Ui.PageSave(_save, said));

        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TabsViewModel.DefaultTab)) Rows();
            Render();
        };
        vm.Tabs.CollectionChanged += (_, _) => Rows();
        Rows();
        Render();
    }

    public Gtk.Box Root { get; }

    private void Render()
    {
        _loading.SetVisible(_vm.Load == LayoutLoad.Loading);
        _failed.SetVisible(_vm.Load == LayoutLoad.Error);
        _ready.SetVisible(_vm.Load == LayoutLoad.Ready);
        _save.SetLabel(_vm.IsSaving ? _l["studio.tabs.saving"] : _l["studio.tabs.saveChanges"]);
        _save.SetSensitive(_vm.HasChanges && !_vm.IsSaving);
        if (_vm.HasChanges) _save.AddCssClass("suggested-action");
        else _save.RemoveCssClass("suggested-action");
        Ui.Status(_note, _vm.NoteKey is { } k ? _l[k] : null);
        if (_vm.NoteIsError)
        {
            _note.AddCssClass("error");
            _note.RemoveCssClass("success");
        }
        else
        {
            _note.AddCssClass("success");
            _note.RemoveCssClass("error");
        }

        _info.SetVisible(_vm.HasChanges);
    }

    private void Rows()
    {
        Ui.Clear(_list);
        for (var i = 0; i < _vm.Tabs.Count; i++) _list.Append(Row(i, _vm.Tabs[i]));
    }

    private Gtk.Widget Row(int index, ChannelTab tab)
    {
        var name = tab.NameIn(_l.Language);
        var isDefault = tab.Id == _vm.DefaultTab;
        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        row.AddCssClass("card");
        var inner = Gtk.Box.New(Gtk.Orientation.Horizontal, 10);
        inner.SetMarginStart(12);
        inner.SetMarginEnd(12);
        inner.SetMarginTop(8);
        inner.SetMarginBottom(8);
        inner.SetHexpand(true);
        var up = Button("aun-go-up-symbolic", _l.Format("studio.sections.form.moveUp", name), () => _vm.Move(index, -1));
        up.SetSensitive(_vm.CanMove(index, -1));
        var down = Button("aun-go-down-symbolic", _l.Format("studio.sections.form.moveDown", name), () => _vm.Move(index, 1));
        down.SetSensitive(_vm.CanMove(index, 1));
        inner.Append(up);
        inner.Append(down);
        var text = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        text.SetHexpand(true);
        var label = Gtk.Label.New(name);
        label.SetXalign(0);
        label.AddCssClass("heading");
        if (!tab.Visible) label.AddCssClass("dim-label");
        text.Append(label);
        if (!tab.Visible)
        {
            var hidden = Gtk.Label.New(_l["studio.tabs.hidden"]);
            hidden.AddCssClass("dim-label");
            hidden.AddCssClass("caption");
            text.Append(hidden);
        }

        if (isDefault)
        {
            var badge = Gtk.Label.New(_l["studio.tabs.defaultTab"]);
            badge.AddCssClass("accent");
            badge.AddCssClass("caption");
            text.Append(badge);
        }

        inner.Append(text);
        var canHide = _vm.CanHide(tab.Id);
        var eye = Button(tab.Visible ? "aun-view-reveal-symbolic" : "aun-view-conceal-symbolic",
            _l.Format(tab.Visible ? "studio.tabs.hideNamed" : "studio.tabs.showNamed", name), () => _vm.ToggleVisibility(tab.Id));
        eye.SetTooltipText(canHide || !tab.Visible ? _l["studio.tabs.toggleVisibility"] : _l["studio.tabs.cannotHideLast"]);
        eye.SetSensitive(canHide || !tab.Visible);
        inner.Append(eye);
        var star = Button(isDefault ? "aun-starred-symbolic" : "aun-non-starred-symbolic", _l.Format("studio.tabs.setDefaultNamed", name), () => _vm.SetDefault(tab.Id));
        star.SetSensitive(tab.Visible && !isDefault);
        if (isDefault) star.AddCssClass("accent");
        star.SetTooltipText(tab.Visible ? _l.Format("studio.tabs.setDefaultNamed", name) : _l["studio.tabs.defaultMustBeVisible"]);
        inner.Append(star);
        row.Append(inner);
        return row;
    }

    private static Gtk.Button Button(string icon, string name, Action click)
    {
        var button = Gtk.Button.NewFromIconName(icon);
        button.AddCssClass("flat");
        button.SetValign(Gtk.Align.Center);
        Ui.Say(button, name);
        button.OnClicked += (_, _) => click();
        return button;
    }
}
