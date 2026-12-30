using AlUmmahNow.Updates.Views;
using AlUmmahNow.Contrast;
using AlUmmahNow.App.Theme;
using System.Globalization;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Upload;
using AlUmmahNow.Studio.Videos;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace AlUmmahNow.Studio.WindowsApp;

/// <summary>
/// Manage videos as in web Studio: a pill per status with its count (and Recently deleted), search, web's filters and
/// sort, every page as you scroll, edit one or many, delete to Recently deleted, restore.
/// </summary>
internal sealed class VideosPage
{
    private readonly Localizer _l;
    private readonly VideosViewModel _vm;
    private readonly UploadsViewModel _uploads;
    private readonly Func<XamlRoot?> _root;
    private readonly FlowDirection _direction;
    private readonly AutoSuggestBox _search;
    // A gold bar while videos are selected.
    private readonly StackPanel _selectionBar = new()
    {
        Orientation = Orientation.Horizontal,
        Spacing = 8,
        Padding = new Thickness(14, 8, 10, 8),
        CornerRadius = new CornerRadius(12),
        BorderThickness = new Thickness(1),
        BorderBrush = LanternGlass.Res("StudioEdgeStrongBrush"),
        Background = LanternGlass.Res("StudioSelectedBrush"),
    };
    private readonly TextBlock _selectionLabel = new() { VerticalAlignment = VerticalAlignment.Center };
    // The bar scrolls sideways when the window is narrow (web's bulk bar wraps)
    private readonly ScrollViewer _selectionHost = ScrollRoom.Sideways(new ScrollViewer
    {
        HorizontalScrollMode = ScrollMode.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
        VerticalScrollMode = ScrollMode.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
    });
    private readonly Button _bulkEdit;
    private readonly Button _captionTitles;
    private readonly DropDownButton _playlistButton;
    private readonly Button _bulkSchedule;
    private readonly Button _bulkDelete;
    private readonly Button _selectMatching;
    private readonly TextBlock _limit = new TextBlock { VerticalAlignment = VerticalAlignment.Center }.Dim(0.8);
    private readonly Button _selectSuggestions;
    private readonly Button _reprocessAll;
    private readonly Button _scanReupload;
    // Lantern Glass: a grid of thumbnail cards (Edit and Delete in each card's footer).
    private readonly ItemsRepeater _list = new()
    {
        Layout = new UniformGridLayout { MinItemWidth = 250, MinColumnSpacing = 16, MinRowSpacing = 16, ItemsStretch = UniformGridLayoutItemsStretch.Fill },
    };
    private readonly TextBlock _empty = new TextBlock().Dim(0.8);
    private readonly InfoBar _error = new() { Severity = InfoBarSeverity.Error, IsClosable = true };
    private readonly InfoBar _notice = new() { Severity = InfoBarSeverity.Success, IsClosable = true };
    private readonly InfoBar _playlistJob = Ui.Bar(InfoBarSeverity.Informational);
    private AlUmmahNow.Studio.Playlists.PlaylistJobTracker? _watchedJob;
    private readonly Button _more;
    private readonly ProgressRing _loading = new() { Width = 20, Height = 20 };
    private readonly StackPanel _deleted = new() { Spacing = 6 };
    private readonly TextBlock _deletedEmpty = new TextBlock { TextWrapping = TextWrapping.Wrap }.Dim(0.8);
    private readonly CheckBox _all;
    /// <summary>The one filter bar: Filter, the search, a chip per set filter with Clear all, and Sort at the end.</summary>
    private readonly FilterBarPanel _bar = new();
    private readonly Button _filterButton = new();
    private readonly MenuFlyout _filterMenu = new();
    private MenuFlyoutSubItem? _statusSub;
    private readonly List<FrameworkElement> _chips = new();
    private readonly Button _clearAll;
    private readonly Button _sortButton = new();
    private readonly MenuFlyout _sortMenu = new();
    private ScrollViewer? _scroller;
    private readonly List<(FrameworkElement Card, FrameworkElement Footer)> _cards = new();
    private FrameworkElement? _deletedCard;
    private bool _attentionRoom;
    private readonly StackPanel _reprocessRow = Ui.Row();

    // Held in a field: a DispatcherQueueTimer referenced only locally can be garbage collected
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _sceneTimer;
    private readonly MenuFlyout _playlistMenu = new();

    /// <summary>"Upload again": the window opens the Upload page.</summary>
    public Action? OpenUpload { get; set; }

    /// <summary>The window's folder picker ("Scan folder to upload again").</summary>
    public Func<Task<string?>>? PickFolder { get; set; }

    /// <summary>"Edit video timeline" from Video Edit: switches to Timeline and loads the video's server project.</summary>
    public Action<StudioVideo>? OpenTimeline { get; set; }

    /// <summary>The title-bar search: show this text in the search box and search for it.</summary>
    public void SearchFor(string text)
    {
        _search.Text = text;
        _vm.Search.Submit(text);
    }

    // Videos | Collaborations, over the page: only while the channel has collaborations
    private readonly StackPanel _page = new() { Spacing = 14 };
    private readonly Border _tabs = new() { BorderBrush = LanternGlass.Res("StudioEdgeBrush"), BorderThickness = new Thickness(0, 0, 0, 1) };
    private readonly ToggleButton _videosTab = Tab();
    private readonly ToggleButton _collaborationsTab = Tab();
    private readonly Border _waiting = CollaborationsView.Count();
    private readonly CollaborationsView? _collaborations;

