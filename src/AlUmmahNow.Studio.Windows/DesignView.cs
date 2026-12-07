using System.Globalization;
using System.Text.Json.Nodes;
using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Theme;
using AlUmmahNow.Contrast;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Customization.Design;
#if DEMO_HOOKS
using AlUmmahNow.Studio.Demo;
#endif
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.System;
using Windows.UI;

namespace AlUmmahNow.Studio.WindowsApp;

/// <summary>
/// Customization → Design (web DesignTab): theme, light and dark, theme colour, the Home tab's layout and fonts on the
/// start side; the preview per mode with its readability checks, and History, on the end side; the status, Undo and
/// Publish in the bar. Saving is automatic.
/// </summary>
internal sealed class DesignView
{
    private readonly Localizer _l;
    private readonly DesignViewModel _vm;
    private readonly Microsoft.UI.Dispatching.DispatcherQueue _ui;
    private readonly TextBlock _loading;
    private readonly StackPanel _failed = new() { Spacing = 8 };
    private readonly StackPanel _upsell = Ui.Card(10);
    private readonly TextBlock _upsellClosed;
    private readonly Button _upsellAction;
    private readonly StackPanel _ready = new() { Spacing = 20 };
    private readonly InfoBar _conflict = Ui.Bar(InfoBarSeverity.Warning);
    private readonly InfoBar _published = Ui.Bar(InfoBarSeverity.Success);
    private readonly Button _undoPublish;
    private readonly StackPanel _themes = new() { Spacing = 6 };
    private readonly Dictionary<string, RadioButton> _themeButtons = new();
    private readonly Dictionary<string, RadioButton> _modeButtons = new();
    private readonly Dictionary<string, RadioButton> _fontButtons = new();
    private readonly StackPanel _brand = new() { Spacing = 6 };
    private readonly StackPanel _brandButtons = Ui.Row(8);
    private readonly Button _picker;
    private readonly Border _pickerSwatch = new() { Width = 40, Height = 24, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1) };
    private readonly ColorPicker _colorPicker = new() { IsAlphaEnabled = false, IsMoreButtonVisible = false, IsColorChannelTextInputVisible = false, IsHexInputVisible = false };
    private readonly TextBox _hex;
    private readonly TextBlock _hexError = LayoutView.Problem();
    private readonly Button _noColour;
    private readonly TextBlock _asSections;
    private readonly TextBlock _announce = Ui.Text("", dim: true);
    private readonly StackPanel _entries = new() { Spacing = 8 };
    private readonly ComboBox _addType;
    private readonly Button _add;
    private readonly TextBlock _limit;
    private readonly StackPanel _previews = new() { Spacing = 16 };
    private readonly TextBlock _derivedFor = Ui.Text("", dim: true);
    private readonly StackPanel _history = new();
    private readonly Border _bar;
    private readonly TextBlock _status = Ui.Text("");
    private readonly TextBlock _publishError = LayoutView.Problem();
    private readonly Button _undo;
    private readonly Button _publish;
    private readonly List<(TextBlock Snippet, string Id)> _snippets = new();
    private string? _entriesKey;
    private string? _fieldsJson;
    private string? _previewKey;
    private string? _historyKey;
    private string? _themesKey;
    private string? _brandKey;
    private bool _syncing;
    private bool _pending;

    public DesignView(Localizer l, DesignViewModel vm, Func<XamlRoot?> root, Action<string> open)
    {
        _l = l;
        _vm = vm;
        _ui = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        vm.Confirm = ConfirmKeys.For(root, l);
        vm.Open = open;

        var page = new StackPanel { Spacing = 16 };
        _loading = Ui.Text(l["state.loading"], dim: true);
        page.Children.Add(_loading);
        _failed.Children.Add(Ui.Text(l["studio.design.loadFailed"]));
        _failed.Children.Add(Ui.Button(l["studio.design.retry"], () => _ = vm.LoadAsync(true)));
        page.Children.Add(_failed);

        // Without the entitlement: what the Upgrade page offers
        _upsell.Children.Add(Ui.Heading(l["studio.design.upsellTitle"]));
        _upsell.Children.Add(Ui.Text(l["studio.design.upsellBody"], dim: true));
        _upsellClosed = Ui.Text(l["studio.design.upsellClosed"], dim: true);
        _upsell.Children.Add(_upsellClosed);
        _upsellAction = Ui.Button("", vm.OpenUpgrade, accent: true, id: "DesignUpgrade");
        _upsell.Children.Add(_upsellAction);
        _upsell.MaxWidth = 560;
        _upsell.HorizontalAlignment = HorizontalAlignment.Left;
        page.Children.Add(_upsell);

        page.Children.Add(_ready);
        var head = new StackPanel { Spacing = 4 };
        head.Children.Add(Ui.Heading(l["studio.design.heading"]));
        head.Children.Add(Ui.Text(l["studio.design.intro"], dim: true));
        _ready.Children.Add(head);

        // The bar: status, Undo and Publish
        var barRow = new Grid { ColumnSpacing = 8 };
        barRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        barRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        barRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var statusBox = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(_status, l["studio.design.statusLabel"]);
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        statusBox.Children.Add(_status);
        statusBox.Children.Add(_publishError);
        barRow.Children.Add(statusBox);
        _undo = Ui.Button(l["studio.design.undo"], vm.Undo, name: l["studio.design.undoChange"], id: "DesignUndo");
        ToolTipService.SetToolTip(_undo, l["studio.design.undoChange"]);
        Grid.SetColumn(_undo, 1);
        barRow.Children.Add(_undo);
        _publish = Ui.Button(l["studio.design.publish"], () => _ = vm.PublishAsync(), accent: true, id: "DesignPublish");
        Grid.SetColumn(_publish, 2);
        barRow.Children.Add(_publish);
        _bar = new Border
        {
            Child = barRow,
            Padding = new Thickness(16, 10, 16, 10),
            CornerRadius = new CornerRadius(8),
            Background = Ui.Brush("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = Ui.Brush("AccentFillColorDefaultBrush"),
            BorderThickness = new Thickness(1),
        };
        _ready.Children.Add(_bar);

        _conflict.ActionButton = Ui.Button(l["studio.design.reload"], () => _ = vm.LoadAsync(true));
        _ready.Children.Add(_conflict);

        // "Your channel design is published", with Undo publish for ten seconds
        _undoPublish = Ui.Button(l["studio.design.undoPublish"], () => _ = vm.UndoPublishAsync(), id: "DesignUndoPublish");
        _published.ActionButton = _undoPublish;
        _published.IsClosable = true;
        _published.CloseButtonClick += (_, _) => vm.DismissPublished();
        _ready.Children.Add(_published);

        var columns = new Grid { ColumnSpacing = 28 };
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var start = new StackPanel { Spacing = 24 };
        var end = new StackPanel { Spacing = 24 };
        Grid.SetColumn(end, 1);
        columns.Children.Add(start);
        columns.Children.Add(end);
        _ready.Children.Add(columns);

        // Theme
        start.Children.Add(Fieldset(l["studio.design.themeHeading"], l["studio.design.themeHelp"], _themes));

        // Light and dark
        var modes = new StackPanel { Spacing = 6 };
        foreach (var (id, title, help) in new[] { ("both", "studio.design.modesBoth", "studio.design.modesBothHelp"), ("light", "studio.design.modesLight", null), ("dark", "studio.design.modesDark", null) })
        {
            var b = Option("design-modes", l[title], help is null ? null : l[help]);
            b.Checked += (_, _) =>
            {
                if (!_syncing) vm.SetModes(id);
            };
            _modeButtons[id] = b;
            modes.Children.Add(b);
        }

        start.Children.Add(Fieldset(l["studio.design.modesHeading"], l["studio.design.modesHelp"], modes));

        // Theme colour: the brand kit's, a picked one, or a typed code
        var colour = new StackPanel { Spacing = 10 };
        _brand.Children.Add(Ui.Text(l["studio.design.colourFromBrand"]));
        _brand.Children.Add(_brandButtons);
        colour.Children.Add(_brand);
        var custom = new Grid { ColumnSpacing = 12 };
        custom.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        custom.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        custom.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _pickerSwatch.BorderBrush = Ui.Brush("ControlStrongStrokeColorDefaultBrush");
        _picker = new Button { Content = _pickerSwatch, Padding = new Thickness(6), VerticalAlignment = VerticalAlignment.Bottom };
        AutomationProperties.SetName(_picker, l["studio.design.colourPick"]);
        ToolTipService.SetToolTip(_picker, l["studio.design.colourPick"]);
        _colorPicker.ColorChanged += (_, e) =>
        {
            var hex = Hex(e.NewColor);
            if (!_syncing && hex != _vm.PickerColor.ToLowerInvariant()) vm.SetAccent(hex, dragging: true);
        };
        _picker.Flyout = new Flyout { Content = _colorPicker };
        var pickerBox = new StackPanel { Spacing = 4 };
        pickerBox.Children.Add(Ui.Text(l["studio.design.colourCustom"]));
        pickerBox.Children.Add(_picker);
        custom.Children.Add(pickerBox);
        _hex = new TextBox { Header = l["studio.design.colourHex"], PlaceholderText = DesignViewModel.HexExample, MaxLength = 7, Width = 120, FlowDirection = FlowDirection.LeftToRight, VerticalAlignment = VerticalAlignment.Bottom };
        _hex.TextChanged += (_, _) =>
        {
            if (!_syncing && _hex.Text != _vm.HexInput) vm.TypeHex(_hex.Text);
        };
        Grid.SetColumn(_hex, 1);
        custom.Children.Add(_hex);
        _noColour = Ui.Button(l["studio.design.colourNone"], () => vm.SetAccent(null));
        _noColour.VerticalAlignment = VerticalAlignment.Bottom;
        Grid.SetColumn(_noColour, 2);
        custom.Children.Add(_noColour);
        colour.Children.Add(custom);
        colour.Children.Add(_hexError);
        start.Children.Add(Fieldset(l["studio.design.colourHeading"], l["studio.design.colourHelp"], colour));

        // Layout: the Home tab's entries
        var layout = new StackPanel { Spacing = 10 };
        _asSections = Ui.Text(l["studio.design.layoutAsSections"], dim: true);
        layout.Children.Add(_asSections);
        AutomationProperties.SetLiveSetting(_announce, AutomationLiveSetting.Polite);
        layout.Children.Add(_announce);
        layout.Children.Add(_entries);
        var add = new Grid { ColumnSpacing = 8 };
        add.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        add.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _addType = new ComboBox { Header = l["studio.design.layoutAddLabel"], ItemsSource = PageBlocks.Types.Select(t => l[PageBlocks.NameKey(t)]).ToList(), HorizontalAlignment = HorizontalAlignment.Stretch };
        _addType.SelectionChanged += (_, _) =>
        {
            if (!_syncing && _addType.SelectedIndex >= 0 && _addType.SelectedIndex < PageBlocks.Types.Count) vm.AddingType = PageBlocks.Types[_addType.SelectedIndex];
        };
        add.Children.Add(_addType);
        _add = Ui.Button(l["studio.design.layoutAdd"], vm.AddBlock, id: "DesignAddBlock");
        _add.VerticalAlignment = VerticalAlignment.Bottom;
        Grid.SetColumn(_add, 1);
        add.Children.Add(_add);
        layout.Children.Add(add);
        _limit = Ui.Text(l.Format("studio.design.layoutLimit", PageBlocks.MaxLayout), dim: true);
        layout.Children.Add(_limit);
        start.Children.Add(Fieldset(l["studio.design.layoutHeading"], l["studio.design.layoutHelp"], layout));

        // Fonts
        var fonts = new StackPanel { Spacing = 6 };
        foreach (var (id, title, help) in new[] { ("theme", "studio.design.fontTheme", null), ("kufi", "studio.design.fontKufi", "studio.design.fontKufiHelp"), ("naskh", "studio.design.fontNaskh", "studio.design.fontNaskhHelp") })
        {
            var b = Option("design-fonts", l[title], help is null ? null : l[help]);
            b.Checked += (_, _) =>
            {
                if (!_syncing) vm.SetFont(id);
            };
            _fontButtons[id] = b;
            fonts.Children.Add(b);
        }

        start.Children.Add(Fieldset(l["studio.design.fontHeading"], null, fonts));
        start.Children.Add(Ui.Text(l["studio.design.accessibilityNote"], dim: true));

        // Preview and History
        var preview = new StackPanel { Spacing = 10 };
        preview.Children.Add(Ui.Heading(l["studio.design.previewHeading"]));
        preview.Children.Add(_previews);
        preview.Children.Add(_derivedFor);
        end.Children.Add(preview);
        var history = new StackPanel { Spacing = 10 };
        history.Children.Add(Ui.Heading(l["studio.design.historyHeading"]));
        history.Children.Add(new Border
        {
            Child = _history,
            CornerRadius = new CornerRadius(8),
            Background = Ui.Brush("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = Ui.Brush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
        });
        end.Children.Add(history);

        // Ctrl+Z outside text fields (a text field keeps its own undo)
        var undoKey = new KeyboardAccelerator { Key = VirtualKey.Z, Modifiers = VirtualKeyModifiers.Control };
        undoKey.Invoked += (_, e) =>
        {
            if (page.XamlRoot is { } xr && FocusManager.GetFocusedElement(xr) is TextBox or RichEditBox) return;
            vm.Undo();
            e.Handled = true;
        };
        page.KeyboardAccelerators.Add(undoKey);
        page.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;

        Root = page;
        vm.PropertyChanged += (_, _) => Schedule();
        Render();
    }

    public FrameworkElement Root { get; }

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

    private static FrameworkElement Fieldset(string heading, string? help, UIElement body)
    {
        var box = new StackPanel { Spacing = 8 };
        box.Children.Add(Ui.Heading(heading));
        if (help != null) box.Children.Add(Ui.Text(help, dim: true));
        box.Children.Add(body);
        return box;
    }

    /// <summary>A radio option card: its title, and a line of help under it.</summary>
    private static RadioButton Option(string group, string title, string? help)
    {
        var text = new StackPanel { Spacing = 2 };
        text.Children.Add(Ui.Text(title));
        if (help != null) text.Children.Add(Ui.Text(help, dim: true));
        var b = new RadioButton
        {
            GroupName = group,
            Content = text,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(8, 6, 8, 6),
            Background = Ui.Brush("CardBackgroundFillColorDefaultBrush"),
            BorderBrush = Ui.Brush("CardStrokeColorDefaultBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
        };
        AutomationProperties.SetName(b, help == null ? title : title + ". " + help);
        return b;
    }

    private static string Hex(Color c) => "#" + c.R.ToString("x2", CultureInfo.InvariantCulture) + c.G.ToString("x2", CultureInfo.InvariantCulture) + c.B.ToString("x2", CultureInfo.InvariantCulture);

    private static Color ColorOf(string hex) => Color.FromArgb(0xFF, Convert.ToByte(hex.Substring(1, 2), 16), Convert.ToByte(hex.Substring(3, 2), 16), Convert.ToByte(hex.Substring(5, 2), 16));

    /// <summary>A colour of the preview, which high contrast draws in the system's colour for its role.</summary>
    private static Brush Paint(string hex, HighContrastRole role) => LanternGlass.Brush(ColorOf(hex), role);

    /// <summary>One render for a burst of changes.</summary>
    private void Schedule()
    {
        if (_pending) return;
        _pending = true;
        _ui.TryEnqueue(() =>
        {
            _pending = false;
            Render();
        });
    }

    private void Render()
    {
        _syncing = true;
        try
        {
            LayoutView.Shown(_loading, _vm.Load == DesignLoad.Loading);
            LayoutView.Shown(_failed, _vm.Load == DesignLoad.Error);
            var ready = _vm.Load == DesignLoad.Ready && _vm.Draft != null;
            LayoutView.Shown(_upsell, ready && !_vm.Entitled);
            LayoutView.Shown(_ready, ready && _vm.Entitled);
            LayoutView.Shown(_upsellClosed, _vm.UpgradeUrl == null);
            LayoutView.Shown(_upsellAction, _vm.UpgradeUrl != null);
            _upsellAction.Content = _l[_vm.UpgradeKey];
            if (!ready || !_vm.Entitled || _vm.Draft is not { } draft) return;

            Ui.Show(_conflict, _vm.SaveState == DesignSave.Conflict ? _l["studio.design.conflict"] : null);
            Ui.Show(_published, _vm.ShowPublished ? (_vm.UndoFailed ? _l["studio.design.undoFailed"] : _l["studio.design.published"]) : null);
            LayoutView.Shown(_undoPublish, _vm.UndoVersion != null);
            _undoPublish.IsEnabled = !_vm.UndoBusy;
            _undoPublish.Content = _vm.UndoBusy ? _l["studio.design.undoing"] : _l["studio.design.undoPublish"];

            RenderThemes(draft);
            foreach (var (id, b) in _modeButtons) b.IsChecked = draft.Modes == id;
            foreach (var (id, b) in _fontButtons) b.IsChecked = draft.Font == id;
            RenderColour(draft);
            RenderLayout(draft);
            RenderPreview();
            RenderHistory();

            _status.Text = _vm.Status;
            Ui.Status(_publishError, _vm.PublishErrorKey is { } e ? _l[e] : null);
            _undo.IsEnabled = _vm.CanUndo;
            _publish.IsEnabled = _vm.CanPublish;
            _publish.Content = _vm.IsPublishing ? _l["studio.design.publishing"] : _l["studio.design.publish"];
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
            _themes.Children.Clear();
            _themeButtons.Clear();
            void Add(string id, string? themeRef, string title, string? help)
            {
                var b = Option("design-theme", title, help);
                b.Checked += (_, _) =>
                {
                    if (!_syncing) _vm.SetTheme(themeRef);
                };
                _themeButtons[id] = b;
                _themes.Children.Add(b);
            }

            Add("", null, _l["studio.design.themePlatform"], _l["studio.design.themePlatformHelp"]);
            foreach (var t in _vm.Themes) Add(t.Ref, t.Ref, t.NameIn(_l.Language), t.BuiltIn ? null : _l["studio.design.themeInstalled"]);
        }

        foreach (var (id, b) in _themeButtons) b.IsChecked = (draft.ThemeRef ?? "") == id;
    }

    private void RenderColour(ChannelDesign draft)
    {
        var brand = string.Join("|", _vm.BrandColors.Select(b => b.Color)) + "|" + draft.Accent;
        if (brand != _brandKey)
        {
            _brandKey = brand;
            _brandButtons.Children.Clear();
            foreach (var (key, color) in _vm.BrandColors)
            {
                var content = Ui.Row(8);
                content.Children.Add(new Ellipse { Width = 18, Height = 18, Fill = Paint(color, HighContrastRole.Highlight), Stroke = Ui.Brush("ControlStrongStrokeColorDefaultBrush"), StrokeThickness = 1 });
                content.Children.Add(new TextBlock { Text = _l[key], VerticalAlignment = VerticalAlignment.Center });
                var b = new ToggleButton { Content = content, IsChecked = draft.Accent == color };
                AutomationProperties.SetName(b, _l[key]);
                var picked = color;
                b.Click += (_, _) => _vm.SetAccent(picked);
                _brandButtons.Children.Add(b);
            }
        }

        LayoutView.Shown(_brand, _vm.BrandColors.Count > 0);
        if (_hex.Text != _vm.HexInput) _hex.Text = _vm.HexInput;
        var pick = ColorOf(_vm.PickerColor);
        _pickerSwatch.Background = LanternGlass.Brush(pick, HighContrastRole.Highlight);
        if (Hex(_colorPicker.Color) != _vm.PickerColor.ToLowerInvariant()) _colorPicker.Color = pick;
        Ui.Status(_hexError, _vm.HexError ? _l.Format("studio.design.colourHexInvalid", DesignViewModel.HexExample) : null);
        _noColour.IsEnabled = draft.Accent != null;
    }

    // ---------------------------------------------------------------- layout

    private void RenderLayout(ChannelDesign draft)
    {
        var entries = _vm.Entries;
        LayoutView.Shown(_asSections, draft.Layout == null);
        Ui.Status(_announce, _vm.Announcement.Length > 0 ? _vm.Announcement : null);
        _addType.SelectedIndex = Math.Max(0, PageBlocks.Types.ToList().IndexOf(_vm.AddingType));
        _add.IsEnabled = !_vm.LayoutFull;
        _addType.IsEnabled = !_vm.LayoutFull;
        LayoutView.Shown(_limit, _vm.LayoutFull);

        var open = entries.FirstOrDefault(e => PageBlocks.EntryId(e) == _vm.OpenEntry);
        var openJson = open == null ? null : PageBlocks.BlockOf(open)?.ToJsonString();
        var key = string.Join("|", entries.Select(e => PageBlocks.EntryId(e) + ":" + _vm.EntryName(e))) + "#" + _vm.OpenEntry + "#" + _vm.LayoutFull;
        if (key == _entriesKey && openJson == _fieldsJson)
        {
            // Typing: only the lines under the names change
            foreach (var (label, id) in _snippets)
            {
                if (entries.FirstOrDefault(e => PageBlocks.EntryId(e) == id) is { } e) label.Text = Line(e);
            }

            return;
        }

        _entriesKey = key;
        _fieldsJson = openJson;
        _entries.Children.Clear();
        _snippets.Clear();
        for (var i = 0; i < entries.Count; i++) _entries.Children.Add(Entry(i, entries[i], entries.Count));
    }

    private string Line(JsonObject entry) =>
        PageBlocks.BlockOf(entry) is { } block
            ? (PageBlocks.IsComplete(block) ? PageBlocks.Snippet(block) : _l["studio.design.layoutIncomplete"])
            : _l["studio.design.layoutSectionHelp"];

    private FrameworkElement Entry(int index, JsonObject entry, int total)
    {
        var id = PageBlocks.EntryId(entry);
        var name = _vm.EntryName(entry);
        var card = Ui.Card(8);
        card.Padding = new Thickness(12, 8, 8, 8);
        var row = new Grid { ColumnSpacing = 4 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis });
        var snippet = new TextBlock { Text = Line(entry), TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Ui.Brush("TextFillColorSecondaryBrush") };
        text.Children.Add(snippet);
        _snippets.Add((snippet, id));
        row.Children.Add(text);
        var column = 1;

        void Icon(string glyph, string label, Action click, bool enabled = true, bool on = false)
        {
            var b = LayoutView.IconButton(glyph, label, click);
            b.IsEnabled = enabled;
            if (on) b.Style = (Style)Application.Current.Resources["AccentButtonStyle"];
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(b, column++);
            row.Children.Add(b);
        }

        Icon("", _l["studio.design.layoutMoveUp"] + " " + name, () => _vm.Move(index, index - 1), index > 0);
        Icon("", _l["studio.design.layoutMoveDown"] + " " + name, () => _vm.Move(index, index + 1), index < total - 1);
        var block = PageBlocks.BlockOf(entry);
        if (block != null)
        {
            Icon("", _l["studio.design.layoutEdit"] + " " + name, () => _vm.ToggleOpen(id), on: _vm.OpenEntry == id);
            Icon("", _l["studio.design.layoutDuplicate"] + " " + name, () => _vm.Duplicate(index), !_vm.LayoutFull);
            Icon("", _l["studio.design.layoutRemove"] + " " + name, () => _vm.Remove(index));
        }

        card.Children.Add(row);

        // Alt+↑/↓ moves the entry, while the focus is in it
        foreach (var (key, to) in new[] { (VirtualKey.Up, index - 1), (VirtualKey.Down, index + 1) })
        {
            var move = new KeyboardAccelerator { Key = key, Modifiers = VirtualKeyModifiers.Menu, ScopeOwner = card };
            move.Invoked += (_, e) =>
            {
                _vm.Move(index, to);
                e.Handled = true;
            };
            card.KeyboardAccelerators.Add(move);
        }

        card.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;

        if (block != null && _vm.OpenEntry == id)
        {
            card.Children.Add(new Border { Height = 1, Background = Ui.Brush("DividerStrokeColorDefaultBrush"), Margin = new Thickness(0, 4, 0, 4) });
            var fields = new BlockFields(_l, _vm, index, json => _fieldsJson = json);
            card.Children.Add(fields.Build(block));
            var done = Ui.Button(_l["studio.design.layoutDone"], () => _vm.ToggleOpen(id));
            done.HorizontalAlignment = HorizontalAlignment.Right;
            card.Children.Add(done);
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
        _previews.Children.Clear();
        if (preview == null)
        {
            var placeholder = Ui.Card();
            placeholder.Height = 192;
            _previews.Children.Add(placeholder);
            return;
        }

        var home = _vm.Entries.Take(6).Select(_vm.EntryName).ToList();
        var font = FontOf(_vm.Draft?.Font ?? "theme");
        foreach (var mode in preview.Modes) _previews.Children.Add(ModeCard(mode, home, font));
    }

    /// <summary>The preview's font on Windows: the web's choice, then a system face of the same kind.</summary>
    private FontFamily? FontOf(string font)
    {
        if (_vm.PreviewFont(font) is not { } css) return null;
        var faces = css.Split(',').Select(f => f.Trim()).Where(f => f is not ("serif" or "sans-serif")).ToList();
        faces.Add(font == "naskh" ? "Georgia" : "Segoe UI");
        return new FontFamily(string.Join(", ", faces));
    }

    private TextBlock PreviewText(string text, string hex, HighContrastRole role, double size, FontFamily? font, bool bold = false)
    {
        var t = new TextBlock { Text = text, FontSize = size, Foreground = Paint(hex, role), TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap };
        if (font != null) t.FontFamily = font;
        if (bold) t.FontWeight = FontWeights.SemiBold;
        return t;
    }

    /// <summary>The channel page in one mode: hero, name and Subscribe, tabs, a link, and the Home tab's first entries.</summary>
    private FrameworkElement ModeCard(ModePreview mode, IReadOnlyList<string> home, FontFamily? font)
    {
        var r = mode.Colors.Roles;
        var label = mode.Mode == "light" ? _l["studio.design.previewLight"] : _l["studio.design.previewDark"];
        var box = new StackPanel { Spacing = 8 };
        box.Children.Add(Ui.Text(label));

        var body = new StackPanel { Spacing = 0 };
        // Hero band, edged with the indicator
        var (heroStart, heroEnd) = (ColorOf(r["heroStart"]), ColorOf(r["heroEnd"]));
        body.Children.Add(new Border { Height = 61, Background = SystemBrushes.Gradient(heroStart, Mix(heroStart, heroEnd), heroEnd, false, HighContrastRole.Window) });
        body.Children.Add(new Border { Height = 3, Background = Paint(mode.Tokens.Indicator, HighContrastRole.Highlight) });

        var content = new StackPanel { Spacing = 12, Padding = new Thickness(16, 16, 16, 12) };
        // Name and Subscribe
        var nameRow = new Grid { ColumnSpacing = 12 };
        nameRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        nameRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var name = PreviewText(_vm.ChannelName, r["textPrimary"], HighContrastRole.Text, 15, font, bold: true);
        name.VerticalAlignment = VerticalAlignment.Center;
        nameRow.Children.Add(name);
        var subscribe = new Border
        {
            Background = Paint(mode.Tokens.Primary, HighContrastRole.Highlight),
            CornerRadius = new CornerRadius(17),
            Padding = new Thickness(16, 7, 16, 8),
            Child = PreviewText(_l["studio.design.previewSubscribe"], mode.Tokens.OnPrimary, HighContrastRole.HighlightText, 13, font, bold: true),
        };
        Grid.SetColumn(subscribe, 1);
        nameRow.Children.Add(subscribe);
        content.Children.Add(nameRow);

        // Tabs: Home in the link colour over the indicator
        var tabs = Ui.Row(18);
        var first = true;
        foreach (var key in new[] { "studio.design.previewTabHome", "studio.design.previewTabVideos", "studio.design.previewTabAbout" })
        {
            var tab = new StackPanel { Spacing = 6 };
            tab.Children.Add(PreviewText(_l[key], first ? mode.Tokens.Link : r["textSecondary"], first ? HighContrastRole.Link : HighContrastRole.Text, 12, font, bold: first));
            if (first) tab.Children.Add(new Border { Height = 2, Background = Paint(mode.Tokens.Indicator, HighContrastRole.Highlight) });
            tabs.Children.Add(tab);
            first = false;
        }

        var tabsBox = new StackPanel { Spacing = 0 };
        tabsBox.Children.Add(tabs);
        tabsBox.Children.Add(new Border { Height = 1, Background = Paint(r["divider"], HighContrastRole.None) });
        content.Children.Add(tabsBox);

        // A link
        var link = PreviewText(_l["studio.design.previewLink"], mode.Tokens.Link, HighContrastRole.Link, 12, font);
        link.TextDecorations = global::Windows.UI.Text.TextDecorations.Underline;
        content.Children.Add(link);

        // The Home tab's first entries
        foreach (var entry in home)
        {
            content.Children.Add(new Border
            {
                Background = Paint(r.GetValueOrDefault("surfaceRaised") ?? r["background"], HighContrastRole.Window),
                BorderBrush = Paint(r["divider"], HighContrastRole.Text),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 4, 12, 5),
                Child = PreviewText(entry, r["textSecondary"], HighContrastRole.Text, 11, font),
            });
        }

        body.Children.Add(content);
        var card = new Border
        {
            Child = body,
            Background = Paint(r["surface"], HighContrastRole.Window),
            BorderBrush = Paint(r["outline"], HighContrastRole.Text),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12),
        };
        AutomationProperties.SetName(card, label);
        box.Children.Add(card);

        if (mode.FellBack) box.Children.Add(Ui.Text(_l["studio.design.fellBack"], dim: true));
        else if (mode.Clamped) box.Children.Add(Ui.Text(_l["studio.design.adjusted"] + ". " + _l["studio.design.adjustedHelp"], dim: true));

        var list = new StackPanel { Spacing = 6 };
        list.Children.Add(Ui.Text(_l["studio.design.contrastHelp"], dim: true));
        foreach (var check in mode.Checks)
        {
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var bg = r.GetValueOrDefault(check.Bg) ?? (check.Bg == "primary" ? mode.Tokens.Primary : r["surface"]);
            row.Children.Add(new Border
            {
                Width = 40,
                Height = 24,
                CornerRadius = new CornerRadius(4),
                BorderThickness = new Thickness(1),
                Background = Paint(bg, HighContrastRole.Window),
                BorderBrush = Paint(r["outline"], HighContrastRole.Text),
                Child = new TextBlock { Text = "Aa", FontSize = 11, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Foreground = Paint(Fg(mode, check.Fg), HighContrastRole.Text) },
            });
            var pair = new TextBlock { Text = check.Fg + " / " + check.Bg, FlowDirection = FlowDirection.LeftToRight, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, TextAlignment = _l.IsRtl ? TextAlignment.Right : TextAlignment.Left };
            Grid.SetColumn(pair, 1);
            row.Children.Add(pair);
            var ratio = Ui.Text(_l.Format("studio.design.contrastRatio", _vm.Ratio(check.Ratio), _vm.Ratio(check.Min)), dim: true);
            ratio.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(ratio, 2);
            row.Children.Add(ratio);
            var pass = new FontIcon { Glyph = "", FontSize = 14, Foreground = Ui.Brush("SystemFillColorSuccessBrush"), VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(pass, _l["studio.design.contrastPass"]);
            ToolTipService.SetToolTip(pass, _l["studio.design.contrastPass"]);
            Grid.SetColumn(pass, 3);
            row.Children.Add(pass);
            list.Children.Add(row);
        }

        box.Children.Add(new Expander { Header = _l["studio.design.contrastHeading"], Content = list, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch });
        return box;
    }

    /// <summary>Halfway between the hero's two colours (the gradient's middle stop).</summary>
    private static Color Mix(Color a, Color b) => Color.FromArgb(0xFF, (byte)((a.R + b.R) / 2), (byte)((a.G + b.G) / 2), (byte)((a.B + b.B) / 2));

    private static string Fg(ModePreview mode, string role) => role switch
    {
        "primary" => mode.Tokens.Primary,
        "onPrimary" => mode.Tokens.OnPrimary,
        "link" => mode.Tokens.Link,
        "accent" => mode.Tokens.Accent,
        "focusRing" => mode.Tokens.FocusRing,
        "tabs.indicator" => mode.Tokens.Indicator,
        _ => mode.Colors.Roles.GetValueOrDefault(role) ?? mode.Colors.Roles["textPrimary"],
    };

    private void RenderHistory()
    {
        var view = _vm.View!;
        var key = string.Join("|", view.History.Select(h => h.Version)) + "#" + view.PublishedVersion + _vm.IsPublishing;
        if (key == _historyKey) return;
        _historyKey = key;
        _history.Children.Clear();
        if (view.History.Count == 0)
        {
            var empty = Ui.Text(_l["studio.design.historyEmpty"], dim: true);
            empty.Margin = new Thickness(12, 10, 12, 10);
            _history.Children.Add(empty);
            return;
        }

        var firstRow = true;
        foreach (var h in view.History)
        {
            if (!firstRow) _history.Children.Add(new Border { Height = 1, Background = Ui.Brush("DividerStrokeColorDefaultBrush") });
            firstRow = false;
            var row = new Grid { ColumnSpacing = 8, Padding = new Thickness(12, 6, 12, 6), MinHeight = 44 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var text = Ui.Row(8);
            text.VerticalAlignment = VerticalAlignment.Center;
            text.Children.Add(new TextBlock { Text = _l.Format("studio.design.historyVersion", h.Version) });
            text.Children.Add(new TextBlock { Text = _l.DateTime(h.PublishedAt), Foreground = Ui.Brush("TextFillColorSecondaryBrush"), TextTrimming = TextTrimming.CharacterEllipsis });
            row.Children.Add(text);
            FrameworkElement action;
            if (h.Version == view.PublishedVersion)
            {
                action = Ui.Text(_l["studio.design.historyCurrent"], dim: true);
            }
            else
            {
                var version = h.Version;
                var restore = Ui.Button(_l["studio.design.restore"], () => _ = _vm.RestoreAsync(version), name: _l["studio.design.restore"] + " " + _l.Format("studio.design.historyVersion", version));
                restore.IsEnabled = !_vm.IsPublishing;
                action = restore;
            }

            action.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(action, 1);
            row.Children.Add(action);
            _history.Children.Add(row);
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
        if (JsonNode.DeepEquals(next, _block)) return;
        _block = next;
        _edited(next.ToJsonString());
        _vm.UpdateBlock(_index, next, field);
    }

    public FrameworkElement Build(JsonObject block)
    {
        _block = (JsonObject)block.DeepClone();
        var box = new StackPanel { Spacing = 10 };
        switch (PageBlocks.Str(block, "type"))
        {
            case "hero":
                box.Children.Add(Text("studio.design.fieldEyebrow", "eyebrow", 80));
                box.Children.Add(Text("studio.design.fieldTitle", "title", 300));
                box.Children.Add(Text("studio.design.fieldSubtitle", "subtitle", 600, multiline: true));
                box.Children.Add(Choice("studio.design.fieldBackground", PageBlocks.Str(block, "background") == "plain" ? "plain" : "gradient",
                    new[] { ("gradient", "studio.design.fieldBackgroundGradient"), ("plain", "studio.design.fieldBackgroundPlain") }, v => Edit(b => b["background"] = v)));
                box.Children.Add(Items("buttons", "studio.design.fieldButtons", PageBlocks.MaxHeroButtons,
                    () => new JsonObject { ["label"] = "", ["url"] = "", ["variant"] = PageBlocks.Items(_block, "buttons").Count > 0 ? "secondary" : "primary" },
                    (item, n) => new[] { ItemText(item, n, "buttons", "label", "studio.design.fieldLabel", 80), ItemText(item, n, "buttons", "url", "studio.design.fieldUrl", 2048, url: true) }));
                break;
            case "markdown":
                box.Children.Add(Text("studio.design.fieldText", "text", 20000, multiline: true, help: "studio.design.fieldTextHelp"));
                break;
            case "cardgrid":
                box.Children.Add(Text("studio.design.fieldHeading", "heading", 300));
                box.Children.Add(Text("studio.design.fieldIntro", "intro", 600, multiline: true));
                box.Children.Add(Items("items", "studio.design.block.cardgrid", PageBlocks.MaxCardItems,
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
                box.Children.Add(Text("studio.design.fieldHeading", "heading", 300));
                box.Children.Add(Text("studio.design.fieldText", "text", 600, multiline: true));
                box.Children.Add(Text("studio.design.fieldLabel", "label", 80));
                box.Children.Add(Text("studio.design.fieldUrl", "url", 2048, url: true));
                break;
            case "quote":
                box.Children.Add(Choice("studio.design.fieldKind", PageBlocks.Str(block, "variant"),
                    new[] { ("quote", "studio.design.fieldVariantQuote"), ("callout", "studio.design.fieldVariantCallout") }, v => Edit(b => b["variant"] = v)));
                box.Children.Add(Text("studio.design.fieldText", "text", 2000, multiline: true));
                box.Children.Add(Text("studio.design.fieldCite", "cite", 300));
                break;
            case "faq":
                box.Children.Add(Text("studio.design.fieldHeading", "heading", 300));
                box.Children.Add(Items("items", "studio.design.block.faq", PageBlocks.MaxFaq, () => new JsonObject { ["q"] = "", ["a"] = "" },
                    (item, n) => new[] { ItemText(item, n, "items", "q", "studio.design.fieldQuestion", 300), ItemText(item, n, "items", "a", "studio.design.fieldAnswer", 3000, multiline: true) }));
                break;
            case "stats":
                box.Children.Add(Text("studio.design.fieldHeading", "heading", 300));
                box.Children.Add(Items("items", "studio.design.block.stats", PageBlocks.MaxStats, () => new JsonObject { ["value"] = "", ["label"] = "", ["text"] = "", ["icon"] = "" },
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
                box.Children.Add(Choice("studio.design.fieldDividerKind", PageBlocks.Str(block, "style_kind"),
                    new[] { ("line", "studio.design.fieldDividerLine"), ("space", "studio.design.fieldDividerSpace") }, v => Edit(b => b["style_kind"] = v)));
                break;
        }

        box.Children.Add(Style(block));
        return box;
    }

    private static FrameworkElement Field(UIElement control, TextBlock? help = null, TextBlock? error = null)
    {
        if (help == null && error == null) return (FrameworkElement)control;
        var box = new StackPanel { Spacing = 4 };
        box.Children.Add(control);
        if (help != null) box.Children.Add(help);
        if (error != null) box.Children.Add(error);
        return box;
    }

    /// <summary>A text field of the block; links are checked for https://.</summary>
    private FrameworkElement Text(string labelKey, string key, int max, bool multiline = false, string? help = null, bool url = false) =>
        TextControl(labelKey, PageBlocks.Str(_block, key), max, multiline, help, url, (value, b) => b[key] = url ? value.Trim() : value, key);

    private FrameworkElement ItemText(JsonObject item, int n, string list, string key, string labelKey, int max, bool multiline = false, bool url = false) =>
        TextControl(labelKey, PageBlocks.Str(item, key), max, multiline, null, url, (value, b) =>
        {
            if (b[list] is JsonArray items && n < items.Count && items[n] is JsonObject it) it[key] = url ? value.Trim() : value;
        }, list + ":" + n.ToString(CultureInfo.InvariantCulture) + ":" + key);

    private FrameworkElement TextControl(string labelKey, string value, int max, bool multiline, string? help, bool url, Action<string, JsonObject> set, string field)
    {
        var error = LayoutView.Problem();
        void Check(string v)
        {
            if (url) Ui.Status(error, PageBlocks.HttpsOk(v.Trim()) ? null : _l["studio.design.fieldUrlInvalid"]);
        }

        Check(value);
        var box = new TextBox { Header = _l[labelKey], Text = value, MaxLength = max, HorizontalAlignment = HorizontalAlignment.Stretch };
        if (multiline)
        {
            box.AcceptsReturn = true;
            box.TextWrapping = TextWrapping.Wrap;
            box.MinHeight = 84;
        }

        if (url) box.FlowDirection = FlowDirection.LeftToRight;
        var last = value;
        box.TextChanged += (_, _) =>
        {
            // Raised after the field is filled too: only what was typed is an edit
            if (box.Text == last) return;
            last = box.Text;
            Check(last);
            var text = last;
            Edit(b => set(text, b), field);
        };
        return Field(box, help == null ? null : Ui.Text(_l[help], dim: true), url ? error : null);
    }

    private FrameworkElement Choice(string labelKey, string value, (string Value, string Key)[] options, Action<string> set)
    {
        var box = new ComboBox { Header = _l[labelKey], ItemsSource = options.Select(o => _l[o.Key]).ToList(), SelectedIndex = Math.Max(0, Array.FindIndex(options, o => o.Value == value)), HorizontalAlignment = HorizontalAlignment.Stretch };
        box.SelectionChanged += (_, _) =>
        {
            if (box.SelectedIndex >= 0 && box.SelectedIndex < options.Length) set(options[box.SelectedIndex].Value);
        };
        return box;
    }

    /// <summary>A list of small items (buttons, cards, questions, highlights): add, edit, remove.</summary>
    private FrameworkElement Items(string list, string labelKey, int max, Func<JsonObject> empty, Func<JsonObject, int, FrameworkElement[]> render)
    {
        var box = new StackPanel { Spacing = 8 };
        box.Children.Add(Ui.Text(_l[labelKey]));
        var items = PageBlocks.Items(_block, list).OfType<JsonObject>().ToList();
        for (var n = 0; n < items.Count; n++)
        {
            var group = Ui.Card(8);
            AutomationProperties.SetName(group, _l.Format("studio.design.itemNumber", n + 1));
            foreach (var w in render(items[n], n)) group.Children.Add(w);
            var at = n;
            group.Children.Add(Ui.Button(_l["studio.design.removeItem"], () => Edit(b =>
            {
                if (b[list] is JsonArray a && at < a.Count) a.RemoveAt(at);
            })));
            box.Children.Add(group);
        }

        if (items.Count < max)
        {
            box.Children.Add(Ui.Button(_l["studio.design.addItem"], () => Edit(b =>
            {
                if (b[list] is not JsonArray a) b[list] = a = new JsonArray();
                a.Add(empty());
            })));
        }

        return box;
    }

    /// <summary>A featured video or playlist: its kind, a pasted link or id, and a caption.</summary>
    private void Featured(StackPanel box, JsonObject block)
    {
        var kinds = new[] { "video", "playlist" };
        var drop = new ComboBox { Header = _l["studio.design.fieldKind"], ItemsSource = new[] { _l["studio.design.fieldKindVideo"], _l["studio.design.fieldKindPlaylist"] }, SelectedIndex = PageBlocks.Str(block, "kind") == "playlist" ? 1 : 0, HorizontalAlignment = HorizontalAlignment.Stretch };
        var syncing = false;
        drop.SelectionChanged += (_, _) =>
        {
            if (!syncing && drop.SelectedIndex >= 0 && drop.SelectedIndex < kinds.Length) Edit(b => b["kind"] = kinds[drop.SelectedIndex]);
        };
        box.Children.Add(drop);
        var start = PageBlocks.Str(block, "ref_id");
        var entry = new TextBox { Header = _l["studio.design.fieldRef"], Text = start, FlowDirection = FlowDirection.LeftToRight, HorizontalAlignment = HorizontalAlignment.Stretch };
        var error = LayoutView.Problem();
        var last = start;
        entry.TextChanged += (_, _) =>
        {
            if (entry.Text == last) return;
            last = entry.Text;
            (string? Kind, string Id)? parsed = last.Trim().Length > 0 ? PageBlocks.ParseFeatured(last) : (null, "");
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
                drop.SelectedIndex = p.Kind == "playlist" ? 1 : 0;
                syncing = false;
            }
        };
        box.Children.Add(Field(entry, Ui.Text(_l["studio.design.fieldRefHelp"], dim: true), error));
        box.Children.Add(Text("studio.design.fieldCaption", "caption", 300));
    }

    /// <summary>The style options the type offers: alignment, width, background and spacing.</summary>
    private FrameworkElement Style(JsonObject block)
    {
        var type = PageBlocks.Str(block, "type");
        var style = PageBlocks.Style(block);
        var grid = new Grid { ColumnSpacing = 12, RowSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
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
            if (n / 2 >= grid.RowDefinitions.Count) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetColumn(field, n % 2);
            Grid.SetRow(field, n / 2);
            grid.Children.Add(field);
            n++;
        }

        return grid;
    }
}
