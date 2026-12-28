using AlUmmahNow.Updates.Views;
using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.CoreBridge;

namespace AlUmmahNow.Linux;

/// <summary>The channels the person is subscribed to: the row above the videos of Subscriptions, and the page of all of them.</summary>
public sealed partial class MainWindow
{
    private const int RowItemWidth = 112, RowAvatar = 64, CardAvatar = 96, ListAvatar = 56;

    /// <summary>The least a control for the pointer may be.</summary>
    private const int ControlHeight = 44;

    /// <summary>Follows a model that outlives the page until the page is left.</summary>
    private static void WhileOpen(CancellationToken token, Action show, Action<Action> follow, Action<Action> leave)
    {
        follow(show);
        token.Register(() => leave(show));
    }

    // ---- The row

    private Gtk.Widget BuildChannelsRow(ViewerSubscriptionsViewModel subscriptions, CancellationToken token)
    {
        var row = subscriptions.Row;
        var section = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        var head = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        var headingText = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        headingText.Append(ExploreHeading(_localizer["viewer.subscriptions.channels"]));
        var count = Gtk.Label.New("");
        count.AddCssClass("dim-label");
        headingText.Append(count);
        headingText.Append(Gtk.Image.NewFromIconName("aun-pan-end-symbolic"));
        var heading = Gtk.Button.New();
        heading.AddCssClass("flat");
        heading.AddCssClass("aun-row-heading");
        heading.SetChild(headingText);
        heading.OnClicked += (_, _) => subscriptions.OpenAll();
        head.Append(heading);
        var space = Gtk.Box.New(Gtk.Orientation.Horizontal, 0);
        space.SetHexpand(true);
        head.Append(space);
        var back = StepButton("viewer.subscriptions.previous", "aun-go-previous-symbolic");
        var on = StepButton("viewer.subscriptions.next", "aun-go-next-symbolic");
        head.Append(back);
        head.Append(on);
        section.Append(head);

        var state = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        section.Append(state);

        var items = Gtk.Box.New(Gtk.Orientation.Horizontal, 4);
        var end = Gtk.Box.New(Gtk.Orientation.Horizontal, 4);
        var strip = Gtk.Box.New(Gtk.Orientation.Horizontal, 4);
        strip.Append(items);
        strip.Append(end);
        strip.Append(RowItem(RowIcon("aun-view-grid-symbolic"), _localizer["viewer.subscriptions.all"], _localizer["viewer.subscriptions.all"], subscriptions.OpenAll));
        var scroll = Gtk.ScrolledWindow.New();
        scroll.SetPolicy(Gtk.PolicyType.External, Gtk.PolicyType.Never);
        scroll.SetChild(strip);
        section.Append(scroll);

        var adjustment = scroll.GetHadjustment()!;
        // The value counts from the left edge, and an Arabic row starts at the right one
        double Before() => _localizer.IsRtl ? adjustment.GetUpper() - adjustment.GetPageSize() - adjustment.GetValue() : adjustment.GetValue();
        double After() => adjustment.GetUpper() - adjustment.GetPageSize() - Before();
        void Step(int direction) =>
            adjustment.SetValue(adjustment.GetValue() + direction * (_localizer.IsRtl ? -1 : 1) * Math.Max(RowItemWidth, adjustment.GetPageSize() * 0.8));
        void Moved()
        {
            back.SetSensitive(Before() > 1);
            on.SetSensitive(After() > 1);
            if (row.HasMore && !row.MoreFailed && After() < RowItemWidth * 3) _ = row.LoadMoreAsync();
        }

        // A sideways scroll asks for the height at an endless width, where every name is one line, and gives each its least
        void Fit()
        {
            var height = 0;
            foreach (var part in new[] { items, end, strip })
            for (var item = part.GetFirstChild(); item != null; item = item.GetNextSibling())
            {
                item.Measure(Gtk.Orientation.Horizontal, -1, out var width, out _, out _, out _);
                item.Measure(Gtk.Orientation.Vertical, width, out _, out var wanted, out _, out _);
                height = Math.Max(height, wanted);
            }

            // Asked of the row itself: a scroll that never moves up or down ignores its own least height
            strip.SetSizeRequest(-1, height);
        }

        scroll.OnMap += (_, _) => Fit();
        back.OnClicked += (_, _) => Step(-1);
        on.OnClicked += (_, _) => Step(1);
        adjustment.OnValueChanged += (_, _) => Moved();
        adjustment.OnChanged += (_, _) => Moved();

        IReadOnlyList<SubscribedChannel> shown = Array.Empty<SubscribedChannel>();
        WhileOpen(token, Show, handler => row.Changed += handler, handler => row.Changed -= handler);
        Show();
        _page.After(() => _ = row.LoadAsync());
        return section;

        void Show()
        {
            section.SetVisible(!row.HasNone);
            var ready = row.State == LoadState.Content;
            count.SetText(ready ? subscriptions.CountText(row.Count) : "");
            AccessibleName.Set(heading, _localizer.Join(_localizer["viewer.subscriptions.channels"], ready ? subscriptions.CountText(row.Count) : null, _localizer["viewer.subscriptions.all"]));
            scroll.SetVisible(ready);
            back.SetVisible(ready);
            on.SetVisible(ready);
            state.SetVisible(!ready);
            ClearSearchBox(state);
            if (row.State == LoadState.Loading)
            {
                for (var i = 0; i < 6; i++) state.Append(Waiting(RowAvatar, RowAvatar, round: true));
                AccessibleName.Set(state, _localizer["viewer.subscriptions.loading"]);
            }
            else if (row.State == LoadState.Error)
            {
                state.Append(Gtk.Label.New(_localizer["viewer.subscriptions.channelsFailed"]));
                state.Append(SearchButton(_localizer["viewer.subscriptions.retry"], () => _ = row.LoadAsync()));
            }

            var now = row.Channels;
            var kept = AllSubscriptionsViewModel.Kept(shown, now);
            if (kept == 0) ClearSearchBox(items);
            foreach (var channel in now.Skip(kept)) items.Append(ChannelItem(subscriptions, channel));
            shown = now;

            ClearSearchBox(end);
            if (row.IsLoadingMore) end.Append(RowItem(Waiting(RowAvatar, RowAvatar, round: true), "", _localizer["viewer.subscriptions.loading"], null));
            else if (row.MoreFailed)
                end.Append(RowItem(RowIcon("aun-media-playlist-repeat-symbolic"), _localizer["viewer.subscriptions.retry"],
                    _localizer.Join(_localizer["viewer.subscriptions.moreFailed"], _localizer["viewer.subscriptions.retry"]), () => _ = row.LoadMoreAsync()));
            Fit();
            Moved();
        }
    }

