using System.Collections.Specialized;
using System.ComponentModel;
using System.Runtime.InteropServices;
using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Theme;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.Studio.Posts;
using AlUmmahNow.Studio.Shell;
using AlUmmahNow.Studio.Upload;
using AlUmmahNow.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media.Imaging;

namespace AlUmmahNow.Studio.WindowsApp;

/// <summary>
/// Content → Posts, as the web's PostsTab and PostForm: Published / Scheduled, search, the type filter and the posts
/// (Publish now, View, Edit, Delete with Undo); New post and Edit with every type's fields and the settings (schedule,
/// language, visibility, allow comments).
/// </summary>
internal sealed class PostsPage
{
    private readonly Localizer _l;
    private readonly PostsViewModel _vm;
    private readonly string _shortLinkHost;
    private readonly Action<string> _open;
    private readonly Func<bool, bool, Task<IReadOnlyList<string>>> _pick;
    private readonly Grid _host = new();
    private readonly ScrollViewer _listView;
    private readonly RadioButtons _tabs;
    private readonly TextBox _search;
    private readonly ComboBox _filter;
    private readonly InfoBar _notice = Ui.Bar(InfoBarSeverity.Success);
    private readonly TextBlock _status = Ui.Text("", dim: true);
    private readonly StackPanel _failed = new() { Spacing = 8, Visibility = Visibility.Collapsed };
    private readonly StackPanel _empty = new() { Spacing = 10, Margin = new Thickness(0, 32, 0, 0), Visibility = Visibility.Collapsed };
    private readonly TextBlock _emptyText = Ui.Text("", dim: true);
    private readonly Button _createFirst;
    private readonly StackPanel _list = new() { Spacing = 12 };
    private readonly Button _more;
    private ComposerView? _composerView;
    private bool _syncing;

    private static readonly PostKind?[] Filters = new PostKind?[] { null }.Concat(StudioPosts.FilterKinds.Select(k => (PostKind?)k)).ToArray();

    /// <param name="pick">The file dialog: (several, GIF only) → the chosen files' paths.</param>
    public PostsPage(Localizer l, PostsViewModel vm, string shortLinkHost, Action<string> open, Func<bool, bool, Task<IReadOnlyList<string>>> pick)
    {
        _l = l;
        _vm = vm;
        _shortLinkHost = shortLinkHost;
        _open = open;
        _pick = pick;
        Root = _host;

        var page = new StackPanel { Spacing = 12, Padding = new Thickness(20) };
        var head = new Grid { ColumnSpacing = 12 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var heading = Ui.Heading(l["studio.posts.managePosts"]);
        heading.Margin = new Thickness(0);
        head.Children.Add(heading);
        var add = Ui.Button(l["studio.posts.newPost"], () => _vm.New(), accent: true, id: "PostsNew");
        add.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(add, 1);
        head.Children.Add(add);
        page.Children.Add(head);

        var bar = new Grid { ColumnSpacing = 10 };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _tabs = new RadioButtons { MaxColumns = 2, SelectedIndex = 0 };
        _tabs.Items.Add(l["studio.posts.published"]);
        _tabs.Items.Add(l["studio.posts.scheduled"]);
        AutomationProperties.SetName(_tabs, l["studio.posts.statusLabel"]);
        AutomationProperties.SetAutomationId(_tabs, "PostsStatus");
        _tabs.SelectionChanged += (_, _) =>
        {
            if (!_syncing && _tabs.SelectedIndex >= 0) _vm.Tab = _tabs.SelectedIndex == 1 ? PostState.Scheduled : PostState.Published;
        };
        bar.Children.Add(_tabs);
        _search = new TextBox { PlaceholderText = l["studio.posts.searchPosts"], TextReadingOrder = TextReadingOrder.DetectFromContent, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(_search, l["studio.posts.searchPosts"]);
        AutomationProperties.SetAutomationId(_search, "PostsSearch");
        _search.TextChanged += (_, _) => _vm.Search = _search.Text;
        Grid.SetColumn(_search, 1);
        bar.Children.Add(_search);
        _filter = new ComboBox
        {
            ItemsSource = Filters.Select(k => k == null ? l["studio.posts.allTypes"] : l["studio.posts.type." + StudioPosts.Key(k.Value)]).ToList(),
            SelectedIndex = 0, MinWidth = 150, VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationProperties.SetName(_filter, l["studio.posts.filterByType"]);
        _filter.SelectionChanged += (_, _) =>
        {
            if (!_syncing && _filter.SelectedIndex >= 0) _vm.KindFilter = Filters[_filter.SelectedIndex];
        };
        Grid.SetColumn(_filter, 2);
        bar.Children.Add(_filter);
        page.Children.Add(bar);

        _notice.IsClosable = true;
        _notice.CloseButtonClick += (_, _) => _vm.DismissNotice();
        page.Children.Add(_notice);
        page.Children.Add(_status);
        var failedText = Ui.Text(l["studio.posts.loadFailed"]);
        failedText.Foreground = LanternGlass.Res("StudioDangerBrush");
        _failed.Children.Add(failedText);
        _failed.Children.Add(Ui.Button(l["action.retry"], () => _vm.LoadAsync(), id: "PostsRetry"));
        page.Children.Add(_failed);
        _emptyText.HorizontalAlignment = HorizontalAlignment.Center;
        _empty.Children.Add(_emptyText);
        _createFirst = Ui.Button(l["studio.posts.createFirstPost"], () => _vm.New(), accent: true, id: "PostsCreateFirst");
        _createFirst.HorizontalAlignment = HorizontalAlignment.Center;
        _empty.Children.Add(_createFirst);
        page.Children.Add(_empty);
        page.Children.Add(_list);
        _more = Ui.Button(l["studio.posts.loadMore"], () => _vm.LoadAsync(more: true), id: "PostsMore");
        _more.HorizontalAlignment = HorizontalAlignment.Center;
        page.Children.Add(_more);
        _listView = new ScrollViewer { Content = page };
        _host.Children.Add(_listView);

        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PostsViewModel.Composer)) ShowComposer();
            else Render(e.PropertyName);
        };
        _host.Loaded += (_, _) =>
        {
            if (_vm.Items.Count == 0 && !_vm.IsLoading && !_vm.LoadFailed) Ui.Observe(_vm.LoadAsync(), "LoadAsync");
        };
        Render();
    }

    public FrameworkElement Root { get; }

    internal ComposerView? Composer => _composerView;

    /// <summary>The picked post type's tile: its title and help line can be read on its fill; null with no tile picked on screen (CI's scenarios ask).</summary>
    public bool? TypeTileIsReadable => _composerView?.TypeTileIsReadable;

    private void ShowComposer()
    {
        _composerView?.Detach();
        _composerView = null;
        _host.Children.Clear();
        if (_vm.Composer is { } composer)
        {
            _composerView = new ComposerView(_l, composer, () => _vm.CloseComposer(), _pick, _open);
            _host.Children.Add(_composerView.Root);
        }
        else
        {
            _host.Children.Add(_listView);
            Render();
        }
    }

    private static void Shown(UIElement e, bool shown) => e.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;