    /// <summary>A page's own tab: gold words over a gold line while it is open.</summary>
    private static ToggleButton Tab()
    {
        var tab = new ToggleButton { BorderThickness = new Thickness(0, 0, 0, 3), CornerRadius = new CornerRadius(0), Padding = new Thickness(14, 6, 14, 8), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
        var none = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
        foreach (var state in new[] { "", "PointerOver", "Pressed" })
        {
            tab.Resources["ToggleButtonBackground" + state] = none;
            tab.Resources["ToggleButtonBackgroundChecked" + state] = none;
            tab.Resources["ToggleButtonForeground" + state] = LanternGlass.Res("StudioTextBrush");
            tab.Resources["ToggleButtonForegroundChecked" + state] = LanternGlass.Res("StudioLinkBrush");
            tab.Resources["ToggleButtonBorderBrush" + state] = state.Length == 0 ? none : LanternGlass.Res("StudioEdgeStrongBrush");
            tab.Resources["ToggleButtonBorderBrushChecked" + state] = LanternGlass.Res("StudioPickedEdgeBrush");
        }

        return tab;
    }

    private void BuildTabs(CollaborationsView view)
    {
        var words = Ui.Row();
        words.Children.Add(new TextBlock { Text = _l["studio.collab.tab"] });
        words.Children.Add(_waiting);
        _videosTab.Content = _l["studio.tab.videos"];
        _collaborationsTab.Content = words;
        AutomationProperties.SetAutomationId(_videosTab, "VideosTab");
        AutomationProperties.SetAutomationId(_collaborationsTab, "CollaborationsTab");
        _videosTab.IsChecked = true;
        var row = Ui.Row(4);
        foreach (var tab in new[] { _videosTab, _collaborationsTab })
        {
            tab.Click += (_, _) => OpenTab(tab == _collaborationsTab);
            row.Children.Add(tab);
        }

        _tabs.Child = row;
        view.Vm.PropertyChanged += (_, _) => ShowTab();
        Root.Children.Add(_tabs);
        Root.Children.Add(_page);
        Root.Children.Add(view.Root);
        ShowTab();
    }

    private void OpenTab(bool collaborations)
    {
        if (_collaborations is not { } view) return;
        _collaborationsTab.IsChecked = collaborations;
        _videosTab.IsChecked = !collaborations;
        if (collaborations) Ui.Observe(view.Vm.LoadAsync(), "load collaborations");
        ShowTab();
    }

    /// <summary>The open tab; an open editor has the page for itself.</summary>
    private void ShowTab()
    {
        if (_collaborations is not { } view) return;
        if (!view.Vm.IsVisible && _collaborationsTab.IsChecked == true) (_collaborationsTab.IsChecked, _videosTab.IsChecked) = (false, true);
        var waiting = view.Vm.Waiting;
        CollaborationsView.SetCount(_waiting, _l, waiting);
        AutomationProperties.SetName(_collaborationsTab, waiting > 0 ? _l.Join(_l["studio.collab.tab"], _l.Number(waiting)) : _l["studio.collab.tab"]);
        _tabs.Visibility = view.Vm.IsVisible && Editor == null ? Visibility.Visible : Visibility.Collapsed;
        var collaborations = _collaborationsTab.IsChecked == true && Editor == null;
        view.Root.Visibility = collaborations ? Visibility.Visible : Visibility.Collapsed;
        _page.Visibility = collaborations ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>A notice about one invitation or joined video: its tab, with it on top.</summary>
    public async Task OpenCollaborationAsync(Collaboration row)
    {
        if (_collaborations is not { } view) return;
        CloseEditor();
        (_collaborationsTab.IsChecked, _videosTab.IsChecked) = (true, false);
        ShowTab();
        await view.Vm.OpenAsync(row);
    }

    public VideosPage(Localizer l, VideosViewModel vm, UploadsViewModel uploads, Func<XamlRoot?> root, CollaborationsView? collaborations = null)
    {
        _collaborations = collaborations;
        _l = l;
        _vm = vm;
        _uploads = uploads;
        _root = root;
        _direction = l.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        Root = new StackPanel { Spacing = 14, Padding = new Thickness(16, 4, 16, 8) };
        if (collaborations != null) BuildTabs(collaborations);
        else Root.Children.Add(_page);

        _search = new AutoSuggestBox { PlaceholderText = l["studio.videos.search"], QueryIcon = new SymbolIcon(Symbol.Find), MinWidth = 360 };
        AutomationProperties.SetName(_search, l["studio.videos.search"]);
        AutomationProperties.SetAutomationId(_search, "VideoSearch");
        _search.TextChanged += (s, e) =>
        {
            if (e.Reason == AutoSuggestionBoxTextChangeReason.UserInput) Ui.Observe(_vm.Search.TypedAsync(s.Text), "TypedAsync");
        };
        _search.GotFocus += (_, _) =>
        {
            if (_search.Text.Length == 0) ShowRecents();
        };
        _search.SuggestionChosen += (sender, e) =>
        {
            if (e.SelectedItem is SuggestionItem i && i.Action != null) i.Action();
        };
        _search.QuerySubmitted += (sender, e) =>
        {
            if (e.ChosenSuggestion is SuggestionItem i)
            {
                if (i.Action == null) _vm.Search.Submit(i.Text);
            }
            else
            {
                _vm.Search.Submit(e.QueryText);
            }
        };
        // One filter bar, as web Studio's (docs/studio/VIDEO-FILTERS.md): [Filter] [Search] [chip ×…] [Clear all] … [⇅ Newest],
        // on one line with up to three chips: the search gives way first (96 px at least). No chevrons: a chip is its label
        // and ×, and every filter, the status first, is in the Filter menu.
        AutomationProperties.SetName(_bar, l["studio.videos.filters.bar"]);
        var filterContent = Ui.Row(6);
        filterContent.Children.Add(new FontIcon { Glyph = "\uE71C", FontSize = 14 });
        filterContent.Children.Add(new TextBlock { Text = l["studio.videos.filters.add"] });
        _filterButton.Content = filterContent;
        _filterButton.Flyout = _filterMenu;
        _filterButton.MinHeight = BarHeight;
        AutomationProperties.SetName(_filterButton, l["studio.videos.filters.addMore"]);
        AutomationProperties.SetAutomationId(_filterButton, "Filter_add");
        _filterMenu.Opening += (_, _) => BuildFilterMenu();

        _search.MinWidth = 0;
        _search.VerticalAlignment = VerticalAlignment.Center;
        _bar.Search = _search;

        _clearAll = Ui.Button(l["studio.videos.filters.clearAll"], () =>
        {
            _vm.ClearFilters();
            _search.Text = "";
        }, id: "Filter_clearAll");
        _clearAll.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
        _clearAll.BorderThickness = new Thickness(0);
        _clearAll.Foreground = LanternGlass.Res("StudioLinkBrush");
        _clearAll.MinHeight = BarHeight;
        _clearAll.Padding = new Thickness(8, 4, 8, 4);
        _selectSuggestions = Ui.Button(l["studio.captionTitles.select"], () => _vm.SelectAllWithSuggestionsAsync());
        _loading.VerticalAlignment = VerticalAlignment.Center;
        _loading.Margin = new Thickness(0, 8, 0, 0);

        // Sort: a small control apart, at the end: its icon and the order (named in full, "Sort by: Newest")
        _sortButton.Flyout = _sortMenu;
        _sortButton.MinHeight = BarHeight;
        _sortButton.Padding = new Thickness(10, 4, 10, 4);
        _sortButton.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
        _sortButton.BorderThickness = new Thickness(0);
        AutomationProperties.SetAutomationId(_sortButton, "Filter_sort");
        _sortMenu.Opening += (_, _) => BuildSortMenu();
        _bar.End = _sortButton;
        _page.Children.Add(_bar);

        var more = _reprocessRow;
        more.Visibility = Visibility.Collapsed;
        _reprocessAll = Ui.Button(l["studio.videos.reprocess.processAll"], () => ReprocessAllAsync(), id: "ReprocessAll");
        _reprocessAll.Visibility = Visibility.Collapsed;
        more.Children.Add(_reprocessAll);
        _scanReupload = Ui.Button(l["studio.videos.reupload.scan"], () => ScanForReuploadAsync(), id: "ScanReupload");
        _scanReupload.Visibility = Visibility.Collapsed;
        more.Children.Add(_scanReupload);
        _page.Children.Add(more);
        _page.Children.Add(_error);
        _page.Children.Add(_notice);
        _playlistJob.CloseButtonClick += (_, _) => _vm.DismissPlaylistJob();
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(_playlistJob, "VideosPlaylistJob");
        _page.Children.Add(_playlistJob);

        _selectionBar.Children.Add(_selectionLabel);
        _bulkEdit = Ui.Button(l["studio.videos.bulk.edit"], () => BulkEditAsync(), id: "BulkEdit");
        _selectionBar.Children.Add(_bulkEdit);
        _captionTitles = Ui.Button(l["studio.captionTitles.action"], () => CaptionTitlesAsync(), id: "CaptionTitles");
        _selectionBar.Children.Add(_captionTitles);
        var playlists = _playlistButton = new DropDownButton { Content = l["studio.videos.addToPlaylist"], Flyout = _playlistMenu };
        _playlistMenu.Opening += (_, _) =>
        {
            _playlistMenu.Items.Clear();
            foreach (var p in _uploads.Playlists)
            {
                var item = new MenuFlyoutItem { Text = p.TitleFor(_l.Language) };
                item.Click += (_, _) => Ui.Observe(_vm.AddSelectedToPlaylistAsync(p.Id, p.TitleFor(_l.Language)), "AddSelectedToPlaylistAsync");
                _playlistMenu.Items.Add(item);
            }
        };
        _selectionBar.Children.Add(playlists);
        _bulkSchedule = Ui.Button(l["studio.videos.bulk.schedule"], () => BulkScheduleAsync(), id: "BulkSchedule");
        _selectionBar.Children.Add(_bulkSchedule);
        _bulkDelete = Ui.Button(l["studio.videos.delete"], () => DeleteAsync(_vm.Selected.ToList()));
        _selectionBar.Children.Add(_bulkDelete);
        _selectMatching = Ui.Button("", () => _vm.SelectAllMatchingAsync(), id: "SelectAllMatching");
        _selectionBar.Children.Add(_selectMatching);
        _selectionBar.Children.Add(Ui.Button(l["studio.videos.bulk.clear"], () =>
        {
            _vm.SelectAll(false);
            RenderList();
        }));
        _selectionBar.Children.Add(_limit);
        _selectionHost.Content = _selectionBar;
        _all = new CheckBox { Content = l["studio.videos.selectAll"] };
        _all.Click += (_, _) =>
        {
            _vm.SelectAll(_all.IsChecked == true);
            RenderList();
        };
        _page.Children.Add(_all);
        _page.Children.Add(_selectionHost);
        _page.Children.Add(_list);
        _page.Children.Add(_empty);
        _more = new Button { Content = l["studio.videos.loadMore"], HorizontalAlignment = HorizontalAlignment.Center };
        _more.Click += (_, _) => Ui.Observe(_vm.LoadMoreAsync(), "LoadMoreAsync");
        _page.Children.Add(_more);
        // Recently deleted, in place of the list while its pill is chosen (web's "trash" tab)
        var deletedBody = new StackPanel { Spacing = 10 };
        deletedBody.Children.Add(new TextBlock { Text = l["studio.videos.statuses.deleted"], FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        deletedBody.Children.Add(new TextBlock { Text = l.Format("studio.videos.deletedIntro", VideosViewModel.RestoreDays), TextWrapping = TextWrapping.Wrap }.Dim(0.8));
        deletedBody.Children.Add(_deletedEmpty);
        deletedBody.Children.Add(_deleted);
        _deletedCard = LanternGlass.Card(deletedBody);
        _page.Children.Add(_deletedCard);

        // The next page as you near the end, as web Studio's list (Load more stays for keyboards and errors). The scroll
        // host is the window's, made once per page, so it is found once the page is in the tree.
        _page.Loaded += (_, _) =>
        {
            if (_scroller != null) return;
            DependencyObject? parent = _page;
            while (parent is not (null or ScrollViewer)) parent = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(parent);
            if (parent is not ScrollViewer scroller) return;
            _scroller = scroller;
            scroller.ViewChanged += (_, _) => LoadMoreIfNear();
            LoadMoreIfNear();
        };

        _vm.PropertyChanged += (sender, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(VideosViewModel.Items): RenderList(); break;
                case nameof(VideosViewModel.Selected): RenderSelection(); break;
                case nameof(VideosViewModel.SelectingAll): RenderSelection(); break;
                case nameof(VideosViewModel.Reprocessing):
                case nameof(VideosViewModel.CanScanForReupload):
                case nameof(VideosViewModel.ScanningFolder):
                    RenderReprocess();
                    break;
                case nameof(VideosViewModel.IsLoading):
                    _loading.IsActive = _vm.IsLoading;
                    // A short list (or a tall window) leaves nothing to scroll: fill the window
                    if (!_vm.IsLoading) Root.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, LoadMoreIfNear);
                    break;
                case nameof(VideosViewModel.HasMore): _more.Visibility = _vm.HasMore && !_vm.ShowingDeleted ? Visibility.Visible : Visibility.Collapsed; break;
                case nameof(VideosViewModel.ShowEmpty): RenderEmpty(); break;
                case nameof(VideosViewModel.Deleted): RenderDeleted(); break;
                case nameof(VideosViewModel.Counts):
                case nameof(VideosViewModel.Status):
                case nameof(VideosViewModel.CanSeeDeleted):
                case nameof(VideosViewModel.DuplicatesCount):
                case nameof(VideosViewModel.ActiveFilters):
                case nameof(VideosViewModel.CanClearAll):
                case nameof(VideosViewModel.Sort):
                case nameof(VideosViewModel.TitleSuggestionFilter):
                    RenderBar();
                    break;
                case nameof(VideosViewModel.ShowingDeleted):
                    RenderBar();
                    RenderMode();
                    break;
                case nameof(VideosViewModel.ErrorKey):
                    Ui.Show(_error, _vm.ErrorKey is { } k ? VideoTitleText.Show(_l, k) : null);
                    break;
                case nameof(VideosViewModel.NoticeKey):
                    Ui.Show(_notice, _vm.NoticeKey != null ? _vm.NoticeText(_l.Format) : null);
                    break;
                case nameof(VideosViewModel.PlaylistJob):
                    if (_watchedJob != null) _watchedJob.PropertyChanged -= OnPlaylistJobChanged;
                    _watchedJob = _vm.PlaylistJob;
                    if (_watchedJob != null) _watchedJob.PropertyChanged += OnPlaylistJobChanged;
                    RenderPlaylistJob();
                    break;
            }
        };
        _vm.Search.PropertyChanged += (sender, e) =>
        {
            if (e.PropertyName == nameof(_vm.Search.Suggestions)) ShowSuggestions();
            if (e.PropertyName == nameof(_vm.Search.Text) && _search.Text != _vm.Search.Text) _search.Text = _vm.Search.Text;
        };
        RenderList();
        RenderSelection();
        RenderDeleted();
        RenderBar();
        RenderMode();
    }

    public StackPanel Root { get; }

    /// <summary>The chips (the status when set, then each set filter), Clear all while anything is set, and the sort.</summary>
    private void RenderBar()
    {
        _chips.Clear();
        if (_vm.StatusIsSet) _chips.Add(Chip("status", _vm.StatusChipText.In(_l), StatusItems, _vm.ClearStatus));
        foreach (var key in _vm.ActiveFilters)
        {
            var k = key;
            _chips.Add(Chip(k.ToString(), _vm.ChipText(k).In(_l), VideosViewModel.IsToggle(k) ? null : () => FilterItems(k), () => _vm.ClearFilter(k)));
        }

        // Only what sits between the search and the spinner changes: the search keeps its place (and its focus while typing)
        if (_bar.Children.Count == 0)
        {
            _bar.Children.Add(_filterButton);
            _bar.Children.Add(_search);
            _bar.Children.Add(_loading);
            _bar.Children.Add(_sortButton);
        }

        while (_bar.Children[2] != _loading) _bar.Children.RemoveAt(2);
        var at = 2;
        foreach (var chip in _chips) _bar.Children.Insert(at++, chip);
        if (_vm.CanClearAll) _bar.Children.Insert(at++, _clearAll);
        if (_vm.TitleSuggestionFilter && _vm.Can("video.edit")) _bar.Children.Insert(at, _selectSuggestions);
        var order = Ui.Row(6);
        order.Children.Add(new FontIcon { Glyph = "\uE8CB", FontSize = 14 });
        order.Children.Add(new TextBlock { Text = _l[VideosViewModel.SortKey(_vm.Sort)], VerticalAlignment = VerticalAlignment.Center });
        _sortButton.Content = order;
        var sort = _vm.SortText.In(_l);
        AutomationProperties.SetName(_sortButton, sort);
        ToolTipService.SetToolTip(_sortButton, sort);
    }

    /// <summary>The bar's controls are one height, so its line reads as one.</summary>
    private const double BarHeight = 36;

    /// <summary>CI: the bar is one line.</summary>
    public bool BarIsOneLine => _bar.OneLine;

    /// <summary>
    /// A set filter: its text opens its choices (none for a yes/no filter), × removes only it. The set look: a 2 px gold
    /// edge on a gold tint, semibold text.
    /// </summary>
    private FrameworkElement Chip(string name, string text, Func<IEnumerable<MenuFlyoutItemBase>>? choices, Action remove)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 0 };
        var transparent = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
        var label = new TextBlock { Text = text, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        if (choices != null)
        {
            // The label reopens that filter's choices; no chevron (the spec's chip is its label and ×)
            var menu = new MenuFlyout();
            menu.Opening += (_, _) =>
            {
                menu.Items.Clear();
                foreach (var item in choices()) menu.Items.Add(item);
            };
            var open = new Button { Content = label, Flyout = menu, Background = transparent, BorderThickness = new Thickness(0), Padding = new Thickness(12, 2, 2, 2), MinHeight = 32 };
            AutomationProperties.SetName(open, _l.Format("studio.videos.filters.change", text));
            AutomationProperties.SetAutomationId(open, "Chip_" + name);
            row.Children.Add(open);
        }
        else
        {
            label.Margin = new Thickness(12, 0, 2, 0);
            AutomationProperties.SetAutomationId(label, "Chip_" + name);
            row.Children.Add(label);
        }

        var x = new Button { Content = new FontIcon { Glyph = "\uE711", FontSize = 10 }, Background = transparent, BorderThickness = new Thickness(0), Width = 28, Height = 28, Padding = new Thickness(0), CornerRadius = new CornerRadius(14), VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(x, _l.Format("studio.videos.filters.remove", text));
        AutomationProperties.SetAutomationId(x, "ChipRemove_" + name);
        x.Click += (_, _) => remove();
        row.Children.Add(x);
        return new Border
        {
            Child = row,
            MinHeight = BarHeight,
            CornerRadius = new CornerRadius(18),
            BorderThickness = new Thickness(2),
            BorderBrush = LanternGlass.Res("StudioPickedEdgeBrush"),
            Background = LanternGlass.Res("StudioSelectedBrush"),
            Padding = new Thickness(0, 0, 2, 0),
        };
    }

    /// <summary>A menu choice with a check on the chosen one; choosing the chosen one again deselects it.</summary>
    private static ToggleMenuFlyoutItem Choice(string text, bool chosen, Action pick, string? id = null)
    {
        var item = new ToggleMenuFlyoutItem { Text = text, IsChecked = chosen };
        if (id != null) AutomationProperties.SetAutomationId(item, id);
        item.Click += (_, _) => pick();
        return item;
    }

    private IEnumerable<MenuFlyoutItemBase> StatusItems()
    {
        foreach (var choice in _vm.ListChoices)
        {
            if (choice.SeparatorBefore) yield return new MenuFlyoutSeparator();
            var name = _l[choice.LabelKey];
            var text = choice.Count is { } n ? _l.Format("studio.videos.statusCount", name, n) : name;
            var c = choice;
            yield return Choice(text, choice.Selected, () => _vm.ChooseList(c), "Status_" + (choice.Status is { } st ? StudioContent.Wire(st) : "deleted"));
        }
    }

    private IEnumerable<MenuFlyoutItemBase> FilterItems(VideoFilterKey key)
    {
        var choices = _vm.Choices(key);
        for (var i = 0; i < choices.Count; i++)
        {
            var index = i;
            yield return Choice(choices[i].Text.In(_l), choices[i].Selected, () => _vm.Choose(key, index));
        }
    }

    private void ExpandStatus(object? sender, object e)
    {
        _filterMenu.Opened -= ExpandStatus;
        // Asked again until it is open: on a busy runner one request, made while the menu still opens, is lost, and the
        // frame then waited for the submenu until the app's time ran out. A submenu that never opens still fails the frame.
        var tries = 0;
        var timer = _list.DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(300);
        timer.IsRepeating = true;
        timer.Tick += (_, _) =>
        {
            if (++tries > 20 || !_filterMenu.IsOpen)
            {
                timer.Stop();
                return;
            }

            if (_statusSub == null) return;
            var peer = FrameworkElementAutomationPeer.FromElement(_statusSub) ?? FrameworkElementAutomationPeer.CreatePeerForElement(_statusSub);
            if (peer?.GetPattern(PatternInterface.ExpandCollapse) is not IExpandCollapseProvider expander) return;
            if (expander.ExpandCollapseState == ExpandCollapseState.Expanded) timer.Stop();
            else expander.Expand();
        };
        timer.Start();
    }

    /// <summary>
    /// The Filter menu: every category, Status first, each a submenu of its choices (its value beside it while set), then
    /// the yes/no filters. Choosing applies at once.
    /// </summary>
    private void BuildFilterMenu()
    {
        _filterMenu.Items.Clear();
        var status = new MenuFlyoutSubItem
        {
            Text = _vm.StatusIsSet ? _vm.StatusChipText.In(_l) : _l["studio.videos.filters.status"],
        };
        AutomationProperties.SetAutomationId(status, "Filter_status");
        foreach (var item in StatusItems()) status.Items.Add(item);
        _filterMenu.Items.Add(status);
        _statusSub = status;
        var offered = _vm.OfferedFilters;
        foreach (var key in offered.Where(k => !VideosViewModel.IsToggle(k)))
        {
            var sub = new MenuFlyoutSubItem { Text = _vm.IsSet(key) ? _vm.ChipText(key).In(_l) : _l[VideosViewModel.NameKey(key)] };
            AutomationProperties.SetAutomationId(sub, "Filter_" + key.ToString().ToLowerInvariant());
            foreach (var item in FilterItems(key)) sub.Items.Add(item);
            _filterMenu.Items.Add(sub);
        }

        var toggles = offered.Where(VideosViewModel.IsToggle).ToList();
        if (toggles.Count > 0) _filterMenu.Items.Add(new MenuFlyoutSeparator());
        foreach (var key in toggles)
        {
            var k = key;
            _filterMenu.Items.Add(Choice(_vm.MenuText(k).In(_l), _vm.IsSet(k), () => _vm.Choose(k, 0), "Filter_" + k.ToString().ToLowerInvariant()));
        }
    }

    private void BuildSortMenu()
    {
        _sortMenu.Items.Clear();
        foreach (var sort in VideosViewModel.Sorts)
        {
            var s = sort;
            _sortMenu.Items.Add(Choice(_l[VideosViewModel.SortKey(s)], s == _vm.Sort, () => _vm.ChooseSort(s)));
        }
    }

    /// <summary>The list and its filters, or Recently deleted.</summary>
    private void RenderMode()
    {
        var list = _vm.ShowingDeleted ? Visibility.Collapsed : Visibility.Visible;
        _list.Visibility = list;
        _all.Visibility = list;
        if (_deletedCard != null) _deletedCard.Visibility = _vm.ShowingDeleted ? Visibility.Visible : Visibility.Collapsed;
        RenderEmpty();
        RenderSelection();
        _more.Visibility = _vm.HasMore && !_vm.ShowingDeleted ? Visibility.Visible : Visibility.Collapsed;
    }

    private void LoadMoreIfNear()
    {
        if (Editor != null || _page.Visibility == Visibility.Collapsed || _scroller is not { } scroller || !_vm.HasMore || _vm.IsLoading || _vm.ShowingDeleted || _vm.ErrorKey != null || !Root.IsLoaded) return;
        if (scroller.ScrollableHeight - scroller.VerticalOffset <= Math.Max(600, scroller.ViewportHeight)) Ui.Observe(_vm.LoadMoreAsync(), "LoadMoreAsync");
    }

    /// <summary>CI: every video of the chosen status is in the list (all pages loaded) and as many as its pill counts.</summary>
    public bool ListIsWhole => !_vm.HasMore && !_vm.IsLoading && _vm.CountOf(_vm.Status) is { } n && _vm.Items.Count == n;

    private sealed class SuggestionItem
    {
        public SuggestionItem(string text, string kind, Action? action = null)
        {
            Text = text;
            Kind = kind;
            Action = action;
        }

        public string Text { get; }
        public string Kind { get; }
        public Action? Action { get; }

        // Narrator reads "<title>, <kind>".
        public override string ToString() => Kind.Length == 0 ? Text : Text + ", " + Kind;
    }

    private void ShowSuggestions()
    {
        var items = _vm.Search.Suggestions.Select(s => new SuggestionItem(s.Text, s.Kind == SuggestionKind.Query ? _l["studio.videos.recent"] : _l["studio.tab.videos"])).ToList();
        _search.ItemsSource = items;
        Announce(items.Count > 0 ? _l.Plural("studio.videos.suggestions", items.Count) : "");
    }

    private void ShowRecents()
    {
        var items = _vm.Search.Recents.Select(r => new SuggestionItem(r, _l["studio.videos.recent"])).ToList();
        if (items.Count > 0) items.Add(new SuggestionItem(_l["studio.videos.clearRecent"], "", () => Ui.Observe(ClearRecentsAsync(), "ClearRecentsAsync")));
        _search.ItemsSource = items;
        _search.IsSuggestionListOpen = items.Count > 0;
    }

    private async Task ClearRecentsAsync()
    {
        _search.Text = "";
        if (_root() is { } root && await Confirm.AskAsync(root, _direction, _l["studio.videos.clearRecentTitle"], _l["studio.videos.clearRecentBody"], _l["studio.videos.clearRecent"], _l["common.cancel"]))
        {
            _vm.Search.ClearRecents();
        }
    }

    private void Announce(string text)
    {
        if (text.Length == 0) return;
        var peer = FrameworkElementAutomationPeer.FromElement(_search) ?? FrameworkElementAutomationPeer.CreatePeerForElement(_search);
        peer?.RaiseNotificationEvent(AutomationNotificationKind.Other, AutomationNotificationProcessing.MostRecent, text, "suggestions");
    }

    /// <summary>CI screenshots: "search", "edit", "bulk" or "delete".</summary>
    public void RunScene(string scene)
    {
        switch (scene)
        {
            case "search":
            {
                // A query that visibly narrows the list (the Seerah video only), in the page's language.
                // (Published: the Seerah video is still processing, on the Processing pill.)
                var q = _l.Language == "ar" ? "حديث" : "Hadith";
                _search.Text = q;
                _vm.Search.Submit(q);
                break;
            }
            case "edit" when _vm.Items.Count > 0:
                Ui.Observe(EditAsync(_vm.Items[0]), "EditAsync");
                // The full editor: change a title, then Back asks whether to discard it.
                Editor?.RunEditScene();
                break;
#if DEMO_HOOKS
            case AlUmmahNow.Studio.Demo.TitleScenes.Edit when _vm.Items.Count > 0:
                Ui.Observe(QuickEditAsync(AlUmmahNow.Studio.Demo.TitleScenes.Video(_vm.Items, _l.Language)), "QuickEditAsync");
                break;
            case AlUmmahNow.Studio.Demo.TitleScenes.EditOver when _vm.Items.Count > 0:
                Ui.Observe(QuickEditAsync(AlUmmahNow.Studio.Demo.TitleScenes.Video(_vm.Items, _l.Language), AlUmmahNow.Studio.Demo.TitleScenes.Over(_l.Language)), "QuickEditAsync");
                break;
            case AlUmmahNow.Studio.Demo.TitleScenes.EditorOver when _vm.Items.Count > 0:
                Ui.Observe(EditAsync(AlUmmahNow.Studio.Demo.TitleScenes.Video(_vm.Items, _l.Language)), "EditAsync");
                Editor?.RunEditScene(titleOver: true);
                break;
            case AlUmmahNow.Studio.Demo.TagScenes.Editor when _vm.Items.Count > 0:
            case AlUmmahNow.Studio.Demo.TagScenes.TooLong when _vm.Items.Count > 0:
            case AlUmmahNow.Studio.Demo.TagScenes.Typing when _vm.Items.Count > 0:
                Ui.Observe(EditAsync(AlUmmahNow.Studio.Demo.TagScenes.Video(_vm.Items, _l.Language)), "EditAsync");
                Editor?.RunTagScene(scene);
                break;
            case AlUmmahNow.Studio.Demo.TagScenes.Edit when _vm.Items.Count > 0:
                Ui.Observe(QuickEditAsync(AlUmmahNow.Studio.Demo.TagScenes.Video(_vm.Items, _l.Language)), "QuickEditAsync");
                break;
            case var s when AlUmmahNow.Studio.Demo.CollaborationScenes.IsField(s) && _vm.Items.FirstOrDefault(v => v.Id == AlUmmahNow.Studio.Demo.CollaborationScenes.VideoId) is { } credited:
                Ui.Observe(EditAsync(credited), "EditAsync");
                Editor?.RunCollaboratorsScene(scene);
                break;
            case var s when AlUmmahNow.Studio.Demo.CollaborationScenes.IsTab(s):
                OpenTab(collaborations: true);
                if (_collaborations != null) Ui.Observe(_collaborations.RunSceneAsync(scene), scene);
                break;
            case AlUmmahNow.Studio.Demo.TagScenes.Bulk:
                _vm.SelectAll(true);
                RenderList();
                Ui.Observe(BulkEditAsync(AlUmmahNow.Studio.Demo.TagScenes.Fill), "BulkEditAsync");
                break;
#endif
            case "bulk":
                _vm.SelectAll(true);
                RenderList();
                Ui.Observe(BulkEditAsync(), "BulkEditAsync");
                break;
            case "delete":
                _vm.SelectAll(true);
                RenderList();
                Ui.Observe(DeleteAsync(_vm.Selected.ToList()), "DeleteAsync");
                break;
            case "private":
                // Its first card has one line of details and its second two, at some widths
                _vm.Choose(VideoFilterKey.Visibility, 2);
                break;
            case "deleted":
            case "deleted-open":
                _vm.ShowDeleted();
                break;
            case "reupload-find":
            case "reupload-review":
            case "reupload-review-find":
                Ui.Observe(RunReuploadSceneAsync(scene), "RunReuploadSceneAsync");
                break;
            // The filter bar (owner review): three filters set; the Filter menu; Needs attention with its reason chips;
            // Has duplicates.
            case "filters-three":
                _vm.Choose(VideoFilterKey.Visibility, 1);
                _vm.Choose(VideoFilterKey.Type, 1);
                _vm.Choose(VideoFilterKey.Uploaded, 3);
                break;
            case "filters-menu":
            case "filters-status":
            {
                _sceneTimer = _list.DispatcherQueue.CreateTimer();
                _sceneTimer.Interval = TimeSpan.FromMilliseconds(1500);
                _sceneTimer.IsRepeating = false;
                var status = scene == "filters-status";
                _sceneTimer.Tick += (_, _) =>
                {
                    if (status)
                    {
                        // Open the real Status submenu beside the Filter menu, as a pointer or the keyboard would
                        // (its automation peer expands it), so the frame shows the menu and submenu side by side.
                        _filterMenu.Opened += ExpandStatus;
                    }

                    _filterMenu.ShowAt(_filterButton);
                };
                _sceneTimer.Start();
                break;
            }
            case "attention":
                _vm.ShowStatus(StudioContentStatus.NeedsAttention);
                break;
            case "duplicates-filter":
                _vm.Choose(VideoFilterKey.Duplicates, 0);
                break;
            case "processing":
            case "failed":
            case "scheduled":
            case "drafts":
                _vm.ShowStatus(StudioContent.Parse(scene)!.Value);
                break;
            case "allvideos":
            {
                // As someone scrolling to the end, again and again, until the last page is in
                var tries = 0;
                _sceneTimer = _list.DispatcherQueue.CreateTimer();
                _sceneTimer.Interval = TimeSpan.FromMilliseconds(200);
                _sceneTimer.IsRepeating = true;
                _sceneTimer.Tick += (_, _) =>
                {
                    tries++;
                    _scroller?.ChangeView(null, _scroller.ScrollableHeight, null, true);
                    if (ListIsWhole || tries >= 100) _sceneTimer.Stop();
                };
                _sceneTimer.Start();
                break;
            }
        }
    }

    /// <summary>
    /// The grid gives every card the first card's height, so when any card in the list has reasons each card keeps the
    /// same room for two rows of them; a video with more than two shows its first and "+N more", a menu of the rest.
    /// </summary>
    private const double AttentionRoom = 26 * 2 + 8 + 6;

    private FrameworkElement AttentionChips(StudioVideo v)
    {
        var chips = new WrapRow { Margin = new Thickness(28, 6, 0, 0) };
        var room = new Grid { Height = AttentionRoom, VerticalAlignment = VerticalAlignment.Top };
        room.Children.Add(chips);
        if (v.Attention.Count == 0) return room;
        AutomationProperties.SetName(chips, _l["studio.videos.attention.label"]);
        var shown = v.Attention.Count > 2 ? v.Attention.Take(1).ToList() : v.Attention.ToList();
        foreach (var reason in shown)
        {
            var r = reason;
            var text = _l[VideosViewModel.ReasonKey(r)];
            var chip = AttentionChip(text);
            AutomationProperties.SetName(chip, _l.Format("studio.videos.attention.fix", text));
            AutomationProperties.SetAutomationId(chip, "Attention_" + StudioAttention.Wire(r));
            chip.Click += (_, _) => Ui.Observe(FixAsync(v, r), "FixAsync");
            chips.Children.Add(chip);
        }

        if (v.Attention.Count > 2)
        {
            var rest = v.Attention.Skip(1).ToList();
            var menu = new MenuFlyout();
            foreach (var reason in rest)
            {
                var r = reason;
                var text = _l[VideosViewModel.ReasonKey(r)];
                var item = new MenuFlyoutItem { Text = text };
                AutomationProperties.SetName(item, _l.Format("studio.videos.attention.fix", text));
                AutomationProperties.SetAutomationId(item, "Attention_" + StudioAttention.Wire(r));
                item.Click += (_, _) => Ui.Observe(FixAsync(v, r), "FixAsync");
                menu.Items.Add(item);
            }

            var more = AttentionChip(_l.Format("studio.videos.attention.more", rest.Count));
            AutomationProperties.SetAutomationId(more, "Attention_more");
            more.Flyout = menu;
            chips.Children.Add(more);
        }

        return room;
    }

    /// <summary>As web's reason chip: a warning mark and the reason in the text colour, on the page's surface, a primary edge.</summary>
    private static Button AttentionChip(string text)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        row.Children.Add(new FontIcon { Glyph = "\uE7BA", FontSize = 12, Foreground = LanternGlass.Res("StudioTextBrush"), VerticalAlignment = VerticalAlignment.Center });
        row.Children.Add(new TextBlock
        {
            Text = text, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.Medium, Foreground = LanternGlass.Res("StudioTextBrush"),
            TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1, VerticalAlignment = VerticalAlignment.Center,
        });
        return new Button
        {
            Content = row,
            Padding = new Thickness(8, 2, 10, 3),
            MinHeight = 26,
            MaxWidth = 200,
            CornerRadius = new CornerRadius(13),
            BorderThickness = new Thickness(1),
            BorderBrush = LanternGlass.Res("StudioPickedEdgeBrush"),
            Background = LanternGlass.Res("StudioPageBrush"),
        };
    }

    /// <summary>Opens where a reason is fixed (web's attentionHref).</summary>
    private async Task FixAsync(StudioVideo v, StudioAttentionReason reason)
    {
        var fix = AttentionFix.For(reason);
        switch (fix.Kind)
        {
            case AttentionFixKind.ShowList:
                _vm.ShowStatus(fix.List);
                break;
            case AttentionFixKind.Duplicates:
                OpenDuplicates?.Invoke(v.DuplicateGroupId);
                break;
            default:
                await EditAsync(v);
                Editor?.ScrollToSection(fix.Section);
                break;
        }
    }

    /// <summary>"Possible duplicate": the window opens Duplicates at that group's comparison (or the list without one).</summary>
    public Action<string?>? OpenDuplicates { get; set; }

    /// <summary>CI: how many chips the filter bar shows.</summary>
    public int ChipCount => _vm.ChipCount;

    /// <summary>CI: Recently deleted is chosen and the whole of its card is on screen.</summary>
    public bool DeletedIsShown
    {
        get
        {
            if (!_vm.ShowingDeleted || _deletedCard is not { Visibility: Visibility.Visible, ActualHeight: > 0 } card) return false;
            DependencyObject? parent = card;
            while (parent is not (null or ScrollViewer)) parent = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(parent);
            if (parent is not ScrollViewer scroll) return false;
            var top = card.TransformToVisual(scroll).TransformPoint(new global::Windows.Foundation.Point(0, 0)).Y;
            return top >= 0 && top + card.ActualHeight <= scroll.ViewportHeight + 1;
        }
    }

    private void RenderSelection()
    {
        var n = _vm.Selected.Count;
        _selectionHost.Visibility = n > 0 && !_vm.ShowingDeleted ? Visibility.Visible : Visibility.Collapsed;
        _selectionLabel.Text = _l.Format("studio.videos.selected", n);
        var over = _vm.OverOtherLimit;
        _bulkEdit.Visibility = Shown(_vm.Can("video.edit"));
        _captionTitles.Visibility = Shown(_vm.Can("video.edit"));
        _playlistButton.Visibility = Shown(_vm.Can("playlist.manage"));
        _bulkSchedule.Visibility = Shown(_vm.BulkScheduleOn);
        _bulkDelete.Visibility = Shown(_vm.Can("video.delete"));
        foreach (var c in new Control[] { _playlistButton, _bulkSchedule, _bulkDelete }) c.IsEnabled = !over;
        _selectMatching.Visibility = Shown(_vm.CanSelectAllMatching || _vm.SelectingAll);
        _selectMatching.IsEnabled = !_vm.SelectingAll;
        _selectMatching.Content = _vm.SelectingAll ? _l["studio.bulk.loadingMatching"] : _l.Format("studio.bulk.selectAllMatching", _vm.MatchingCount is { } m ? _l.Number(m) : "…");
        Ui.Status(_limit, over ? _l.Format("studio.bulk.otherActionsLimit", VideosViewModel.MaxOtherSelection) : null);
        _selectSuggestions.IsEnabled = !_vm.SelectingAll;
        RenderReprocess();
    }

    private static Visibility Shown(bool on) => on ? Visibility.Visible : Visibility.Collapsed;

    private void RenderReprocess()
    {
        _reprocessAll.Visibility = Shown(_vm.CanReprocessAll);
        _reprocessAll.IsEnabled = !_vm.Reprocessing;
        _scanReupload.Visibility = Shown(_vm.CanScanForReupload && PickFolder != null);
        _scanReupload.IsEnabled = !_vm.ScanningFolder;
        // An empty row would still take the page's spacing: a gap above Select all
        _reprocessRow.Visibility = _reprocessAll.Visibility == Visibility.Visible || _scanReupload.Visibility == Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
        _scanReupload.Content = _vm.ScanningFolder ? _l["studio.videos.reupload.scanning"] : _l["studio.videos.reupload.scan"];
    }

    /// <summary>
    /// "Scan folder to upload again": a folder, the files found in it for the failed videos that need uploading again,
    /// a review, then the checked files go to Uploads with their videos' details. A video not found, or with more than
    /// one possible file, has "Find file": the folder's files searched by the video's name, to choose one.
    /// </summary>
    private async Task ScanForReuploadAsync(string? sceneFolder = null, bool sceneFind = false)
    {
        var folder = sceneFolder ?? (PickFolder == null ? null : await PickFolder());
        if (string.IsNullOrEmpty(folder)) return;
        if (await _vm.ScanFolderAsync(folder) is not { } review || _root() is not { } root) return;
        if (review.Result.VideoCount == 0)
        {
            _vm.Notify(new NoticePart("studio.videos.reupload.nothingToFind"));
            return;
        }

        var body = new StackPanel { Spacing = 8, MinWidth = 420 };
        var boxes = new List<(CheckBox Box, ReuploadMatch Match)>();
        var scroll = ScrollRoom.Dialog(body, 520);
        var dialog = new ContentDialog
        {
            FlowDirection = _direction,
            Title = _l["studio.videos.reupload.title"],
            Content = scroll,
            CloseButtonText = _l["common.cancel"],
            DefaultButton = ContentDialogButton.Primary,
        };
        FindFileView? finder = null;
        var syncing = false;
        void Sync()
        {
            syncing = true;
            foreach (var (box, match) in boxes) box.IsChecked = review.IsChecked(match);
            syncing = false;
            // While a file is being found the finder's Back and Use are the only actions: no text hides a dialog button
            dialog.PrimaryButtonText = finder == null ? _l.Format("studio.videos.reupload.upload", review.CheckedCount) : "";
            dialog.CloseButtonText = finder == null ? _l["common.cancel"] : "";
            dialog.IsPrimaryButtonEnabled = review.CheckedCount > 0 && finder == null;
        }

        TextBlock Heading(string text) => new()
        {
            Text = text,
            Margin = new Thickness(0, 8, 0, 0),
            TextWrapping = TextWrapping.Wrap,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        };

        ButtonBase FindButton(StudioVideo video, string key)
        {
            var find = new HyperlinkButton { Content = _l[key], Padding = new Thickness(0, 2, 0, 2) };
            AutomationProperties.SetName(find, _l[key] + " " + video.TitleFor(_l.Language));
            AutomationProperties.SetAutomationId(find, "FindFile_" + video.Id);
            find.Click += (_, _) => Find(video);
            return find;
        }

        void Section(string heading, IReadOnlyList<ReuploadMatch> rows, bool findOther)
        {
            if (rows.Count == 0) return;
            body.Children.Add(Heading(heading));
            foreach (var group in rows.GroupBy(r => r.Video.Id))
            {
                foreach (var match in group)
                {
                    var text = new StackPanel { Spacing = 2 };
                    text.Children.Add(Ui.Clamp(new TextBlock { Text = match.Video.TitleFor(_l.Language) }));
                    text.Children.Add(new TextBlock
                    {
                        Text = _l.Format("studio.videos.reupload.file", Localizer.IsolateFileName(Path.GetFileName(match.FilePath)),
                            _l.Format("unit.mb", ReuploadReview.Megabytes(match.FileSize)), _l[ReuploadReview.ReasonKey(match.Reason)]),
                        TextWrapping = TextWrapping.Wrap,
                    }.Dim(0.8));
                    var box = new CheckBox { Content = text };
                    AutomationProperties.SetName(box, match.Video.TitleFor(_l.Language) + ", " + Path.GetFileName(match.FilePath));
                    ToolTipService.SetToolTip(box, match.FilePath);
                    box.Click += (_, _) =>
                    {
                        if (syncing) return;
                        review.SetChecked(match, box.IsChecked == true);
                        Sync();
                    };
                    boxes.Add((box, match));
                    body.Children.Add(box);
                }

                if (findOther) body.Children.Add(FindButton(group.First().Video, "studio.videos.reupload.findOther"));
            }
        }

        void Render()
        {
            body.Children.Clear();
            boxes.Clear();
            body.Children.Add(new TextBlock
            {
                Text = _l.Format("studio.videos.reupload.summary", review.FoundCount, review.Result.VideoCount, Localizer.IsolatePath(folder)),
                TextWrapping = TextWrapping.Wrap,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            });
            body.Children.Add(new TextBlock { Text = _l.Format("studio.videos.reupload.scanned", review.Result.ScannedFileCount), TextWrapping = TextWrapping.Wrap }.Dim(0.8));
            if (review.FoundCount == 0) body.Children.Add(new TextBlock { Text = _l["studio.videos.reupload.none"], TextWrapping = TextWrapping.Wrap });
            Section(_l["studio.videos.reupload.found"], review.Result.Matched, false);
            Section(_l["studio.videos.reupload.unsure"], review.Result.Ambiguous, true);
            Section(_l["studio.videos.reupload.chosen"], review.Chosen, true);
            if (review.Missing.Count > 0)
            {
                body.Children.Add(Heading(_l.Format("studio.videos.reupload.missing", review.Missing.Count)));
                foreach (var v in review.Missing)
                {
                    var row = new Grid { ColumnSpacing = 8 };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    var title = Ui.Clamp(new TextBlock { Text = v.TitleFor(_l.Language), VerticalAlignment = VerticalAlignment.Center }).Dim(0.8);
                    row.Children.Add(title);
                    var find = FindButton(v, "studio.videos.reupload.findFile");
                    Grid.SetColumn(find, 1);
                    row.Children.Add(find);
                    body.Children.Add(row);
                }
            }

            Sync();
        }

        // "Find file" in place of the list, with its own Back and Use: a dialog cannot open over a dialog
        void Find(StudioVideo video)
        {
            var search = _vm.FindFile(video);
            var view = new FindFileView(_l, search, PickFolder, _vm.RememberReuploadFolder);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
            actions.Children.Add(Ui.Button(_l["studio.videos.find.back"], Back, id: "FindFileBack"));
            var use = Ui.Button(_l["studio.videos.find.choose"], Use, accent: true, id: "FindFileUse");
            actions.Children.Add(use);
            view.Root.Children.Add(actions);
            view.SelectionChanged += (_, _) => use.IsEnabled = view.Selected != null;
            view.Activated += (_, _) => Use();
            void Use()
            {
                if (view.Selected is not { } hit) return;
                review.Choose(video, hit.Path, hit.Size);
                Back();
            }

            finder = view;
            // The scan's own list of files: nothing is read again
            search.SetFiles(folder, review.Result.Files);
            use.IsEnabled = view.Selected != null;
            scroll.Content = ScrollRoom.DialogPart(view.Root);
            Sync();
            view.FocusSearch();
        }

        void Back()
        {
            finder = null;
            scroll.Content = body;
            Render();
        }

        // Escape or Cancel while finding a file goes back to the list, not out of the review
        dialog.Closing += (_, e) =>
        {
            if (finder == null || e.Result == ContentDialogResult.Primary) return;
            e.Cancel = true;
            Back();
        };
        Render();
        Func<FindFileView?> findView = () => finder;
        dialog.Opened += (_, _) =>
        {
            _reviewDialog = dialog;
            _findView = findView;
            if (sceneFind && (review.Missing.FirstOrDefault() ?? review.Result.Ambiguous.FirstOrDefault()?.Video) is { } first) Find(first);
        };
        ContentDialogResult result;
        try
        {
            result = await DialogAvailability.ShowAsync(LanternGlass.Dialog(dialog, destructive: false), root);
        }
        finally
        {
            if (ReferenceEquals(_reviewDialog, dialog)) _reviewDialog = null;
            if (ReferenceEquals(_findView, findView)) _findView = null;
        }
        if (result != ContentDialogResult.Primary) return;
        var queued = _uploads.QueueReuploads(review.Checked, review.Result.ChannelId);
        // A title over the cap isn't queued: the Upload page says why
        if (queued == 0 && _uploads.ErrorKey != VideoTitleText.TooLongKey) return;
        if (queued > 0) _vm.Notify(new NoticePart("studio.videos.reupload.queued", queued));
        OpenUpload?.Invoke();
    }

    private ContentDialog? _reviewDialog;
    private Func<FindFileView?>? _findView;

    /// <summary>CI: the scan's review is shown.</summary>
    public bool ReviewShown => _reviewDialog != null;

    /// <summary>CI: a "Find file" list is shown, with the likeliest file first.</summary>
    public bool FindShown => _findView?.Invoke() is { HasResults: true };

    /// <summary>
    /// CI (the owner's channel, AUN_REUPLOAD_DIR): on the Failed list, "Upload again" on the video to upload again opens
    /// "Find file" in that folder (reupload-find), or the folder is scanned and its review shown (reupload-review), with
    /// "Find file" open for the video not found (reupload-review-find).
    /// </summary>
    private async Task RunReuploadSceneAsync(string scene)
    {
        _vm.ShowStatus(StudioContentStatus.Failed);
        for (var i = 0; i < 100 && (_vm.IsLoading || !_vm.CanScanForReupload || _vm.Items.Count == 0); i++) await Task.Delay(100);
        var folder = AlUmmahNow.App.Demo.DemoHooks.ReuploadDir;
        if (folder == null) return;
        if (scene == "reupload-find")
        {
            _vm.ReuploadFolder = folder;
            if (_vm.Items.FirstOrDefault(ReuploadFolderScanner.NeedsUploadAgain) is { } v) await UploadAgainAsync(v);
        }
        else await ScanForReuploadAsync(folder, scene == "reupload-review-find");
    }

    /// <summary>No card cuts its Edit and Delete (CI's scenarios ask): the grid gives every card one height.</summary>
    public bool CardsAreWhole => _cards.Where(c => c.Card.IsLoaded && c.Card.ActualHeight > 0).All(c =>
        c.Footer.TransformToVisual(c.Card).TransformPoint(new global::Windows.Foundation.Point(0, c.Footer.ActualHeight)).Y <= c.Card.ActualHeight + 0.5);

    /// <summary>
    /// Text in the room of two lines, whether it takes one or two, so every card has one height, which is what the grid
    /// gives them, and a row's buttons are on one line. The room is two lines of both scripts, unseen: it grows with the
    /// system's text size.
    /// </summary>
    private static Grid InTwoLines(TextBlock text)
    {
        text.TextWrapping = TextWrapping.Wrap;
        text.MaxLines = 2;
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        var room = new TextBlock { Text = "Aغ\nAغ", FontSize = text.FontSize, FontWeight = text.FontWeight, Opacity = 0, IsHitTestVisible = false };
        AutomationProperties.SetAccessibilityView(room, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        var grid = new Grid();
        grid.Children.Add(room);
        grid.Children.Add(text);
        return grid;
    }

    /// <summary>
    /// Each thumbnail decoded once: the list is rebuilt on every change (select, filter, delete), and a new
    /// picture per rebuild put the placeholder film back on every card until it downloaded again.
    /// </summary>
    private readonly Dictionary<Uri, Microsoft.UI.Xaml.Media.Imaging.BitmapImage> _thumbnails = new();

    private Microsoft.UI.Xaml.Media.Imaging.BitmapImage Thumbnail(Uri url)
    {
        if (!_thumbnails.TryGetValue(url, out var image))
        {
            image = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(url) { DecodePixelWidth = 520 };
            _thumbnails[url] = image;
        }

        return image;
    }

    private void RenderList()
    {
        // Drawn again while someone reads it: the page stays where it is
        var isAgain = _cards.Count > 0 && _vm.Items.Count > 0;
        if (isAgain && Editor == null && _scroller is { VerticalOffset: > 0 and var was } scroller)
        {
            Root.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (Math.Abs(scroller.VerticalOffset - was) > 1) scroller.ChangeView(null, was, null, true);
            });
        }

        _cards.Clear();
        _attentionRoom = _vm.Items.Any(v => v.Attention.Count > 0);
        // Keep only the thumbnails still on the list
        var shown = _vm.Items.Select(v => Uri.TryCreate(v.ThumbnailUrl, UriKind.Absolute, out var u) ? u : null).OfType<Uri>().ToHashSet();
        foreach (var gone in _thumbnails.Keys.Where(u => !shown.Contains(u)).ToList()) _thumbnails.Remove(gone);
        _list.ItemsSource = _vm.Items.Select(Card).ToList();

        RenderEmpty();
        _more.Visibility = _vm.HasMore && !_vm.ShowingDeleted ? Visibility.Visible : Visibility.Collapsed;
        RenderSelection();
    }

