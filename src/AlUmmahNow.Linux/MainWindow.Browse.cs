using AlUmmahNow.CoreBridge;
using AlUmmahNow.App.Live;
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
        // The tall player keeps the menu: without Back it is the way out
        if (_navigator.Current is Route.Live or Route.Watch and not Route.PlaybackQueue { IsShorts: true }) return content;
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

    /// <summary>CI: as pressing it in the menu.</summary>
    public void OpenDestination(string label) => _browseNavigation!.Destinations(_auth.IsSignedIn).First(item => item.Label == label).Open();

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

    private ViewerBrowsePageViewModel? _browsePage;

    /// <summary>The page of a channel or a list, while it is the one in the window.</summary>
    public ViewerBrowsePageViewModel? BrowsePage => _searchView is { IsCancellationRequested: false } ? _browsePage : null;

    /// <summary>The person is back at the window: what is live may be other than when they left.</summary>
    private void Returned()
    {
        _ = BrowsePage?.Live?.ReturnAsync();
        if (_navigator.Current is Route.Subscriptions && _auth.IsSignedIn) _ = _search?.Subscriptions?.Row.RefreshIfStaleAsync();
    }

    private void AddLiveCards(Gtk.Box parent, string title, IReadOnlyList<LiveCardViewModel> cards)
    {
        parent.Append(SectionTitle(title));
        for (var i = 0; i < cards.Count; i += RailColumns) parent.Append(LiveGrid(cards.Skip(i).Take(RailColumns).ToList(), showsChannel: false));
    }

    private Gtk.Widget BuildBrowsePage(Route route)
    {
        var token = (_searchView = new CancellationTokenSource()).Token;
        var vm = new ViewerBrowsePageViewModel(route, _navigator, _search!, _browseNavigation!, _localizer, token, _live);
        _browsePage = vm;
        if (vm.Live != null) vm.Live.IsHidden = _window.IsSuspended();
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
        var live = Gtk.Box.New(Gtk.Orientation.Vertical, 12);
        live.SetVisible(false);
        page.Append(live);
        var rows = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        var shorts = new ShortsGrid(this);
        page.Append(shorts.View);
        page.Append(rows);
        if (route is Route.Subscriptions && _search!.Subscriptions is { } subscriptions)
        {
            page.InsertChildAfter(BuildChannelsRow(subscriptions, token), description);
            // Whether there is not one subscription is known from the channels, and may come after the videos
            WhileOpen(token, Show, handler => subscriptions.Row.Changed += handler, handler => subscriptions.Row.Changed -= handler);
        }

        vm.LiveChanged += ShowLive;
        vm.Changed += Show;
        void Show()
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
                if (profile.Channel.Id is { } id && ReferenceEquals(identityText.GetLastChild(), accountDetails) && SubscribeButton(id) is { } subscribe)
                    identityText.Append(subscribe);
            }
            var text = vm.Channel?.Description.For(_localizer.Language) ?? "";
            description.SetText(text);
            description.SetVisible(!string.IsNullOrWhiteSpace(text));
            ShowLive();
            ClearSearchBox(rows);
            shorts.Show(vm);
            var cards = new List<Gtk.Widget>();
            foreach (var row in vm.IsShorts ? new List<ViewerBrowseRow>() : vm.Rows)
            {
                if (row.Live is { } stream) cards.Add(BuildLiveCard(stream, showsChannel: false));
                else if (row.Item is { } item && row.Open is { } open) cards.Add(SearchItemButton(item, open));
                else
                {
                    AddViewerGrid(rows, cards);
                    cards.Clear();
                    rows.Append(row.Open is { } action ? SearchButton(row.Label, action) : ExploreHeading(row.Label));
                }
            }
            AddViewerGrid(rows, cards);
            if (vm.Loading || vm.Failed || (vm.Rows.Count == 0 && vm.Section != "live"))
                rows.Append(ExploreHeading(_localizer[vm.Loading ? "viewer.explore.loading" :
                    vm.Failed ? "viewer.explore.error" : vm.EmptyKey ?? "viewer.explore.loading"]));
            if (vm.Failed || vm.HasMore && !vm.Loading && !vm.IsShorts)
                rows.Append(SearchButton(_localizer[vm.Failed ? "viewer.search.retry" : "viewer.search.more"], () => _ = vm.LoadAsync()));
            if (!vm.Loading && !vm.Failed && vm.Rows.Count == 0 && route is Route.Subscriptions && _search!.Subscriptions is { Row.HasNone: true } none)
                rows.Append(FindChannelsButton(none));
        }

        _page.After(() => _ = vm.LoadAsync());
        var scroll = Gtk.ScrolledWindow.New();
        scroll.SetPolicy(Gtk.PolicyType.Never, Gtk.PolicyType.Automatic);
        scroll.SetChild(page);
        if (route is Route.Channel or Route.Subscriptions) RefreshOnF5(scroll, vm.RefreshAsync);
        shorts.LoadMoreAtEnd(scroll, vm);

        return scroll;

        // The tabs and what is live: apart from the rows, so that a stream that begins or ends leaves the rest where it is
        void ShowLive()
        {
            ClearSearchBox(tabs);
            if (route is Route.Channel openChannel && vm.Tabs is { Count: > 1 } shown)
            {
                foreach (var tab in shown)
                {
                    var button = SearchButton(vm.TabLabel(tab), () => _navigator.Replace(new Route.Channel(openChannel.Id, tab.Id)));
                    if (tab.Id == vm.Section) button.AddCssClass("suggested-action");
                    tabs.Append(button);
                }
            }

            ClearSearchBox(live);
            if (vm.Live is { } streams && vm.Section != null) AddLive(streams);
            // An empty box would still take its gap in the page
            live.SetVisible(live.GetFirstChild() != null);
        }

        void AddLive(ChannelLiveViewModel streams)
        {
            if (vm.LiveNow is { Count: > 0 } now) AddLiveCards(live, "viewer.card.live", now);
            foreach (var (title, cards) in vm.LiveGroups) AddLiveCards(live, title, cards);
            if (vm.Section == "live")
            {
                if (!streams.IsReady || streams.IsLoadingMore) live.Append(ExploreHeading(_localizer["viewer.explore.loading"]));
                else if (streams.HasMorePast) live.Append(SearchButton(_localizer["viewer.search.more"], () => _ = streams.LoadMorePastAsync()));
                else if (streams.IsEmpty && !streams.HasFailed) live.Append(ExploreHeading(_localizer["viewer.nav.empty"]));
            }

            if (!streams.HasFailed) return;
            live.Append(ExploreHeading(_localizer["live.channel.error"]));
            live.Append(SearchButton(_localizer["viewer.search.retry"], () => _ = streams.LoadAsync()));
        }
    }

    private const uint KeyF5 = 0xffc2;

    private static void RefreshOnF5(Gtk.Widget page, Func<Task> refresh)
    {
        var keys = Gtk.EventControllerKey.New();
        keys.SetPropagationPhase(Gtk.PropagationPhase.Capture);
        keys.OnKeyPressed += (sender, a) =>
        {
            if (a.Keyval != KeyF5) return false;
            _ = refresh();
            return true;
        };
        page.AddController(keys);
    }

    /// <summary>A community post by itself: its picture, its words and when it was posted.</summary>
    private Gtk.Widget BuildChannelPost(Route.ChannelPost post)
    {
        var page = Gtk.Box.New(Gtk.Orientation.Vertical, 12);
        page.SetMarginStart(24);
        page.SetMarginEnd(24);
        page.SetMarginTop(24);
        page.SetMarginBottom(24);
        if (post.PublishedAt is { } at) page.Append(ExploreHeading(_localizer.RelativeTime(at, AlUmmahNow.App.Demo.DemoClock.Now), "dim-label"));
        page.Append(ExploreHeading(post.Content.For(_localizer.Language), "body"));
        if (!string.IsNullOrEmpty(post.PictureUrl))
        {
            var picture = Gtk.Picture.New();
            picture.SetContentFit(Gtk.ContentFit.Contain);
            picture.SetCanShrink(true);
            picture.SetSizeRequest(-1, 420);
            picture.SetHalign(Gtk.Align.Start);
            page.Append(picture);
            _ = LoadThumbnailAsync(picture, post.PictureUrl);
        }

        var scroll = Gtk.ScrolledWindow.New();
        scroll.SetPolicy(Gtk.PolicyType.Never, Gtk.PolicyType.Automatic);
        scroll.SetChild(page);
        return scroll;
    }
}
