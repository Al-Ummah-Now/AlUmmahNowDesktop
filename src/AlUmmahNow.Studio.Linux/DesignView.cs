using System.Text.Json.Nodes;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Customization.Design;
#if DEMO_HOOKS
using AlUmmahNow.Studio.Demo;
#endif

namespace AlUmmahNow.Studio.Linux;

/// <summary>
/// Customization → Design (web DesignTab): theme, light and dark, theme colour, the Home tab's layout and fonts on the
/// start side; the preview per mode with its readability checks, and History, on the end side; the status, Undo and
/// Publish in the bar. Saving is automatic.
/// </summary>
public sealed class DesignView
{
    private readonly Localizer _l;
    private readonly DesignViewModel _vm;
    private readonly Gtk.Window _window;
    private readonly Gtk.Label _loading;
    private readonly Gtk.Box _failed = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
    private readonly Gtk.Box _upsell = Ui.Card(10);
    private readonly Gtk.Label _upsellClosed;
    private readonly Gtk.Button _upsellAction;
    private readonly Gtk.Box _ready = Gtk.Box.New(Gtk.Orientation.Vertical, 20);
    private readonly Gtk.Box _conflict = Ui.Card(8);
    private readonly Gtk.Box _published = Ui.Card(8);
    private readonly Gtk.Label _publishedText = Ui.Label("");
    private readonly Gtk.Button _undoPublish;
    private readonly Gtk.Box _themes = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
    private readonly Dictionary<string, Gtk.CheckButton> _themeButtons = new();
    private readonly Dictionary<string, Gtk.CheckButton> _modeButtons = new();
    private readonly Dictionary<string, Gtk.CheckButton> _fontButtons = new();
    private readonly Gtk.Box _brand = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
    private readonly Gtk.Box _brandButtons = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
    private readonly Gtk.ColorDialogButton _picker = Gtk.ColorDialogButton.New(Gtk.ColorDialog.New());
    private readonly Gtk.Entry _hex = Gtk.Entry.New();
    private readonly Gtk.Label _hexError = Ui.Label("");
    private readonly Gtk.Button _noColour;
    private readonly Gtk.Label _asSections;
    private readonly Gtk.Label _announce = Ui.Label("");
    private readonly Gtk.Box _entries = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
    private readonly Gtk.DropDown _addType;
    private readonly Gtk.Button _add;
    private readonly Gtk.Label _limit;
    private readonly Gtk.Box _previews = Gtk.Box.New(Gtk.Orientation.Vertical, 16);
    private readonly Gtk.Label _derivedFor = Ui.Label("", dim: true);
    private readonly Gtk.Box _history = Gtk.Box.New(Gtk.Orientation.Vertical, 0);
    private readonly Gtk.Label _status = Ui.Label("", dim: true);
    private readonly Gtk.Label _publishError = Ui.Label("");
    private readonly Gtk.Button _undo;
    private readonly Gtk.Button _publish;
    private readonly List<(Gtk.Label Snippet, string Id)> _snippets = new();
    private readonly List<Gtk.DrawingArea> _drawn = new();
    private string? _entriesKey;
    private string? _fieldsJson;
    private string? _previewKey;
    private string? _historyKey;
    private string? _themesKey;
    private string? _brandKey;
    private bool _syncing;
    private bool _pending;

