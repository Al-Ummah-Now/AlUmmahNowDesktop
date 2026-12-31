using System.ComponentModel;
using AlUmmahNow.App.Media;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.Theme;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.Contrast;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Native;
using AlUmmahNow.Updates.Views;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace AlUmmahNow.Windows;

/// <summary>The tall player of a Short (wiki AUN-FEED-RANKING, 10.4): the whole video, its buttons beside it, its title and channel under it.</summary>
public sealed partial class Shell
{
    private const int ShortMargin = 16, ShortGap = 16, ShortSpacing = 10;

    /// <summary>What the title, the channel and the views take under a video, so that it keeps its size while it opens.</summary>
    private const int ShortTextHeight = 126;

    /// <summary>The names of the buttons that are there for every Short: the one that has the focus keeps it on the next.</summary>
    private const string PreviousShort = "ShortPrevious", PlayShort = "ShortPlay", NextShort = "ShortNext";

    /// <summary>The button of the page before this one that had the focus.</summary>
    private string? _shortFocus;

    /// <param name="stage">The video, or what stands in its place.</param>
    private FrameworkElement BuildTallPlayer(Route.PlaybackQueue queue, WatchViewModel vm, FrameworkElement stage)
    {
        var page = new StackPanel { Spacing = 8, Padding = new Thickness(ShortMargin, 4, ShortMargin, 12) };
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        head.Children.Add(ExploreHeading(queue.Title.For(_localizer.Language)));
        var message = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        _showQueueMessage = key => message.Text = _localizer[key];
        head.Children.Add(message);
        page.Children.Add(head);

        var frame = new Grid
        {
            Background = SystemBrushes.Brush(Colors.Black, HighContrastRole.Window), CornerRadius = new CornerRadius(12),
            HorizontalAlignment = HorizontalAlignment.Left,
        };
        frame.Children.Add(stage);
        var text = ShortText(queue, vm);
        var middle = new StackPanel { Spacing = ShortSpacing };
        middle.Children.Add(frame);
        middle.Children.Add(text);
        var side = ShortSide(queue, vm);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = ShortGap, HorizontalAlignment = HorizontalAlignment.Center };
        row.Children.Add(middle);
        row.Children.Add(side);
        page.Children.Add(row);

