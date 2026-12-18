using AlUmmahNow.CoreBridge;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.ViewModels;

namespace AlUmmahNow.Linux;

public sealed partial class MainWindow
{
    private readonly ViewerNavigationViewModel? _browseNavigation;

    private Gtk.Widget AddSidebar(Gtk.Widget content)
    {
        if (_navigator.Current is Route.Watch or Route.Live) return content;
        var layout = Gtk.Box.New(Gtk.Orientation.Horizontal, 0);
        var links = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
        links.SetMarginStart(12);
        links.SetMarginEnd(12);
        links.SetMarginTop(12);
        links.SetMarginBottom(12);
        foreach (var item in _browseNavigation!.Destinations(_auth.IsSignedIn))
        {
            var button = SearchButton(_localizer["viewer.nav." + item.Label], item.Open);
            if (item.Selected) button.AddCssClass("suggested-action");
            links.Append(button);
        }
        var sidebar = Gtk.ScrolledWindow.New();
        sidebar.SetMinContentWidth(164);
        sidebar.SetPolicy(Gtk.PolicyType.Never, Gtk.PolicyType.Automatic);
        sidebar.SetChild(links);
        layout.Append(sidebar);
        content.SetHexpand(true);
        layout.Append(content);
        layout.SetVexpand(true);
        return layout;
    }

    private Gtk.Widget BuildBrowsePage(Route route)
    {
        var token = (_searchView = new CancellationTokenSource()).Token;
        var vm = new ViewerBrowsePageViewModel(route, _navigator, _search!, _browseNavigation!, _localizer, token);
        var page = Gtk.Box.New(Gtk.Orientation.Vertical, 12);
        page.SetMarginStart(24);
        page.SetMarginEnd(24);
        page.SetMarginTop(24);
        page.SetMarginBottom(24);
        var heading = ExploreHeading(vm.Heading, "title-1");
        page.Append(heading);
        var description = Gtk.Label.New("");
        description.SetWrap(true);
        description.SetHalign(Gtk.Align.Start);
        page.Append(description);
        var tabs = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        page.Append(tabs);
        if (route is Route.Channel channel)
            page.Append(SearchButton(_localizer["viewer.nav.searchChannel"], () => _navigator.Push(
                new Route.Search(new ViewerSearchQuery("", ChannelId: channel.Id)))));
        var rows = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        page.Append(rows);
        vm.Changed += () =>
        {
            heading.SetText(vm.Heading);
            var text = vm.Channel?.Description.For(_localizer.Language) ?? "";
            description.SetText(text);
            description.SetVisible(!string.IsNullOrWhiteSpace(text));
            ClearSearchBox(tabs);
            if (route is Route.Channel openChannel && vm.Channel is { Tabs.Count: > 1 } details)
            {
                var filter = Gtk.DropDown.NewFromStrings(details.Tabs.Select(vm.TabLabel).ToArray());
                filter.SetSelected((uint)Array.FindIndex(details.Tabs.ToArray(), tab => tab.Id == vm.Section));
                filter.SetHalign(Gtk.Align.Start);
                filter.SetTooltipText(_localizer["viewer.search.type"]);
                filter.OnNotify += (_, e) =>
                {
                    if (e.Pspec.GetName() == "selected" && filter.GetSelected() < details.Tabs.Count)
                        _navigator.Replace(new Route.Channel(openChannel.Id, details.Tabs[(int)filter.GetSelected()].Id));
                };
                tabs.Append(filter);
            }
            ClearSearchBox(rows);
            foreach (var row in vm.Rows) rows.Append(SearchButton(row.Label, row.Open));
            if (vm.Loading || vm.Failed || vm.Rows.Count == 0)
                rows.Append(ExploreHeading(_localizer[vm.Loading ? "viewer.explore.loading" :
                    vm.Failed ? "viewer.explore.error" : "viewer.nav.empty"]));
            if (vm.Failed || vm.HasMore && !vm.Loading)
                rows.Append(SearchButton(_localizer[vm.Failed ? "viewer.search.retry" : "viewer.search.more"], () => _ = vm.LoadAsync()));
        };
        _page.After(() => _ = vm.LoadAsync());
        var scroll = Gtk.ScrolledWindow.New();
        scroll.SetPolicy(Gtk.PolicyType.Never, Gtk.PolicyType.Automatic);
        scroll.SetChild(page);
        return scroll;
    }
}