    public DesignView(Localizer l, DesignViewModel vm, Gtk.Window window, Action<string> open)
    {
        _l = l;
        _vm = vm;
        _window = window;
        vm.Confirm = ConfirmKeys.For(window, l);
        vm.Open = open;

        var page = Ui.Page(16);
        _loading = Ui.Label(l["state.loading"], dim: true);
        page.Append(_loading);
        _failed.Append(Ui.Label(l["studio.design.loadFailed"]));
        var retry = Ui.Button(l["studio.design.retry"], () => _ = vm.LoadAsync(true));
        retry.SetHalign(Gtk.Align.Start);
        _failed.Append(retry);
        page.Append(_failed);

        // Without the entitlement: what the Upgrade page offers
        _upsell.Append(Ui.Heading(l["studio.design.upsellTitle"]));
        _upsell.Append(Ui.Label(l["studio.design.upsellBody"], dim: true));
        _upsellClosed = Ui.Label(l["studio.design.upsellClosed"], dim: true);
        _upsell.Append(_upsellClosed);
        _upsellAction = Ui.Button("", vm.OpenUpgrade, "suggested-action");
        _upsellAction.SetHalign(Gtk.Align.Start);
        _upsell.Append(_upsellAction);
        _upsell.SetSizeRequest(560, -1);
        _upsell.SetHalign(Gtk.Align.Start);
        page.Append(_upsell);

        page.Append(_ready);
        var head = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
        head.Append(Ui.Heading(l["studio.design.heading"]));
        head.Append(Ui.Label(l["studio.design.intro"], dim: true));
        _ready.Append(head);

        var conflictText = Ui.Label(l["studio.design.conflict"]);
        conflictText.SetHexpand(true);
        var conflictRow = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        conflictRow.Append(conflictText);
        conflictRow.Append(Ui.Button(l["studio.design.reload"], () => _ = vm.LoadAsync(true)));
        _conflict.Append(conflictRow);
        _ready.Append(_conflict);

        // "Your channel design is published", with Undo publish for ten seconds
        _publishedText.SetHexpand(true);
        var publishedRow = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        publishedRow.Append(_publishedText);
        _undoPublish = Ui.Button(l["studio.design.undoPublish"], () => _ = vm.UndoPublishAsync());
        publishedRow.Append(_undoPublish);
        publishedRow.Append(Ui.Button(l["studio.design.dismiss"], vm.DismissPublished, "flat"));
        _published.Append(publishedRow);
        _ready.Append(_published);

        var columns = Gtk.Box.New(Gtk.Orientation.Horizontal, 28);
        columns.SetHomogeneous(true);
        var start = Gtk.Box.New(Gtk.Orientation.Vertical, 24);
        var end = Gtk.Box.New(Gtk.Orientation.Vertical, 24);
        columns.Append(start);
        columns.Append(end);
        _ready.Append(columns);

        // Theme
        start.Append(Fieldset(l["studio.design.themeHeading"], l["studio.design.themeHelp"], _themes));

        // Light and dark
        var modes = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
        Gtk.CheckButton? firstMode = null;
        foreach (var (id, title, help) in new[] { ("both", "studio.design.modesBoth", "studio.design.modesBothHelp"), ("light", "studio.design.modesLight", null), ("dark", "studio.design.modesDark", null) })
        {
            var b = Option(title, help is null ? null : l[help], ref firstMode);
            b.OnToggled += (_, _) =>
            {
                if (!_syncing && b.GetActive()) vm.SetModes(id);
            };
            _modeButtons[id] = b;
            modes.Append(b);
        }

        start.Append(Fieldset(l["studio.design.modesHeading"], l["studio.design.modesHelp"], modes));

        // Theme colour: the brand kit's, a picked one, or a typed code
        var colour = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
        _brand.Append(Ui.Label(l["studio.design.colourFromBrand"]));
        _brandButtons.SetHalign(Gtk.Align.Start);
        _brand.Append(_brandButtons);
        colour.Append(_brand);
        var custom = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        _picker.SetSizeRequest(64, 40);
        Ui.Named(_picker, l["studio.design.colourPick"]);
        _picker.OnNotify += (_, e) =>
        {
            if (_syncing || e.Pspec.GetName() != "rgba") return;
            var c = _picker.GetRgba();
            vm.SetAccent(Hex(c.Red, c.Green, c.Blue));
        };
        custom.Append(Ui.LabelledAbove(l["studio.design.colourCustom"], _picker));
        _hex.SetMaxLength(7);
        _hex.SetWidthChars(9);
        _hex.SetPlaceholderText(DesignViewModel.HexExample);
        _hex.SetDirection(Gtk.TextDirection.Ltr);
        _hex.OnChanged += (_, _) =>
        {
            if (!_syncing) vm.TypeHex(_hex.GetText());
        };
        custom.Append(Ui.LabelledAbove(l["studio.design.colourHex"], _hex));
        _noColour = Ui.Button(l["studio.design.colourNone"], () => vm.SetAccent(null), "flat");
        _noColour.SetValign(Gtk.Align.End);
        custom.Append(_noColour);
        colour.Append(custom);
        _hexError.AddCssClass("error");
        colour.Append(_hexError);
        start.Append(Fieldset(l["studio.design.colourHeading"], l["studio.design.colourHelp"], colour));

        // Layout: the Home tab's entries
        var layout = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
        _asSections = Ui.Label(l["studio.design.layoutAsSections"], dim: true);
        layout.Append(_asSections);
        _announce.AddCssClass("dim-label");
        layout.Append(_announce);
        layout.Append(_entries);
        var add = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        _addType = Gtk.DropDown.NewFromStrings(PageBlocks.Types.Select(t => l[PageBlocks.NameKey(t)]).ToArray());
        _addType.OnNotify += (_, e) =>
        {
            if (!_syncing && e.Pspec.GetName() == "selected" && _addType.GetSelected() < PageBlocks.Types.Count) vm.AddingType = PageBlocks.Types[(int)_addType.GetSelected()];
        };
        add.Append(Ui.LabelledAbove(l["studio.design.layoutAddLabel"], _addType));
        _add = Ui.Button(l["studio.design.layoutAdd"], vm.AddBlock);
        _add.SetValign(Gtk.Align.End);
        add.Append(_add);
        layout.Append(add);
        _limit = Ui.Label(l.Format("studio.design.layoutLimit", PageBlocks.MaxLayout), dim: true);
        layout.Append(_limit);
        start.Append(Fieldset(l["studio.design.layoutHeading"], l["studio.design.layoutHelp"], layout));

        // Fonts
        var fonts = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
        Gtk.CheckButton? firstFont = null;
        foreach (var (id, title, help) in new[] { ("theme", "studio.design.fontTheme", null), ("kufi", "studio.design.fontKufi", "studio.design.fontKufiHelp"), ("naskh", "studio.design.fontNaskh", "studio.design.fontNaskhHelp") })
        {
            var b = Option(title, help is null ? null : l[help], ref firstFont);
            b.OnToggled += (_, _) =>
            {
                if (!_syncing && b.GetActive()) vm.SetFont(id);
            };
            _fontButtons[id] = b;
            fonts.Append(b);
        }

        start.Append(Fieldset(l["studio.design.fontHeading"], null, fonts));
        start.Append(Ui.Label(l["studio.design.accessibilityNote"], dim: true));

        // Preview and History
        var preview = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
        preview.Append(Ui.Heading(l["studio.design.previewHeading"]));
        preview.Append(_previews);
        preview.Append(_derivedFor);
        end.Append(preview);
        var history = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
        history.Append(Ui.Heading(l["studio.design.historyHeading"]));
        _history.AddCssClass("card");
        history.Append(_history);
        end.Append(history);

        var scroll = Gtk.ScrolledWindow.New();
        scroll.SetPolicy(Gtk.PolicyType.Never, Gtk.PolicyType.Automatic);
        scroll.SetVexpand(true);
        scroll.SetChild(page);

        // The bar: status, Undo and Publish
        var bar = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        bar.AddCssClass("toolbar");
        bar.SetMarginStart(20);
        bar.SetMarginEnd(20);
        bar.SetMarginTop(8);
        bar.SetMarginBottom(8);
        var statusBox = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
        statusBox.SetHexpand(true);
        Ui.Say(_status, l["studio.design.statusLabel"]);
        statusBox.Append(_status);
        _publishError.AddCssClass("error");
        statusBox.Append(_publishError);
        bar.Append(statusBox);
        _undo = Ui.Button(l["studio.design.undo"], vm.Undo, "flat");
        _undo.SetTooltipText(l["studio.design.undoChange"]);
        Ui.Say(_undo, l["studio.design.undoChange"]);
        bar.Append(_undo);
        _publish = Ui.Button(l["studio.design.publish"], () => _ = vm.PublishAsync(), "suggested-action");
        bar.Append(_publish);
        _bar = bar;

        Root = Gtk.Box.New(Gtk.Orientation.Vertical, 0);
        Root.Append(scroll);
        Root.Append(Gtk.Separator.New(Gtk.Orientation.Horizontal));
        Root.Append(bar);

        // Ctrl+Z outside text fields (a text field keeps its own undo)
        var keys = Gtk.EventControllerKey.New();
        keys.SetPropagationPhase(Gtk.PropagationPhase.Capture);
        keys.OnKeyPressed += (_, a) =>
        {
            if ((a.State & Gdk.ModifierType.ControlMask) == 0 || (a.State & Gdk.ModifierType.ShiftMask) != 0) return false;
            if (a.Keyval != Gdk.Constants.KEY_z && a.Keyval != Gdk.Constants.KEY_Z) return false;
            if (_window.GetFocus() is Gtk.Text or Gtk.TextView) return false;
            vm.Undo();
            return true;
        };
        Root.AddController(keys);

        vm.PropertyChanged += (_, _) => Schedule();
        Render();
    }