    private Gtk.Button StepButton(string label, string icon)
    {
        var button = Gtk.Button.NewFromIconName(icon);
        button.AddCssClass("flat");
        button.SetTooltipText(_localizer[label]);
        AccessibleName.Set(button, _localizer[label]);
        return button;
    }

    private Gtk.Widget ChannelItem(ViewerSubscriptionsViewModel subscriptions, SubscribedChannel channel)
    {
        var name = channel.DisplayName(_localizer.Language);
        return RowItem(MarkedAvatar(channel, RowAvatar), name, subscriptions.Spoken(channel), () => subscriptions.OpenChannel(channel));
    }

    private static Gtk.Widget RowItem(Gtk.Widget picture, string name, string spoken, Action? open)
    {
        var body = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
        body.Append(picture);
        body.Append(CenteredName(name, 12));
        if (open == null)
        {
            body.SetSizeRequest(RowItemWidth, -1);
            return body;
        }

        var button = Gtk.Button.New();
        button.AddCssClass("flat");
        button.AddCssClass("aun-channel");
        button.SetSizeRequest(RowItemWidth, -1);
        button.SetValign(Gtk.Align.Start);
        button.SetChild(body);
        button.SetTooltipText(name);
        AccessibleName.Set(button, spoken);
        button.OnClicked += (_, _) => open();
        return button;
    }

    /// <summary>Two lines at most, broken between words, with an ellipsis when it is longer.</summary>
    private static Gtk.Label CenteredName(string name, int chars)
    {
        var label = Gtk.Label.New(name);
        label.SetWrap(true);
        label.SetWrapMode(Pango.WrapMode.Word);
        label.SetLines(2);
        label.SetEllipsize(Pango.EllipsizeMode.End);
        label.SetJustify(Gtk.Justification.Center);
        label.SetMaxWidthChars(chars);
        label.SetWidthChars(chars);
        return label;
    }

