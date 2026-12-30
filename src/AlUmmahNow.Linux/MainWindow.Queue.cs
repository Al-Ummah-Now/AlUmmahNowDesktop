using AlUmmahNow.App.ViewModels;
using AlUmmahNow.App.Media;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.CoreBridge;

namespace AlUmmahNow.Linux;

public sealed partial class MainWindow
{
    private bool _advancingQueue;
    private Action<string>? _showQueueMessage;

    private Gtk.Widget BuildQueuePlayer(Route.PlaybackQueue queue, Gtk.Widget watch)
    {
        var panel = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        var controls = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        controls.SetMarginStart(16);
        controls.SetMarginEnd(16);
        controls.Append(ExploreHeading(queue.Title.For(_localizer.Language)));
        var prev = SearchButton(queue.IsShorts ? "↑" : _localizer["viewer.queue.previous"], () => _navigator.Replace(queue.At(queue.Index - 1)));
        prev.SetSensitive(queue.Index > 0);
        controls.Append(prev);
        var next = SearchButton(queue.IsShorts ? "↓" : _localizer["viewer.queue.next"], () => _ = AdvanceQueueAsync(queue));
        next.SetSensitive(_search?.CanAdvance(queue) == true);
        controls.Append(next);
        if (queue.IsShorts)
        {
            prev.SetTooltipText(_localizer["viewer.queue.previous"]);
            next.SetTooltipText(_localizer["viewer.queue.next"]);
        }
        var message = Gtk.Label.New("");
        message.SetWrap(true);
        _showQueueMessage = key => message.SetText(_localizer[key]);
        controls.Append(message);
        panel.Append(controls);
        if (queue.IsShorts)
        {
            var clamp = Adw.Clamp.New();
            clamp.SetMaximumSize(410);
            clamp.SetChild(watch);
            clamp.SetVexpand(true);
            panel.Append(clamp);
        }
        else panel.Append(watch);
        return panel;
    }

    private Gtk.Button? SubscribeButton(string id)
    {
        if (_search?.CardActions is not { } actions || _identity?.CanSubscribeTo(id) == false) return null;
        return CardAction("viewer.card.subscribe", async token =>
            await actions.ToggleSubscriptionAsync(id, token) ? "viewer.card.subscribed" : "viewer.card.subscribe");
    }

    private Gtk.Button CardAction(string label, Func<CancellationToken, Task<string>> action)
    {
        var button = Gtk.Button.NewWithLabel(_localizer[label]);
        button.OnClicked += (_, _) => _ = Run();
        return button;

        async Task Run()
        {
            button.SetSensitive(false);
            try { button.SetLabel(_localizer[await action(CancellationToken.None)]); }
            catch (AuthRequiredException) { await _auth.SignInAsync(); }
            catch (CatalogException) { button.SetLabel(_localizer["viewer.explore.error"]); }
            finally { button.SetSensitive(true); }
        }
    }

