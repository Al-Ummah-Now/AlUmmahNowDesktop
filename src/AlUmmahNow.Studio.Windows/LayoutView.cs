using System.ComponentModel;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Customization;
#if DEMO_HOOKS
using AlUmmahNow.Studio.Demo;
#endif
using AlUmmahNow.Studio.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace AlUmmahNow.Studio.WindowsApp;

/// <summary>
/// Customization → Layout (web LayoutTab): Sections (add, edit, delete and reorder the channel page's sections, then
/// publish the order) or Tabs (show, hide, order, and the tab the page opens on), and Preview channel page.
/// </summary>
internal sealed class LayoutView
{
    private readonly Localizer _l;
    private readonly LayoutViewModel _vm;
    private readonly RadioButtons _views;
    private readonly SectionsList _sections;
    private readonly TabsList _tabs;
    private bool _syncing;

    public LayoutView(Localizer l, LayoutViewModel vm, Func<XamlRoot?> root, Action<string> open)
    {
        _l = l;
        _vm = vm;
        vm.Sections.Confirm = ConfirmKeys.For(root, l);

        var page = new StackPanel { Spacing = 16 };
        page.Children.Add(Ui.Text(l["studio.layout.intro"], dim: true));
        var top = new Grid { ColumnSpacing = 12 };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _views = new RadioButtons { MaxColumns = 2, ItemsSource = new[] { l["studio.layout.sections"], l["studio.layout.tabs"] }, SelectedIndex = 0 };
        AutomationProperties.SetName(_views, l["studio.layout.viewsLabel"]);
        _views.SelectionChanged += (_, _) =>
        {
            if (!_syncing && _views.SelectedIndex >= 0) vm.View = _views.SelectedIndex == 1 ? "tabs" : "sections";
        };
        top.Children.Add(_views);
        var previewContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        previewContent.Children.Add(new FontIcon { Glyph = "", FontSize = 14 });
        previewContent.Children.Add(new TextBlock { Text = l["studio.layout.preview"] });
        var preview = new HyperlinkButton { Content = previewContent, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(preview, l["studio.layout.preview"]);
        preview.Click += (_, _) =>
        {
            if (vm.PreviewUrl is { } url) open(url);
        };
        Grid.SetColumn(preview, 1);
        top.Children.Add(preview);
        page.Children.Add(top);

        _sections = new SectionsList(l, vm.Sections, root);
        _tabs = new TabsList(l, vm.Tabs);
        page.Children.Add(_sections.Root);
        page.Children.Add(_tabs.Root);
        Root = page;
        vm.PropertyChanged += (_, _) => Render();
        Render();
    }

    public FrameworkElement Root { get; }

    public LayoutViewModel Vm => _vm;

    public SectionsList Sections => _sections;

    private void Render()
    {
        _syncing = true;
        _views.SelectedIndex = _vm.ShowsTabs ? 1 : 0;
        _sections.Root.Visibility = _vm.ShowsTabs ? Visibility.Collapsed : Visibility.Visible;
        _tabs.Root.Visibility = _vm.ShowsTabs ? Visibility.Visible : Visibility.Collapsed;
        _syncing = false;
    }

    /// <summary>A section's icon (the web's lucide icon, as a Segoe one).</summary>
    public static string GlyphOf(string labelKey) => labelKey switch
    {
        ChannelSectionTypes.Spotlight => "",
        ChannelSectionTypes.FeaturedVideos => "",
        ChannelSectionTypes.RecentUploads => "",
        ChannelSectionTypes.PopularUploads => "",
        ChannelSectionTypes.Shorts or "shorts_popular" => "",
        ChannelSectionTypes.LiveStreams => "",
        "live_streams_past" => "",
        ChannelSectionTypes.LikedVideos => "",
        ChannelSectionTypes.SinglePlaylist => "",
        ChannelSectionTypes.MultiplePlaylists => "",
        ChannelSectionTypes.CreatedPlaylists => "",
        ChannelSectionTypes.FeaturedChannels => "",
        ChannelSectionTypes.SubscribedChannels => "",
        ChannelSectionTypes.CommunityPosts => "",
        _ => "",
    };

    public static Button IconButton(string glyph, string name, Action click)
    {
        var button = new Button { Content = new FontIcon { Glyph = glyph, FontSize = 14 }, Padding = new Thickness(8), VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(button, name);
        ToolTipService.SetToolTip(button, name);
        button.Click += (_, _) => click();
        return button;
    }

    public static void Shown(UIElement e, bool shown) => e.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;

    public static TextBlock Problem()
    {
        var t = Ui.Text("");
        t.Foreground = Ui.Brush("SystemFillColorCriticalBrush");
        Ui.Status(t, null);
        return t;
    }

#if DEMO_HOOKS
    /// <summary>The Layout review frames (LayoutScenes): the list, an unpublished order, tabs, the cards, a form, errors, an edit.</summary>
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
            case "layout-add":
                Ui.Observe(_sections.AddAsync(), "AddAsync");
                await Task.Delay(150);
                return _sections.Dialog is { Form: null };
            case "layout-form":
            case "layout-errors":
            {
                Ui.Observe(_sections.AddAsync(), "AddAsync");
                await Task.Delay(150);
                var form = _sections.Dialog?.Choose(scene == "layout-form" ? ChannelSectionTypes.FeaturedChannels : ChannelSectionTypes.MultiplePlaylists);
                return form != null && await (scene == "layout-form" ? LayoutScenes.FormAsync(form, _l.IsRtl) : LayoutScenes.ErrorsAsync(_vm.Sections, form));
            }
            case "layout-edit":
            {
                var section = _vm.Sections.Sections.FirstOrDefault(s => s.Type == ChannelSectionTypes.FeaturedVideos);
                if (section == null) return false;
                Ui.Observe(_sections.EditAsync(section), "EditAsync");
                await Task.Delay(150);
                return _sections.Dialog?.Form is { } form && await LayoutScenes.EditAsync(form);
            }
            default:
                return _vm.Sections.Sections.Count > 0;
        }
    }
#endif
}

