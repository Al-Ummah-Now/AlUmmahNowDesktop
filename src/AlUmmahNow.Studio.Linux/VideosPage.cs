using AlUmmahNow.Updates.Views;
using System.Globalization;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Upload;
using AlUmmahNow.Studio.Videos;

namespace AlUmmahNow.Studio.Linux;

/// <summary>
/// Manage videos as in web Studio: a pill per status with its count (and Recently deleted), search, web's filters and
/// sort, every page as you scroll, edit one or many, delete to Recently deleted, restore.
/// </summary>
public sealed class VideosPage
{
    private readonly Gtk.Box _playlistJob = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
    private AlUmmahNow.Studio.Playlists.PlaylistJobTracker? _watchedJob;
    private readonly Localizer _l;
    private readonly VideosViewModel _vm;
    private readonly UploadsViewModel _uploads;
    private readonly Gtk.Window _window;
    private readonly Adw.ToastOverlay _toasts = Adw.ToastOverlay.New();
    private readonly Gtk.SearchEntry _search = Gtk.SearchEntry.New();
    private readonly Gtk.ListBox _suggestions = Gtk.ListBox.New();
    private readonly Gtk.Label _suggestionCount = Ui.Label("", dim: true);
    private readonly Gtk.FlowBox _selectionBar = Gtk.FlowBox.New();
    private readonly Gtk.Label _selectionLabel = Ui.Label("");
    // Lantern Glass: a grid of thumbnail cards (Edit and Delete in each card's footer).
    private const int Gap = 16, CardWidth = 280;

    /// <summary>
    /// The title's box in pixels, the same for one line or two and for either script: two Latin heading lines take 43 px
    /// and two Arabic ones 36, so a box of 40 grew for a wrapped English title and pushed that card's meta line down.
    /// 44 holds both, and the title never takes more than two lines.
    /// </summary>
    private const int TitleBox = 44;
    private readonly Gtk.FlowBox _list = Gtk.FlowBox.New();
    private readonly Dictionary<string, Gdk.Texture> _thumbs = new();
    private readonly List<Gtk.Widget> _thumbBoxes = new();
    private int _thumbHeight = 146;
    private readonly HashSet<string> _thumbsLoading = new();
    private readonly Gtk.Label _empty = Ui.Label("", dim: true);
    private readonly Gtk.Label _error = Ui.Label("");
    private readonly Gtk.Button _more;
    private readonly Gtk.Spinner _spinner = Gtk.Spinner.New();
    private readonly Gtk.ScrolledWindow _scroll;
    private readonly Gtk.Box _deleted = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
    private readonly Gtk.Label _deletedEmpty = Ui.Label("", dim: true);
    /// <summary>The one filter bar: Filter, the search, a chip per set filter with Clear all, and Sort at the end.</summary>
    private readonly Gtk.Box _bar = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
    /// <summary>The chips beside the search; the ones that do not fit beside a 96 px search go to <see cref="_chipsMore"/>.</summary>
    private readonly Gtk.Box _chips = Gtk.Box.New(Gtk.Orientation.Horizontal, ChipGap);
    private readonly Gtk.FlowBox _chipsMore = Gtk.FlowBox.New();
    private readonly List<Gtk.Widget> _chipItems = new();
    private const int ChipGap = 6;
    private readonly Gtk.MenuButton _filterButton = Gtk.MenuButton.New();
    private readonly Gtk.Popover _filterPopover = Gtk.Popover.New();
    private readonly Gtk.MenuButton _sortButton = Gtk.MenuButton.New();
    private readonly Gtk.Popover _sortPopover = Gtk.Popover.New();
    private readonly Gtk.Button _clearAll;
    private readonly Gtk.CheckButton _all;
    private readonly Gtk.Button _bulkEdit;
    private readonly Gtk.Button _captionTitles;
    private readonly Gtk.MenuButton _playlistButton;
    private readonly Gtk.Button _bulkSchedule;
    private readonly Gtk.Button _bulkDelete;
    private readonly Gtk.Button _selectMatching;
    private readonly Gtk.Label _limit = Ui.Label("", dim: true);
    private readonly Gtk.Button _selectSuggestions;
    private readonly Gtk.Button _reprocessAll;
    private readonly Gtk.Button _scanReupload;

    /// <summary>"Upload again": the window opens the Upload page.</summary>
    public Action? OpenUpload { get; set; }

    /// <summary>"Edit video timeline" from Video Edit: switches to Timeline and loads the video's server project.</summary>
    public Action<StudioVideo>? OpenTimeline { get; set; }
    private bool _syncingSearch;
    private Gtk.Box? _deletedCard;

    /// <summary>The header's search: show this text in the search field and search for it.</summary>
    public void SearchFor(string text)
    {
        _search.SetText(text);
        _vm.Search.Submit(text);
    }

    // Videos | Collaborations, over the page: only while the channel has collaborations
    private readonly Gtk.Box _root = Gtk.Box.New(Gtk.Orientation.Vertical, 0);
    private readonly Gtk.Box _tabs = Gtk.Box.New(Gtk.Orientation.Horizontal, 20);
    private readonly Gtk.ToggleButton _videosTab = Gtk.ToggleButton.New();
    private readonly Gtk.ToggleButton _collaborationsTab = Gtk.ToggleButton.New();
    private readonly Gtk.Label _waiting = CollaborationsView.Count();
    private readonly CollaborationsView? _collaborations;

    private void BuildTabs(CollaborationsView view)
    {
        _tabs.AddCssClass("page-tabs");
        _tabs.SetMarginStart(24);
        _tabs.SetMarginEnd(24);
        _tabs.SetMarginTop(10);
        var words = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        words.Append(Gtk.Label.New(_l["studio.collab.tab"]));
        words.Append(_waiting);
        _videosTab.SetLabel(_l["studio.tab.videos"]);
        _collaborationsTab.SetChild(words);
        _collaborationsTab.SetGroup(_videosTab);
        _videosTab.SetActive(true);
        foreach (var tab in new[] { _videosTab, _collaborationsTab })
        {
            tab.AddCssClass("flat");
            tab.AddCssClass("page-tab");
            tab.OnToggled += (_, _) =>
            {
                if (!tab.GetActive()) return;
                if (tab == _collaborationsTab) _ = view.Vm.LoadAsync();
                ShowTab();
            };
            _tabs.Append(tab);
        }

        view.Vm.PropertyChanged += (_, _) => ShowTab();
        _root.Append(_tabs);
        _root.Append(_toasts);
        _root.Append(view.Root);
        _toasts.SetVexpand(true);
        ShowTab();
    }

    /// <summary>The open tab; an open editor has the page for itself.</summary>
    private void ShowTab()
    {
        if (_collaborations is not { } view) return;
        var waiting = view.Vm.Waiting;
        if (!view.Vm.IsVisible && _collaborationsTab.GetActive()) _videosTab.SetActive(true);
        CollaborationsView.SetCount(_waiting, _l, waiting);
        Ui.Say(_collaborationsTab, waiting > 0 ? _l.Join(_l["studio.collab.tab"], _l.Number(waiting)) : _l["studio.collab.tab"]);
        _tabs.SetVisible(view.Vm.IsVisible && Editor == null);
        var collaborations = _collaborationsTab.GetActive() && Editor == null;
        view.Root.SetVisible(collaborations);
        _toasts.SetVisible(!collaborations);
    }

    /// <summary>A notice about one invitation or joined video: its tab, with it on top.</summary>
    public async Task OpenCollaborationAsync(Collaboration row)
    {
        if (_collaborations is not { } view) return;
        CloseEditor();
        _collaborationsTab.SetActive(true);
        await view.Vm.OpenAsync(row);
    }

