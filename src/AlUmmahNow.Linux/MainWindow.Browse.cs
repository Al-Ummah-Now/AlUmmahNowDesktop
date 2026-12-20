using AlUmmahNow.CoreBridge;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.ViewModels;

namespace AlUmmahNow.Linux;

public sealed partial class MainWindow
{
    private readonly ViewerNavigationViewModel? _browseNavigation;

    /// <summary>The width from which the destinations sit beside the page; below it they are in the header menu.</summary>
    private const int SidebarMinWidth = 1050;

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
        // Folded or not from the first frame: shown and then hidden by the tick below, it left a few pixels of the page
        // as laid out beside it (a dot by the page title in a 1024 px window).
        var windowWidth = _window.GetWidth();
        if (windowWidth <= 0) _window.GetDefaultSize(out windowWidth, out int _);
        sidebar.SetVisible(windowWidth >= SidebarMinWidth);
        layout.AddTickCallback((widget, _) =>
        {
            var width = widget.GetWidth();
            if (width > 0 && sidebar.GetVisible() != (width >= SidebarMinWidth)) sidebar.SetVisible(width >= SidebarMinWidth);
            return true;
        });
        content.SetHexpand(true);
        layout.Append(content);
        layout.SetVexpand(true);
        return layout;
    }

    private Gtk.Widget BuildNavigationMenu()
    {
        var menu = Gtk.MenuButton.New();
        menu.SetIconName("aun-view-more-symbolic");
        menu.SetTooltipText(_localizer["viewer.nav.menu"]);
        var popover = Gtk.Popover.New();
        var links = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
        foreach (var destination in _browseNavigation!.Destinations(_auth.IsSignedIn))
            links.Append(SearchButton(_localizer["viewer.nav." + destination.Label], () =>
            {
                popover.Popdown();
                destination.Open();
            }));
        popover.SetChild(links);
        menu.SetPopover(popover);
        if (AlUmmahNow.App.Demo.DemoHooks.Automation == "sidebar" && AlUmmahNow.App.Demo.DemoHooks.WindowSize == "1024x740")
            menu.OnMap += (_, _) => menu.Popup();
        return menu;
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
        var cover = Gtk.Picture.New();
        cover.SetSizeRequest(-1, 160);
        cover.SetContentFit(Gtk.ContentFit.Cover);
        cover.SetVisible(false);
        page.Append(cover);
        var heading = ExploreHeading(vm.Heading, "title-1");
        var identity = Gtk.Box.New(Gtk.Orientation.Horizontal, 16);
        var hasAvatar = false;
        var identityText = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
        identityText.Append(heading);
        var accountDetails = ExploreHeading("", "dim-label");
        identityText.Append(accountDetails);
        identity.Append(identityText);
        page.Append(identity);
        var description = Gtk.Label.New("");
        description.SetWrap(true);
        description.SetHalign(Gtk.Align.Start);
        page.Append(description);
        var tabs = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        page.Append(tabs);
        if (route is Route.Channel channel)
            page.Append(SearchButton(_localizer["viewer.nav.searchChannel"], () => _navigator.Push(
                new Route.Search(new ViewerSearchQuery("", ChannelId: channel.Id)))));
        var rows = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        page.Append(rows);
        vm.Changed += () =>
        {
            heading.SetText(vm.Heading);
            if (!cover.GetVisible() && vm.Channel?.CoverUrl is { Length: > 0 } image)
            {
                cover.SetVisible(true);
                _ = LoadThumbnailAsync(cover, image);
            }
            if (vm.Channel is { } profile)
            {
                if (!hasAvatar)
                {
                    identity.Prepend(ViewerAvatar(vm.Heading, profile.Channel.ThumbnailUrl, 88));
                    hasAvatar = true;
                }
                accountDetails.SetText(_localizer.JoinWrapped(profile.Channel.Subtitle, _search!.CardMetadata(profile.Channel)));
                if (profile.Channel.Id is { } id && _search?.CardActions != null && ReferenceEquals(identityText.GetLastChild(), accountDetails))
                    identityText.Append(SubscribeButton(id));
            }
            var text = vm.Channel?.Description.For(_localizer.Language) ?? "";
            description.SetText(text);
            description.SetVisible(!string.IsNullOrWhiteSpace(text));
            ClearSearchBox(tabs);
            if (route is Route.Channel openChannel && vm.Channel is { Tabs.Count: > 1 } details)
            {
                foreach (var tab in details.Tabs)
                {
                    var button = SearchButton(vm.TabLabel(tab), () => _navigator.Replace(new Route.Channel(openChannel.Id, tab.Id)));
                    if (tab.Id == vm.Section) button.AddCssClass("suggested-action");
                    tabs.Append(button);
                }
            }
            ClearSearchBox(rows);
            var cards = new List<Gtk.Widget>();
            foreach (var row in vm.Rows)
            {
                if (row.Item is { } item && row.Open is { } open) cards.Add(SearchItemButton(item, open));
                else
                {
                    AddViewerGrid(rows, cards);
                    cards.Clear();
                    rows.Append(row.Open is { } action ? SearchButton(row.Label, action) : ExploreHeading(row.Label));
                }
            }
            AddViewerGrid(rows, cards);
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
