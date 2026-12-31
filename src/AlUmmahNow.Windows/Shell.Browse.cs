using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.App.Live;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.Contrast;
using AlUmmahNow.Updates.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;

namespace AlUmmahNow.Windows;

public sealed partial class Shell
{
    private readonly ViewerNavigationViewModel? _browseNavigation;

    private FrameworkElement AddSidebar(FrameworkElement content)
    {
        // The tall player keeps the menu: without Back it is the way out
        if (_navigator.Current is Route.Live or Route.Watch and not Route.PlaybackQueue { IsShorts: true }) return content;
        var layout = new Grid();
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(176) });
        layout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var links = new StackPanel { Padding = new Thickness(12), Spacing = 4 };
        foreach (var item in _browseNavigation!.Destinations(_auth.IsSignedIn))
        {
            var button = SearchButton(_localizer["viewer.nav." + item.Label], item.Open);
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            button.HorizontalContentAlignment = HorizontalAlignment.Left;
            // The current page stands out in the accent colour, as on Linux, instead of greying out.
            if (item.Selected) button.Style = ViewerTheme.AccentButton;
            if (item.Label == "library") AutomationProperties.SetAutomationId(button, "ViewerLibraryButton");
            links.Children.Add(button);
        }
        var sidebar = new ScrollViewer { Content = links };
        layout.Children.Add(sidebar);
        layout.SizeChanged += (_, e) =>
        {
            var wide = e.NewSize.Width >= 1050;
            sidebar.Visibility = wide ? Visibility.Visible : Visibility.Collapsed;
            layout.ColumnDefinitions[0].Width = new GridLength(wide ? 176 : 0);
        };
        Grid.SetColumn(content, 1);
        layout.Children.Add(content);
        return layout;
    }

    /// <summary>CI: as pressing it in the menu.</summary>
    public void OpenDestination(string label) => _browseNavigation!.Destinations(_auth.IsSignedIn).First(item => item.Label == label).Open();

    private Button BuildNavigationMenu()
    {
        var menu = new MenuFlyout
        {
            Placement = _localizer.IsRtl
                ? FlyoutPlacementMode.BottomEdgeAlignedRight
                : FlyoutPlacementMode.BottomEdgeAlignedLeft,
        };
        foreach (var destination in _browseNavigation!.Destinations(_auth.IsSignedIn))
        {
            var item = new MenuFlyoutItem { Text = _localizer["viewer.nav." + destination.Label] };
            item.Click += (_, _) => destination.Open();
            menu.Items.Add(item);
        }
        var button = new Button { Content = new FontIcon { Glyph = "\uE700" }, Flyout = menu };
        AutomationName(button, _localizer["viewer.nav.menu"]);
        if (AlUmmahNow.App.Demo.DemoHooks.Automation == "sidebar" && AlUmmahNow.App.Demo.DemoHooks.WindowSize == "1024x740")
            button.Loaded += (_, _) => menu.ShowAt(button);
        return button;
    }

    private ViewerBrowsePageViewModel? _browsePage;

    /// <summary>The page of a channel or a list, while it is the one in the window.</summary>
    public ViewerBrowsePageViewModel? BrowsePage => _searchView is { IsCancellationRequested: false } ? _browsePage : null;

    /// <summary>The person is back at the window: what is live may be other than when they left.</summary>
    public void Returned()
    {
        CrashLog.Observe(BrowsePage?.Live?.ReturnAsync() ?? Task.CompletedTask, "refresh a channel's live streams");
        if (_navigator.Current is Route.Subscriptions && _auth.IsSignedIn && _search?.Subscriptions is { } subscriptions)
            CrashLog.Observe(subscriptions.Row.RefreshIfStaleAsync(), "refresh the subscribed channels");
    }

    private void AddLiveCards(StackPanel parent, string title, IReadOnlyList<LiveCardViewModel> cards)
    {
        parent.Children.Add(SectionTitle(title));
        for (var i = 0; i < cards.Count; i += RailColumns) parent.Children.Add(LiveGrid(cards.Skip(i).Take(RailColumns).ToList(), showsChannel: false));
    }

    private FrameworkElement BuildBrowsePage(Route route)
    {
        var token = (_searchView = new CancellationTokenSource()).Token;
        var vm = new ViewerBrowsePageViewModel(route, _navigator, _search!, _browseNavigation!, _localizer, token, _live);
        _browsePage = vm;
        if (vm.Live != null) vm.Live.IsHidden = _isHidden;
        var page = new StackPanel { Padding = new Thickness(24), Spacing = 12 };
        var cover = new Image { Height = 160, Stretch = Stretch.UniformToFill, Visibility = Visibility.Collapsed };
        page.Children.Add(cover);
        var heading = ExploreHeading(vm.Heading, 26);
        var identity = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 16 };
        var identityText = new StackPanel { Spacing = 6 };
        identityText.Children.Add(heading);
        var accountDetails = ExploreHeading("", 14);
        identityText.Children.Add(accountDetails);
        identity.Children.Add(identityText);
        page.Children.Add(identity);
        var description = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        page.Children.Add(description);
        var tabs = new StackPanel { Spacing = 8, Orientation = Orientation.Horizontal };
        page.Children.Add(tabs);
        if (route is Route.Channel channel)
            page.Children.Add(SearchButton(_localizer["viewer.nav.searchChannel"], () => _navigator.Push(
                new Route.Search(new ViewerSearchQuery("", ChannelId: channel.Id)))));
        var live = new StackPanel { Spacing = 12 };
        page.Children.Add(live);
        var rows = new StackPanel { Spacing = 8 };
        var shorts = new ShortsGrid(this);
        page.Children.Add(shorts.View);
        page.Children.Add(rows);
        if (route is Route.Subscriptions && _search!.Subscriptions is { } subscriptions)
        {
            page.Children.Insert(page.Children.IndexOf(description) + 1, BuildChannelsRow(subscriptions, token));
            // Whether there is not one subscription is known from the channels, and may come after the videos
            WhileOpen(token, Show, handler => subscriptions.Row.Changed += handler, handler => subscriptions.Row.Changed -= handler);
        }

        vm.LiveChanged += ShowLive;
        vm.Changed += Show;
        void Show()
        {
            heading.Text = vm.Heading;
            if (cover.Source == null && Uri.TryCreate(vm.Channel?.CoverUrl, UriKind.Absolute, out var coverUri))
            {
                cover.Source = new BitmapImage(coverUri);
                cover.Visibility = Visibility.Visible;
            }
            if (vm.Channel is { } profile)
            {
                if (identity.Children.Count == 1)
                    identity.Children.Insert(0, ViewerAvatar(vm.Heading, profile.Channel.ThumbnailUrl, 88));
                accountDetails.Text = _localizer.JoinWrapped(profile.Channel.Subtitle, _search!.CardMetadata(profile.Channel));
                if (profile.Channel.Id is { } id && identityText.Children.Count == 2 && SubscribeButton(id) is { } subscribe)
                    identityText.Children.Add(subscribe);
            }
            description.Text = vm.Channel?.Description.For(_localizer.Language) ?? "";
            description.Visibility = string.IsNullOrWhiteSpace(description.Text) ? Visibility.Collapsed : Visibility.Visible;
            ShowLive();
            rows.Children.Clear();
            shorts.Show(vm);
            var cards = new List<FrameworkElement>();
            foreach (var row in vm.IsShorts ? new List<ViewerBrowseRow>() : vm.Rows)
            {
                if (row.Live is { } stream) cards.Add(BuildLiveCard(stream, showsChannel: false));
                else if (row.Item is { } item && row.Open is { } open) cards.Add(SearchItemButton(item, open));
                else
                {
                    AddViewerGrid(rows, cards);
                    cards.Clear();
                    rows.Children.Add(row.Open is { } action ? SearchButton(row.Label, action) : ExploreHeading(row.Label));
                }
            }
            AddViewerGrid(rows, cards);
            if (vm.Loading || vm.Failed || (vm.Rows.Count == 0 && vm.Section != "live"))
                rows.Children.Add(new TextBlock { Text = _localizer[vm.Loading ? "viewer.explore.loading" :
                    vm.Failed ? "viewer.explore.error" : vm.EmptyKey ?? "viewer.explore.loading"], TextWrapping = TextWrapping.Wrap });
            if (vm.Failed || vm.HasMore && !vm.Loading && !vm.IsShorts)
                rows.Children.Add(SearchButton(_localizer[vm.Failed ? "viewer.search.retry" : "viewer.search.more"],
                    () => CrashLog.Observe(vm.LoadAsync(), "load viewer destination")));
            if (!vm.Loading && !vm.Failed && vm.Rows.Count == 0 && route is Route.Subscriptions && _search!.Subscriptions is { Row.HasNone: true } none)
                rows.Children.Add(FindChannelsButton(none));
        }

        _page.After(() => CrashLog.Observe(vm.LoadAsync(), "load viewer destination"));
        var scroll = new ScrollViewer
        {
            Content = page,
            HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        if (route is Route.Channel or Route.Subscriptions) RefreshOnF5(scroll, () => CrashLog.Observe(vm.RefreshAsync(), "refresh a channel's page"));
        shorts.LoadMoreAtEnd(scroll, vm);

        return scroll;

        // The tabs and what is live: apart from the rows, so that a stream that begins or ends leaves the rest where it is
        void ShowLive()
        {
            tabs.Children.Clear();
            if (route is Route.Channel openChannel && vm.Tabs is { Count: > 1 } shown)
            {
                foreach (var tab in shown)
                {
                    var button = SearchButton(vm.TabLabel(tab), () => _navigator.Replace(new Route.Channel(openChannel.Id, tab.Id)));
                    if (tab.Id == vm.Section) button.Style = ViewerTheme.AccentButton;
                    tabs.Children.Add(button);
                }
            }

            live.Children.Clear();
            if (vm.Live is not { } streams || vm.Section == null) return;
            if (vm.LiveNow is { Count: > 0 } now) AddLiveCards(live, "viewer.card.live", now);
            foreach (var (title, cards) in vm.LiveGroups) AddLiveCards(live, title, cards);
            if (vm.Section == "live")
            {
                if (!streams.IsReady || streams.IsLoadingMore) live.Children.Add(new TextBlock { Text = _localizer["viewer.explore.loading"] });
                else if (streams.HasMorePast)
                    live.Children.Add(SearchButton(_localizer["viewer.search.more"], () => CrashLog.Observe(streams.LoadMorePastAsync(), "load more past streams")));
                else if (streams.IsEmpty && !streams.HasFailed) live.Children.Add(new TextBlock { Text = _localizer["viewer.nav.empty"] });
            }

            if (!streams.HasFailed) return;
            live.Children.Add(new TextBlock { Text = _localizer["live.channel.error"], TextWrapping = TextWrapping.Wrap });
            live.Children.Add(SearchButton(_localizer["viewer.search.retry"], () => CrashLog.Observe(streams.LoadAsync(), "load a channel's live streams")));
        }
    }

    private static void RefreshOnF5(UIElement page, Action refresh)
    {
        var key = new KeyboardAccelerator { Key = global::Windows.System.VirtualKey.F5 };
        key.Invoked += (_, a) =>
        {
            a.Handled = true;
            refresh();
        };
        page.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
        page.KeyboardAccelerators.Add(key);
    }

    /// <summary>A community post by itself: its picture, its words and when it was posted.</summary>
    private FrameworkElement BuildChannelPost(Route.ChannelPost post)
    {
        var page = new StackPanel { Padding = new Thickness(24), Spacing = 12, MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Left };
        if (post.PublishedAt is { } at) page.Children.Add(new TextBlock { Text = _localizer.RelativeTime(at, AlUmmahNow.App.Demo.DemoClock.Now) }.Dim(0.75));
        page.Children.Add(new TextBlock { Text = post.Content.For(_localizer.Language), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
        if (Uri.TryCreate(post.PictureUrl, UriKind.Absolute, out var picture))
            page.Children.Add(new Image { Source = new BitmapImage(picture), Stretch = Stretch.Uniform, MaxHeight = 520, HorizontalAlignment = HorizontalAlignment.Left });
        return new ScrollViewer { Content = page };
    }
}
