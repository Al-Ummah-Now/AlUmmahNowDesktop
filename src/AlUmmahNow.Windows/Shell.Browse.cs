using AlUmmahNow.CoreBridge;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.Updates.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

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
        layout.Children.Add(new ScrollViewer { Content = links });
        Grid.SetColumn(content, 1);
        layout.Children.Add(content);
        return layout;
    }

    private FrameworkElement BuildBrowsePage(Route route)
    {
        var token = (_searchView = new CancellationTokenSource()).Token;
        var vm = new ViewerBrowsePageViewModel(route, _navigator, _search!, _browseNavigation!, _localizer, token);
        var page = new StackPanel { Padding = new Thickness(24), Spacing = 12 };
        var heading = ExploreHeading(vm.Heading, 26);
        page.Children.Add(heading);
        var description = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        page.Children.Add(description);
        var tabs = new StackPanel { Spacing = 8 };
        page.Children.Add(tabs);
        if (route is Route.Channel channel)
            page.Children.Add(SearchButton(_localizer["viewer.nav.searchChannel"], () => _navigator.Push(
                new Route.Search(new ViewerSearchQuery("", ChannelId: channel.Id)))));
        var rows = new StackPanel { Spacing = 8 };
        page.Children.Add(rows);
        vm.Changed += () =>
        {
            heading.Text = vm.Heading;
            description.Text = vm.Channel?.Description.For(_localizer.Language) ?? "";
            description.Visibility = string.IsNullOrWhiteSpace(description.Text) ? Visibility.Collapsed : Visibility.Visible;
            tabs.Children.Clear();
            if (route is Route.Channel openChannel && vm.Channel is { Tabs.Count: > 1 } details)
            {
                var filter = new ComboBox { Header = _localizer["viewer.search.type"] };
                foreach (var tab in details.Tabs)
                {
                    filter.Items.Add(vm.TabLabel(tab));
                    if (tab.Id == vm.Section) filter.SelectedIndex = filter.Items.Count - 1;
                }
                filter.SelectionChanged += (_, _) =>
                {
                    if (filter.SelectedIndex >= 0)
                        _navigator.Replace(new Route.Channel(openChannel.Id, details.Tabs[filter.SelectedIndex].Id));
                };
                tabs.Children.Add(filter);
            }
            rows.Children.Clear();
            foreach (var row in vm.Rows) rows.Children.Add(SearchButton(row.Label, row.Open));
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
