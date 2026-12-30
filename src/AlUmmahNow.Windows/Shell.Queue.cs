using AlUmmahNow.App.ViewModels;
using AlUmmahNow.App.Media;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.Contrast;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.Updates.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace AlUmmahNow.Windows;

public sealed partial class Shell
{
    private bool _advancingQueue;
    private Action<string>? _showQueueMessage;

    private FrameworkElement BuildQueuePlayer(Route.PlaybackQueue queue, FrameworkElement watch)
    {
        var panel = new Grid { RowSpacing = 8 };
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Padding = new Thickness(16, 0, 16, 0) };
        controls.Children.Add(ExploreHeading(queue.Title.For(_localizer.Language)));
        var prev = SearchButton(queue.IsShorts ? "↑" : _localizer["viewer.queue.previous"], () => _navigator.Replace(queue.At(queue.Index - 1)));
        prev.IsEnabled = queue.Index > 0;
        controls.Children.Add(prev);
        var next = SearchButton(queue.IsShorts ? "↓" : _localizer["viewer.queue.next"], () => CrashLog.Observe(AdvanceQueueAsync(queue), "advance viewer queue"));
        next.IsEnabled = _search?.CanAdvance(queue) == true;
        controls.Children.Add(next);
        if (queue.IsShorts)
        {
            AutomationName(prev, _localizer["viewer.queue.previous"]);
            AutomationName(next, _localizer["viewer.queue.next"]);
        }
        var message = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        _showQueueMessage = key => message.Text = _localizer[key];
        controls.Children.Add(message);
        panel.Children.Add(controls);
        if (queue.IsShorts) watch.MaxWidth = 470;
        Grid.SetRow(watch, 1);
        panel.Children.Add(watch);
        return panel;
    }

    private Button? SubscribeButton(string id)
    {
        if (_search?.CardActions is not { } actions || _identity?.CanSubscribeTo(id) == false) return null;
        return CardAction("viewer.card.subscribe", async token =>
            await actions.ToggleSubscriptionAsync(id, token) ? "viewer.card.subscribed" : "viewer.card.subscribe");
    }

    private Button CardAction(string label, Func<CancellationToken, Task<string>> action)
    {
        var button = new Button { Content = _localizer[label] };
        button.Click += (_, _) => CrashLog.Observe(Run(), "run viewer card action");
        return button;

        async Task Run()
        {
            button.IsEnabled = false;
            try { button.Content = _localizer[await action(CancellationToken.None)]; }
            catch (AuthRequiredException) { await _auth.SignInAsync(); }
            catch (CatalogException) { button.Content = _localizer["viewer.explore.error"]; }
            finally { button.IsEnabled = true; }
        }
    }

    private FrameworkElement ShortsActions(WatchViewModel vm)
    {
        var panel = new StackPanel { Spacing = 10, VerticalAlignment = VerticalAlignment.Bottom };
        panel.Children.Add(PipButton(vm));
        if (_search?.CardActions is { } actions && vm.Video is { } video)
        {
            var liked = false;
            var likes = video.LikesCount;
            var likeCount = new TextBlock { Text = FormatShortCount(likes), HorizontalAlignment = HorizontalAlignment.Center };
            var like = new Button { Content = "♡", FontSize = 20 };
            AutomationName(like, _localizer["viewer.card.like"]);
            ToolTipService.SetToolTip(like, _localizer["viewer.card.like"]);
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
                    AutomationName(like, _localizer[liked ? "viewer.card.liked" : "viewer.card.like"]);
                }
                catch (AuthRequiredException) { await _auth.SignInAsync(); }
                catch (CatalogException) { _showQueueMessage?.Invoke("viewer.explore.error"); }
                finally { like.IsEnabled = true; }
            }
            var list = new StackPanel { Spacing = 8 };
            var commentsPanel = new StackPanel { Spacing = 8, Width = 340 };
            commentsPanel.Children.Add(new ScrollViewer { Content = list, MaxHeight = 260 });
            commentsPanel.Children.Add(CommentComposer(video.Id, actions, LoadComments));
            var comments = new Flyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Top, Content = commentsPanel };
            var open = new Button { Content = new FontIcon { Glyph = "\uE90A" }, Flyout = comments };
            AutomationName(open, _localizer["viewer.card.comments"]);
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
        return panel;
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

    private string FormatShortCount(long? count) =>
        count is { } value ? _localizer.Compact(value, spellOutMillion: true) : "";

    private void OnQueuePlayerStateChanged(object? sender, EventArgs e)
    {
        if (_player.State != PlayerState.Ended || _navigator.Current is not Route.PlaybackQueue queue) return;
        _root.DispatcherQueue.TryEnqueue(() =>
        {
            if (!ReferenceEquals(_navigator.Current, queue)) return;
            if (queue.IsShorts) _watch?.Reopen();
            else CrashLog.Observe(AdvanceQueueAsync(queue), "advance viewer queue");
        });
    }

    private async Task AdvanceQueueAsync(Route.PlaybackQueue queue)
    {
        if (_advancingQueue || _search == null) return;
        _advancingQueue = true;
        try
        {
            if (!await _search.AdvanceAsync(queue) && ReferenceEquals(_navigator.Current, queue)) Stopped("viewer.queue.end");
        }
        catch (Exception e) when (e is CatalogException or AuthRequiredException or OperationCanceledException)
        {
            if (ReferenceEquals(_navigator.Current, queue)) Stopped("viewer.explore.error");
        }
        finally { _advancingQueue = false; }

        // Said in the app, and nothing more plays in the small window
        void Stopped(string message)
        {
            if (_player.State == PlayerState.Ended) _watch?.Pip.Return();
            _showQueueMessage?.Invoke(message);
        }
    }
}
