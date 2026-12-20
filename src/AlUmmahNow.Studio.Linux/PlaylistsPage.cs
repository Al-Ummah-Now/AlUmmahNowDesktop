using System.ComponentModel;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Playlists;
using AlUmmahNow.Studio.Shell;

namespace AlUmmahNow.Studio.Linux;

/// <summary>
/// Studio → Playlists, as the web's Manage Playlists, New playlist and playlist editor: search, Show more, Edit,
/// View and Delete; names and descriptions in English and Arabic, visibility, order, cover, and the videos with
/// move up / down, remove and Add videos. A queued add shows its progress, its failure and Retry.
/// </summary>
public sealed class PlaylistsPage
{
    private readonly Localizer _l;
    private readonly PlaylistsViewModel _vm;
    private readonly Gtk.Window _window;
    private readonly string _shortLinkHost;
    private readonly Action<string> _open;
    private readonly Gtk.Stack _stack = Gtk.Stack.New();
    private readonly Gtk.SearchEntry _search = Gtk.SearchEntry.New();
    private readonly Gtk.Box _list = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
    private readonly Gtk.Label _status = Ui.Label("", dim: true);
    private readonly Gtk.Label _error = Ui.Label("");
    private readonly Gtk.Button _retryList;
    private readonly Gtk.Button _more;
    private readonly Gtk.Label _moreFailed = Ui.Label("");
    private readonly Gtk.Box _editorHost = Gtk.Box.New(Gtk.Orientation.Vertical, 0);
    private readonly Gtk.Box _suggestedHost = Gtk.Box.New(Gtk.Orientation.Vertical, 0);
    private readonly Gtk.Box _banner = Gtk.Box.New(Gtk.Orientation.Horizontal, 10);
    private readonly Gtk.Label _bannerText = Ui.Label("");
    private SuggestedPlaylistsViewModel? _suggestedVm;
    private PlaylistEditorViewModel? _editor;
    private EditorView? _editorView;