    private readonly Gtk.Box _bar;

    public Gtk.Box Root { get; }

    public DesignViewModel Vm => _vm;

#if DEMO_HOOKS
    /// <summary>
    /// Review frames: design (the draft and its preview), design-block (a hero's fields open), design-colour (a colour
    /// that is adjusted for readability), design-published (Undo publish offered), design-restore (Restore asks first),
    /// design-conflict (another window changed it), design-upsell (without the entitlement).
    /// </summary>
    public async Task<bool> RunSceneAsync(string scene, DemoStudioDesign demo)
    {
        if (scene == "design-upsell")
        {
            demo.Entitled = false;
            _vm.IsShown = true;
            await _vm.LoadAsync(true);
            Render();
            return _vm.Load == DesignLoad.Ready && !_vm.Entitled;
        }

        _vm.IsShown = true;
        if (!await LayoutScenes.UntilAsync(() => _vm.Load == DesignLoad.Ready && _vm.Sections != null)) return false;
        var ok = await DesignScenes.RunAsync(_vm, demo, scene);
        Render();
        return ok;
    }
#endif

    private static Gtk.Widget Fieldset(string heading, string? help, Gtk.Widget body)
    {
        var box = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        box.Append(Ui.Heading(heading));
        if (help != null) box.Append(Ui.Label(help, dim: true));
        box.Append(body);
        return box;
    }

    /// <summary>A radio option card: its title, and a line of help under it.</summary>
    private Gtk.CheckButton Option(string titleKey, string? help, ref Gtk.CheckButton? first, string? title = null)
    {
        var b = Gtk.CheckButton.New();
        var text = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
        text.Append(Ui.Label(title ?? _l[titleKey]));
        if (help != null) text.Append(Ui.Label(help, dim: true));
        b.SetChild(text);
        b.AddCssClass("card");
        b.AddCssClass("aun-pad");
        if (first == null) first = b;
        else b.SetGroup(first);
        return b;
    }

    private static string Hex(double r, double g, double b)
    {
        static string Part(double c) => ((int)Math.Round(Math.Clamp(c, 0, 1) * 255)).ToString("x2", System.Globalization.CultureInfo.InvariantCulture);
        return "#" + Part(r) + Part(g) + Part(b);
    }

    private static (double R, double G, double B) Rgb(string hex) =>
        (Convert.ToInt32(hex.Substring(1, 2), 16) / 255.0, Convert.ToInt32(hex.Substring(3, 2), 16) / 255.0, Convert.ToInt32(hex.Substring(5, 2), 16) / 255.0);

    /// <summary>One render for a burst of changes.</summary>
    private void Schedule()
    {
        if (_pending) return;
        _pending = true;
        GLib.Functions.TimeoutAdd(0, 0, () =>
        {
            _pending = false;
            Render();
            return false;
        });
    }

    private void Render()
    {
        _syncing = true;
        try
        {
            _loading.SetVisible(_vm.Load == DesignLoad.Loading);
            _failed.SetVisible(_vm.Load == DesignLoad.Error);
            var ready = _vm.Load == DesignLoad.Ready && _vm.Draft != null;
            _upsell.SetVisible(ready && !_vm.Entitled);
            _ready.SetVisible(ready && _vm.Entitled);
            _bar.SetVisible(ready && _vm.Entitled);
            _upsellClosed.SetVisible(_vm.UpgradeUrl == null);
            _upsellAction.SetVisible(_vm.UpgradeUrl != null);
            _upsellAction.SetLabel(_l[_vm.UpgradeKey]);
            if (!ready || !_vm.Entitled || _vm.Draft is not { } draft) return;

            _conflict.SetVisible(_vm.SaveState == DesignSave.Conflict);
            _published.SetVisible(_vm.ShowPublished);
            _publishedText.SetText(_vm.UndoFailed ? _l["studio.design.undoFailed"] : _l["studio.design.published"]);
            _undoPublish.SetVisible(_vm.UndoVersion != null);
            _undoPublish.SetSensitive(!_vm.UndoBusy);
            _undoPublish.SetLabel(_vm.UndoBusy ? _l["studio.design.undoing"] : _l["studio.design.undoPublish"]);

            RenderThemes(draft);
            foreach (var (id, b) in _modeButtons) b.SetActive(draft.Modes == id);
            foreach (var (id, b) in _fontButtons) b.SetActive(draft.Font == id);
            RenderColour(draft);
            RenderLayout(draft);
            RenderPreview();
            RenderHistory();

            _status.SetText(_vm.Status);
            Ui.Status(_publishError, _vm.PublishErrorKey is { } e ? _l[e] : null);
            _undo.SetSensitive(_vm.CanUndo);
            _publish.SetSensitive(_vm.CanPublish);
            _publish.SetLabel(_vm.IsPublishing ? _l["studio.design.publishing"] : _l["studio.design.publish"]);
        }
        finally
        {
            _syncing = false;
        }
    }

    private void RenderThemes(ChannelDesign draft)
    {
        var key = string.Join("|", _vm.Themes.Select(t => t.Ref));
        if (key != _themesKey)
        {
            _themesKey = key;
            Ui.Clear(_themes);
            _themeButtons.Clear();
            Gtk.CheckButton? first = null;
            void Add(string id, string? themeRef, string title, string? help)
            {
                var b = Option("", help, ref first, title);
                b.OnToggled += (_, _) =>
                {
                    if (!_syncing && b.GetActive()) _vm.SetTheme(themeRef);
                };
                _themeButtons[id] = b;
                _themes.Append(b);
            }

            Add("", null, _l["studio.design.themePlatform"], _l["studio.design.themePlatformHelp"]);
            foreach (var t in _vm.Themes) Add(t.Ref, t.Ref, t.NameIn(_l.Language), t.BuiltIn ? null : _l["studio.design.themeInstalled"]);
        }

        foreach (var (id, b) in _themeButtons) b.SetActive((draft.ThemeRef ?? "") == id);
    }

