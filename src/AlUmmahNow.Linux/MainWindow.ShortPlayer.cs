using AlUmmahNow.App.Media;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Native;
using AlUmmahNow.Updates.Views;

namespace AlUmmahNow.Linux;

/// <summary>The tall player of a Short (wiki AUN-FEED-RANKING, 10.4): the whole video, its buttons beside it, its title and channel under it.</summary>
public sealed partial class MainWindow
{
    private const int ShortMargin = 16, ShortGap = 16;

    /// <summary>The widest button's, so the video stays in its place when a Short has no buttons yet.</summary>
    private const int ShortSideWidth = 52;

    /// <summary>What the title, the channel and the views take under a video, so that it keeps its size while it opens.</summary>
    private const int ShortTextHeight = 136;

    /// <summary>The names of the buttons that are there for every Short: the one that has the focus keeps it on the next.</summary>
    private const string PreviousShort = "short-previous", PlayShort = "short-play", NextShort = "short-next";

    /// <summary>The button of the page before this one that had the focus.</summary>
    private string? _shortFocus;

    /// <param name="stage">The video, or what stands in its place.</param>
    private Gtk.Widget BuildTallPlayer(Route.PlaybackQueue queue, WatchViewModel vm, Gtk.Widget stage)
    {
        var page = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        page.SetMarginStart(ShortMargin);
        page.SetMarginEnd(ShortMargin);
        page.SetMarginTop(8);
        page.SetMarginBottom(12);
        var head = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        head.Append(ExploreHeading(queue.Title.For(_localizer.Language)));
        var message = Gtk.Label.New("");
        message.SetWrap(true);
        message.SetXalign(0);
        _showQueueMessage = key => message.SetText(_localizer[key]);
        head.Append(message);
        page.Append(head);

        // The video is not asked for its size, which would make the page as large as the file is
        var slot = Gtk.Box.New(Gtk.Orientation.Horizontal, 0);
        var frame = Gtk.Overlay.New();
        frame.AddCssClass("short-frame");
        frame.SetOverflow(Gtk.Overflow.Hidden);
        frame.SetHalign(Gtk.Align.Start);
        frame.SetChild(slot);
        frame.AddOverlay(stage);
        frame.SetMeasureOverlay(stage, false);

        var text = ShortText(queue, vm);
        var under = Adw.Clamp.New();
        under.SetChild(text);
        var middle = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
        middle.Append(frame);
        middle.Append(under);
        var side = ShortSide(queue, vm);
        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, ShortGap);
        row.SetHalign(Gtk.Align.Center);
        row.Append(middle);
        row.Append(side);
        page.Append(row);

        var scroll = Gtk.ScrolledWindow.New();
        scroll.SetPolicy(Gtk.PolicyType.Never, Gtk.PolicyType.Automatic);
        scroll.SetVexpand(true);
        scroll.SetHexpand(true);
        scroll.SetChild(page);
        var there = true;
        var asked = false;
        _unbindWatch += () => there = false;
        void Fit()
        {
            asked = false;
            var width = scroll.GetHadjustment()!.GetPageSize();
            var height = scroll.GetVadjustment()!.GetPageSize();
            if (!there || width <= 0 || height <= 0) return;
            side.Measure(Gtk.Orientation.Horizontal, -1, out var column, out _, out _, out _);
            head.Measure(Gtk.Orientation.Vertical, -1, out var top, out _, out _, out _);
            var room = width - 2 * ShortMargin - ShortGap - column;
            var (videoWidth, videoHeight) = TallPlayer.Fit(room,
                height - page.GetMarginTop() - page.GetMarginBottom() - top - page.GetSpacing() - middle.GetSpacing(), at =>
                {
                    text.Measure(Gtk.Orientation.Vertical, TallPlayer.TextWidth(at, room), out var least, out _, out _, out _);
                    return Math.Max(ShortTextHeight, least);
                });
            slot.SetSizeRequest(videoWidth, videoHeight);
            var textWidth = TallPlayer.TextWidth(videoWidth, room);
            under.SetSizeRequest(textWidth, -1);
            under.SetMaximumSize(textWidth);
            under.SetTighteningThreshold(textWidth);
            side.SetSizeRequest(ShortSideWidth, videoHeight);
        }

        // Not while the page is being laid out
        void Ask()
        {
            if (asked) return;
            asked = true;
            GLib.Functions.IdleAdd(0, () =>
            {
                Fit();
                return false;
            });
        }

        scroll.GetHadjustment()!.OnChanged += (_, _) => Ask();
        scroll.GetVadjustment()!.OnChanged += (_, _) => Ask();
        slot.SetSizeRequest(TallPlayer.LeastHeight * 9 / 16, TallPlayer.LeastHeight);