    private static Gtk.Widget RowIcon(string icon)
    {
        var image = Gtk.Image.NewFromIconName(icon);
        image.SetPixelSize(24);
        image.SetSizeRequest(RowAvatar, RowAvatar);
        image.SetHalign(Gtk.Align.Center);
        image.AddCssClass("aun-waiting");
        image.AddCssClass("round");
        return image;
    }

    private static Gtk.Widget Waiting(int width, int height, bool round = false)
    {
        var box = Gtk.Box.New(Gtk.Orientation.Horizontal, 0);
        box.SetSizeRequest(width, height);
        box.AddCssClass("aun-waiting");
        if (round)
        {
            box.AddCssClass("round");
            box.SetHalign(Gtk.Align.Center);
            box.SetValign(Gtk.Align.Center);
        }

        return box;
    }

    /// <summary>The channel's picture with "Live" over its lower edge, or the dot of new videos.</summary>
    private Gtk.Widget MarkedAvatar(SubscribedChannel channel, int size)
    {
        var picture = Gtk.Overlay.New();
        picture.SetHalign(Gtk.Align.Center);
        picture.SetChild(ViewerAvatar(channel.DisplayName(_localizer.Language), channel.AvatarUrl, size));
        if (channel.IsLive)
        {
            var live = Gtk.Label.New(_localizer["video.live"]);
            live.AddCssClass("aun-badge");
            live.AddCssClass("on-air");
            live.SetHalign(Gtk.Align.Center);
            live.SetValign(Gtk.Align.End);
            picture.AddOverlay(live);
        }

        if (channel.HasNew)
        {
            var dot = Gtk.Box.New(Gtk.Orientation.Horizontal, 0);
            dot.AddCssClass("aun-new");
            dot.SetHalign(Gtk.Align.End);
            dot.SetValign(Gtk.Align.Start);
            dot.SetMarginEnd(size / 16);
            dot.SetMarginTop(size / 16);
            picture.AddOverlay(dot);
        }

        return picture;
    }

    private Gtk.Widget FindChannelsButton(ViewerSubscriptionsViewModel subscriptions)
    {
        var find = SearchButton(_localizer["viewer.subscriptions.findChannels"], subscriptions.FindChannels);
        find.AddCssClass("suggested-action");
        find.SetHalign(Gtk.Align.Start);
        return find;
    }

    // ---- All subscriptions

