using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.Services;
using AlUmmahNow.App.Theme;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.Contrast;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.Updates.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace AlUmmahNow.Windows;

public sealed partial class Shell
{
    private NewestShortsViewModel? _newestShorts;

    /// <summary>The menu's Shorts, until its player takes this page's place.</summary>
    private FrameworkElement BuildNewestShorts(Route.NewestShorts route, IViewerCollectionsClient client)
    {
        if (!ReferenceEquals(_newestShorts?.Route, route))
        {
            var opened = _newestShorts = new NewestShortsViewModel(route, client, _navigator, _localizer);
            opened.Changed += () =>
            {
                if (ReferenceEquals(_navigator.Current, route)) Render();
            };
        }

        var vm = _newestShorts!;
        _page.After(() => CrashLog.Observe(vm.ShownAsync(), "open the newest Short"));
        return vm.State == LoadState.Loading ? Message("state.loading", false)
            : vm.State == LoadState.Error ? Message("state.error", vm.LoadAsync)
            : Message("state.empty", vm.CanGoOn ? vm.LoadAsync : null, "viewer.search.more");
    }

    // The design's sizes (wiki AUN-FEED-RANKING, 10.2): a 9:16 picture, and each card's own 6 px around it.
    private const int ShortHeight = 256, ShortWidth = ShortHeight * 9 / 16, ShortPadding = 6;