    public PlaylistsPage(Localizer l, PlaylistsViewModel vm, Gtk.Window window, string shortLinkHost, Action<string> open)
    {
        _l = l;
        _vm = vm;
        _window = window;
        _shortLinkHost = shortLinkHost;
        _open = open;
        _vm.Confirm = ConfirmKeys.For(window, l);
        _vm.Language = () => l.Language;
        Root = _stack;

        var scroll = Gtk.ScrolledWindow.New();
        var page = Ui.Page(12);
        scroll.SetChild(page);
        scroll.SetVexpand(true);

        var head = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        var titles = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
        titles.SetHexpand(true);
        var title = Ui.Label(l["studio.playlist.managePlaylists"]);
        title.AddCssClass("title-2");
        titles.Append(title);
        titles.Append(Ui.Label(l["studio.playlist.managePlaylistsDescription"], dim: true));
        head.Append(titles);
        var add = Ui.Button(l["studio.playlist.newPlaylist"], () => ShowEditor(_vm.New()), "suggested-action");
        add.SetValign(Gtk.Align.Center);
        head.Append(add);
        page.Append(head);

        // Suggested playlists (wiki AUN-PLAYLIST-SUGGEST): "3 suggested playlists" with Review when open ones exist.
        _banner.AddCssClass("pls-banner");
        var spark = Gtk.Image.NewFromIconName("aun-starred-symbolic");
        spark.SetPixelSize(16);
        spark.SetValign(Gtk.Align.Center);
        _banner.Append(spark);
        _bannerText.AddCssClass("heading");
        _bannerText.SetHexpand(true);
        _bannerText.SetValign(Gtk.Align.Center);
        _banner.Append(_bannerText);
        var review = Ui.Button(l["playlistSuggest.review"], () => _vm.OpenSuggested());
        review.SetValign(Gtk.Align.Center);
        _banner.Append(review);
        page.Append(_banner);

        _search.SetPlaceholderText(l["studio.playlist.searchYourPlaylists"]);
        Ui.Say(_search, l["studio.playlist.searchYourPlaylists"]);
        _search.OnSearchChanged += (_, _) => _vm.Search = _search.GetText();
        page.Append(_search);

        page.Append(_status);
        _error.AddCssClass("error");
        page.Append(_error);
        _retryList = Ui.Button(l["studio.playlists.tryAgain"], () => _ = _vm.LoadAsync());
        _retryList.SetHalign(Gtk.Align.Start);
        page.Append(_retryList);
        page.Append(_list);
        _moreFailed.AddCssClass("error");
        page.Append(_moreFailed);
        _more = Ui.Button(l["studio.playlist.showMorePlaylists"], () => _ = _vm.LoadAsync(more: true));
        _more.SetHalign(Gtk.Align.Center);
        page.Append(_more);

        _stack.AddNamed(scroll, "list");
        _stack.AddNamed(_editorHost, "editor");
        _stack.AddNamed(_suggestedHost, "suggested");

        _vm.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(PlaylistsViewModel.Editor):
                    if (_vm.Editor == null && _vm.Suggested == null) ShowList();
                    else if (_vm.Editor != null && _vm.Editor != _editor) ShowEditor(_vm.Editor);
                    break;
                case nameof(PlaylistsViewModel.Suggested):
                    if (_vm.Suggested == null) { if (_vm.Editor == null) ShowList(); }
                    else if (_vm.Suggested != _suggestedVm) ShowSuggested(_vm.Suggested);
                    break;
                default:
                    Render();
                    break;
            }
        };
        Render();
    }

    public Gtk.Widget Root { get; }

    /// <summary>The editor on screen, for the review scenes.</summary>
    public EditorView? Editor => _editorView;

    private void ShowSuggested(SuggestedPlaylistsViewModel suggested)
    {
        _suggestedVm = suggested;
        _editor = null;
        _editorView = null;
        Ui.Clear(_editorHost);
        Ui.Clear(_suggestedHost);
        _suggestedHost.Append(new SuggestedPlaylistsView(_l, suggested, _window, () => _vm.CloseSuggested(), p => _ = _vm.OpenCreatedAsync(p)).Root);
        _stack.SetVisibleChildName("suggested");
    }

    private void ShowList()
    {
        _suggestedVm = null;
        Ui.Clear(_suggestedHost);
        _editor = null;
        _editorView = null;
        Ui.Clear(_editorHost);
        _stack.SetVisibleChildName("list");
        Render();
    }

    private void ShowEditor(PlaylistEditorViewModel? editor)
    {
        if (editor == null) return;
        _suggestedVm = null;
        Ui.Clear(_suggestedHost);
        _editor = editor;
        Ui.Clear(_editorHost);
        _editorView = new EditorView(_l, editor, () => _vm.CloseEditor(), _shortLinkHost, _open);
        _editorHost.Append(_editorView.Root);
        _stack.SetVisibleChildName("editor");
    }

    private void Render()
    {
        _banner.SetVisible(_vm.ShowSuggestionBanner);
        _bannerText.SetText(_vm.SuggestionCount == 1 ? _l["playlistSuggest.banner.one"] : _l.Format("playlistSuggest.banner.other", _vm.SuggestionCount));
        Ui.Status(_status, _vm.IsLoading ? _l["studio.playlists.loadingPlaylists"] : _vm.IsEmpty ? _l[_vm.EmptyKey] : null);
        Ui.Status(_error, _vm.LoadFailed ? _l["studio.playlist.loadFailed"] : _vm.ErrorKey is { } key ? _l[key] : null);
        _retryList.SetVisible(_vm.LoadFailed);
        Ui.Status(_moreFailed, _vm.MoreFailed ? _l["studio.playlist.morePlaylistsFailed"] : null);
        _more.SetVisible(_vm.Cursor != null && !_vm.IsLoading);
        _more.SetSensitive(!_vm.IsLoadingMore);
        _more.SetLabel(_vm.IsLoadingMore ? _l["studio.playlists.loadingMore"] : _l["studio.playlist.showMorePlaylists"]);
        Ui.Clear(_list);
        foreach (var p in _vm.Items) _list.Append(Row(p));
    }

    // The list's thumbnails, kept across renders: typing in the search never downloads them again.
    private readonly Dictionary<string, Gtk.Widget> _listThumbs = new();

    private Gtk.Widget ListThumb(string? url)
    {
        if (url is not { Length: > 0 }) return Ui.Thumbnail(null, 128, 72);
        if (_listThumbs.TryGetValue(url, out var thumb))
        {
            if (thumb.GetParent() is Gtk.Box parent) parent.Remove(thumb);
            return thumb;
        }
        return _listThumbs[url] = Ui.Thumbnail(url, 128, 72);
    }

    private Gtk.Widget Row(StudioPlaylistInfo p)
    {
        var title = p.TitleIn(_l.Language);
        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 14);
        row.Append(ListThumb(p.ThumbnailUrl));
        var text = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
        text.SetHexpand(true);
        text.SetValign(Gtk.Align.Center);
        var name = Ui.Label(title);
        name.AddCssClass("heading");
        text.Append(name);
        text.Append(Ui.Label(_l.Join(Count(_l, p.VideosCount), _l[VisibilityKey(p.Visibility)]), dim: true));
        text.Append(Ui.Label(SortSummary(_l, p.Sort), dim: true));
        row.Append(text);

        var actions = Gtk.Box.New(Gtk.Orientation.Horizontal, 6);
        actions.SetValign(Gtk.Align.Center);
        actions.Append(Ui.Named(Ui.Button(_l["studio.playlist.editPlaylist"], () => _ = _vm.EditAsync(p)), _l["studio.playlist.editPlaylist"] + ": " + title));
        if (ShortLinks.Playlist(p.Id, _shortLinkHost, _l.Language) is { } link)
        {
            actions.Append(Ui.Named(Ui.Button(_l["studio.playlist.viewPlaylist"], () => _open(link), "flat"), _l["studio.playlist.viewPlaylist"]));
        }
        if (StudioShareLinks.Playlist(p, _shortLinkHost, _l.Language) is { } share)
        {
            actions.Append(Ui.ShareButton(_l, () => share, _l.Format("studio.share.named", title)));
        }
        var delete = Ui.Button(_l["studio.playlists.delete"], () => _ = _vm.DeleteAsync(p), "destructive-action");
        delete.SetSensitive(_vm.DeletingId != p.Id);
        actions.Append(Ui.Named(delete, _l["studio.playlist.deletePlaylist"] + ": " + title));
        row.Append(actions);
        return Ui.Card(row);
    }

    internal static string Count(Localizer l, int n) => n == 1 ? l["studio.playlists.countOne"] : l.Format("studio.playlists.countOther", n);

    internal static string VisibilityKey(PlaylistVisibility v) => v switch
    {
        PlaylistVisibility.Private => "studio.playlist.privateLabel",
        PlaylistVisibility.Unlisted => "studio.playlist.unlistedLabel",
        _ => "studio.playlist.publicLabel",
    };

    internal static string FieldKey(PlaylistSortField f) => "studio.playlists.sort" + f;

    /// <summary>The direction's words for a field: oldest / newest, A to Z, fewest / most views, shortest / longest.</summary>
    internal static string DirectionKey(PlaylistSortField f, PlaylistSortDirection d) => (f, d) switch
    {
        (PlaylistSortField.Title, PlaylistSortDirection.Asc) => "studio.playlists.dirAZ",
        (PlaylistSortField.Title, _) => "studio.playlists.dirZA",
        (PlaylistSortField.Views, PlaylistSortDirection.Asc) => "studio.playlists.dirFewest",
        (PlaylistSortField.Views, _) => "studio.playlists.dirMost",
        (PlaylistSortField.Duration, PlaylistSortDirection.Asc) => "studio.playlists.dirShortest",
        (PlaylistSortField.Duration, _) => "studio.playlists.dirLongest",
        (_, PlaylistSortDirection.Asc) => "studio.playlists.dirOldest",
        _ => "studio.playlists.dirNewest",
    };

    internal static string SortSummary(Localizer l, PlaylistSort s) =>
        s.Mode == PlaylistSortMode.Manual ? l["studio.playlists.sortManual"] : l.Join(l[FieldKey(s.Field)], l[DirectionKey(s.Field, s.Direction)]);