/// <summary>Layout → Sections.</summary>
internal sealed class SectionsList
{
    private readonly Localizer _l;
    private readonly SectionsViewModel _vm;
    private readonly Func<XamlRoot?> _root;
    private readonly TextBlock _loading;
    private readonly StackPanel _failed = new() { Spacing = 8 };
    private readonly StackPanel _ready = new() { Spacing = 12 };
    private readonly Button _publish;
    private readonly TextBlock _note = Ui.Text("");
    private readonly TextBlock _error = LayoutView.Problem();
    private readonly TextBlock _count = Ui.Text("", dim: true);
    private readonly StackPanel _list = new() { Spacing = 8 };
    private readonly Button _add;
    private readonly TextBlock _max;

    public SectionsList(Localizer l, SectionsViewModel vm, Func<XamlRoot?> root)
    {
        _l = l;
        _vm = vm;
        _root = root;
        var panel = new StackPanel { Spacing = 12 };
        _loading = Ui.Text(l["state.loading"], dim: true);
        panel.Children.Add(_loading);
        _failed.Children.Add(Ui.Text(l["studio.sections.loadFailed"]));
        _failed.Children.Add(Ui.Button(l["studio.shell.retry"], () => vm.RetryAsync()));
        panel.Children.Add(_failed);
        panel.Children.Add(_ready);

        var head = new Grid { ColumnSpacing = 12 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel { Spacing = 4 };
        text.Children.Add(Ui.Heading(l["studio.sections.title"]));
        text.Children.Add(Ui.Text(l.Format("studio.sections.description", l.Plural("studio.sections.sectionCount", SectionRules.MaxSections)), dim: true));
        head.Children.Add(text);
        _publish = Ui.Button(l["studio.sections.publish"], () => vm.PublishAsync(), id: "SectionsPublish");
        _publish.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_publish, 1);
        head.Children.Add(_publish);
        _ready.Children.Add(head);
        _note.Foreground = Ui.Brush("SystemFillColorSuccessBrush");
        AutomationProperties.SetLiveSetting(_note, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        _ready.Children.Add(_note);
        _ready.Children.Add(_error);
        _ready.Children.Add(_count);
        _ready.Children.Add(_list);
        _add = Ui.Button(l["studio.sections.addSection"], () => AddAsync(), id: "SectionsAdd");
        _add.HorizontalAlignment = HorizontalAlignment.Stretch;
        _ready.Children.Add(_add);
        _max = Ui.Text(l["studio.sections.maxReached"]);
        _ready.Children.Add(_max);
        Root = panel;

        vm.PropertyChanged += (_, _) => Render();
        vm.Sections.CollectionChanged += (_, _) => Rows();
        Rows();
        Render();
    }

    public FrameworkElement Root { get; }

    /// <summary>The section dialog open now (review scenes).</summary>
    public SectionDialog? Dialog { get; private set; }

    private void Render()
    {
        LayoutView.Shown(_loading, _vm.Load == LayoutLoad.Loading);
        LayoutView.Shown(_failed, _vm.Load == LayoutLoad.Error);
        LayoutView.Shown(_ready, _vm.Load == LayoutLoad.Ready);
        _publish.Content = _vm.IsPublishing ? _l["studio.sections.publishing"] : _l["studio.sections.publish"];
        _publish.IsEnabled = _vm.HasChanges && !_vm.IsPublishing;
        _publish.Style = _vm.HasChanges ? (Style)Application.Current.Resources["AccentButtonStyle"] : null;
        Ui.Status(_note, _vm.NoteKey is { } n ? _l[n] : null);
        Ui.Status(_error, _vm.ErrorKey is { } e ? _l[e] : null);
        var max = _l.Plural("studio.sections.sectionCount", SectionRules.MaxSections);
        var count = _vm.Sections.Count == 0 ? _l.Format("studio.sections.noneUsed", max) : _l.Format("studio.sections.used", _vm.Sections.Count, max);
        _count.Text = _vm.HasChanges ? count + "  " + _l["studio.sections.unpublishedChanges"] : count;
        LayoutView.Shown(_add, _vm.CanAdd);
        LayoutView.Shown(_max, _vm.MaxReached);
    }

    private void Rows()
    {
        _list.Children.Clear();
        if (_vm.Sections.Count == 0)
        {
            var empty = Ui.Text(_l["studio.sections.empty"], dim: true);
            empty.HorizontalAlignment = HorizontalAlignment.Center;
            empty.Margin = new Thickness(0, 24, 0, 24);
            _list.Children.Add(LanternGlass.Card(empty));
        }

        for (var i = 0; i < _vm.Sections.Count; i++) _list.Children.Add(Row(i, _vm.Sections[i]));
        Render();
    }

    private UIElement Row(int index, ChannelSection section)
    {
        var labelKey = SectionRules.LabelKey(section);
        var typeLabel = _l["studio.sections.type." + labelKey];
        var title = SectionRules.ResolveTitle(section.TitleIn(_l.Language), typeLabel);
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        UIElement lead;
        if (SectionRules.IsPinned(section))
        {
            var pin = new FontIcon { Glyph = "", FontSize = 16, Width = 76, Foreground = Ui.Brush("TextFillColorSecondaryBrush") };
            AutomationProperties.SetName(pin, _l["studio.sections.pinnedFirst"]);
            ToolTipService.SetToolTip(pin, _l["studio.sections.pinnedFirst"]);
            lead = pin;
        }
        else
        {
            var moves = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            var up = LayoutView.IconButton("", _l.Format("studio.sections.form.moveUp", title), () => _vm.Move(index, -1));
            up.IsEnabled = _vm.CanMove(index, -1);
            var down = LayoutView.IconButton("", _l.Format("studio.sections.form.moveDown", title), () => _vm.Move(index, 1));
            down.IsEnabled = _vm.CanMove(index, 1);
            moves.Children.Add(up);
            moves.Children.Add(down);
            lead = moves;
        }

        row.Children.Add(lead);
        var icon = new Border
        {
            Width = 36, Height = 36, CornerRadius = new CornerRadius(6), VerticalAlignment = VerticalAlignment.Center,
            Background = Ui.Brush("AccentFillColorTertiaryBrush"),
            Child = new FontIcon { Glyph = LayoutView.GlyphOf(labelKey), FontSize = 18, Foreground = Ui.Brush("TextOnAccentFillColorPrimaryBrush") },
        };
        Grid.SetColumn(icon, 1);
        row.Children.Add(icon);

        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        line.Children.Add(new TextBlock { Text = title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        var hint = _l["studio.sections.hint." + (section.EmptyHint ?? "noContent")];
        if (section.IsHidden)
        {
            var badge = new Border
            {
                CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 1, 8, 1), BorderThickness = new Thickness(1),
                BorderBrush = Ui.Brush("CardStrokeColorDefaultBrush"), Background = Ui.Brush("ControlFillColorSecondaryBrush"),
                Child = new TextBlock { Text = _l["studio.sections.hidden"], FontSize = 12, Foreground = Ui.Brush("TextFillColorSecondaryBrush") },
            };
            ToolTipService.SetToolTip(badge, hint);
            line.Children.Add(badge);
        }

        text.Children.Add(line);
        var (key, n) = SectionRules.Summary(section);
        var summary = n > 0 ? _l.Format(key, n) : _l[key];
        text.Children.Add(Ui.Text(title != typeLabel ? _l.Format("studio.sections.join", typeLabel, summary) : summary, dim: true));
        if (section.IsHidden)
        {
            var why = Ui.Text(hint, dim: true);
            why.FontSize = 12;
            text.Children.Add(why);
        }

        Grid.SetColumn(text, 2);
        row.Children.Add(text);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        actions.Children.Add(LayoutView.IconButton("", _l.Format("studio.sections.editNamed", title), () => Ui.Observe(EditAsync(section), "EditAsync")));
        var delete = LayoutView.IconButton("", _l.Format("studio.sections.deleteNamed", title), () => Ui.Observe(_vm.DeleteAsync(section), "DeleteAsync"));
        ((FontIcon)delete.Content).Foreground = Ui.Brush("SystemFillColorCriticalBrush");
        actions.Children.Add(delete);
        Grid.SetColumn(actions, 3);
        row.Children.Add(actions);
        return LanternGlass.Card(row);
    }

    /// <summary>Add section: the cards, then the chosen type's settings.</summary>
    public Task AddAsync()
    {
        if (_root() is not { } root) return Task.CompletedTask;
        Dialog = new SectionDialog(_l, _vm, null, root);
        return Dialog.ShowAsync();
    }

    /// <summary>Edit section: its settings.</summary>
    public Task EditAsync(ChannelSection section)
    {
        if (_root() is not { } root) return Task.CompletedTask;
        Dialog = new SectionDialog(_l, _vm, section, root);
        return Dialog.ShowAsync();
    }
}

/// <summary>Add section (the cards, then the form) or Edit section (the form), in one dialog.</summary>
internal sealed class SectionDialog
{
    private readonly Localizer _l;
    private readonly SectionsViewModel _vm;
    private readonly ContentDialog _dialog;
    private readonly StackPanel _body = new() { Spacing = 16 };
    private readonly TextBlock _lede = Ui.Text("", dim: true);
    private readonly bool _editing;

    public SectionDialog(Localizer l, SectionsViewModel vm, ChannelSection? section, XamlRoot root)
    {
        _l = l;
        _vm = vm;
        _editing = section != null;
        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(_lede);
        content.Children.Add(_body);
        _dialog = LanternGlass.Dialog(new ContentDialog
        {
            XamlRoot = root,
            Content = new ScrollViewer { Content = content, MaxHeight = 560, Padding = new Thickness(0, 0, 12, 0) },
            CloseButtonText = l["common.cancel"],
            FlowDirection = l.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
            Resources = { ["ContentDialogMaxWidth"] = 720.0 },
        }, destructive: false);
        _dialog.PrimaryButtonClick += (_, args) => Ui.Observe(async () =>
        {
            if (Form is not { } form) return;
            var deferral = args.GetDeferral();
            try
            {
                args.Cancel = !await _vm.SubmitAsync(form);
            }
            finally
            {
                deferral.Complete();
            }
        }, "submit channel layout section");
        _dialog.CloseButtonClick += (_, args) =>
        {
            // Back from a new section's settings: the cards again
            if (!_editing && Form != null)
            {
                args.Cancel = true;
                Cards();
            }
        };
        if (section != null && vm.EditForm(section) is { } editing) ShowForm(editing);
        else Cards();
    }

    /// <summary>The form on screen (review scenes and tests).</summary>
    public SectionFormViewModel? Form { get; private set; }

    public async Task ShowAsync()
    {
        try
        {
            await _dialog.ShowAsync();
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            // Another dialog is open
        }
    }

    private void Cards()
    {
        Form = null;
        _dialog.Title = _l["studio.sections.addChannelSection"];
        _dialog.PrimaryButtonText = "";
        _dialog.CloseButtonText = _l["common.cancel"];
        _dialog.DefaultButton = ContentDialogButton.None;
        _lede.Text = _l["studio.sections.chooseSectionType"];
        LayoutView.Shown(_lede, true);
        _body.Children.Clear();
        foreach (var (group, choices) in _vm.Choices())
        {
            var box = new StackPanel { Spacing = 8 };
            box.Children.Add(Ui.Heading(_l["studio.sections.group." + group]));
            // Two cards a row, each as tall as its text
            var grid = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (var i = 0; i < choices.Count; i++)
            {
                if (i % 2 == 0) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var card = Card(choices[i]);
                Grid.SetRow((FrameworkElement)card, i / 2);
                Grid.SetColumn((FrameworkElement)card, i % 2);
                grid.Children.Add(card);
            }

            box.Children.Add(grid);
            _body.Children.Add(box);
        }
    }

    private UIElement Card(SectionChoice choice)
    {
        var key = choice.Card.Key;
        var isPrivate = SectionRules.ConsentRequired.Contains(choice.Card.Type);
        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(new FontIcon { Glyph = LayoutView.GlyphOf(key), FontSize = 20, VerticalAlignment = VerticalAlignment.Top, Foreground = Ui.Brush("AccentTextFillColorPrimaryBrush") });
        var text = new StackPanel { Spacing = 2 };
        text.Children.Add(new TextBlock { Text = _l["studio.sections.type." + key], FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        var desc = choice.Available ? _l["studio.sections.desc." + key] : _l["studio.sections.alreadyAdded"];
        text.Children.Add(Ui.Text(desc, dim: true));
        if (isPrivate)
        {
            var tag = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            tag.Children.Add(new FontIcon { Glyph = "", FontSize = 12 });
            tag.Children.Add(new TextBlock { Text = _l["studio.sections.privateData"], FontSize = 12 });
            text.Children.Add(tag);
        }

        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        var button = new Button
        {
            Content = row, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Padding = new Thickness(12), VerticalAlignment = VerticalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Top,
            IsEnabled = choice.Available, MinHeight = 76,
        };
        var name = _l.Format("studio.sections.join", _l["studio.sections.type." + key], desc);
        if (isPrivate) name = _l.Format("studio.sections.join", name, _l["studio.sections.privateData"]);
        AutomationProperties.SetName(button, name);
        button.Click += (_, _) =>
        {
            if (_vm.NewForm(choice) is { } form) ShowForm(form);
        };
        return button;
    }

    /// <summary>Opens a card's form (review scenes).</summary>
    public SectionFormViewModel? Choose(string labelKey)
    {
        var choices = _vm.Choices().SelectMany(g => g.Choices).ToList();
        var choice = choices.FirstOrDefault(c => c.Card.Key == labelKey && c.Available) ?? choices.FirstOrDefault(c => c.Card.Type == labelKey && c.Available);
        if (choice != null && _vm.NewForm(choice) is { } form) ShowForm(form);
        return Form;
    }

    private void ShowForm(SectionFormViewModel form)
    {
        Form = form;
        _dialog.Title = _editing ? _l["studio.sections.editSection"] : _l["studio.sections.type." + form.LabelKey];
        _lede.Text = _editing ? "" : _l["studio.sections.desc." + form.LabelKey];
        LayoutView.Shown(_lede, !_editing);
        _dialog.CloseButtonText = _editing ? _l["common.cancel"] : _l["studio.sections.back"];
        _dialog.PrimaryButtonText = _l[form.SubmitKey];
        _dialog.DefaultButton = ContentDialogButton.Primary;
        form.PropertyChanged += (_, e) =>
        {
            if (!ReferenceEquals(Form, form)) return;
            if (e.PropertyName is nameof(SectionFormViewModel.SubmitKey) or nameof(SectionFormViewModel.IsSaving))
            {
                _dialog.PrimaryButtonText = _l[form.SubmitKey];
                _dialog.IsPrimaryButtonEnabled = !form.IsSaving;
            }
        };
        _body.Children.Clear();
        _body.Children.Add(new SectionFormView(_l, form).Root);
        foreach (var picker in form.Pickers) Ui.Observe(picker.OpenAsync(), "OpenAsync");
    }
}

/// <summary>The settings of a section (web SectionForm); the dialog's buttons send or go back.</summary>
internal sealed class SectionFormView
{
    private readonly Localizer _l;
    private readonly SectionFormViewModel _vm;
    private readonly TextBox? _title;
    private readonly TextBlock _titleNote = Ui.Text("", dim: true);
    private readonly Dictionary<string, TextBlock> _errors = new();
    private readonly CheckBox? _consent;
    private readonly ComboBox? _count;
    private readonly FrameworkElement? _countRow;
    private readonly TextBlock _server = LayoutView.Problem();
    private IReadOnlyList<int> _countChoices = Array.Empty<int>();
    private bool _syncing;

    public SectionFormView(Localizer l, SectionFormViewModel vm)
    {
        _l = l;
        _vm = vm;
        var root = new StackPanel { Spacing = 18 };
        if (vm.ShowsTitle)
        {
            var label = l["studio.sections.form.sectionTitle"] + (vm.NeedsTitle ? " *" : "");
            _title = new TextBox
            {
                Header = label, Text = vm.Title, MaxLength = SectionRules.MaxTitle,
                PlaceholderText = vm.NeedsTitle ? "" : l["studio.sections.type." + vm.LabelKey],
            };
            AutomationProperties.SetName(_title, l["studio.sections.form.sectionTitle"]);
            AutomationProperties.SetAutomationId(_title, "SectionTitle");
            _title.TextChanged += (_, _) =>
            {
                if (!_syncing) vm.Title = _title.Text;
            };
            var box = new StackPanel { Spacing = 4 };
            box.Children.Add(_title);
            box.Children.Add(_titleNote);
            root.Children.Add(box);
        }

        if (vm.Videos is { } videos) root.Children.Add(Fieldset(l["studio.sections.form.pickVideos"], null, "videos", new PickerView(l, videos, l["studio.sections.form.videos"]).Root));
        if (vm.IsSpotlight)
        {
            root.Children.Add(Fieldset(l["studio.sections.form.spotlightTrailer"], l["studio.sections.form.spotlightTrailerHint"], "spotlight",
                new PickerView(l, vm.Trailer!, l["studio.sections.form.spotlightTrailer"]).Root));
            root.Children.Add(Fieldset(l["studio.sections.form.spotlightReturning"], l["studio.sections.form.spotlightReturningHint"], null,
                new PickerView(l, vm.Returning!, l["studio.sections.form.spotlightReturning"]).Root));
        }

        if (vm.Playlists is { } playlists)
        {
            root.Children.Add(Fieldset(playlists.Single ? l["studio.sections.form.pickPlaylist"] : l["studio.sections.form.pickPlaylists"], null, "playlists",
                new PickerView(l, playlists, l["studio.sections.form.playlists"]).Root));
        }

        if (vm.Channels is { } channels) root.Children.Add(Fieldset(l["studio.sections.form.channels"], null, "channels", new PickerView(l, channels, l["studio.sections.form.channels"]).Root));

        if (vm.ShowsShortsSort)
        {
            root.Children.Add(Choice(l["studio.sections.form.sort"], vm.ShortsSort, new[] { ("latest", l["studio.sections.form.sortLatest"]), ("popular", l["studio.sections.form.sortPopular"]) },
                v => vm.ShortsSort = v, vm.ShortsSortEnabled));
        }

        if (vm.ShowsPostMode)
        {
            root.Children.Add(Choice(l["studio.sections.form.postMode"], vm.PostMode, new[] { ("latest", l["studio.sections.form.postLatest"]), ("pinned", l["studio.sections.form.postPinned"]) },
                v => vm.PostMode = v, true));
        }

        if (vm.ShowsCount || vm.ShowsPostMode)
        {
            _count = new ComboBox { Header = l[vm.CountLabelKey], MinWidth = 160 };
            AutomationProperties.SetName(_count, l[vm.CountLabelKey]);
            _count.SelectionChanged += (_, _) =>
            {
                if (_syncing) return;
                var i = _count.SelectedIndex;
                if (i >= 0 && i < _countChoices.Count) vm.ItemCount = _countChoices[i];
            };
            _countRow = _count;
            root.Children.Add(_count);
        }

        if (vm.NeedsConsent)
        {
            var card = new StackPanel { Spacing = 4 };
            _consent = new CheckBox { Content = l["studio.sections.form.consentLabel"], IsChecked = vm.Consent, IsEnabled = vm.CanGrantConsent };
            AutomationProperties.SetHelpText(_consent, l[vm.ConsentTextKey]);
            _consent.Click += (_, _) =>
            {
                if (!_syncing) vm.Consent = _consent.IsChecked == true;
            };
            card.Children.Add(_consent);
            var text = Ui.Text(l[vm.ConsentTextKey], dim: true);
            text.Margin = new Thickness(28, 0, 0, 0);
            card.Children.Add(text);
            card.Children.Add(Error("consent"));
            root.Children.Add(LanternGlass.Card(card));
        }

        AutomationProperties.SetLiveSetting(_server, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Assertive);
        root.Children.Add(_server);
        Root = root;
        vm.PropertyChanged += OnChanged;
        Render();
    }

    public FrameworkElement Root { get; }

    private void OnChanged(object? sender, PropertyChangedEventArgs e) => Render();

    private TextBlock Error(string field)
    {
        var label = LayoutView.Problem();
        _errors[field] = label;
        return label;
    }

    private UIElement Fieldset(string legend, string? hint, string? errorField, UIElement picker)
    {
        var box = new StackPanel { Spacing = 8 };
        box.Children.Add(new TextBlock { Text = legend, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        if (hint != null) box.Children.Add(Ui.Text(hint, dim: true));
        box.Children.Add(picker);
        if (errorField != null) box.Children.Add(Error(errorField));
        return box;
    }

    private static UIElement Choice(string legend, string value, (string Value, string Label)[] options, Action<string> set, bool enabled)
    {
        var radios = new RadioButtons
        {
            Header = legend, MaxColumns = options.Length, IsEnabled = enabled,
            ItemsSource = options.Select(o => o.Label).ToList(),
            SelectedIndex = Array.FindIndex(options, o => o.Value == value),
        };
        AutomationProperties.SetName(radios, legend);
        radios.SelectionChanged += (_, _) =>
        {
            if (radios.SelectedIndex >= 0) set(options[radios.SelectedIndex].Value);
        };
        return radios;
    }

    private void Render()
    {
        _syncing = true;
        if (_title != null)
        {
            if (_title.Text != _vm.Title) _title.Text = _vm.Title;
            var titleError = _vm.ErrorOf("title");
            _titleNote.Text = titleError != null ? _l[titleError] : _l[_vm.NeedsTitle ? "studio.sections.form.titleRequiredHint" : "studio.sections.form.titleOptional"];
            _titleNote.Foreground = titleError != null ? Ui.Brush("SystemFillColorCriticalBrush") : Ui.Brush("TextFillColorSecondaryBrush");
            if (titleError != null) _title.BorderBrush = Ui.Brush("SystemFillColorCriticalBrush");
            else _title.ClearValue(Control.BorderBrushProperty);
        }

        foreach (var (field, label) in _errors) Ui.Status(label, _vm.ErrorOf(field) is { } k ? _l[k] : null);
        if (_count != null && _countRow != null)
        {
            LayoutView.Shown(_countRow, _vm.ShowsCount);
            if (!_countChoices.SequenceEqual(_vm.CountChoices))
            {
                _countChoices = _vm.CountChoices;
                _count.ItemsSource = _countChoices.Select(n => _l.Number(n)).ToList();
            }

            var index = _countChoices.ToList().IndexOf(_vm.ItemCount);
            if (_count.SelectedIndex != index) _count.SelectedIndex = index;
        }

        if (_consent != null && (_consent.IsChecked == true) != _vm.Consent) _consent.IsChecked = _vm.Consent;
        Ui.Status(_server, _vm.ServerErrorKey is { } s ? _l[s] : null);
        _syncing = false;
    }
}

/// <summary>A picker: the picked items in order (move, remove), the count, the search and its list, and (videos) a link.</summary>
internal sealed class PickerView
{
    private readonly Localizer _l;
    private readonly PickerViewModel _vm;
    private readonly StackPanel _selected = new() { Spacing = 6 };
    private readonly TextBlock _count = Ui.Text("", dim: true);
    private readonly TextBox _search;
    private readonly StackPanel _options = new() { Spacing = 2 };
    private readonly TextBlock _empty;
    private readonly StackPanel _failed = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    private readonly Button _more;
    private readonly TextBlock _loading;
    private readonly TextBox? _paste;
    private readonly Button? _addPasted;
    private readonly TextBlock? _pasteError;
    private bool _syncing;

    public PickerView(Localizer l, PickerViewModel vm, string listLabel)
    {
        _l = l;
        _vm = vm;
        var root = new StackPanel { Spacing = 8 };
        AutomationProperties.SetName(_selected, listLabel);
        root.Children.Add(_selected);
        root.Children.Add(_count);
        _search = new TextBox { PlaceholderText = l[vm.SearchKey] };
        AutomationProperties.SetName(_search, l[vm.SearchKey]);
        _search.TextChanged += (_, _) =>
        {
            if (!_syncing) vm.Query = _search.Text;
        };
        root.Children.Add(_search);
        if (vm.Kind == PickerKind.Channel) root.Children.Add(Ui.Text(l["studio.sections.form.searchChannelsHint"], dim: true));

        var list = new StackPanel { Spacing = 2, Padding = new Thickness(4) };
        AutomationProperties.SetName(_options, listLabel);
        list.Children.Add(_options);
        _loading = Ui.Text(l["studio.sections.form.loading"], dim: true);
        list.Children.Add(_loading);
        _empty = Ui.Text(l[vm.EmptyKey], dim: true);
        list.Children.Add(_empty);
        _failed.Children.Add(Ui.Text(l["studio.sections.form.loadFailed"]));
        _failed.Children.Add(Ui.Button(l["studio.shell.retry"], () => vm.ReloadAsync()));
        list.Children.Add(_failed);
        _more = Ui.Button(l["studio.sections.form.loadMore"], () => vm.MoreAsync());
        list.Children.Add(_more);
        root.Children.Add(new Border
        {
            Child = new ScrollViewer { Content = list, MaxHeight = 240 },
            BorderBrush = Ui.Brush("CardStrokeColorDefaultBrush"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
            Background = Ui.Brush("CardBackgroundFillColorDefaultBrush"),
        });

        if (vm.Kind == PickerKind.Video)
        {
            _paste = new TextBox { Header = l["studio.sections.form.pasteVideo"], FlowDirection = FlowDirection.LeftToRight };
            AutomationProperties.SetName(_paste, l["studio.sections.form.pasteVideo"]);
            _paste.TextChanged += (_, _) =>
            {
                if (!_syncing) vm.Paste = _paste.Text;
            };
            _paste.KeyDown += (_, e) =>
            {
                if (e.Key == global::Windows.System.VirtualKey.Enter)
                {
                    e.Handled = true;
                    Ui.Observe(vm.AddPastedAsync(), "AddPastedAsync");
                }
            };
            _addPasted = Ui.Button(l["studio.sections.form.addPasted"], () => vm.AddPastedAsync());
            _addPasted.VerticalAlignment = VerticalAlignment.Bottom;
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(_paste);
            Grid.SetColumn(_addPasted, 1);
            row.Children.Add(_addPasted);
            root.Children.Add(row);
            _pasteError = LayoutView.Problem();
            root.Children.Add(_pasteError);
        }

        Root = root;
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

    public FrameworkElement Root { get; }

    private static FrameworkElement Picture(SectionItem item)
    {
        if (item.Round) return LanternGlass.Avatar(Initials.For(item.Label), item.ThumbnailUrl, 32, person: false);
        var tile = new Border { Width = 64, Height = 36, CornerRadius = new CornerRadius(4), Background = Ui.Brush("ControlFillColorSecondaryBrush") };
        if (item.ThumbnailUrl is { Length: > 0 } url && Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            var picture = LanternGlass.Picture(new BitmapImage(uri), new CornerRadius(4));
            picture.Width = 64;
            picture.Height = 36;
            tile.Child = picture;
        }

        return tile;
    }

    private void Selected()
    {
        _selected.Children.Clear();
        LayoutView.Shown(_selected, _vm.Selected.Count > 0);
        for (var i = 0; i < _vm.Selected.Count; i++)
        {
            var index = i;
            var item = _vm.Selected[i];
            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(Picture(item));
            var name = new TextBlock { Text = item.Label, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            Grid.SetColumn(name, 1);
            row.Children.Add(name);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            if (!_vm.Single)
            {
                var up = LayoutView.IconButton("", _l.Format("studio.sections.form.moveUp", item.Label), () => _vm.MoveUp(index));
                up.IsEnabled = index > 0;
                var down = LayoutView.IconButton("", _l.Format("studio.sections.form.moveDown", item.Label), () => _vm.MoveDown(index));
                down.IsEnabled = index < _vm.Selected.Count - 1;
                actions.Children.Add(up);
                actions.Children.Add(down);
            }

            actions.Children.Add(LayoutView.IconButton("", _l.Format("studio.sections.form.remove", item.Label), () => _vm.Remove(index)));
            Grid.SetColumn(actions, 2);
            row.Children.Add(actions);
            _selected.Children.Add(new Border
            {
                Child = row, Padding = new Thickness(8, 6, 8, 6), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1),
                BorderBrush = Ui.Brush("CardStrokeColorDefaultBrush"), Background = Ui.Brush("CardBackgroundFillColorDefaultBrush"),
            });
        }
    }

    private void Options()
    {
        _options.Children.Clear();
        foreach (var item in _vm.Options)
        {
            var selected = _vm.IsSelected(item);
            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(Picture(item));
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = item.Label, TextTrimming = TextTrimming.CharacterEllipsis });
            var subtitle = selected && _vm.Kind == PickerKind.Channel
                ? (string.IsNullOrEmpty(item.Subtitle) ? _l["studio.sections.form.alreadyAdded"] : _l.Format("studio.sections.join", _l["studio.sections.form.alreadyAdded"], item.Subtitle))
                : item.Subtitle;
            if (!string.IsNullOrEmpty(subtitle))
            {
                var sub = Ui.Text(subtitle!, dim: true);
                sub.FontSize = 12;
                text.Children.Add(sub);
            }

            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            if (selected)
            {
                var check = new FontIcon { Glyph = "", FontSize = 14, Foreground = Ui.Brush("AccentTextFillColorPrimaryBrush"), VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(check, 2);
                row.Children.Add(check);
            }

            var button = new Button
            {
                Content = row, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Background = Ui.Brush("SubtleFillColorTransparentBrush"), BorderThickness = new Thickness(0), Padding = new Thickness(6),
                IsEnabled = !_vm.IsDisabled(item),
            };
            var spoken = string.IsNullOrEmpty(subtitle) ? item.Label : _l.Format("studio.sections.join", item.Label, subtitle!);
            AutomationProperties.SetName(button, selected ? _l.Format("studio.sections.join", _l["studio.sections.form.picked"], spoken) : spoken);
            button.Click += (_, _) => _vm.Toggle(item);
            _options.Children.Add(button);
        }

        Render();
    }

    private void Render()
    {
        _syncing = true;
        if (_search.Text != _vm.Query) _search.Text = _vm.Query;
        LayoutView.Shown(_count, _vm.ShowsCount);
        _count.Text = _vm.Full ? _l["studio.sections.form.maxReached"] : _l.Format("studio.sections.form.selectedCount", _vm.Selected.Count, _vm.Max);
        LayoutView.Shown(_loading, _vm.IsLoading);
        LayoutView.Shown(_empty, !_vm.IsLoading && !_vm.LoadFailed && _vm.Options.Count == 0);
        LayoutView.Shown(_failed, _vm.LoadFailed);
        LayoutView.Shown(_more, _vm.HasMore && !_vm.IsLoading);
        if (_paste != null)
        {
            if (_paste.Text != _vm.Paste) _paste.Text = _vm.Paste;
            _addPasted!.IsEnabled = _vm.CanAddPasted;
            Ui.Status(_pasteError!, _vm.PasteError ? _l["studio.sections.form.pastedNotFound"] : null);
        }

        _syncing = false;
    }
}

/// <summary>Layout → Tabs (web TabManagement).</summary>
internal sealed class TabsList
{
    private readonly Localizer _l;
    private readonly TabsViewModel _vm;
    private readonly TextBlock _loading;
    private readonly StackPanel _failed = new() { Spacing = 8 };
    private readonly StackPanel _ready = new() { Spacing = 12 };
    private readonly Button _save;
    private readonly TextBlock _note = Ui.Text("");
    private readonly TextBlock _info;
    private readonly StackPanel _list = new() { Spacing = 8 };

    public TabsList(Localizer l, TabsViewModel vm)
    {
        _l = l;
        _vm = vm;
        var panel = new StackPanel { Spacing = 12 };
        _loading = Ui.Text(l["state.loading"], dim: true);
        panel.Children.Add(_loading);
        _failed.Children.Add(Ui.Text(l["studio.tabs.loadFailed"]));
        _failed.Children.Add(Ui.Button(l["studio.shell.retry"], () => vm.RetryAsync()));
        panel.Children.Add(_failed);
        panel.Children.Add(_ready);
        var head = new Grid { ColumnSpacing = 12 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel { Spacing = 4 };
        text.Children.Add(Ui.Heading(l["studio.tabs.title"]));
        text.Children.Add(Ui.Text(l["studio.tabs.description"], dim: true));
        head.Children.Add(text);
        _save = Ui.Button(l["studio.tabs.saveChanges"], () => vm.SaveAsync(), id: "TabsSave");
        _save.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(_save, 1);
        head.Children.Add(_save);
        _ready.Children.Add(head);
        AutomationProperties.SetLiveSetting(_note, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        _ready.Children.Add(_note);
        _info = Ui.Text(l["studio.tabs.defaultMustBeVisible"], dim: true);
        _ready.Children.Add(_info);
        _ready.Children.Add(_list);
        Root = panel;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TabsViewModel.DefaultTab)) Rows();
            Render();
        };
        vm.Tabs.CollectionChanged += (_, _) => Rows();
        Rows();
        Render();
    }

    public FrameworkElement Root { get; }

    private void Render()
    {
        LayoutView.Shown(_loading, _vm.Load == LayoutLoad.Loading);
        LayoutView.Shown(_failed, _vm.Load == LayoutLoad.Error);
        LayoutView.Shown(_ready, _vm.Load == LayoutLoad.Ready);
        _save.Content = _vm.IsSaving ? _l["studio.tabs.saving"] : _l["studio.tabs.saveChanges"];
        _save.IsEnabled = _vm.HasChanges && !_vm.IsSaving;
        _save.Style = _vm.HasChanges ? (Style)Application.Current.Resources["AccentButtonStyle"] : null;
        Ui.Status(_note, _vm.NoteKey is { } k ? _l[k] : null);
        _note.Foreground = _vm.NoteIsError ? Ui.Brush("SystemFillColorCriticalBrush") : Ui.Brush("SystemFillColorSuccessBrush");
        LayoutView.Shown(_info, _vm.HasChanges);
    }

    private void Rows()
    {
        _list.Children.Clear();
        for (var i = 0; i < _vm.Tabs.Count; i++) _list.Children.Add(Row(i, _vm.Tabs[i]));
    }

    private UIElement Row(int index, ChannelTab tab)
    {
        var name = tab.NameIn(_l.Language);
        var isDefault = tab.Id == _vm.DefaultTab;
        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var moves = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        var up = LayoutView.IconButton("", _l.Format("studio.sections.form.moveUp", name), () => _vm.Move(index, -1));
        up.IsEnabled = _vm.CanMove(index, -1);
        var down = LayoutView.IconButton("", _l.Format("studio.sections.form.moveDown", name), () => _vm.Move(index, 1));
        down.IsEnabled = _vm.CanMove(index, 1);
        moves.Children.Add(up);
        moves.Children.Add(down);
        row.Children.Add(moves);
        var text = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock
        {
            Text = name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = tab.Visible ? Ui.Brush("TextFillColorPrimaryBrush") : Ui.Brush("TextFillColorSecondaryBrush"),
        });
        if (!tab.Visible) text.Children.Add(new TextBlock { Text = _l["studio.tabs.hidden"], FontSize = 12, Foreground = Ui.Brush("TextFillColorSecondaryBrush"), VerticalAlignment = VerticalAlignment.Center });
        if (isDefault) text.Children.Add(new TextBlock { Text = _l["studio.tabs.defaultTab"], FontSize = 12, Foreground = Ui.Brush("AccentTextFillColorPrimaryBrush"), VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(text, 1);
        row.Children.Add(text);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        var canHide = _vm.CanHide(tab.Id);
        var eye = LayoutView.IconButton(tab.Visible ? "" : "", _l.Format(tab.Visible ? "studio.tabs.hideNamed" : "studio.tabs.showNamed", name), () => _vm.ToggleVisibility(tab.Id));
        eye.IsEnabled = canHide || !tab.Visible;
        ToolTipService.SetToolTip(eye, canHide || !tab.Visible ? _l["studio.tabs.toggleVisibility"] : _l["studio.tabs.cannotHideLast"]);
        actions.Children.Add(eye);
        var star = LayoutView.IconButton(isDefault ? "" : "", _l.Format("studio.tabs.setDefaultNamed", name), () => _vm.SetDefault(tab.Id));
        star.IsEnabled = tab.Visible && !isDefault;
        if (isDefault) ((FontIcon)star.Content).Foreground = Ui.Brush("AccentTextFillColorPrimaryBrush");
        ToolTipService.SetToolTip(star, tab.Visible ? _l.Format("studio.tabs.setDefaultNamed", name) : _l["studio.tabs.defaultMustBeVisible"]);
        actions.Children.Add(star);
        Grid.SetColumn(actions, 2);
        row.Children.Add(actions);
        return LanternGlass.Card(row);
    }
}