    private void RenderColour(ChannelDesign draft)
    {
        var brand = string.Join("|", _vm.BrandColors.Select(b => b.Color)) + "|" + draft.Accent;
        if (brand != _brandKey)
        {
            _brandKey = brand;
            Ui.Clear(_brandButtons);
            foreach (var (key, color) in _vm.BrandColors)
            {
                var swatch = Gtk.DrawingArea.New();
                swatch.SetContentWidth(20);
                swatch.SetContentHeight(20);
                var rgb = Rgb(color);
                swatch.SetDrawFunc((_, cr, w, h) =>
                {
                    cr.Arc(w / 2.0, h / 2.0, Math.Min(w, h) / 2.0 - 1, 0, 2 * Math.PI);
                    cr.SetSourceRgb(rgb.R, rgb.G, rgb.B);
                    cr.FillPreserve();
                    cr.SetSourceRgba(0.5, 0.5, 0.5, 0.6);
                    cr.LineWidth = 1;
                    cr.Stroke();
                });
                var content = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
                content.Append(swatch);
                content.Append(Gtk.Label.New(_l[key]));
                var b = Gtk.ToggleButton.New();
                b.SetChild(content);
                b.SetActive(draft.Accent == color);
                b.OnClicked += (_, _) => _vm.SetAccent(color);
                _brandButtons.Append(b);
            }
        }

        _brand.SetVisible(_vm.BrandColors.Count > 0);
        if (_hex.GetText() != _vm.HexInput) _hex.SetText(_vm.HexInput);
        var pick = Rgb(_vm.PickerColor);
        var current = _picker.GetRgba();
        if (Hex(current.Red, current.Green, current.Blue) != _vm.PickerColor.ToLowerInvariant())
        {
            var rgba = new Gdk.RGBA { Red = (float)pick.R, Green = (float)pick.G, Blue = (float)pick.B, Alpha = 1 };
            _picker.SetRgba(rgba);
        }

        Ui.Status(_hexError, _vm.HexError ? _l.Format("studio.design.colourHexInvalid", DesignViewModel.HexExample) : null);
        if (_vm.HexError) _hex.AddCssClass("error");
        else _hex.RemoveCssClass("error");
        _noColour.SetSensitive(draft.Accent != null);
    }

    // ---------------------------------------------------------------- layout

    private void RenderLayout(ChannelDesign draft)
    {
        var entries = _vm.Entries;
        _asSections.SetVisible(draft.Layout == null);
        Ui.Status(_announce, _vm.Announcement.Length > 0 ? _vm.Announcement : null);
        _addType.SetSelected((uint)Math.Max(0, PageBlocks.Types.ToList().IndexOf(_vm.AddingType)));
        _add.SetSensitive(!_vm.LayoutFull);
        _addType.SetSensitive(!_vm.LayoutFull);
        _limit.SetVisible(_vm.LayoutFull);

        var open = entries.FirstOrDefault(e => PageBlocks.EntryId(e) == _vm.OpenEntry);
        var openJson = open == null ? null : PageBlocks.BlockOf(open)?.ToJsonString();
        var key = string.Join("|", entries.Select(e => PageBlocks.EntryId(e) + ":" + _vm.EntryName(e))) + "#" + _vm.OpenEntry;
        if (key == _entriesKey && openJson == _fieldsJson)
        {
            // Typing: only the lines under the names change
            foreach (var (label, id) in _snippets)
            {
                if (entries.FirstOrDefault(e => PageBlocks.EntryId(e) == id) is { } e) label.SetText(Line(e));
            }

            return;
        }

        _entriesKey = key;
        _fieldsJson = openJson;
        Ui.Clear(_entries);
        _snippets.Clear();
        for (var i = 0; i < entries.Count; i++) _entries.Append(Entry(i, entries[i], entries.Count));
    }

    private string Line(JsonObject entry) =>
        PageBlocks.BlockOf(entry) is { } block
            ? (PageBlocks.IsComplete(block) ? PageBlocks.Snippet(block) : _l["studio.design.layoutIncomplete"])
            : _l["studio.design.layoutSectionHelp"];

    private Gtk.Widget Entry(int index, JsonObject entry, int total)
    {
        var id = PageBlocks.EntryId(entry);
        var name = _vm.EntryName(entry);
        var card = Ui.Card(8);
        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 4);
        var text = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
        text.SetHexpand(true);
        var title = Ui.Label(name);
        title.SetEllipsize(Pango.EllipsizeMode.End);
        text.Append(title);
        var snippet = Ui.Label(Line(entry), dim: true);
        snippet.SetEllipsize(Pango.EllipsizeMode.End);
        text.Append(snippet);
        _snippets.Add((snippet, id));
        row.Append(text);

        Gtk.Button Icon(string icon, string label, Action click, bool enabled = true)
        {
            var b = Gtk.Button.NewFromIconName(icon);
            b.AddCssClass("flat");
            b.SetTooltipText(label);
            Ui.Say(b, label);
            b.SetSensitive(enabled);
            b.OnClicked += (_, _) => click();
            row.Append(b);
            return b;
        }

        Icon("aun-go-up-symbolic", _l["studio.design.layoutMoveUp"], () => _vm.Move(index, index - 1), index > 0);
        Icon("aun-go-down-symbolic", _l["studio.design.layoutMoveDown"], () => _vm.Move(index, index + 1), index < total - 1);
        var block = PageBlocks.BlockOf(entry);
        if (block != null)
        {
            var edit = Icon("aun-document-edit-symbolic", _l["studio.design.layoutEdit"], () => _vm.ToggleOpen(id));
            if (_vm.OpenEntry == id) edit.AddCssClass("accent");
            Icon("aun-edit-copy-symbolic", _l["studio.design.layoutDuplicate"], () => _vm.Duplicate(index), !_vm.LayoutFull);
            Icon("aun-user-trash-symbolic", _l["studio.design.layoutRemove"], () => _vm.Remove(index));
        }

        card.Append(row);

        // Alt+↑/↓ moves the entry
        var keys = Gtk.EventControllerKey.New();
        keys.OnKeyPressed += (_, a) =>
        {
            if ((a.State & Gdk.ModifierType.AltMask) == 0) return false;
            if (a.Keyval == Gdk.Constants.KEY_Up) _vm.Move(index, index - 1);
            else if (a.Keyval == Gdk.Constants.KEY_Down) _vm.Move(index, index + 1);
            else return false;
            return true;
        };
        card.AddController(keys);

        if (block != null && _vm.OpenEntry == id)
        {
            card.Append(Gtk.Separator.New(Gtk.Orientation.Horizontal));
            var fields = new BlockFields(_l, _vm, index, json => _fieldsJson = json);
            card.Append(fields.Build(block));
            var done = Ui.Button(_l["studio.design.layoutDone"], () => _vm.ToggleOpen(id), "flat");
            done.SetHalign(Gtk.Align.End);
            card.Append(done);
        }