    private Gtk.Widget ShortsActions(WatchViewModel vm)
    {
        var panel = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
        panel.SetValign(Gtk.Align.End);
        panel.Append(PipButton(vm));
        if (_search?.CardActions is { } actions && vm.Video is { } video)
        {
            var liked = false;
            var likes = video.LikesCount;
            var count = Gtk.Label.New(FormatShortCount(likes));
            var like = Gtk.Button.NewWithLabel("♡");
            like.AddCssClass("title-4");
            like.SetTooltipText(_localizer["viewer.card.like"]);
            like.OnClicked += (_, _) => _ = ToggleLike();
            panel.Append(ShortAction(like, count));
            async Task ToggleLike()
            {
                like.SetSensitive(false);
                try
                {
                    await actions.SetLikedAsync(video.Id, !liked, CancellationToken.None);
                    liked = !liked;
                    likes = likes is { } total ? Math.Max(0, total + (liked ? 1 : -1)) : null;
                    count.SetText(FormatShortCount(likes));
                    like.SetLabel(liked ? "♥" : "♡");
                    like.SetTooltipText(_localizer[liked ? "viewer.card.liked" : "viewer.card.like"]);
                }
                catch (AuthRequiredException) { await _auth.SignInAsync(); }
                catch (CatalogException) { _showQueueMessage?.Invoke("viewer.explore.error"); }
                finally { like.SetSensitive(true); }
            }
            var results = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
            var scroller = Gtk.ScrolledWindow.New();
            scroller.SetChild(results);
            scroller.SetPropagateNaturalHeight(true);
            scroller.SetMaxContentHeight(260);
            scroller.SetPolicy(Gtk.PolicyType.Never, Gtk.PolicyType.Automatic);
            var commentsPanel = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
            commentsPanel.SetSizeRequest(340, -1);
            commentsPanel.Append(scroller);
            commentsPanel.Append(CommentComposer(video.Id, actions, LoadComments));
            var popover = Gtk.Popover.New();
            popover.SetChild(commentsPanel);
            var open = Gtk.MenuButton.New();
            open.SetIconName("aun-mail-message-new-symbolic");
            open.SetTooltipText(_localizer["viewer.card.comments"]);
            open.SetPopover(popover);
            popover.SetPosition(Gtk.PositionType.Top);
            popover.OnShow += (_, _) => _ = LoadComments();
            if (AlUmmahNow.App.Demo.DemoHooks.Automation is "act-as-comment" or "comment-too-often" or "collab-short-comments") open.OnMap += (_, _) => open.Popup();
            panel.Append(ShortAction(open, Gtk.Label.New(FormatShortCount(video.CommentsCount))));

            async Task LoadComments()
            {
                ClearSearchBox(results);
                results.Append(ExploreHeading(_localizer["viewer.explore.loading"], "dim-label"));
                IReadOnlyList<ViewerComment> messages;
                try { messages = await actions.CommentsAsync(video.Id, CancellationToken.None); }
                catch (CatalogException) { messages = new[] { new ViewerComment(_localizer["viewer.explore.error"]) }; }
                ClearSearchBox(results);
                foreach (var message in messages.DefaultIfEmpty(new ViewerComment(_localizer["viewer.card.noComments"])))
                {
                    if (message.Role != null) results.Append(CommentAuthor(message));
                    var line = Gtk.Label.New(message.Text);
                    line.SetWrap(true);
                    line.SetXalign(0);
                    results.Append(line);
                }
            }
        }
        if (vm.Video is { } shortVideo && ShortLinks.Short(shortVideo.Id, _shortLinkHost, _localizer.Language) is { } url)
        {
            var status = Gtk.Label.New(FormatShortCount(shortVideo.SharesCount));
            var share = Gtk.Button.NewFromIconName("aun-emblem-shared-symbolic");
            share.SetTooltipText(_localizer["viewer.card.share"]);
            share.OnClicked += (_, _) =>
            {
                _window.GetDisplay().GetClipboard().SetText(url);
                _showQueueMessage?.Invoke("viewer.card.copied");
            };
            panel.Append(ShortAction(share, status));
        }
        return panel;
    }

    private static Gtk.Widget ShortAction(Gtk.Widget button, Gtk.Label count)
    {
        var group = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
        button.SetHalign(Gtk.Align.Center);
        group.Append(button);
        group.Append(count);
        return group;
    }

    private string FormatShortCount(long? count) =>
        count is { } value ? _localizer.Compact(value, spellOutMillion: true) : "";

    private void OnQueuePlayerStateChanged(object? sender, EventArgs e)
    {
        if (_player.State != PlayerState.Ended || _navigator.Current is not Route.PlaybackQueue queue) return;
        GLib.Functions.IdleAdd(0, () =>
        {
            if (!ReferenceEquals(_navigator.Current, queue)) return false;
            if (queue.IsShorts) _watch?.Reopen();
            else _ = AdvanceQueueAsync(queue);
            return false;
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