#if DEMO_HOOKS
    /// <summary>Review scenes: playlists, playlists-edit, playlists-new, playlists-picker, playlists-job.</summary>
    public async Task<bool> RunSceneAsync(string scene, AlUmmahNow.Studio.Demo.DemoStudioPlaylists? demo)
    {
        if (AlUmmahNow.Studio.Demo.PlaylistSuggestScenes.Is(scene)) return await AlUmmahNow.Studio.Demo.PlaylistSuggestScenes.RunAsync(_vm, scene);
        await _vm.LoadAsync();
        if (scene == "playlists") return _vm.Items.Count > 0;
        if (scene == "playlists-new")
        {
            var created = _vm.New();
            if (created == null) return false;
            created.NameEn = "Ramadan nights";
            created.NameAr = "ليالي رمضان";
            created.OpenPicker();
            await created.LoadPickerAsync();
            foreach (var v in created.PickerVideos.Take(3)) created.TogglePick(v.Id);
            return created.Picked.Count == 3;
        }
        if (_vm.Items.FirstOrDefault() is not { } first) return false;
        await _vm.EditAsync(first);
        if (_vm.Editor is not { } editor) return false;
        if (scene == "playlists-picker-suggested")
        {
            editor.OpenPicker();
            await editor.LoadPickerAsync();
            await editor.LoadSuggestedVideosAsync();
            if (editor.SuggestedVideos.FirstOrDefault() is { } suggested) editor.ToggleSuggested(suggested.Video.Id);
            await Task.Delay(600);
            _editorView?.RevealSuggested();
            await Task.Delay(400);
            return editor.SuggestedVideos.Count >= 2 && editor.Picked.Count == 1;
        }
        if (scene == "playlists-picker")
        {
            editor.OpenPicker();
            await editor.LoadPickerAsync();
            foreach (var v in editor.PickerVideos.Where(v => !editor.InPlaylist(v.Id)).Take(2)) editor.TogglePick(v.Id);
            await Task.Delay(600);
            _editorView?.RevealPicker();
            await Task.Delay(400);
            return editor.Picked.Count == 2;
        }
        if (scene == "playlists-job" && demo != null)
        {
            demo.QueueNextAdd = true;
            demo.FailJobs = true;
            editor.OpenPicker();
            await editor.LoadPickerAsync();
            foreach (var v in editor.PickerVideos.Where(v => !editor.InPlaylist(v.Id))) editor.TogglePick(v.Id);
            await editor.AddPickedAsync();
            if (editor.Job is not { } job) return false;
            await job.FollowAsync();
            return job.IsFailed;
        }
        if (scene == "playlists-duplicates")
        {
            var dup = await editor.OpenDuplicatesAsync();
            return dup != null && dup.Groups.Count > 0;
        }
        return editor.Items.Count > 0;
    }
