using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.Updates.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace AlUmmahNow.Windows;

public sealed partial class Shell
{
    private readonly ViewerNavigationViewModel? _browseNavigation;

    private FrameworkElement AddSidebar(FrameworkElement content)
    {
        if (_navigator.Current is Route.Watch or Route.Live) return content;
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

    private FrameworkElement BuildBrowsePage(Route route)
    {
        var token = (_searchView = new CancellationTokenSource()).Token;
        var vm = new ViewerBrowsePageViewModel(route, _navigator, _search!, _browseNavigation!, _localizer, token);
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
        var rows = new StackPanel { Spacing = 8 };
        page.Children.Add(rows);
        vm.Changed += () =>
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
                if (profile.Channel.Id is { } id && _search?.CardActions != null && identityText.Children.Count == 2)
                    identityText.Children.Add(SubscribeButton(id));
            }
            description.Text = vm.Channel?.Description.For(_localizer.Language) ?? "";
            description.Visibility = string.IsNullOrWhiteSpace(description.Text) ? Visibility.Collapsed : Visibility.Visible;
            tabs.Children.Clear();
            if (route is Route.Channel openChannel && vm.Channel is { Tabs.Count: > 1 } details)
            {
                foreach (var tab in details.Tabs)
                {
                    var button = SearchButton(vm.TabLabel(tab), () => _navigator.Replace(new Route.Channel(openChannel.Id, tab.Id)));
                    if (tab.Id == vm.Section) button.Style = ViewerTheme.AccentButton;
                    tabs.Children.Add(button);
                }
            }
            rows.Children.Clear();
            var cards = new List<FrameworkElement>();
            foreach (var row in vm.Rows)
            {
                if (row.Item is { } item && row.Open is { } open) cards.Add(SearchItemButton(item, open));
                else
                {
                    AddViewerGrid(rows, cards);
                    cards.Clear();
                    rows.Children.Add(row.Open is { } action ? SearchButton(row.Label, action) : ExploreHeading(row.Label));
                }
            }
            AddViewerGrid(rows, cards);
            if (vm.Loading || vm.Failed || vm.Rows.Count == 0)
                rows.Children.Add(new TextBlock { Text = _localizer[vm.Loading ? "viewer.explore.loading" :
                    vm.Failed ? "viewer.explore.error" : "viewer.nav.empty"] });
            if (vm.Failed || vm.HasMore && !vm.Loading)
                rows.Children.Add(SearchButton(_localizer[vm.Failed ? "viewer.search.retry" : "viewer.search.more"],
                    () => CrashLog.Observe(vm.LoadAsync(), "load viewer destination")));
        };
        _page.After(() => CrashLog.Observe(vm.LoadAsync(), "load viewer destination"));
        return new ScrollViewer
        {
            Content = page,
            HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
    }
}