    private Gtk.Widget BuildAllSubscriptions(ViewerSubscriptionsViewModel subscriptions, AllSubscriptionsViewModel vm)
    {
        var token = (_searchView = new CancellationTokenSource()).Token;
        var page = Gtk.Box.New(Gtk.Orientation.Vertical, 12);
        page.SetMarginStart(24);
        page.SetMarginEnd(24);
        page.SetMarginTop(24);
        page.SetMarginBottom(24);

        var head = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        var title = ExploreHeading(_localizer["viewer.subscriptions.all"], "title-1");
        title.SetHexpand(true);
        head.Append(title);
        var seen = SearchButton(_localizer["viewer.subscriptions.markAllSeen"], () => _ = vm.MarkAllSeenAsync());
        seen.SetValign(Gtk.Align.Center);
        head.Append(seen);
        page.Append(head);
        var count = ExploreHeading("", "dim-label");
        page.Append(count);

        var tools = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        var search = Gtk.Entry.New();
        search.SetPlaceholderText(_localizer["viewer.subscriptions.search"]);
        AccessibleName.Set(search, _localizer["viewer.subscriptions.search"]);
        search.SetMaxLength(200);
        search.SetHexpand(true);
        search.SetText(vm.Query.Text);
        search.OnChanged += (_, _) => _ = vm.SearchAsync(search.GetText());
        tools.Append(search);
        var clear = StepButton("viewer.subscriptions.clearSearch", "aun-window-close-symbolic");
        clear.OnClicked += (_, _) =>
        {
            search.SetText("");
            search.GrabFocus();
        };
        tools.Append(clear);
        var views = ChoiceGroup("viewer.subscriptions.view");
        var grid = Gtk.ToggleButton.New();
        grid.SetIconName("aun-view-grid-symbolic");
        var list = Gtk.ToggleButton.New();
        list.SetIconName("aun-view-list-symbolic");
        list.SetGroup(grid);
        (subscriptions.AsList ? list : grid).SetActive(true);
        foreach (var (choice, key) in new[] { (grid, "viewer.subscriptions.view.grid"), (list, "viewer.subscriptions.view.list") })
        {
            choice.SetSizeRequest(ControlHeight, ControlHeight);
            choice.SetTooltipText(_localizer[key]);
            AccessibleName.Set(choice, _localizer[key]);
            views.Append(choice);
        }

        tools.Append(views);
        page.Append(tools);

        var narrow = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        var filters = ChoiceGroup("viewer.subscriptions.filter");
        var filterButtons = new Dictionary<SubscriptionFilter, (Gtk.ToggleButton Button, Gtk.Label Text)>();
        foreach (var filter in new[] { SubscriptionFilter.All, SubscriptionFilter.New, SubscriptionFilter.Live })
        {
            var text = Gtk.Label.New("");
            var button = Gtk.ToggleButton.New();
            button.SetChild(text);
            button.SetSizeRequest(-1, ControlHeight);
            if (filterButtons.Count > 0) button.SetGroup(filterButtons[SubscriptionFilter.All].Button);
            filterButtons[filter] = (button, text);
            filters.Append(button);
        }

        filterButtons[vm.Query.Filter].Button.SetActive(true);
        foreach (var (filter, (button, _)) in filterButtons)
            button.OnToggled += (_, _) =>
            {
                if (button.GetActive()) _ = vm.FilterAsync(filter);
            };
        narrow.Append(filters);
        var sorts = new[] { SubscriptionSort.Activity, SubscriptionSort.Name, SubscriptionSort.Recent, SubscriptionSort.Oldest };
        var sort = BuildSelector("viewer.subscriptions.sort", sorts.Select(s => _localizer["viewer.subscriptions.sort." + s.ToString().ToLowerInvariant()]).ToArray(),
            Array.IndexOf(sorts, vm.Query.Sort), i => _ = vm.SortAsync(sorts[i]));
        AccessibleName.Set(sort, _localizer["viewer.subscriptions.sort"]);
        sort.SetHalign(Gtk.Align.End);
        sort.SetHexpand(true);
        narrow.Append(sort);
        page.Append(narrow);

        var results = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        page.Append(results);
        var end = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        page.Append(end);

        var scroll = Gtk.ScrolledWindow.New();
        scroll.SetPolicy(Gtk.PolicyType.Never, Gtk.PolicyType.Automatic);
        scroll.SetVexpand(true);
        scroll.SetChild(page);
        var notice = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        notice.AddCssClass("aun-pinned");
        var whole = Gtk.Box.New(Gtk.Orientation.Vertical, 0);
        whole.Append(scroll);
        whole.Append(notice);

        var cards = new List<(SubscribedChannel Channel, Gtk.Widget Card, Gtk.Widget Opens)>();
        Gtk.FlowBox? flow = null;
        var restored = false;
        SubscribedChannel? undoable = null;
        var adjustment = scroll.GetVadjustment()!;
        adjustment.OnValueChanged += (_, _) =>
        {
            if (restored) vm.Scroll = adjustment.GetValue();
            if (restored && !vm.MoreFailed && adjustment.GetUpper() - adjustment.GetPageSize() - adjustment.GetValue() < 400) _ = vm.LoadMoreAsync();
        };
        grid.OnToggled += (_, _) => Switch(!grid.GetActive());

        WhileOpen(token, Show, handler => vm.Changed += handler, handler => vm.Changed -= handler);
        Show();
        _page.After(() =>
        {
            _ = vm.OpenAsync();
            Settle(() =>
            {
                adjustment.SetValue(Math.Min(vm.Scroll, adjustment.GetUpper() - adjustment.GetPageSize()));
                if (vm.OpenedId is { } id && cards.FirstOrDefault(c => c.Channel.Id == id).Opens is { } opened) opened.GrabFocus();
                vm.OpenedId = null;
                restored = true;
            });
        });

        var keys = Gtk.EventControllerKey.New();
        keys.SetPropagationPhase(Gtk.PropagationPhase.Capture);
        keys.OnKeyPressed += (sender, a) =>
        {
            if (a.Keyval != KeyF5) return false;
            _ = vm.LoadAsync();
            return true;
        };
        whole.AddController(keys);
        return whole;

        // Once the page has its size: a few frames after it is built
        void Settle(Action then)
        {
            var frames = 0;
            page.AddTickCallback((_, _) =>
            {
                if (token.IsCancellationRequested) return false;
                if (++frames < 3) return true;
                then();
                return false;
            });
        }

        // The other view of the same channels, from the same channel on
        void Switch(bool asList)
        {
            if (subscriptions.AsList == asList) return;
            var at = adjustment.GetValue();
            var top = at < 1 ? null : cards.FirstOrDefault(c => c.Card.ComputeBounds(page, out var place) && place.GetY() + place.GetHeight() > at).Channel;
            subscriptions.AsList = asList;
            Clear();
            Show();
            if (top != null)
                Settle(() =>
                {
                    if (cards.FirstOrDefault(c => c.Channel.Id == top.Id).Card is { } card && card.ComputeBounds(page, out var place))
                        adjustment.SetValue(Math.Min(place.GetY(), adjustment.GetUpper() - adjustment.GetPageSize()));
                });
        }

        void Clear()
        {
            ClearSearchBox(results);
            cards.Clear();
            flow = null;
        }

        void Show()
        {
            count.SetText(vm.Count is { } all && all > 0 ? subscriptions.CountText(all) : "");
            count.SetVisible(count.GetText().Length > 0);
            seen.SetVisible(vm.Counts is { New: > 0 });
            var hasTools = !vm.HasNone && (vm.State != LoadState.Error || vm.Query.IsNarrowed);
            tools.SetVisible(hasTools);
            search.SetVisible(vm.CanAsk);
            views.SetHexpand(!vm.CanAsk);
            views.SetHalign(vm.CanAsk ? Gtk.Align.Fill : Gtk.Align.End);
            clear.SetVisible(vm.CanAsk && vm.Query.Text.Length > 0);
            narrow.SetVisible(hasTools && vm.CanAsk);
            foreach (var (filter, (button, text)) in filterButtons)
            {
                int? number = filter switch { SubscriptionFilter.All => vm.Counts?.All, SubscriptionFilter.New => vm.Counts?.New, _ => vm.Counts?.Live };
                var name = _localizer["viewer.subscriptions.filter." + filter.ToString().ToLowerInvariant()];
                text.SetText(number > 0 ? name + " " + _localizer.Number(number.Value) : name);
                if (vm.Query.Filter == filter && !button.GetActive()) button.SetActive(true);
            }

            // "Clear search" and "Show all" end the search from below it
            if (vm.Query.Text.Length == 0 && search.GetText().Trim().Length > 0) search.SetText("");

            var now = vm.State == LoadState.Content ? vm.Channels : Array.Empty<SubscribedChannel>();
            var kept = AllSubscriptionsViewModel.Kept(cards.Select(c => c.Channel).ToList(), now);
            if (kept == 0) Clear();
            if (now.Count > kept && !subscriptions.AsList && flow == null) results.Append(flow = CardGrid());
            foreach (var channel in now.Skip(kept))
            {
                var (card, opens) = subscriptions.AsList ? ChannelRow(subscriptions, vm, channel) : ChannelCard(subscriptions, vm, channel);
                cards.Add((channel, card, opens));
                if (flow == null) results.Append(card);
                else AddCard(flow, card);
            }

            if (vm.State == LoadState.Loading) ShowWaiting();
            else if (vm.State == LoadState.Error)
            {
                results.Append(ExploreHeading(_localizer["viewer.subscriptions.channelsFailed"]));
                results.Append(StartButton("viewer.subscriptions.retry", () => _ = vm.LoadAsync()));
            }
            else if (vm.HasNone)
            {
                results.Append(ExploreHeading(_localizer["viewer.subscriptions.empty.notSubscribed"]));
                results.Append(FindChannelsButton(subscriptions));
            }
            else if (vm.IsEmpty)
            {
                results.Append(ExploreHeading(_localizer[vm.EmptyKey]));
                if (vm.Query.IsNarrowed)
                    results.Append(StartButton(vm.Query.Text.Length > 0 ? "viewer.subscriptions.clearSearch" : "viewer.subscriptions.showAll", () => _ = vm.ShowAllAsync()));
            }

            ClearSearchBox(end);
            if (vm.State == LoadState.Content && vm.HasMore)
            {
                if (vm.MoreFailed) end.Append(ExploreHeading(_localizer["viewer.subscriptions.moreFailed"], "dim-label"));
                end.Append(vm.IsLoadingMore ? ExploreHeading(_localizer["viewer.explore.loading"], "dim-label")
                    : StartButton(vm.MoreFailed ? "viewer.subscriptions.retry" : "viewer.search.more", () => _ = vm.LoadMoreAsync()));
            }

            ShowNotice();
        }

        void ShowWaiting()
        {
            if (subscriptions.AsList)
                for (var i = 0; i < 6; i++) results.Append(Waiting(-1, ListAvatar + 24));
            else
            {
                var waiting = CardGrid();
                for (var i = 0; i < 8; i++) AddCard(waiting, Waiting(160, 230));
                results.Append(waiting);
            }

            AccessibleName.Set(results, _localizer["viewer.subscriptions.loading"]);
        }

        // What came of the last action, in reach at the lower edge wherever the list is
        void ShowNotice()
        {
            ClearSearchBox(notice);
            var text = vm.FailureKey is { } failure ? _localizer[failure]
                : vm.Undoable is { } gone ? _localizer.Format("viewer.subscriptions.unsubscribed", Localizer.Isolate(gone.DisplayName(_localizer.Language))) : null;
            notice.SetVisible(text != null);
            if (text != null)
            {
                var label = Gtk.Label.New(text);
                label.SetWrap(true);
                label.SetXalign(0);
                label.SetHexpand(true);
                notice.Append(label);
                if (vm.Undoable != null)
                {
                    var undo = StartButton("viewer.subscriptions.undo", () => _ = vm.UndoAsync());
                    undo.AddCssClass("suggested-action");
                    notice.Append(undo);
                    // The button that was pressed is gone with its channel
                    if (!ReferenceEquals(undoable, vm.Undoable)) undo.GrabFocus();
                }

                var close = StepButton("viewer.subscriptions.dismiss", "aun-window-close-symbolic");
                close.OnClicked += (_, _) => vm.CloseNotice();
                notice.Append(close);
            }

            undoable = vm.Undoable;
        }
    }