    /// <summary>
    /// A video card: the thumbnail (night tile until it loads) with visibility/status and duration on it;
    /// the title as the selection checkbox's content; views and date; Edit and Delete in the footer, end-aligned.
    /// </summary>
    private FrameworkElement Card(StudioVideo v)
    {
        var title = v.TitleFor(_l.Language);
        var gold = LanternGlass.Brush(LanternGlass.Gold, HighContrastRole.Highlight);
        var thumb = new Grid { Height = 146 };
        thumb.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(13, 13, 0, 0),
            Background = LanternGlass.Film(),
            Child = new FontIcon { Glyph = "\uE8B2", FontSize = 40, Foreground = gold },
        });
        if (Uri.TryCreate(v.ThumbnailUrl, UriKind.Absolute, out var url))
        {
            thumb.Children.Add(LanternGlass.Picture(Thumbnail(url), new CornerRadius(13, 13, 0, 0)));
        }

        var (pillKey, _) = VideoBadge.Of(v);
        var pillText = _l[pillKey];
        // As web's row: the status in the text colour, never a tone of its own (on the thumbnail, as the duration is)
        var pillColor = LanternGlass.OnNight;
        thumb.Children.Add(Chip(pillText, pillColor, HorizontalAlignment.Right, VerticalAlignment.Top));
        if (v.DurationSeconds is { } d && d > 0) thumb.Children.Add(Chip(_l.Duration(d), LanternGlass.OnNight, HorizontalAlignment.Right, VerticalAlignment.Bottom, 4));

        var check = new CheckBox
        {
            IsChecked = _vm.IsSelected(v.Id),
            MinWidth = 0,
            Content = InTwoLines(new TextBlock { Text = title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold }),
        };
        AutomationProperties.SetName(check, _l.Format("studio.videos.select", title));
        var meta = new TextBlock
        {
            // Wraps to a second line rather than cutting the category ("Islamic hist…").
            // A scheduled video shows when it publishes, as web's Scheduled list does
            Text = _l.JoinWrapped(_l.Views(v.Views),
                v.StudioStatus == StudioContentStatus.Scheduled && v.ScheduledFor is { } publishAt ? _l.Format("studio.videos.scheduledFor", _l.Date(publishAt)) : v.CreatedAt is { } at ? _l.Date(at) : null,
                v.Category is { } c ? _l["studio.category." + c] : null),
            Foreground = LanternGlass.Res("StudioMutedBrush"),
            FontSize = 12.5,
        };
        var metaRoom = InTwoLines(meta);
        metaRoom.Margin = new Thickness(28, 0, 0, 0);
        var body = new StackPanel { Spacing = 2, Padding = new Thickness(12, 10, 12, 0) };
        body.Children.Add(check);
        body.Children.Add(metaRoom);

        // Web's row: the recovery buttons, Edit, Delete and the "⋮" menu with the rest, as this video's status allows.
        // A failure's reason or a ready title suggestion is the details' line's tooltip and its name, so cards keep one height.
        var actions = _vm.ActionsFor(v);
        var notes = new List<string>();
        if (VideosViewModel.FailureKey(v) is { } failure && _l[failure] != failure) notes.Add(_l[failure]);
        if (v.CaptionTitleReady && actions.Contains(RowAction.Edit)) notes.Add(_l["studio.captionTitles.bulkReady"]);
        if (notes.Count > 0)
        {
            ToolTipService.SetToolTip(metaRoom, string.Join("\n", notes));
            AutomationProperties.SetHelpText(check, string.Join(" ", notes));
        }

        // Why it needs attention: one small chip per reason, most blocking first, each opening where it is fixed
        if (_attentionRoom) body.Children.Add(AttentionChips(v));

        var footer = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, HorizontalAlignment = HorizontalAlignment.Right, Padding = new Thickness(8, 4, 8, 8) };
        if (actions.Contains(RowAction.ProcessAgain))
        {
            var again = FooterButton(_l["studio.videos.reprocess.processAgain"], "StudioLinkBrush", () => Ui.Observe(_vm.ReprocessAsync(v.Id), "ReprocessAsync"));
            again.IsEnabled = !_vm.Reprocessing;
            footer.Children.Add(again);
        }

        if (actions.Contains(RowAction.RetryUpload)) footer.Children.Add(FooterButton(_l["studio.videos.actions.retryUpload"], "StudioLinkBrush", () => Ui.Observe(UploadAgainAsync(v), "UploadAgainAsync")));
        if (actions.Contains(RowAction.Edit) || actions.Count == 0)
        {
            var edit = FooterButton(_l["studio.videos.edit"], "StudioLinkBrush", () => Ui.Observe(EditAsync(v), "EditAsync"));
            AutomationProperties.SetName(edit, _l.Format("studio.videos.editOne", title));
            footer.Children.Add(edit);
        }

        if (actions.Contains(RowAction.Delete) || actions.Count == 0)
        {
            var delete = FooterButton(_l["studio.videos.delete"], "StudioDangerBrush", () => Ui.Observe(DeleteAsync(new[] { v.Id }), "DeleteAsync"));
            AutomationProperties.SetName(delete, _l.Format("studio.videos.deleteOne", title));
            footer.Children.Add(delete);
        }

        if (RowMenu(v, actions) is { } rowMenu) footer.Children.Add(rowMenu);

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.Children.Add(thumb);
        Grid.SetRow(body, 1);
        grid.Children.Add(body);
        Grid.SetRow(footer, 2);
        grid.Children.Add(footer);
        var card = new Border
        {
            Background = LanternGlass.Res("StudioCardBrush"),
            BorderBrush = _vm.IsSelected(v.Id) ? gold : LanternGlass.Res("StudioEdgeBrush"),
            BorderThickness = new Thickness(_vm.IsSelected(v.Id) ? 2 : 1),
            CornerRadius = new CornerRadius(14),
            Child = grid,
        };
        _cards.Add((card, footer));
        check.Click += (_, _) =>
        {
            _vm.SetSelected(v.Id, check.IsChecked == true);
            card.BorderBrush = check.IsChecked == true ? gold : LanternGlass.Res("StudioEdgeBrush");
            card.BorderThickness = new Thickness(check.IsChecked == true ? 2 : 1);
        };
        return LanternGlass.GlowingGlass(card, 14, 0.22f, 22f);
    }

    private static Button FooterButton(string text, string brush, Action click)
    {
        var b = new Button { Content = text, Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0), Foreground = LanternGlass.Res(brush) };
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>The row's "⋮" menu: every action but Edit, Delete and the recovery buttons, which the card shows itself.</summary>
    private Button? RowMenu(StudioVideo v, IReadOnlyList<RowAction> actions)
    {
        var shown = actions.Where(a => a is not (RowAction.Edit or RowAction.Delete or RowAction.ProcessAgain or RowAction.RetryUpload)).ToList();
        if (shown.Count == 0) return null;
        var menu = new MenuFlyout();
        foreach (var action in shown)
        {
            var item = new MenuFlyoutItem { Text = _l[RowActions.Key(action)] };
            item.Click += (_, _) => Ui.Observe(RowActionAsync(action, v), "RowActionAsync");
            menu.Items.Add(item);
        }

        var button = new Button
        {
            Content = new FontIcon { Glyph = "\uE712", FontSize = 14 },
            Flyout = menu,
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent),
            BorderThickness = new Thickness(0),
        };
        AutomationProperties.SetName(button, _l.Format("studio.videos.rowActions", v.TitleFor(_l.Language)));
        ToolTipService.SetToolTip(button, _l.Format("studio.videos.rowActions", VideoTitle.Short(v.TitleFor(_l.Language))));
        return button;
    }

    private static Border Chip(string text, global::Windows.UI.Color color, HorizontalAlignment h, VerticalAlignment v, double radius = 10) => new()
    {
        HorizontalAlignment = h,
        VerticalAlignment = v,
        Margin = new Thickness(8),
        // An edge in high contrast, where the tile under it may be the same color
        Padding = new Thickness(7, 1, 7, 1),
        BorderThickness = new Thickness(1),
        BorderBrush = LanternGlass.Brush(Microsoft.UI.Colors.Transparent, HighContrastRole.Text),
        BackgroundSizing = Microsoft.UI.Xaml.Controls.BackgroundSizing.OuterBorderEdge,
        CornerRadius = new CornerRadius(radius),
        Background = LanternGlass.Brush(global::Windows.UI.Color.FromArgb(0xC0, 0x09, 0x15, 0x1E), HighContrastRole.Window),
        Child = new TextBlock { Text = text, FontSize = 11.5, FontWeight = Microsoft.UI.Text.FontWeights.Bold, Foreground = LanternGlass.Brush(color, HighContrastRole.Text) },
    };

    private void RenderEmpty()
    {
        _empty.Visibility = _vm.ShowEmpty && !_vm.ShowingDeleted ? Visibility.Visible : Visibility.Collapsed;
        _empty.Text = _vm.OnlySearched ? _l.Format("studio.videos.noResults", _vm.Query) : _l[_vm.EmptyKey];
    }

    private string Meta(StudioVideo v)
    {
        var parts = new List<string> { _l["studio.upload.visibility." + (v.IsPublic ? "public" : "private")] };
        if (v.Status is StudioVideoStatus.Processing or StudioVideoStatus.Failed or StudioVideoStatus.Uploading) parts.Add(_l["studio.videos.status." + v.Status.ToString().ToLowerInvariant()]);
        parts.Add(_l.Views(v.Views));
        if (v.CreatedAt is { } at) parts.Add(_l.Date(at));
        if (v.Category is { } c) parts.Add(_l["studio.category." + c]);
        return _l.Join(parts);
    }

    private void RenderDeleted()
    {
        _deleted.Children.Clear();
        _deletedEmpty.Text = _l.Format("studio.videos.empty.deleted", VideosViewModel.RestoreDays);
        _deletedEmpty.Visibility = _vm.Deleted.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var d in _vm.Deleted)
        {
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var text = new StackPanel();
            text.Children.Add(Ui.Clamp(new TextBlock { Text = d.Title }));
            text.Children.Add(new TextBlock
            {
                Text = d.CanRestore
                    ? _l.Format("studio.videos.deletedOn", _l.Date(d.DeletedAt), _l.Date(d.PurgeAfter ?? d.DeletedAt.AddDays(VideosViewModel.RestoreDays)))
                    : _l["studio.videos.queuedForDeletion"],
                FontSize = 12,
            }.Dim(0.75));
            row.Children.Add(text);
            if (d.CanRestore)
            {
                var restore = new Button { Content = _l["studio.videos.restore"] };
                AutomationProperties.SetName(restore, _l.Format("studio.videos.restoreOne", d.Title));
                restore.Click += (_, _) => Ui.Observe(_vm.RestoreAsync(d.Id), "RestoreAsync");
                Grid.SetColumn(restore, 1);
                var now = new Button { Content = _l["studio.videos.deleteNow"] };
                now.Click += (_, _) => Ui.Observe(async () =>
                {
                    if (_root() is { } root && await Confirm.AskAsync(root, _direction, _l.Format("studio.videos.deleteNowTitle", Localizer.Isolate(VideoTitle.Short(d.Title))), _l["studio.videos.deleteNowBody"], _l["studio.videos.deleteNow"], _l["common.cancel"]))
                    {
                        await _vm.DeleteNowAsync(d.Id);
                    }
                }, "confirm permanent video deletion");
                Grid.SetColumn(now, 2);
                row.Children.Add(restore);
                row.Children.Add(now);
            }

            _deleted.Children.Add(row);
        }
    }

    private async Task DeleteAsync(IReadOnlyList<string> ids)
    {
        if (ids.Count == 0 || _root() is not { } root) return;
        var title = ids.Count == 1
            ? _l.Format("studio.videos.deleteTitleOne", Localizer.Isolate(VideoTitle.Short(_vm.Items.FirstOrDefault(v => v.Id == ids[0])?.Title ?? "")))
            : _l.Format("studio.videos.deleteTitle", ids.Count);
        if (await Confirm.AskAsync(root, _direction, title, _l.Format("studio.videos.deleteBody", VideosViewModel.RestoreDays), _l["studio.videos.delete"], _l["common.cancel"])) await _vm.DeleteAsync(ids);
    }

    private async Task<bool> FormAsync(string title, FrameworkElement form, string action, Action<ContentDialog>? ready = null)
    {
        if (_root() is not { } root) return false;
        var dialog = new ContentDialog
        {
            FlowDirection = _direction,
            Title = title,
            Content = ScrollRoom.Dialog(form),
            PrimaryButtonText = action,
            CloseButtonText = _l["common.cancel"],
            DefaultButton = ContentDialogButton.Close,
        };
        ready?.Invoke(dialog);
        // Edit and bulk edit: Apply/Save is the gold default.
        return await DialogAvailability.ShowAsync(LanternGlass.Dialog(dialog, destructive: false), root) == ContentDialogResult.Primary;
    }

    /// <summary>The full editor while it is open (web Studio's edit page), in place of the list.</summary>
    public VideoEditPage? Editor { get; private set; }

    /// <summary>Asks for one file with one of these extensions (the editor's thumbnail, caption and chapter files).</summary>
    public Func<IEnumerable<string>, Task<string?>>? PickFile { get; set; }

    private VideoEditViewModel? _editVm;
    private List<UIElement>? _listChildren;

    /// <summary>A video's editor from elsewhere (a premiere's "Open the video").</summary>
    public async Task EditAsync(StudioApiClient api, string channelId, string videoId)
    {
        try
        {
            await EditAsync(await api.GetVideoAsync(channelId, videoId));
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            AlUmmahNow.CoreBridge.Logging.Log.For("videos").Warn("video not opened", ex);
        }
    }

    /// <summary>Edit opens the full editor when its services are there, else the quick dialog.</summary>
    private async Task EditAsync(StudioVideo v)
    {
        if (PickFile != null && _vm.CreateEdit(v) is { } editVm)
        {
            OpenEditor(editVm, PickFile);
            return;
        }

        await QuickEditAsync(v);
    }

    private void OpenEditor(VideoEditViewModel editVm, Func<IEnumerable<string>, Task<string?>> pickFile)
    {
        CloseEditor();
        _editVm = editVm;
        var page = Editor = new VideoEditPage(_l, editVm, _root, pickFile) { OpenTimeline = OpenTimeline };
        editVm.Saved += (_, _) => Ui.Observe(_vm.EditSavedAsync(editVm.VideoId), "EditSavedAsync");
        editVm.UploadAgainRequested += (_, _) => Ui.Observe(UploadAgainAsync(editVm.Listed), "UploadAgainAsync");
        page.Closed += (_, _) => CloseEditor();
        _listChildren = _page.Children.ToList();
        _page.Children.Clear();
        _page.Children.Add(page.Root);
        ShowTab();
        _scroller?.ChangeView(null, 0, null, disableAnimation: true);
        Ui.Observe(editVm.LoadAsync(), "LoadAsync");
    }

    private void CloseEditor()
    {
        if (Editor == null) return;
        _editVm?.Dispose();
        _editVm = null;
        Editor = null;
        _page.Children.Clear();
        foreach (var child in _listChildren ?? new List<UIElement>()) _page.Children.Add(child);
        _listChildren = null;
        ShowTab();
    }

