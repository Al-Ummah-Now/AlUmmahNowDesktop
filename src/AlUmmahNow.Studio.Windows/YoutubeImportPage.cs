using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Theme;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.YoutubeImport;
using AlUmmahNow.Windowing;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace AlUmmahNow.Studio.WindowsApp;

/// <summary>
/// Studio → Move from YouTube (web YoutubeImportTab): connect, choose videos, add the Google Takeout files, check the
/// matches, import. The view model holds the wizard; this page draws its step again whenever it changes.
/// </summary>
internal sealed class YoutubeImportPage
{
    private const double ThumbWidth = 128, ThumbHeight = 72;

    private readonly Localizer _l;
    private readonly YoutubeImportViewModel _vm;
    private readonly Func<XamlRoot?> _root;
    private readonly Func<Task<IReadOnlyList<string>>> _pickFiles;
    private readonly Func<string, Task<string?>> _pickSave;
    private readonly YoutubeImportLinks _links;
    private readonly Action _showVideos;
    private readonly StackPanel _stepper = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
    private readonly StackPanel _body = new() { Spacing = 14 };
    private readonly TextBox _search = new();
    private readonly Dictionary<string, BitmapImage> _thumbs = new(StringComparer.Ordinal);
    private readonly DispatcherQueue _ui = DispatcherQueue.GetForCurrentThread();
    private string _pickTab = "videos";
    private bool _pending;
    private bool _syncing;

    public YoutubeImportPage(Localizer l, YoutubeImportViewModel vm, Func<XamlRoot?> root, Func<Task<IReadOnlyList<string>>> pickFiles, Func<string, Task<string?>> pickSave,
        YoutubeImportLinks links, Action showVideos)
    {
        _l = l;
        _vm = vm;
        _root = root;
        _pickFiles = pickFiles;
        _pickSave = pickSave;
        _links = links;
        _showVideos = showVideos;
        Root = new StackPanel { Spacing = 14, Padding = new Thickness(16, 4, 16, 16) };
        var title = Ui.Heading(l["studio.youtube.title"]);
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level1);
        Root.Children.Add(title);
        Root.Children.Add(Muted(l["studio.youtube.intro"]));
        AutomationProperties.SetName(_stepper, l["studio.youtube.steps.label"]);
        Root.Children.Add(_stepper);
        Root.Children.Add(_body);

        _search.PlaceholderText = l["studio.youtube.pick.search"];
        AutomationProperties.SetName(_search, l["studio.youtube.pick.search"]);
        _search.TextChanged += (_, _) =>
        {
            if (!_syncing) _vm.SetQuery(_search.Text);
        };