    public VideosPage(Localizer l, VideosViewModel vm, UploadsViewModel uploads, Gtk.Window window, CollaborationsView? collaborations = null)
    {
        _collaborations = collaborations;
        _l = l;
        _vm = vm;
        _uploads = uploads;
        _window = window;
        var scroll = _scroll = Gtk.ScrolledWindow.New();
        var page = Ui.Page(14);
        page.SetMarginStart(24);
        page.SetMarginEnd(24);
        scroll.SetChild(page);
        _toasts.SetChild(scroll);
        if (collaborations != null) BuildTabs(collaborations);

        // One filter bar, as web Studio's (docs/studio/VIDEO-FILTERS.md): [Filter ▾] [Search] [chips ×…] [Clear all] … [Sort ▾].
        // No row of dropdowns or toggles: every filter, the status first, is in the Filter menu, and only what is set shows.
        _bar.AddCssClass("filter-bar");
        Ui.Named(_bar, l["studio.videos.filters.bar"]);
        _filterButton.SetChild(IconLabel("aun-view-list-symbolic", l["studio.videos.filters.add"]));
        Ui.Named(_filterButton, l["studio.videos.filters.addMore"]);
        Ui.Say(_filterButton, l["studio.videos.filters.addMore"]);
        _filterButton.SetName("Filter_add");
        _filterPopover.AddCssClass("filter-menu");
        _filterPopover.OnShow += (_, _) => ShowFilterMenu();
        _filterButton.SetPopover(_filterPopover);
        _filterButton.SetValign(Gtk.Align.Start);
        _bar.Append(_filterButton);

        // The search: named by the bar's label for screen readers, its placeholder says what it searches.
        _search.SetPlaceholderText(l["studio.videos.search"]);
        Ui.Say(_search, l["studio.videos.search"]);
        // As wide as the line leaves it, from 96 to 256 px (FitSearch), so up to three chips fit on the one line
        _search.SetSizeRequest(SearchMax, -1);
        // Its own natural width (about 210 px from the placeholder) would win the line's room over the chips: the size
        // request alone sets its width
        _search.SetWidthChars(1);
        _search.SetMaxWidthChars(1);
        _search.SetValign(Gtk.Align.Start);
        _search.SetSearchDelay(0);
        _bar.Append(_search);
        _search.OnSearchChanged += (_, _) =>
        {
            if (_syncingSearch) return;
            _ = _vm.Search.TypedAsync(_search.GetText());
            RenderSuggestions();
        };
        _search.OnActivate += (_, _) => _vm.Search.Submit(_search.GetText());
        _search.OnStopSearch += (_, _) => _suggestions.SetVisible(false);
        // Recent searches appear when the empty field gets focus.
        var focus = Gtk.EventControllerFocus.New();
        focus.OnEnter += (_, _) => RenderSuggestions();
        _search.AddController(focus);

        // Chips wrap in a narrow window; Clear all and "Select all with suggestions" follow the last chip
        _chips.SetHalign(Gtk.Align.Start);
        _chips.SetValign(Gtk.Align.Start);
        // Its least width is none: a narrower window is never held open by the chips (FitSearch moves them down)
        var line = Gtk.ScrolledWindow.New();
        line.SetPolicy(Gtk.PolicyType.External, Gtk.PolicyType.Never);
        line.SetPropagateNaturalWidth(true);
        line.SetPropagateNaturalHeight(true);
        line.SetHexpand(true);
        line.SetValign(Gtk.Align.Start);
        line.SetChild(_chips);
        _bar.Append(line);
        _chipsMore.SetSelectionMode(Gtk.SelectionMode.None);
        _chipsMore.SetColumnSpacing(ChipGap);
        _chipsMore.SetRowSpacing(ChipGap);
        _chipsMore.SetMaxChildrenPerLine(12);
        _chipsMore.SetHomogeneous(false);
        _chipsMore.SetVisible(false);
        _clearAll = Ui.Button(l["studio.videos.filters.clearAll"], () => _vm.ClearFilters(), "flat");
        _clearAll.SetName("Filter_clearAll");
        _selectSuggestions = Ui.Button(l["studio.captionTitles.select"], () => _ = _vm.SelectAllWithSuggestionsAsync(), "flat");
        _spinner.SetValign(Gtk.Align.Start);
        _bar.Append(_spinner);

        // Sort: a small control apart, at the end (it orders the list, it is not a filter)
        _sortButton.AddCssClass("flat");
        _sortButton.SetValign(Gtk.Align.Start);
        _sortButton.SetName("Filter_sort");
        _sortPopover.AddCssClass("filter-menu");
        _sortPopover.OnShow += (_, _) => ShowSortMenu();
        _sortButton.SetPopover(_sortPopover);
        _bar.Append(_sortButton);
        // The bar's width, to fit the search to it: a probe over the bar that takes no input and adds no size
        var barHost = Gtk.Overlay.New();
        barHost.SetChild(_bar);
        var probe = Gtk.DrawingArea.New();
        probe.SetCanTarget(false);
        probe.SetCanFocus(false);
        probe.OnResize += (_, a) =>
        {
            _barWidth = a.Width;
            FitSearch();
        };
        barHost.AddOverlay(probe);
        var barRows = Gtk.Box.New(Gtk.Orientation.Vertical, ChipGap);
        barRows.Append(barHost);
        barRows.Append(_chipsMore);
        page.Append(barRows);
        _reprocessAll = Ui.Button(l["studio.videos.reprocess.processAll"], () => _ = ReprocessAllAsync());
        _reprocessAll.SetHalign(Gtk.Align.Start);
        _reprocessAll.SetVisible(false);
        page.Append(_reprocessAll);
        _scanReupload = Ui.Button(l["studio.videos.reupload.scan"], () => _ = ScanForReuploadAsync());
        _scanReupload.SetHalign(Gtk.Align.Start);
        _scanReupload.SetVisible(false);
        page.Append(_scanReupload);

        _suggestions.AddCssClass("boxed-list");
        _suggestions.SetVisible(false);
        _suggestions.OnRowActivated += (_, a) =>
        {
            if (a.Row.GetName() is { Length: > 0 } text) _vm.Search.Submit(text);
        };
        // Empty status lines are hidden, not blank: a blank label still takes a line and the page spacing.
        _suggestionCount.SetVisible(false);
        page.Append(_suggestionCount);
        page.Append(_suggestions);
        _error.AddCssClass("error");
        _error.SetVisible(false);
        page.Append(_error);
        _playlistJob.AddCssClass("card");
        _playlistJob.AddCssClass("aun-pad");
        _playlistJob.SetVisible(false);
        page.Append(_playlistJob);

        // Selection actions: a gold bar while videos are selected, wrapping in a narrow window (web's bulk bar).
        _selectionBar.AddCssClass("selection-bar");
        _selectionBar.SetSelectionMode(Gtk.SelectionMode.None);
        _selectionBar.SetColumnSpacing(8);
        _selectionBar.SetRowSpacing(8);
        _selectionBar.SetMaxChildrenPerLine(12);
        _selectionLabel.AddCssClass("heading");
        // One line ("8 selected" / «٨ محدد»): a wrapping label broke the count onto its own line.
        _selectionLabel.SetWrap(false);
        _selectionBar.Append(_selectionLabel);
        _bulkEdit = Ui.Button(l["studio.videos.bulk.edit"], () => BulkEdit());
        _selectionBar.Append(_bulkEdit);
        _captionTitles = Ui.Button(l["studio.captionTitles.action"], () => CaptionTitles());
        _selectionBar.Append(_captionTitles);
        var playlistButton = _playlistButton = Gtk.MenuButton.New();
        playlistButton.SetLabel(l["studio.videos.addToPlaylist"]);
        var playlistMenu = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
        var playlistPopover = Gtk.Popover.New();
        playlistPopover.SetChild(playlistMenu);
        playlistButton.SetPopover(playlistPopover);
        playlistPopover.OnShow += (_, _) =>
        {
            Ui.Clear(playlistMenu);
            foreach (var p in _uploads.Playlists)
            {
                var b = Gtk.Button.NewWithLabel(p.TitleFor(_l.Language));
                b.AddCssClass("flat");
                b.OnClicked += (_, _) =>
                {
                    playlistPopover.Popdown();
                    _ = _vm.AddSelectedToPlaylistAsync(p.Id, p.TitleFor(_l.Language));
                };
                playlistMenu.Append(b);
            }
        };
        _selectionBar.Append(playlistButton);
        _bulkSchedule = Ui.Button(l["studio.videos.bulk.schedule"], () => _ = BulkScheduleAsync());
        _selectionBar.Append(_bulkSchedule);
        _bulkDelete = Ui.Button(l["studio.videos.delete"], () => _ = DeleteAsync(_vm.Selected.ToList()), "destructive-action");
        _selectionBar.Append(_bulkDelete);
        _selectMatching = Ui.Button("", () => _ = _vm.SelectAllMatchingAsync(), "flat");
        _selectionBar.Append(_selectMatching);
        _selectionBar.Append(Ui.Button(l["studio.videos.bulk.clear"], () =>
        {
            _vm.SelectAll(false);
            RenderList();
        }, "flat"));
        _selectionBar.Append(_limit);
        var all = _all = Gtk.CheckButton.NewWithLabel(l["studio.videos.selectAll"]);
        all.OnToggled += (_, _) =>
        {
            _vm.SelectAll(all.GetActive());
            RenderList();
        };
        page.Append(all);
        page.Append(_selectionBar);

        _list.SetSelectionMode(Gtk.SelectionMode.None);
        _list.SetHomogeneous(true);
        _list.SetColumnSpacing(Gap);
        _list.SetRowSpacing(Gap);
        _list.SetMinChildrenPerLine(2);
        _list.SetMaxChildrenPerLine(6);
        _list.SetValign(Gtk.Align.Start);
        // FlowBox picks its columns from the cards' natural width, which follows the text, so English and Arabic got a
        // different count at the same window width. The count comes from the grid's own width instead.
        var columns = 0;
        _list.AddTickCallback((_, _) =>
        {
            var width = _list.GetWidth();
            var fit = Math.Clamp((width + Gap) / (CardWidth + Gap), 2, 6);
            if (fit != columns)
            {
                columns = fit;
                _list.SetMinChildrenPerLine((uint)fit);
                _list.SetMaxChildrenPerLine((uint)fit);
            }

            // Thumbnails are 16:9 of the narrowest card's width, one height for every card: the grid hands its spare
            // pixels to some columns, so measuring each card made one column's thumbnails a pixel taller than the rest.
            var narrowest = _thumbBoxes.Select(t => t.GetWidth()).Where(w => w > 0).DefaultIfEmpty(0).Min();
            var height = narrowest * 9 / 16;
            if (height > 0 && height != _thumbHeight)
            {
                _thumbHeight = height;
                foreach (var t in _thumbBoxes) t.SetSizeRequest(-1, height);
            }

            return true;
        });
        page.Append(_list);
        page.Append(_empty);
        _more = Ui.Button(l["studio.videos.loadMore"], () => _ = _vm.LoadMoreAsync());
        _more.SetHalign(Gtk.Align.Center);
        page.Append(_more);

        // Recently deleted, in place of the list while its pill is chosen (web's "trash" tab)
        var deletedBody = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
        var deletedTitle = Ui.Label(l["studio.videos.statuses.deleted"]);
        deletedTitle.AddCssClass("heading");
        deletedBody.Append(deletedTitle);
        deletedBody.Append(Ui.Label(l.Format("studio.videos.deletedIntro", VideosViewModel.RestoreDays), dim: true));
        deletedBody.Append(_deletedEmpty);
        deletedBody.Append(_deleted);
        _deletedCard = Ui.Card(deletedBody);
        page.Append(_deletedCard);

        // The next page as you near the end, as web Studio's list (Load more stays for keyboards and errors)
        if (_scroll.GetVadjustment() is { } adjustment)
        {
            adjustment.OnValueChanged += (_, _) => LoadMoreIfNear();
            adjustment.OnChanged += (_, _) => LoadMoreIfNear();
        }

        _vm.PropertyChanged += (_, e) =>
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
                    RenderLoading();
                    // A short list (or a tall window) leaves nothing to scroll: fill the window
                    if (!_vm.IsLoading) GLib.Functions.IdleAdd(GLib.Constants.PRIORITY_LOW, () =>
                    {
                        LoadMoreIfNear();
                        return false;
                    });
                    break;
                case nameof(VideosViewModel.HasMore): _more.SetVisible(_vm.HasMore && !_vm.ShowingDeleted); break;
                case nameof(VideosViewModel.ShowEmpty): RenderEmpty(); break;
                case nameof(VideosViewModel.Deleted): RenderDeleted(); break;
                case nameof(VideosViewModel.Counts):
                case nameof(VideosViewModel.Status):
                case nameof(VideosViewModel.CanSeeDeleted):
                case nameof(VideosViewModel.DuplicatesCount):
                case nameof(VideosViewModel.ActiveFilters):
                case nameof(VideosViewModel.CanClearAll):
                case nameof(VideosViewModel.Sort):
                    RenderBar();
                    break;
                case nameof(VideosViewModel.ShowingDeleted):
                    RenderBar();
                    RenderMode();
                    break;
                case nameof(VideosViewModel.ErrorKey):
                    _error.SetText(_vm.ErrorKey is { } k ? VideoTitleText.Show(_l, k) : "");
                    _error.SetVisible(_vm.ErrorKey != null);
                    break;
                case nameof(VideosViewModel.NoticeKey):
                    if (_vm.NoticeKey != null) _toasts.AddToast(Adw.Toast.New(_vm.NoticeText(_l.Format)));
                    break;
                case nameof(VideosViewModel.PlaylistJob):
                    if (_watchedJob != null) _watchedJob.PropertyChanged -= OnPlaylistJobChanged;
                    _watchedJob = _vm.PlaylistJob;
                    if (_watchedJob != null) _watchedJob.PropertyChanged += OnPlaylistJobChanged;
                    RenderPlaylistJob();
                    break;
            }
        };
        _vm.Search.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(_vm.Search.Suggestions)) RenderSuggestions();
            if (e.PropertyName == nameof(_vm.Search.Text) && _search.GetText() != _vm.Search.Text)
            {
                _syncingSearch = true;
                _search.SetText(_vm.Search.Text);
                _syncingSearch = false;
            }
        };
        _vm.Search.Submitted += (_, _) => _suggestions.SetVisible(false);
        RenderList();
        RenderSelection();
        RenderDeleted();
        RenderBar();
        RenderMode();
    }

    public Gtk.Widget Root => _collaborations == null ? _toasts : _root;

    private static Gtk.Box IconLabel(string icon, string text)
    {
        var box = Gtk.Box.New(Gtk.Orientation.Horizontal, 6);
        box.Append(Gtk.Image.NewFromIconName(icon));
        box.Append(Gtk.Label.New(text));
        return box;
    }

    /// <summary>The chips (the status when set, then each set filter), Clear all while anything is set, and the sort.</summary>
    private void RenderBar()
    {
        foreach (var w in _chipItems) Detach(w);
        while (_chipsMore.GetChildAtIndex(0) is { } c) _chipsMore.Remove(c);
        _chipItems.Clear();
        if (_vm.StatusIsSet)
        {
            _chipItems.Add(Chip("status", _vm.StatusChipText.In(_l), popover => StatusChoices(popover), _vm.ClearStatus));
        }

        foreach (var key in _vm.ActiveFilters)
        {
            var text = _vm.ChipText(key).In(_l);
            _chipItems.Add(VideosViewModel.IsToggle(key)
                ? Chip(key.ToString(), text, null, () => _vm.ClearFilter(key))
                : Chip(key.ToString(), text, popover => FilterChoices(popover, key), () => _vm.ClearFilter(key)));
        }

        if (_vm.CanClearAll) _chipItems.Add(_clearAll);
        if (_vm.TitleSuggestionFilter && _vm.Can("video.edit")) _chipItems.Add(_selectSuggestions);
        // In the row below first (it wraps, so it never widens the window); FitSearch moves up what fits on the line
        foreach (var w in _chipItems) _chipsMore.Append(w);
        _chipsMore.SetVisible(_chipItems.Count > 0);
        // Sort: its icon and the order only, named in full ("Sort by: Newest")
        var sort = _vm.SortText.In(_l);
        _sortButton.SetChild(IconLabel("aun-view-sort-descending-symbolic", _l[VideosViewModel.SortKey(_vm.Sort)]));
        _sortButton.SetAlwaysShowArrow(false);
        Ui.Named(_sortButton, sort);
        Ui.Say(_sortButton, sort);
        _sortButton.SetTooltipText(sort);
        FitSearch();
    }

    private const int SearchMin = 96;
    private const int SearchMax = 256;
    private int _barWidth;
    private bool _fitQueued;

    /// <summary>
    /// The line (VIDEO-FILTERS.md §1): Filter, the search, as many chips (and Clear all) as fit beside a 96 px search, and
    /// Sort at the end; the search then takes what is left, up to 256 px. Chips that do not fit go to the row below. Run
    /// once the size settles, not mid-allocation.
    /// </summary>
    private void FitSearch()
    {
        if (_fitQueued) return;
        _fitQueued = true;
        GLib.Functions.IdleAdd(0, () =>
        {
            _fitQueued = false;
            if (_barWidth <= 0) return false;
            var fixedWidth = 0;
            var shown = 0;
            foreach (var c in new Gtk.Widget[] { _filterButton, _spinner, _sortButton })
            {
                if (!c.GetVisible()) continue;
                shown++;
                fixedWidth += Natural(c);
            }

            // Gaps: between the fixed controls, the search and the chips' box
            var room = _barWidth - fixedWidth - (shown + 1) * 8 - SearchMin;
            var used = 0;
            var fit = 0;
            foreach (var w in _chipItems)
            {
                var next = used + (fit > 0 ? ChipGap : 0) + Natural(w);
                if (next > room) break;
                used = next;
                fit++;
            }

            for (var i = 0; i < _chipItems.Count; i++)
            {
                var w = _chipItems[i];
                var onLine = i < fit;
                if (onLine == (w.GetParent() == _chips)) continue;
                Detach(w);
                if (onLine) _chips.Append(w);
                else _chipsMore.Append(w);
            }

            while (_chipsMore.GetChildAtIndex(0) is { } empty && empty.GetChild() == null) _chipsMore.Remove(empty);
            _chipsMore.SetVisible(fit < _chipItems.Count);
            var width = Math.Clamp(SearchMin + room - used, SearchMin, SearchMax);
            _search.GetSizeRequest(out var current, out _);
            if (current != width) _search.SetSizeRequest(width, -1);
            return false;
        });
    }

    private static int Natural(Gtk.Widget w)
    {
        w.Measure(Gtk.Orientation.Horizontal, -1, out _, out var natural, out _, out _);
        return natural;
    }

    /// <summary>Out of the line or the row below (and its FlowBoxChild), so it can be placed again.</summary>
    private void Detach(Gtk.Widget w)
    {
        // A FlowBoxChild lets go of its child itself: unparenting it behind its back left the child's pointer in it, and
        // removing that FlowBoxChild later unparented the (persistent) Clear all from the line it had moved to
        if (w.GetParent() is Gtk.FlowBoxChild holder) holder.SetChild(null);
        else if (w.GetParent() == _chips) _chips.Remove(w);
        else if (w.GetParent() != null) w.Unparent();
    }

    /// <summary>CI: the bar is one line (every chip beside the search, none in the row below).</summary>
    public bool BarIsOneLine => !_chipsMore.GetVisible() && _chipItems.All(w => w.GetParent() == _chips && WhollyOnLine(w));

    /// <summary>Inside the bar, clear of the search and of Sort (not cut by the line's edge).</summary>
    private bool WhollyOnLine(Gtk.Widget w)
    {
        if (!w.TranslateCoordinates(_bar, 0, 0, out var x, out _)) return false;
        double start = x, end = x + w.GetWidth();
        if (start < 0 || end > _bar.GetWidth() + 0.5) return false;
        foreach (var other in new Gtk.Widget[] { _search, _sortButton })
        {
            if (!other.TranslateCoordinates(_bar, 0, 0, out var ox, out _)) return false;
            if (start < ox + other.GetWidth() - 0.5 && ox < end - 0.5) return false;
        }

        // The line's viewport shows it whole
        return _chips.GetParent() is not { } view || (w.TranslateCoordinates(view, 0, 0, out var vx, out _) && vx >= -0.5 && vx + w.GetWidth() <= view.GetWidth() + 0.5);
    }

    /// <summary>
    /// A set filter: its text opens its choices (none for a yes/no filter), × removes only it. The chip has the set look
    /// (a 2 px primary edge, a tint, semibold).
    /// </summary>
    private Gtk.Widget Chip(string name, string text, Action<Gtk.Box>? choices, Action remove)
    {
        var chip = Gtk.Box.New(Gtk.Orientation.Horizontal, 0);
        chip.AddCssClass("filter-chip");
        chip.SetName("Chip_" + name);
        if (choices != null)
        {
            // The label reopens that filter's choices; a label child (not SetLabel) has no arrow: the chip is its label and ×
            var open = Gtk.MenuButton.New();
            open.AddCssClass("chip-open");
            open.SetChild(Gtk.Label.New(text));
            open.SetAlwaysShowArrow(false);
            Ui.Named(open, _l.Format("studio.videos.filters.change", text));
            Ui.Say(open, _l.Format("studio.videos.filters.change", text));
            var popover = Gtk.Popover.New();
            popover.AddCssClass("filter-menu");
            var items = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
            popover.SetChild(items);
            popover.OnShow += (_, _) =>
            {
                Ui.Clear(items);
                choices(items);
            };
            open.SetPopover(popover);
            chip.Append(open);
        }
        else
        {
            chip.Append(Gtk.Label.New(text));
        }

        var x = Gtk.Button.NewFromIconName("aun-window-close-symbolic");
        x.AddCssClass("chip-remove");
        Ui.Named(x, _l.Format("studio.videos.filters.remove", text));
        Ui.Say(x, _l.Format("studio.videos.filters.remove", text));
        x.OnClicked += (_, _) => remove();
        chip.Append(x);
        return chip;
    }

    /// <summary>A menu row: a leading check on the chosen value, so the choice reads before the label (and mirrors in Arabic).</summary>
    private Gtk.Button Row(string text, bool chosen, Action pick, Gtk.Popover? close)
    {
        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        var check = Gtk.Image.NewFromIconName("aun-object-select-symbolic");
        check.SetOpacity(chosen ? 1 : 0);
        row.Append(check);
        var label = Gtk.Label.New(text);
        label.SetXalign(0);
        label.SetHexpand(true);
        row.Append(label);
        var b = Gtk.Button.New();
        b.SetChild(row);
        b.AddCssClass("flat");
        // A screen reader hears the chosen one as chosen
        Ui.Say(b, chosen ? _l.Format("studio.videos.filters.chip", text, "✓") : text);
        b.OnClicked += (_, _) =>
        {
            close?.Popdown();
            pick();
        };
        return b;
    }

    private void StatusChoices(Gtk.Box items, Gtk.Popover? popover = null)
    {
        popover ??= items.GetAncestor(Gtk.Popover.GetGType()) as Gtk.Popover;
        foreach (var choice in _vm.ListChoices)
        {
            if (choice.SeparatorBefore) items.Append(Gtk.Separator.New(Gtk.Orientation.Horizontal));
            var name = _l[choice.LabelKey];
            var text = choice.Count is { } n ? _l.Format("studio.videos.statusCount", name, n) : name;
            items.Append(Row(text, choice.Selected, () => _vm.ChooseList(choice), popover));
        }
    }

    private void FilterChoices(Gtk.Box items, VideoFilterKey key, Gtk.Popover? popover = null)
    {
        popover ??= items.GetAncestor(Gtk.Popover.GetGType()) as Gtk.Popover;
        var choices = _vm.Choices(key);
        for (var i = 0; i < choices.Count; i++)
        {
            var index = i;
            items.Append(Row(choices[i].Text.In(_l), choices[i].Selected, () => _vm.Choose(key, index), popover));
        }
    }

    /// <summary>
    /// The Filter menu: every category (Status first, each with its value when set), then the yes/no filters. A category's
    /// choices open beside the menu (the end side; the start side in Arabic), never over it. Choosing applies at once.
    /// </summary>
    private void ShowFilterMenu()
    {
        var items = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
        items.SetSizeRequest(240, -1);
        _statusCategory = Category("status", _l["studio.videos.filters.status"], _vm.StatusIsSet ? _l[VideosViewModel.ListLabelKey(_vm.ShowingDeleted ? null : _vm.Status)] : null,
            (box, popover) => StatusChoices(box, popover));
        items.Append(_statusCategory);
        var offered = _vm.OfferedFilters;
        foreach (var k in offered.Where(k => !VideosViewModel.IsToggle(k)))
        {
            var value = _vm.IsSet(k) ? _vm.Choices(k).First(c => c.Selected).Text.In(_l) : null;
            items.Append(Category(k.ToString().ToLowerInvariant(), _l[VideosViewModel.NameKey(k)], value, (box, popover) => FilterChoices(box, k, popover)));
        }

        var toggles = offered.Where(VideosViewModel.IsToggle).ToList();
        if (toggles.Count > 0) items.Append(Gtk.Separator.New(Gtk.Orientation.Horizontal));
        foreach (var k in toggles) items.Append(Row(_vm.MenuText(k).In(_l), _vm.IsSet(k), () => _vm.Choose(k, 0), _filterPopover));
        _filterPopover.SetChild(items);
    }

    private Gtk.MenuButton? _statusCategory;

    /// <summary>A category of the Filter menu: its name, its value while set, and an arrow; its choices open beside the menu.</summary>
    private Gtk.MenuButton Category(string id, string name, string? value, Action<Gtk.Box, Gtk.Popover> choices)
    {
        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        var label = Gtk.Label.New(name);
        label.SetXalign(0);
        label.SetHexpand(true);
        row.Append(label);
        if (value != null)
        {
            var v = Ui.Label(value, dim: true);
            v.SetWrap(false);
            row.Append(v);
        }

        // GTK turns this arrow itself in a right-to-left page
        row.Append(Gtk.Image.NewFromIconName("aun-go-next-symbolic"));
        var b = Gtk.MenuButton.New();
        b.SetChild(row);
        b.SetHasFrame(false);
        b.SetAlwaysShowArrow(false);
        b.SetName("Filter_" + id);
        b.SetDirection(_l.IsRtl ? Gtk.ArrowType.Left : Gtk.ArrowType.Right);
        Ui.Named(b, value == null ? name : _l.Format("studio.videos.filters.chip", name, value));
        Ui.Say(b, value == null ? name : _l.Format("studio.videos.filters.chip", name, value));
        var sub = Gtk.Popover.New();
        sub.AddCssClass("filter-menu");
        sub.SetHasArrow(false);
        var box = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
        box.SetSizeRequest(200, -1);
        sub.SetChild(box);
        sub.OnShow += (_, _) =>
        {
            Ui.Clear(box);
            choices(box, _filterPopover);
        };
        b.SetPopover(sub);
        return b;
    }

    private void ShowSortMenu()
    {
        var items = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
        foreach (var sort in VideosViewModel.Sorts)
        {
            items.Append(Row(_l[VideosViewModel.SortKey(sort)], sort == _vm.Sort, () => _vm.ChooseSort(sort), _sortPopover));
        }

        _sortPopover.SetChild(items);
    }

    /// <summary>The list and its filters, or Recently deleted.</summary>
    private void RenderMode()
    {
        var list = !_vm.ShowingDeleted;
        _all.SetVisible(list);
        _list.SetVisible(list && _vm.Items.Count > 0);
        _deletedCard?.SetVisible(_vm.ShowingDeleted);
        _more.SetVisible(list && _vm.HasMore);
        RenderEmpty();
        RenderSelection();
    }

    private void LoadMoreIfNear()
    {
        if (!_vm.HasMore || _vm.IsLoading || _vm.ShowingDeleted || _vm.ErrorKey != null || _scroll.GetVadjustment() is not { } v) return;
        if (v.GetUpper() - (v.GetValue() + v.GetPageSize()) <= Math.Max(600, v.GetPageSize())) _ = _vm.LoadMoreAsync();
    }

    /// <summary>CI: every video of the chosen status is in the list (all pages loaded) and as many as its pill counts.</summary>
    public bool ListIsWhole => !_vm.HasMore && !_vm.IsLoading && _vm.CountOf(_vm.Status) is { } n && _vm.Items.Count == n;

    private void RenderSuggestions()
    {
        while (_suggestions.GetRowAtIndex(0) is { } row) _suggestions.Remove(row);
        var empty = _search.GetText().Trim().Length == 0;
        var items = empty ? _vm.Search.Recents.Select(r => new Suggestion(r, SuggestionKind.Query, null, null)).ToList() : _vm.Search.Suggestions.ToList();
        foreach (var s in items)
        {
            var row = Gtk.ListBoxRow.New();
            row.SetName(s.Text);
            var box = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
            box.SetMarginStart(8);
            box.SetMarginEnd(8);
            box.SetMarginTop(4);
            box.SetMarginBottom(4);
            box.Append(Gtk.Image.NewFromIconName(s.Kind == SuggestionKind.Query ? "aun-document-open-recent-symbolic" : "aun-video-x-generic-symbolic"));
            var label = Ui.Label(s.Text);
            label.SetHexpand(true);
            box.Append(label);
            if (empty)
            {
                var remove = Gtk.Button.NewWithLabel(_l["studio.upload.remove"]);
                remove.AddCssClass("secondary");
                Ui.Named(remove, _l["studio.upload.remove"] + ": " + s.Text);
                remove.OnClicked += (_, _) =>
                {
                    _vm.Search.RemoveRecent(s.Text);
                    RenderSuggestions();
                };
                box.Append(remove);
            }

            row.SetChild(box);
            _suggestions.Append(row);
        }

        if (empty && items.Count > 0)
        {
            var clearRow = Gtk.ListBoxRow.New();
            clearRow.SetActivatable(false);
            clearRow.SetChild(Ui.Button(_l["studio.videos.clearRecent"], async () =>
            {
                if (await Confirm.AskAsync(_window, _l["studio.videos.clearRecentTitle"], _l["studio.videos.clearRecentBody"], _l["studio.videos.clearRecent"], _l["common.cancel"]))
                {
                    _vm.Search.ClearRecents();
                    RenderSuggestions();
                }
            }, "flat"));
            _suggestions.Append(clearRow);
        }

        _suggestions.SetVisible(items.Count > 0);
        _suggestionCount.SetText(!empty && items.Count > 0 ? _l.Plural("studio.videos.suggestions", items.Count) : "");
        _suggestionCount.SetVisible(!empty && items.Count > 0);
    }

    private void RenderLoading()
    {
        if (_vm.IsLoading) _spinner.Start();
        else _spinner.Stop();
        _spinner.SetVisible(_vm.IsLoading);
        FitSearch();
    }

    /// <summary>CI screenshots: "search", "edit", "selected", "bulk", "delete", "deleted" (the closed row) or "deleted-open".</summary>
    public void RunScene(string scene)
    {
        switch (scene)
        {
            case "search":
            {
                // A query that visibly narrows the list (the Seerah video only), in the page's language.
                // (Published: the Seerah video is still processing, on the Processing pill.)
                var q = _l.Language == "ar" ? "حديث" : "Hadith";
                _search.SetText(q);
                _vm.Search.Submit(q);
                break;
            }
            case "subtitle-upload" when _vm.Items.Count > 0:
            case "subtitle-tracks" when _vm.Items.Count > 0:
            case "edit" when _vm.Items.Count > 0:
                _ = EditAsync(_vm.Items[0]);
                // The full editor: a changed field, then Back asks before the change is lost.
                Editor?.RunEditScene(scene);
                break;
#if DEMO_HOOKS
            case AlUmmahNow.Studio.Demo.TitleScenes.Edit when _vm.Items.Count > 0:
                _ = QuickEditAsync(AlUmmahNow.Studio.Demo.TitleScenes.Video(_vm.Items, _l.Language));
                break;
            case AlUmmahNow.Studio.Demo.TitleScenes.EditOver when _vm.Items.Count > 0:
                _ = QuickEditAsync(AlUmmahNow.Studio.Demo.TitleScenes.Video(_vm.Items, _l.Language), AlUmmahNow.Studio.Demo.TitleScenes.Over(_l.Language));
                break;
            case AlUmmahNow.Studio.Demo.TitleScenes.EditorOver when _vm.Items.Count > 0:
                _ = EditAsync(AlUmmahNow.Studio.Demo.TitleScenes.Video(_vm.Items, _l.Language));
                Editor?.RunEditScene(scene);
                break;
            case AlUmmahNow.Studio.Demo.TagScenes.Editor when _vm.Items.Count > 0:
            case AlUmmahNow.Studio.Demo.TagScenes.TooLong when _vm.Items.Count > 0:
            case AlUmmahNow.Studio.Demo.TagScenes.Typing when _vm.Items.Count > 0:
                _ = EditAsync(AlUmmahNow.Studio.Demo.TagScenes.Video(_vm.Items, _l.Language));
                Editor?.RunTagScene(scene);
                break;
            case AlUmmahNow.Studio.Demo.TagScenes.Edit when _vm.Items.Count > 0:
                _ = QuickEditAsync(AlUmmahNow.Studio.Demo.TagScenes.Video(_vm.Items, _l.Language));
                break;
            case AlUmmahNow.Studio.Demo.TagScenes.Bulk:
                _vm.SelectAll(true);
                RenderList();
                BulkEdit(AlUmmahNow.Studio.Demo.TagScenes.Fill);
                break;
#endif
#if DEMO_HOOKS
            case var s when AlUmmahNow.Studio.Demo.CollaborationScenes.IsField(s) && _vm.Items.FirstOrDefault(v => v.Id == AlUmmahNow.Studio.Demo.CollaborationScenes.VideoId) is { } named:
                _ = EditAsync(named);
                Editor?.RunCollaboratorsScene(scene);
                break;
            case var s when AlUmmahNow.Studio.Demo.CollaborationScenes.IsTab(s):
                _collaborationsTab.SetActive(true);
                _ = _collaborations?.RunSceneAsync(scene);
                break;
#endif
            case "selected":
                _vm.SelectAll(true);
                RenderList();
                break;
            case "bulk":
                _vm.SelectAll(true);
                RenderList();
                BulkEdit();
                break;
            case "delete":
                _vm.SelectAll(true);
                RenderList();
                _ = DeleteAsync(_vm.Selected.ToList());
                break;
            case "deleted":
            case "deleted-open":
                _vm.ShowDeleted();
                break;
            case "reupload-find":
            case "reupload-review":
            case "reupload-review-find":
                _ = RunReuploadSceneAsync(scene);
                break;
            // The filter bar (owner review): three filters set; the Filter menu and its Status page; Needs attention
            // with its reason chips; Has duplicates.
            case "filters-three":
                FiltersThree();
                break;
            case "filters-menu":
                GLib.Functions.TimeoutAdd(0, 1500, () =>
                {
                    _filterButton.Popup();
                    return false;
                });
                break;
            case "filters-status":
                GLib.Functions.TimeoutAdd(0, 1500, () =>
                {
                    _filterButton.Popup();
                    GLib.Functions.TimeoutAdd(0, 300, () =>
                    {
                        _statusCategory?.Popup();
                        return false;
                    });
                    return false;
                });
                break;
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
                GLib.Functions.TimeoutAdd(0, 200, () =>
                {
                    if (_scroll.GetVadjustment() is { } v) v.SetValue(v.GetUpper());
                    return !ListIsWhole && ++tries < 100;
                });
                break;
            }
        }
    }