#endif

    /// <summary>One playlist: details, order, cover and videos (or a new playlist's form).</summary>
    public sealed class EditorView
    {
        private readonly Localizer _l;
        private readonly PlaylistEditorViewModel _vm;
        private readonly string _shortLinkHost;
        private readonly Action<string> _open;
        private readonly Gtk.Label _title = Ui.Label("");
        private readonly Gtk.Label _count = Ui.Label("", dim: true);
        private readonly Gtk.Button _view;
        private readonly Gtk.Button _share;
        private readonly Gtk.Label _notice = Ui.Label("");
        private readonly Gtk.Box _job = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
        private readonly Gtk.Entry _nameEn = Gtk.Entry.New();
        private readonly Gtk.Entry _nameAr = Gtk.Entry.New();
        private readonly Gtk.TextView _descEn = Gtk.TextView.New();
        private readonly Gtk.TextView _descAr = Gtk.TextView.New();
        private readonly Gtk.DropDown _visibility;
        private readonly Gtk.Label _visibilityHelp = Ui.Label("", dim: true);
        private readonly Gtk.ToggleButton _manual;
        private readonly Gtk.ToggleButton _auto;
        private readonly Gtk.Label _sortHelp = Ui.Label("", dim: true);
        private readonly Gtk.DropDown _field;
        private readonly Gtk.DropDown _direction;
        private readonly Gtk.Box _autoRow = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        private readonly Gtk.Box _coverBox = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
        private readonly Gtk.Button _save;
        private readonly Gtk.Box _videosCard = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        private readonly Gtk.Label _videosHeading = Ui.Heading("");
        private readonly Gtk.Button _findDuplicates;
        private readonly Gtk.Button _addVideos;
        private readonly Gtk.Box _duplicatesHost = Gtk.Box.New(Gtk.Orientation.Vertical, 0);
        private readonly Gtk.Box _items = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
        private readonly Gtk.Label _itemsStatus = Ui.Label("", dim: true);
        private readonly Gtk.Button _itemsRetry;
        private readonly Gtk.Button _itemsMore;
        private readonly Gtk.Box _picker = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        private readonly Gtk.SearchEntry _pickerSearch = Gtk.SearchEntry.New();
        private readonly Gtk.DropDown _format;
        private readonly Gtk.Box _pickerList = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
        private readonly Gtk.Label _pickerStatus = Ui.Label("", dim: true);
        private Gtk.Button _pickerRetry = null!;
        private readonly Gtk.Label _picked = Ui.Label("", dim: true);
        private readonly Gtk.Button _pickerMore;
        private readonly Gtk.Button _addPicked;
        private readonly Gtk.Box _suggested = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
        private readonly Gtk.ScrolledWindow _scroll;
        private readonly Gtk.Box _page;
        private readonly Gtk.Box _suggestedRows = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
        private readonly Dictionary<string, Gtk.CheckButton> _suggestedChecks = new();
        private bool _syncing;

        private static readonly PlaylistVisibility[] Visibilities = { PlaylistVisibility.Public, PlaylistVisibility.Unlisted, PlaylistVisibility.Private };
        private static readonly string[] Formats = { "all", "videos", "shorts" };

        public EditorView(Localizer l, PlaylistEditorViewModel vm, Action back, string shortLinkHost, Action<string> open)
        {
            _l = l;
            _vm = vm;
            _shortLinkHost = shortLinkHost;
            _open = open;
            var scroll = Gtk.ScrolledWindow.New();
            scroll.SetVexpand(true);
            var page = Ui.Page(12);
            scroll.SetChild(page);
            Root = scroll;
            _scroll = scroll;
            _page = page;

            var backButton = Ui.Button(l["studio.playlists.allPlaylists"], back, "flat");
            backButton.SetHalign(Gtk.Align.Start);
            page.Append(backButton);
            var head = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
            var titles = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
            titles.SetHexpand(true);
            _title.AddCssClass("title-2");
            titles.Append(_title);
            titles.Append(_count);
            head.Append(titles);
            _findDuplicates = Ui.Button(l["duplicates.findDuplicates"], () => _ = _vm.OpenDuplicatesAsync());
            _findDuplicates.SetValign(Gtk.Align.Center);
            Ui.SayButton(_findDuplicates, l["duplicates.findDuplicates"]);
            head.Append(_findDuplicates);
            _view = Ui.Button(l["studio.playlist.viewPlaylist"], () =>
            {
                if (_vm.Playlist is { } p && ShortLinks.Playlist(p.Id, _shortLinkHost, _l.Language) is { } link) _open(link);
            });
            _view.SetValign(Gtk.Align.Center);
            head.Append(_view);
            // The saved playlist's visibility decides, not the unsaved form: a private list has nothing to share.
            _share = Ui.ShareButton(l, () => _vm.Playlist is { } p ? StudioShareLinks.Playlist(p, _shortLinkHost, _l.Language) : null);
            _share.SetValign(Gtk.Align.Center);
            head.Append(_share);
            page.Append(head);

            _notice.SetWrap(true);
            page.Append(_notice);
            _job.AddCssClass("card");
            _job.AddCssClass("aun-pad");
            page.Append(_job);
            page.Append(_duplicatesHost);

            // Details: names, descriptions, visibility, order, cover.
            var details = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
            details.Append(Ui.Heading(l["studio.playlists.details"]));
            var form = Ui.Form();
            _nameEn.SetMaxLength(StudioPlaylists.MaxTitle);
            _nameEn.SetPlaceholderText(l["studio.playlists.namePlaceholderEnglish"]);
            _nameEn.OnChanged += (_, _) => { if (!_syncing) _vm.NameEn = _nameEn.GetText(); };
            Ui.FormRow(form, l["studio.playlists.nameEnglish"], _nameEn);
            _nameAr.SetMaxLength(StudioPlaylists.MaxTitle);
            _nameAr.SetPlaceholderText(l["studio.playlists.namePlaceholderArabic"]);
            _nameAr.OnChanged += (_, _) => { if (!_syncing) _vm.NameAr = _nameAr.GetText(); };
            Ui.SetTextDirection(_nameAr, rtl: true);
            Ui.FormRow(form, l["studio.playlists.nameArabic"], _nameAr);
            Ui.FormRow(form, l["studio.playlists.descriptionEnglish"], Text(_descEn, v => _vm.DescriptionEn = v, rtl: false), top: true);
            Ui.FormRow(form, l["studio.playlists.descriptionArabic"], Text(_descAr, v => _vm.DescriptionAr = v, rtl: true), top: true);
            _visibility = Gtk.DropDown.NewFromStrings(Visibilities.Select(v => l[VisibilityKey(v)]).ToArray());
            _visibility.OnNotify += (_, e) =>
            {
                if (_syncing || e.Pspec.GetName() != "selected") return;
                _vm.Visibility = Visibilities[(int)_visibility.GetSelected()];
            };
            Ui.FormRow(form, l["studio.playlist.visibilityLabel"], _visibility);
            details.Append(form);
            details.Append(_visibilityHelp);
            details.Append(Ui.Label(l["studio.playlists.nameOneLanguage"], dim: true));

            details.Append(Ui.Heading(l["studio.playlists.sortLabel"]));
            var modes = Gtk.Box.New(Gtk.Orientation.Horizontal, 0);
            modes.AddCssClass("linked");
            _manual = Gtk.ToggleButton.NewWithLabel(l["studio.playlists.sortManual"]);
            _auto = Gtk.ToggleButton.NewWithLabel(l["studio.playlists.sortAuto"]);
            _auto.SetGroup(_manual);
            _manual.OnToggled += (_, _) => { if (!_syncing && _manual.GetActive()) _ = SetSort(PlaylistSortMode.Manual); };
            _auto.OnToggled += (_, _) => { if (!_syncing && _auto.GetActive()) _ = SetSort(PlaylistSortMode.Auto); };
            modes.Append(_manual);
            modes.Append(_auto);
            modes.SetHalign(Gtk.Align.Start);
            details.Append(modes);
            details.Append(_sortHelp);
            _field = Gtk.DropDown.NewFromStrings(StudioPlaylists.Fields.Select(f => l[FieldKey(f)]).ToArray());
            _field.OnNotify += (sender, e) =>
            {
                if (_syncing || e.Pspec.GetName() != "selected") return;
                var field = StudioPlaylists.Fields[(int)_field.GetSelected()];
                // Each field starts with its natural order: newest, A to Z, most views, longest.
                var direction = field == PlaylistSortField.Title ? PlaylistSortDirection.Asc : PlaylistSortDirection.Desc;
                _ = _vm.SetSortAsync(PlaylistSortMode.Auto, field, direction);
            };
            _direction = Gtk.DropDown.NewFromStrings(new[] { "", "" });
            _direction.OnNotify += (sender, e) =>
            {
                if (_syncing || e.Pspec.GetName() != "selected") return;
                _ = _vm.SetSortAsync(PlaylistSortMode.Auto, _vm.SortField, _direction.GetSelected() == 0 ? PlaylistSortDirection.Asc : PlaylistSortDirection.Desc);
            };
            _autoRow.Append(Ui.LabelledAbove(l["studio.playlists.sortFieldLabel"], _field));
            _autoRow.Append(Ui.LabelledAbove(l["studio.playlists.sortDirectionLabel"], _direction));
            details.Append(_autoRow);

            details.Append(Ui.Heading(l["studio.playlists.coverLabel"]));
            details.Append(Ui.Label(l["studio.playlists.coverHelp"], dim: true));
            details.Append(_coverBox);

            _save = Ui.Button("", () => _ = _vm.SaveAsync(), "suggested-action");
            _save.SetHalign(Gtk.Align.End);
            page.Append(Ui.Card(details, _save));

            // Videos.
            var videosHead = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
            _videosHeading.SetHexpand(true);
            videosHead.Append(_videosHeading);
            _addVideos = Ui.Button(l["studio.playlists.addVideos"], () => _vm.OpenPicker());
            videosHead.Append(_addVideos);
            _videosCard.Append(videosHead);
            _videosCard.Append(_itemsStatus);
            _itemsRetry = Ui.Button(l["studio.playlists.tryAgain"], () => _ = _vm.LoadAsync());
            _itemsRetry.SetHalign(Gtk.Align.Start);
            _videosCard.Append(_itemsRetry);
            _videosCard.Append(_items);
            _itemsMore = Ui.Button(l["studio.playlist.loadLater"], () => _ = _vm.LoadAsync(more: true));
            _itemsMore.SetHalign(Gtk.Align.Center);
            _videosCard.Append(_itemsMore);
            page.Append(Ui.Card(_videosCard));

            // The video picker (web VideoPicker).
            _picker.Append(Ui.Heading(l["studio.playlists.pickerTitle"]));
            _picker.Append(Ui.Label(l["studio.playlists.pickerHelp"], dim: true));
            // Suggested (wiki AUN-PLAYLIST-SUGGEST): rows in the picker's own style, under its help line.
            _suggested.AddCssClass("pls-suggested");
            var suggestedHead = Gtk.Box.New(Gtk.Orientation.Horizontal, 6);
            var spark = Gtk.Image.NewFromIconName("aun-starred-symbolic");
            spark.SetPixelSize(16);
            suggestedHead.Append(spark);
            suggestedHead.Append(Ui.Heading(l["playlistSuggest.pickerSuggested"]));
            _suggested.Append(suggestedHead);
            _suggested.Append(Ui.Label(l["playlistSuggest.pickerHelp"], dim: true));
            _suggested.Append(_suggestedRows);
            _suggested.SetVisible(false);
            _picker.Append(_suggested);
            var filters = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
            _pickerSearch.SetPlaceholderText(l["studio.playlists.searchLabel"]);
            Ui.Say(_pickerSearch, l["studio.playlists.searchLabel"]);
            _pickerSearch.SetHexpand(true);
            _pickerSearch.OnSearchChanged += (_, _) => _vm.PickerSearch = _pickerSearch.GetText();
            filters.Append(_pickerSearch);
            _format = Gtk.DropDown.NewFromStrings(new[] { l["studio.playlists.formatAll"], l["studio.playlists.formatVideos"], l["studio.playlists.formatShorts"] });
            _format.OnNotify += (_, e) => { if (e.Pspec.GetName() == "selected") _vm.PickerFormat = Formats[(int)_format.GetSelected()]; };
            filters.Append(Ui.Labelled(l["studio.playlists.formatLabel"], _format));
            _picker.Append(filters);
            var bulk = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
            bulk.Append(Ui.Button(l["studio.playlists.selectAllOnPage"], () => _vm.SelectAllOnPage(), "flat"));
            bulk.Append(Ui.Button(l["studio.playlists.clearSelection"], () => _vm.ClearPicked(), "flat"));
            _picked.SetHexpand(true);
            _picked.SetHalign(Gtk.Align.End);
            bulk.Append(_picked);
            _picker.Append(bulk);
            _picker.Append(_pickerStatus);
            _pickerRetry = Ui.Button(l["studio.playlists.tryAgain"], () => _ = _vm.LoadPickerAsync());
            _pickerRetry.SetHalign(Gtk.Align.Start);
            _pickerRetry.SetVisible(false);
            _picker.Append(_pickerRetry);
            _picker.Append(_pickerList);
            _pickerMore = Ui.Button(l["studio.playlist.loadLater"], () => _ = _vm.LoadPickerAsync(more: true));
            _pickerMore.SetHalign(Gtk.Align.Center);
            _picker.Append(_pickerMore);
            var pickerActions = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
            pickerActions.Append(Ui.Button(l["common.cancel"], () => _vm.ClosePicker()));
            _addPicked = Ui.Button("", () => _ = _vm.IsNew ? _vm.SaveAsync() : _vm.AddPickedAsync(), "suggested-action");
            pickerActions.Append(_addPicked);
            pickerActions.SetHalign(Gtk.Align.End);
            _picker.Append(pickerActions);
            page.Append(Ui.Card(_picker));

            _vm.PropertyChanged += OnChanged;
            Sync();
        }

        public Gtk.Widget Root { get; }

        private Gtk.Widget Text(Gtk.TextView view, Action<string> set, bool rtl)
        {
            view.SetWrapMode(Gtk.WrapMode.WordChar);
            view.SetAcceptsTab(false);
            view.SetSizeRequest(-1, 72);
            // Inner padding like the other Studio text areas, so the text does not touch the field's edge.
            view.SetTopMargin(6);
            view.SetBottomMargin(6);
            view.SetLeftMargin(8);
            view.SetRightMargin(8);
            view.AddCssClass("card");
            if (rtl) Ui.SetTextDirection(view, rtl: true);
            view.GetBuffer().OnChanged += (b, _) =>
            {
                if (_syncing) return;
                b.GetBounds(out var start, out var end);
                set(b.GetText(start, end, false));
            };
            return view;
        }

        private Task SetSort(PlaylistSortMode mode) => _vm.SetSortAsync(mode, _vm.SortField, _vm.SortDirection);

        private void OnChanged(object? sender, PropertyChangedEventArgs e) => Sync(e.PropertyName);

        /// <summary>
        /// A thumbnail made once per video, size and place, so a re-render does not load it again. A GTK widget has one
        /// parent, so a video shown twice (a Suggested row and the picker's list) needs its own widget in each place.
        /// </summary>
        private Gtk.Widget Thumb(string id, string? url, int width, int height, string place = "")
        {
            var key = place + "|" + id + "|" + width;
            if (!_thumbs.TryGetValue(key, out var w)) _thumbs[key] = w = Ui.Thumbnail(url, width, height);
            if (w.GetParent() is Gtk.Box parent) parent.Remove(w);
            else if (w.GetParent() is Gtk.CheckButton button) button.SetChild(null);
            else if (w.GetParent() is Gtk.FlowBoxChild child) child.SetChild(null);
            return w;
        }

        private readonly Dictionary<string, Gtk.Widget> _thumbs = new();
        private readonly Dictionary<string, (Gtk.CheckButton Check, Gtk.Label Meta)> _pickerRows = new();

        private static readonly HashSet<string> ItemsProps = new()
        {
            nameof(PlaylistEditorViewModel.Items), nameof(PlaylistEditorViewModel.IsLoading), nameof(PlaylistEditorViewModel.LoadFailed),
            nameof(PlaylistEditorViewModel.NextOffset), nameof(PlaylistEditorViewModel.IsBusy), nameof(PlaylistEditorViewModel.SortMode),
            nameof(PlaylistEditorViewModel.IsPicking), nameof(PlaylistEditorViewModel.Playlist),
        };

        private static readonly HashSet<string> PickerRowsProps = new()
        {
            nameof(PlaylistEditorViewModel.PickerVideos), nameof(PlaylistEditorViewModel.Items), nameof(PlaylistEditorViewModel.Playlist),
        };

        private void Sync(string? changed = null)
        {
            _syncing = true;
            try
            {
                var isNew = _vm.IsNew;
                _title.SetText(isNew ? _l["studio.playlists.newPlaylistHeading"] : _vm.Playlist!.TitleIn(_l.Language));
                _count.SetText(isNew ? _l["studio.playlists.newPlaylistHelp"] : Count(_l, _vm.VideosCount));
                _view.SetVisible(!isNew);
                _share.SetVisible(!isNew && StudioShareLinks.Playlist(_vm.Playlist!, _shortLinkHost, _l.Language) != null);
                if (changed is null or nameof(PlaylistEditorViewModel.Playlist))
                {
                    if (_nameEn.GetText() != _vm.NameEn) _nameEn.SetText(_vm.NameEn);
                    if (_nameAr.GetText() != _vm.NameAr) _nameAr.SetText(_vm.NameAr);
                    SetText(_descEn, _vm.DescriptionEn);
                    SetText(_descAr, _vm.DescriptionAr);
                }
                _visibility.SetSelected((uint)Array.IndexOf(Visibilities, _vm.Visibility));
                _visibilityHelp.SetText(_l[_vm.Visibility switch
                {
                    PlaylistVisibility.Private => "studio.playlist.privateDescription",
                    PlaylistVisibility.Unlisted => "studio.playlist.unlistedDescription",
                    _ => "studio.playlist.publicDescription",
                }]);
                _manual.SetActive(_vm.SortMode == PlaylistSortMode.Manual);
                _auto.SetActive(_vm.SortMode == PlaylistSortMode.Auto);
                _sortHelp.SetText(_l[_vm.IsManual ? "studio.playlists.sortManualHelp" : "studio.playlists.sortAutoHelp"]);
                _autoRow.SetVisible(!_vm.IsManual);
                _field.SetSelected((uint)StudioPlaylists.Fields.ToList().IndexOf(_vm.SortField));
                _direction.SetModel(Gtk.StringList.New(new[]
                {
                    _l[DirectionKey(_vm.SortField, PlaylistSortDirection.Asc)],
                    _l[DirectionKey(_vm.SortField, PlaylistSortDirection.Desc)],
                }));
                _direction.SetSelected(_vm.SortDirection == PlaylistSortDirection.Asc ? 0u : 1u);
                foreach (var w in new Gtk.Widget[] { _manual, _auto, _field, _direction }) w.SetSensitive(!_vm.IsBusy);

                _save.SetLabel(_vm.IsSaving ? (isNew ? _l["studio.playlists.creating"] : _l["studio.playlists.saving"])
                    : isNew ? _l["studio.playlist.createPlaylist"] : _l["studio.playlists.save"]);
                _save.SetSensitive(!_vm.IsSaving);

                if (changed is null or nameof(PlaylistEditorViewModel.NoticeKey) or nameof(PlaylistEditorViewModel.NoticeArgs) or nameof(PlaylistEditorViewModel.NoticeIsError)) RenderNotice();
                if (changed is null or nameof(PlaylistEditorViewModel.Job)) RenderJob();
                if (changed is null or nameof(PlaylistEditorViewModel.Duplicates) or nameof(PlaylistEditorViewModel.CanFindDuplicates) or nameof(PlaylistEditorViewModel.Playlist)) RenderDuplicates();
                if (changed is null or nameof(PlaylistEditorViewModel.Items) or nameof(PlaylistEditorViewModel.Playlist)) RenderCover();
                if (changed is null || ItemsProps.Contains(changed)) RenderItems();
                if (changed is null || PickerRowsProps.Contains(changed)) RenderPickerRows();
                if (changed is null or nameof(PlaylistEditorViewModel.SuggestedVideos) or nameof(PlaylistEditorViewModel.Items)) RenderSuggestedRows();
                RenderPicker();
            }
            finally
            {
                _syncing = false;
            }
        }

        private void RenderDuplicates()
        {
            _findDuplicates.SetVisible(_vm.CanFindDuplicates);
            Ui.Clear(_duplicatesHost);
            if (_vm.Duplicates is { } dup)
            {
                _duplicatesHost.Append(new PlaylistDuplicatesView(_l, dup, () => _vm.CloseDuplicates()).Root);
                _duplicatesHost.SetVisible(true);
            }
            else
            {
                _duplicatesHost.SetVisible(false);
            }
        }

        private static void SetText(Gtk.TextView view, string text)
        {
            var b = view.GetBuffer();
            b.GetBounds(out var start, out var end);
            if (b.GetText(start, end, false) != text) b.SetText(text, -1);
        }

        private void RenderNotice()
        {
            Ui.Status(_notice, _vm.NoticeKey == null ? null : _vm.Notice(_l));
            _notice.RemoveCssClass("error");
            _notice.RemoveCssClass("success");
            if (_vm.NoticeKey != null) _notice.AddCssClass(_vm.NoticeIsError ? "error" : "success");
        }

        private void RenderJob()
        {
            Ui.Clear(_job);
            if (_vm.Job is not { } job)
            {
                _job.SetVisible(false);
                return;
            }
            _job.SetVisible(true);
            job.PropertyChanged -= OnJobChanged;
            job.PropertyChanged += OnJobChanged;
            var line = Ui.Label(_l.Format(job.StateKey, job.StateArgs));
            if (job.IsFailed) line.AddCssClass("error");
            _job.Append(line);
            if (job.IsRunning)
            {
                var bar = Gtk.ProgressBar.New();
                bar.SetFraction(job.Fraction);
                _job.Append(bar);
                _job.Append(Ui.Label(_l.Format("studio.playlists.addProgress", job.ProgressArgs), dim: true));
            }
            if (job.IsFailed)
            {
                _job.Append(Ui.Label(_l.Format("studio.playlists.errorRef", job.Job.Id), dim: true));
            }
            if (job.IsFailed || job.ReadFailed)
            {
                var retry = Ui.Button(_l["studio.playlists.retry"], () => _ = job.RetryAsync());
                retry.SetSensitive(!job.IsRetrying);
                retry.SetHalign(Gtk.Align.Start);
                _job.Append(retry);
            }
        }

        private void OnJobChanged(object? sender, PropertyChangedEventArgs e) => RenderJob();

        private void RenderCover()
        {
            Ui.Clear(_coverBox);
            var choices = _vm.CoverChoices.Where(v => v.ThumbnailUrl != null).ToList();
            if (_vm.IsNew || choices.Count == 0)
            {
                _coverBox.Append(Ui.Label(_l["studio.playlists.coverNoVideos"], dim: true));
                return;
            }
            var flow = Gtk.FlowBox.New();
            flow.SetSelectionMode(Gtk.SelectionMode.None);
            flow.SetMaxChildrenPerLine(4);
            flow.SetColumnSpacing(8);
            flow.SetRowSpacing(8);
            Gtk.CheckButton? group = null;
            var auto = Gtk.CheckButton.NewWithLabel(_l["studio.playlists.coverAuto"]);
            auto.SetActive(_vm.CoverVideoId == null);
            auto.OnToggled += (_, _) => { if (!_syncing && auto.GetActive()) _vm.CoverVideoId = null; };
            group = auto;
            flow.Append(auto);
            foreach (var v in choices.Take(11))
            {
                var name = _l.Format("studio.playlists.coverUse", v.TitleIn(_l.Language));
                var check = Gtk.CheckButton.New();
                check.SetGroup(group);
                check.SetChild(Thumb(v.Id, v.ThumbnailUrl, 97, 54));
                check.SetActive(_vm.CoverVideoId == v.Id);
                check.SetTooltipText(name);
                Ui.Say(check, name);
                var id = v.Id;
                check.OnToggled += (_, _) => { if (!_syncing && check.GetActive()) _vm.CoverVideoId = id; };
                flow.Append(check);
            }
            _coverBox.Append(flow);
        }

        private void RenderItems()
        {
            _videosCard.SetVisible(!_vm.IsNew);
            if (_vm.IsNew) return;
            _videosHeading.SetText(_l["studio.playlists.videosHeading"]);
            _addVideos.SetVisible(!_vm.IsPicking);
            var status = _vm.IsLoading ? _l["studio.playlists.loadingVideos"]
                : _vm.LoadFailed ? _l["studio.playlists.loadItemsFailed"]
                : _vm.Items.Count == 0 ? _l["studio.playlists.emptyEditor"]
                : !_vm.IsManual ? _l["studio.playlists.autoNoDrag"] : null;
            Ui.Status(_itemsStatus, status);
            _itemsRetry.SetVisible(_vm.LoadFailed);
            _itemsMore.SetVisible(_vm.NextOffset != null);
            Ui.Clear(_items);
            var position = 0;
            foreach (var item in _vm.Items)
            {
                position++;
                var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 10);
                var number = Ui.Label(_l.Number(position), dim: true);
                number.SetSizeRequest(28, -1);
                row.Append(number);
                row.Append(Thumb(item.Id, item.Video?.ThumbnailUrl, 96, 54));
                var text = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
                text.SetHexpand(true);
                text.SetValign(Gtk.Align.Center);
                var title = item.Video?.TitleIn(_l.Language) ?? _l["studio.playlists.unavailable"];
                text.Append(Ui.VideoTitle(title));
                if (item.Video == null) text.Append(Ui.Label(_l["studio.playlists.unavailableHelp"], dim: true));
                else
                {
                    var badges = new List<string>();
                    if (item.Video.IsShort) badges.Add(_l["studio.playlists.shortBadge"]);
                    if (item.Video.UploadStatus is { Length: > 0 } uploadStatus && uploadStatus != "ready") badges.Add(_l["studio.playlists.processingBadge"]);
                    if (!item.Video.IsPublic) badges.Add(_l["studio.playlist.privateLabel"]);
                    if (badges.Count > 0) text.Append(Ui.Label(_l.Join(badges), dim: true));
                }
                row.Append(text);
                var up = IconButton("aun-go-up-symbolic", _l.Format("studio.playlists.moveUpTitle", title), () => _ = _vm.MoveUpAsync(item));
                up.SetSensitive(_vm.CanMoveUp(item));
                up.SetVisible(_vm.IsManual);
                var down = IconButton("aun-go-down-symbolic", _l.Format("studio.playlists.moveDownTitle", title), () => _ = _vm.MoveDownAsync(item));
                down.SetSensitive(_vm.CanMoveDown(item));
                down.SetVisible(_vm.IsManual);
                var remove = IconButton("aun-user-trash-symbolic", _l.Format("studio.playlists.removeTitle", title), () => _ = _vm.RemoveAsync(item));
                remove.SetSensitive(!_vm.IsBusy);
                row.Append(up);
                row.Append(down);
                row.Append(remove);
                _items.Append(row);
            }
        }

        private static Gtk.Button IconButton(string icon, string name, Action click)
        {
            var b = Gtk.Button.NewFromIconName(icon);
            b.AddCssClass("flat");
            b.SetValign(Gtk.Align.Center);
            b.SetTooltipText(name);
            Ui.Say(b, name);
            b.OnClicked += (_, _) => click();
            return b;
        }

        private void RenderPicker()
        {
            // A new playlist always shows the picker (its videos are optional); an existing one after Add videos.
            var show = _vm.IsNew || _vm.IsPicking;
            _picker.GetParent()?.SetVisible(show);
            if (!show) return;
            var picked = _vm.Picked.Count;
            _picked.SetText(picked == 0 ? "" : picked == 1 ? _l["studio.playlists.selectedOne"] : _l.Format("studio.playlists.selectedOther", picked));
            Ui.Status(_pickerStatus, _vm.PickerLoading && _vm.PickerVideos.Count == 0 ? _l["studio.playlists.loadingVideos"]
                : _vm.PickerFailed ? _l["studio.playlists.loadVideosFailed"]
                : _vm.PickerVideos.Count == 0 ? _l[string.IsNullOrWhiteSpace(_vm.PickerSearch) ? "studio.playlists.noChannelVideos" : "studio.playlists.noMatches"]
                : null);
            _pickerRetry.SetVisible(_vm.PickerFailed && !_vm.PickerLoading);
            _pickerMore.SetVisible(_vm.PickerCursor != null);
            if (_vm.IsNew)
            {
                _addPicked.SetLabel(_vm.IsSaving ? _l["studio.playlists.creating"]
                    : picked == 0 ? _l["studio.playlist.createPlaylist"]
                    : picked == 1 ? _l["studio.playlists.createWithOne"] : _l.Format("studio.playlists.createWithOther", picked));
                _addPicked.SetSensitive(!_vm.IsSaving);
                _addPicked.GetPrevSibling()?.SetVisible(false);
            }
            else
            {
                _addPicked.SetLabel(_vm.IsBusy ? _l["studio.playlists.adding"]
                    : picked == 1 ? _l["studio.playlists.addSelectedOne"] : _l.Format("studio.playlists.addSelectedOther", picked));
                _addPicked.SetSensitive(picked > 0 && !_vm.IsBusy);
                _addPicked.GetPrevSibling()?.SetVisible(true);
            }
            foreach (var (id, check) in _suggestedChecks) check.SetActive(_vm.Picked.Contains(id));
            foreach (var (id, row) in _pickerRows)
            {
                var already = _vm.InPlaylist(id);
                row.Check.SetActive(already || _vm.Picked.Contains(id));
                row.Check.SetSensitive(!already);
                var meta = _vm.PickerMeta(id, _l);
                Ui.Status(row.Meta, meta.Length == 0 ? null : meta);
            }
        }

        /// <summary>Scrolls the picker's Suggested rows to the top of the view (CI frames).</summary>
        public void RevealSuggested() => Reveal(_suggested);

        /// <summary>Scrolls the video picker to the top of the view (CI frames).</summary>
        public void RevealPicker() => Reveal(_picker);

        private void Reveal(Gtk.Widget target)
        {
            if (_scroll.GetVadjustment() is not { } v) return;
            GLib.Functions.TimeoutAdd(0, 300, () =>
            {
                if (target.GetVisible() && target.ComputeBounds(_page, out var at)) v.SetValue(Math.Min(Math.Max(0, at.GetY() - 12), v.GetUpper() - v.GetPageSize()));
                return false;
            });
        }

        private void RenderSuggestedRows()
        {
            Ui.Clear(_suggestedRows);
            _suggestedChecks.Clear();
            var rows = _vm.SuggestedVideos.Where(s => !_vm.InPlaylist(s.Video.Id)).ToList();
            _suggested.SetVisible(rows.Count > 0);
            foreach (var s in rows)
            {
                var title = s.Video.TitleFor(_l.Language);
                var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 10);
                var check = Gtk.CheckButton.New();
                check.SetActive(_vm.Picked.Contains(s.Video.Id));
                Ui.Say(check, _l.Format(_vm.Picked.Contains(s.Video.Id) ? "playlistSuggest.removeVideo" : "playlistSuggest.addVideo", title));
                var id = s.Video.Id;
                check.OnToggled += (_, _) =>
                {
                    if (_syncing || check.GetActive() == _vm.Picked.Contains(id)) return;
                    _vm.ToggleSuggested(id);
                };
                row.Append(check);
                row.Append(Thumb(id, s.Video.ThumbnailUrl, 80, 45, "suggested"));
                var text = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
                text.SetHexpand(true);
                text.SetValign(Gtk.Align.Center);
                text.Append(Ui.VideoTitle(Localizer.Isolate(title)));
                text.Append(Ui.Label(SuggestedPlaylistsView.Reason(_l, s), dim: true));
                row.Append(text);
                _suggestedRows.Append(row);
                _suggestedChecks[id] = check;
            }
        }

        private void RenderPickerRows()
        {
            Ui.Clear(_pickerList);
            _pickerRows.Clear();
            foreach (var v in _vm.PickerVideos)
            {
                var title = v.TitleFor(_l.Language);
                var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 10);
                var check = Gtk.CheckButton.New();
                Ui.Say(check, _l.Format("studio.playlists.selectVideo", title));
                var id = v.Id;
                check.OnToggled += (_, _) =>
                {
                    if (_syncing || check.GetActive() == (_vm.InPlaylist(id) || _vm.Picked.Contains(id))) return;
                    _vm.TogglePick(id);
                };
                row.Append(check);
                row.Append(Thumb(v.Id, v.ThumbnailUrl, 80, 45, "picker"));
                var text = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
                text.SetHexpand(true);
                text.SetValign(Gtk.Align.Center);
                text.Append(Ui.VideoTitle(title));
                var meta = Ui.Label("", dim: true);
                text.Append(meta);
                row.Append(text);
                _pickerList.Append(row);
                _pickerRows[id] = (check, meta);
            }
        }
    }
}