    private void Render(string? changed = null)
    {
        _syncing = true;
        try
        {
            _tabs.SelectedIndex = _vm.Tab == PostState.Scheduled ? 1 : 0;
            _filter.SelectedIndex = Array.IndexOf(Filters, _vm.KindFilter);
        }
        finally
        {
            _syncing = false;
        }
        _notice.Severity = _vm.NoticeIsError ? InfoBarSeverity.Error : InfoBarSeverity.Success;
        if (_vm.CanUndo)
        {
            var undo = Ui.Button(_vm.IsUndoing ? _l["studio.posts.undoing"] : _l["studio.posts.undo"], () => _vm.UndoAsync(), id: "PostsUndo");
            undo.IsEnabled = !_vm.IsUndoing;
            _notice.ActionButton = undo;
        }
        else
        {
            _notice.ActionButton = null;
        }
        Ui.Show(_notice, _vm.NoticeKey is { } key ? _l[key] : null);
        Ui.Status(_status, _vm.IsLoading ? _l["state.loading"] : null);
        Shown(_failed, _vm.LoadFailed && !_vm.IsLoading);
        Shown(_empty, _vm.IsEmpty);
        _emptyText.Text = _l[_vm.IsFiltering ? "studio.posts.noResultsFound" : "studio.posts.noPostsYet"];
        Shown(_createFirst, !_vm.IsFiltering);
        Shown(_more, _vm.HasMore && !_vm.IsLoading);
        _more.IsEnabled = !_vm.IsLoadingMore;
        if (changed is null or nameof(PostsViewModel.Items) or nameof(PostsViewModel.BusyId) or nameof(PostsViewModel.IsLoading))
        {
            _list.Children.Clear();
            if (!_vm.IsLoading) foreach (var post in _vm.Items) _list.Children.Add(Card(post));
        }
    }

    private FrameworkElement Card(StudioPost post)
    {
        var body = new StackPanel { Spacing = 8 };
        var top = new Grid { ColumnSpacing = 6 };
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var badges = Ui.Row(6);
        badges.Children.Add(Badge(_l["studio.posts.type." + StudioPosts.Key(post.Kind)], null));
        badges.Children.Add(Badge(_l[post.State == PostState.Scheduled ? "studio.posts.scheduled" : "studio.posts.published"],
            post.State == PostState.Scheduled ? global::Windows.UI.Color.FromArgb(0xFF, 0x1D, 0x4E, 0xD8) : global::Windows.UI.Color.FromArgb(0xFF, 0x15, 0x80, 0x3D)));
        if (post.Pinned) badges.Children.Add(Badge(_l["studio.posts.pinned"], null));
        top.Children.Add(badges);
        var busy = _vm.BusyId == post.Id;
        if (post.State == PostState.Scheduled && post.ScheduledAt != null)
        {
            var now = Ui.Button(_l["studio.posts.publishNow"], () => _vm.PublishNowAsync(post), id: "PostPublishNow");
            now.IsEnabled = !busy;
            Grid.SetColumn(now, 1);
            top.Children.Add(now);
        }
        var menu = Actions(post, busy);
        Grid.SetColumn(menu, 2);
        top.Children.Add(menu);
        body.Children.Add(top);

        var text = post.Summary.Trim().Length > 0 ? post.Summary : _l["studio.posts.noContent"];
        body.Children.Add(new TextBlock
        {
            Text = text, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis,
            TextReadingOrder = TextReadingOrder.DetectFromContent,
        });

        var meta = Ui.Row(14);
        var when = post.State == PostState.Scheduled && post.ScheduledAt is { } at
            ? _l.Format("studio.posts.scheduledFor", _l.DateTime(at))
            : RelativeTime.Ago(_l, post.CreatedAt, _vm.Now());
        meta.Children.Add(Meta("", when, null));
        meta.Children.Add(Meta("", _l.Compact(post.Views), _l["studio.posts.views"]));
        meta.Children.Add(Meta("", _l.Compact(post.Likes), _l["studio.posts.likes"]));
        meta.Children.Add(Meta("", _l.Compact(post.Comments), _l["studio.posts.comments"]));
        body.Children.Add(meta);
        var card = LanternGlass.Card(body);
        AutomationProperties.SetAutomationId(card, "Post-" + post.Id);
        return card;
    }

    /// <summary>A badge: the type (neutral) or the status (green published, blue scheduled, white text).</summary>
    private static Border Badge(string text, global::Windows.UI.Color? color) => new()
    {
        Padding = new Thickness(10, 2, 10, 2),
        CornerRadius = new CornerRadius(10),
        BorderThickness = new Thickness(1),
        BorderBrush = LanternGlass.Brush(Microsoft.UI.Colors.Transparent, HighContrastRole.Text),
        VerticalAlignment = VerticalAlignment.Center,
        Background = color is { } c ? LanternGlass.Brush(c, HighContrastRole.Window) : LanternGlass.Res("StudioSelectedBrush"),
        Child = new TextBlock
        {
            Text = text, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = color != null ? LanternGlass.Brush(Microsoft.UI.Colors.White, HighContrastRole.Text) : LanternGlass.Res("StudioMutedBrush"),
        },
    };

    private static FrameworkElement Meta(string glyph, string text, string? name)
    {
        var row = Ui.Row(4);
        row.Children.Add(new FontIcon { Glyph = glyph, FontSize = 13, Foreground = LanternGlass.Res("StudioMutedBrush") });
        row.Children.Add(new TextBlock { Text = text, Foreground = LanternGlass.Res("StudioMutedBrush") });
        if (name != null) AutomationProperties.SetName(row, name + ": " + text);
        return row;
    }

#if DEMO_HOOKS
    private readonly Dictionary<string, Button> _menus = new();
#endif