#if DEMO_HOOKS
    public bool CollaborationSceneOk(string scene) => AlUmmahNow.Studio.Demo.CollaborationScenes.IsField(scene)
        ? Editor?.CollaboratorsShown == true
        : _collaborations?.SceneOk(scene) == true;
#endif

    /// <summary>The "three filters" frame: Visibility: Public, Type: Videos, Uploaded: Last 90 days (all within the demo's videos).</summary>
    private void FiltersThree()
    {
        _vm.Choose(VideoFilterKey.Visibility, 1);
        _vm.Choose(VideoFilterKey.Type, 1);
        _vm.Choose(VideoFilterKey.Uploaded, 3);
    }

    /// <summary>CI: how many chips the filter bar shows.</summary>
    public int ChipCount => _vm.ChipCount;

    /// <summary>CI: Recently deleted is chosen and its card is shown.</summary>
    public bool DeletedIsShown => _vm.ShowingDeleted && _deletedCard?.GetVisible() == true;

    private void RenderSelection()
    {
        var n = _vm.Selected.Count;
        _selectionBar.SetVisible(n > 0 && !_vm.ShowingDeleted);
        _selectionLabel.SetText(_l.Format("studio.videos.selected", n));
        var over = _vm.OverOtherLimit;
        InBar(_bulkEdit, _vm.Can("video.edit"));
        InBar(_captionTitles, _vm.Can("video.edit"));
        InBar(_playlistButton, _vm.Can("playlist.manage"));
        InBar(_bulkSchedule, _vm.BulkScheduleOn);
        InBar(_bulkDelete, _vm.Can("video.delete"));
        foreach (var w in new Gtk.Widget[] { _playlistButton, _bulkSchedule, _bulkDelete }) w.SetSensitive(!over);
        InBar(_selectMatching, _vm.CanSelectAllMatching || _vm.SelectingAll);
        _selectMatching.SetSensitive(!_vm.SelectingAll);
        _selectMatching.SetLabel(_vm.SelectingAll ? _l["studio.bulk.loadingMatching"] : _l.Format("studio.bulk.selectAllMatching", _vm.MatchingCount is { } m ? _l.Number(m) : "…"));
        Ui.Status(_limit, over ? _l.Format("studio.bulk.otherActionsLimit", VideosViewModel.MaxOtherSelection) : null);
        InBar(_limit, over);
        _selectSuggestions.SetSensitive(!_vm.SelectingAll);
        RenderReprocess();
    }

    /// <summary>Shows or hides an item of the selection bar with its place: a hidden button leaves no gap in the flow.</summary>
    private static void InBar(Gtk.Widget w, bool on)
    {
        w.SetVisible(on);
        w.GetParent()?.SetVisible(on);
    }

    private void RenderReprocess()
    {
        _reprocessAll.SetVisible(_vm.CanReprocessAll);
        _reprocessAll.SetSensitive(!_vm.Reprocessing);
        _scanReupload.SetVisible(_vm.CanScanForReupload);
        _scanReupload.SetSensitive(!_vm.ScanningFolder);
        _scanReupload.SetLabel(_vm.ScanningFolder ? _l["studio.videos.reupload.scanning"] : _l["studio.videos.reupload.scan"]);
    }

    /// <summary>Where a check button's label starts, from its own start edge.</summary>
    private void RenderList()
    {
        // Drawn again while someone reads it: the page stays where it is
        var isAgain = _list.GetChildAtIndex(0) != null && _vm.Items.Count > 0;
        if (isAgain && _scroll.GetVadjustment() is { } place && place.GetValue() is var was && was > 0)
        {
            GLib.Functions.IdleAdd(GLib.Constants.PRIORITY_LOW, () =>
            {
                if (Math.Abs(place.GetValue() - was) > 1) place.SetValue(Math.Min(was, Math.Max(0, place.GetUpper() - place.GetPageSize())));
                return false;
            });
        }

        while (_list.GetChildAtIndex(0) is { } c) _list.Remove(c);
        _thumbBoxes.Clear();
        foreach (var v in _vm.Items) _list.Append(Card(v));

        _list.SetVisible(_vm.Items.Count > 0 && !_vm.ShowingDeleted);
        RenderEmpty();
        _more.SetVisible(_vm.HasMore && !_vm.ShowingDeleted);
        RenderSelection();
    }

    /// <summary>
    /// A video card: the thumbnail (night tile until it loads) with visibility/status and duration on it;
    /// the title as the selection checkbox's label (Orca reads "title, check box"); views and date;
    /// Edit and Delete in the footer, end-aligned.
    /// </summary>
    private Gtk.Widget Card(StudioVideo v)
    {
        var title = v.TitleFor(_l.Language);
        var thumb = Gtk.Overlay.New();
        thumb.AddCssClass("video-thumb");
        thumb.SetOverflow(Gtk.Overflow.Hidden);
        // The night tile sizes the card; a loaded thumbnail is an overlay on it, because an overlay never adds its own
        // size (a picture's natural width is the image's, which would widen every card and drop grid columns).
        var tile = Ui.FileTile(260, 146);
        tile.SetHexpand(true);
        thumb.SetChild(tile);
        // The tile's icon expands, and that expand reached the thumbnail, which then took a row's spare height whenever a
        // neighbour's card was taller. The thumbnail never takes spare height; the card's body does.
        thumb.SetVexpand(false);
        thumb.SetValign(Gtk.Align.Start);
        if (v.ThumbnailUrl is { Length: > 0 } url && _thumbs.TryGetValue(url, out var texture))
        {
            var picture = Gtk.Picture.NewForPaintable(texture);
            picture.SetContentFit(Gtk.ContentFit.Cover);
            picture.SetCanShrink(true);
            thumb.AddOverlay(picture);
        }
        else if (v.ThumbnailUrl is { Length: > 0 } u)
        {
            _ = LoadThumbAsync(u);
        }

        // 16:9 at the width the grid gives the cards (set from the grid's tick): a fixed height cropped the title card's top
        // and bottom (the lantern and the channel mark) at widths where the card is wide and short.
        thumb.SetSizeRequest(-1, _thumbHeight);
        _thumbBoxes.Add(thumb);
        // As web's row: the status in the text colour, never a tone of its own
        var (pillKey, _) = VideoBadge.Of(v);
        var pill = Gtk.Label.New(_l[pillKey]);
        pill.AddCssClass("pill-tag");
        pill.SetHalign(Gtk.Align.End);
        pill.SetValign(Gtk.Align.Start);
        thumb.AddOverlay(pill);
        if (v.DurationSeconds is { } d && d > 0)
        {
            var duration = Gtk.Label.New(_l.Duration(d));
            duration.AddCssClass("duration");
            duration.SetHalign(Gtk.Align.End);
            duration.SetValign(Gtk.Align.End);
            thumb.AddOverlay(duration);
        }

        // Our own label as the check button's child: the label a CheckButton makes from NewWithLabel is internal (GetChild
        // returns null), so it could never wrap and a long title ran one line to the card's edge. This one wraps to two
        // lines inside the width the card gets, then ellipsizes; a small natural width keeps it from widening the card.
        var label = Gtk.Label.New(title);
        label.SetWrap(true);
        label.BreakWithoutHyphen();
        label.SetLines(2);
        label.SetEllipsize(Pango.EllipsizeMode.End);
        label.SetMaxWidthChars(18);
        label.SetXalign(0);
        label.SetHexpand(true);
        label.AddCssClass("heading");
        var check = Gtk.CheckButton.New();
        check.SetChild(label);
        check.SetActive(_vm.IsSelected(v.Id));
        Ui.Named(check, _l.Format("studio.videos.select", title));
        check.OnToggled += (_, _) => _vm.SetSelected(v.Id, check.GetActive());

        // A scheduled video shows when it publishes, as web's Scheduled list does
        var meta = Ui.Label(_l.Join(_l.Views(v.Views),
            v.StudioStatus == StudioContentStatus.Scheduled && v.ScheduledFor is { } publishAt ? _l.Format("studio.videos.scheduledFor", _l.Date(publishAt)) : v.CreatedAt is { } at ? _l.Date(at) : null,
            v.Category is { } c ? _l["studio.category." + c] : null), dim: true);
        meta.AddCssClass("caption");
        // Ellipsized, so the line's natural width never sets the card's minimum width: English and Arabic get the same
        // number of columns at the same window width.
        meta.SetEllipsize(Pango.EllipsizeMode.End);
        meta.SetMaxWidthChars(24);
        var titleRow = Gtk.Box.New(Gtk.Orientation.Vertical, 0);
        titleRow.SetSizeRequest(-1, TitleBox);
        check.SetValign(Gtk.Align.Start);
        titleRow.Append(check);
        // The body's spacing and top margin give back the 4 px the title box grew by, so two rows still fit whole in the
        // 1440x900 window.
        var body = Gtk.Box.New(Gtk.Orientation.Vertical, 3);
        body.Append(titleRow);
        body.Append(meta);

        // Web's row: the recovery buttons, Edit, Delete and the "⋮" menu with the rest, as this video's status allows
        var actions = _vm.ActionsFor(v);
        if (VideosViewModel.FailureKey(v) is { } failure && _l[failure] != failure) body.Append(Ui.Label(_l[failure], dim: true));
        if (v.CaptionTitleReady && actions.Contains(RowAction.Edit)) body.Append(Ui.Label(_l["studio.captionTitles.bulkReady"], dim: true));
        if (v.Attention.Count > 0) body.Append(AttentionChips(v));
        var footer = Gtk.Box.New(Gtk.Orientation.Horizontal, 4);
        if (actions.Contains(RowAction.ProcessAgain))
        {
            var again = Ui.Button(_l["studio.videos.reprocess.processAgain"], () => _ = _vm.ReprocessAsync(v.Id), "flat");
            again.SetSensitive(!_vm.Reprocessing);
            footer.Append(again);
        }

        if (actions.Contains(RowAction.RetryUpload)) footer.Append(Ui.Button(_l["studio.videos.actions.retryUpload"], () => _ = UploadAgainAsync(v), "flat"));
        if (actions.Contains(RowAction.Edit) || actions.Count == 0)
        {
            var edit = Ui.QuietButton(_l["studio.videos.edit"], () => _ = EditAsync(v));
            Ui.Named(edit, _l.Format("studio.videos.editOne", title));
            footer.Append(edit);
        }

        if (actions.Contains(RowAction.Delete) || actions.Count == 0)
        {
            var delete = Ui.QuietButton(_l["studio.videos.delete"], () => _ = DeleteAsync(new[] { v.Id }));
            delete.AddCssClass("danger");
            Ui.Named(delete, _l.Format("studio.videos.deleteOne", title));
            footer.Append(delete);
        }

        if (RowMenu(v, actions) is { } more) footer.Append(more);

        var card = Gtk.Box.New(Gtk.Orientation.Vertical, 0);
        card.AddCssClass("card");
        card.AddCssClass("video-card");
        if (_vm.IsSelected(v.Id)) card.AddCssClass("selected");
        card.Append(thumb);
        body.SetMarginStart(14);
        body.SetMarginEnd(14);
        body.SetMarginTop(7);
        // The title and meta line must not set the card's minimum width: in English it came out wider than in Arabic, so
        // the grid's columns no longer fit the window. An external horizontal policy ignores the text's width request;
        // the body takes the width the grid gives the card and the labels wrap or ellipsize inside it.
        var bodyFrame = Gtk.ScrolledWindow.New();
        bodyFrame.SetPolicy(Gtk.PolicyType.External, Gtk.PolicyType.Never);
        bodyFrame.SetPropagateNaturalHeight(true);
        bodyFrame.SetChild(body);
        bodyFrame.SetVexpand(true);
        card.Append(bodyFrame);
        var bar = Gtk.Box.New(Gtk.Orientation.Horizontal, 0);
        bar.AddCssClass("card-footer");
        bar.AddCssClass("quiet");
        footer.SetHalign(Gtk.Align.End);
        footer.SetHexpand(true);
        bar.Append(footer);
        card.Append(bar);
        card.SetSizeRequest(240, -1);
        check.OnToggled += (_, _) =>
        {
            if (check.GetActive()) card.AddCssClass("selected");
            else card.RemoveCssClass("selected");
        };
        return card;
    }

    /// <summary>
    /// Why the video needs attention: one small chip per reason, most blocking first, each opening where it is fixed
    /// (the list with its recovery, the edit page at that section, or the duplicate's comparison).
    /// </summary>
    private Gtk.Widget AttentionChips(StudioVideo v)
    {
        var chips = Gtk.FlowBox.New();
        chips.SetSelectionMode(Gtk.SelectionMode.None);
        chips.SetColumnSpacing(4);
        chips.SetRowSpacing(4);
        chips.SetMaxChildrenPerLine(4);
        chips.SetHomogeneous(false);
        Ui.Named(chips, _l["studio.videos.attention.label"]);
        foreach (var reason in v.Attention)
        {
            var text = _l[VideosViewModel.ReasonKey(reason)];
            var chip = Gtk.Button.New();
            chip.SetChild(IconLabel("aun-dialog-warning-symbolic", text));
            chip.AddCssClass("attention-chip");
            chip.SetName("Attention_" + StudioAttention.Wire(reason));
            Ui.Named(chip, _l.Format("studio.videos.attention.fix", text));
            chip.OnClicked += (_, _) => _ = FixAsync(v, reason);
            chips.Append(chip);
        }

        return chips;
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

    private async Task LoadThumbAsync(string url)
    {
        if (!_thumbsLoading.Add(url)) return;
        try
        {
            var data = await Ui.ThumbnailBytesAsync(url);
            _thumbs[url] = Gdk.Texture.NewFromBytes(GLib.Bytes.New(data));
            RenderList();
        }
        catch (Exception ex) when (ex is HttpRequestException || ex is IOException || ex is TaskCanceledException || ex is GLib.GException)
        {
            // The night tile stays.
        }
    }

    private void RenderEmpty()
    {
        _empty.SetVisible(_vm.ShowEmpty && !_vm.ShowingDeleted);
        _empty.SetText(_vm.OnlySearched ? _l.Format("studio.videos.noResults", _vm.Query) : _l[_vm.EmptyKey]);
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
        Ui.Clear(_deleted);
        _deletedEmpty.SetText(_l.Format("studio.videos.empty.deleted", VideosViewModel.RestoreDays));
        _deletedEmpty.SetVisible(_vm.Deleted.Count == 0);
        foreach (var d in _vm.Deleted)
        {
            var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
            var text = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
            text.SetHexpand(true);
            text.Append(Ui.VideoTitle(d.Title));
            text.Append(Ui.Label(DeletedMeta(d), dim: true));
            row.Append(text);
            if (d.CanRestore)
            {
                var restore = Ui.Button(_l["studio.videos.restore"], () => _ = _vm.RestoreAsync(d.Id));
                Ui.Named(restore, _l.Format("studio.videos.restoreOne", d.Title));
                row.Append(restore);
                row.Append(Ui.Button(_l["studio.videos.deleteNow"], async () =>
                {
                    if (await Confirm.AskAsync(_window, _l.Format("studio.videos.deleteNowTitle", Localizer.Isolate(VideoTitle.Short(d.Title))), _l["studio.videos.deleteNowBody"], _l["studio.videos.deleteNow"], _l["common.cancel"]))
                    {
                        await _vm.DeleteNowAsync(d.Id);
                    }
                }, "flat"));
            }

            _deleted.Append(row);
        }
    }

    private string DeletedMeta(DeletedVideo d) =>
        d.CanRestore
            ? _l.Format("studio.videos.deletedOn", _l.Date(d.DeletedAt), _l.Date(d.PurgeAfter ?? d.DeletedAt.AddDays(VideosViewModel.RestoreDays)))
            : _l["studio.videos.queuedForDeletion"];

    private async Task DeleteAsync(IReadOnlyList<string> ids)
    {
        if (ids.Count == 0) return;
        var title = ids.Count == 1
            ? _l.Format("studio.videos.deleteTitleOne", Localizer.Isolate(VideoTitle.Short(_vm.Items.FirstOrDefault(v => v.Id == ids[0])?.Title ?? "")))
            : _l.Format("studio.videos.deleteTitle", ids.Count);
        if (await Confirm.AskAsync(_window, title, _l.Format("studio.videos.deleteBody", VideosViewModel.RestoreDays), _l["studio.videos.delete"], _l["common.cancel"])) await _vm.DeleteAsync(ids);
    }

    /// <summary>The full editor while it is open (web Studio's edit page), in place of the list.</summary>
    public VideoEditPage? Editor { get; private set; }

    private VideoEditViewModel? _editVm;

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
        if (_vm.CreateEdit(v) is { } editVm)
        {
            OpenEditor(editVm);
            return;
        }

        await QuickEditAsync(v);
    }

    private void OpenEditor(VideoEditViewModel editVm)
    {
        CloseEditor();
        _editVm = editVm;
        var page = Editor = new VideoEditPage(_l, editVm, _window) { OpenTimeline = OpenTimeline };
        editVm.Saved += (_, _) => _ = _vm.EditSavedAsync(editVm.VideoId);
        editVm.UploadAgainRequested += (_, _) => _ = UploadAgainAsync(editVm.Listed);
        page.Closed += (_, _) => CloseEditor();
        _toasts.SetChild(page.Root);
        ShowTab();
        _ = editVm.LoadAsync();
    }

    private void CloseEditor()
    {
        if (Editor == null) return;
        _editVm?.Dispose();
        _editVm = null;
        Editor = null;
        _toasts.SetChild(_scroll);
        ShowTab();
    }

    /// <summary>CI: the quick edit dialog or the full editor says that a title is over the cap.</summary>
    public bool TitleProblemShown => _quickTitleProblem?.GetVisible() == true || Editor?.TitleProblemShown == true;

    private Gtk.Label? _quickTitleProblem;

    /// <param name="typed">CI: a title typed into the open dialog.</param>
    private async Task QuickEditAsync(StudioVideo v, string? typed = null)
    {
        var edit = _vm.CreateQuickEdit(v);
        var form = Ui.Form();
        var title = Gtk.Entry.New();
        title.SetText(edit.Title);
        var titleField = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
        var titleProblem = _quickTitleProblem = Ui.TitleProblem(_l, null);
        titleField.Append(title);
        titleField.Append(titleProblem);
        Ui.FormRow(form, _l["studio.upload.titlePattern"], titleField, top: true);
        var description = Ui.TextArea();
        description.SetWrapMode(Gtk.WrapMode.WordChar);
        description.SetSizeRequest(-1, 90);
        description.GetBuffer().SetText(edit.Description, -1);
        var frame = Gtk.Frame.New(null);
        frame.SetChild(description);
        Ui.FormRow(form, _l["studio.upload.description"], frame, top: true);
        var categories = new[] { (string?)null }.Concat(StudioCatalog.Categories).ToList();
        var category = Gtk.DropDown.NewFromStrings(categories.Select(c => c == null ? _l["studio.upload.none"] : _l["studio.category." + c]).ToArray());
        category.SetSelected((uint)Math.Max(0, categories.IndexOf(edit.Category)));
        Ui.FormRow(form, _l["studio.upload.category"], category);
        var languages = new[] { (string?)null }.Concat(StudioCatalog.Languages).ToList();
        var language = Gtk.DropDown.NewFromStrings(languages.Select(c => c == null ? _l["studio.upload.none"] : _l["studio.language." + c]).ToArray());
        language.SetSelected((uint)Math.Max(0, languages.IndexOf(edit.Language)));
        Ui.FormRow(form, _l["studio.upload.language"], language);
        var visibility = Gtk.DropDown.NewFromStrings(new[] { _l["studio.upload.visibility.private"], _l["studio.upload.visibility.public"] });
        visibility.SetSelected(edit.IsPublic ? 1u : 0u);
        Ui.FormRow(form, _l["studio.upload.visibility"], visibility);
        Ui.FormRow(form, _l["studio.tags.label"], new TagField(_l, edit.TagField).Box, top: true);

        // Over the cap the dialog says so as it is typed, and can't be saved: nothing typed is lost
        if (!await Ask(_l["studio.videos.editTitle"], form, _l["studio.videos.save"], dialog =>
            {
                title.OnChanged += (_, _) =>
                {
                    edit.Title = title.GetText();
                    Ui.Status(titleProblem, edit.TitleIsTooLong ? VideoTitleText.TooLong(_l) : null);
                    dialog.SetResponseEnabled("ok", edit.CanSave);
                };
                description.GetBuffer().OnChanged += (written, _) =>
                {
                    written.GetBounds(out var from, out var to);
                    edit.Description = written.GetText(from, to, false);
                };
                edit.TagField.Edited += (_, _) => dialog.SetResponseEnabled("ok", edit.CanSave);
                if (typed != null) title.SetText(typed);
            })) return;
        edit.Title = title.GetText();
        var buffer = description.GetBuffer();
        buffer.GetBounds(out var s, out var e);
        edit.Description = buffer.GetText(s, e, false);
        edit.Category = categories[(int)category.GetSelected()];
        edit.Language = languages[(int)language.GetSelected()];
        edit.IsPublic = visibility.GetSelected() == 1;
        if (edit.Problem is { } p)
        {
            _toasts.AddToast(Adw.Toast.New(VideoTitleText.Show(_l, p)));
            return;
        }

        await _vm.SaveAsync(v.Id, edit.ChangesFrom());
    }

    /// <summary>"Edit selected": web Studio's bulk edit panel; the list re-reads when it closes.</summary>
    /// <param name="ready">CI: fills the form before it opens.</param>
    private void BulkEdit(Action<BulkEditViewModel>? ready = null)
    {
        if (_vm.CreateBulkEdit(_l.Language) is not { } bulk) return;
        ready?.Invoke(bulk);
        var dialog = new BulkEditDialog(_l, bulk, _vm.Can("playlist.manage") ? _uploads.Playlists : Array.Empty<StudioPlaylist>(), _vm.CreatePlaylistAsync);
        dialog.Closed += (_, _) => _ = _vm.LoadAsync();
        dialog.Present(_window);
    }

    /// <summary>"Replace titles with suggestions" for the selection.</summary>
    private void CaptionTitles()
    {
        if (_vm.CreateCaptionTitles() is not { } titles) return;
        var labels = _vm.SelectedVideos.ToDictionary(v => v.Id, v => v.TitleFor(_l.Language));
        new CaptionTitlesDialog(_l, titles, id => labels.TryGetValue(id, out var t) ? t : id).Present(_window);
        _ = titles.LoadAsync();
    }

    /// <summary>Bulk Schedule: when the first selected video publishes, and the minutes between the rest.</summary>
    private async Task BulkScheduleAsync()
    {
        var zone = Formats.LocalTimeZone();
        var pick = new SchedulePick(_l, SchedulePick.TomorrowMorning(DateTimeOffset.Now), () => DateTimeOffset.Now);
        var picker = new SchedulePicker(_l, pick, () => { });
        var minutes = Gtk.SpinButton.NewWithRange(0, 10080, 5);
        minutes.SetValue(0);
        var form = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        form.Append(Ui.LabelledAbove(_l["studio.videos.bulkSchedule.start"], picker.Root));
        form.Append(Ui.LabelledAbove(_l["studio.videos.bulkSchedule.interval"], minutes));
        form.Append(Ui.Label(_l.Format("studio.videos.bulkSchedule.timezone", zone), dim: true));
        if (!await Ask(_l["studio.videos.bulkSchedule.title"], form, _l["studio.videos.bulkSchedule.submit"])) return;
        await _vm.BulkScheduleAsync(pick.Value, minutes.GetValueAsInt(), zone);
    }

    /// <summary>
    /// "Scan folder to upload again": a folder, the files found in it for the failed videos that need uploading again,
    /// a review, then the checked files go to Uploads with their videos' details. A video not found, or with more than
    /// one possible file, has "Find file": the folder's files searched by the video's name, to choose one.
    /// </summary>
    private async Task ScanForReuploadAsync(string? sceneFolder = null, bool sceneFind = false)
    {
        var folder = sceneFolder;
        if (folder == null)
        {
            try
            {
                var picker = Gtk.FileDialog.New();
                picker.SetTitle(_l["studio.videos.reupload.pickFolder"]);
                if (_vm.FindFileFolder() is { } start) picker.SetInitialFolder(Gio.FileHelper.NewForPath(start));
                folder = (await picker.SelectFolderAsync(_window))?.GetPath();
            }
            catch (GLib.GException)
            {
                // dismissed
                return;
            }
        }

        if (string.IsNullOrEmpty(folder) || await _vm.ScanFolderAsync(folder) is not { } review) return;
        if (review.Result.VideoCount == 0)
        {
            _vm.Notify(new NoticePart("studio.videos.reupload.nothingToFind"));
            return;
        }

        var dialog = Adw.AlertDialog.New(_l["studio.videos.reupload.title"], null);
        var body = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        var boxes = new List<(Gtk.CheckButton Box, ReuploadMatch Match)>();
        var pages = Gtk.Stack.New();
        pages.SetTransitionType(Gtk.StackTransitionType.Crossfade);
        var syncing = false;
        void Sync()
        {
            syncing = true;
            foreach (var (box, match) in boxes) box.SetActive(review.IsChecked(match));
            syncing = false;
            // While a file is being found the finder's Back and Use are the only actions (no response row)
            if (_findView != null) return;
            dialog.SetResponseLabel("ok", _l.Format("studio.videos.reupload.upload", review.CheckedCount));
            dialog.SetResponseEnabled("ok", review.CheckedCount > 0);
        }

        void Heading(string text)
        {
            var label = Ui.Label(text);
            label.SetWrap(true);
            label.AddCssClass("heading");
            label.SetMarginTop(8);
            body.Append(label);
        }

        Gtk.Button FindButton(StudioVideo video, string key)
        {
            var find = Ui.Button(_l[key], () => Find(video), "flat");
            find.SetHalign(Gtk.Align.Start);
            Ui.Named(find, _l[key] + " " + video.TitleFor(_l.Language));
            return find;
        }

        void Section(string heading, IReadOnlyList<ReuploadMatch> rows, bool findOther)
        {
            if (rows.Count == 0) return;
            Heading(heading);
            foreach (var group in rows.GroupBy(r => r.Video.Id))
            {
                foreach (var match in group)
                {
                    var text = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
                    var title = Ui.VideoTitle(match.Video.TitleFor(_l.Language));
                    text.Append(title);
                    var file = Ui.Label(_l.Format("studio.videos.reupload.file", Localizer.IsolateFileName(System.IO.Path.GetFileName(match.FilePath)),
                        _l.Format("unit.mb", ReuploadReview.Megabytes(match.FileSize)), _l[ReuploadReview.ReasonKey(match.Reason)]), dim: true);
                    file.SetWrap(true);
                    text.Append(file);
                    var box = Gtk.CheckButton.New();
                    box.SetChild(text);
                    Ui.Named(box, match.Video.TitleFor(_l.Language) + ", " + System.IO.Path.GetFileName(match.FilePath));
                    box.SetTooltipText(match.FilePath);
                    box.OnToggled += (_, _) =>
                    {
                        if (syncing) return;
                        review.SetChecked(match, box.GetActive());
                        Sync();
                    };
                    boxes.Add((box, match));
                    body.Append(box);
                }

                if (findOther) body.Append(FindButton(group.First().Video, "studio.videos.reupload.findOther"));
            }
        }

        void Render()
        {
            while (body.GetFirstChild() is { } child) body.Remove(child);
            boxes.Clear();
            var summary = Ui.Label(_l.Format("studio.videos.reupload.summary", review.FoundCount, review.Result.VideoCount, Localizer.IsolatePath(folder)));
            summary.SetWrap(true);
            summary.AddCssClass("heading");
            body.Append(summary);
            var scanned = Ui.Label(_l.Format("studio.videos.reupload.scanned", review.Result.ScannedFileCount), dim: true);
            scanned.SetWrap(true);
            body.Append(scanned);
            if (review.FoundCount == 0)
            {
                var none = Ui.Label(_l["studio.videos.reupload.none"]);
                none.SetWrap(true);
                body.Append(none);
            }

            Section(_l["studio.videos.reupload.found"], review.Result.Matched, false);
            Section(_l["studio.videos.reupload.unsure"], review.Result.Ambiguous, true);
            Section(_l["studio.videos.reupload.chosen"], review.Chosen, true);
            if (review.Missing.Count > 0)
            {
                Heading(_l.Format("studio.videos.reupload.missing", review.Missing.Count));
                foreach (var v in review.Missing)
                {
                    var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
                    var missing = Ui.VideoTitle(v.TitleFor(_l.Language), dim: true);
                    missing.SetHexpand(true);
                    row.Append(missing);
                    row.Append(FindButton(v, "studio.videos.reupload.findFile"));
                    body.Append(row);
                }
            }

            Sync();
        }

        // "Find file" in place of the list, with its own Back and Use (a dialog over a dialog is not wanted)
        var findBox = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        void Find(StudioVideo video)
        {
            while (findBox.GetFirstChild() is { } child) findBox.Remove(child);
            var search = _vm.FindFile(video);
            var view = new FindFileView(_l, search, _window, _vm.RememberReuploadFolder);
            findBox.Append(view.Root);
            var actions = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
            actions.SetHalign(Gtk.Align.End);
            actions.Append(Ui.Button(_l["studio.videos.find.back"], Back));
            var use = Ui.Button(_l["studio.videos.find.choose"], Use, "suggested-action");
            actions.Append(use);
            findBox.Append(actions);
            view.SelectionChanged += (_, _) => use.SetSensitive(view.Selected != null);
            view.Activated += (_, _) => Use();
            void Use()
            {
                if (view.Selected is not { } hit) return;
                review.Choose(video, hit.Path, hit.Size);
                Back();
            }

            // The scan's own list of files: nothing is read again
            search.SetFiles(folder, review.Result.Files);
            use.SetSensitive(view.Selected != null);
            pages.SetVisibleChildName("find");
            _findView = view;
            dialog.RemoveResponse("cancel");
            dialog.RemoveResponse("ok");
            // Escape goes back to the list, not out of the review
            dialog.SetCanClose(false);
            view.FocusSearch();
        }

        void Back()
        {
            pages.SetVisibleChildName("list");
            _findView = null;
            AddResponses();
            dialog.SetCanClose(true);
            Render();
        }

        void AddResponses()
        {
            dialog.AddResponse("cancel", _l["common.cancel"]);
            dialog.AddResponse("ok", _l.Format("studio.videos.reupload.upload", review.CheckedCount));
            dialog.SetResponseAppearance("ok", Adw.ResponseAppearance.Suggested);
            dialog.SetDefaultResponse("ok");
            dialog.SetCloseResponse("cancel");
        }

        var scroll = Gtk.ScrolledWindow.New();
        scroll.SetPolicy(Gtk.PolicyType.Never, Gtk.PolicyType.Automatic);
        scroll.SetPropagateNaturalHeight(true);
        scroll.SetMaxContentHeight(480);
        scroll.SetMinContentWidth(460);
        scroll.SetChild(ScrollRoom.Dialog(body));
        pages.AddNamed(scroll, "list");
        pages.AddNamed(findBox, "find");
        pages.SetVhomogeneous(false);
        pages.SetInterpolateSize(true);
        dialog.SetExtraChild(pages);
        AddResponses();
        dialog.OnCloseAttempt += (_, _) =>
        {
            if (_findView != null) Back();
        };
        Render();
        var done = new TaskCompletionSource<bool>();
        dialog.OnResponse += (_, a) => done.TrySetResult(a.Response == "ok");
        dialog.Present(_window);
        ReviewShown = true;
        if (sceneFind && (review.Missing.FirstOrDefault() ?? review.Result.Ambiguous.FirstOrDefault()?.Video) is { } first) Find(first);
        var ok = await done.Task;
        ReviewShown = false;
        _findView = null;
        if (!ok) return;
        var queued = _uploads.QueueReuploads(review.Checked, review.Result.ChannelId);
        // A title over the cap isn't queued: the Upload page says why
        if (queued == 0 && _uploads.ErrorKey != VideoTitleText.TooLongKey) return;
        if (queued > 0) _vm.Notify(new NoticePart("studio.videos.reupload.queued", queued));
        OpenUpload?.Invoke();
    }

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

    /// <summary>CI: the scan's review is shown, and (reupload-review-find) its "Find file" too.</summary>
    public bool ReviewShown { get; private set; }

    /// <summary>CI: a "Find file" list is shown, with the likeliest file first.</summary>
    public bool FindShown => _findView is { HasResults: true };

    private FindFileView? _findView;

    /// <summary>
    /// "Upload again" on one failed video: its file is found by name in the folder last searched (the video's original
    /// file name, else its title, to start), then uploaded into that same video (not a new one), with its details. The
    /// system's file picker stays one click away.
    /// </summary>
    private async Task UploadAgainAsync(StudioVideo v)
    {
        var search = _vm.FindFile(v);
        var view = new FindFileView(_l, search, _window, _vm.RememberReuploadFolder);
        var dialog = Adw.AlertDialog.New(_l["studio.videos.find.title"], null);
        dialog.SetExtraChild(view.Root);
        dialog.AddResponse("cancel", _l["common.cancel"]);
        dialog.AddResponse("browse", _l["studio.videos.find.browse"]);
        dialog.AddResponse("ok", _l["studio.videos.find.use"]);
        dialog.SetResponseAppearance("ok", Adw.ResponseAppearance.Suggested);
        dialog.SetDefaultResponse("ok");
        dialog.SetCloseResponse("cancel");
        void Enable() => dialog.SetResponseEnabled("ok", view.Selected != null);
        view.SelectionChanged += (_, _) => Enable();
        Enable();
        var done = new TaskCompletionSource<string>();
        view.Activated += (_, _) =>
        {
            if (view.Selected == null) return;
            done.TrySetResult("ok");
            dialog.ForceClose();
        };
        dialog.OnResponse += (_, a) => done.TrySetResult(a.Response);
        dialog.Present(_window);
        _findView = view;
        view.FocusSearch();
        _ = view.StartAsync(_vm.FindFileFolder());
        var response = await done.Task;
        _findView = null;
        string? path = null;
        if (response == "ok") path = view.Selected?.Path;
        else if (response == "browse")
        {
            try
            {
                var picker = Gtk.FileDialog.New();
                picker.SetTitle(_l["studio.videos.actions.retryUpload"]);
                if (search.Folder is { } start) picker.SetInitialFolder(Gio.FileHelper.NewForPath(start));
                // The system picker starts at the video's name too, showing video files only
                picker.SetInitialName(search.Query);
                var videos = Gtk.FileFilter.New();
                videos.SetName(_l["studio.videos.actions.retryUpload"]);
                foreach (var ext in UploadPlanner.VideoExtensions) videos.AddSuffix(ext.TrimStart('.'));
                picker.SetDefaultFilter(videos);
                path = (await picker.OpenAsync(_window))?.GetPath();
            }
            catch (GLib.GException)
            {
                return; // dismissed
            }

            if (path is { Length: > 0 } && System.IO.Path.GetDirectoryName(path) is { Length: > 0 } dir) _vm.RememberReuploadFolder(dir);
        }

        if (path is not { Length: > 0 }) return;
        if (_uploads.QueueReupload(v, path)) _vm.Notify(new NoticePart("studio.videos.reupload.queued", 1));
        OpenUpload?.Invoke();
    }

    private async Task ReprocessAllAsync()
    {
        if (await Confirm.AskAsync(_window, _l["studio.videos.reprocess.processAll"], _l["studio.videos.reprocess.confirmBody"], _l["studio.videos.reprocess.processAll"], _l["common.cancel"], destructive: false))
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
                if (_vm.WatchLink(v, _l.Language) is { } watch) Open(watch);
                break;
            case RowAction.Analytics:
                if (_vm.AnalyticsLink(v, _l.Language) is { } analytics) Open(analytics);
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
                if (!await Ask(title, picker.Root, title)) return;
                if (action == RowAction.Schedule) await _vm.ScheduleAsync(v.Id, pick.Value, zone);
                else await _vm.RescheduleAsync(v.Id, pick.Value, zone);
                break;
            }

            case RowAction.ProcessAgain: await _vm.ReprocessAsync(v.Id); break;
            case RowAction.RetryUpload: await UploadAgainAsync(v); break;
            case RowAction.Resubmit: await _vm.ResubmitAsync(v.Id); break;
            case RowAction.Appeal:
            {
                var text = Ui.TextArea();
                text.SetWrapMode(Gtk.WrapMode.WordChar);
                text.SetSizeRequest(420, 100);
                var frame = Gtk.Frame.New(null);
                frame.SetChild(text);
                var form = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
                form.Append(Ui.Label(_l["studio.videos.review.appeal.body"], dim: true));
                form.Append(Ui.LabelledAbove(_l["studio.videos.review.appeal.label"], frame));
                if (!await Ask(_l["studio.videos.review.appeal.title"], form, _l["studio.videos.review.appeal.submit"])) return;
                var buffer = text.GetBuffer();
                buffer.GetBounds(out var s, out var e);
                await _vm.AppealAsync(v.Id, buffer.GetText(s, e, false));
                break;
            }

            case RowAction.Delete: await DeleteAsync(new[] { v.Id }); break;
        }
    }

    private static void Open(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri)) new AlUmmahNow.CoreBridge.Native.ShellBrowserLauncher().Open(uri);
    }

    /// <summary>The row's "⋮" menu: every action but Edit, Delete and the recovery buttons, which the card shows itself.</summary>
    private Gtk.Widget? RowMenu(StudioVideo v, IReadOnlyList<RowAction> actions)
    {
        var shown = actions.Where(a => a is not (RowAction.Edit or RowAction.Delete or RowAction.ProcessAgain or RowAction.RetryUpload)).ToList();
        if (shown.Count == 0) return null;
        var button = Gtk.MenuButton.New();
        button.SetIconName("aun-view-more-symbolic");
        button.AddCssClass("flat");
        Ui.Named(button, _l.Format("studio.videos.rowActions", v.TitleFor(_l.Language)));
        var menu = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
        var popover = Gtk.Popover.New();
        popover.SetChild(menu);
        button.SetPopover(popover);
        foreach (var action in shown)
        {
            var item = Gtk.Button.NewWithLabel(_l[RowActions.Key(action)]);
            item.AddCssClass("flat");
            item.OnClicked += (_, _) =>
            {
                popover.Popdown();
                _ = RowActionAsync(action, v);
            };
            menu.Append(item);
        }

        return button;
    }

    /// <summary>An in-app form dialog; Cancel closes it (Escape), the action must be chosen.</summary>
    private Task<bool> Ask(string heading, Gtk.Widget form, string action, Action<Adw.AlertDialog>? ready = null)
    {
        var done = new TaskCompletionSource<bool>();
        var dialog = Adw.AlertDialog.New(heading, null);
        dialog.SetExtraChild(form);
        dialog.AddResponse("cancel", _l["common.cancel"]);
        dialog.AddResponse("ok", action);
        dialog.SetResponseAppearance("ok", Adw.ResponseAppearance.Suggested);
        dialog.SetCloseResponse("cancel");
        dialog.OnResponse += (_, a) => done.TrySetResult(a.Response == "ok");
        ready?.Invoke(dialog);
        dialog.Present(_window);
        return done.Task;
    }

    private void OnPlaylistJobChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => RenderPlaylistJob();

    /// <summary>An add the server queued (over 200 videos): its progress, and Retry when it failed.</summary>
    private void RenderPlaylistJob()
    {
        Ui.Clear(_playlistJob);
        if (_vm.PlaylistJob is not { } job)
        {
            _playlistJob.SetVisible(false);
            return;
        }
        _playlistJob.SetVisible(true);
        var line = Ui.Label(_l.Format(job.StateKey, job.StateArgs));
        if (job.IsFailed) line.AddCssClass("error");
        _playlistJob.Append(line);
        if (job.IsRunning)
        {
            var bar = Gtk.ProgressBar.New();
            bar.SetFraction(job.Fraction);
            _playlistJob.Append(bar);
            _playlistJob.Append(Ui.Label(_l.Format("studio.playlists.addProgress", job.ProgressArgs), dim: true));
        }
        if (job.IsFailed) _playlistJob.Append(Ui.Label(_l.Format("studio.playlists.errorRef", job.Job.Id), dim: true));
        var actions = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        if (job.IsFailed || job.ReadFailed)
        {
            var retry = Ui.Button(_l["studio.playlists.retry"], () => _ = job.RetryAsync());
            retry.SetSensitive(!job.IsRetrying);
            actions.Append(retry);
        }
        if (!job.IsRunning) actions.Append(Ui.Button(_l["common.close"], () => _vm.DismissPlaylistJob(), "flat"));
        if (actions.GetFirstChild() != null) _playlistJob.Append(actions);
    }
}