        return card;
    }

    // ---------------------------------------------------------------- preview and history

    private void RenderPreview()
    {
        var preview = _vm.Preview;
        var key = preview == null ? "none" : string.Join("|", preview.Modes.Select(m => m.Mode + m.Tokens + m.Clamped + m.FellBack)) + _vm.Draft?.Font + _vm.ChannelName + string.Join(",", _vm.Entries.Take(6).Select(_vm.EntryName));
        Ui.Status(_derivedFor, preview?.DerivedFor is { } theme ? _l.Format("studio.design.derivedFor", theme) : null);
        if (key == _previewKey) return;
        _previewKey = key;
        Ui.Clear(_previews);
        _drawn.Clear();
        if (preview == null)
        {
            var placeholder = Ui.Card(8);
            placeholder.SetSizeRequest(-1, 192);
            _previews.Append(placeholder);
            return;
        }

        var home = _vm.Entries.Take(6).Select(_vm.EntryName).ToList();
        var font = _vm.PreviewFont(_vm.Draft?.Font ?? "theme");
        foreach (var mode in preview.Modes) _previews.Append(ModeCard(mode, home, font));
    }

    private Gtk.Widget ModeCard(ModePreview mode, IReadOnlyList<string> home, string? font)
    {
        var box = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        box.Append(Ui.Label(mode.Mode == "light" ? _l["studio.design.previewLight"] : _l["studio.design.previewDark"]));
        var area = Gtk.DrawingArea.New();
        area.SetContentHeight(64 + 16 + 44 + 34 + 30 + (home.Count * 30) + 12);
        area.SetHexpand(true);
        area.SetDrawFunc((_, cr, w, h) => DrawMode(area, cr, w, h, mode, home, font));
        area.SetTooltipText(mode.Mode == "light" ? _l["studio.design.previewLight"] : _l["studio.design.previewDark"]);
        _drawn.Add(area);
        box.Append(area);

        if (mode.FellBack) box.Append(Ui.Label(_l["studio.design.fellBack"], dim: true));
        else if (mode.Clamped) box.Append(Ui.Label(_l["studio.design.adjusted"] + ". " + _l["studio.design.adjustedHelp"], dim: true));

        var list = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
        list.Append(Ui.Label(_l["studio.design.contrastHelp"], dim: true));
        foreach (var check in mode.Checks)
        {
            var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
            var chip = Gtk.DrawingArea.New();
            chip.SetContentWidth(40);
            chip.SetContentHeight(24);
            var c = check;
            chip.SetDrawFunc((_, cr, w, h) => DrawChip(chip, cr, w, h, mode, c));
            row.Append(chip);
            var pair = Ui.Label(_l.LineStart + check.Fg + " / " + check.Bg);
            pair.SetHexpand(true);
            pair.SetEllipsize(Pango.EllipsizeMode.End);
            pair.SetDirection(Gtk.TextDirection.Ltr);
            pair.SetXalign(_l.IsRtl ? 1 : 0);
            row.Append(pair);
            row.Append(Ui.Label(_l.Format("studio.design.contrastRatio", _vm.Ratio(check.Ratio), _vm.Ratio(check.Min)), dim: true));
            var pass = Gtk.Image.NewFromIconName("aun-object-select-symbolic");
            pass.SetTooltipText(_l["studio.design.contrastPass"]);
            Ui.Say(pass, _l["studio.design.contrastPass"]);
            pass.AddCssClass("success");
            row.Append(pass);
            list.Append(row);
        }

        box.Append(new Disclosure(_l, _l["studio.design.contrastHeading"], list).Root);
        return box;
    }

    private string Fg(ModePreview mode, string role) => role switch
    {
        "primary" => mode.Tokens.Primary,
        "onPrimary" => mode.Tokens.OnPrimary,
        "link" => mode.Tokens.Link,
        "accent" => mode.Tokens.Accent,
        "focusRing" => mode.Tokens.FocusRing,
        "tabs.indicator" => mode.Tokens.Indicator,
        _ => mode.Colors.Roles.GetValueOrDefault(role) ?? mode.Colors.Roles["textPrimary"],
    };

    private void DrawChip(Gtk.DrawingArea area, Cairo.Context cr, int w, int h, ModePreview mode, ContrastCheck check)
    {
        var bg = Rgb(mode.Colors.Roles.GetValueOrDefault(check.Bg) ?? (check.Bg == "primary" ? mode.Tokens.Primary : mode.Colors.Roles["surface"]));
        RoundRect(cr, 0.5, 0.5, w - 1, h - 1, 4);
        cr.SetSourceRgb(bg.R, bg.G, bg.B);
        cr.FillPreserve();
        var outline = Rgb(mode.Colors.Roles["outline"]);
        cr.SetSourceRgb(outline.R, outline.G, outline.B);
        cr.LineWidth = 1;
        cr.Stroke();
        var fg = Rgb(Fg(mode, check.Fg));
        var layout = area.CreatePangoLayout("Aa");
        layout.SetFontDescription(Pango.FontDescription.FromString("Sans Bold 8"));
        layout.GetPixelSize(out var tw, out var th);
        cr.SetSourceRgb(fg.R, fg.G, fg.B);
        cr.MoveTo((w - tw) / 2.0, (h - th) / 2.0);
        PangoCairo.Functions.ShowLayout(cr, layout);
    }

    /// <summary>The channel page in one mode: hero, name and Subscribe, tabs, a link, and the Home tab's first entries.</summary>
    private void DrawMode(Gtk.DrawingArea area, Cairo.Context cr, int w, int h, ModePreview mode, IReadOnlyList<string> home, string? font)
    {
        var rtl = _l.IsRtl;
        var r = mode.Colors.Roles;
        void Set(string hex)
        {
            var c = Rgb(hex);
            cr.SetSourceRgb(c.R, c.G, c.B);
        }

        Pango.Layout Text(string text, int size, bool bold = false, int width = -1)
        {
            var layout = area.CreatePangoLayout(text);
            layout.SetFontDescription(Pango.FontDescription.FromString((font ?? "Sans") + (bold ? " Bold " : " ") + size));
            if (width > 0)
            {
                layout.SetWidth(width * Pango.Constants.SCALE);
                layout.SetEllipsize(Pango.EllipsizeMode.End);
            }

            return layout;
        }

        double X(double x, double width) => rtl ? w - x - width : x;

        cr.Save();
        RoundRect(cr, 0.5, 0.5, w - 1, h - 1, 12);
        cr.Clip();
        Set(r["background"]);
        cr.Paint();

        // Hero band, edged with the indicator
        using (var hero = new Cairo.LinearGradient(0, 0, w, 64))
        {
            var a = Rgb(r["heroStart"]);
            var b = Rgb(r["heroEnd"]);
            hero.AddColorStopRgb(0, a.R, a.G, a.B);
            hero.AddColorStopRgb(1, b.R, b.G, b.B);
            cr.Rectangle(0, 0, w, 64);
            cr.SetSource(hero);
            cr.Fill();
        }

        Set(mode.Tokens.Indicator);
        cr.Rectangle(0, 61, w, 3);
        cr.Fill();
        Set(r["surface"]);
        cr.Rectangle(0, 64, w, h - 64);
        cr.Fill();

        // Name and Subscribe
        var y = 80.0;
        var subscribe = Text(_l["studio.design.previewSubscribe"], 10, bold: true);
        subscribe.GetPixelSize(out var sw, out var sh);
        var pillW = sw + 32.0;
        var pillH = 34.0;
        Set(mode.Tokens.Primary);
        RoundRect(cr, X(w - 16 - pillW, pillW), y, pillW, pillH, pillH / 2);
        cr.Fill();
        Set(mode.Tokens.OnPrimary);
        cr.MoveTo(X(w - 16 - pillW, pillW) + 16, y + ((pillH - sh) / 2));
        PangoCairo.Functions.ShowLayout(cr, subscribe);
        var name = Text(_vm.ChannelName, 11, bold: true, width: (int)Math.Max(40, w - pillW - 48));
        name.GetPixelSize(out var nw, out var nh);
        Set(r["textPrimary"]);
        cr.MoveTo(X(16, nw), y + ((pillH - nh) / 2));
        PangoCairo.Functions.ShowLayout(cr, name);

        // Tabs: Home in the link colour over the indicator
        y += pillH + 12;
        var x = 16.0;
        var first = true;
        foreach (var key in new[] { "studio.design.previewTabHome", "studio.design.previewTabVideos", "studio.design.previewTabAbout" })
        {
            var tab = Text(_l[key], 9, bold: first);
            tab.GetPixelSize(out var tw, out var th);
            Set(first ? mode.Tokens.Link : r["textSecondary"]);
            cr.MoveTo(X(x, tw), y);
            PangoCairo.Functions.ShowLayout(cr, tab);
            if (first)
            {
                Set(mode.Tokens.Indicator);
                cr.Rectangle(X(x, tw), y + th + 6, tw, 2);
                cr.Fill();
            }

            x += tw + 18;
            first = false;
        }

        Set(r["divider"]);
        cr.Rectangle(16, y + 26 + 2, w - 32, 1);
        cr.Fill();

        // A link
        y += 40;
        var link = Text(_l["studio.design.previewLink"], 9);
        link.GetPixelSize(out var lw, out var lh);
        Set(mode.Tokens.Link);
        cr.MoveTo(X(16, lw), y);
        PangoCairo.Functions.ShowLayout(cr, link);
        cr.Rectangle(X(16, lw), y + lh, lw, 1);
        cr.Fill();

        // The Home tab's first entries
        y += lh + 12;
        foreach (var entry in home)
        {
            var bg = r.GetValueOrDefault("surfaceRaised") ?? r["background"];
            RoundRect(cr, 16.5, y + 0.5, w - 33, 24, 6);
            Set(bg);
            cr.FillPreserve();
            Set(r["divider"]);
            cr.LineWidth = 1;
            cr.Stroke();
            var t = Text(entry, 8, width: w - 56);
            t.GetPixelSize(out var ew, out var eh);
            Set(r["textSecondary"]);
            cr.MoveTo(X(28, ew), y + ((24 - eh) / 2.0));
            PangoCairo.Functions.ShowLayout(cr, t);
            y += 30;
        }

        cr.Restore();
        RoundRect(cr, 0.5, 0.5, w - 1, h - 1, 12);
        Set(r["outline"]);
        cr.LineWidth = 1;
        cr.Stroke();
    }

    private static void RoundRect(Cairo.Context cr, double x, double y, double w, double h, double r)
    {
        r = Math.Min(r, Math.Min(w, h) / 2);
        cr.NewSubPath();
        cr.Arc(x + w - r, y + r, r, -Math.PI / 2, 0);
        cr.Arc(x + w - r, y + h - r, r, 0, Math.PI / 2);
        cr.Arc(x + r, y + h - r, r, Math.PI / 2, Math.PI);
        cr.Arc(x + r, y + r, r, Math.PI, 3 * Math.PI / 2);
        cr.ClosePath();
    }

    private void RenderHistory()
    {
        var view = _vm.View!;
        var key = string.Join("|", view.History.Select(h => h.Version)) + "#" + view.PublishedVersion + _vm.IsPublishing;
        if (key == _historyKey) return;
        _historyKey = key;
        Ui.Clear(_history);
        if (view.History.Count == 0)
        {
            var empty = Ui.Label(_l["studio.design.historyEmpty"], dim: true);
            empty.SetMarginStart(12);
            empty.SetMarginEnd(12);
            empty.SetMarginTop(10);
            empty.SetMarginBottom(10);
            _history.Append(empty);
            return;
        }

        var firstRow = true;
        foreach (var h in view.History)
        {
            if (!firstRow) _history.Append(Gtk.Separator.New(Gtk.Orientation.Horizontal));
            firstRow = false;
            var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
            row.SetMarginStart(12);
            row.SetMarginEnd(12);
            row.SetMarginTop(6);
            row.SetMarginBottom(6);
            var text = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
            text.SetHexpand(true);
            text.Append(Ui.Label(_l.Format("studio.design.historyVersion", h.Version)));
            text.Append(Ui.Label(_l.DateTime(h.PublishedAt), dim: true));
            row.Append(text);
            if (h.Version == view.PublishedVersion)
            {
                var live = Ui.Label(_l["studio.design.historyCurrent"], dim: true);
                live.SetValign(Gtk.Align.Center);
                row.Append(live);
            }
            else
            {
                var version = h.Version;
                var restore = Ui.Button(_l["studio.design.restore"], () => _ = _vm.RestoreAsync(version));
                restore.SetSensitive(!_vm.IsPublishing);
                Ui.Say(restore, _l["studio.design.restore"] + " " + _l.Format("studio.design.historyVersion", version));
                row.Append(restore);
            }

            _history.Append(row);
        }
    }
}