#if DEMO_HOOKS
    /// <summary>CI: what a scene of collaborations is of is on screen.</summary>
    public bool CollaborationSceneOk(string scene) => AlUmmahNow.Studio.Demo.CollaborationScenes.IsField(scene)
        ? Editor?.CollaboratorsShown == true
        : _collaborations?.SceneOk(scene) == true;
#endif

    /// <summary>CI: the quick edit dialog or the full editor says that a title is over the cap.</summary>
    public bool TitleProblemShown => _quickTitleProblem?.Visibility == Visibility.Visible || Editor?.TitleProblemShown == true;

    private TextBlock? _quickTitleProblem;

    /// <param name="typed">CI: a title typed into the open dialog.</param>
    private async Task QuickEditAsync(StudioVideo v, string? typed = null)
    {
        var edit = _vm.CreateQuickEdit(v);
        var form = new StackPanel { Spacing = 10, MinWidth = 440 };
        var title = new TextBox { Header = _l["studio.upload.titlePattern"], Text = edit.Title };
        var titleProblem = _quickTitleProblem = Ui.TitleProblem(_l, null);
        var description = new TextBox { Header = _l["studio.upload.description"], Text = edit.Description, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 90 };
        var categories = new[] { (string?)null }.Concat(StudioCatalog.Categories).ToList();
        var category = new ComboBox { Header = _l["studio.upload.category"], ItemsSource = categories.Select(c => c == null ? _l["studio.upload.none"] : _l["studio.category." + c]).ToList(), SelectedIndex = Math.Max(0, categories.IndexOf(edit.Category)) };
        var languages = new[] { (string?)null }.Concat(StudioCatalog.Languages).ToList();
        var language = new ComboBox { Header = _l["studio.upload.language"], ItemsSource = languages.Select(c => c == null ? _l["studio.upload.none"] : _l["studio.language." + c]).ToList(), SelectedIndex = Math.Max(0, languages.IndexOf(edit.Language)) };
        var visibility = new ComboBox { Header = _l["studio.upload.visibility"], ItemsSource = new[] { _l["studio.upload.visibility.private"], _l["studio.upload.visibility.public"] }, SelectedIndex = edit.IsPublic ? 1 : 0 };
        var tags = new StackPanel { Spacing = 6 };
        tags.Children.Add(new TextBlock { Text = _l["studio.tags.label"] });
        tags.Children.Add(new TagField(_l, edit.TagField));
        foreach (var c in new FrameworkElement[] { title, titleProblem, description, category, language, visibility, tags }) form.Children.Add(c);
        // Over the cap the dialog says so as it is typed, and can't be saved: nothing typed is lost
        if (!await FormAsync(_l["studio.videos.editTitle"], form, _l["studio.videos.save"], dialog =>
            {
                title.TextChanged += (_, _) =>
                {
                    edit.Title = title.Text;
                    Ui.Status(titleProblem, edit.TitleIsTooLong ? VideoTitleText.TooLong(_l) : null);
                    dialog.IsPrimaryButtonEnabled = edit.CanSave;
                };
                description.TextChanged += (_, _) => edit.Description = description.Text;
                edit.TagField.Edited += (_, _) => dialog.IsPrimaryButtonEnabled = edit.CanSave;
                // Typed once the field is on screen: text set before that never raises TextChanged
                if (typed != null) title.Loaded += (_, _) => title.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => title.Text = typed);
            })) return;
        edit.Title = title.Text;
        edit.Description = description.Text;
        edit.Category = categories[Math.Max(0, category.SelectedIndex)];
        edit.Language = languages[Math.Max(0, language.SelectedIndex)];
        edit.IsPublic = visibility.SelectedIndex == 1;
        if (edit.Problem is { } p)
        {
            Ui.Show(_error, VideoTitleText.Show(_l, p));
            return;
        }

        await _vm.SaveAsync(v.Id, edit.ChangesFrom());
    }

    /// <summary>"Edit selected": web Studio's bulk edit panel; the list re-reads when it closes.</summary>
    /// <param name="ready">CI: fills the form before it opens.</param>
    private async Task BulkEditAsync(Action<BulkEditViewModel>? ready = null)
    {
        if (_root() is not { } root || _vm.CreateBulkEdit(_l.Language) is not { } bulk) return;
        ready?.Invoke(bulk);
        var dialog = new BulkEditDialog(_l, bulk, _vm.Can("playlist.manage") ? _uploads.Playlists : Array.Empty<StudioPlaylist>(), _vm.CreatePlaylistAsync, root);
        if (await dialog.ShowAsync()) await _vm.LoadAsync();
    }

    /// <summary>"Replace titles with suggestions" for the selection.</summary>
    private async Task CaptionTitlesAsync()
    {
        if (_root() is not { } root || _vm.CreateCaptionTitles() is not { } titles) return;
        var labels = _vm.SelectedVideos.ToDictionary(v => v.Id, v => v.TitleFor(_l.Language));
        var dialog = new CaptionTitlesDialog(_l, titles, id => labels.TryGetValue(id, out var t) ? t : id, root);
        await dialog.ShowAsync();
    }

    /// <summary>Bulk Schedule: when the first selected video publishes, and the minutes between the rest.</summary>
    private async Task BulkScheduleAsync()
    {
        var zone = Formats.LocalTimeZone();
        var pick = new SchedulePick(_l, SchedulePick.TomorrowMorning(DateTimeOffset.Now), () => DateTimeOffset.Now);
        var picker = new SchedulePicker(_l, pick, () => { });
        var minutes = new NumberBox { Header = _l["studio.videos.bulkSchedule.interval"], Minimum = 0, Maximum = 10080, SmallChange = 5, Value = 0, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact };
        var form = new StackPanel { Spacing = 10, MinWidth = 400 };
        form.Children.Add(Ui.Text(_l["studio.videos.bulkSchedule.start"]));
        form.Children.Add(picker.Root);
        form.Children.Add(minutes);
        form.Children.Add(Ui.Text(_l.Format("studio.videos.bulkSchedule.timezone", zone), dim: true));
        if (!await FormAsync(_l["studio.videos.bulkSchedule.title"], form, _l["studio.videos.bulkSchedule.submit"])) return;
        await _vm.BulkScheduleAsync(pick.Value, double.IsNaN(minutes.Value) ? 0 : (int)Math.Round(minutes.Value), zone);
    }

    /// <summary>
    /// "Upload again" on one failed video: its file is found by name in the folder last searched (the video's original
    /// file name, else its title, to start), then uploaded into that same video (not a new one), with its details. The
    /// system's file picker stays one click away. Without a picker it opens the upload page.
    /// </summary>
    private async Task UploadAgainAsync(StudioVideo v)
    {
        if (PickFile == null || _root() is not { } root)
        {
            OpenUpload?.Invoke();
            return;
        }

        var search = _vm.FindFile(v);
        var view = new FindFileView(_l, search, PickFolder, _vm.RememberReuploadFolder);
        var dialog = new ContentDialog
        {
            FlowDirection = _direction,
            Title = _l["studio.videos.find.title"],
            Content = view.Root,
            PrimaryButtonText = _l["studio.videos.find.use"],
            SecondaryButtonText = _l["studio.videos.find.browse"],
            CloseButtonText = _l["common.cancel"],
            DefaultButton = ContentDialogButton.Primary,
        };
        void Enable() => dialog.IsPrimaryButtonEnabled = view.Selected != null;
        view.SelectionChanged += (_, _) => Enable();
        var activated = false;
        view.Activated += (_, _) =>
        {
            activated = true;
            dialog.Hide();
        };
        Enable();
        Func<FindFileView?> findView = () => view;
        dialog.Opened += (_, _) =>
        {
            _findView = findView;
            view.FocusSearch();
            Ui.Observe(view.StartAsync(_vm.FindFileFolder()), "StartAsync");
        };
        ContentDialogResult result;
        try
        {
            result = await DialogAvailability.ShowAsync(LanternGlass.Dialog(dialog, destructive: false, scrolls: true), root);
        }
        finally
        {
            if (ReferenceEquals(_findView, findView)) _findView = null;
        }
        string? path = null;
        if (result == ContentDialogResult.Primary || activated) path = view.Selected?.Path;
        else if (result == ContentDialogResult.Secondary)
        {
            path = await PickFile(UploadPlanner.VideoExtensions);
            if (path is { Length: > 0 } && Path.GetDirectoryName(path) is { Length: > 0 } dir) _vm.RememberReuploadFolder(dir);
        }

        if (path is not { Length: > 0 }) return;
        if (_uploads.QueueReupload(v, path)) _vm.Notify(new NoticePart("studio.videos.reupload.queued", 1));
        OpenUpload?.Invoke();
    }

    private async Task ReprocessAllAsync()
    {
        if (_root() is { } root && await Confirm.AskAsync(root, _direction, _l["studio.videos.reprocess.processAll"], _l["studio.videos.reprocess.confirmBody"], _l["studio.videos.reprocess.processAll"], _l["common.cancel"], destructive: false))
        {
            await _vm.ReprocessAsync();
        }
    }

    /// <summary>A row's action, as web Studio's row menu does it.</summary>
    private async Task RowActionAsync(RowAction action, StudioVideo v)
    {
        switch (action)
        {
            case RowAction.Edit: await EditAsync(v); break;
            case RowAction.View:
                if (_vm.WatchLink(v, _l.Language) is { } watch) await OpenAsync(watch);
                break;
            case RowAction.Analytics:
                if (_vm.AnalyticsLink(v, _l.Language) is { } analytics) await OpenAsync(analytics);
                break;
            case RowAction.CopyLink:
                if (_vm.WatchLink(v, _l.Language) is { } link)
                {
                    _vm.Notify(new NoticePart(Ui.Copy(link) ? "studio.videos.done.copied" : "studio.share.refused"));
                }

                break;
            case RowAction.PublishNow:
            case RowAction.RetryPublish:
                await _vm.PublishNowAsync(v.Id);
                break;
            case RowAction.CancelSchedule: await _vm.CancelScheduleAsync(v.Id); break;
            case RowAction.Schedule:
            case RowAction.Reschedule:
            {
                var zone = Formats.LocalTimeZone();
                var pick = new SchedulePick(_l, v.ScheduledFor ?? SchedulePick.TomorrowMorning(DateTimeOffset.Now), () => DateTimeOffset.Now);
                var picker = new SchedulePicker(_l, pick, () => { });
                var title = _l[action == RowAction.Schedule ? "studio.videos.schedule.title" : "studio.videos.reschedule.title"];
                picker.Root.MinWidth = 360;
                if (!await FormAsync(title, picker.Root, title)) return;
                if (action == RowAction.Schedule) await _vm.ScheduleAsync(v.Id, pick.Value, zone);
                else await _vm.RescheduleAsync(v.Id, pick.Value, zone);
                break;
            }

            case RowAction.ProcessAgain: await _vm.ReprocessAsync(v.Id); break;
            case RowAction.RetryUpload: await UploadAgainAsync(v); break;
            case RowAction.Resubmit: await _vm.ResubmitAsync(v.Id); break;
            case RowAction.Appeal:
            {
                var text = new TextBox { Header = _l["studio.videos.review.appeal.label"], AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 100 };
                var form = new StackPanel { Spacing = 10, MinWidth = 420 };
                form.Children.Add(Ui.Text(_l["studio.videos.review.appeal.body"], dim: true));
                form.Children.Add(text);
                if (!await FormAsync(_l["studio.videos.review.appeal.title"], form, _l["studio.videos.review.appeal.submit"])) return;
                await _vm.AppealAsync(v.Id, text.Text);
                break;
            }

            case RowAction.Delete: await DeleteAsync(new[] { v.Id }); break;
        }
    }

    private static async Task OpenAsync(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps) await global::Windows.System.Launcher.LaunchUriAsync(uri);
    }

    private void OnPlaylistJobChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => RenderPlaylistJob();

    /// <summary>An add the server queued (over 200 videos): its progress, and Retry when it failed.</summary>
    private void RenderPlaylistJob()
    {
        if (_vm.PlaylistJob is not { } job)
        {
            Ui.Show(_playlistJob, null);
            return;
        }
        _playlistJob.Severity = job.IsFailed ? InfoBarSeverity.Error : job.IsDone ? InfoBarSeverity.Success : InfoBarSeverity.Informational;
        var message = _l.Format(job.StateKey, job.StateArgs);
        if (job.IsRunning) message = _l.Join(message, _l.Format("studio.playlists.addProgress", job.ProgressArgs));
        if (job.IsFailed) message = _l.Join(message, _l.Format("studio.playlists.errorRef", job.Job.Id));
        _playlistJob.IsClosable = !job.IsRunning;
        if (job.IsFailed || job.ReadFailed)
        {
            var retry = Ui.Button(_l["studio.playlists.retry"], () => job.RetryAsync(), id: "VideosPlaylistJobRetry");
            retry.IsEnabled = !job.IsRetrying;
            _playlistJob.ActionButton = retry;
        }
        else
        {
            _playlistJob.ActionButton = null;
        }
        Ui.Show(_playlistJob, message);
    }
}