    private Gtk.Button StartButton(string key, Action action)
    {
        var button = SearchButton(_localizer[key], action);
        button.SetHalign(Gtk.Align.Start);
        return button;
    }

    /// <summary>A few choices of one kind beside each other, said as one group.</summary>
    private Gtk.Box ChoiceGroup(string key)
    {
        var group = Gtk.Box.New(Gtk.Orientation.Horizontal, 0);
        group.AccessibleRole = Gtk.AccessibleRole.Group;
        group.AddCssClass("linked");
        group.SetValign(Gtk.Align.Center);
        AccessibleName.Set(group, _localizer[key]);
        return group;
    }

    /// <summary>As many columns as fit, two at least; every card is as high as the highest.</summary>
    private static Gtk.FlowBox CardGrid()
    {
        var flow = Gtk.FlowBox.New();
        flow.SetSelectionMode(Gtk.SelectionMode.None);
        flow.SetHomogeneous(true);
        flow.SetMinChildrenPerLine(2);
        flow.SetMaxChildrenPerLine(8);
        flow.SetColumnSpacing(12);
        flow.SetRowSpacing(12);
        // The cards fill their line; the lines do not fill the page
        flow.SetVexpand(false);
        return flow;
    }

    private static void AddCard(Gtk.FlowBox flow, Gtk.Widget card)
    {
        var child = Gtk.FlowBoxChild.New();
        // The card's own buttons take the focus
        child.SetFocusable(false);
        child.SetChild(card);
        flow.Append(child);
    }

