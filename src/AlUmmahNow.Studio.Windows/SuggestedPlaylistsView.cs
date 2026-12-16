using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Theme;
using AlUmmahNow.CoreBridge.PlaylistSuggest;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Playlists;
using AlUmmahNow.Studio.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace AlUmmahNow.Studio.WindowsApp;

/// <summary>
/// Studio › Playlists › Suggested (wiki AUN-PLAYLIST-SUGGEST), as the web's <c>SuggestedPlaylists</c>: header with
/// Last checked and Find suggestions, the Suggested / Not now filter, one card per suggestion (kind, count and number
/// range, title with the other language on its own line, four thumbnails, Review and Not now or Show again), and the
/// review in place: names in English and Arabic, visibility, the ordered videos with ticks and badges, Create playlist.
/// </summary>
internal sealed class SuggestedPlaylistsView
{
    private static readonly PlaylistVisibility[] Visibilities = { PlaylistVisibility.Public, PlaylistVisibility.Unlisted, PlaylistVisibility.Private };

    /// <summary>Below this page width the cards stack their thumbnails over the text and the review uses one column.</summary>
    private const double NarrowWidth = 860;

    private readonly Localizer _l;
    private readonly SuggestedPlaylistsViewModel _vm;
    private readonly Action<StudioPlaylistInfo> _openPlaylist;
    private readonly StackPanel _page = new() { Spacing = 14, Padding = new Thickness(20) };
    private readonly TextBlock _lastChecked = Ui.Text("", dim: true);
    private readonly Button _find;
    private readonly SelectorBar _tabs = new();
    private readonly StackPanel _notices = new() { Spacing = 8 };
    private readonly InfoBar _error = Ui.Bar(InfoBarSeverity.Error);
    private readonly Button _retry;
    private readonly TextBlock _status = Ui.Text("", dim: true);
    private readonly StackPanel _empty;
    private readonly TextBlock _emptyTitle = new() { FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _emptyBody = Ui.Text("", dim: true);
    private readonly StackPanel _cards = new() { Spacing = 12 };
    private readonly Button _loadMore;
    private bool _syncing;
    private bool _narrow;

    public SuggestedPlaylistsView(Localizer l, SuggestedPlaylistsViewModel vm, Action back, Action<StudioPlaylistInfo> openPlaylist)
    {
        _l = l;
        _vm = vm;
        _openPlaylist = openPlaylist;
        Root = new ScrollViewer { Content = _page };

        _page.SizeChanged += (_, e) =>
        {
            var narrow = e.NewSize.Width > 0 && e.NewSize.Width < NarrowWidth;
            if (narrow == _narrow) return;
            _narrow = narrow;
            Render();
        };

        var backButton = Ui.Button(l["playlistSuggest.back"], back, id: "SuggestedPlaylistsBack");
        backButton.HorizontalAlignment = HorizontalAlignment.Left;
        _page.Children.Add(backButton);

        var head = new Grid { ColumnSpacing = 12 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var titles = new StackPanel { Spacing = 4 };
        var heading = Ui.Heading(l["playlistSuggest.title"]);
        heading.Margin = new Thickness(0);
        titles.Children.Add(heading);
        titles.Children.Add(Ui.Text(l["playlistSuggest.intro"], dim: true));
        titles.Children.Add(_lastChecked);
        head.Children.Add(titles);
        _find = Ui.Button(l["playlistSuggest.find"], () => _vm.FindAsync(), id: "SuggestedPlaylistsFind");
        _find.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetColumn(_find, 1);
        head.Children.Add(_find);
        _page.Children.Add(head);

        _tabs.Items.Add(new SelectorBarItem { Text = l["playlistSuggest.open"], Tag = PlaylistSuggestionStatus.Open });
        _tabs.Items.Add(new SelectorBarItem { Text = l["playlistSuggest.dismissed"], Tag = PlaylistSuggestionStatus.Dismissed });
        _tabs.SelectedItem = _tabs.Items[0];
        AutomationProperties.SetName(_tabs, l["playlistSuggest.filterLabel"]);
        AutomationProperties.SetAutomationId(_tabs, "SuggestedPlaylistsFilter");
        _tabs.SelectionChanged += (_, _) =>
        {
            if (!_syncing && _tabs.SelectedItem?.Tag is PlaylistSuggestionStatus status && status != _vm.Status) Ui.Observe(_vm.SetStatusAsync(status), "SetStatusAsync");
        };
        _page.Children.Add(_tabs);

        _page.Children.Add(_notices);
        _page.Children.Add(_error);
        _retry = Ui.Button(l["playlistSuggest.tryAgain"], () => _vm.LoadAsync(), id: "SuggestedPlaylistsRetry");
        _page.Children.Add(_retry);
        _page.Children.Add(_status);
        _empty = Ui.Card(4);
        _empty.Children.Add(_emptyTitle);
        _empty.Children.Add(_emptyBody);
        _page.Children.Add(_empty);
        _page.Children.Add(_cards);
        _loadMore = Ui.Button(l["playlistSuggest.loadMore"], () => _vm.LoadAsync(more: true), id: "SuggestedPlaylistsMore");
        _loadMore.HorizontalAlignment = HorizontalAlignment.Center;
        _page.Children.Add(_loadMore);

        _vm.PropertyChanged += (_, e) =>
        {
            // Typing a name changes NameEn / NameAr: the boxes already show it, so nothing is rebuilt.
            if (e.PropertyName is nameof(SuggestedPlaylistsViewModel.NameEn) or nameof(SuggestedPlaylistsViewModel.NameAr)) return;
            Render();
        };
        Render();
    }

    public FrameworkElement Root { get; }

    public bool IsSettled => !_vm.IsLoading && !_vm.IsLoadingReview && !_vm.IsCreating;

    /// <summary>"Next in series, No. 4" / «التالي في السلسلة، رقم ٤»: a Suggested row's reason in the picker.</summary>
    public static string Reason(Localizer l, SuggestedVideo s)
    {
        var reason = s.Reason switch
        {
            SuggestedVideoReason.NextInSeries => l["playlistSuggest.reasonNext"],
            SuggestedVideoReason.MissingInSeries => l["playlistSuggest.reasonMissing"],
            _ => l["playlistSuggest.reasonRelated"],
        };
        return l.Join(reason, s.Number is { } n ? l.Format("playlistSuggest.number", n) : null);
    }

    private static void Shown(UIElement e, bool shown) => e.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;

    private void Render()
    {
        _syncing = true;
        try
        {
            _tabs.SelectedItem = _tabs.Items[_vm.Status == PlaylistSuggestionStatus.Dismissed ? 1 : 0];
        }
        finally
        {
            _syncing = false;
        }

        _lastChecked.Text = _vm.LastScannedAt is { } at
            ? _l.Format("playlistSuggest.lastChecked", RelativeTime.Ago(_l, at, _vm.Now()))
            : _l["playlistSuggest.neverChecked"];
        _find.Content = _vm.IsScanning ? _l["playlistSuggest.searching"] : _l["playlistSuggest.find"];
        _find.IsEnabled = _vm.CanFind;

        RenderNotices();

        Ui.Show(_error, _vm.LoadFailed ? _l["playlistSuggest.loadFailed"] : _vm.ErrorKey is { } key ? _l[key] : null);
        Shown(_retry, _vm.LoadFailed && !_vm.IsLoading);
        Ui.Status(_status, _vm.IsLoading && _vm.Items.Count == 0 ? _l["playlistSuggest.loading"] : null);

        var dismissed = _vm.Status == PlaylistSuggestionStatus.Dismissed;
        Shown(_empty, _vm.IsEmpty);
        _emptyTitle.Text = dismissed ? _l["playlistSuggest.emptyDismissed"] : _l["playlistSuggest.emptyTitle"];
        Ui.Status(_emptyBody, dismissed ? null : _l["playlistSuggest.emptyBody"]);

        _cards.Children.Clear();
        foreach (var s in _vm.Items) _cards.Children.Add(Card(s));
        Shown(_loadMore, _vm.NextCursor != null && !_vm.IsLoading);
        _loadMore.IsEnabled = !_vm.IsLoadingMore;
    }

    private void RenderNotices()
    {
        _notices.Children.Clear();
        if (_vm.IsScanning) _notices.Children.Add(Notice(InfoBarSeverity.Informational, _l["playlistSuggest.searching"], null, null, "SuggestedPlaylistsScanning"));
        if (_vm.ScanFailed) _notices.Children.Add(Notice(InfoBarSeverity.Error, _l["playlistSuggest.scanFailed"], _l["playlistSuggest.tryAgain"], () => Ui.Observe(_vm.FindAsync(), "FindAsync"), "SuggestedPlaylistsScanFailed"));
        if (_vm.Created is { } created)
        {
            var name = created.TitleIn(_l.Language);
            _notices.Children.Add(Notice(InfoBarSeverity.Success, _l.Format("playlistSuggest.created", Localizer.Isolate(name)), _l["playlistSuggest.openPlaylist"], () => _openPlaylist(created), "SuggestedPlaylistsCreated"));
        }
        Shown(_notices, _notices.Children.Count > 0);
    }

    private static InfoBar Notice(InfoBarSeverity severity, string message, string? action, Action? click, string id)
    {
        var bar = new InfoBar { Severity = severity, IsClosable = false, IsOpen = true, Message = message };
        AutomationProperties.SetAutomationId(bar, id);
        if (action != null && click != null) bar.ActionButton = Ui.Button(action, click);
        return bar;
    }

    private FrameworkElement Card(PlaylistSuggestionSummary s)
    {
        var body = new StackPanel { Spacing = 12 };
        var top = new Grid { ColumnSpacing = 14, RowSpacing = 12 };
        var previews = Previews(s);
        var info = new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        if (_narrow)
        {
            top.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            top.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(info, 1);
        }
        else
        {
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(info, 1);
        }
        top.Children.Add(previews);

        var metaRow = new WrapRow();
        metaRow.Children.Add(KindChip(s.Kind));
        var meta = Ui.Text(_l.Join(
            _l.CountNoun(s.MemberCount, "playlistSuggest.videos"),
            s.Numbers is { } n ? _l.Format("playlistSuggest.numberRange", n.First, n.Last) : null), dim: true);
        meta.VerticalAlignment = VerticalAlignment.Center;
        metaRow.Children.Add(meta);
        info.Children.Add(metaRow);

        info.Children.Add(new TextBlock
        {
            Text = Localizer.Isolate(s.TitleFor(_l.Language)),
            Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
            FontSize = 18,
            TextWrapping = TextWrapping.Wrap,
        });
        if (s.OtherTitleFor(_l.Language) is { } other)
        {
            // The other language on its own line, isolated so it never reorders the page's own text (web <bdi>).
            info.Children.Add(Ui.Text(Localizer.Isolate(other), dim: true));
        }

        var actions = Ui.Row();
        var busy = _vm.BusyId != null;
        var title = s.TitleFor(_l.Language);
        if (s.Dismissed)
        {
            var again = Ui.Button(_l["playlistSuggest.showAgain"], () => _vm.RestoreAsync(s), accent: true, name: _l["playlistSuggest.showAgain"] + ": " + title, id: "SuggestionShowAgain-" + s.Id);
            again.IsEnabled = !busy;
            actions.Children.Add(again);
        }
        else
        {
            var label = _l[_vm.ReviewingId == s.Id ? "playlistSuggest.hide" : "playlistSuggest.review"];
            actions.Children.Add(Ui.Button(label, () => _vm.ReviewAsync(s.Id), accent: true, name: label + ": " + title, id: "SuggestionReview-" + s.Id));
            var notNow = Ui.Button(_l["playlistSuggest.notNow"], () => _vm.DismissAsync(s), name: _l["playlistSuggest.notNow"] + ": " + title, id: "SuggestionNotNow-" + s.Id);
            notNow.IsEnabled = !busy && !_vm.IsCreating;
            actions.Children.Add(notNow);
        }
        info.Children.Add(actions);
        top.Children.Add(info);
        body.Children.Add(top);

        if (_vm.ReviewingId == s.Id) body.Children.Add(ReviewSection());
        return LanternGlass.Card(body);
    }

    private FrameworkElement Previews(PlaylistSuggestionSummary s)
    {
        var grid = new Grid { RowSpacing = 6, ColumnSpacing = 6, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (var i = 0; i < 4; i++)
        {
            var p = i < s.Previews.Count ? s.Previews[i] : null;
            var thumb = PlaylistsPage.Thumb(p?.ThumbnailUrl, 96, 54);
            Grid.SetColumn(thumb, i % 2);
            Grid.SetRow(thumb, i / 2);
            grid.Children.Add(thumb);
        }
        return grid;
    }

    private FrameworkElement KindChip(PlaylistSuggestionKind kind)
    {
        var series = kind == PlaylistSuggestionKind.Series;
        return new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 2, 8, 3),
            VerticalAlignment = VerticalAlignment.Center,
            Background = series ? LanternGlass.Brush(LanternGlass.Gold, HighContrastRole.Highlight) : Ui.Brush("ControlFillColorSecondaryBrush"),
            BorderThickness = new Thickness(1),
            BorderBrush = series ? LanternGlass.Brush(LanternGlass.Gold, HighContrastRole.Highlight) : Ui.Brush("CardStrokeColorDefaultBrush"),
            Child = new TextBlock
            {
                Text = _l[series ? "playlistSuggest.kindSeries" : "playlistSuggest.kindTopic"],
                FontSize = 12,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = series ? LanternGlass.Brush(LanternGlass.Night, HighContrastRole.HighlightText) : Ui.Brush("TextFillColorSecondaryBrush"),
            },
        };
    }

    private FrameworkElement ReviewSection()
    {
        var box = new StackPanel { Spacing = 14, Padding = new Thickness(0, 12, 0, 0), BorderThickness = new Thickness(0, 1, 0, 0), BorderBrush = Ui.Brush("DividerStrokeColorDefaultBrush") };
        if (_vm.IsLoadingReview)
        {
            box.Children.Add(Ui.Text(_l["playlistSuggest.loading"], dim: true));
            return box;
        }
        if (_vm.ReviewFailed || _vm.Review is not { } review)
        {
            var failed = Ui.Bar(InfoBarSeverity.Error);
            Ui.Show(failed, _l["playlistSuggest.loadFailed"]);
            box.Children.Add(failed);
            box.Children.Add(Ui.Button(_l["playlistSuggest.tryAgain"], () =>
            {
                var id = _vm.ReviewingId;
                _vm.CloseReview();
                if (id != null) Ui.Observe(_vm.ReviewAsync(id), "ReviewAsync");
            }));
            return box;
        }

        var names = new Grid { ColumnSpacing = 12, RowSpacing = 10 };
        var en = NameField(_l["playlistSuggest.titleEn"], _vm.NameEn, v => _vm.NameEn = v, rtl: false, "SuggestionNameEn");
        var ar = NameField(_l["playlistSuggest.titleAr"], _vm.NameAr, v => _vm.NameAr = v, rtl: true, "SuggestionNameAr");
        if (_narrow)
        {
            names.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            names.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(ar, 1);
        }
        else
        {
            names.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            names.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(ar, 1);
        }
        names.Children.Add(en);
        names.Children.Add(ar);
        box.Children.Add(names);

        var visibility = new RadioButtons { Header = _l["playlistSuggest.visibility"], MaxColumns = 3 };
        foreach (var v in Visibilities) visibility.Items.Add(_l["playlistSuggest." + StudioPlaylists.Key(v)]);
        visibility.SelectedIndex = Array.IndexOf(Visibilities, _vm.Visibility);
        AutomationProperties.SetAutomationId(visibility, "SuggestionVisibility");
        visibility.SelectionChanged += (_, _) =>
        {
            if (visibility.SelectedIndex >= 0 && Visibilities[visibility.SelectedIndex] != _vm.Visibility) _vm.Visibility = Visibilities[visibility.SelectedIndex];
        };
        box.Children.Add(visibility);

        var membersHead = new Grid { ColumnSpacing = 8 };
        membersHead.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        membersHead.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        membersHead.Children.Add(new TextBlock { Text = _l["playlistSuggest.videosHeading"], FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        var all = new CheckBox { Content = _l["playlistSuggest.selectAll"], IsChecked = _vm.AllTicked, MinWidth = 0 };
        AutomationProperties.SetAutomationId(all, "SuggestionSelectAll");
        all.Click += (_, _) => _vm.ToggleAll();
        Grid.SetColumn(all, 1);
        membersHead.Children.Add(all);
        box.Children.Add(membersHead);

        var columns = _narrow ? 1 : 2;
        var grid = new Grid { ColumnSpacing = 10, RowSpacing = 8 };
        for (var c = 0; c < columns; c++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var r = 0; r < (review.Members.Count + columns - 1) / columns; r++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (var i = 0; i < review.Members.Count; i++)
        {
            var row = MemberRow(review.Members[i]);
            Grid.SetColumn(row, i % columns);
            Grid.SetRow(row, i / columns);
            grid.Children.Add(row);
        }
        box.Children.Add(grid);
        if (review.MoreCount > 0) box.Children.Add(Ui.Text(_l.Format("playlistSuggest.more", review.MoreCount), dim: true));

        if (_vm.ReviewProblemKey is { } problem)
        {
            var bar = Ui.Bar(InfoBarSeverity.Error);
            Ui.Show(bar, _l[problem]);
            box.Children.Add(bar);
        }

        var create = Ui.Button(
            _vm.IsCreating ? _l["playlistSuggest.creating"] : _l.Format("playlistSuggest.createCount", _vm.TickedCount),
            () => _vm.CreateAsync(),
            accent: true,
            name: _l["playlistSuggest.create"],
            id: "SuggestionCreate");
        create.IsEnabled = _vm.CanCreate;
        box.Children.Add(create);
        return box;
    }

    private static TextBox NameField(string header, string value, Action<string> set, bool rtl, string id)
    {
        var box = new TextBox
        {
            Header = header,
            Text = value,
            MaxLength = 150,
            FlowDirection = rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
        };
        AutomationProperties.SetAutomationId(box, id);
        box.TextChanged += (_, _) => set(box.Text);
        return box;
    }

    private FrameworkElement MemberRow(PlaylistSuggestionMember m)
    {
        var on = _vm.IsTicked(m.Id);
        var title = m.TitleFor(_l.Language);
        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var check = new CheckBox { MinWidth = 0, IsChecked = on, IsEnabled = !_vm.IsCreating, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(check, title);
        AutomationProperties.SetAutomationId(check, "SuggestionMember-" + m.Id);
        check.Click += (_, _) => _vm.ToggleMember(m.Id);
        grid.Children.Add(check);

        var thumbHost = new Grid();
        thumbHost.Children.Add(PlaylistsPage.Thumb(m.ThumbnailUrl, 96, 54));
        if (m.DurationSeconds is double d)
        {
            thumbHost.Children.Add(new Border
            {
                Background = LanternGlass.Res("StudioPageBrush"),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(4, 0, 4, 1),
                Margin = new Thickness(3),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Child = new TextBlock { Text = _l.Duration(d), FontSize = 11, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = LanternGlass.Res("StudioTextBrush") },
            });
        }
        Grid.SetColumn(thumbHost, 1);
        grid.Children.Add(thumbHost);

        var text = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
        if (m.Number is { } n) text.Children.Add(new TextBlock { Text = _l.Format("playlistSuggest.number", n), FontSize = 12, Foreground = Ui.Brush("TextFillColorSecondaryBrush") });
        text.Children.Add(new TextBlock { Text = Localizer.Isolate(title), TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis });
        if (Badges(m) is { } badges) text.Children.Add(badges);
        Grid.SetColumn(text, 2);
        grid.Children.Add(text);

        return new Border
        {
            Child = grid,
            Padding = new Thickness(8, 6, 8, 6),
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            BorderBrush = on ? LanternGlass.Brush(LanternGlass.Gold, HighContrastRole.Highlight) : Ui.Brush("CardStrokeColorDefaultBrush"),
            Background = Ui.Brush("CardBackgroundFillColorSecondaryBrush"),
        };
    }

    private FrameworkElement? Badges(PlaylistSuggestionMember m)
    {
        var labels = new List<string>();
        if (m.Visibility == PlaylistSuggestVisibility.Private) labels.Add(_l["playlistSuggest.privateBadge"]);
        if (m.Visibility == PlaylistSuggestVisibility.Unlisted) labels.Add(_l["playlistSuggest.unlistedBadge"]);
        if (m.IsDraft) labels.Add(_l["playlistSuggest.draftBadge"]);
        if (m.ScheduledPublishAt != null) labels.Add(_l["playlistSuggest.scheduledBadge"]);
        if (m.IsShort) labels.Add(_l["playlistSuggest.shortBadge"]);
        foreach (var p in m.Playlists.Take(2)) labels.Add(_l.Format("playlistSuggest.inPlaylist", Localizer.Isolate(p.Title)));
        if (labels.Count == 0) return null;
        var row = new WrapRow();
        foreach (var text in labels)
        {
            row.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(6, 1, 6, 2),
                Background = Ui.Brush("ControlFillColorSecondaryBrush"),
                Child = new TextBlock { Text = text, FontSize = 12, Foreground = Ui.Brush("TextFillColorSecondaryBrush"), TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 220 },
            });
        }
        return row;
    }
}