    private FrameworkElement Actions(StudioPost post, bool busy)
    {
        // Anchored to its ⋯ button: it opens below it, and WinUI flips it above only when there is no room below. Left
        // to the default it opened above the first row, over the toolbar and New post. It hangs from the button's
        // outer edge into the page (WinUI does not mirror edge alignment in Arabic), so it stays inside the window. Its
        // own popup window, not one inside Studio's: inside, the next row's ⋯ button drew over the menu.
        var flyout = new MenuFlyout
        {
            Placement = _l.IsRtl ? FlyoutPlacementMode.BottomEdgeAlignedLeft : FlyoutPlacementMode.BottomEdgeAlignedRight,
        };
        if (ShortLinks.Post(post.Id, _shortLinkHost, _l.Language) is { } link)
        {
            var view = new MenuFlyoutItem { Text = _l["studio.posts.viewPost"], Icon = new FontIcon { Glyph = "" } };
            view.Click += (_, _) => _open(link);
            flyout.Items.Add(view);
        }
        if (StudioShareLinks.Post(post, _shortLinkHost, _l.Language) is { } share)
        {
            var shareItem = new MenuFlyoutItem { Text = _l["studio.share"], Icon = new FontIcon { Glyph = "\uE72D" } };
            AutomationProperties.SetAutomationId(shareItem, "PostShare-" + post.Id);
            shareItem.Click += (_, _) =>
            {
                Ui.Copy(share);
                _vm.LinkCopied();
            };
            flyout.Items.Add(shareItem);
        }
        var edit = new MenuFlyoutItem { Text = _l["studio.posts.editPost"], Icon = new FontIcon { Glyph = "" } };
        edit.Click += (_, _) => _vm.Edit(post);
        flyout.Items.Add(edit);
        var delete = new MenuFlyoutItem { Text = busy ? _l["studio.posts.deleting"] : _l["studio.posts.deletePost"], Icon = new FontIcon { Glyph = "" }, IsEnabled = !busy };
        delete.Click += (_, _) => Ui.Observe(_vm.DeleteAsync(post), "DeleteAsync");
        flyout.Items.Add(delete);
        var button = new Button { Content = new FontIcon { Glyph = "", FontSize = 14 }, Flyout = flyout, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(button, _l["studio.posts.postActions"]);
        AutomationProperties.SetAutomationId(button, "PostActions");
        ToolTipService.SetToolTip(button, _l["studio.posts.postActions"]);
#if DEMO_HOOKS
        _menus[post.Id] = button;
#endif
        return button;
    }

#if DEMO_HOOKS
    /// <summary>Review scenes: posts, posts-scheduled, posts-new, posts-poll, posts-image, posts-edit, posts-locked, posts-deleted, posts-share.</summary>
    public async Task<bool> RunSceneAsync(string scene)
    {
        await _vm.LoadAsync();
        switch (scene)
        {
            case "posts-scheduled":
                _vm.Tab = PostState.Scheduled;
                for (var i = 0; i < 200 && (_vm.IsLoading || _vm.Items.Count == 0); i++) await Task.Delay(25);
                return _vm.Items.Count > 0 && _vm.Items.All(p => p.State == PostState.Scheduled);
            case "posts-share":
            {
                // The first published post's menu, open on Share (View, Share, Edit, Delete).
                if (_vm.Items.FirstOrDefault(p => p.State == PostState.Published) is not { } first) return false;
                for (var i = 0; i < 200 && !_menus.ContainsKey(first.Id); i++) await Task.Delay(25);
                if (!_menus.TryGetValue(first.Id, out var menu) || menu.Flyout is not { } flyout) return false;
                flyout.ShowAt(menu);
                // The menu hangs from its button: its top at or below the button's bottom (room below on 1440x900),
                // and wholly inside the window. Waits for the menu to be laid out (its popup opens before it is).
                if (menu.XamlRoot is not { } root) return false;
                var button = menu.TransformToVisual(null).TransformBounds(new global::Windows.Foundation.Rect(0, 0, menu.ActualWidth, menu.ActualHeight));
                for (var i = 0; i < 200; i++)
                {
                    var open = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(root)
                        .Select(p => p.Child as FrameworkElement)
                        .FirstOrDefault(c => c is { ActualHeight: > 0 });
                    if (open != null)
                    {
                        var at = open.TransformToVisual(null).TransformBounds(new global::Windows.Foundation.Rect(0, 0, open.ActualWidth, open.ActualHeight));
                        return at.Top >= button.Bottom - 1 && at.Left >= -0.5 && at.Right <= root.Size.Width + 0.5;
                    }
                    await Task.Delay(25);
                }
                return false;
            }
            case "posts-deleted":
                if (_vm.Items.ElementAtOrDefault(1) is not { } second) return false;
                await _vm.DeleteAsync(second);
                return _vm.CanUndo;
            case "posts-sources":
            {
                // Find a source on a text draft: the passages found, the first with its context.
                if (_vm.New() is not { } c) return false;
                c.Kind = PostKind.Text;
                c.Text = _l.Language == "ar" ? "الصبر عند المصيبة" : "Patience in hardship";
                _composerView?.Refresh();
                return _composerView != null && await _composerView.OpenSourcesAsync();
            }
            case "posts-new":
                return _vm.New() is { Kind: null };
            case "posts-poll":
            {
                if (_vm.New() is not { } c) return false;
                c.Kind = PostKind.Poll;
                c.PollQuestion = _l.Language == "ar" ? "ما موضوع الحلقة القادمة؟" : "Which topic should the next halaqa cover?";
                c.PollOptions[0].Text = _l.Language == "ar" ? "آداب طلب العلم" : "Etiquette of seeking knowledge";
                c.PollOptions[1].Text = _l.Language == "ar" ? "سيرة الصحابة" : "Lives of the Companions";
                c.AddPollOption();
                _composerView?.Refresh();
                return c.PollOptions.Count == 3;
            }
            case "posts-image":
            {
                if (_vm.New() is not { } c) return false;
                c.Kind = PostKind.Image;
                var logo = AlUmmahNow.Studio.Demo.DemoStudioServices.LogoBytes();
                c.AddImages(new[] { new PostFile("masjid-1.png", "image/png", logo), new PostFile("masjid-2.png", "image/png", logo) });
                c.Images[0].Caption = _l.Language == "ar" ? "ليلة الأمس في المسجد" : "Last night at the masjid";
                _composerView?.Refresh();
                return c.Images.Count == 2;
            }
            case "posts-edit":
                return _vm.Items.FirstOrDefault(p => p.Kind == PostKind.Article) is { } article && _vm.Edit(article) is { IsContentLocked: false };
            case "posts-locked":
                return _vm.Items.FirstOrDefault(p => p.Kind == PostKind.Poll) is { } poll && _vm.Edit(poll) is { IsContentLocked: true };
            default:
                return _vm.Items.Count > 0;
        }
    }
#endif

    /// <summary>New post or a post's Edit page (web PostForm).</summary>
    internal sealed class ComposerView
    {
        private readonly Localizer _l;
        private readonly PostComposerViewModel _vm;
        private readonly Func<bool, bool, Task<IReadOnlyList<string>>> _pick;
        private readonly Action<string> _open;
        private readonly StackPanel _typeSection = new() { Spacing = 10 };
        private readonly TextBlock _typeError = Ui.Text("");
        private readonly StackPanel _content = new() { Spacing = 10 };
        private readonly FrameworkElement _contentCard;
        private readonly StackPanel _settings = new() { Spacing = 12 };
        private readonly TextBlock _error = Ui.Text("");
        private readonly Button _primary;
        private readonly Button _publishNow;
        private readonly StackPanel _scheduleBox = new() { Spacing = 6 };
        private readonly TextBlock _scheduleProblem = Ui.Text("");
        private readonly Dictionary<PostKind, ToggleButton> _typeButtons = new();
        private readonly Dictionary<PostKind, (TextBlock Title, TextBlock Help)> _typeTexts = new();
        private bool _syncing;

        private TextBlock? _imagesProblem;
        private TextBlock? _gifProblem;
        private TextBlock? _remaining;
        private TextBlock? _linkState;
        private Button? _linkFetch;
        private TextBlock? _slotProblem;

        public ComposerView(Localizer l, PostComposerViewModel vm, Action back, Func<bool, bool, Task<IReadOnlyList<string>>> pick, Action<string> open)
        {
            _l = l;
            _vm = vm;
            _pick = pick;
            _open = open;
            var page = new StackPanel { Spacing = 14, Padding = new Thickness(20) };
            Root = new ScrollViewer { Content = page };

            var backButton = new HyperlinkButton { Content = l["studio.posts.back"] };
            backButton.Click += (_, _) => back();
            AutomationProperties.SetAutomationId(backButton, "PostsBack");
            page.Children.Add(backButton);

            var head = new Grid { ColumnSpacing = 8 };
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var heading = Ui.Heading(l[vm.IsEditing ? "studio.posts.editHeading" : "studio.posts.newPost"]);
            heading.Margin = new Thickness(0);
            head.Children.Add(heading);
            _publishNow = Ui.Button(l["studio.posts.publishNow"], () => _vm.SaveAsync(publishNow: true), id: "PostEditPublishNow");
            _publishNow.Visibility = vm.IsScheduledPost ? Visibility.Visible : Visibility.Collapsed;
            Grid.SetColumn(_publishNow, 1);
            head.Children.Add(_publishNow);
            _primary = Ui.Button("", () => _vm.IsEditing ? _vm.SaveAsync() : _vm.PublishAsync(), accent: true, id: vm.IsEditing ? "PostSave" : "PostPublish");
            Grid.SetColumn(_primary, 2);
            head.Children.Add(_primary);
            page.Children.Add(head);
            _error.Foreground = LanternGlass.Res("StudioDangerBrush");
            page.Children.Add(_error);

            var columns = new Grid { ColumnSpacing = 16 };
            columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
            columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 280 });
            var main = new StackPanel { Spacing = 16 };
            columns.Children.Add(main);
            var settingsCard = LanternGlass.Card(_settings);
            settingsCard.VerticalAlignment = VerticalAlignment.Top;
            Grid.SetColumn(settingsCard, 1);
            columns.Children.Add(settingsCard);
            page.Children.Add(columns);

            if (!vm.IsEditing)
            {
                _typeSection.Children.Add(Ui.Heading(l["studio.postForm.typeHeading"]));
                var grid = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 200, ItemHeight = 84 };
                AutomationProperties.SetName(grid, l["studio.posts.postType"]);
                foreach (var kind in PostComposerViewModel.NewKinds)
                {
                    var tile = new StackPanel { Spacing = 2 };
                    var title = new TextBlock { Text = l["studio.posts.kind." + StudioPosts.Key(kind)], FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = LanternGlass.Res("StudioTextBrush") };
                    tile.Children.Add(title);
                    // The tile's ink follows the tile: text and muted, or the on-gold ink once picked (muted text on the gold fill could not be read).
                    var help = new TextBlock { Text = l["studio.posts.kindHelp." + StudioPosts.Key(kind)], TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = LanternGlass.Res("StudioMutedBrush") };
                    tile.Children.Add(help);
                    _typeTexts[kind] = (title, help);
                    var button = new ToggleButton
                    {
                        Content = tile, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
                        HorizontalContentAlignment = HorizontalAlignment.Left, VerticalContentAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, 8, 8),
                    };
                    AutomationProperties.SetName(button, l["studio.posts.kind." + StudioPosts.Key(kind)]);
                    AutomationProperties.SetAutomationId(button, "PostType-" + StudioPosts.Key(kind));
                    var k = kind;
                    button.Click += (_, _) => { if (!_syncing) _vm.Kind = k; Status(); };
                    _typeButtons[kind] = button;
                    grid.Children.Add(button);
                }
                _typeSection.Children.Add(grid);
                _typeError.Foreground = LanternGlass.Res("StudioDangerBrush");
                _typeSection.Children.Add(_typeError);
                main.Children.Add(LanternGlass.Card(_typeSection));
            }
            _contentCard = LanternGlass.Card(_content);
            main.Children.Add(_contentCard);
            BuildSettings();

            _vm.PropertyChanged += OnChanged;
            _vm.Images.CollectionChanged += OnCollection;
            _vm.PollOptions.CollectionChanged += OnCollection;
            _vm.QuizOptions.CollectionChanged += OnCollection;
            _vm.Cards.CollectionChanged += OnCollection;
            Refresh();
        }

        public FrameworkElement Root { get; }

        public void Detach()
        {
            _vm.PropertyChanged -= OnChanged;
            _vm.Images.CollectionChanged -= OnCollection;
            _vm.PollOptions.CollectionChanged -= OnCollection;
            _vm.QuizOptions.CollectionChanged -= OnCollection;
            _vm.Cards.CollectionChanged -= OnCollection;
        }

        private void OnCollection(object? sender, NotifyCollectionChangedEventArgs e) => BuildContent();

        private static readonly HashSet<string> Rebuild = new()
        {
            nameof(PostComposerViewModel.Kind), nameof(PostComposerViewModel.Gif), nameof(PostComposerViewModel.ArticleCover),
            nameof(PostComposerViewModel.LinkImage), nameof(PostComposerViewModel.UploadingSlot), nameof(PostComposerViewModel.CorrectOptionId),
        };

        private void OnChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName is { } name && Rebuild.Contains(name)) BuildContent();
            // A preview filled the empty fields: show what it wrote in place, so typing never loses its field.
            else if (e.PropertyName == nameof(PostComposerViewModel.LinkPreview) && _vm.LinkPreview == LinkPreviewState.Done) ShowLinkFields();
            Status();
        }

        public void Refresh()
        {
            BuildContent();
            Status();
        }

        private static void Shown(UIElement e, bool shown) => e.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;

        /// <summary>The picked type's tile: every line of it can be read on what its button draws (CI's scenarios ask).</summary>
        public bool? TypeTileIsReadable => _typeButtons.FirstOrDefault(b => b.Value.IsChecked == true).Value is not { IsLoaded: true, ActualHeight: > 0 } picked ? null
            : LanternGlass.Presenter(picked) is { } drawn && ((StackPanel)picked.Content).Children.OfType<TextBlock>()
                .All(t => LanternGlass.IsReadable(t.Foreground ?? drawn.Foreground, drawn.Background));

        private void Status()
        {
            _syncing = true;
            try
            {
                foreach (var (kind, button) in _typeButtons)
                {
                    var picked = _vm.Kind == kind;
                    button.IsChecked = picked;
                    _typeTexts[kind].Title.Foreground = LanternGlass.Res(picked ? "StudioOnGoldBrush" : "StudioTextBrush");
                    _typeTexts[kind].Help.Foreground = LanternGlass.Res(picked ? "StudioOnGoldBrush" : "StudioMutedBrush");
                }
            }
            finally
            {
                _syncing = false;
            }
            // Source search answering later only shows the button: the fields being typed in stay
            if (_findSource != null) Shown(_findSource, _vm.SourcesEnabled);
            _primary.Content = _vm.IsBusy && !_vm.IsEditing ? _l["studio.posts.uploading"] : _l[_vm.PrimaryKey];
            _primary.IsEnabled = !_vm.IsBusy;
            _publishNow.IsEnabled = !_vm.IsBusy;
            var problem = _vm.Problem?.Text(_l);
            Ui.Status(_typeError, _vm.Kind == null ? problem : null);
            Ui.Status(_error, _vm.Kind != null || _vm.IsEditing ? problem : null);
            Shown(_scheduleBox, _vm.Later);
            Ui.Status(_scheduleProblem, _vm.ScheduleProblem?.Text(_l));
            if (_imagesProblem != null) Ui.Status(_imagesProblem, _vm.ImagesProblem?.Text(_l));
            if (_gifProblem != null) Ui.Status(_gifProblem, _vm.GifProblem?.Text(_l));
            if (_remaining != null) _remaining.Text = _l.Plural("studio.posts.remaining", StudioPosts.MaxText - _vm.Text.Length);
            if (_linkState != null)
            {
                Ui.Status(_linkState, _vm.LinkPreview switch
                {
                    LinkPreviewState.Loading => _l["studio.posts.linkFetching"],
                    LinkPreviewState.Done => _l["studio.posts.linkFetched"],
                    LinkPreviewState.Failed => _l["studio.posts.linkFetchFailed"],
                    _ => null,
                });
            }
            if (_linkFetch != null) _linkFetch.IsEnabled = _vm.CanFetchPreview;
            if (_slotProblem != null) Ui.Status(_slotProblem, _vm.SlotProblem?.Text(_l));
        }

        private void BuildSettings()
        {
            _settings.Children.Add(Ui.Heading(_l["studio.postForm.settings"]));
            if (_vm.ShowsSchedule)
            {
                var timing = new StackPanel { Spacing = 6 };
                timing.Children.Add(Ui.Text(_l["studio.posts.publishTiming"]));
                if (!_vm.IsEditing)
                {
                    var now = new RadioButton { Content = _l["studio.posts.publishNowOption"], GroupName = "post-timing", IsChecked = !_vm.Later };
                    var later = new RadioButton { Content = _l["studio.posts.scheduleOption"], GroupName = "post-timing", IsChecked = _vm.Later };
                    AutomationProperties.SetAutomationId(later, "PostScheduleLater");
                    now.Checked += (_, _) => _vm.Later = false;
                    later.Checked += (_, _) => _vm.Later = true;
                    timing.Children.Add(now);
                    timing.Children.Add(Ui.Text(_l["studio.posts.publishNowHelp"], dim: true));
                    timing.Children.Add(later);
                    timing.Children.Add(Ui.Text(_l["studio.posts.scheduleHelp"], dim: true));
                }
                var pick = new SchedulePick(_l, _vm.ScheduleAt, _vm.Now, lead: StudioPosts.ScheduleLead, tooSoonKey: "studio.posts.scheduleTooSoon");
                var picker = new SchedulePicker(_l, pick, () => _vm.ScheduleAt = pick.Value);
                _scheduleBox.Children.Add(picker.Root);
                _scheduleProblem.Foreground = LanternGlass.Res("StudioDangerBrush");
                _scheduleBox.Children.Add(_scheduleProblem);
                timing.Children.Add(_scheduleBox);
                _settings.Children.Add(timing);
            }

            if (!_vm.IsCmsArticle)
            {
                var language = new ComboBox
                {
                    Header = _l["studio.posts.postLanguage"], ItemsSource = new[] { _l["studio.posts.english"], _l["studio.posts.arabic"] },
                    SelectedIndex = _vm.Locale == "ar" ? 1 : 0, HorizontalAlignment = HorizontalAlignment.Stretch,
                };
                AutomationProperties.SetName(language, _l["studio.posts.postLanguage"]);
                language.SelectionChanged += (_, _) => _vm.Locale = language.SelectedIndex == 1 ? "ar" : "en";
                _settings.Children.Add(language);
                _settings.Children.Add(Ui.Text(_l["studio.posts.postLanguageHint"], dim: true));
            }

            var audiences = new[] { PostAudience.Public, PostAudience.Subscribers, PostAudience.Members };
            var visibility = new ComboBox
            {
                Header = _l["studio.postForm.visibility"], ItemsSource = audiences.Select(a => _l["studio.postForm." + StudioPosts.Key(a)]).ToList(),
                SelectedIndex = Array.IndexOf(audiences, _vm.Audience), HorizontalAlignment = HorizontalAlignment.Stretch,
            };
            AutomationProperties.SetName(visibility, _l["studio.postForm.visibility"]);
            visibility.SelectionChanged += (_, _) => { if (visibility.SelectedIndex >= 0) _vm.Audience = audiences[visibility.SelectedIndex]; };
            _settings.Children.Add(visibility);

            var comments = new ToggleSwitch { Header = _l["studio.postForm.allowComments"], IsOn = _vm.CommentsEnabled }.Labelled(k => _l[k]);
            AutomationProperties.SetName(comments, _l["studio.postForm.allowComments"]);
            comments.Toggled += (_, _) => _vm.CommentsEnabled = comments.IsOn;
            _settings.Children.Add(comments);
        }

        private bool Rtl => _vm.Locale == "ar";

        private FlowDirection Direction(bool? rtl = null) => rtl ?? Rtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

        private void BuildContent()
        {
            _content.Children.Clear();
            _imagesProblem = _gifProblem = _remaining = _linkState = _slotProblem = null;
            _linkFetch = null;
            _findSource = null;
            _linkFields.Clear();
            if (_vm.IsContentLocked)
            {
                Shown(_contentCard, true);
                if (_vm.IsCmsArticle)
                {
                    _content.Children.Add(Ui.Text(_l["studio.posts.articleManagedInCms"], dim: true));
                    return;
                }
                _content.Children.Add(Ui.Text(_l["studio.posts.lockedFields"], dim: true));
                _content.Children.Add(Area(_l["studio.posts.text"], _vm.Caption, v => _vm.Caption = v, StudioPosts.MaxText, 110));
                return;
            }
            if (_vm.Kind is not { } kind)
            {
                Shown(_contentCard, false);
                return;
            }
            Shown(_contentCard, true);
            _content.Children.Add(Ui.Heading(_l["studio.postForm.contentHeading"]));
            switch (kind)
            {
                case PostKind.Text:
                    var textArea = Area(_l["studio.postForm.content"], _vm.Text, v => _vm.Text = v, StudioPosts.MaxText, 260, _l["studio.postForm.contentPlaceholder"]);
                    _content.Children.Add(textArea);
                    FindSources(PostSourceField.Text, textArea);
                    _remaining = Ui.Text("", dim: true);
                    _content.Children.Add(_remaining);
                    break;
                case PostKind.Image:
                    ImageForm();
                    break;
                case PostKind.Poll:
                    ChoicesForm(poll: true);
                    break;
                case PostKind.Quiz:
                    ChoicesForm(poll: false);
                    break;
                case PostKind.Video:
                    _content.Children.Add(Field(_l["studio.postForm.videoId"], _vm.VideoId, v => _vm.VideoId = v, 64, _l["studio.postForm.videoIdPlaceholder"]));
                    _content.Children.Add(Ui.Text(_l["studio.postForm.videoIdHelp"], dim: true));
                    _content.Children.Add(Area(_l["studio.postForm.comment"], _vm.VideoComment, v => _vm.VideoComment = v, StudioPosts.MaxText, 100, _l["studio.postForm.commentPlaceholder"]));
                    break;
                case PostKind.Gif:
                    GifForm();
                    break;
                case PostKind.Article:
                    _content.Children.Add(Field(_l["studio.posts.title"] + " *", _vm.ArticleTitle, v => _vm.ArticleTitle = v, PostComposerViewModel.MaxTitle));
                    _content.Children.Add(Area(_l["studio.posts.excerpt"], _vm.ArticleExcerpt, v => _vm.ArticleExcerpt = v, PostComposerViewModel.MaxExcerpt, 70));
                    SlotField(PostImageSlot.ArticleCover, _l["studio.posts.cover"], _vm.ArticleCover);
                    _content.Children.Add(Ui.Text(_l["studio.posts.articleBodyHint"], dim: true));
                    var body = Area(_l["studio.posts.articleBody"] + " *", _vm.ArticleBody, v => _vm.ArticleBody = v, PostComposerViewModel.MaxArticleBody, 320);
                    body.FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Cascadia Mono, Consolas");
                    _content.Children.Add(body);
                    FindSources(PostSourceField.ArticleBody, body);
                    break;
                case PostKind.Link:
                    LinkForm();
                    break;
                case PostKind.Cards:
                    CardsForm();
                    break;
            }
        }

        // The link form's fields, brought up to the view model's text once a preview filled them
        private readonly List<Action> _linkFields = new();

        private void ShowLinkFields()
        {
            foreach (var show in _linkFields) show();
        }

        private Button? _findSource;

        /// <summary>Find a source (shown while source search is on): the selected text, else the draft, is the topic.</summary>
        private void FindSources(PostSourceField field, TextBox area)
        {
            var button = Ui.Button(_l["studio.sources.find"], () => Ui.Observe(OpenSources(field, area.SelectedText), "open post sources"), id: "PostFindSource");
            button.Content = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 6,
                Children = { new FontIcon { Glyph = "\uE82D", FontSize = 14 }, new TextBlock { Text = _l["studio.sources.find"] } },
            };
            AutomationProperties.SetName(button, _l["studio.sources.find"]);
            Shown(button, _vm.SourcesEnabled);
            _findSource = button;
            _content.Children.Add(button);
        }

        private Task OpenSources(PostSourceField field, string selected)
        {
            if (_vm.FindSources(field, selected) is not { } picker || Root.XamlRoot is not { } root) return Task.CompletedTask;
            picker.Inserted += (_, _) => BuildContent();
            return new SourcesDialog(_l, picker, _open, root).ShowAsync();
        }