    private (Gtk.Widget Card, Gtk.Widget Opens) ChannelCard(ViewerSubscriptionsViewModel subscriptions, AllSubscriptionsViewModel vm, SubscribedChannel channel)
    {
        var body = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
        body.Append(MarkedAvatar(channel, CardAvatar));
        var name = CenteredName(channel.DisplayName(_localizer.Language), 16);
        name.AddCssClass("heading");
        body.Append(name);
        if (subscriptions.SubscribersText(channel) is { Length: > 0 } subscribers) body.Append(OneLineCentered(subscribers));
        var open = OpenButton(subscriptions, vm, channel, body, subscriptions.SubscribersText(channel));
        open.SetVexpand(true);

        var card = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        card.AddCssClass("card");
        card.Append(open);
        var subscribed = SubscribedButton(vm, channel);
        subscribed.SetMarginStart(8);
        subscribed.SetMarginEnd(8);
        subscribed.SetMarginBottom(8);
        card.Append(subscribed);
        return (card, open);
    }

    private static Gtk.Label OneLineCentered(string text)
    {
        var label = OneLine(text);
        label.SetHalign(Gtk.Align.Center);
        return label;
    }

    private (Gtk.Widget Card, Gtk.Widget Opens) ChannelRow(ViewerSubscriptionsViewModel subscriptions, AllSubscriptionsViewModel vm, SubscribedChannel channel)
    {
        var body = Gtk.Box.New(Gtk.Orientation.Horizontal, 14);
        body.Append(MarkedAvatar(channel, ListAvatar));
        var words = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
        words.SetValign(Gtk.Align.Center);
        words.SetHexpand(true);
        var name = Gtk.Label.New(channel.DisplayName(_localizer.Language));
        name.SetHalign(Gtk.Align.Start);
        name.SetEllipsize(Pango.EllipsizeMode.End);
        name.AddCssClass("heading");
        words.Append(name);
        var facts = _localizer.JoinWrapped(subscriptions.HandleText(channel), subscriptions.SubscribersText(channel), subscriptions.LatestText(channel));
        if (facts.Length > 0)
        {
            var line = OneLine(facts);
            // In a narrow window the newest video goes on in a second line
            line.SetWrap(true);
            line.SetLines(2);
            line.SetXalign(0);
            words.Append(line);
        }

        body.Append(words);
        var open = OpenButton(subscriptions, vm, channel, body, facts);
        open.SetHexpand(true);

        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        row.AddCssClass("card");
        row.Append(open);
        var subscribed = SubscribedButton(vm, channel);
        subscribed.SetValign(Gtk.Align.Center);
        subscribed.SetMarginEnd(12);
        row.Append(subscribed);
        return (row, open);
    }