        _vm.Changed += (_, _) => Later();
        Render();
    }

    public StackPanel Root { get; }

    /// <summary>
    /// The page shows the model as it is: no render waiting and the last one drew its load state and step
    /// (the model can be ready while the page still shows its loading ring; CI's shots wait for this).
    /// </summary>
    public bool IsSettled => !_pending && _drawn == (_vm.Load, _vm.Step);

    private (ImportLoad Load, ImportStep Step)? _drawn;

    /// <summary>The cancel confirmation is open (review scene).</summary>
    public bool CancelAsked { get; private set; }

    /// <summary>The review scene <c>youtube-cancel</c>: the confirmation over the Import step.</summary>
    public void RunScene(string scene)
    {
        if (scene == "youtube-cancel") _ = CancelAsync();
    }

    private void Later()
    {
        if (_pending) return;
        _pending = true;
        _ui.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            _pending = false;
            Render();
        });
    }

    private FlowDirection Direction => _l.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    private void Render()
    {
        _drawn = (_vm.Load, _vm.Step);
        RenderStepper();
        if (_search.Parent is Panel holder) holder.Children.Remove(_search);
        _body.Children.Clear();
        switch (_vm.Load)
        {
            case ImportLoad.Loading:
                _body.Children.Add(new ProgressRing { IsActive = true, Width = 32, Height = 32, HorizontalAlignment = HorizontalAlignment.Left });
                return;
            case ImportLoad.Failed:
                if (_vm.IsHidden) return;
                var failed = new StackPanel { Spacing = 10 };
                failed.Children.Add(Error(_vm.LoadErrorKey ?? "studio.youtube.errors.load"));
                failed.Children.Add(Ui.Button(_l["studio.shell.retry"], () => _ = _vm.LoadAsync()));
                _body.Children.Add(LanternGlass.Card(failed));
                return;
        }

        switch (_vm.Step)
        {
            case ImportStep.Connect:
                RenderConnect();
                break;
            case ImportStep.Pick:
                RenderPick();
                break;
            case ImportStep.Files:
                _body.Children.Add(LanternGlass.Card(FilesPanel(resume: false)));
                break;
            case ImportStep.Review:
                RenderReview();
                break;
            case ImportStep.Import:
                RenderImport();
                break;
        }
    }

    // ------------------------------------------------------------------ pieces

    private static TextBlock Muted(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = LanternGlass.Res("StudioMutedBrush") };

    private static TextBlock Plain(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };

    private static TextBlock CardTitle(string text)
    {
        var t = new TextBlock { Text = text, Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"], TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetHeadingLevel(t, AutomationHeadingLevel.Level2);
        return t;
    }

    private static TextBlock Title(string text) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        MaxLines = 2,
        TextTrimming = TextTrimming.CharacterEllipsis,
        TextReadingOrder = TextReadingOrder.DetectFromContent,
        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
    };

    private TextBlock Error(string key) => new() { Text = _l[key], TextWrapping = TextWrapping.Wrap, Foreground = LanternGlass.Res("StudioDangerBrush") };

    private static InfoBar Bar(InfoBarSeverity severity, string message)
    {
        var bar = Ui.Bar(severity);
        Ui.Show(bar, message);
        return bar;
    }

    private static StackPanel Row(double spacing = 10) => new() { Orientation = Orientation.Horizontal, Spacing = spacing };

    private static StackPanel Column(double spacing = 6) => new() { Spacing = spacing };

    /// <summary>A grid of an auto column and a filling one (and more auto ones): text that wraps beside a fixed part.</summary>
    private static Grid Split(params GridLength[] columns)
    {
        var grid = new Grid { ColumnSpacing = 12 };
        foreach (var c in columns) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = c });
        return grid;
    }

    private static T At<T>(T element, int column) where T : FrameworkElement
    {
        Grid.SetColumn(element, column);
        return element;
    }

    private static readonly GridLength Auto = GridLength.Auto;
    private static readonly GridLength Fill = new(1, GridUnitType.Star);

    private static FrameworkElement Footer(params FrameworkElement[] items)
    {
        var bar = Row(8);
        bar.HorizontalAlignment = HorizontalAlignment.Right;
        foreach (var item in items) bar.Children.Add(item);
        return bar;
    }

    private string StepLabel(int index) =>
        _l.Format("studio.youtube.steps.current", index + 1, ImportWizard.Steps.Count, _l[ImportWizard.StepKey(ImportWizard.Steps[index])]);

    private void RenderStepper()
    {
        _stepper.Children.Clear();
        var current = ImportWizard.Steps.ToList().IndexOf(_vm.Step);
        for (var i = 0; i < ImportWizard.Steps.Count; i++)
        {
            var state = i < current ? "done" : i == current ? "current" : "todo";
            var item = Row(6);
            var mark = new Border
            {
                Width = 26,
                Height = 26,
                CornerRadius = new CornerRadius(13),
                BorderThickness = new Thickness(1),
                BorderBrush = state == "todo" ? LanternGlass.Res("StudioEdgeBrush") : LanternGlass.Res("StudioEdgeStrongBrush"),
                Background = state == "current" ? LanternGlass.Res("StudioSelectedBrush") : LanternGlass.Res("StudioCardBrush"),
                Child = new TextBlock
                {
                    Text = state == "done" ? "✓" : _l.Number(i + 1),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    FontSize = 12,
                    Foreground = state == "current" ? LanternGlass.Res("StudioSelectedTextBrush") : LanternGlass.Res("StudioTextBrush"),
                },
            };
            item.Children.Add(mark);
            var name = new TextBlock { Text = _l[ImportWizard.StepKey(ImportWizard.Steps[i])], VerticalAlignment = VerticalAlignment.Center };
            if (state == "current") name.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
            else name.Foreground = LanternGlass.Res("StudioMutedBrush");
            item.Children.Add(name);
            AutomationProperties.SetName(item, StepLabel(i));
            _stepper.Children.Add(item);
            if (i < ImportWizard.Steps.Count - 1)
                _stepper.Children.Add(new Border { Width = 24, Height = 1, VerticalAlignment = VerticalAlignment.Center, Background = LanternGlass.Res("StudioEdgeBrush") });
        }
    }

    private FrameworkElement Thumb(string? url, double? seconds)
    {
        var frame = new Grid { Width = ThumbWidth, Height = ThumbHeight, VerticalAlignment = VerticalAlignment.Top };
        frame.Children.Add(Tile.Film(ThumbWidth, ThumbHeight));
        if (url is { Length: > 0 } && Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            if (!_thumbs.TryGetValue(url, out var image)) _thumbs[url] = image = new BitmapImage(uri) { DecodePixelWidth = 256 };
            frame.Children.Add(LanternGlass.Picture(image, new CornerRadius(8)));
        }

        if (seconds is { } s && s >= 0)
        {
            frame.Children.Add(new Border
            {
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(4),
                Padding = new Thickness(4, 1, 4, 1),
                CornerRadius = new CornerRadius(4),
                Background = LanternGlass.Res("StudioMenuBrush"),
                FlowDirection = FlowDirection.LeftToRight,
                Child = new TextBlock { Text = _l.Duration(s), FontSize = 11, Foreground = LanternGlass.Res("StudioTextBrush") },
            });
        }

        return frame;
    }

    private TextBlock Badge(string visibility, bool scheduled = false) => new()
    {
        Text = _l["studio.youtube.visibility." + (scheduled ? "scheduled" : visibility)],
        FontSize = 12,
        Foreground = visibility == "public" && !scheduled ? LanternGlass.Res("StudioLinkBrush") : LanternGlass.Res("StudioMutedBrush"),
    };

    private static ListView List(string? name = null)
    {
        var list = new ListView { SelectionMode = ListViewSelectionMode.None, IsItemClickEnabled = false };
        if (name != null) AutomationProperties.SetName(list, name);
        return list;
    }

    // ------------------------------------------------------------------ connect

    private void RenderConnect()
    {
        if (_vm.NoticeKey is { } notice) _body.Children.Add(Bar(InfoBarSeverity.Success, _l[notice]));
        var panel = Column(12);
        if (_vm.IsWaitingForBrowser)
        {
            panel.Children.Add(CardTitle(_l["studio.youtube.connect.waitingTitle"]));
            var line = Split(Auto, Fill);
            line.Children.Add(At(new ProgressRing { IsActive = true, Width = 22, Height = 22, VerticalAlignment = VerticalAlignment.Top }, 0));
            line.Children.Add(At(Muted(_l["studio.youtube.connect.waitingBody"]), 1));
            panel.Children.Add(line);
            panel.Children.Add(Ui.Button(_l["studio.youtube.connect.stopWaiting"], _vm.StopWaiting, id: "YtStopWaiting"));
            _body.Children.Add(LanternGlass.Card(panel));
            return;
        }

        if (_vm.Current is { Status: "listing" } listing)
        {
            panel.Children.Add(CardTitle(_l["studio.youtube.connect.readingTitle"]));
            panel.Children.Add(Muted(_l["studio.youtube.connect.readingBody"]));
            var channel = Split(Auto, Fill, Auto);
            channel.Children.Add(At(Thumb(listing.YtChannel?.ThumbnailUrl, null), 0));
            var who = Column(2);
            if (listing.YtChannel != null)
            {
                who.Children.Add(Muted(_l["studio.youtube.connect.connectedAs"]));
                who.Children.Add(Title(listing.YtChannel.Title));
                if (listing.YtChannel.VideoCount is { } count) who.Children.Add(Muted(_l.Format("studio.youtube.connect.videosCount", count)));
            }

            channel.Children.Add(At(who, 1));
            channel.Children.Add(At(new ProgressRing { IsActive = true, Width = 24, Height = 24 }, 2));
            panel.Children.Add(channel);
            _body.Children.Add(LanternGlass.Card(panel));
            return;
        }

        panel.Children.Add(CardTitle(_l["studio.youtube.connect.heading"]));
        panel.Children.Add(Muted(_l["studio.youtube.connect.body"]));
        var split = Split(Fill, new GridLength(320));
        split.ColumnSpacing = 20;
        var start = Column(10);
        start.Children.Add(Plain(_l["studio.youtube.connect.whatWeRead"]));
        for (var i = 0; i < 3; i++)
        {
            var read = Split(Auto, Fill);
            read.Children.Add(At(new FontIcon { Glyph = "", FontSize = 14, Foreground = LanternGlass.Brush(LanternGlass.Gold, HighContrastRole.Highlight), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 3, 0, 0) }, 0));
            read.Children.Add(At(Plain(_l["studio.youtube.connect.reads." + i]), 1));
            start.Children.Add(read);
        }

        if (_vm.CaptionsAvailable)
        {
            var captions = Column(4);
            var toggle = new ToggleSwitch { Header = _l["studio.youtube.connect.captionsLabel"], IsOn = _vm.Captions }.Labelled(k => _l[k]);
            toggle.Toggled += (_, _) => _vm.Captions = toggle.IsOn;
            AutomationProperties.SetHelpText(toggle, _l["studio.youtube.connect.captionsHelp"]);
            captions.Children.Add(toggle);
            captions.Children.Add(Muted(_l["studio.youtube.connect.captionsHelp"]));
            start.Children.Add(LanternGlass.Card(captions));
        }

        if (_vm.ConnectErrorKey is { } error) start.Children.Add(Error("studio.youtube.errors." + error));
        var connect = Ui.Button(_l[_vm.IsConnecting ? "studio.youtube.connect.connecting" : _vm.ConnectErrorKey != null ? "studio.youtube.connect.again" : "studio.youtube.connect.button"],
            () => _ = _vm.ConnectAsync(), accent: true, id: "YtConnect");
        connect.IsEnabled = !_vm.IsConnecting;
        start.Children.Add(connect);
        split.Children.Add(At(start, 0));

        var note = Split(Auto, Fill);
        note.Children.Add(At(new FontIcon { Glyph = "", FontSize = 18, VerticalAlignment = VerticalAlignment.Top }, 0));
        note.Children.Add(At(Muted(_l["studio.youtube.connect.revokeNote"]), 1));
        var noteCard = LanternGlass.Card(note);
        noteCard.VerticalAlignment = VerticalAlignment.Top;
        split.Children.Add(At(noteCard, 1));
        panel.Children.Add(split);
        _body.Children.Add(LanternGlass.Card(panel));
    }

    // ------------------------------------------------------------------ pick

    private void RenderPick()
    {
        var panel = Column(12);
        panel.Children.Add(CardTitle(_l["studio.youtube.pick.heading"]));
        var tabs = Row(6);
        foreach (var (key, label, count) in new[] { ("videos", "studio.youtube.pick.videosTab", _vm.Items.Count), ("playlists", "studio.youtube.pick.playlistsTab", _vm.Playlists.Count) })
        {
            var tab = new ToggleButton { Content = _l[label] + " " + _l.Number(count), IsChecked = _pickTab == key };
            AutomationProperties.SetAutomationId(tab, "YtTab_" + key);
            tab.Click += (_, _) =>
            {
                _pickTab = key;
                Render();
            };
            tabs.Children.Add(tab);
        }

        panel.Children.Add(tabs);
        panel.Children.Add(_pickTab == "videos" ? VideosTab() : PlaylistsTab());

        panel.Children.Add(Plain(_l["studio.youtube.pick.visibilityHeading"]));
        var options = Split(Fill, Fill);
        var column = 0;
        foreach (var (mode, title, help) in new[] { ("keep", "keepVisibility", "keepVisibilityHelp"), ("private", "allPrivate", "allPrivateHelp") })
        {
            var text = Column(2);
            text.Children.Add(Plain(_l["studio.youtube.pick." + title]));
            text.Children.Add(Muted(_l["studio.youtube.pick." + help]));
            var option = new RadioButton { GroupName = "yt-visibility", Content = text, IsChecked = _vm.VisibilityMode == mode, HorizontalAlignment = HorizontalAlignment.Stretch };
            AutomationProperties.SetName(option, _l["studio.youtube.pick." + title]);
            option.Checked += (_, _) => _vm.SetVisibilityMode(mode);
            options.Children.Add(At(LanternGlass.Card(option), column++));
        }

        panel.Children.Add(options);

        var footer = Split(Fill, Auto, Auto);
        footer.Children.Add(At(Plain(_l.Format("studio.youtube.pick.selectedCount", _vm.SelectedItems.Count, _vm.PickableTotal)), 0));
        if ((_vm.NothingSelectedHint ? "studio.youtube.pick.nothingSelected" : _vm.StepErrorKey) is { } hint) footer.Children.Add(At(Error(hint), 1));
        var next = Ui.Button(_l["studio.youtube.pick.next"], () => _ = _vm.ToFilesAsync(), accent: true, id: "YtPickNext");
        next.IsEnabled = !_vm.IsSaving;
        footer.Children.Add(At(next, 2));
        panel.Children.Add(footer);
        _body.Children.Add(LanternGlass.Card(panel));
    }

    private FrameworkElement VideosTab()
    {
        var tab = Column(8);
        var tools = Split(Fill, Auto);
        _syncing = true;
        if (_search.Text != _vm.Query) _search.Text = _vm.Query;
        _syncing = false;
        tools.Children.Add(At(_search, 0));
        var all = Ui.Button(_l[_vm.AllShownSelected ? "studio.youtube.pick.clear" : "studio.youtube.pick.selectAll"], _vm.ToggleAllShown, id: "YtSelectAll");
        all.IsEnabled = _vm.Shown.Any(ImportWizard.Pickable);
        tools.Children.Add(At(all, 1));
        tab.Children.Add(tools);

        var shown = _vm.Shown;
        if (shown.Count == 0)
        {
            tab.Children.Add(Muted(_l["studio.youtube.pick.noResults"]));
            return tab;
        }

        var list = Column(4);
        AutomationProperties.SetName(list, _l["studio.youtube.pick.videosTab"]);
        var now = DateTimeOffset.UtcNow;
        foreach (var item in shown.Take(_vm.Limit))
        {
            var disabled = !ImportWizard.Pickable(item);
            var row = Split(Auto, Fill);
            row.Children.Add(At(Thumb(item.ThumbnailUrl, item.DurationSeconds), 0));
            var text = Column(4);
            text.Children.Add(Title(item.Title));
            var meta = Row(10);
            meta.Children.Add(Badge(item.YtVisibility, ImportWizard.IsScheduled(item, now)));
            if (item.PublishedAt is { } published) meta.Children.Add(new TextBlock { Text = _l.Date(published), FontSize = 12, Foreground = LanternGlass.Res("StudioMutedBrush") });
            if (item.MadeForKids) meta.Children.Add(new TextBlock { Text = _l["studio.youtube.pick.madeForKids"], FontSize = 12, Foreground = LanternGlass.Res("StudioMutedBrush") });
            if (disabled) meta.Children.Add(new TextBlock { Text = _l["studio.youtube.pick.imported"], FontSize = 12, Foreground = LanternGlass.Res("StudioLinkBrush") });
            text.Children.Add(meta);
            row.Children.Add(At(text, 1));
            var check = new CheckBox { Content = row, IsChecked = !disabled && _vm.Selected.Contains(item.Id), IsEnabled = !disabled, HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(8, 4, 0, 4) };
            AutomationProperties.SetName(check, item.Title);
            var id = item.Id;
            check.Click += (_, _) => _vm.Toggle(id);
            list.Children.Add(check);
        }

        tab.Children.Add(list);
        if (shown.Count > _vm.Limit)
        {
            var more = Ui.Button(_l["studio.youtube.pick.showMore"], _vm.ShowMore);
            more.HorizontalAlignment = HorizontalAlignment.Center;
            tab.Children.Add(more);
        }

        return tab;
    }

    private FrameworkElement PlaylistsTab()
    {
        var grid = new Grid { ColumnSpacing = 12, RowSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = Fill });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = Fill });
        var index = 0;
        foreach (var playlist in _vm.Playlists)
        {
            if (index % 2 == 0) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var card = Column(8);
            var head = Split(Auto, Fill);
            head.Children.Add(At(new FontIcon { Glyph = "", FontSize = 18, VerticalAlignment = VerticalAlignment.Top }, 0));
            var text = Column(2);
            text.Children.Add(Title(playlist.Title));
            var meta = Row(10);
            meta.Children.Add(Badge(playlist.YtVisibility));
            meta.Children.Add(new TextBlock { Text = _l.Format("studio.youtube.pick.playlistVideos", playlist.YtVideoIds.Count), FontSize = 12, Foreground = LanternGlass.Res("StudioMutedBrush") });
            text.Children.Add(meta);
            head.Children.Add(At(text, 1));
            card.Children.Add(head);
            var actions = Row(12);
            var id = playlist.YtPlaylistId;
            var recreate = new CheckBox { Content = _l["studio.youtube.pick.playlistImport"], IsChecked = _vm.SelectedPlaylists.Contains(id) };
            AutomationProperties.SetName(recreate, _l.Format("studio.youtube.pick.recreate", playlist.Title));
            recreate.Click += (_, _) => _vm.TogglePlaylist(id);
            actions.Children.Add(recreate);
            var select = Ui.Button(_l["studio.youtube.pick.selectPlaylistVideos"], () => _vm.SelectPlaylistVideos(id));
            select.IsEnabled = !_vm.PlaylistVideosChosen(playlist);
            actions.Children.Add(select);
            card.Children.Add(actions);
            var shown = LanternGlass.Card(card);
            Grid.SetRow(shown, index / 2);
            Grid.SetColumn(shown, index % 2);
            grid.Children.Add(shown);
            index++;
        }

        return grid;
    }

    // ------------------------------------------------------------------ files

    private FrameworkElement FilesPanel(bool resume)
    {
        var panel = Column(12);
        panel.Children.Add(CardTitle(_l[resume ? "studio.youtube.files.resumeTitle" : "studio.youtube.files.heading"]));
        panel.Children.Add(Muted(_l[resume ? "studio.youtube.files.resumeBody" : "studio.youtube.files.body"]));
        var split = resume ? Split(Fill) : Split(new GridLength(320), Fill);
        split.ColumnSpacing = 20;
        if (!resume)
        {
            var how = Column(8);
            how.Children.Add(Plain(_l["studio.youtube.files.howTitle"]));
            for (var i = 0; i < 4; i++)
            {
                var step = Split(Auto, Fill);
                step.Children.Add(At(new TextBlock { Text = _l.Number(i + 1), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = LanternGlass.Brush(LanternGlass.Gold, HighContrastRole.Highlight) }, 0));
                step.Children.Add(At(Plain(_l["studio.youtube.files.how." + i]), 1));
                how.Children.Add(step);
            }

            how.Children.Add(Ui.Button(_l["studio.youtube.files.openTakeout"], () => _links.Open(new Uri(Takeout.TakeoutUrl))));
            split.Children.Add(At(how, 0));
        }

        var files = Column(8);
        var choose = Split(Auto, Fill);
        var button = Ui.Button(_l["studio.youtube.files.choose"], () => _ = ChooseAsync(), accent: true, id: "YtChooseFiles");
        button.IsEnabled = _vm.Reading == null;
        button.VerticalAlignment = VerticalAlignment.Top;
        choose.Children.Add(At(button, 0));
        choose.Children.Add(At(Muted(_l["studio.youtube.files.chooseHelp"]), 1));
        files.Children.Add(LanternGlass.Card(choose));

        var takeout = _vm.Takeout;
        var status = _vm.Reading is { } reading ? _l.Format("studio.youtube.files.reading", Localizer.Isolate(reading))
            : takeout.Picked.Count > 0 ? _l.Format("studio.youtube.files.found", takeout.Files.Count, takeout.Picked.Count) : null;
        if (status != null) files.Children.Add(Muted(status));
        foreach (var problem in takeout.Problems)
            files.Children.Add(Bar(InfoBarSeverity.Warning, _l.Format(problem.Code == "encrypted" ? "studio.youtube.files.encrypted" : "studio.youtube.files.unreadable", Localizer.Isolate(problem.FileName))));

        if (takeout.Picked.Count > 0)
        {
            var list = Column(4);
            foreach (var name in takeout.Picked)
            {
                var row = Split(Auto, Fill, Auto);
                row.Children.Add(At(new FontIcon { Glyph = takeout.IsZip(name) ? "" : "", FontSize = 18 }, 0));
                var text = Column(2);
                text.Children.Add(new TextBlock { Text = Localizer.Isolate(name), TextTrimming = TextTrimming.CharacterEllipsis });
                if (takeout.IsZip(name)) text.Children.Add(Muted(_l.Format("studio.youtube.files.inZip", takeout.InZip(name))));
                row.Children.Add(At(text, 1));
                var picked = name;
                var remove = new Button { Content = new FontIcon { Glyph = "", FontSize = 12 }, Background = LanternGlass.Brush(Microsoft.UI.Colors.Transparent, HighContrastRole.Window), BorderThickness = new Thickness(0) };
                AutomationProperties.SetName(remove, _l.Format("studio.youtube.files.remove", name));
                ToolTipService.SetToolTip(remove, _l.Format("studio.youtube.files.remove", name));
                remove.Click += (_, _) => _vm.RemoveFile(picked);
                row.Children.Add(At(remove, 2));
                list.Children.Add(row);
            }

            files.Children.Add(list);
            files.Children.Add(Bar(takeout.Csv.Count > 0 ? InfoBarSeverity.Success : InfoBarSeverity.Warning, _l[takeout.Csv.Count > 0 ? "studio.youtube.files.csvFound" : "studio.youtube.files.csvMissing"]));
        }

        split.Children.Add(At(files, resume ? 0 : 1));
        panel.Children.Add(split);
        if (!resume)
        {
            var footer = Split(Fill, Auto, Auto);
            footer.Children.Add(At(Plain(takeout.Picked.Count > 0 ? _l.Format("studio.youtube.files.matched", _vm.MatchedCount, _vm.SelectedItems.Count) : ""), 0));
            footer.Children.Add(At(Ui.Button(_l["studio.youtube.files.back"], _vm.Back), 1));
            var next = Ui.Button(_l["studio.youtube.files.next"], _vm.ToReview, accent: true, id: "YtFilesNext");
            next.IsEnabled = _vm.Reading == null && takeout.Files.Count > 0;
            footer.Children.Add(At(next, 2));
            panel.Children.Add(footer);
        }

        return panel;
    }

    private async Task ChooseAsync()
    {
        var paths = await _pickFiles();
        if (paths.Count > 0) await _vm.AddFilesAsync(paths);
    }

    // ------------------------------------------------------------------ review

    private void RenderReview()
    {
        var panel = Column(12);
        panel.Children.Add(CardTitle(_l["studio.youtube.review.heading"]));
        foreach (var group in ImportWizard.ReviewGroups)
        {
            var items = _vm.InGroup(group);
            if (items.Count == 0) continue;
            var list = Column(6);
            foreach (var item in items) list.Children.Add(ReviewRow(item));
            var expander = new Expander
            {
                Header = _l["studio.youtube.review." + group] + " (" + _l.Number(items.Count) + ")",
                Content = list,
                IsExpanded = group != "byId" || items.Count <= ImportWizard.OpenByIdUpTo,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
            };
            panel.Children.Add(expander);
        }

        if (_vm.LeftOut > 0) panel.Children.Add(Bar(InfoBarSeverity.Warning, _l.Format("studio.youtube.review.leftOut", _vm.LeftOut)));
        if (_vm.StepErrorKey is { } error) panel.Children.Add(Error(error));
        var start = Ui.Button(_l[_vm.IsSaving ? "studio.youtube.review.starting" : "studio.youtube.review.start"], () => _ = _vm.StartAsync(), accent: true, id: "YtStart");
        start.IsEnabled = _vm.CanStart;
        panel.Children.Add(Footer(Ui.Button(_l["studio.youtube.review.back"], _vm.Back), start));
        _body.Children.Add(LanternGlass.Card(panel));
    }

    private FrameworkElement ReviewRow(YtImportItem item)
    {
        var row = Split(Auto, Fill);
        row.Children.Add(At(Thumb(item.ThumbnailUrl, item.DurationSeconds), 0));
        var text = Column(6);
        text.Children.Add(Title(item.Title));
        var options = _vm.FilesFor(item.Id);
        var pick = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, MaxWidth = 560 };
        pick.Items.Add(_l["studio.youtube.review.noFileOption"]);
        foreach (var f in options) pick.Items.Add(Localizer.Isolate(f.FileName));
        var chosen = _vm.ChosenFile(item.Id);
        pick.SelectedIndex = chosen == null ? 0 : Math.Max(0, options.ToList().FindIndex(f => f.Key == chosen.Key) + 1);
        AutomationProperties.SetName(pick, _l.Format("studio.youtube.review.chooseFile", item.Title));
        var id = item.Id;
        pick.SelectionChanged += (_, _) =>
        {
            var at = pick.SelectedIndex;
            var file = at <= 0 || at > options.Count ? null : options[at - 1];
            if (file?.Key != _vm.ChosenFile(id)?.Key) _vm.SetMatch(id, file);
        };
        text.Children.Add(pick);
        if (chosen != null)
        {
            text.Children.Add(new TextBlock
            {
                Text = chosen.ZipName.Length > 0 ? _l.Format("studio.youtube.review.fileMeta", Localizer.Isolate(_l.Bytes(chosen.Size)), Localizer.Isolate(chosen.ZipName)) : _l.Bytes(chosen.Size),
                FontSize = 12,
                Foreground = LanternGlass.Res("StudioMutedBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
        }

        row.Children.Add(At(text, 1));
        return row;
    }

    // ------------------------------------------------------------------ import

    private void RenderImport()
    {
        var panel = Column(12);
        var counts = _vm.Counts;
        var done = _vm.IsDone;
        if (done)
        {
            panel.Children.Add(CardTitle(_l["studio.youtube.done.heading"]));
            var failedPart = counts.Failed > 0 ? _l.Format("studio.youtube.done.failedPart", counts.Failed) : "";
            panel.Children.Add(Plain(_l.Format("studio.youtube.done.body", _l.Number(counts.Ready), failedPart)));
            var actions = Row(8);
            actions.Children.Add(Ui.Button(_l["studio.youtube.done.viewChannel"], _links.OpenChannel, accent: true, id: "YtViewChannel"));
            actions.Children.Add(Ui.Button(_l["studio.youtube.done.viewContent"], _showVideos));
            actions.Children.Add(Ui.Button(_l["studio.youtube.done.newImport"], () => _ = _vm.NewImportAsync()));
            panel.Children.Add(actions);
        }
        else
        {
            panel.Children.Add(CardTitle(_l["studio.youtube.progress.heading"]));
            panel.Children.Add(Muted(_l["studio.youtube.progress.keepOpen"]));
            var summary = Split(Fill, Auto);
            summary.Children.Add(At(Plain(_l.Format("studio.youtube.progress.summary", counts.Ready, counts.Active, counts.Failed, counts.Waiting)), 0));
            summary.Children.Add(At(new TextBlock { Text = _l.Number(counts.Ready) + "/" + _l.Number(counts.Total), FlowDirection = FlowDirection.LeftToRight, Foreground = LanternGlass.Res("StudioMutedBrush") }, 1));
            panel.Children.Add(summary);
            var bar = new ProgressBar { Minimum = 0, Maximum = 100, Value = ImportWizard.OverallPercent(counts) };
            AutomationProperties.SetName(bar, _l["studio.youtube.progress.heading"]);
            panel.Children.Add(bar);
        }

        if (_vm.NoticeKey is { } notice) panel.Children.Add(Bar(InfoBarSeverity.Informational, _l[notice]));
        if (_vm.WaitingForFiles) panel.Children.Add(LanternGlass.Card(FilesPanel(resume: true)));
        if (_vm.TermsPaused)
        {
            var banner = Bar(InfoBarSeverity.Warning, _l["studio.youtube.progress.errors.terms_required"]);
            var buttons = Row(8);
            buttons.Children.Add(Ui.Button(_l["studio.youtube.progress.reviewTerms"], ReviewTerms, id: "YtReviewTerms"));
            buttons.Children.Add(Ui.Button(_l["studio.youtube.progress.termsContinue"], _vm.ResumeAfterTerms, accent: true, id: "YtTermsContinue"));
            banner.Content = buttons;
            panel.Children.Add(banner);
        }

        if (_vm.QuotaWaiting)
        {
            var quota = Split(Auto, Fill);
            quota.Children.Add(At(new FontIcon { Glyph = "", FontSize = 14, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 3, 0, 0) }, 0));
            quota.Children.Add(At(Muted(_l["studio.youtube.progress.quotaNote"]), 1));
            panel.Children.Add(quota);
        }

        var list = Column(8);
        foreach (var item in _vm.Followed) list.Children.Add(ProgressRow(item));
        panel.Children.Add(list);

        if (done && _vm.LinkBackItems.Count > 0)
        {
            var linkBack = Column(8);
            linkBack.Children.Add(CardTitle(_l["studio.youtube.done.linkBackTitle"]));
            linkBack.Children.Add(Muted(_l["studio.youtube.done.linkBackBody"]));
            foreach (var item in _vm.LinkBackItems)
            {
                if (_links.Video(item.VideoId!) is not { } url) continue;
                var line = ImportWizard.LinkBackLine(url, _l.Language);
                var row = Split(Fill, Auto);
                var text = Column(2);
                text.Children.Add(Title(item.Title));
                text.Children.Add(new TextBlock { Text = line, IsTextSelectionEnabled = true, TextWrapping = TextWrapping.Wrap, TextReadingOrder = TextReadingOrder.DetectFromContent, Foreground = LanternGlass.Res("StudioMutedBrush") });
                row.Children.Add(At(text, 0));
                var copy = Ui.Button(_l["studio.youtube.done.copy"], () => { }, name: _l.Format("studio.youtube.done.copyFor", item.Title));
                copy.VerticalAlignment = VerticalAlignment.Center;
                copy.Click += (_, _) =>
                {
                    try
                    {
                        var package = new global::Windows.ApplicationModel.DataTransfer.DataPackage();
                        package.SetText(line);
                        global::Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
                        copy.Content = _l["studio.youtube.done.copied"];
                    }
                    catch (Exception)
                    {
                        // The clipboard is busy (another app holds it): the line can still be selected and copied
                    }
                };
                row.Children.Add(At(copy, 1));
                linkBack.Children.Add(row);
            }

            linkBack.Children.Add(Ui.Button(_l["studio.youtube.done.downloadCsv"], () => _ = SaveCsvAsync(), id: "YtDownloadCsv"));
            panel.Children.Add(LanternGlass.Card(linkBack));
        }

        if (!done && _vm.Current?.Status == "importing") panel.Children.Add(Footer(Ui.Button(_l["studio.youtube.progress.cancel"], () => _ = CancelAsync(), id: "YtCancel")));
        _body.Children.Add(LanternGlass.Card(panel));
    }

    private FrameworkElement ProgressRow(YtImportItem item)
    {
        var phase = _vm.PhaseOf(item);
        var live = _vm.Live.GetValueOrDefault(item.Id);
        var row = Split(Auto, Fill, Auto);
        row.Children.Add(At(Thumb(item.ThumbnailUrl, item.DurationSeconds), 0));
        var text = Column(4);
        text.Children.Add(Title(item.Title));
        var label = phase switch
        {
            LivePhase.Uploading when live?.Reconnecting == true => _l["studio.youtube.progress.reconnecting"],
            LivePhase.Uploading => _l.Format("studio.youtube.progress.uploading", _l.Percent(ImportWizard.RowPercent(live) / 100.0)),
            LivePhase.NeedsFile => _l["studio.youtube.progress.needsFile"],
            _ => _l["studio.youtube.progress." + phase.ToString().ToLowerInvariant()],
        };
        var line = Row(12);
        var state = Row(4);
        state.Children.Add(new FontIcon
        {
            Glyph = phase switch
            {
                LivePhase.Ready => "",
                LivePhase.Failed or LivePhase.NeedsFile => "",
                LivePhase.Uploading => "",
                LivePhase.Preparing or LivePhase.Processing => "",
                _ => "",
            },
            FontSize = 12,
        });
        var stateText = new TextBlock { Text = label, FontSize = 13 };
        if (phase is LivePhase.Failed or LivePhase.NeedsFile) stateText.Foreground = LanternGlass.Res("StudioDangerBrush");
        if (phase == LivePhase.Ready) stateText.Foreground = LanternGlass.Res("StudioLinkBrush");
        state.Children.Add(stateText);
        line.Children.Add(state);
        if (Step("thumbnail", item.Thumbnail) is { } thumb) line.Children.Add(new TextBlock { Text = thumb, FontSize = 12, Foreground = LanternGlass.Res("StudioMutedBrush") });
        if (Step("captions", item.Captions) is { } captions) line.Children.Add(new TextBlock { Text = captions, FontSize = 12, Foreground = LanternGlass.Res("StudioMutedBrush") });
        text.Children.Add(line);
        if (phase == LivePhase.Uploading)
        {
            var bar = new ProgressBar { Minimum = 0, Maximum = 100, Value = ImportWizard.RowPercent(live) };
            AutomationProperties.SetName(bar, label);
            text.Children.Add(bar);
        }

        if (phase == LivePhase.Failed) text.Children.Add(Error("studio.youtube.progress.errors." + _vm.ErrorKeyOf(item)));
        if (item.Captions == "failed" && item.Error == "youtube_not_connected") text.Children.Add(Muted(_l["studio.youtube.progress.captionsDisconnected"]));
        row.Children.Add(At(text, 1));

        FrameworkElement? action = null;
        if (phase == LivePhase.Paused)
        {
            action = Ui.Button(_l["studio.youtube.progress.reviewTerms"], ReviewTerms);
        }
        else if (phase == LivePhase.Failed)
        {
            var retry = Ui.Button(_l["studio.youtube.progress.tryAgain"], () => _ = _vm.RetryAsync(item.Id));
            retry.IsEnabled = !_vm.IsRetrying(item.Id);
            action = retry;
        }
        else if (phase == LivePhase.Ready && item.VideoId is { } videoId)
        {
            var watch = new Button { Content = new FontIcon { Glyph = "", FontSize = 14, MirroredWhenRightToLeft = true } };
            AutomationProperties.SetName(watch, _l.Format("studio.youtube.progress.watch", item.Title));
            ToolTipService.SetToolTip(watch, _l.Format("studio.youtube.progress.watch", item.Title));
            watch.Click += (_, _) => _links.OpenVideo(videoId);
            action = watch;
        }

        if (action != null)
        {
            action.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(At(action, 2));
        }

        return row;
    }

    /// <summary>"Thumbnail: done", or nothing while the step doesn't apply.</summary>
    private string? Step(string name, string state) =>
        state is "pending" or "waiting_quota" or "done" or "failed"
            ? _l["studio.youtube.progress." + name] + ": " + _l["studio.youtube.progress.step." + state]
            : null;

    /// <summary>The creator Terms are read and accepted on the web (its Upload page asks for them).</summary>
    private void ReviewTerms() => _links.Open(_links.Terms());

    private async Task CancelAsync()
    {
        if (_root() is not { } root) return;
        CancelAsked = true;
        var yes = await Confirm.AskAsync(root, Direction, _l["studio.youtube.progress.cancelTitle"], _l["studio.youtube.progress.cancelBody"],
            _l["studio.youtube.progress.cancelConfirm"], _l["studio.youtube.progress.cancelKeep"]);
        CancelAsked = false;
        if (yes) await _vm.CancelImportAsync();
    }

    private async Task SaveCsvAsync()
    {
        var bytes = await _vm.LinkBackCsvAsync();
        if (bytes == null) return;
        if (await _pickSave(_l["studio.youtube.done.csvFile"]) is not { } path) return;
        try
        {
            await File.WriteAllBytesAsync(path, bytes);
            _vm.NoticeKey = "studio.youtube.done.csvSaved";
            Render();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The folder can't be written: nothing saved
        }
    }
}