        var held = _shortFocus;
        _page.After(() =>
        {
            if (!there || vm.Pip.Active) return;
            var target = Named(side, held) is { } same && same.IsSensitive() ? same : Named(side, PlayShort);
            FocusQuietly(target);
        });
        return scroll;
    }

    private static Gtk.Widget? Named(Gtk.Widget parent, string? name)
    {
        if (name == null) return null;
        if (parent.GetName() == name) return parent;
        for (var child = parent.GetFirstChild(); child != null; child = child.GetNextSibling())
            if (Named(child, name) is { } found) return found;
        return null;
    }

    /// <summary>The keyboard goes on from here. A ring is drawn only for someone who uses it.</summary>
    private void FocusQuietly(Gtk.Widget? widget)
    {
        var ring = _window.GetFocusVisible();
        widget?.GrabFocus();
        _window.SetFocusVisible(ring);
    }

    private static bool IsInPopover(Gtk.Widget? widget)
    {
        for (; widget != null; widget = widget.GetParent())
            if (widget is Gtk.Popover) return true;
        return false;
    }

    /// <summary>The title on up to two lines, the channel with Subscribe, and the views and the date.</summary>
    private Gtk.Widget ShortText(Route.PlaybackQueue queue, WatchViewModel vm)
    {
        var words = vm.Title.Length > 0 ? vm.Title : queue.Items[queue.Index].Title.For(_localizer.Language);
        var text = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
        var title = Gtk.Label.New(words);
        title.SetXalign(0);
        title.SetWrap(true);
        title.SetWrapMode(Pango.WrapMode.WordChar);
        title.SetLines(2);
        title.SetEllipsize(Pango.EllipsizeMode.End);
        title.SetMaxWidthChars(1);
        title.SetTooltipText(words);
        title.AddCssClass("title-4");
        text.Append(title);
        if (vm.State != LoadState.Content || vm.Video == null) return text;
        text.Append(vm.Credit is { } credit ? BuildShortCredit(credit) : BuildWatchChannel(vm, isShort: true));
        if (vm.Stats.Length == 0) return text;
        var stats = Gtk.Label.New(vm.Stats);
        stats.SetXalign(0);
        stats.SetEllipsize(Pango.EllipsizeMode.End);
        stats.AddCssClass("dim-label");
        text.Append(stats);
        return text;
    }

    /// <summary>What stands in the place of a Short that is on its way or can not be shown. The arrows go on from it.</summary>
    private Gtk.Widget ShortState(Route.PlaybackQueue queue, WatchViewModel vm)
    {
        if (vm.State == LoadState.Loading)
        {
            var (waiting, ring) = StartingView();
            ring.SetSpinning(true);
            return waiting;
        }

        if (vm.NotReadyKey is { } why) return ShortMessage(why, null);
        return ShortMessage("viewer.shorts.notLoaded", () => _ = LoadWatchAsync(vm, queue.VideoId, 0));
    }

    private Gtk.Widget ShortFailure(WatchViewModel vm)
    {
        var failure = ShortMessage("viewer.shorts.notLoaded", vm.Reopen);
        void Sync(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => failure.SetVisible(vm.PlaybackFailed);
        vm.PropertyChanged += Sync;
        _unbindWatch += () => vm.PropertyChanged -= Sync;
        failure.SetVisible(vm.PlaybackFailed);
        return failure;
    }

    /// <param name="retry">None when trying again changes nothing.</param>
    private Gtk.Widget ShortMessage(string key, Action? retry)
    {
        var box = Gtk.Box.New(Gtk.Orientation.Vertical, 12);
        box.SetValign(Gtk.Align.Center);
        box.SetMarginStart(16);
        box.SetMarginEnd(16);
        var label = Gtk.Label.New(_localizer[key]);
        label.SetWrap(true);
        label.SetJustify(Gtk.Justification.Center);
        label.AddCssClass("short-message");
        box.Append(label);
        if (retry == null) return box;
        var button = SearchButton(_localizer["action.retry"], retry);
        button.SetHalign(Gtk.Align.Center);
        button.AddCssClass("suggested-action");
        box.Append(button);
        return box;
    }

    /// <summary>The column beside the video: the way through the list at the top, what to do with this Short at the bottom.</summary>
    private Gtk.Widget ShortSide(Route.PlaybackQueue queue, WatchViewModel vm)
    {
        var side = Gtk.Box.New(Gtk.Orientation.Vertical, 16);
        side.SetValign(Gtk.Align.Start);
        side.SetSizeRequest(ShortSideWidth, -1);
        var way = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        way.SetVexpand(true);
        way.SetValign(Gtk.Align.Start);
        way.SetHalign(Gtk.Align.Center);
        var previous = PlayerButton("aun-go-up-symbolic", "viewer.shorts.previous", () => GoBackInQueue(queue));
        previous.SetName(PreviousShort);
        var play = PlayerButton("aun-media-playback-start-symbolic", "player.play", vm.TogglePlay);
        play.SetName(PlayShort);
        var next = PlayerButton("aun-go-down-symbolic", "viewer.shorts.next", () => _ = AdvanceQueueAsync(queue));
        next.SetName(NextShort);
        way.Append(previous);
        way.Append(play);
        way.Append(next);
        side.Append(way);
        if (vm.State == LoadState.Content) side.Append(ShortActions(vm));

        void SyncList()
        {
            previous.SetSensitive(queue.Index > 0);
            next.SetSensitive(_search?.CanAdvance(queue) == true);
            vm.Pip.StaysAtEnd = queue.Repeats || next.GetSensitive();
        }

        void SyncPlay(object? sender, System.ComponentModel.PropertyChangedEventArgs? e)
        {
            if (e?.PropertyName is not (null or nameof(vm.IsPlaying))) return;
            play.SetIconName(vm.IsPlaying ? "aun-media-playback-pause-symbolic" : "aun-media-playback-start-symbolic");
            play.GetChild()?.SetDirection(Gtk.TextDirection.Ltr);
            NameButton(play, vm.IsPlaying ? "player.pause" : "player.play");
        }

        queue.List.Changed += SyncList;
        vm.PropertyChanged += SyncPlay;
        _unbindWatch += () =>
        {
            queue.List.Changed -= SyncList;
            vm.PropertyChanged -= SyncPlay;
        };
        SyncList();
        SyncPlay(null, null);
        return side;
    }

    private void NameButton(Gtk.Widget button, string key)
    {
        button.SetTooltipText(_localizer[key]);
        AccessibleName.Set(button, _localizer[key]);
    }

    /// <summary>Like, comments, share, the small window, and last More.</summary>
    private Gtk.Widget ShortActions(WatchViewModel vm)
    {
        var panel = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
        if (_search?.CardActions is { } actions && vm.Video is { } video)
        {
            var liked = false;
            // This Short's own line, also when the answer comes after another was opened
            var say = _showQueueMessage;
            var likes = video.LikesCount;
            var count = Gtk.Label.New(FormatShortCount(likes));
            var like = Gtk.Button.NewWithLabel("♡");
            like.AddCssClass("title-4");
            NameButton(like, "viewer.card.like");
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
                    NameButton(like, liked ? "viewer.card.liked" : "viewer.card.like");
                }
                catch (AuthRequiredException) { await _auth.SignInAsync(); }
                catch (CatalogException) { say?.Invoke("viewer.explore.error"); }
                finally { like.SetSensitive(true); }
            }
            var results = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
            var scroller = Gtk.ScrolledWindow.New();
            var popover = Gtk.Popover.New();
            var sheet = ShortAbout(vm, video.Id, popover);
            sheet.Append(results);
            scroller.SetChild(sheet);
            scroller.SetPropagateNaturalHeight(true);
            scroller.SetMaxContentHeight(320);
            scroller.SetPolicy(Gtk.PolicyType.Never, Gtk.PolicyType.Automatic);
            var commentsPanel = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
            commentsPanel.SetSizeRequest(340, -1);
            commentsPanel.Append(scroller);
            commentsPanel.Append(CommentComposer(video.Id, actions, LoadComments));
            popover.SetChild(commentsPanel);
            var open = Gtk.MenuButton.New();
            open.SetIconName("aun-mail-message-new-symbolic");
            NameButton(open, "viewer.card.comments");
            open.SetPopover(popover);
            _shortComments = popover;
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
            NameButton(share, "viewer.card.share");
            share.OnClicked += (_, _) =>
            {
                _window.GetDisplay().GetClipboard().SetText(url);
                _showQueueMessage?.Invoke("viewer.card.copied");
            };
            panel.Append(ShortAction(share, status));
        }
        var pip = PipButton(vm);
        pip.SetHalign(Gtk.Align.Center);
        panel.Append(pip);
        if (MoreButton(vm) is { } more) panel.Append(more);
        return panel;
    }

    /// <summary>What else belongs to the Short, above its comments (wiki 10.4): the description, its sources and Watch later.</summary>
    private Gtk.Box ShortAbout(WatchViewModel vm, string id, Gtk.Popover popover)
    {
        var about = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
        if (vm.Description.Trim() is { Length: > 0 } description)
        {
            var text = Gtk.Label.New(description);
            text.SetWrap(true);
            text.SetWrapMode(Pango.WrapMode.WordChar);
            text.SetXalign(0);
            about.Append(text);
        }

        if (vm.Sources.Count > 0)
        {
            var line = Gtk.Box.New(Gtk.Orientation.Horizontal, 4);
            line.Append(Gtk.Label.New(_localizer["watch.sources"]));
            foreach (var (name, url) in vm.Sources)
            {
                var link = Gtk.Button.NewWithLabel(name);
                link.AccessibleRole = Gtk.AccessibleRole.Link;
                link.AddCssClass("flat");
                link.OnClicked += (_, _) => new ShellBrowserLauncher().Open(url);
                line.Append(link);
            }

            about.Append(line);
        }

        if (_search?.Saves is { } saves)
        {
            var save = SaveButton(saves, id, popover);
            save.SetHalign(Gtk.Align.Start);
            about.Append(save);
        }

        if (about.GetFirstChild() != null) about.Append(Gtk.Separator.New(Gtk.Orientation.Horizontal));
        return about;
    }

    private static Gtk.Widget ShortAction(Gtk.Widget button, Gtk.Label count)
    {
        var group = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
        button.SetHalign(Gtk.Align.Center);
        group.Append(button);
        group.Append(count);
        return group;
    }

    /// <summary>More: report it, block its channel, its subtitles, save it for later and its quality; null when nothing applies.</summary>
    private Gtk.Widget? MoreButton(WatchViewModel vm)
    {
        var rows = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
        rows.SetSizeRequest(240, -1);
        var popover = Gtk.Popover.New();
        popover.SetChild(rows);
        popover.SetPosition(Gtk.PositionType.Top);
        if (vm.Video is { } shown) AppendReportAndBlock(rows, popover, shown);
        var tracks = vm.SubtitleTracks.ToList();
        if (tracks.Count > 0)
            rows.Append(Choice("player.subtitles", new[] { _localizer["player.subtitles.off"] }.Concat(tracks.Select(t => t.Label)).ToArray(),
                vm.Subtitle == null ? 0 : tracks.IndexOf(vm.Subtitle) + 1, i => _ = vm.SelectSubtitleAsync(i == 0 ? null : tracks[i - 1])));
        if (_search?.Saves is { } saves && vm.Video is { } video) rows.Append(SaveButton(saves, video.Id, popover));
        if (vm.Qualities.Count > 1)
            rows.Append(Choice("player.quality", vm.Qualities.Select((q, i) => i == 0 ? _localizer["player.quality.auto"] : q.Label).ToArray(),
                vm.Qualities.IndexOf(vm.Quality!), i => vm.SelectQuality(vm.Qualities[i])));
        if (rows.GetFirstChild() == null) return null;

        var more = Gtk.MenuButton.New();
        more.SetIconName("aun-view-more-symbolic");
        more.SetHalign(Gtk.Align.Center);
        NameButton(more, "viewer.shorts.actions");
        more.SetPopover(popover);
        _shortActions = popover;
        return more;

        Gtk.Widget Choice(string key, string[] items, int selected, Action<int> choose)
        {
            var choice = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
            var name = Gtk.Label.New(_localizer[key]);
            name.SetXalign(0);
            choice.Append(name);
            var list = BuildSelector(key, items, selected, choose);
            AccessibleName.Set(list, _localizer[key]);
            choice.Append(list);
            return choice;
        }
    }

    private Gtk.Popover? _shortActions, _shortComments;

    private Gtk.Widget SaveButton(IViewerSaves saves, string id, Gtk.Popover popover)
    {
        var saved = false;
        var button = Gtk.Button.NewWithLabel(_localizer["viewer.shorts.save"]);
        // Begins where Report and Block channel do
        button.GetChild()?.SetHalign(Gtk.Align.Start);
        var say = _showQueueMessage;
        button.OnClicked += (_, _) => _ = Toggle();
        popover.OnShow += (_, _) => _ = Read();
        return button;

        void Show() => button.SetLabel(_localizer[saved ? "viewer.shorts.unsave" : "viewer.shorts.save"]);

        async Task Read()
        {
            if (!_auth.IsSignedIn) return;
            button.SetSensitive(false);
            try { saved = await saves.IsSavedAsync(id, CancellationToken.None); }
            catch (Exception e) when (e is AuthRequiredException or CatalogException)
            {
                // Pressed, it says what is wrong
            }
            Show();
            button.SetSensitive(true);
        }

        async Task Toggle()
        {
            button.SetSensitive(false);
            try
            {
                await saves.SetSavedAsync(id, !saved, CancellationToken.None);
                saved = !saved;
                Show();
            }
            catch (AuthRequiredException)
            {
                popover.Popdown();
                await _auth.SignInAsync();
            }
            catch (CatalogException)
            {
                popover.Popdown();
                say?.Invoke("viewer.explore.error");
            }
            finally { button.SetSensitive(true); }
        }
    }
}