/// <summary>A layout block's fields (web BlockFields, FeaturedFields and StyleFields): every edit goes to the view model.</summary>
internal sealed class BlockFields
{
    private readonly Localizer _l;
    private readonly DesignViewModel _vm;
    private readonly int _index;
    private readonly Action<string> _edited;
    private JsonObject _block = new();

    public BlockFields(Localizer l, DesignViewModel vm, int index, Action<string> edited)
    {
        _l = l;
        _vm = vm;
        _index = index;
        _edited = edited;
    }

    /// <summary>Applies an edit to a copy of the block; <paramref name="field"/> names a text field (one undo step while typing).</summary>
    private void Edit(Action<JsonObject> change, string? field = null)
    {
        var next = (JsonObject)_block.DeepClone();
        change(next);
        _block = next;
        _edited(next.ToJsonString());
        _vm.UpdateBlock(_index, next, field);
    }

    public Gtk.Widget Build(JsonObject block)
    {
        _block = (JsonObject)block.DeepClone();
        var box = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
        var type = PageBlocks.Str(block, "type");
        switch (type)
        {
            case "hero":
                box.Append(Text("studio.design.fieldEyebrow", "eyebrow", 80));
                box.Append(Text("studio.design.fieldTitle", "title", 300));
                box.Append(Text("studio.design.fieldSubtitle", "subtitle", 600, multiline: true));
                box.Append(Choice("studio.design.fieldBackground", PageBlocks.Str(block, "background") == "plain" ? "plain" : "gradient",
                    new[] { ("gradient", "studio.design.fieldBackgroundGradient"), ("plain", "studio.design.fieldBackgroundPlain") }, v => Edit(b => b["background"] = v)));
                box.Append(Items("buttons", "studio.design.fieldButtons", PageBlocks.MaxHeroButtons,
                    () => new JsonObject { ["label"] = "", ["url"] = "", ["variant"] = PageBlocks.Items(_block, "buttons").Count > 0 ? "secondary" : "primary" },
                    (item, n) => new[] { ItemText(item, n, "buttons", "label", "studio.design.fieldLabel", 80), ItemText(item, n, "buttons", "url", "studio.design.fieldUrl", 2048, url: true) }));
                break;
            case "markdown":
                box.Append(Text("studio.design.fieldText", "text", 20000, multiline: true, help: "studio.design.fieldTextHelp"));
                break;
            case "cardgrid":
                box.Append(Text("studio.design.fieldHeading", "heading", 300));
                box.Append(Text("studio.design.fieldIntro", "intro", 600, multiline: true));
                box.Append(Items("items", "studio.design.block.cardgrid", PageBlocks.MaxCardItems,
                    () => new JsonObject { ["media_id"] = null, ["alt"] = "", ["title"] = "", ["text"] = "", ["label"] = "", ["url"] = "" },
                    (item, n) => new[]
                    {
                        ItemText(item, n, "items", "title", "studio.design.fieldCardTitle", 300),
                        ItemText(item, n, "items", "text", "studio.design.fieldText", 600, multiline: true),
                        ItemText(item, n, "items", "label", "studio.design.fieldLabel", 80),
                        ItemText(item, n, "items", "url", "studio.design.fieldUrl", 2048, url: true),
                    }));
                break;
            case "cta":
                box.Append(Text("studio.design.fieldHeading", "heading", 300));
                box.Append(Text("studio.design.fieldText", "text", 600, multiline: true));
                box.Append(Text("studio.design.fieldLabel", "label", 80));
                box.Append(Text("studio.design.fieldUrl", "url", 2048, url: true));
                break;
            case "quote":
                box.Append(Choice("studio.design.fieldKind", PageBlocks.Str(block, "variant"),
                    new[] { ("quote", "studio.design.fieldVariantQuote"), ("callout", "studio.design.fieldVariantCallout") }, v => Edit(b => b["variant"] = v)));
                box.Append(Text("studio.design.fieldText", "text", 2000, multiline: true));
                box.Append(Text("studio.design.fieldCite", "cite", 300));
                break;
            case "faq":
                box.Append(Text("studio.design.fieldHeading", "heading", 300));
                box.Append(Items("items", "studio.design.block.faq", PageBlocks.MaxFaq, () => new JsonObject { ["q"] = "", ["a"] = "" },
                    (item, n) => new[] { ItemText(item, n, "items", "q", "studio.design.fieldQuestion", 300), ItemText(item, n, "items", "a", "studio.design.fieldAnswer", 3000, multiline: true) }));
                break;
            case "stats":
                box.Append(Text("studio.design.fieldHeading", "heading", 300));
                box.Append(Items("items", "studio.design.block.stats", PageBlocks.MaxStats, () => new JsonObject { ["value"] = "", ["label"] = "", ["text"] = "", ["icon"] = "" },
                    (item, n) => new[]
                    {
                        ItemText(item, n, "items", "value", "studio.design.fieldValue", 24),
                        ItemText(item, n, "items", "label", "studio.design.fieldStatLabel", 80),
                        ItemText(item, n, "items", "text", "studio.design.fieldText", 600, multiline: true),
                    }));
                break;
            case "video":
                Featured(box, block);
                break;
            case "divider":
                box.Append(Choice("studio.design.fieldDividerKind", PageBlocks.Str(block, "style_kind"),
                    new[] { ("line", "studio.design.fieldDividerLine"), ("space", "studio.design.fieldDividerSpace") }, v => Edit(b => b["style_kind"] = v)));
                break;
        }

        box.Append(Style(block));
        return box;
    }