#if DEMO_HOOKS
        /// <summary>Review scene posts-sources: Find a source opened on the draft and searched.</summary>
        internal async Task<bool> OpenSourcesAsync()
        {
            for (var i = 0; i < 200 && (!_vm.SourcesEnabled || Root.XamlRoot == null); i++) await Task.Delay(25);
            if (_vm.FindSources(PostSourceField.Text) is not { } picker || Root.XamlRoot is not { } root) return false;
            picker.Inserted += (_, _) => BuildContent();
            Ui.Observe(new SourcesDialog(_l, picker, _open, root).ShowAsync(), "open post sources scene");
            await picker.SearchAsync();
            if (picker.Results.FirstOrDefault() is { } first) await picker.ToggleContextAsync(first);
            return picker.Results.Count > 0;
        }
#endif

        private TextBox Field(string header, string value, Action<string> set, int max, string? placeholder = null, bool? rtl = null)
        {
            var box = new TextBox { Header = header, Text = value, MaxLength = max, PlaceholderText = placeholder ?? "", FlowDirection = Direction(rtl) };
            AutomationProperties.SetName(box, header);
            box.TextChanged += (_, _) => set(box.Text);
            return box;
        }

        private TextBox Area(string header, string value, Action<string> set, int max, double height, string? placeholder = null)
        {
            var box = Field(header, value, set, max, placeholder);
            box.AcceptsReturn = true;
            box.TextWrapping = TextWrapping.Wrap;
            box.MinHeight = height;
            return box;
        }

        private FrameworkElement Picture(byte[] data, double width, double height)
        {
            var bitmap = new BitmapImage { DecodePixelWidth = (int)(width * 2) };
            var picture = LanternGlass.Picture(bitmap, new CornerRadius(8));
            var unreadable = Ui.Text(_l["studio.posts.imageUnreadable"]);
            unreadable.HorizontalAlignment = HorizontalAlignment.Center;
            unreadable.VerticalAlignment = VerticalAlignment.Center;
            unreadable.Visibility = Visibility.Collapsed;
            var frame = new Grid { Width = width, Height = height, Children = { picture, unreadable } };
            Ui.Observe(LoadPictureAsync(), "load post preview image");
            return frame;

            async Task LoadPictureAsync()
            {
                try
                {
                    if (data.Length == 0) throw new InvalidDataException("The preview image is empty.");
                    using var input = new MemoryStream(data);
                    using var stream = input.AsRandomAccessStream();
                    await bitmap.SetSourceAsync(stream);
                }
                catch (Exception ex) when (ex is ArgumentException or COMException or IOException or InvalidOperationException or NotSupportedException)
                {
                    Log.For("posts").Warn("could not decode a post preview image", ex);
                    picture.Visibility = Visibility.Collapsed;
                    unreadable.Visibility = Visibility.Visible;
                }
            }
        }

        private static FrameworkElement Thumb(string? url, double width, double height)
        {
            FrameworkElement tile = Uri.TryCreate(url, UriKind.Absolute, out var uri)
                ? LanternGlass.Picture(new BitmapImage(uri) { DecodePixelWidth = (int)(width * 2) }, new CornerRadius(8))
                : new Border { CornerRadius = new CornerRadius(8), Background = LanternGlass.Brush(global::Windows.UI.Color.FromArgb(0xFF, 0x18, 0x44, 0x56), HighContrastRole.Window) };
            tile.Width = width;
            tile.Height = height;
            tile.HorizontalAlignment = HorizontalAlignment.Left;
            return tile;
        }

        private Button RemoveButton(string name, Action click)
        {
            var b = new Button { Content = new FontIcon { Glyph = "", FontSize = 12 }, Padding = new Thickness(6), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(6) };
            AutomationProperties.SetName(b, name);
            ToolTipService.SetToolTip(b, name);
            b.Click += (_, _) => click();
            return b;
        }

        private void ImageForm()
        {
            var head = new Grid();
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.Children.Add(Ui.Text(_l["studio.postForm.images"] + " " + _l.Format("studio.posts.count", _vm.Images.Count, StudioPosts.MaxImages)));
            if (_vm.Images.Count < StudioPosts.MaxImages)
            {
                var upload = Ui.Button(_l["studio.postForm.uploadImages"], () => PickAsync(multiple: true, gif: false, files => { _vm.AddImages(files); return Task.CompletedTask; }), id: "PostImagesUpload");
                Grid.SetColumn(upload, 1);
                head.Children.Add(upload);
            }
            _content.Children.Add(head);
            _imagesProblem = Ui.Text("");
            _imagesProblem.Foreground = LanternGlass.Res("StudioDangerBrush");
            _content.Children.Add(_imagesProblem);
            if (_vm.Images.Count == 0)
            {
                var empty = new StackPanel { Spacing = 4, Padding = new Thickness(24), HorizontalAlignment = HorizontalAlignment.Stretch };
                empty.Children.Add(new TextBlock { Text = _l["studio.postForm.noImages"], HorizontalAlignment = HorizontalAlignment.Center, Foreground = LanternGlass.Res("StudioMutedBrush") });
                empty.Children.Add(new TextBlock { Text = _l.Format("studio.posts.imageUploadHint", _l.Bytes(StudioPosts.MaxImageBytes)), HorizontalAlignment = HorizontalAlignment.Center, Foreground = LanternGlass.Res("StudioMutedBrush") });
                _content.Children.Add(new Border { Child = empty, BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(10), BorderBrush = LanternGlass.Res("StudioMutedBrush") });
                return;
            }
            var grid = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemWidth = 290, ItemHeight = 300 };
            foreach (var image in _vm.Images)
            {
                var card = new StackPanel { Spacing = 6, Margin = new Thickness(0, 0, 10, 10) };
                var frame = new Grid();
                frame.Children.Add(Picture(image.File.Data, 270, 160));
                frame.Children.Add(RemoveButton(_l["studio.posts.removeImage"] + ": " + image.File.Name, () => _vm.RemoveImage(image)));
                card.Children.Add(frame);
                var caption = Field(_l["studio.postForm.caption"], image.Caption, v => image.Caption = v, ImageDraft.MaxCaption, _l["studio.postForm.captionPlaceholder"], _l.IsRtl);
                card.Children.Add(caption);
                var count = Ui.Text(_l.Format("studio.posts.count", image.Caption.Length, ImageDraft.MaxCaption), dim: true);
                caption.TextChanged += (_, _) => count.Text = _l.Format("studio.posts.count", caption.Text.Length, ImageDraft.MaxCaption);
                card.Children.Add(count);
                grid.Children.Add(card);
            }
            _content.Children.Add(grid);
        }

        private void GifForm()
        {
            _content.Children.Add(Ui.Text(_l["studio.postForm.gif"]));
            if (_vm.Gif is { } gif)
            {
                var frame = new Grid { HorizontalAlignment = HorizontalAlignment.Left };
                frame.Children.Add(Picture(gif.Data, 320, 200));
                frame.Children.Add(RemoveButton(_l["studio.posts.removeImage"], () => _vm.RemoveGif()));
                _content.Children.Add(frame);
            }
            else
            {
                _content.Children.Add(Ui.Button(_l["studio.postForm.uploadGif"], () => PickAsync(multiple: false, gif: true, files =>
                {
                    if (files.FirstOrDefault() is { } f) _vm.SetGif(f);
                    return Task.CompletedTask;
                }), id: "PostGifUpload"));
            }
            _gifProblem = Ui.Text("");
            _gifProblem.Foreground = LanternGlass.Res("StudioDangerBrush");
            _content.Children.Add(_gifProblem);
        }

        private void ChoicesForm(bool poll)
        {
            var question = poll ? _vm.PollQuestion : _vm.QuizQuestion;
            _content.Children.Add(Field(_l["studio.postForm.question"], question, v => { if (poll) _vm.PollQuestion = v; else _vm.QuizQuestion = v; }, 500,
                _l[poll ? "studio.postForm.pollPlaceholder" : "studio.postForm.quizPlaceholder"], _l.IsRtl));
            var options = poll ? _vm.PollOptions : _vm.QuizOptions;
            var max = poll ? StudioPosts.MaxPollOptions : StudioPosts.MaxQuizOptions;
            var chars = poll ? StudioPosts.MaxPollOptionChars : StudioPosts.MaxQuizOptionChars;
            _content.Children.Add(Ui.Text(_l["studio.postForm.options"] + " " + _l.Format("studio.posts.count", options.Count, max)));
            foreach (var (option, i) in options.Select((o, i) => (o, i)))
            {
                var row = new Grid { ColumnSpacing = 8 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var label = _l.Format("studio.postForm.option", i + 1);
                if (!poll)
                {
                    var correct = new RadioButton { GroupName = "quiz-correct", IsChecked = _vm.CorrectOptionId == option.Id, MinWidth = 0, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 4, 0, 0) };
                    AutomationProperties.SetName(correct, _l["studio.postForm.correct"] + " " + label);
                    ToolTipService.SetToolTip(correct, _l["studio.postForm.correct"]);
                    var id = option.Id;
                    correct.Checked += (_, _) => { if (_vm.CorrectOptionId != id) _vm.CorrectOptionId = id; };
                    row.Children.Add(correct);
                }
                var column = new StackPanel { Spacing = 2 };
                var entry = Field(label, option.Text, v => option.Text = v, chars, label, _l.IsRtl);
                entry.Header = null;
                column.Children.Add(entry);
                var count = Ui.Text(_l.Format("studio.posts.count", option.Text.Length, chars), dim: true);
                entry.TextChanged += (_, _) => count.Text = _l.Format("studio.posts.count", entry.Text.Length, chars);
                column.Children.Add(count);
                Grid.SetColumn(column, 1);
                row.Children.Add(column);
                if (options.Count > 2)
                {
                    var remove = RemoveButton(_l["studio.postForm.removeOption"] + ": " + label, () => { if (poll) _vm.RemovePollOption(option); else _vm.RemoveQuizOption(option); });
                    remove.Margin = new Thickness(0);
                    Grid.SetColumn(remove, 2);
                    row.Children.Add(remove);
                }
                _content.Children.Add(LanternGlass.Card(row));
            }
            if (options.Count < max)
            {
                _content.Children.Add(Ui.Button(_l["studio.postForm.addOption"], () => { if (poll) _vm.AddPollOption(); else _vm.AddQuizOption(); }, id: "PostAddOption"));
            }
            if (poll)
            {
                var days = PostComposerViewModel.PollDurations;
                var duration = new ComboBox
                {
                    Header = _l["studio.postForm.pollDuration"],
                    ItemsSource = PostComposerViewModel.PollDurationKeys.Select(k => _l[k]).ToList(),
                    SelectedIndex = Math.Max(0, days.ToList().IndexOf(_vm.PollDays)), MinWidth = 180,
                };
                AutomationProperties.SetName(duration, _l["studio.postForm.pollDuration"]);
                duration.SelectionChanged += (_, _) => { if (duration.SelectedIndex >= 0) _vm.PollDays = days[duration.SelectedIndex]; };
                _content.Children.Add(duration);
            }
            else
            {
                _content.Children.Add(Area(_l["studio.postForm.explanation"], _vm.Explanation, v => _vm.Explanation = v, StudioPosts.MaxExplanation, 90, _l["studio.postForm.explanationPlaceholder"]));
            }
        }

        private void LinkForm()
        {
            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var url = Field(_l["studio.posts.linkUrl"] + " *", _vm.LinkUrl, v => _vm.LinkUrl = v, PostComposerViewModel.MaxUrl, "https://", rtl: false);
            url.InputScope = new Microsoft.UI.Xaml.Input.InputScope { Names = { new Microsoft.UI.Xaml.Input.InputScopeName(Microsoft.UI.Xaml.Input.InputScopeNameValue.Url) } };
            // Leaving the address field reads the page once
            url.LostFocus += (_, _) => Ui.Observe(_vm.FetchPreviewAsync(force: false), "FetchPreviewAsync");
            row.Children.Add(url);
            _linkFetch = Ui.Button(_l["studio.posts.linkFetch"], () => _vm.FetchPreviewAsync(force: true), id: "PostLinkFetch");
            _linkFetch.VerticalAlignment = VerticalAlignment.Bottom;
            Grid.SetColumn(_linkFetch, 1);
            row.Children.Add(_linkFetch);
            _content.Children.Add(row);
            _linkState = Ui.Text("", dim: true);
            _content.Children.Add(_linkState);
            _content.Children.Add(Area(_l["studio.posts.linkComment"], _vm.LinkComment, v => _vm.LinkComment = v, StudioPosts.MaxText, 80));
            var title = Field(_l["studio.posts.linkTitle"], _vm.LinkTitle, v => _vm.LinkTitle = v, PostComposerViewModel.MaxLinkTitle);
            var site = Field(_l["studio.posts.linkSiteName"], _vm.LinkSiteName, v => _vm.LinkSiteName = v, PostComposerViewModel.MaxLinkSiteName);
            var description = Area(_l["studio.posts.linkDescription"], _vm.LinkDescription, v => _vm.LinkDescription = v, PostComposerViewModel.MaxLinkDescription, 70);
            _linkFields.Add(() => { if (title.Text != _vm.LinkTitle) title.Text = _vm.LinkTitle; });
            _linkFields.Add(() => { if (site.Text != _vm.LinkSiteName) site.Text = _vm.LinkSiteName; });
            _linkFields.Add(() => { if (description.Text != _vm.LinkDescription) description.Text = _vm.LinkDescription; });
            _content.Children.Add(title);
            _content.Children.Add(site);
            _content.Children.Add(description);
            SlotField(PostImageSlot.LinkImage, _l["studio.posts.cover"], _vm.LinkImage);
        }

        private void SlotField(PostImageSlot slot, string label, PostMedia? value)
        {
            var box = new StackPanel { Spacing = 6 };
            box.Children.Add(Ui.Text(label));
            if (value != null)
            {
                var row = Ui.Row(8);
                row.Children.Add(Thumb(value.Url, 160, 90));
                var remove = Ui.Button(_l["studio.posts.removeImage"], () => _vm.RemoveSlotImage(slot));
                remove.VerticalAlignment = VerticalAlignment.Center;
                row.Children.Add(remove);
                box.Children.Add(row);
            }
            var uploading = _vm.UploadingSlot == slot;
            var upload = Ui.Button(uploading ? _l["studio.posts.uploading"] : _l["studio.posts.uploadImage"], () => PickAsync(multiple: false, gif: false, async files =>
            {
                if (files.FirstOrDefault() is { } f) await _vm.SetSlotImageAsync(slot, f);
            }), id: "PostSlotUpload");
            upload.IsEnabled = !uploading;
            box.Children.Add(upload);
            if (value != null) box.Children.Add(Field(_l["studio.posts.cardAlt"], value.Alt ?? "", v => _vm.SetSlotAlt(slot, v), PostComposerViewModel.MaxAlt, rtl: _l.IsRtl));
            if (_vm.SlotProblemOf == slot)
            {
                _slotProblem = Ui.Text("");
                _slotProblem.Foreground = LanternGlass.Res("StudioDangerBrush");
                box.Children.Add(_slotProblem);
            }
            _content.Children.Add(box);
        }

        private void CardsForm()
        {
            _content.Children.Add(Field(_l["studio.posts.title"] + " *", _vm.CardsTitle, v => _vm.CardsTitle = v, PostComposerViewModel.MaxTitle));
            _content.Children.Add(Ui.Text(_l.Format("studio.posts.cardsLimit", PostComposerViewModel.MaxSlides), dim: true));
            foreach (var (card, i) in _vm.Cards.Select((c, i) => (c, i)))
            {
                var name = _l.Format("studio.posts.cardNumber", i + 1);
                var box = new StackPanel { Spacing = 8 };
                var head = new Grid();
                head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                head.Children.Add(new TextBlock { Text = name, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
                var tools = Ui.Row(2);
                tools.Children.Add(Icon("", _l["studio.posts.moveCardUp"] + ": " + name, () => _vm.MoveCard(card, -1), i > 0));
                tools.Children.Add(Icon("", _l["studio.posts.moveCardDown"] + ": " + name, () => _vm.MoveCard(card, 1), i < _vm.Cards.Count - 1));
                tools.Children.Add(Icon("", _l["studio.posts.removeCard"] + ": " + name, () => _vm.RemoveCard(card), _vm.Cards.Count > 1));
                Grid.SetColumn(tools, 1);
                head.Children.Add(tools);
                box.Children.Add(head);
                box.Children.Add(Ui.Text(_l["studio.posts.cardImage"] + " *"));
                if (card.Image is { } image)
                {
                    box.Children.Add(Thumb(image.Url, 160, 160));
                    box.Children.Add(Field(_l["studio.posts.cardAlt"] + " *", image.Alt ?? "", v => image.Alt = v.Length == 0 ? null : v, PostComposerViewModel.MaxAlt, rtl: _l.IsRtl));
                }
                var upload = Ui.Button(card.IsUploading ? _l["studio.posts.uploading"] : _l["studio.posts.uploadImage"], () => PickAsync(multiple: false, gif: false, async files =>
                {
                    if (files.FirstOrDefault() is { } f)
                    {
                        await _vm.SetCardImageAsync(card, f);
                        BuildContent();
                    }
                }));
                upload.IsEnabled = !card.IsUploading;
                box.Children.Add(upload);
                if (card.Problem is { } problem)
                {
                    var error = Ui.Text(problem.Text(_l));
                    error.Foreground = LanternGlass.Res("StudioDangerBrush");
                    box.Children.Add(error);
                }
                box.Children.Add(Field(_l["studio.posts.cardHeading"], card.Heading, v => card.Heading = v, PostComposerViewModel.MaxSlideHeading));
                box.Children.Add(Area(_l["studio.posts.cardText"], card.Body, v => card.Body = v, PostComposerViewModel.MaxSlideBody, 70));
                var where = new RadioButtons { Header = _l["studio.posts.cardPosition"], MaxColumns = 3 };
                foreach (var position in CardDraft.Positions) where.Items.Add(_l["studio.posts.position" + char.ToUpperInvariant(position[0]) + position.Substring(1)]);
                where.SelectedIndex = Math.Max(0, CardDraft.Positions.ToList().IndexOf(card.Position));
                where.SelectionChanged += (_, _) => { if (where.SelectedIndex >= 0) card.Position = CardDraft.Positions[where.SelectedIndex]; };
                box.Children.Add(where);
                _content.Children.Add(LanternGlass.Card(box));
            }
            var add = Ui.Button(_l["studio.posts.addCard"], () => _vm.AddCard(), id: "PostAddCard");
            add.IsEnabled = _vm.CanAddCard;
            _content.Children.Add(add);
        }

        private static Button Icon(string glyph, string name, Action click, bool enabled)
        {
            var b = new Button { Content = new FontIcon { Glyph = glyph, FontSize = 13 }, Padding = new Thickness(6), IsEnabled = enabled };
            AutomationProperties.SetName(b, name);
            ToolTipService.SetToolTip(b, name);
            b.Click += (_, _) => click();
            return b;
        }

        private async Task PickAsync(bool multiple, bool gif, Func<IReadOnlyList<PostFile>, Task> picked)
        {
            var paths = await _pick(multiple, gif);
            var files = new List<PostFile>();
            foreach (var path in paths)
            {
                try
                {
                    files.Add(PostComposerViewModel.FileAt(path));
                }
                catch (IOException)
                {
                    // unreadable: left out
                }
            }
            if (files.Count > 0) await picked(files);
        }
    }
}