        var scroll = new ScrollViewer { Content = page };
        void Fit()
        {
            var (width, height) = (scroll.ActualWidth, scroll.ActualHeight);
            if (width <= 0 || height <= 0) return;
            var all = new global::Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity);
            head.Measure(all);
            side.Measure(all);
            var room = width - 2 * ShortMargin - ShortGap - side.DesiredSize.Width;
            var (videoWidth, videoHeight) = TallPlayer.Fit(room,
                height - page.Padding.Top - page.Padding.Bottom - page.Spacing - head.DesiredSize.Height - ShortSpacing, at =>
                {
                    text.Width = TallPlayer.TextWidth(at, room);
                    text.Measure(new global::Windows.Foundation.Size(text.Width, double.PositiveInfinity));
                    return Math.Max(ShortTextHeight, text.DesiredSize.Height);
                });
            frame.Width = videoWidth;
            text.Width = TallPlayer.TextWidth(videoWidth, room);
            frame.Height = side.MinHeight = videoHeight;
        }

        scroll.SizeChanged += (_, _) => Fit();
        // A name or a count that comes later, or a larger text size, can take another line
        text.SizeChanged += (_, e) =>
        {
            if (e.NewSize.Height != e.PreviousSize.Height && e.PreviousSize.Height > 0) Fit();
        };

        var held = _shortFocus;
        scroll.Loaded += (_, _) =>
        {
            var target = Named(side, held ?? PlayShort);
            if (target is not { IsEnabled: true }) target = Named(side, PlayShort);
            target?.Focus(FocusState.Programmatic);
        };
        return scroll;
    }

    private static Control? Named(DependencyObject parent, string name)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is Control control && control.Name == name) return control;
            if (Named(child, name) is { } found) return found;
        }

        return null;
    }

    /// <summary>A menu, a list or a dialog is open and has the keys for itself.</summary>
    private bool IsListOpen() => _root.XamlRoot is { } root && VisualTreeHelper.GetOpenPopupsForXamlRoot(root).Any(popup => popup.Child is not ToolTip);

    /// <summary>The title on up to two lines, the channel with Subscribe, and the views and the date.</summary>
    private FrameworkElement ShortText(Route.PlaybackQueue queue, WatchViewModel vm)
    {
        var words = vm.Title.Length > 0 ? vm.Title : queue.Items[queue.Index].Title.For(_localizer.Language);
        var text = new StackPanel { Spacing = 6 };
        var title = new TextBlock
        {
            Text = words, FontSize = 18, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis,
        };
        ToolTipService.SetToolTip(title, words);
        text.Children.Add(title);
        if (vm.State != LoadState.Content || vm.Video == null) return text;
        text.Children.Add(vm.Credit is { } credit ? BuildShortCredit(credit) : BuildWatchChannel(vm, isNarrow: true));
        if (vm.Stats.Length > 0) text.Children.Add(new TextBlock { Text = vm.Stats, TextTrimming = TextTrimming.CharacterEllipsis }.Dim(0.75));
        return text;
    }

    /// <summary>What stands in the place of a Short that is on its way or can not be shown. The arrows go on from it.</summary>
    private FrameworkElement ShortState(Route.PlaybackQueue queue, WatchViewModel vm) =>
        vm.State == LoadState.Loading ? StartingView().View
            : vm.NotReadyKey is { } why ? ShortMessage(why, null)
            : vm.State == LoadState.Error ? ShortMessage("viewer.shorts.notLoaded", () => LoadWatchAsync(vm, queue.VideoId, 0)) : ShortRetry(queue, vm);

    private FrameworkElement ShortRetry(Route.PlaybackQueue queue, WatchViewModel vm) =>
        ShortMessage("viewer.shorts.notLoaded", () => LoadWatchAsync(vm, queue.VideoId, 0));

    private FrameworkElement ShortFailure(WatchViewModel vm)
    {
        var failure = ShortMessage("viewer.shorts.notLoaded", () =>
        {
            vm.Reopen();
            return Task.CompletedTask;
        });
        void Sync(object? sender, PropertyChangedEventArgs? e) => failure.Visibility = vm.PlaybackFailed ? Visibility.Visible : Visibility.Collapsed;
        vm.PropertyChanged += Sync;
        _unbind += () => vm.PropertyChanged -= Sync;
        Sync(null, null);
        return failure;
    }

    /// <param name="retry">None when trying again changes nothing.</param>
    private FrameworkElement ShortMessage(string key, Func<Task>? retry)
    {
        // On the black of the video in both themes
        var box = new StackPanel
        {
            Spacing = 12, Margin = new Thickness(16), RequestedTheme = ElementTheme.Dark,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        box.Children.Add(new TextBlock
        {
            Text = _localizer[key], TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
            Foreground = SystemBrushes.Brush(Parchment, HighContrastRole.Text),
        });
        if (retry == null) return box;
        var button = new Button { Content = _localizer["action.retry"], HorizontalAlignment = HorizontalAlignment.Center };
        button.Click += (_, _) => CrashLog.Observe(retry(), "try a Short again");
        box.Children.Add(button);
        return box;
    }

    /// <summary>The column beside the video: the way through the list at the top, what to do with this Short at the bottom.</summary>
    private Grid ShortSide(Route.PlaybackQueue queue, WatchViewModel vm)
    {
        var side = new Grid { RowSpacing = 16, VerticalAlignment = VerticalAlignment.Top };
        side.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        side.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var way = new StackPanel { Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top };
        var previous = Icon("\uE74A", "viewer.shorts.previous", () => GoBackInQueue(queue));
        previous.Name = PreviousShort;
        var play = Icon("\uE768", "player.play", vm.TogglePlay);
        play.Name = PlayShort;
        var next = Icon("\uE74B", "viewer.shorts.next", () => CrashLog.Observe(AdvanceQueueAsync(queue), "advance Shorts"));
        next.Name = NextShort;
        way.Children.Add(previous);
        way.Children.Add(play);
        way.Children.Add(next);
        side.Children.Add(way);
        if (vm.State == LoadState.Content)
        {
            var actions = ShortActions(vm);
            Grid.SetRow(actions, 1);
            side.Children.Add(actions);
        }

        void SyncList()
        {
            previous.IsEnabled = queue.Index > 0;
            next.IsEnabled = _search?.CanAdvance(queue) == true;
            vm.Pip.StaysAtEnd = queue.Repeats || next.IsEnabled;
        }

        void SyncPlay(object? sender, PropertyChangedEventArgs? e)
        {
            if (e?.PropertyName is not (null or nameof(vm.IsPlaying))) return;
            ((FontIcon)play.Content).Glyph = vm.IsPlaying ? "\uE769" : "\uE768";
            NameButton(play, vm.IsPlaying ? "player.pause" : "player.play");
        }

        queue.List.Changed += SyncList;
        vm.PropertyChanged += SyncPlay;
        _unbind += () =>
        {
            queue.List.Changed -= SyncList;
            vm.PropertyChanged -= SyncPlay;
        };
        SyncList();
        SyncPlay(null, null);
        return side;
    }

    private void NameButton(FrameworkElement button, string key)
    {
        AutomationName(button, _localizer[key]);
        ToolTipService.SetToolTip(button, _localizer[key]);
    }

    /// <summary>Like, comments, share, the small window, and last More.</summary>
    private FrameworkElement ShortActions(WatchViewModel vm)
    {
        var panel = new StackPanel { Spacing = 10, VerticalAlignment = VerticalAlignment.Bottom };
        if (_search?.CardActions is { } actions && vm.Video is { } video)
        {
            var liked = false;
            // This Short's own line, also when the answer comes after another was opened
            var say = _showQueueMessage;
            var likes = video.LikesCount;
            var likeCount = new TextBlock { Text = FormatShortCount(likes), HorizontalAlignment = HorizontalAlignment.Center };
            var like = new Button { Content = "♡", FontSize = 20 };
            NameButton(like, "viewer.card.like");
            like.Click += (_, _) => CrashLog.Observe(ToggleLike(), "toggle Shorts like");
            panel.Children.Add(ShortAction(like, likeCount));
            async Task ToggleLike()
            {
                like.IsEnabled = false;
                try
                {
                    await actions.SetLikedAsync(video.Id, !liked, CancellationToken.None);
                    liked = !liked;
                    likes = likes is { } count ? Math.Max(0, count + (liked ? 1 : -1)) : null;
                    likeCount.Text = FormatShortCount(likes);
                    like.Content = liked ? "♥" : "♡";
                    NameButton(like, liked ? "viewer.card.liked" : "viewer.card.like");
                }
                catch (AuthRequiredException) { await _auth.SignInAsync(); }
                catch (CatalogException) { say?.Invoke("viewer.explore.error"); }
                finally { like.IsEnabled = true; }
            }
            var list = new StackPanel { Spacing = 8 };
            var commentsPanel = new StackPanel { Spacing = 8, Width = 340 };
            var comments = new Flyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Top, Content = commentsPanel };
            var sheet = ShortAbout(vm, video.Id, comments);
            sheet.Children.Add(list);
            commentsPanel.Children.Add(new ScrollViewer { Content = sheet, MaxHeight = 320 });
            commentsPanel.Children.Add(CommentComposer(video.Id, actions, LoadComments));
            var open = new Button { Content = new FontIcon { Glyph = "\uE90A" }, Flyout = comments };
            NameButton(open, "viewer.card.comments");
            _shortComments = open;
            comments.Opening += (_, _) => CrashLog.Observe(LoadComments(), "load Shorts comments");
            if (AlUmmahNow.App.Demo.DemoHooks.Automation is "act-as-comment" or "comment-too-often" or "collab-short-comments") open.Loaded += (_, _) => comments.ShowAt(open);
            panel.Children.Add(ShortAction(open, new TextBlock { Text = FormatShortCount(video.CommentsCount) }));
            async Task LoadComments()
            {
                list.Children.Clear();
                list.Children.Add(new TextBlock { Text = _localizer["viewer.explore.loading"] }.Dim(0.75));
                IReadOnlyList<ViewerComment> messages;
                try { messages = await actions.CommentsAsync(video.Id, CancellationToken.None); }
                catch (CatalogException) { messages = new[] { new ViewerComment(_localizer["viewer.explore.error"]) }; }
                list.Children.Clear();
                foreach (var message in messages.DefaultIfEmpty(new ViewerComment(_localizer["viewer.card.noComments"])))
                {
                    if (message.Role != null) list.Children.Add(CommentAuthor(message));
                    list.Children.Add(new TextBlock { Text = message.Text, TextWrapping = TextWrapping.Wrap });
                }
            }
        }
        if (vm.Video is { } shortVideo && ShortLinks.Short(shortVideo.Id, _shortLinkHost, _localizer.Language) is { } url)
        {
            var status = new TextBlock { Text = FormatShortCount(shortVideo.SharesCount) };
            var share = Icon("\uE72D", "viewer.card.share", () =>
            {
                var data = new global::Windows.ApplicationModel.DataTransfer.DataPackage();
                data.SetText(url);
                global::Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(data);
                _showQueueMessage?.Invoke("viewer.card.copied");
            });
            panel.Children.Add(ShortAction(share, status));
        }
        var pip = PipButton(vm);
        pip.HorizontalAlignment = HorizontalAlignment.Center;
        panel.Children.Add(pip);
        if (MoreButton(vm) is { } more) panel.Children.Add(more);
        return panel;
    }

    /// <summary>What else belongs to the Short, above its comments (wiki 10.4): the description, its sources and Watch later.</summary>
    private StackPanel ShortAbout(WatchViewModel vm, string id, Flyout flyout)
    {
        var about = new StackPanel { Spacing = 10 };
        if (vm.Description.Trim() is { Length: > 0 } description)
            about.Children.Add(new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap });
        if (vm.Sources.Count > 0)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            line.Children.Add(new TextBlock { Text = _localizer["watch.sources"], VerticalAlignment = VerticalAlignment.Center });
            foreach (var (name, url) in vm.Sources)
            {
                var link = new HyperlinkButton { Content = name, Padding = new Thickness(4) };
                link.Click += (_, _) => new ShellBrowserLauncher().Open(url);
                line.Children.Add(link);
            }

            about.Children.Add(line);
        }

        if (_search?.Saves is { } saves)
        {
            var button = new Button();
            var save = new SavedShort(this, saves, id, (label, isReady) =>
            {
                button.Content = label;
                button.IsEnabled = isReady;
            });
            flyout.Opening += (_, _) => CrashLog.Observe(save.ReadAsync(), "read whether a Short is saved");
            button.Click += (_, _) => CrashLog.Observe(save.ToggleAsync(), "save a Short for later");
            about.Children.Add(button);
        }

        if (about.Children.Count > 0) about.Children.Add(new Border { Height = 1, Background = ViewerTheme.Brush("TextSecondary", IsDark, 0.3, HighContrastRole.Text) });
        return about;
    }

    private static FrameworkElement ShortAction(Button button, TextBlock count)
    {
        var group = new StackPanel { Spacing = 4 };
        button.HorizontalAlignment = HorizontalAlignment.Center;
        count.HorizontalAlignment = HorizontalAlignment.Center;
        group.Children.Add(button);
        group.Children.Add(count);
        return group;
    }

    private Button? _shortActions, _shortComments;

    /// <summary>More: report it, block its channel, its subtitles, save it for later and its quality; null when nothing applies.</summary>
    private Button? MoreButton(WatchViewModel vm)
    {
        var menu = new MenuFlyout { Placement = FlyoutPlacementMode.Top };
        if (vm.Video is { } shown) AddReportAndBlock(menu, shown);
        var tracks = vm.SubtitleTracks.ToList();
        if (tracks.Count > 0)
            menu.Items.Add(Choice("player.subtitles", new[] { _localizer["player.subtitles.off"] }.Concat(tracks.Select(t => t.Label)),
                () => vm.Subtitle == null ? 0 : tracks.IndexOf(vm.Subtitle) + 1,
                i => CrashLog.Observe(vm.SelectSubtitleAsync(i == 0 ? null : tracks[i - 1]), "select subtitles")));
        if (_search?.Saves is { } saves && vm.Video is { } video) menu.Items.Add(SaveItem(saves, video.Id, menu));
        if (vm.Qualities.Count > 1)
            menu.Items.Add(Choice("player.quality", vm.Qualities.Select((q, i) => i == 0 ? _localizer["player.quality.auto"] : q.Label),
                () => vm.Qualities.IndexOf(vm.Quality!), i => vm.SelectQuality(vm.Qualities[i])));
        if (menu.Items.Count == 0) return null;

        var more = Icon("\uE712", "viewer.shorts.actions", () => { });
        more.HorizontalAlignment = HorizontalAlignment.Center;
        more.Flyout = menu;
        _shortActions = more;
        return more;

        MenuFlyoutSubItem Choice(string key, IEnumerable<string> items, Func<int> selected, Action<int> choose)
        {
            var choice = new MenuFlyoutSubItem { Text = _localizer[key] };
            foreach (var (item, i) in items.Select((item, i) => (item, i)))
            {
                var option = new RadioMenuFlyoutItem { Text = item, GroupName = key, IsChecked = selected() == i };
                option.Click += (_, _) => choose(i);
                choice.Items.Add(option);
            }

            return choice;
        }
    }

    private MenuFlyoutItem SaveItem(IViewerSaves saves, string id, MenuFlyout menu)
    {
        var item = new MenuFlyoutItem();
        var save = new SavedShort(this, saves, id, (label, isReady) =>
        {
            item.Text = label;
            item.IsEnabled = isReady;
        });
        item.Click += (_, _) => CrashLog.Observe(save.ToggleAsync(), "save a Short for later");
        menu.Opening += (_, _) => CrashLog.Observe(save.ReadAsync(), "read whether a Short is saved");
        return item;
    }

    /// <summary>Whether a Short is in Watch later, for the button in More and the one above the comments.</summary>
    private sealed class SavedShort
    {
        private readonly Shell _shell;
        /// <summary>This Short's own line, also when the answer comes after another was opened.</summary>
        private readonly Action<string>? _say;
        private readonly IViewerSaves _saves;
        private readonly string _id;
        private readonly Action<string, bool> _show;
        private bool _isSaved;

        /// <param name="show">Says what the button reads now, and whether it can be pressed.</param>
        public SavedShort(Shell shell, IViewerSaves saves, string id, Action<string, bool> show)
        {
            (_shell, _say, _saves, _id, _show) = (shell, shell._showQueueMessage, saves, id, show);
            Show(true);
        }

        private void Show(bool isReady) => _show(_shell._localizer[_isSaved ? "viewer.shorts.unsave" : "viewer.shorts.save"], isReady);

        public async Task ReadAsync()
        {
            if (!_shell._auth.IsSignedIn) return;
            Show(false);
            try { _isSaved = await _saves.IsSavedAsync(_id, CancellationToken.None); }
            catch (Exception e) when (e is AuthRequiredException or CatalogException)
            {
                // Pressed, it says what is wrong
            }
            Show(true);
        }

        public async Task ToggleAsync()
        {
            Show(false);
            try
            {
                await _saves.SetSavedAsync(_id, !_isSaved, CancellationToken.None);
                _isSaved = !_isSaved;
                // The menu is closed by now
                _say?.Invoke(_isSaved ? "viewer.shorts.saved" : "viewer.shorts.unsaved");
            }
            catch (AuthRequiredException) { await _shell._auth.SignInAsync(); }
            catch (CatalogException) { _say?.Invoke("viewer.explore.error"); }
            finally { Show(true); }
        }
    }
}