    private Gtk.Widget Field(string labelKey, Gtk.Widget control, Gtk.Label? help = null, Gtk.Label? error = null)
    {
        var box = Ui.LabelledAbove(_l[labelKey], control);
        if (help != null) box.Append(help);
        if (error != null) box.Append(error);
        return box;
    }

    /// <summary>A text field of the block; links are checked for https://.</summary>
    private Gtk.Widget Text(string labelKey, string key, int max, bool multiline = false, string? help = null, bool url = false) =>
        TextControl(labelKey, PageBlocks.Str(_block, key), max, multiline, help, url, (value, b) => b[key] = url ? value.Trim() : value, key);

    private Gtk.Widget ItemText(JsonObject item, int n, string list, string key, string labelKey, int max, bool multiline = false, bool url = false) =>
        TextControl(labelKey, PageBlocks.Str(item, key), max, multiline, null, url, (value, b) =>
        {
            if (b[list] is JsonArray items && n < items.Count && items[n] is JsonObject it) it[key] = url ? value.Trim() : value;
        }, list + ":" + n + ":" + key);

    private Gtk.Widget TextControl(string labelKey, string value, int max, bool multiline, string? help, bool url, Action<string, JsonObject> set, string field)
    {
        var error = Ui.Label("");
        error.AddCssClass("error");
        Ui.Status(error, null);
        void Check(string v)
        {
            if (!url) return;
            Ui.Status(error, PageBlocks.HttpsOk(v.Trim()) ? null : _l["studio.design.fieldUrlInvalid"]);
        }

        Check(value);
        Gtk.Label? helpLabel = help == null ? null : Ui.Label(_l[help], dim: true);
        if (multiline)
        {
            var view = Gtk.TextView.New();
            view.SetWrapMode(Gtk.WrapMode.WordChar);
            view.SetAcceptsTab(false);
            view.SetSizeRequest(-1, 84);
            view.AddCssClass("card");
            view.SetTopMargin(6);
            view.SetBottomMargin(6);
            view.SetLeftMargin(8);
            view.SetRightMargin(8);
            var buffer = view.GetBuffer();
            buffer.SetText(value, -1);
            buffer.OnChanged += (_, _) =>
            {
                buffer.GetBounds(out var s, out var e);
                var text = buffer.GetText(s, e, false);
                if (text.Length > max) text = text.Substring(0, max);
                Edit(b => set(text, b), field);
            };
            return Field(labelKey, view, helpLabel, error);
        }

        var entry = Gtk.Entry.New();
        entry.SetText(value);
        entry.SetMaxLength(max);
        if (url) Ui.SetTextDirection(entry, false);
        entry.OnChanged += (_, _) =>
        {
            var text = entry.GetText();
            Check(text);
            Edit(b => set(text, b), field);
        };
        return Field(labelKey, entry, helpLabel, error);
    }