    private Gtk.Button OpenButton(ViewerSubscriptionsViewModel subscriptions, AllSubscriptionsViewModel vm, SubscribedChannel channel, Gtk.Widget body, string facts)
    {
        var open = Gtk.Button.New();
        open.AddCssClass("flat");
        open.AddCssClass("aun-channel");
        open.SetChild(body);
        open.SetTooltipText(channel.DisplayName(_localizer.Language));
        AccessibleName.Set(open, _localizer.Join(subscriptions.Spoken(channel), facts));
        open.OnClicked += (_, _) =>
        {
            vm.OpenedId = channel.Id;
            subscriptions.OpenChannel(channel);
        };
        return open;
    }

    private Gtk.Button SubscribedButton(AllSubscriptionsViewModel vm, SubscribedChannel channel)
    {
        var button = Gtk.Button.NewWithLabel(_localizer["viewer.card.subscribed"]);
        button.SetSizeRequest(-1, ControlHeight);
        AccessibleName.Set(button, _localizer.Format("viewer.subscriptions.unsubscribeFrom", Localizer.Isolate(channel.DisplayName(_localizer.Language))));
        button.OnClicked += (_, _) => _ = AskUnsubscribeAsync(vm, channel);
        return button;
    }

    private async Task AskUnsubscribeAsync(AllSubscriptionsViewModel vm, SubscribedChannel channel)
    {
        var done = new TaskCompletionSource<bool>();
        var name = channel.DisplayName(_localizer.Language);
        var dialog = Adw.AlertDialog.New(_localizer.Format("viewer.subscriptions.unsubscribeTitle", Localizer.Isolate(name)), _localizer["viewer.subscriptions.unsubscribeMessage"]);
        dialog.AddResponse("cancel", _localizer["viewer.subscriptions.keep"]);
        dialog.AddResponse("confirm", _localizer["viewer.subscriptions.unsubscribe"]);
        dialog.SetResponseAppearance("confirm", Adw.ResponseAppearance.Destructive);
        dialog.SetDefaultResponse("cancel");
        dialog.SetCloseResponse("cancel");
        dialog.OnResponse += (_, a) => done.TrySetResult(a.Response == "confirm");
        dialog.Present(_window);
        if (await done.Task) await vm.UnsubscribeAsync(channel);
    }

    /// <summary>CI's scene of the question before an unsubscribe.</summary>
    public async Task AskFirstUnsubscribeAsync()
    {
        await Task.Delay(1_500);
        if (_navigator.Current is Route.AllSubscriptions route && _search?.Subscriptions?.PageOf(route) is { Channels.Count: > 0 } page)
            await AskUnsubscribeAsync(page, page.Channels[0]);
    }
}
