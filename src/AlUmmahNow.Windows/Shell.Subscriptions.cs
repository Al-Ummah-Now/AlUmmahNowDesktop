using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.Theme;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.Contrast;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.Updates.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace AlUmmahNow.Windows;

/// <summary>The channels the person is subscribed to: the row above the videos of Subscriptions, and the page of all of them.</summary>
public sealed partial class Shell
{
    private const double RowItemWidth = 112, CardMinWidth = 176;
    private const int RowAvatar = 64, CardAvatar = 96, ListAvatar = 56;

    /// <summary>The least a control for the pointer may be.</summary>
    private const double ControlHeight = 44;

    /// <summary>Follows a model that outlives the page until the page is left.</summary>
    private static void WhileOpen(CancellationToken token, Action show, Action<Action> follow, Action<Action> leave)
    {
        follow(show);
        token.Register(() => leave(show));
    }

    // ---- The row

    private FrameworkElement BuildChannelsRow(ViewerSubscriptionsViewModel subscriptions, CancellationToken token)
    {
        var row = subscriptions.Row;
        var section = new StackPanel { Spacing = 8 };
        var head = new Grid { ColumnSpacing = 8 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var headingText = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        headingText.Children.Add(new TextBlock { Text = _localizer["viewer.subscriptions.channels"], FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        var count = MutedText("");
        count.VerticalAlignment = VerticalAlignment.Center;
        headingText.Children.Add(count);
        headingText.Children.Add(new FontIcon { Glyph = "\uE76C", FontSize = 12, MirroredWhenRightToLeft = true });
        var heading = PlainButton(headingText, subscriptions.OpenAll);
        heading.HorizontalAlignment = HorizontalAlignment.Left;
        heading.Padding = new Thickness(6, 4, 6, 4);
        heading.Margin = new Thickness(-6, 0, 0, 0);
        head.Children.Add(heading);
        var back = IconButton("viewer.subscriptions.previous", "\uE76B");
        var on = IconButton("viewer.subscriptions.next", "\uE76C");
        Grid.SetColumn(back, 1);
        Grid.SetColumn(on, 2);
        head.Children.Add(back);
        head.Children.Add(on);
        section.Children.Add(head);

        var state = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        section.Children.Add(state);

        var items = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        var end = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        var strip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Enabled };
        strip.Children.Add(items);
        strip.Children.Add(end);
        strip.Children.Add(RowItem(RowIcon("\uF0E2"), _localizer["viewer.subscriptions.all"], _localizer["viewer.subscriptions.all"], subscriptions.OpenAll));
        var scroll = new ScrollViewer
        {
            Content = strip, HorizontalScrollMode = ScrollMode.Enabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        section.Children.Add(scroll);

        void Step(int direction) =>
            scroll.ChangeView(Math.Clamp(scroll.HorizontalOffset + direction * Math.Max(RowItemWidth, scroll.ViewportWidth * 0.8), 0, scroll.ScrollableWidth), null, null);
        void Moved()
        {
            back.IsEnabled = scroll.HorizontalOffset > 1;
            on.IsEnabled = scroll.ScrollableWidth - scroll.HorizontalOffset > 1;
            if (scroll.ViewportWidth > 0 && row.HasMore && !row.MoreFailed && scroll.ScrollableWidth - scroll.HorizontalOffset < RowItemWidth * 3)
                CrashLog.Observe(row.LoadMoreAsync(), "load more subscribed channels");
        }

        back.Click += (_, _) => Step(-1);
        on.Click += (_, _) => Step(1);
        scroll.ViewChanged += (_, _) => Moved();
        scroll.SizeChanged += (_, _) => Moved();
        strip.SizeChanged += (_, _) => Moved();

        IReadOnlyList<SubscribedChannel> shown = Array.Empty<SubscribedChannel>();
        WhileOpen(token, Show, handler => row.Changed += handler, handler => row.Changed -= handler);
        Show();
        _page.After(() => CrashLog.Observe(row.LoadAsync(), "load the subscribed channels"));
        return section;

        void Show()
        {
            section.Visibility = Shown(!row.HasNone);
            var ready = row.State == LoadState.Content;
            count.Text = ready ? subscriptions.CountText(row.Count) : "";
            AutomationName(heading, _localizer.Join(_localizer["viewer.subscriptions.channels"], count.Text, _localizer["viewer.subscriptions.all"]));
            scroll.Visibility = back.Visibility = on.Visibility = Shown(ready);
            state.Visibility = Shown(!ready);
            state.Children.Clear();
            if (row.State == LoadState.Loading)
            {
                for (var i = 0; i < 6; i++) state.Children.Add(Waiting(RowAvatar, RowAvatar, RowAvatar / 2d));
                AutomationName(state, _localizer["viewer.subscriptions.loading"]);
            }
            else if (row.State == LoadState.Error)
            {
                state.Children.Add(new TextBlock { Text = _localizer["viewer.subscriptions.channelsFailed"], VerticalAlignment = VerticalAlignment.Center });
                state.Children.Add(SearchButton(_localizer["viewer.subscriptions.retry"], () => CrashLog.Observe(row.LoadAsync(), "load the subscribed channels")));
            }

            var now = row.Channels;
            var kept = AllSubscriptionsViewModel.Kept(shown, now);
            if (kept == 0) items.Children.Clear();
            foreach (var channel in now.Skip(kept))
                items.Children.Add(RowItem(MarkedAvatar(channel, RowAvatar), channel.DisplayName(_localizer.Language), subscriptions.Spoken(channel),
                    () => subscriptions.OpenChannel(channel)));
            shown = now;

            end.Children.Clear();
            if (row.IsLoadingMore) end.Children.Add(new Border { Width = RowItemWidth, Padding = new Thickness(0, 8, 0, 0), Child = Waiting(RowAvatar, RowAvatar, RowAvatar / 2d) });
            else if (row.MoreFailed)
                end.Children.Add(RowItem(RowIcon("\uE72C"), _localizer["viewer.subscriptions.retry"],
                    _localizer.Join(_localizer["viewer.subscriptions.moreFailed"], _localizer["viewer.subscriptions.retry"]),
                    () => CrashLog.Observe(row.LoadMoreAsync(), "load more subscribed channels")));
            Moved();
        }
    }

    private TextBlock MutedText(string text) => new()
    {
        Text = text, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1,
        Foreground = ViewerTheme.Brush("TextSecondary", IsDark, HighContrastRole.Text),
    };

    /// <summary>A button without a box of its own until the pointer or the focus is on it.</summary>
    private static Button PlainButton(FrameworkElement content, Action action)
    {
        var button = new Button
        {
            Content = content, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch,
        };
        button.Click += (_, _) => action();
        return button;
    }

    private Button IconButton(string label, string glyph)
    {
        var button = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = 14, MirroredWhenRightToLeft = true }, MinHeight = 36, MinWidth = 36, Padding = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        AutomationName(button, _localizer[label]);
        ToolTipService.SetToolTip(button, _localizer[label]);
        return button;
    }

    private static Button RowItem(FrameworkElement picture, string name, string spoken, Action open)
    {
        var body = new StackPanel { Spacing = 6 };
        body.Children.Add(picture);
        body.Children.Add(CenteredName(name, 13));
        var button = PlainButton(body, open);
        button.Width = RowItemWidth;
        button.Padding = new Thickness(4, 8, 4, 8);
        button.VerticalAlignment = VerticalAlignment.Top;
        AutomationName(button, spoken);
        ToolTipService.SetToolTip(button, name);
        return button;
    }

    /// <summary>Two lines at most, broken between words, with an ellipsis when it is longer.</summary>
    private static TextBlock CenteredName(string name, double size) => new()
    {
        Text = name, FontSize = size, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.WrapWholeWords, MaxLines = 2,
        TextTrimming = TextTrimming.CharacterEllipsis,
    };

    private FrameworkElement RowIcon(string glyph)
    {
        var circle = Waiting(RowAvatar, RowAvatar, RowAvatar / 2d);
        circle.HorizontalAlignment = HorizontalAlignment.Center;
        circle.Child = new FontIcon { Glyph = glyph, FontSize = 22 };
        return circle;
    }

    private Border Waiting(double width, double height, double corner) => new()
    {
        Width = width, Height = height, CornerRadius = new CornerRadius(corner),
        Background = ViewerTheme.Brush("TextSecondary", IsDark, 0.18, HighContrastRole.Window),
        BorderBrush = ViewerTheme.Brush("TextSecondary", IsDark, 0.18, HighContrastRole.Text), BorderThickness = new Thickness(1),
    };

    /// <summary>The channel's picture with "Live" over its lower edge, or the dot of new videos.</summary>
    private Grid MarkedAvatar(SubscribedChannel channel, int size)
    {
        var picture = new Grid { Width = size, Height = size, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        picture.Children.Add(ViewerAvatar(channel.DisplayName(_localizer.Language), channel.AvatarUrl, size));
        if (channel.IsLive)
        {
            var live = Badge(_localizer["video.live"], true);
            live.HorizontalAlignment = HorizontalAlignment.Center;
            live.VerticalAlignment = VerticalAlignment.Bottom;
            picture.Children.Add(live);
        }

        if (channel.HasNew)
            picture.Children.Add(new Border
            {
                Width = 16, Height = 16, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(2), Background = Gold,
                BorderBrush = SystemBrushes.Brush(IsDark ? Night : Parchment, HighContrastRole.Window),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, size / 16d, size / 16d, 0),
            });
        return picture;
    }

    private Button FindChannelsButton(ViewerSubscriptionsViewModel subscriptions)
    {
        var find = SearchButton(_localizer["viewer.subscriptions.findChannels"], subscriptions.FindChannels);
        find.Style = ViewerTheme.AccentButton;
        return find;
    }

    // ---- All subscriptions

    private FrameworkElement BuildAllSubscriptions(ViewerSubscriptionsViewModel subscriptions, AllSubscriptionsViewModel vm)
    {
        var token = (_searchView = new CancellationTokenSource()).Token;
        var page = new StackPanel { Padding = new Thickness(24), Spacing = 12 };

        var head = new Grid { ColumnSpacing = 12 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = ExploreHeading(_localizer["viewer.subscriptions.all"], 26);
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level1);
        head.Children.Add(title);
        var seen = SearchButton(_localizer["viewer.subscriptions.markAllSeen"], () => CrashLog.Observe(vm.MarkAllSeenAsync(), "mark subscriptions as seen"));
        seen.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(seen, 1);
        head.Children.Add(seen);
        page.Children.Add(head);
        var count = MutedText("");
        page.Children.Add(count);

        var tools = new Grid();
        tools.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        tools.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        tools.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var search = new TextBox
        {
            PlaceholderText = _localizer["viewer.subscriptions.search"], MaxLength = 200, Text = vm.Query.Text, MinHeight = ControlHeight,
            VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(12, 11, 12, 8),
        };
        AutomationName(search, _localizer["viewer.subscriptions.search"]);
        search.TextChanged += (_, _) => CrashLog.Observe(vm.SearchAsync(search.Text), "search the subscribed channels");
        tools.Children.Add(search);
        var clear = IconButton("viewer.subscriptions.clearSearch", "\uE711");
        clear.MinWidth = clear.MinHeight = ControlHeight;
        clear.Margin = new Thickness(4, 0, 0, 0);
        clear.Click += (_, _) =>
        {
            search.Text = "";
            search.Focus(FocusState.Programmatic);
        };
        Grid.SetColumn(clear, 1);
        tools.Children.Add(clear);
        Action<bool> switchView = _ => { };
        var (views, viewButtons) = ChoiceGroup("viewer.subscriptions.view", 2, subscriptions.AsList ? 1 : 0, i => switchView(i == 1));
        foreach (var (button, glyph, key) in new[] { (viewButtons[0], "\uF0E2", "viewer.subscriptions.view.grid"), (viewButtons[1], "\uEA37", "viewer.subscriptions.view.list") })
        {
            button.Content = new FontIcon { Glyph = glyph, FontSize = 16, MirroredWhenRightToLeft = true };
            button.MinWidth = ControlHeight;
            AutomationName(button, _localizer[key]);
            ToolTipService.SetToolTip(button, _localizer[key]);
        }

        views.Margin = new Thickness(12, 0, 0, 0);
        Grid.SetColumn(views, 2);
        tools.Children.Add(views);
        page.Children.Add(tools);

        var narrow = new Grid { ColumnSpacing = 12 };
        narrow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        narrow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var filters = new[] { SubscriptionFilter.All, SubscriptionFilter.New, SubscriptionFilter.Live };
        var (filterGroup, filterButtons) = ChoiceGroup("viewer.subscriptions.filter", filters.Length, Array.IndexOf(filters, vm.Query.Filter),
            i => CrashLog.Observe(vm.FilterAsync(filters[i]), "filter the subscribed channels"));
        narrow.Children.Add(filterGroup);
        var sorts = new[] { SubscriptionSort.Activity, SubscriptionSort.Name, SubscriptionSort.Recent, SubscriptionSort.Oldest };
        var sort = new ComboBox { MinHeight = ControlHeight, VerticalAlignment = VerticalAlignment.Center };
        foreach (var choice in sorts) sort.Items.Add(_localizer["viewer.subscriptions.sort." + choice.ToString().ToLowerInvariant()]);
        sort.SelectedIndex = Array.IndexOf(sorts, vm.Query.Sort);
        AutomationName(sort, _localizer["viewer.subscriptions.sort"]);
        ToolTipService.SetToolTip(sort, _localizer["viewer.subscriptions.sort"]);
        sort.SelectionChanged += (_, _) =>
        {
            if (sort.SelectedIndex >= 0) CrashLog.Observe(vm.SortAsync(sorts[sort.SelectedIndex]), "sort the subscribed channels");
        };
        Grid.SetColumn(sort, 1);
        narrow.Children.Add(sort);
        page.Children.Add(narrow);

        var results = new StackPanel { Spacing = 8 };
        page.Children.Add(results);
        var end = new StackPanel { Spacing = 8 };
        page.Children.Add(end);

        var scroll = new ScrollViewer
        {
            Content = page,
            HorizontalScrollMode = ScrollMode.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        var notice = new Border { Padding = new Thickness(24, 10, 24, 10), Background = ViewerTheme.Brush("Surface", IsDark, HighContrastRole.Window) };
        AutomationProperties.SetLiveSetting(notice, AutomationLiveSetting.Polite);
        var whole = new Grid();
        whole.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        whole.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        whole.Children.Add(scroll);
        Grid.SetRow(notice, 1);
        whole.Children.Add(notice);

        var cards = new List<(SubscribedChannel Channel, FrameworkElement Card, Button Opens)>();
        CardGrid? flow = null;
        var restored = false;
        SubscribedChannel? undoable = null;
        switchView = Switch;
        scroll.ViewChanged += (_, _) =>
        {
            if (!restored) return;
            vm.Scroll = scroll.VerticalOffset;
            if (!vm.MoreFailed && scroll.ScrollableHeight - scroll.VerticalOffset < 400) CrashLog.Observe(vm.LoadMoreAsync(), "load more subscriptions");
        };

        WhileOpen(token, Show, handler => vm.Changed += handler, handler => vm.Changed -= handler);
        Show();
        _page.After(() =>
        {
            CrashLog.Observe(vm.OpenAsync(), "load all subscriptions");
            Settle(() =>
            {
                scroll.ChangeView(null, Math.Min(vm.Scroll, scroll.ScrollableHeight), null, true);
                if (vm.OpenedId is { } id && cards.FirstOrDefault(c => c.Channel.Id == id).Opens is { } opened) opened.Focus(FocusState.Programmatic);
                vm.OpenedId = null;
                restored = true;
            });
        });

        var refresh = new KeyboardAccelerator { Key = global::Windows.System.VirtualKey.F5 };
        refresh.Invoked += (_, a) =>
        {
            a.Handled = true;
            CrashLog.Observe(vm.LoadAsync(), "refresh all subscriptions");
        };
        whole.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
        whole.KeyboardAccelerators.Add(refresh);
        return whole;

        // Once the page has its size
        void Settle(Action then)
        {
            var passes = 0;
            EventHandler<object>? laidOut = null;
            laidOut = (_, _) =>
            {
                if (!token.IsCancellationRequested && (++passes < 2 || scroll.ViewportHeight <= 0)) return;
                page.LayoutUpdated -= laidOut;
                if (!token.IsCancellationRequested) then();
            };
            page.LayoutUpdated += laidOut;
            page.InvalidateMeasure();
        }

        double Top(FrameworkElement card) => card.TransformToVisual(page).TransformPoint(new global::Windows.Foundation.Point(0, 0)).Y;

        // The other view of the same channels, from the same channel on
        void Switch(bool asList)
        {
            if (subscriptions.AsList == asList) return;
            var at = scroll.VerticalOffset;
            var top = at < 1 ? null : cards.FirstOrDefault(c => Top(c.Card) + c.Card.ActualHeight > at).Channel;
            subscriptions.AsList = asList;
            Clear();
            Show();
            if (top != null)
                Settle(() =>
                {
                    if (cards.FirstOrDefault(c => c.Channel.Id == top.Id).Card is { } card) scroll.ChangeView(null, Math.Min(Top(card), scroll.ScrollableHeight), null, true);
                });
        }

        void Clear()
        {
            results.Children.Clear();
            cards.Clear();
            flow = null;
        }

        void Show()
        {
            count.Text = vm.Count is { } all && all > 0 ? subscriptions.CountText(all) : "";
            count.Visibility = Shown(count.Text.Length > 0);
            seen.Visibility = Shown(vm.Counts is { New: > 0 });
            var hasTools = !vm.HasNone && (vm.State != LoadState.Error || vm.Query.IsNarrowed);
            tools.Visibility = Shown(hasTools);
            search.Visibility = Shown(vm.CanAsk);
            clear.Visibility = Shown(vm.CanAsk && vm.Query.Text.Length > 0);
            narrow.Visibility = Shown(hasTools && vm.CanAsk);
            for (var i = 0; i < filters.Length; i++)
            {
                int? number = filters[i] switch { SubscriptionFilter.All => vm.Counts?.All, SubscriptionFilter.New => vm.Counts?.New, _ => vm.Counts?.Live };
                var name = _localizer["viewer.subscriptions.filter." + filters[i].ToString().ToLowerInvariant()];
                filterButtons[i].Content = number > 0 ? name + " " + _localizer.Number(number.Value) : name;
                filterButtons[i].IsChecked = vm.Query.Filter == filters[i];
            }

            // "Clear search" ends the search from below it
            if (vm.Query.Text.Length == 0 && search.Text.Trim().Length > 0) search.Text = "";

            var now = vm.State == LoadState.Content ? vm.Channels : Array.Empty<SubscribedChannel>();
            var kept = AllSubscriptionsViewModel.Kept(cards.Select(c => c.Channel).ToList(), now);
            if (kept == 0) Clear();
            if (now.Count > kept && !subscriptions.AsList && flow == null) results.Children.Add(flow = new CardGrid());
            foreach (var channel in now.Skip(kept))
            {
                var (card, opens) = subscriptions.AsList ? ChannelRow(subscriptions, vm, channel) : ChannelCard(subscriptions, vm, channel);
                cards.Add((channel, card, opens));
                if (flow == null) results.Children.Add(card);
                else flow.Add(card);
            }

            if (vm.State == LoadState.Loading) ShowWaiting();
            else if (vm.State == LoadState.Error)
            {
                results.Children.Add(new TextBlock { Text = _localizer["viewer.subscriptions.channelsFailed"], TextWrapping = TextWrapping.Wrap });
                results.Children.Add(SearchButton(_localizer["viewer.subscriptions.retry"], () => CrashLog.Observe(vm.LoadAsync(), "load all subscriptions")));
            }
            else if (vm.HasNone)
            {
                results.Children.Add(new TextBlock { Text = _localizer["viewer.subscriptions.empty.notSubscribed"], TextWrapping = TextWrapping.Wrap });
                results.Children.Add(FindChannelsButton(subscriptions));
            }
            else if (vm.IsEmpty)
            {
                results.Children.Add(new TextBlock { Text = _localizer[vm.EmptyKey], TextWrapping = TextWrapping.Wrap });
                if (vm.Query.IsNarrowed)
                    results.Children.Add(SearchButton(_localizer[vm.Query.Text.Length > 0 ? "viewer.subscriptions.clearSearch" : "viewer.subscriptions.showAll"],
                        () => CrashLog.Observe(vm.ShowAllAsync(), "show all subscriptions")));
            }

            end.Children.Clear();
            if (vm.State == LoadState.Content && vm.HasMore)
            {
                if (vm.MoreFailed) end.Children.Add(MutedText(_localizer["viewer.subscriptions.moreFailed"]));
                end.Children.Add(vm.IsLoadingMore ? MutedText(_localizer["viewer.explore.loading"])
                    : SearchButton(_localizer[vm.MoreFailed ? "viewer.subscriptions.retry" : "viewer.search.more"], () => CrashLog.Observe(vm.LoadMoreAsync(), "load more subscriptions")));
            }

            ShowNotice();
        }

        void ShowWaiting()
        {
            if (subscriptions.AsList)
                for (var i = 0; i < 6; i++) results.Children.Add(Waiting(double.NaN, ListAvatar + 24, 8));
            else
            {
                var waiting = new CardGrid();
                for (var i = 0; i < 8; i++) waiting.Add(Waiting(double.NaN, 230, 8));
                results.Children.Add(waiting);
            }

            AutomationName(results, _localizer["viewer.subscriptions.loading"]);
        }

        // What came of the last action, in reach at the lower edge wherever the list is
        void ShowNotice()
        {
            var text = vm.FailureKey is { } failure ? _localizer[failure]
                : vm.Undoable is { } gone ? _localizer.Format("viewer.subscriptions.unsubscribed", Localizer.Isolate(gone.DisplayName(_localizer.Language))) : null;
            notice.Visibility = Shown(text != null);
            notice.Child = null;
            if (text != null)
            {
                var line = new Grid { ColumnSpacing = 12 };
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                line.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
                if (vm.Undoable != null)
                {
                    var undo = SearchButton(_localizer["viewer.subscriptions.undo"], () => CrashLog.Observe(vm.UndoAsync(), "undo an unsubscribe"));
                    undo.Style = ViewerTheme.AccentButton;
                    Grid.SetColumn(undo, 1);
                    line.Children.Add(undo);
                    // The button that was pressed is gone with its channel
                    if (!ReferenceEquals(undoable, vm.Undoable)) undo.Loaded += (_, _) => undo.Focus(FocusState.Programmatic);
                }

                var close = IconButton("viewer.subscriptions.dismiss", "\uE711");
                close.Click += (_, _) => vm.CloseNotice();
                Grid.SetColumn(close, 2);
                line.Children.Add(close);
                notice.Child = line;
            }

            undoable = vm.Undoable;
        }
    }

    /// <summary>A few choices of one kind beside each other, said as one group; one of them is always on.</summary>
    private (StackPanel Group, ToggleButton[] Buttons) ChoiceGroup(string key, int count, int selected, Action<int> choose)
    {
        var group = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        AutomationName(group, _localizer[key]);
        AutomationProperties.SetAutomationControlType(group, AutomationControlType.Group);
        var buttons = new ToggleButton[count];
        for (var i = 0; i < count; i++)
        {
            var index = i;
            var button = buttons[i] = new ToggleButton { MinHeight = ControlHeight, IsChecked = i == selected };
            button.Click += (_, _) =>
            {
                for (var other = 0; other < buttons.Length; other++) buttons[other].IsChecked = other == index;
                choose(index);
            };
            group.Children.Add(button);
        }

        return (group, buttons);
    }

    /// <summary>As many columns as fit, two at least; the cards beside each other are equally high.</summary>
    private sealed partial class CardGrid : Grid
    {
        private int _columns;

        public CardGrid()
        {
            ColumnSpacing = RowSpacing = 12;
            SizeChanged += (_, e) => Arrange(Math.Max(2, (int)((e.NewSize.Width + ColumnSpacing) / (CardMinWidth + ColumnSpacing))));
            Arrange(4);
        }

        public void Add(FrameworkElement card)
        {
            Children.Add(card);
            Place(card, Children.Count - 1);
        }

        private void Arrange(int columns)
        {
            if (columns == _columns) return;
            _columns = columns;
            ColumnDefinitions.Clear();
            RowDefinitions.Clear();
            for (var i = 0; i < columns; i++) ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (var i = 0; i < Children.Count; i++) Place((FrameworkElement)Children[i], i);
        }

        private void Place(FrameworkElement card, int index)
        {
            while (RowDefinitions.Count <= index / _columns) RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            SetRow(card, index / _columns);
            SetColumn(card, index % _columns);
        }
    }

    private Border CardBox(FrameworkElement child) => new()
    {
        Child = child, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1),
        Background = ViewerTheme.Brush("Surface", IsDark, HighContrastRole.Window),
        BorderBrush = ViewerTheme.Brush("Outline", IsDark, HighContrastRole.Text),
    };

    private (FrameworkElement Card, Button Opens) ChannelCard(ViewerSubscriptionsViewModel subscriptions, AllSubscriptionsViewModel vm, SubscribedChannel channel)
    {
        var body = new StackPanel { Spacing = 6 };
        body.Children.Add(MarkedAvatar(channel, CardAvatar));
        var name = CenteredName(channel.DisplayName(_localizer.Language), 15);
        name.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        body.Children.Add(name);
        var subscribers = subscriptions.SubscribersText(channel);
        if (subscribers.Length > 0)
        {
            var line = MutedText(subscribers);
            line.HorizontalAlignment = HorizontalAlignment.Center;
            body.Children.Add(line);
        }

        var open = OpenButton(subscriptions, vm, channel, body, subscribers);
        open.VerticalAlignment = VerticalAlignment.Stretch;
        open.VerticalContentAlignment = VerticalAlignment.Top;
        open.Padding = new Thickness(8, 12, 8, 8);
        var card = new Grid { RowSpacing = 4 };
        card.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        card.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        card.Children.Add(open);
        var subscribed = SubscribedButton(vm, channel);
        subscribed.HorizontalAlignment = HorizontalAlignment.Stretch;
        subscribed.Margin = new Thickness(8, 0, 8, 8);
        Grid.SetRow(subscribed, 1);
        card.Children.Add(subscribed);
        return (CardBox(card), open);
    }

    private (FrameworkElement Card, Button Opens) ChannelRow(ViewerSubscriptionsViewModel subscriptions, AllSubscriptionsViewModel vm, SubscribedChannel channel)
    {
        var body = new Grid { ColumnSpacing = 14 };
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        body.Children.Add(MarkedAvatar(channel, ListAvatar));
        var words = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(new TextBlock
        {
            Text = channel.DisplayName(_localizer.Language), FontSize = 15, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        var facts = _localizer.JoinWrapped(subscriptions.HandleText(channel), subscriptions.SubscribersText(channel), subscriptions.LatestText(channel));
        if (facts.Length > 0)
        {
            var line = MutedText(facts);
            // In a narrow window the newest video goes on in a second line
            line.TextWrapping = TextWrapping.WrapWholeWords;
            line.MaxLines = 2;
            words.Children.Add(line);
        }

        Grid.SetColumn(words, 1);
        body.Children.Add(words);
        var open = OpenButton(subscriptions, vm, channel, body, facts);
        open.Padding = new Thickness(12);
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(open);
        var subscribed = SubscribedButton(vm, channel);
        subscribed.VerticalAlignment = VerticalAlignment.Center;
        subscribed.Margin = new Thickness(0, 0, 12, 0);
        Grid.SetColumn(subscribed, 1);
        row.Children.Add(subscribed);
        return (CardBox(row), open);
    }

    private Button OpenButton(ViewerSubscriptionsViewModel subscriptions, AllSubscriptionsViewModel vm, SubscribedChannel channel, FrameworkElement body, string facts)
    {
        var open = PlainButton(body, () =>
        {
            vm.OpenedId = channel.Id;
            subscriptions.OpenChannel(channel);
        });
        open.HorizontalAlignment = HorizontalAlignment.Stretch;
        AutomationName(open, _localizer.Join(subscriptions.Spoken(channel), facts));
        ToolTipService.SetToolTip(open, channel.DisplayName(_localizer.Language));
        return open;
    }

    private Button SubscribedButton(AllSubscriptionsViewModel vm, SubscribedChannel channel)
    {
        var button = SearchButton(_localizer["viewer.card.subscribed"], () => CrashLog.Observe(AskUnsubscribeAsync(vm, channel), "unsubscribe from a channel"));
        button.MinHeight = ControlHeight;
        AutomationName(button, _localizer.Format("viewer.subscriptions.unsubscribeFrom", Localizer.Isolate(channel.DisplayName(_localizer.Language))));
        return button;
    }

    private async Task AskUnsubscribeAsync(AllSubscriptionsViewModel vm, SubscribedChannel channel)
    {
        if (_root.XamlRoot is not { } root) return;
        var dialog = new ContentDialog
        {
            FlowDirection = _localizer.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
            RequestedTheme = IsDark ? ElementTheme.Dark : ElementTheme.Light,
            Title = _localizer.Format("viewer.subscriptions.unsubscribeTitle", Localizer.Isolate(channel.DisplayName(_localizer.Language))),
            Content = new TextBlock { Text = _localizer["viewer.subscriptions.unsubscribeMessage"], TextWrapping = TextWrapping.Wrap },
            PrimaryButtonText = _localizer["viewer.subscriptions.unsubscribe"],
            CloseButtonText = _localizer["viewer.subscriptions.keep"],
            DefaultButton = ContentDialogButton.Close,
        };
        if (await DialogAvailability.ShowAsync(dialog, root) == ContentDialogResult.Primary) await vm.UnsubscribeAsync(channel);
    }

    /// <summary>CI's scene of the question before an unsubscribe.</summary>
    public async Task AskFirstUnsubscribeAsync()
    {
        await Task.Delay(1_500);
        if (_navigator.Current is Route.AllSubscriptions route && _search?.Subscriptions?.PageOf(route) is { Channels.Count: > 0 } page)
            await AskUnsubscribeAsync(page, page.Channels[0]);
    }
}