    private Gtk.Widget Choice(string labelKey, string value, (string Value, string Key)[] options, Action<string> set)
    {
        var drop = Gtk.DropDown.NewFromStrings(options.Select(o => _l[o.Key]).ToArray());
        drop.SetSelected((uint)Math.Max(0, Array.FindIndex(options, o => o.Value == value)));
        drop.OnNotify += (_, e) =>
        {
            if (e.Pspec.GetName() == "selected" && drop.GetSelected() < options.Length) set(options[drop.GetSelected()].Value);
        };
        return Field(labelKey, drop);
    }

    /// <summary>A list of small items (buttons, cards, questions, highlights): add, edit, remove.</summary>
    private Gtk.Widget Items(string list, string labelKey, int max, Func<JsonObject> empty, Func<JsonObject, int, Gtk.Widget[]> render)
    {
        var box = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        box.Append(Ui.Label(_l[labelKey]));
        var items = PageBlocks.Items(_block, list).OfType<JsonObject>().ToList();
        for (var n = 0; n < items.Count; n++)
        {
            var group = Ui.Card(8);
            Ui.Say(group, _l.Format("studio.design.itemNumber", n + 1));
            foreach (var w in render(items[n], n)) group.Append(w);
            var at = n;
            var remove = Ui.Button(_l["studio.design.removeItem"], () => Edit(b =>
            {
                if (b[list] is JsonArray a && at < a.Count) a.RemoveAt(at);
            }), "flat");
            remove.SetHalign(Gtk.Align.Start);
            group.Append(remove);
            box.Append(group);
        }

        if (items.Count < max)
        {
            var add = Ui.Button(_l["studio.design.addItem"], () => Edit(b =>
            {
                if (b[list] is not JsonArray a) b[list] = a = new JsonArray();
                a.Add(empty());
            }));
            add.SetHalign(Gtk.Align.Start);
            box.Append(add);
        }

        return box;
    }

    /// <summary>A featured video or playlist: its kind, a pasted link or id, and a caption.</summary>
    private void Featured(Gtk.Box box, JsonObject block)
    {
        var kinds = new[] { "video", "playlist" };
        var drop = Gtk.DropDown.NewFromStrings(new[] { _l["studio.design.fieldKindVideo"], _l["studio.design.fieldKindPlaylist"] });
        drop.SetSelected(PageBlocks.Str(block, "kind") == "playlist" ? 1u : 0u);
        var syncing = false;
        drop.OnNotify += (_, e) =>
        {
            if (!syncing && e.Pspec.GetName() == "selected" && drop.GetSelected() < kinds.Length) Edit(b => b["kind"] = kinds[drop.GetSelected()]);
        };
        box.Append(Field("studio.design.fieldKind", drop));
        var entry = Gtk.Entry.New();
        entry.SetText(PageBlocks.Str(block, "ref_id"));
        Ui.SetTextDirection(entry, false);
        var error = Ui.Label("");
        error.AddCssClass("error");
        Ui.Status(error, null);
        entry.OnChanged += (_, _) =>
        {
            var raw = entry.GetText();
            (string? Kind, string Id)? parsed = raw.Trim().Length > 0 ? PageBlocks.ParseFeatured(raw) : (null, "");
            Ui.Status(error, parsed == null ? _l["studio.design.fieldUrlInvalid"] : null);
            if (parsed is not { } p) return;
            Edit(b =>
            {
                b["ref_id"] = p.Id;
                if (p.Kind != null) b["kind"] = p.Kind;
            }, "ref");
            if (p.Kind != null)
            {
                syncing = true;
                drop.SetSelected(p.Kind == "playlist" ? 1u : 0u);
                syncing = false;
            }
        };
        box.Append(Field("studio.design.fieldRef", entry, Ui.Label(_l["studio.design.fieldRefHelp"], dim: true), error));
        box.Append(Text("studio.design.fieldCaption", "caption", 300));
    }

    /// <summary>The style options the type offers: alignment, width, background and spacing.</summary>
    private Gtk.Widget Style(JsonObject block)
    {
        var type = PageBlocks.Str(block, "type");
        var style = PageBlocks.Style(block);
        var grid = Gtk.Grid.New();
        grid.SetColumnSpacing(12);
        grid.SetRowSpacing(8);
        grid.SetColumnHomogeneous(true);
        var n = 0;
        foreach (var (option, values) in new[] { ("align", PageBlocks.Aligns), ("width", PageBlocks.Widths), ("tone", PageBlocks.Tones), ("space", PageBlocks.Spaces) })
        {
            if (!PageBlocks.StyleOptions(type).Contains(option)) continue;
            var field = Choice("studio.design.style." + option, PageBlocks.Str(style, option), values.Select(v => (v, "studio.design.style." + option + "." + v)).ToArray(), v => Edit(b =>
            {
                var st = (JsonObject)PageBlocks.Style(b).DeepClone();
                st[option] = v;
                b["appearance"] = st;
            }));
            grid.Attach(field, n % 2, n / 2, 1, 1);
            n++;
        }

        return grid;
    }
}
