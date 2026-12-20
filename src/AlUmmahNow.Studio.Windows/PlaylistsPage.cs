using System.ComponentModel;
using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Theme;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Playlists;
using AlUmmahNow.Studio.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media.Imaging;

namespace AlUmmahNow.Studio.WindowsApp;

/// <summary>
/// Studio → Playlists, as the web's Manage Playlists, New playlist and playlist editor: search, Show more, Edit,
/// View and Delete; names and descriptions in English and Arabic, visibility, order, cover, and the videos with
/// move up / down, remove and Add videos. A queued add shows its progress, its failure and Retry.
/// </summary>
internal sealed class PlaylistsPage
{
    private readonly Localizer _l;
    private readonly PlaylistsViewModel _vm;
    private readonly string _shortLinkHost;
    private readonly Action<string> _open;
    private readonly Grid _host = new();
    private readonly ScrollViewer _listView;
    private readonly TextBox _search;
    private readonly StackPanel _list = new() { Spacing = 12 };
    private readonly TextBlock _status = Ui.Text("", dim: true);
    private readonly InfoBar _error = Ui.Bar(InfoBarSeverity.Error);
    private readonly Button _retryList;
    private readonly Button _more;
    private readonly TextBlock _moreFailed = Ui.Text("");
    private readonly Border _banner;
    private readonly TextBlock _bannerText = new() { TextWrapping = TextWrapping.Wrap, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private readonly Func<XamlRoot?> _root;
    private SuggestedPlaylistsViewModel? _suggestedVm;
    private PlaylistEditorViewModel? _editor;
    private EditorView? _editorView;

    public PlaylistsPage(Localizer l, PlaylistsViewModel vm, Func<XamlRoot?> root, string shortLinkHost, Action<string> open)
    {
        _l = l;
        _vm = vm;
        _shortLinkHost = shortLinkHost;
        _open = open;
        _root = root;
        _vm.Confirm = ConfirmKeys.For(root, l);
        _vm.Language = () => l.Language;
        Root = _host;

        var page = new StackPanel { Spacing = 12, Padding = new Thickness(20) };
        var head = new Grid { ColumnSpacing = 12 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var titles = new StackPanel { Spacing = 2 };
        var heading = Ui.Heading(l["studio.playlist.managePlaylists"]);
        heading.Margin = new Thickness(0);
        titles.Children.Add(heading);
        titles.Children.Add(Ui.Text(l["studio.playlist.managePlaylistsDescription"], dim: true));
        head.Children.Add(titles);
        var add = Ui.Button(l["studio.playlist.newPlaylist"], () => ShowEditor(_vm.New()), accent: true, id: "PlaylistsNew");
        add.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(add, 1);
        head.Children.Add(add);
        page.Children.Add(head);

        // Suggested playlists (wiki AUN-PLAYLIST-SUGGEST): "3 suggested playlists" with Review when open ones exist.
        var bannerGrid = new Grid { ColumnSpacing = 10 };
        bannerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bannerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bannerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bannerGrid.Children.Add(new FontIcon { Glyph = "\uE734", FontSize = 16, VerticalAlignment = VerticalAlignment.Center, Foreground = LanternGlass.Brush(LanternGlass.Gold, HighContrastRole.Highlight) });
        Grid.SetColumn(_bannerText, 1);
        bannerGrid.Children.Add(_bannerText);
        var reviewSuggested = Ui.Button(l["playlistSuggest.review"], () => _vm.OpenSuggested(), id: "PlaylistsSuggestedReview");
        reviewSuggested.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(reviewSuggested, 2);
        bannerGrid.Children.Add(reviewSuggested);
        _banner = new Border
        {
            Child = bannerGrid,
            Padding = new Thickness(14, 10, 14, 10),
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            BorderBrush = LanternGlass.Brush(LanternGlass.GoldEdge, HighContrastRole.Highlight),
            Background = Ui.Brush("CardBackgroundFillColorDefaultBrush"),
        };
        AutomationProperties.SetAutomationId(_banner, "PlaylistsSuggestedBanner");
        page.Children.Add(_banner);

        _search = new TextBox { PlaceholderText = l["studio.playlist.searchYourPlaylists"], TextReadingOrder = TextReadingOrder.DetectFromContent, MaxWidth = 420, HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 300 };
        AutomationProperties.SetName(_search, l["studio.playlist.searchYourPlaylists"]);
        AutomationProperties.SetAutomationId(_search, "PlaylistsSearch");
        _search.TextChanged += (_, _) => _vm.Search = _search.Text;
        page.Children.Add(_search);
        page.Children.Add(_status);
        page.Children.Add(_error);
        _retryList = Ui.Button(l["studio.playlists.tryAgain"], () => _vm.LoadAsync());
        page.Children.Add(_retryList);
        page.Children.Add(_list);
        _moreFailed.Foreground = Ui.Brush("SystemFillColorCriticalBrush");
        page.Children.Add(_moreFailed);
        _more = Ui.Button(l["studio.playlist.showMorePlaylists"], () => _vm.LoadAsync(more: true), id: "PlaylistsMore");
        _more.HorizontalAlignment = HorizontalAlignment.Center;
        page.Children.Add(_more);
        _listView = new ScrollViewer { Content = page };
        _host.Children.Add(_listView);

        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PlaylistsViewModel.Editor))
            {
                if (_vm.Editor == null) { if (_vm.Suggested == null) ShowList(); }
                else if (_vm.Editor != _editor) ShowEditor(_vm.Editor);
                return;
            }
            if (e.PropertyName == nameof(PlaylistsViewModel.Suggested))
            {
                if (_vm.Suggested == null) { if (_vm.Editor == null) ShowList(); }
                else if (_vm.Suggested != _suggestedVm) ShowSuggested(_vm.Suggested);
                return;
            }
            Render();
        };
        Render();
    }

    public FrameworkElement Root { get; }

    /// <summary>The editor on screen, for the review scenes.</summary>
    public EditorView? Editor => _editorView;

    /// <summary>The Suggested view on screen, for the review scenes.</summary>
    public SuggestedPlaylistsView? SuggestedView { get; private set; }

    private void ShowSuggested(SuggestedPlaylistsViewModel suggested)
    {
        _suggestedVm = suggested;
        _editor = null;
        _editorView = null;
        SuggestedView = new SuggestedPlaylistsView(_l, suggested, () => _vm.CloseSuggested(), p => Ui.Observe(_vm.OpenCreatedAsync(p), "OpenCreatedAsync"));
        _host.Children.Clear();
        _host.Children.Add(SuggestedView.Root);
    }

    private void ShowList()
    {
        _suggestedVm = null;
        SuggestedView = null;
        _editor = null;
        _editorView = null;
        _host.Children.Clear();
        _host.Children.Add(_listView);
        Render();
    }

    private void ShowEditor(PlaylistEditorViewModel? editor)
    {
        if (editor == null) return;
        _suggestedVm = null;
        SuggestedView = null;
        _editor = editor;
        _editorView = new EditorView(_l, editor, () => _vm.CloseEditor(), _shortLinkHost, _open);
        _host.Children.Clear();
        _host.Children.Add(_editorView.Root);
    }

    private void Render()
    {
        _banner.Visibility = _vm.ShowSuggestionBanner ? Visibility.Visible : Visibility.Collapsed;
        _bannerText.Text = _vm.SuggestionCount == 1 ? _l["playlistSuggest.banner.one"] : _l.Format("playlistSuggest.banner.other", _vm.SuggestionCount);
        Ui.Status(_status, _vm.IsLoading ? _l["studio.playlists.loadingPlaylists"] : _vm.IsEmpty ? _l[_vm.EmptyKey] : null);
        Ui.Show(_error, _vm.LoadFailed ? _l["studio.playlist.loadFailed"] : _vm.ErrorKey is { } key ? _l[key] : null);
        _retryList.Visibility = _vm.LoadFailed ? Visibility.Visible : Visibility.Collapsed;
        Ui.Status(_moreFailed, _vm.MoreFailed ? _l["studio.playlist.morePlaylistsFailed"] : null);
        _more.Visibility = _vm.Cursor != null && !_vm.IsLoading ? Visibility.Visible : Visibility.Collapsed;
        _more.IsEnabled = !_vm.IsLoadingMore;
        _more.Content = _vm.IsLoadingMore ? _l["studio.playlists.loadingMore"] : _l["studio.playlist.showMorePlaylists"];
        _list.Children.Clear();
        foreach (var p in _vm.Items) _list.Children.Add(Row(p));
    }

    private FrameworkElement Row(StudioPlaylistInfo p)
    {
        var title = p.TitleIn(_l.Language);
        var grid = new Grid { ColumnSpacing = 14 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(Thumb(p.ThumbnailUrl, 128, 72));
        var text = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.DetectFromContent });
        text.Children.Add(Ui.Text(_l.Join(Count(_l, p.VideosCount), _l[VisibilityKey(p.Visibility)]), dim: true));
        text.Children.Add(Ui.Text(SortSummary(_l, p.Sort), dim: true));
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);

        var actions = Ui.Row();
        actions.Children.Add(Ui.Button(_l["studio.playlist.editPlaylist"], () => _vm.EditAsync(p), name: _l["studio.playlist.editPlaylist"] + ": " + title, id: "PlaylistEdit-" + p.Id));
        if (ShortLinks.Playlist(p.Id, _shortLinkHost, _l.Language) is { } link)
        {
            actions.Children.Add(Ui.Button(_l["studio.playlist.viewPlaylist"], () => _open(link), name: _l["studio.playlist.viewPlaylist"] + ": " + title));
        }
        if (StudioShareLinks.Playlist(p, _shortLinkHost, _l.Language) is { } share)
        {
            actions.Children.Add(Ui.ShareButton(_l, () => share, name: _l.Format("studio.share.named", title), id: "PlaylistShare-" + p.Id));
        }
        var delete = Ui.Button(_l["studio.playlists.delete"], () => _vm.DeleteAsync(p), name: _l["studio.playlist.deletePlaylist"] + ": " + title, id: "PlaylistDelete-" + p.Id);
        delete.IsEnabled = _vm.DeletingId != p.Id;
        actions.Children.Add(delete);
        return LanternGlass.Card(grid, actions);
    }

    internal static FrameworkElement Thumb(string? url, double width, double height)
    {
        FrameworkElement tile = Uri.TryCreate(url, UriKind.Absolute, out var uri)
            ? LanternGlass.Picture(new BitmapImage(uri) { DecodePixelWidth = (int)(width * 2) }, new CornerRadius(6))
            : new Border
            {
                CornerRadius = new CornerRadius(6),
                Background = LanternGlass.Brush(global::Windows.UI.Color.FromArgb(0xFF, 0x18, 0x44, 0x56), HighContrastRole.Window),
                Child = new FontIcon { Glyph = "", FontSize = 16, Foreground = LanternGlass.Brush(LanternGlass.Gold, HighContrastRole.Highlight) },
            };
        tile.Width = width;
        tile.Height = height;
        tile.VerticalAlignment = VerticalAlignment.Center;
        return tile;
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
            await created.LoadPickerAsync();
            foreach (var v in created.PickerVideos.Take(3)) created.TogglePick(v.Id);
            return created.Picked.Count == 3;
        }
        if (_vm.Items.FirstOrDefault() is not { } first) return false;
        await _vm.EditAsync(first);
        if (_vm.Editor is not { } editor) return false;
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
    internal sealed class EditorView
    {
        private static readonly PlaylistVisibility[] Visibilities = { PlaylistVisibility.Public, PlaylistVisibility.Unlisted, PlaylistVisibility.Private };
        private static readonly string[] Formats = { "all", "videos", "shorts" };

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

        private readonly Localizer _l;
        private readonly PlaylistEditorViewModel _vm;
        private readonly string _shortLinkHost;
        private readonly Action<string> _open;
        private readonly TextBlock _title = new() { TextWrapping = TextWrapping.Wrap, Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] };
        private readonly TextBlock _count = Ui.Text("", dim: true);
        private readonly Button _view;
        private readonly Button _share;
        private readonly InfoBar _notice = Ui.Bar(InfoBarSeverity.Success);
        private readonly StackPanel _job = new() { Spacing = 6 };
        private readonly FrameworkElement _jobCard;
        private readonly TextBox _nameEn;
        private readonly TextBox _nameAr;
        private readonly TextBox _descEn;
        private readonly TextBox _descAr;
        private readonly ComboBox _visibility = new() { MinWidth = 220 };
        private readonly TextBlock _visibilityHelp = Ui.Text("", dim: true);
        private readonly SelectorBar _modes = new();
        private readonly TextBlock _sortHelp = Ui.Text("", dim: true);
        private readonly ComboBox _field = new() { MinWidth = 180 };
        private readonly ComboBox _direction = new() { MinWidth = 180 };
        private readonly StackPanel _autoRow = new() { Orientation = Orientation.Horizontal, Spacing = 12 };
        private readonly StackPanel _coverBox = new() { Spacing = 6 };
        private readonly Button _save;
        private readonly FrameworkElement _videosCard;
        private readonly Button _findDuplicates;
        private readonly Button _addVideos;
        private readonly StackPanel _duplicatesHost = new() { Spacing = 8 };
        private readonly StackPanel _items = new() { Spacing = 6 };
        private readonly TextBlock _itemsStatus = Ui.Text("", dim: true);
        private readonly Button _itemsRetry;
        private readonly Button _itemsMore;
        private readonly FrameworkElement _pickerCard;
        private readonly TextBox _pickerSearch;
        private readonly ComboBox _format = new() { MinWidth = 140 };
        private readonly StackPanel _pickerList = new() { Spacing = 4 };
        private readonly TextBlock _pickerStatus = Ui.Text("", dim: true);
        private Button _pickerRetry = null!;
        private readonly TextBlock _picked = new() { VerticalAlignment = VerticalAlignment.Center };
        private readonly Button _pickerMore;
        private readonly Button _pickerCancel;
        private readonly Button _addPicked;
        private readonly Dictionary<string, (CheckBox Check, TextBlock Meta)> _pickerRows = new();
        private readonly Border _suggested;
        private readonly StackPanel _suggestedRows = new() { Spacing = 4 };
        private readonly Dictionary<string, CheckBox> _suggestedChecks = new();
        private PlaylistJobTracker? _watchedJob;
        private bool _syncing;

        public EditorView(Localizer l, PlaylistEditorViewModel vm, Action back, string shortLinkHost, Action<string> open)
        {
            _l = l;
            _vm = vm;
            _shortLinkHost = shortLinkHost;
            _open = open;
            var page = new StackPanel { Spacing = 12, Padding = new Thickness(20) };
            Root = new ScrollViewer { Content = page };

            var backButton = new HyperlinkButton { Content = l["studio.playlists.allPlaylists"] };
            AutomationProperties.SetAutomationId(backButton, "PlaylistsBack");
            backButton.Click += (_, _) => back();
            page.Children.Add(backButton);
            var head = new Grid { ColumnSpacing = 12 };
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var titles = new StackPanel { Spacing = 2 };
            AutomationProperties.SetHeadingLevel(_title, AutomationHeadingLevel.Level2);
            titles.Children.Add(_title);
            titles.Children.Add(_count);
            head.Children.Add(titles);
            var headActions = Ui.Row(8);
            headActions.VerticalAlignment = VerticalAlignment.Center;
            _findDuplicates = Ui.Button(l["duplicates.findDuplicates"], () => _vm.OpenDuplicatesAsync(), id: "PlaylistFindDuplicates");
            headActions.Children.Add(_findDuplicates);
            _view = Ui.Button(l["studio.playlist.viewPlaylist"], () =>
            {
                if (_vm.Playlist is { } p && ShortLinks.Playlist(p.Id, _shortLinkHost, _l.Language) is { } link) _open(link);
            });
            headActions.Children.Add(_view);
            // The saved playlist's visibility decides, not the unsaved form: a private list has nothing to share.
            _share = Ui.ShareButton(l, () => _vm.Playlist is { } p ? StudioShareLinks.Playlist(p, _shortLinkHost, _l.Language) : null, id: "PlaylistEditorShare");
            headActions.Children.Add(_share);
            Grid.SetColumn(headActions, 1);
            head.Children.Add(headActions);
            page.Children.Add(head);
            page.Children.Add(_notice);
            _jobCard = LanternGlass.Card(_job);
            page.Children.Add(_jobCard);
            page.Children.Add(_duplicatesHost);

            // Details: names, descriptions, visibility, order, cover.
            var details = new StackPanel { Spacing = 10 };
            details.Children.Add(Section(l["studio.playlists.details"]));
            _nameEn = Field(l["studio.playlists.nameEnglish"], l["studio.playlists.namePlaceholderEnglish"], StudioPlaylists.MaxTitle, rtl: false, multiline: false, v => _vm.NameEn = v);
            _nameAr = Field(l["studio.playlists.nameArabic"], l["studio.playlists.namePlaceholderArabic"], StudioPlaylists.MaxTitle, rtl: true, multiline: false, v => _vm.NameAr = v);
            _descEn = Field(l["studio.playlists.descriptionEnglish"], "", StudioPlaylists.MaxDescription, rtl: false, multiline: true, v => _vm.DescriptionEn = v);
            _descAr = Field(l["studio.playlists.descriptionArabic"], "", StudioPlaylists.MaxDescription, rtl: true, multiline: true, v => _vm.DescriptionAr = v);
            foreach (var box in new[] { _nameEn, _nameAr, _descEn, _descAr }) details.Children.Add(box);
            details.Children.Add(Ui.Text(l["studio.playlists.nameOneLanguage"], dim: true));
            _visibility.Header = l["studio.playlist.visibilityLabel"];
            foreach (var v in Visibilities) _visibility.Items.Add(l[VisibilityKey(v)]);
            _visibility.SelectionChanged += (_, _) =>
            {
                if (!_syncing && _visibility.SelectedIndex >= 0) _vm.Visibility = Visibilities[_visibility.SelectedIndex];
            };
            AutomationProperties.SetAutomationId(_visibility, "PlaylistVisibility");
            details.Children.Add(_visibility);
            details.Children.Add(_visibilityHelp);

            details.Children.Add(Section(l["studio.playlists.sortLabel"]));
            _modes.Items.Add(new SelectorBarItem { Text = l["studio.playlists.sortManual"], Tag = PlaylistSortMode.Manual });
            _modes.Items.Add(new SelectorBarItem { Text = l["studio.playlists.sortAuto"], Tag = PlaylistSortMode.Auto });
            AutomationProperties.SetName(_modes, l["studio.playlists.sortLabel"]);
            _modes.SelectionChanged += (_, _) =>
            {
                if (!_syncing && _modes.SelectedItem?.Tag is PlaylistSortMode mode && mode != _vm.SortMode) Ui.Observe(_vm.SetSortAsync(mode, _vm.SortField, _vm.SortDirection), "SetSortAsync");
            };
            details.Children.Add(_modes);
            details.Children.Add(_sortHelp);
            _field.Header = l["studio.playlists.sortFieldLabel"];
            foreach (var f in StudioPlaylists.Fields) _field.Items.Add(l[FieldKey(f)]);
            _field.SelectionChanged += (_, _) =>
            {
                if (_syncing || _field.SelectedIndex < 0) return;
                var field = StudioPlaylists.Fields[_field.SelectedIndex];
                // Each field starts with its natural order: newest, A to Z, most views, longest.
                Ui.Observe(_vm.SetSortAsync(PlaylistSortMode.Auto, field, field == PlaylistSortField.Title ? PlaylistSortDirection.Asc : PlaylistSortDirection.Desc), "SetSortAsync");
            };
            _direction.Header = l["studio.playlists.sortDirectionLabel"];
            _direction.SelectionChanged += (_, _) =>
            {
                if (_syncing || _direction.SelectedIndex < 0) return;
                Ui.Observe(_vm.SetSortAsync(PlaylistSortMode.Auto, _vm.SortField, _direction.SelectedIndex == 0 ? PlaylistSortDirection.Asc : PlaylistSortDirection.Desc), "SetSortAsync");
            };
            _autoRow.Children.Add(_field);
            _autoRow.Children.Add(_direction);
            details.Children.Add(_autoRow);

            details.Children.Add(Section(l["studio.playlists.coverLabel"]));
            details.Children.Add(Ui.Text(l["studio.playlists.coverHelp"], dim: true));
            details.Children.Add(_coverBox);
            _save = Ui.Button("", () => _vm.SaveAsync(), accent: true, id: "PlaylistSave");
            page.Children.Add(LanternGlass.Card(details, _save));

            // Videos.
            var videos = new StackPanel { Spacing = 8 };
            var videosHead = new Grid { ColumnSpacing = 12 };
            videosHead.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            videosHead.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            videosHead.Children.Add(Section(l["studio.playlists.videosHeading"]));
            _addVideos = Ui.Button(l["studio.playlists.addVideos"], () => _vm.OpenPicker(), id: "PlaylistAddVideos");
            Grid.SetColumn(_addVideos, 1);
            videosHead.Children.Add(_addVideos);
            videos.Children.Add(videosHead);
            videos.Children.Add(_itemsStatus);
            _itemsRetry = Ui.Button(l["studio.playlists.tryAgain"], () => _vm.LoadAsync());
            videos.Children.Add(_itemsRetry);
            videos.Children.Add(_items);
            _itemsMore = Ui.Button(l["studio.playlist.loadLater"], () => _vm.LoadAsync(more: true));
            _itemsMore.HorizontalAlignment = HorizontalAlignment.Center;
            videos.Children.Add(_itemsMore);
            _videosCard = LanternGlass.Card(videos);
            page.Children.Add(_videosCard);

            // The video picker (web VideoPicker).
            var picker = new StackPanel { Spacing = 8 };
            picker.Children.Add(Section(l["studio.playlists.pickerTitle"]));
            picker.Children.Add(Ui.Text(l["studio.playlists.pickerHelp"], dim: true));
            // Suggested (wiki AUN-PLAYLIST-SUGGEST): rows in the picker's own style, under its help line.
            var suggestedBox = new StackPanel { Spacing = 6 };
            var suggestedHead = Ui.Row(6);
            suggestedHead.Children.Add(new FontIcon { Glyph = "\uE734", FontSize = 14, VerticalAlignment = VerticalAlignment.Center });
            suggestedHead.Children.Add(new TextBlock { Text = l["playlistSuggest.pickerSuggested"], FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            suggestedBox.Children.Add(suggestedHead);
            suggestedBox.Children.Add(Ui.Text(l["playlistSuggest.pickerHelp"], dim: true));
            suggestedBox.Children.Add(_suggestedRows);
            _suggested = new Border
            {
                Child = suggestedBox,
                Padding = new Thickness(12, 10, 12, 10),
                CornerRadius = new CornerRadius(12),
                BorderThickness = new Thickness(1),
                BorderBrush = Ui.Brush("CardStrokeColorDefaultBrush"),
                Background = Ui.Brush("CardBackgroundFillColorSecondaryBrush"),
                Visibility = Visibility.Collapsed,
            };
            AutomationProperties.SetAutomationId(_suggested, "PlaylistPickerSuggested");
            picker.Children.Add(_suggested);
            var filters = new WrapRow();
            _pickerSearch = new TextBox { PlaceholderText = l["studio.playlists.searchLabel"], MinWidth = 280, TextReadingOrder = TextReadingOrder.DetectFromContent };
            AutomationProperties.SetName(_pickerSearch, l["studio.playlists.searchLabel"]);
            _pickerSearch.TextChanged += (_, _) => _vm.PickerSearch = _pickerSearch.Text;
            filters.Children.Add(_pickerSearch);
            _format.Items.Add(l["studio.playlists.formatAll"]);
            _format.Items.Add(l["studio.playlists.formatVideos"]);
            _format.Items.Add(l["studio.playlists.formatShorts"]);
            _format.SelectedIndex = 0;
            AutomationProperties.SetName(_format, l["studio.playlists.formatLabel"]);
            _format.SelectionChanged += (_, _) => { if (_format.SelectedIndex >= 0) _vm.PickerFormat = Formats[_format.SelectedIndex]; };
            filters.Children.Add(_format);
            picker.Children.Add(filters);
            var bulk = new WrapRow();
            bulk.Children.Add(Ui.Button(l["studio.playlists.selectAllOnPage"], () => _vm.SelectAllOnPage()));
            bulk.Children.Add(Ui.Button(l["studio.playlists.clearSelection"], () => _vm.ClearPicked()));
            bulk.Children.Add(_picked);
            picker.Children.Add(bulk);
            picker.Children.Add(_pickerStatus);
            _pickerRetry = Ui.Button(l["studio.playlists.tryAgain"], () => _vm.LoadPickerAsync(), id: "PlaylistPickerRetry");
            _pickerRetry.Visibility = Visibility.Collapsed;
            picker.Children.Add(_pickerRetry);
            picker.Children.Add(_pickerList);
            _pickerMore = Ui.Button(l["studio.playlist.loadLater"], () => _vm.LoadPickerAsync(more: true));
            _pickerMore.HorizontalAlignment = HorizontalAlignment.Center;
            picker.Children.Add(_pickerMore);
            var pickerActions = Ui.Row();
            _pickerCancel = Ui.Button(l["common.cancel"], () => _vm.ClosePicker());
            pickerActions.Children.Add(_pickerCancel);
            _addPicked = Ui.Button("", () => _vm.IsNew ? _vm.SaveAsync() : _vm.AddPickedAsync(), accent: true, id: "PlaylistAddPicked");
            pickerActions.Children.Add(_addPicked);
            _pickerCard = LanternGlass.Card(picker, pickerActions);
            page.Children.Add(_pickerCard);

            _vm.PropertyChanged += (_, e) => Sync(e.PropertyName);
            Sync();
        }

        public FrameworkElement Root { get; }

        private static TextBlock Section(string text)
        {
            var t = new TextBlock { Text = text, Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] };
            AutomationProperties.SetHeadingLevel(t, AutomationHeadingLevel.Level3);
            return t;
        }

        private TextBox Field(string header, string placeholder, int max, bool rtl, bool multiline, Action<string> set)
        {
            var box = new TextBox
            {
                Header = header, PlaceholderText = placeholder, MaxLength = max,
                FlowDirection = rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
                AcceptsReturn = multiline, TextWrapping = multiline ? TextWrapping.Wrap : TextWrapping.NoWrap,
                MinHeight = multiline ? 72 : 0,
            };
            box.TextChanged += (_, _) => { if (!_syncing) set(box.Text); };
            return box;
        }

        private static void Shown(UIElement e, bool shown) => e.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;

        private void Sync(string? changed = null)
        {
            _syncing = true;
            try
            {
                var isNew = _vm.IsNew;
                _title.Text = isNew ? _l["studio.playlists.newPlaylistHeading"] : _vm.Playlist!.TitleIn(_l.Language);
                _count.Text = isNew ? _l["studio.playlists.newPlaylistHelp"] : Count(_l, _vm.VideosCount);
                Shown(_view, !isNew);
                Shown(_share, !isNew && StudioShareLinks.Playlist(_vm.Playlist!, _shortLinkHost, _l.Language) != null);
                if (changed is null or nameof(PlaylistEditorViewModel.Playlist))
                {
                    if (_nameEn.Text != _vm.NameEn) _nameEn.Text = _vm.NameEn;
                    if (_nameAr.Text != _vm.NameAr) _nameAr.Text = _vm.NameAr;
                    if (_descEn.Text != _vm.DescriptionEn) _descEn.Text = _vm.DescriptionEn;
                    if (_descAr.Text != _vm.DescriptionAr) _descAr.Text = _vm.DescriptionAr;
                }
                _visibility.SelectedIndex = Array.IndexOf(Visibilities, _vm.Visibility);
                _visibilityHelp.Text = _l[_vm.Visibility switch
                {
                    PlaylistVisibility.Private => "studio.playlist.privateDescription",
                    PlaylistVisibility.Unlisted => "studio.playlist.unlistedDescription",
                    _ => "studio.playlist.publicDescription",
                }];
                _modes.SelectedItem = _modes.Items[_vm.IsManual ? 0 : 1];
                _sortHelp.Text = _l[_vm.IsManual ? "studio.playlists.sortManualHelp" : "studio.playlists.sortAutoHelp"];
                Shown(_autoRow, !_vm.IsManual);
                _field.SelectedIndex = StudioPlaylists.Fields.ToList().IndexOf(_vm.SortField);
                _direction.Items.Clear();
                _direction.Items.Add(_l[DirectionKey(_vm.SortField, PlaylistSortDirection.Asc)]);
                _direction.Items.Add(_l[DirectionKey(_vm.SortField, PlaylistSortDirection.Desc)]);
                _direction.SelectedIndex = _vm.SortDirection == PlaylistSortDirection.Asc ? 0 : 1;
                _modes.IsEnabled = _field.IsEnabled = _direction.IsEnabled = !_vm.IsBusy;

                _save.Content = _vm.IsSaving ? (isNew ? _l["studio.playlists.creating"] : _l["studio.playlists.saving"])
                    : isNew ? _l["studio.playlist.createPlaylist"] : _l["studio.playlists.save"];
                _save.IsEnabled = !_vm.IsSaving;

                if (changed is null or nameof(PlaylistEditorViewModel.NoticeKey) or nameof(PlaylistEditorViewModel.NoticeArgs) or nameof(PlaylistEditorViewModel.NoticeIsError))
                {
                    _notice.Severity = _vm.NoticeIsError ? InfoBarSeverity.Error : InfoBarSeverity.Success;
                    Ui.Show(_notice, _vm.NoticeKey == null ? null : _vm.Notice(_l));
                }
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
            Shown(_findDuplicates, _vm.CanFindDuplicates);
            _duplicatesHost.Children.Clear();
            if (_vm.Duplicates is { } dup)
            {
                _duplicatesHost.Children.Add(new PlaylistDuplicatesView(_l, dup, () => _vm.CloseDuplicates()).Root);
                Shown(_duplicatesHost, true);
            }
            else
            {
                Shown(_duplicatesHost, false);
            }
        }

        private void RenderJob()
        {
            _job.Children.Clear();
            if (_watchedJob != null) _watchedJob.PropertyChanged -= OnJobChanged;
            _watchedJob = _vm.Job;
            if (_vm.Job is not { } job)
            {
                Shown(_jobCard, false);
                return;
            }
            Shown(_jobCard, true);
            job.PropertyChanged += OnJobChanged;
            var line = Ui.Text(_l.Format(job.StateKey, job.StateArgs));
            if (job.IsFailed) line.Foreground = Ui.Brush("SystemFillColorCriticalBrush");
            AutomationProperties.SetLiveSetting(line, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
            _job.Children.Add(line);
            if (job.IsRunning)
            {
                var bar = new ProgressBar { Minimum = 0, Maximum = 1, Value = job.Fraction };
                AutomationProperties.SetName(bar, _l.Format("studio.playlists.addProgress", job.ProgressArgs));
                _job.Children.Add(bar);
                _job.Children.Add(Ui.Text(_l.Format("studio.playlists.addProgress", job.ProgressArgs), dim: true));
            }
            if (job.IsFailed) _job.Children.Add(Ui.Text(_l.Format("studio.playlists.errorRef", job.Job.Id), dim: true));
            if (job.IsFailed || job.ReadFailed)
            {
                var retry = Ui.Button(_l["studio.playlists.retry"], () => job.RetryAsync(), id: "PlaylistJobRetry");
                retry.IsEnabled = !job.IsRetrying;
                _job.Children.Add(retry);
            }
        }

        private void OnJobChanged(object? sender, PropertyChangedEventArgs e) => RenderJob();

        private void RenderCover()
        {
            _coverBox.Children.Clear();
            var choices = _vm.CoverChoices.Where(v => v.ThumbnailUrl != null).ToList();
            if (_vm.IsNew || choices.Count == 0)
            {
                _coverBox.Children.Add(Ui.Text(_l["studio.playlists.coverNoVideos"], dim: true));
                return;
            }
            var row = new WrapRow();
            var auto = new RadioButton { Content = _l["studio.playlists.coverAuto"], GroupName = "cover", IsChecked = _vm.CoverVideoId == null };
            auto.Checked += (_, _) => { if (!_syncing) _vm.CoverVideoId = null; };
            row.Children.Add(auto);
            foreach (var v in choices.Take(11))
            {
                var name = _l.Format("studio.playlists.coverUse", v.TitleIn(_l.Language));
                var option = new RadioButton { Content = Thumb(v.ThumbnailUrl, 96, 54), GroupName = "cover", IsChecked = _vm.CoverVideoId == v.Id };
                AutomationProperties.SetName(option, name);
                ToolTipService.SetToolTip(option, name);
                var id = v.Id;
                option.Checked += (_, _) => { if (!_syncing) _vm.CoverVideoId = id; };
                row.Children.Add(option);
            }
            _coverBox.Children.Add(row);
        }

        private void RenderItems()
        {
            Shown(_videosCard, !_vm.IsNew);
            if (_vm.IsNew) return;
            Shown(_addVideos, !_vm.IsPicking);
            Ui.Status(_itemsStatus, _vm.IsLoading ? _l["studio.playlists.loadingVideos"]
                : _vm.LoadFailed ? _l["studio.playlists.loadItemsFailed"]
                : _vm.Items.Count == 0 ? _l["studio.playlists.emptyEditor"]
                : !_vm.IsManual ? _l["studio.playlists.autoNoDrag"] : null);
            Shown(_itemsRetry, _vm.LoadFailed);
            Shown(_itemsMore, _vm.NextOffset != null);
            _items.Children.Clear();
            var position = 0;
            foreach (var item in _vm.Items)
            {
                position++;
                var grid = new Grid { ColumnSpacing = 10 };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.Children.Add(new TextBlock { Text = _l.Number(position), VerticalAlignment = VerticalAlignment.Center, Foreground = LanternGlass.Res("StudioMutedBrush") });
                var thumb = Thumb(item.Video?.ThumbnailUrl, 96, 54);
                Grid.SetColumn(thumb, 1);
                grid.Children.Add(thumb);
                var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
                var title = item.Video?.TitleIn(_l.Language) ?? _l["studio.playlists.unavailable"];
                text.Children.Add(new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.DetectFromContent });
                if (item.Video == null) text.Children.Add(Ui.Text(_l["studio.playlists.unavailableHelp"], dim: true));
                else
                {
                    var badges = new List<string>();
                    if (item.Video.IsShort) badges.Add(_l["studio.playlists.shortBadge"]);
                    if (item.Video.UploadStatus is { Length: > 0 } uploadStatus && uploadStatus != "ready") badges.Add(_l["studio.playlists.processingBadge"]);
                    if (!item.Video.IsPublic) badges.Add(_l["studio.playlist.privateLabel"]);
                    if (badges.Count > 0) text.Children.Add(Ui.Text(_l.Join(badges), dim: true));
                }
                Grid.SetColumn(text, 2);
                grid.Children.Add(text);
                var actions = Ui.Row(2);
                actions.VerticalAlignment = VerticalAlignment.Center;
                if (_vm.IsManual)
                {
                    var up = IconButton("", _l.Format("studio.playlists.moveUpTitle", title), () => Ui.Observe(_vm.MoveUpAsync(item), "MoveUpAsync"));
                    up.IsEnabled = _vm.CanMoveUp(item);
                    actions.Children.Add(up);
                    var down = IconButton("", _l.Format("studio.playlists.moveDownTitle", title), () => Ui.Observe(_vm.MoveDownAsync(item), "MoveDownAsync"));
                    down.IsEnabled = _vm.CanMoveDown(item);
                    actions.Children.Add(down);
                }
                var remove = IconButton("", _l.Format("studio.playlists.removeTitle", title), () => Ui.Observe(_vm.RemoveAsync(item), "RemoveAsync"));
                remove.IsEnabled = !_vm.IsBusy;
                actions.Children.Add(remove);
                Grid.SetColumn(actions, 3);
                grid.Children.Add(actions);
                _items.Children.Add(grid);
            }
        }

        private static Button IconButton(string glyph, string name, Action click)
        {
            var b = new Button { Content = new FontIcon { Glyph = glyph, FontSize = 14 }, Padding = new Thickness(8, 6, 8, 6) };
            AutomationProperties.SetName(b, name);
            ToolTipService.SetToolTip(b, name);
            b.Click += (_, _) => click();
            return b;
        }

        private void RenderPicker()
        {
            // A new playlist always shows the picker (its videos are optional); an existing one after Add videos.
            var show = _vm.IsNew || _vm.IsPicking;
            Shown(_pickerCard, show);
            if (!show) return;
            var picked = _vm.Picked.Count;
            _picked.Text = picked == 0 ? "" : picked == 1 ? _l["studio.playlists.selectedOne"] : _l.Format("studio.playlists.selectedOther", picked);
            Ui.Status(_pickerStatus, _vm.PickerLoading && _vm.PickerVideos.Count == 0 ? _l["studio.playlists.loadingVideos"]
                : _vm.PickerFailed ? _l["studio.playlists.loadVideosFailed"]
                : _vm.PickerVideos.Count == 0 ? _l[string.IsNullOrWhiteSpace(_vm.PickerSearch) ? "studio.playlists.noChannelVideos" : "studio.playlists.noMatches"]
                : null);
            Shown(_pickerRetry, _vm.PickerFailed && !_vm.PickerLoading);
            Shown(_pickerMore, _vm.PickerCursor != null);
            Shown(_pickerCancel, !_vm.IsNew);
            if (_vm.IsNew)
            {
                _addPicked.Content = _vm.IsSaving ? _l["studio.playlists.creating"]
                    : picked == 0 ? _l["studio.playlist.createPlaylist"]
                    : picked == 1 ? _l["studio.playlists.createWithOne"] : _l.Format("studio.playlists.createWithOther", picked);
                _addPicked.IsEnabled = !_vm.IsSaving;
            }
            else
            {
                _addPicked.Content = _vm.IsBusy ? _l["studio.playlists.adding"]
                    : picked == 1 ? _l["studio.playlists.addSelectedOne"] : _l.Format("studio.playlists.addSelectedOther", picked);
                _addPicked.IsEnabled = picked > 0 && !_vm.IsBusy;
            }
            foreach (var (id, check) in _suggestedChecks) check.IsChecked = _vm.Picked.Contains(id);
            foreach (var (id, row) in _pickerRows)
            {
                var already = _vm.InPlaylist(id);
                row.Check.IsChecked = already || _vm.Picked.Contains(id);
                row.Check.IsEnabled = !already;
                var meta = _vm.PickerMeta(id, _l);
                Ui.Status(row.Meta, meta.Length == 0 ? null : meta);
            }
        }

        /// <summary>Scrolls the picker's Suggested rows to the top of the view (CI frames).</summary>
        public void RevealSuggested() =>
            _suggested.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0, AnimationDesired = false });

        /// <summary>Scrolls the video picker to the top of the view (CI frames).</summary>
        public void RevealPicker() =>
            _pickerCard.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0, AnimationDesired = false });

        private void RenderSuggestedRows()
        {
            _suggestedRows.Children.Clear();
            _suggestedChecks.Clear();
            var rows = _vm.SuggestedVideos.Where(s => !_vm.InPlaylist(s.Video.Id)).ToList();
            Shown(_suggested, rows.Count > 0);
            foreach (var s in rows)
            {
                var title = s.Video.TitleFor(_l.Language);
                var grid = new Grid { ColumnSpacing = 10 };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var check = new CheckBox { MinWidth = 0, VerticalAlignment = VerticalAlignment.Center, IsChecked = _vm.Picked.Contains(s.Video.Id) };
                AutomationProperties.SetName(check, _l.Format(_vm.Picked.Contains(s.Video.Id) ? "playlistSuggest.removeVideo" : "playlistSuggest.addVideo", title));
                AutomationProperties.SetAutomationId(check, "PlaylistPickerSuggested-" + s.Video.Id);
                var id = s.Video.Id;
                check.Click += (_, _) => _vm.ToggleSuggested(id);
                grid.Children.Add(check);
                var thumb = Thumb(s.Video.ThumbnailUrl, 80, 45);
                Grid.SetColumn(thumb, 1);
                grid.Children.Add(thumb);
                var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
                text.Children.Add(new TextBlock { Text = Localizer.Isolate(title), TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.DetectFromContent });
                text.Children.Add(Ui.Text(SuggestedPlaylistsView.Reason(_l, s), dim: true));
                Grid.SetColumn(text, 2);
                grid.Children.Add(text);
                _suggestedRows.Children.Add(grid);
                _suggestedChecks[id] = check;
            }
        }

        private void RenderPickerRows()
        {
            _pickerList.Children.Clear();
            _pickerRows.Clear();
            foreach (var v in _vm.PickerVideos)
            {
                var title = v.TitleFor(_l.Language);
                var grid = new Grid { ColumnSpacing = 10 };
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var check = new CheckBox { MinWidth = 0, VerticalAlignment = VerticalAlignment.Center };
                AutomationProperties.SetName(check, _l.Format("studio.playlists.selectVideo", title));
                var id = v.Id;
                check.Click += (_, _) => _vm.TogglePick(id);
                grid.Children.Add(check);
                var thumb = Thumb(v.ThumbnailUrl, 80, 45);
                Grid.SetColumn(thumb, 1);
                grid.Children.Add(thumb);
                var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
                text.Children.Add(new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.DetectFromContent });
                var meta = Ui.Text("", dim: true);
                text.Children.Add(meta);
                Grid.SetColumn(text, 2);
                grid.Children.Add(text);
                _pickerList.Children.Add(grid);
                _pickerRows[id] = (check, meta);
            }
        }
    }
}
