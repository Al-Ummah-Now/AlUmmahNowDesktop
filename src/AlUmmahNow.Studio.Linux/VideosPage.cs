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
    private readonly Gtk.FlowBox _pills = Gtk.FlowBox.New();
    private readonly List<(Gtk.ToggleButton Pill, StudioContentStatus? Status)> _pillButtons = new();
    private readonly Gtk.FlowBox _filters = Gtk.FlowBox.New();
    private readonly List<Gtk.DropDown> _filterBoxes = new();
    private readonly Gtk.Button _clear;
    private readonly Gtk.CheckButton _all;
    private readonly Gtk.Button _bulkEdit;
    private readonly Gtk.Button _captionTitles;
    private readonly Gtk.MenuButton _playlistButton;
    private readonly Gtk.Button _bulkSchedule;
    private readonly Gtk.Button _bulkDelete;
    private readonly Gtk.Button _selectMatching;
    private readonly Gtk.Label _limit = Ui.Label("", dim: true);
    private readonly Gtk.ToggleButton _hasSuggestion = Gtk.ToggleButton.New();
    private readonly Gtk.Button _selectSuggestions;
    private readonly Gtk.Button _reprocessAll;
    private readonly Gtk.Button _scanReupload;

    /// <summary>"Upload again": the window opens the Upload page.</summary>
    public Action? OpenUpload { get; set; }

    /// <summary>"Edit video timeline" from Video Edit: switches to Timeline and loads the video's server project.</summary>
    public Action<StudioVideo>? OpenTimeline { get; set; }
    private bool _renderingPills;
    private bool _syncingSearch;
    private Gtk.Box? _deletedCard;

    /// <summary>The header's search: show this text in the search field and search for it.</summary>
    public void SearchFor(string text)
    {
        _search.SetText(text);
        _vm.Search.Submit(text);
    }

    public VideosPage(Localizer l, VideosViewModel vm, UploadsViewModel uploads, Gtk.Window window)
    {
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

        // Search and filter
        var top = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        // The visible label names the field (AT-SPI labelled-by), so no placeholder repeats it.
        _search.SetHexpand(true);
        _search.SetSearchDelay(0);
        top.Append(Ui.Labelled(l["studio.videos.search"], _search));
        _search.GetParent()!.SetHexpand(true);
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
        top.Append(_spinner);
        page.Append(top);

        // A pill per status with its count, as web Studio's, then Recently deleted; they wrap in a narrow window
        foreach (var flow in new[] { _pills, _filters })
        {
            flow.SetSelectionMode(Gtk.SelectionMode.None);
            flow.SetColumnSpacing(8);
            flow.SetRowSpacing(8);
            flow.SetMaxChildrenPerLine(12);
            flow.SetHomogeneous(false);
        }

        Ui.Named(_pills, l["studio.videos.statusLabel"]);
        foreach (var status in StudioContent.Statuses) AddPill(status);
        AddPill(null);
        page.Append(_pills);

        // Web's filters and sort, with web's names: "Visibility: All" until one is chosen
        var visibilities = new[] { StudioVisibilityFilter.All, StudioVisibilityFilter.Public, StudioVisibilityFilter.Private };
        AddFilter("visibility", new[] { l.Format("studio.videos.filters.any", l["studio.videos.filters.visibility"]), l["studio.videos.filters.public"], l["studio.videos.filters.private"] },
            i => _vm.Visibility = visibilities[i]);
        var types = new[] { StudioTypeFilter.All, StudioTypeFilter.Videos, StudioTypeFilter.Shorts };
        AddFilter("type", new[] { l.Format("studio.videos.filters.any", l["studio.videos.filters.type"]), l["studio.videos.filters.videos"], l["studio.videos.filters.shorts"] },
            i => _vm.Type = types[i]);
        var durations = new[] { StudioDurationFilter.All, StudioDurationFilter.Short, StudioDurationFilter.Medium, StudioDurationFilter.Long };
        AddFilter("duration", new[]
            {
                l.Format("studio.videos.filters.any", l["studio.videos.filters.duration"]),
                l.Format("studio.videos.filters.short", StudioContent.MediumMinutes),
                l.Format("studio.videos.filters.medium", StudioContent.MediumMinutes, StudioContent.LongMinutes),
                l.Format("studio.videos.filters.long", StudioContent.LongMinutes),
            },
            i => _vm.Duration = durations[i]);
        var categories = new[] { (string?)null }.Concat(StudioCatalog.Categories).ToList();
        AddFilter("category", categories.Select(c => c == null ? l.Format("studio.videos.filters.any", l["studio.videos.filters.category"]) : l["studio.category." + c]).ToArray(),
            i => _vm.CategoryFilter = categories[i]);
        var languages = new[] { (string?)null }.Concat(StudioCatalog.Languages).ToList();
        AddFilter("language", languages.Select(c => c == null ? l.Format("studio.videos.filters.any", l["studio.videos.filters.language"]) : l["studio.language." + c]).ToArray(),
            i => _vm.LanguageFilter = languages[i]);
        var sorts = new[] { StudioSort.Newest, StudioSort.Oldest, StudioSort.Views, StudioSort.Title };
        AddFilter("sort", sorts.Select(o => l["studio.videos.filters." + o.ToString().ToLowerInvariant()]).ToArray(), i => _vm.Sort = sorts[i]);
        _clear = Ui.Button(l["studio.videos.filters.clear"], () =>
        {
            _vm.ClearFilters();
            // The sort stays, as web's "Clear filters" leaves it
            foreach (var box in _filterBoxes.Take(5)) box.SetSelected(0);
        }, "flat");
        _filters.Append(_clear);
        _hasSuggestion.SetLabel(l["studio.captionTitles.filter"]);
        _hasSuggestion.OnToggled += (_, _) =>
        {
            if (_vm.TitleSuggestionFilter != _hasSuggestion.GetActive()) _vm.TitleSuggestionFilter = _hasSuggestion.GetActive();
        };
        _filters.Append(_hasSuggestion);
        _selectSuggestions = Ui.Button(l["studio.captionTitles.select"], () => _ = _vm.SelectAllWithSuggestionsAsync());
        _filters.Append(_selectSuggestions);
        Ui.Named(_filters, l["studio.videos.filters.label"]);
        page.Append(_filters);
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
        _bulkEdit = Ui.Button(l["studio.videos.bulk.edit"], BulkEdit);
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
                case nameof(VideosViewModel.TitleSuggestionFilter): _hasSuggestion.SetActive(_vm.TitleSuggestionFilter); break;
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
                    RenderPills();
                    break;
                case nameof(VideosViewModel.ShowingDeleted):
                    RenderPills();
                    RenderMode();
                    break;
                case nameof(VideosViewModel.IsFiltered): _clear.SetVisible(_vm.IsFiltered && !_vm.ShowingDeleted); break;
                case nameof(VideosViewModel.ErrorKey):
                    _error.SetText(_vm.ErrorKey is { } k ? _l[k] : "");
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
        RenderPills();
        RenderMode();
    }

    public Gtk.Widget Root => _toasts;

    private void AddPill(StudioContentStatus? status)
    {
        var pill = Gtk.ToggleButton.New();
        pill.SetName("Status_" + (status is { } s ? StudioContent.Wire(s) : "deleted"));
        pill.OnToggled += (_, _) =>
        {
            if (_renderingPills) return;
            if (status is { } chosen) _vm.ShowStatus(chosen);
            else _vm.ShowDeleted();
            RenderPills();
        };
        _pillButtons.Add((pill, status));
        _pills.Append(pill);
    }

    /// <summary>"Published (64)": web's name and the count from the summary (Arabic digits, never grouped); the chosen one is pressed.</summary>
    private void RenderPills()
    {
        _renderingPills = true;
        try
        {
            foreach (var (pill, status) in _pillButtons)
            {
                string text;
                if (status is { } s)
                {
                    var name = _l["studio.videos.statuses." + StudioContent.Wire(s)];
                    text = _vm.CountOf(s) is { } n ? _l.Format("studio.videos.statusCount", name, n) : name;
                    pill.SetActive(!_vm.ShowingDeleted && _vm.Status == s);
                }
                else
                {
                    text = _l["studio.videos.statuses.deleted"];
                    pill.SetActive(_vm.ShowingDeleted);
                    // The FlowBox wraps each child in a FlowBoxChild: hiding that keeps no gap
                    (pill.GetParent() ?? pill).SetVisible(_vm.CanSeeDeleted);
                }

                pill.SetLabel(text);
                Ui.Named(pill, text);
            }
        }
        finally
        {
            _renderingPills = false;
        }
    }

    /// <summary>The list and its filters, or Recently deleted.</summary>
    private void RenderMode()
    {
        var list = !_vm.ShowingDeleted;
        _filters.SetVisible(list);
        _clear.SetVisible(list && _vm.IsFiltered);
        _all.SetVisible(list);
        _list.SetVisible(list && _vm.Items.Count > 0);
        _deletedCard?.SetVisible(_vm.ShowingDeleted);
        _more.SetVisible(list && _vm.HasMore);
        RenderEmpty();
        RenderSelection();
    }

    private void AddFilter(string name, string[] options, Action<int> chosen)
    {
        var box = Gtk.DropDown.NewFromStrings(options);
        Ui.Named(box, _l["studio.videos.filters." + name]);
        box.OnNotify += (_, e) =>
        {
            if (e.Pspec.GetName() == "selected") chosen((int)Math.Min(box.GetSelected(), (uint)(options.Length - 1)));
        };
        _filterBoxes.Add(box);
        _filters.Append(box);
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
            box.Append(Gtk.Image.NewFromIconName(s.Kind == SuggestionKind.Query ? "document-open-recent-symbolic" : "video-x-generic-symbolic"));
            var label = Ui.Label(s.Text);
            label.SetHexpand(true);
            box.Append(label);
            if (empty)
            {
                var remove = Gtk.Button.NewWithLabel(_l["studio.upload.remove"]);
                remove.AddCssClass("flat");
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
        _suggestionCount.SetText(!empty && items.Count > 0 ? _l.Format("studio.videos.suggestions", items.Count) : "");
        _suggestionCount.SetVisible(!empty && items.Count > 0);
    }

    private void RenderLoading()
    {
        if (_vm.IsLoading) _spinner.Start();
        else _spinner.Stop();
        _spinner.SetVisible(_vm.IsLoading);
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
        _hasSuggestion.SetVisible(_vm.Can("video.edit"));
        _selectSuggestions.SetVisible(_vm.Can("video.edit"));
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
        var (pillKey, tone) = VideoBadge.Of(v);
        var pill = Gtk.Label.New(_l[pillKey]);
        pill.AddCssClass("pill-tag");
        pill.AddCssClass(tone switch { VideoBadge.Tone.Bad => "bad", VideoBadge.Tone.Busy => "busy", VideoBadge.Tone.Public => "good", _ => "quiet" });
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
        label.SetWrapMode(Pango.WrapMode.WordChar);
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
            var edit = Ui.Button(_l["studio.videos.edit"], () => _ = EditAsync(v), "flat");
            Ui.Named(edit, _l.Format("studio.videos.editOne", title));
            footer.Append(edit);
        }

        if (actions.Contains(RowAction.Delete) || actions.Count == 0)
        {
            var delete = Ui.Button(_l["studio.videos.delete"], () => _ = DeleteAsync(new[] { v.Id }), "flat");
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
            text.Append(Ui.Label(d.Title));
            text.Append(Ui.Label(DeletedMeta(d), dim: true));
            row.Append(text);
            if (d.CanRestore)
            {
                var restore = Ui.Button(_l["studio.videos.restore"], () => _ = _vm.RestoreAsync(d.Id));
                Ui.Named(restore, _l.Format("studio.videos.restoreOne", d.Title));
                row.Append(restore);
                row.Append(Ui.Button(_l["studio.videos.deleteNow"], async () =>
                {
                    if (await Confirm.AskAsync(_window, _l.Format("studio.videos.deleteNowTitle", Localizer.Isolate(d.Title)), _l["studio.videos.deleteNowBody"], _l["studio.videos.deleteNow"], _l["common.cancel"]))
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
            ? _l.Format("studio.videos.deleteTitleOne", Localizer.Isolate(_vm.Items.FirstOrDefault(v => v.Id == ids[0])?.Title ?? ""))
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
        _ = editVm.LoadAsync();
    }

    private void CloseEditor()
    {
        if (Editor == null) return;
        _editVm?.Dispose();
        _editVm = null;
        Editor = null;
        _toasts.SetChild(_scroll);
    }

    private async Task QuickEditAsync(StudioVideo v)
    {
        var edit = new VideoEdit(v);
        var form = Ui.Form();
        var title = Gtk.Entry.New();
        title.SetText(edit.Title);
        Ui.FormRow(form, _l["studio.upload.titlePattern"], title);
        var description = Gtk.TextView.New();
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
        var tags = Gtk.Entry.New();
        tags.SetText(edit.Tags);
        Ui.FormRow(form, _l["studio.upload.tags"], tags);

        if (!await Ask(_l["studio.videos.editTitle"], form, _l["studio.videos.save"])) return;
        edit.Title = title.GetText();
        var buffer = description.GetBuffer();
        buffer.GetBounds(out var s, out var e);
        edit.Description = buffer.GetText(s, e, false);
        edit.Category = categories[(int)category.GetSelected()];
        edit.Language = languages[(int)language.GetSelected()];
        edit.IsPublic = visibility.GetSelected() == 1;
        edit.Tags = tags.GetText();
        if (edit.Problem is { } p)
        {
            _toasts.AddToast(Adw.Toast.New(_l[p]));
            return;
        }

        await _vm.SaveAsync(v.Id, edit.ChangesFrom());
    }

    /// <summary>"Edit selected": web Studio's bulk edit panel; the list re-reads when it closes.</summary>
    private void BulkEdit()
    {
        if (_vm.CreateBulkEdit(_l.Language) is not { } bulk) return;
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
                    var title = Ui.Label(match.Video.TitleFor(_l.Language));
                    title.SetWrap(true);
                    text.Append(title);
                    var file = Ui.Label(_l.Format("studio.videos.reupload.file", Localizer.Isolate(System.IO.Path.GetFileName(match.FilePath)),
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
            var summary = Ui.Label(_l.Format("studio.videos.reupload.summary", review.FoundCount, review.Result.VideoCount, Localizer.IsolateLtr(folder)));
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
                    var missing = Ui.Label(v.TitleFor(_l.Language), dim: true);
                    missing.SetWrap(true);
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
        scroll.SetMinContentWidth(420);
        scroll.SetChild(body);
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
        if (queued == 0) return;
        _vm.Notify(new NoticePart("studio.videos.reupload.queued", queued));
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
                    Gdk.Display.GetDefault()?.GetClipboard().SetText(link);
                    _vm.Notify(new NoticePart("studio.videos.done.copied"));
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
                var text = Gtk.TextView.New();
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
        button.SetIconName("view-more-symbolic");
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
    private Task<bool> Ask(string heading, Gtk.Widget form, string action)
    {
        var done = new TaskCompletionSource<bool>();
        var dialog = Adw.AlertDialog.New(heading, null);
        dialog.SetExtraChild(form);
        dialog.AddResponse("cancel", _l["common.cancel"]);
        dialog.AddResponse("ok", action);
        dialog.SetResponseAppearance("ok", Adw.ResponseAppearance.Suggested);
        dialog.SetCloseResponse("cancel");
        dialog.OnResponse += (_, a) => done.TrySetResult(a.Response == "ok");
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