    /// <summary>Home's row of Shorts. It follows the view model by itself: Home is not drawn anew when its answer comes.</summary>
    private FrameworkElement BuildShortsRow(ScrollViewer page)
    {
        var row = Home.Shorts;
        var section = new StackPanel { Spacing = 8 };
        var head = new Grid { ColumnSpacing = 8 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var heading = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        heading.Children.Add(new TextBlock { Text = _localizer["viewer.nav.shorts"], FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        var all = SearchButton(_localizer["home.rank.all"], row.SeeAll);
        AutomationName(all, _localizer["home.shorts.all"]);
        heading.Children.Add(all);
        head.Children.Add(heading);
        var back = IconButton("home.shorts.previous", "\uE76B");
        var on = IconButton("home.shorts.more", "\uE76C");
        Grid.SetColumn(back, 1);
        Grid.SetColumn(on, 2);
        head.Children.Add(back);
        head.Children.Add(on);
        section.Children.Add(head);

        var strip = new StackPanel { Orientation = Orientation.Horizontal, XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Enabled };
        var scroll = new ScrollViewer
        {
            Content = strip, HorizontalScrollMode = ScrollMode.Enabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollMode = ScrollMode.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        section.Children.Add(scroll);
        // The wheel over the row moves the page, as over any other row: a sideways list would take it for itself
        strip.PointerWheelChanged += (_, e) =>
        {
            var wheel = e.GetCurrentPoint(strip).Properties;
            if (wheel.IsHorizontalMouseWheel || e.KeyModifiers.HasFlag(global::Windows.System.VirtualKeyModifiers.Shift)) return;
            page.ChangeView(null, page.VerticalOffset - wheel.MouseWheelDelta, null, disableAnimation: true);
            e.Handled = true;
        };

        var gap = 0;
        void Space(double width)
        {
            gap = HomeShortsViewModel.Gap(width - ShortPadding, ShortWidth);
            strip.Spacing = gap - 2 * ShortPadding;
        }

        void Step(int direction)
        {
            var step = ShortWidth + gap;
            scroll.ChangeView(Math.Clamp(scroll.HorizontalOffset + direction * Math.Max(1, Math.Floor(scroll.ViewportWidth / step)) * step, 0, scroll.ScrollableWidth), null, null);
        }

        void Moved()
        {
            back.IsEnabled = scroll.HorizontalOffset > 1;
            on.IsEnabled = scroll.ScrollableWidth - scroll.HorizontalOffset > 1;
        }

        // Read again, the row stays at the card it was at, and the focus on its own
        IReadOnlyList<ShortCardViewModel> cards = Array.Empty<ShortCardViewModel>();
        void Show()
        {
            var step = ShortWidth + gap;
            var place = scroll.HorizontalOffset;
            var focused = _root.XamlRoot is { } root && FocusManager.GetFocusedElement(root) is UIElement focus ? strip.Children.IndexOf(focus) : -1;
            // One that nobody moved stays at the newest
            if (place > 1 || focused >= 0) place += HomeShortsViewModel.Moved(cards, row.Cards, (int)(place / step)) * step;
            if (focused >= 0) focused += HomeShortsViewModel.Moved(cards, row.Cards, focused);
            var wasThere = cards.Count > 0;
            cards = row.Cards;
            section.Visibility = Shown(row.IsVisible);
            back.Visibility = on.Visibility = Shown(!row.IsLoading);
            strip.Children.Clear();
            if (row.IsLoading)
                for (var i = 0; i < HomeShortsViewModel.Most; i++) strip.Children.Add(new Border { Padding = new Thickness(ShortPadding), Child = ShortBody("", "", null) });
            foreach (var card in row.Cards)
            {
                var button = BuildShortCard(card, () => row.Open(card));
                AutomationProperties.SetPositionInSet(button, strip.Children.Count + 1);
                AutomationProperties.SetSizeOfSet(button, row.Cards.Count);
                strip.Children.Add(button);
            }

            if (wasThere)
            {
                scroll.UpdateLayout();
                if (focused >= 0 && focused < row.Cards.Count) (strip.Children[focused] as Control)?.Focus(FocusState.Programmatic);
                scroll.ChangeView(place, null, null, disableAnimation: true);
            }

            Moved();
        }

        back.Click += (_, _) => Step(-1);
        on.Click += (_, _) => Step(1);
        scroll.ViewChanged += (_, _) => Moved();
        scroll.SizeChanged += (_, e) =>
        {
            Space(e.NewSize.Width);
            Moved();
        };
        strip.SizeChanged += (_, _) => Moved();
        row.Changed += Show;
        _unbind += () => row.Changed -= Show;
        // Drawn again after a long time, the pictures' addresses may have ended
        _page.After(() => CrashLog.Observe(row.RefreshIfStaleAsync(), "refresh Home's Shorts"));
        Space(0);
        Show();
        return section;
    }

    private Button BuildShortCard(ShortCardViewModel card, Action open)
    {
        var button = PlainButton(ShortBody(card.Title, card.Views, card.Item.ThumbnailUrl), open);
        button.Padding = new Thickness(ShortPadding);
        button.VerticalAlignment = VerticalAlignment.Top;
        AutomationName(button, card.Spoken);
        return button;
    }

    private StackPanel ShortBody(string title, string views, string? thumbnail)
    {
        var body = new StackPanel { Spacing = 6, Width = ShortWidth };
        // The whole picture, on a soft background
        var art = new Grid { Width = ShortWidth, Height = ShortHeight, Background = ViewerTheme.Brush("TextSecondary", IsDark, 0.14, HighContrastRole.Window) };
        if (Uri.TryCreate(thumbnail, UriKind.Absolute, out var picture))
            art.Children.Add(new Image { Source = new BitmapImage(picture), Stretch = Stretch.Uniform });
        body.Children.Add(art);
        body.Children.Add(InRoom(new TextBlock
        {
            Text = title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis,
        }, 2));
        body.Children.Add(InRoom(new TextBlock { Text = views, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis }.Dim(0.7), 1));
        return body;
    }

    /// <summary>A page of Shorts: as many tall cards in a line as fit. New ones are added; those there stay.</summary>
    private sealed class ShortsGrid
    {
        private readonly Shell _shell;
        private int _shown;

        public ShortsGrid(Shell shell) => _shell = shell;

        public VariableSizedWrapGrid View { get; } = new()
        {
            Orientation = Orientation.Horizontal, ItemWidth = ShortWidth + 18, HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed,
            XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Enabled,
        };

        public void Show(ViewerBrowsePageViewModel vm)
        {
            if (!vm.IsShorts) return;
            foreach (var row in vm.Rows.Skip(_shown))
                if (row is { Item: { } item, Open: { } open })
                    View.Children.Add(_shell.BuildShortCard(new ShortCardViewModel(item, _shell._localizer), open));
            _shown = vm.Rows.Count;
            View.Visibility = Shown(_shown > 0);
        }

        /// <summary>The next Shorts before the end of the page is reached, and while it is not full.</summary>
        public void LoadMoreAtEnd(ScrollViewer page, ViewerBrowsePageViewModel vm)
        {
            void Moved()
            {
                if (vm.LoadsAtEnd && page.ViewportHeight > 0
                    && page.ScrollableHeight - page.VerticalOffset < ShortHeight * 2)
                    CrashLog.Observe(vm.LoadAsync(), "load more Shorts");
            }

            page.ViewChanged += (_, _) => Moved();
            // After the layout, when how far the page goes is known
            View.SizeChanged += (_, _) => page.DispatcherQueue.TryEnqueue(Moved);
            page.SizeChanged += (_, _) => page.DispatcherQueue.TryEnqueue(Moved);
        }
    }
}
