using AlUmmahNow.App.Navigation;
using AlUmmahNow.Updates.Views;
using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Live;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Native;

namespace AlUmmahNow.Linux;

/// <summary>Live streams and premieres (wiki E17): home's row, the list, and the page with the chat beside the video.</summary>
public sealed partial class MainWindow
{
    private const int ChatWidth = 340;

    private readonly ILiveClient _live;
    private readonly string _shortLinkHost;
    private readonly LiveListViewModel _liveList;
    private readonly LivePage _livePage;

    public LiveListViewModel LiveList => _liveList;
    public LiveWatchViewModel? LiveWatch => _livePage.Current;

    private async Task RefreshLiveAsync()
    {
        var before = LiveShown();
        var state = _liveList.State;
        await _liveList.LoadAsync();
        if (LiveWatch != null || _watch != null) return;
        if (_shown?.Route is Route.Home && _showLive is { } show)
        {
            show();
            return;
        }

        // Built again only for what is new, so a page being read stays where it is; one that was come back to always does
        if (_shown is { IsKept: true, Route: not Route.LiveList }) return;
        if (before != LiveShown() || state != _liveList.State) Render();
    }

    private string LiveShown() => string.Join(",", _liveList.All.Select(c => c.Id + c.Stats));

    /// <summary>Home's live row of the page that is there: shows what is on now.</summary>
    private Action? _showLive;

    /// <summary>Home's live row. It changes in place, and what is read under it does not move.</summary>
    private Gtk.Widget BuildLiveRail(Gtk.ScrolledWindow page)
    {
        var rail = Gtk.Box.New(Gtk.Orientation.Vertical, 20);
        string? shown = null;
        _showLive = Show;
        Show();
        return rail;

        void Show()
        {
            if (shown == LiveShown()) return;
            var isFirst = shown == null;
            shown = LiveShown();
            var before = Next();
            var held = FocusIn(rail) is { } focus ? focus.GetName() : null;
            _liveTitles.Clear();
            ClearSearchBox(rail);
            if (_liveList.All.Count > 0) AppendLiveRail(rail);
            rail.SetVisible(_liveList.All.Count > 0);
            if (isFirst) return;
            var offset = page.GetVadjustment()!;
            Follow(offset, offset.GetValue(), before, held);
        }

        // The row has its height only after the next frames, as its pictures take theirs from their width
        void Follow(Gtk.Adjustment offset, double start, double before, string? held)
        {
            // Only when it is above what is being read
            var moves = start > 0 && before <= start;
            var last = start;
            var frames = 0;
            page.AddTickCallback((_, _) =>
            {
                frames++;
                if (frames == 2 && held != null) FocusInPlace(Named(rail, held) ?? Named(rail, AllLive), page);
                var now = offset.GetValue();
                // Scrolled meanwhile, and not by a page that became shorter
                if (Math.Abs(now - last) > 1 && !(now < last && now >= offset.GetUpper() - offset.GetPageSize() - 1)) moves = false;
                if (moves) offset.SetValue(start + Next() - before);
                last = offset.GetValue();
                return frames < 20;
            });
        }

        double Next() => rail.GetNextSibling() is { } next && rail.GetParent() is { } column && next.ComputeBounds(column, out var place)
            ? place.GetY() + column.GetMarginTop() : 0;
    }

    private const string AllLive = "live-all";

    /// <summary>The widget with the focus, when it is in this one.</summary>
    private Gtk.Widget? FocusIn(Gtk.Widget parent) => _window.GetFocus() is { } focus && focus.IsAncestor(parent) ? focus : null;

    /// <summary>The focus moves, and the page does not go to it.</summary>
    private void FocusInPlace(Gtk.Widget? widget, Gtk.ScrolledWindow page)
    {
        var view = page.GetChild() as Gtk.Viewport;
        view?.SetScrollToFocus(false);
        FocusQuietly(widget);
        view?.SetScrollToFocus(true);
    }

    /// <summary>The app is closing.</summary>
    public void Close()
    {
        _unbindWatch?.Invoke();
        _unbindWatch = null;
        _compactWindow?.Destroy();
        _compactWindow = null;
        CloseWatch();
        LiveWatch?.Close(TimeSpan.FromSeconds(2));
    }

    // ---- Home's row and the list

    private void AppendLiveRail(Gtk.Box column)
    {
        var heading = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        var title = SectionTitle("live.title");
        title.SetHexpand(true);
        heading.Append(title);
        var all = Gtk.Button.NewWithLabel(_localizer["live.seeAll"]);
        all.AddCssClass("flat");
        all.SetName(AllLive);
        all.OnClicked += (_, _) => _liveList.OpenList();
        heading.Append(all);
        column.Append(heading);
        column.Append(LiveGrid(_liveList.All.Take(RailColumns).ToList()));
    }

    private Gtk.Widget BuildLiveList()
    {
        if (_liveList.State == LoadState.Loading) return StateMessage("state.loading", null);
        if (_liveList.State == LoadState.Error) return StateMessage("state.error", () => _liveList.LoadAsync());

        var column = Gtk.Box.New(Gtk.Orientation.Vertical, 20);
        column.SetMarginTop(16);
        column.SetMarginBottom(24);
        column.SetMarginStart(20);
        column.SetMarginEnd(20);

        if (_liveList.HasEvents)
        {
            var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
            row.Append(Gtk.Label.New(_localizer["live.event"]));
            var events = new LiveEventType?[] { null, LiveEventType.Jumuah, LiveEventType.Taraweeh, LiveEventType.Conference, LiveEventType.Halqa };
            row.Append(BuildSelector("live.event", events.Select(e => LiveText.Event(_localizer, e)).ToArray(), Array.IndexOf(events, _liveList.Event), async i =>
            {
                await _liveList.ChooseAsync(events[i]);
                Render();
            }));
            column.Append(row);
        }

        if (_liveList.All.Count == 0)
        {
            var empty = Gtk.Label.New(_localizer["live.empty"]);
            empty.AddCssClass("dim-label");
            empty.SetMarginTop(48);
            column.Append(empty);
        }

        foreach (var (key, cards) in new[] { ("live.onAir", _liveList.OnAir), ("live.coming", _liveList.Coming) })
        {
            if (cards.Count == 0) continue;
            column.Append(SectionTitle(key));
            for (var i = 0; i < cards.Count; i += RailColumns) column.Append(LiveGrid(cards.Skip(i).Take(RailColumns).ToList()));
        }

        var page = Gtk.ScrolledWindow.New();
        page.SetVexpand(true);
        page.SetChild(column);
        return page;
    }

    private Gtk.Label SectionTitle(string key)
    {
        var title = Gtk.Label.New(_localizer[key]);
        title.SetHalign(Gtk.Align.Start);
        title.SetValign(Gtk.Align.Start);
        title.AddCssClass("title-3");
        title.SetSizeRequest(-1, RailHeadingLine);
        return title;
    }

    private Gtk.Widget LiveGrid(IReadOnlyList<LiveCardViewModel> cards, bool showsChannel = true)
    {
        var grid = Gtk.Grid.New();
        grid.SetColumnHomogeneous(true);
        grid.SetColumnSpacing(14);
        for (var i = 0; i < RailColumns; i++)
        {
            grid.Attach(i < cards.Count ? BuildLiveCard(cards[i], showsChannel) : Gtk.Box.New(Gtk.Orientation.Vertical, 0), i, 0, 1, 1);
        }

        return grid;
    }

    /// <param name="showsChannel">Not on the channel's own page.</param>
    private Gtk.Widget BuildLiveCard(LiveCardViewModel card, bool showsChannel = true)
    {
        var box = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
        box.SetSizeRequest(200, -1);

        var thumb = Gtk.Overlay.New();
        thumb.AddCssClass("aun-thumb");
        thumb.AddCssClass("aun-thumb-empty");
        thumb.SetOverflow(Gtk.Overflow.Hidden);
        thumb.SetHexpand(true);
        thumb.SetValign(Gtk.Align.Start);
        // A stream without a picture of its own shows what it is
        var icon = Gtk.Image.NewFromIconName("aun-camera-video-symbolic");
        icon.SetPixelSize(32);
        icon.AddCssClass("dim-label");
        thumb.SetChild(icon);
        if (card.ThumbnailUrl != null)
        {
            var picture = Gtk.Picture.New();
            picture.SetContentFit(Gtk.ContentFit.Cover);
            thumb.AddOverlay(picture);
            _ = LoadThumbnailAsync(picture, card.ThumbnailUrl);
        }

        KeepAspect(thumb, 16, 9, 200);
        box.Append(thumb);

        box.Append(LiveTitle(card.Title, thumb));
        box.Append(Badges(card.Badges));
        Gtk.Label? stats = null;
        // On a channel's own page too: it says who else is on the recording
        if (card.Credit is { } credit)
        {
            var (names, first) = CreditLine(credit);
            first.SetSizeRequest(-1, MetaLine);
            box.Append(names);
        }
        foreach (var text in new[] { showsChannel && card.Credit == null ? card.Channel : "", null })
        {
            if (text?.Length == 0) continue;
            var meta = Gtk.Label.New(text ?? card.Stats);
            if (text == null) stats = meta;
            meta.SetHalign(Gtk.Align.Start);
            meta.SetEllipsize(Pango.EllipsizeMode.End);
            meta.SetMaxWidthChars(36);
            meta.AddCssClass("dim-label");
            meta.SetSizeRequest(-1, MetaLine);
            box.Append(meta);
        }

        var button = Gtk.Button.New();
        button.AddCssClass("flat");
        button.SetChild(box);
        button.SetName("live-" + card.Id);
        button.OnClicked += (_, _) => _liveList.Open(card);
        ShowStats();
        card.StatsChanged += ShowStats;
        return button;

        void ShowStats()
        {
            stats!.SetText(card.Stats);
            stats.SetVisible(card.Stats.Length > 0);
            AccessibleName.Set(button, card.Label);
        }
    }

    /// <summary>
    /// A title in the room of two lines, whether it takes one or two, so that what is under it is in line with the other
    /// cards. One that is longer is cut between words: the toolkit's own ellipsis cuts inside one.
    /// </summary>
    private Gtk.Label LiveTitle(string text, Gtk.Widget card)
    {
        var title = Gtk.Label.New(text);
        title.SetXalign(0);
        title.SetYalign(0);
        title.SetWrap(true);
        title.SetWrapMode(Pango.WrapMode.Word);
        title.SetLines(2);
        title.SetEllipsize(Pango.EllipsizeMode.End);
        title.SetMaxWidthChars(30);
        title.SetSizeRequest(-1, 2 * TitleTextLine);
        title.AddCssClass("heading");
        _liveTitles.Add((title, text));
        var last = -1;
        title.AddTickCallback((_, _) =>
        {
            var width = card.GetWidth();
            if (width <= 0 || width == last) return true;
            last = width;
            title.SetText(TextFit.InWords(text, t =>
            {
                var layout = title.CreatePangoLayout(t);
                layout.SetWidth(width * Pango.Constants.SCALE);
                layout.SetWrap(Pango.WrapMode.Word);
                return layout.GetLineCount() <= 2;
            }));
            title.SetTooltipText(title.GetText() == text ? null : text);
            return true;
        });
        return title;
    }

    private readonly List<(Gtk.Label Label, string Text)> _liveTitles = new();

    /// <summary>No title of a live card is cut (CI's scenarios ask; the demo's fit).</summary>
    public bool LiveTitlesAreWhole => _liveTitles.All(t => t.Label.GetText() == t.Text && !t.Label.GetLayout().IsEllipsized());

    private static Gtk.Widget Badges(IReadOnlyList<LiveBadge> badges)
    {
        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 6);
        row.SetVisible(badges.Count > 0);
        foreach (var badge in badges)
        {
            var label = Gtk.Label.New(badge.Text);
            label.AddCssClass("aun-badge");
            if (badge.IsOnAir) label.AddCssClass("on-air");
            row.Append(label);
        }

        return row;
    }

    // ---- The page

    private Gtk.Widget BuildLive(LiveWatchViewModel vm)
    {
        if (vm.State == LoadState.Loading) return StateMessage("state.loading", null);
        if (vm.State != LoadState.Content) return StateMessage("state.error", vm.LoadAsync);

        var heading = BuildLiveHeading(vm);
        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 0);
        var main = vm.Watch is { } watch ? BuildWatch(watch, heading) : BuildNotice(vm, heading);
        main.SetHexpand(true);
        row.Append(main);
        if (vm.HasChat) row.Append(BuildChat(vm));
        return row;
    }

    private Gtk.Widget BuildNotice(LiveWatchViewModel vm, Gtk.Widget heading)
    {
        var column = Gtk.Box.New(Gtk.Orientation.Vertical, 12);
        column.SetMarginStart(20);
        column.SetMarginEnd(20);
        column.SetMarginTop(12);
        column.SetMarginBottom(16);
        column.SetVexpand(true);

        var card = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
        card.AddCssClass("aun-card");
        card.SetVexpand(true);
        var text = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
        text.SetVexpand(true);
        text.SetValign(Gtk.Align.Center);
        text.SetMarginStart(24);
        text.SetMarginEnd(24);
        var headline = Gtk.Label.New("");
        headline.AddCssClass("title-1");
        headline.SetWrap(true);
        headline.SetJustify(Gtk.Justification.Center);
        text.Append(headline);
        var lines = Gtk.Label.New("");
        lines.SetWrap(true);
        lines.SetJustify(Gtk.Justification.Center);
        text.Append(lines);
        card.Append(text);
        column.Append(card);
        column.Append(heading);

        Bind(vm, () =>
        {
            var notice = vm.Notice;
            headline.SetText(notice.Headline);
            lines.SetText(string.Join("\n", notice.Lines));
            lines.SetVisible(notice.Lines.Count > 0);
        });
        return column;
    }

    private Gtk.Widget BuildLiveHeading(LiveWatchViewModel vm)
    {
        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 16);
        var text = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
        text.SetHexpand(true);
        text.Append(Badges(vm.Badges));
        var title = Gtk.Label.New(vm.Title);
        title.SetHalign(Gtk.Align.Start);
        title.SetXalign(0);
        title.SetWrap(true);
        title.AddCssClass("title-2");
        text.Append(title);
        if (vm.Credit is { } credit) text.Append(BuildCredit(credit));
        var meta = Gtk.Label.New("");
        meta.SetHalign(Gtk.Align.Start);
        meta.AddCssClass("dim-label");
        text.Append(meta);
        if (vm.Description.Length > 0)
        {
            var description = Gtk.Label.New(vm.Description);
            description.SetHalign(Gtk.Align.Start);
            description.SetXalign(0);
            description.SetWrap(true);
            text.Append(description);
        }

        row.Append(text);

        var actions = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
        actions.SetValign(Gtk.Align.Start);
        var back = Gtk.Button.NewWithLabel(_localizer["live.return"]);
        back.AddCssClass("suggested-action");
        back.SetHalign(Gtk.Align.End);
        back.OnClicked += (_, _) => vm.ReturnToLive();
        actions.Append(back);
        var remind = Gtk.Button.New();
        remind.SetHalign(Gtk.Align.End);
        remind.OnClicked += async (_, _) =>
        {
            remind.SetSensitive(false);
            await vm.ToggleReminderAsync(_auth);
            remind.SetSensitive(true);
        };
        actions.Append(remind);
        var note = Gtk.Label.New("");
        note.SetHalign(Gtk.Align.End);
        note.SetWrap(true);
        note.AddCssClass("dim-label");
        actions.Append(note);
        row.Append(actions);

        Bind(vm, () =>
        {
            meta.SetText(vm.Credit != null ? vm.Watching : _localizer.Join(vm.Channel, vm.Watching));
            meta.SetVisible(meta.GetText().Length > 0);
            back.SetVisible(vm.IsBehind);
            remind.SetVisible(vm.CanRemind);
            remind.SetLabel(_localizer[vm.ReminderSet ? "live.remind.set" : "live.remind"]);
            note.SetVisible(vm.CanRemind);
            note.SetText(_localizer[vm.ReminderFailed ? "live.remind.failed" : "live.remind.when"]);
        });
        return row;
    }

    private Gtk.Widget BuildChat(LiveWatchViewModel vm)
    {
        var panel = Gtk.Box.New(Gtk.Orientation.Vertical, 0);
        panel.AddCssClass("aun-card");
        panel.SetSizeRequest(ChatWidth, -1);
        panel.SetMarginTop(12);
        panel.SetMarginBottom(16);
        panel.SetMarginEnd(20);

        var title = Gtk.Label.New(vm.ChatTitle);
        title.SetHalign(Gtk.Align.Start);
        title.AddCssClass("heading");
        Inset(title, 12, 10);
        panel.Append(title);
        panel.Append(Gtk.Separator.New(Gtk.Orientation.Horizontal));

        var pinned = Gtk.Box.New(Gtk.Orientation.Horizontal, 10);
        pinned.AddCssClass("aun-pinned");
        panel.Append(pinned);

        var list = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
        list.SetValign(vm.Mode == LiveMode.Recording ? Gtk.Align.Start : Gtk.Align.End);
        Inset(list, 12, 10);
        var empty = Gtk.Label.New(vm.ChatEmpty);
        empty.AddCssClass("dim-label");
        empty.SetWrap(true);
        empty.SetJustify(Gtk.Justification.Center);
        empty.SetVexpand(true);
        var body = Gtk.Box.New(Gtk.Orientation.Vertical, 0);
        body.Append(empty);
        body.Append(list);
        list.SetVexpand(true);
        var scroll = Gtk.ScrolledWindow.New();
        scroll.SetPolicy(Gtk.PolicyType.Never, Gtk.PolicyType.Automatic);
        scroll.SetVexpand(true);
        scroll.SetChild(body);
        panel.Append(scroll);

        if (vm.WriteUrl(_shortLinkHost) is { } url)
        {
            var write = Gtk.Button.NewWithLabel(_localizer["live.chat.write"]);
            Inset(write, 12, 10);
            write.OnClicked += (_, _) => new ShellBrowserLauncher().Open(new Uri(url));
            panel.Append(write);
        }

        // The newest message stays in view, unless the reader went up to older ones
        var adjustment = scroll.GetVadjustment();
        var atEnd = true;
        adjustment.OnValueChanged += (_, _) => atEnd = adjustment.GetValue() >= adjustment.GetUpper() - adjustment.GetPageSize() - 40;
        adjustment.OnChanged += (_, _) =>
        {
            if (atEnd) adjustment.SetValue(adjustment.GetUpper() - adjustment.GetPageSize());
        };

        IReadOnlyList<LiveChatMessage>? shown = null;
        LiveChatMessage? shownPinned = null;
        Bind(vm, () =>
        {
            if (!ReferenceEquals(shownPinned, vm.Pinned) || shown == null)
            {
                shownPinned = vm.Pinned;
                Clear(pinned);
                pinned.SetVisible(vm.Pinned != null);
                if (vm.Pinned is { } p)
                {
                    var icon = Gtk.Image.NewFromIconName("aun-view-pin-symbolic");
                    icon.SetTooltipText(_localizer["live.chat.pinned"]);
                    icon.SetValign(Gtk.Align.Start);
                    pinned.Append(icon);
                    pinned.Append(Message(p, null));
                }
            }

            if (ReferenceEquals(shown, vm.Messages)) return;
            shown = vm.Messages;
            Clear(list);
            foreach (var m in shown) list.Append(Message(m, vm.Mode == LiveMode.Recording ? _localizer.Duration(m.OffsetMs / 1000.0) : null));
            empty.SetVisible(shown.Count == 0);
            list.SetVisible(shown.Count > 0);
        });
        return panel;
    }

    private Gtk.Widget Message(LiveChatMessage message, string? at)
    {
        var box = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
        box.SetHexpand(true);
        var head = Gtk.Box.New(Gtk.Orientation.Horizontal, 6);
        if (at != null)
        {
            var time = Gtk.Label.New(at);
            time.AddCssClass("dim-label");
            time.AddCssClass("caption");
            head.Append(time);
        }

        var name = Gtk.Label.New(message.AuthorName);
        name.AddCssClass("caption-heading");
        name.SetEllipsize(Pango.EllipsizeMode.End);
        head.Append(name);
        if (message.Role is { } role)
        {
            var badge = Gtk.Label.New(_localizer[role == LiveChatRole.Owner ? "live.chat.host" : "live.chat.moderator"]);
            badge.AddCssClass("aun-badge");
            head.Append(badge);
        }

        box.Append(head);
        var text = Gtk.Label.New(message.Text);
        // Each message runs in its own direction, and sits on the page's side
        text.SetHalign(Gtk.Align.Start);
        text.SetXalign(0);
        text.SetWrap(true);
        text.BreakWithoutHyphen();
        box.Append(text);
        return box;
    }

    /// <summary>Shows <paramref name="sync"/> now and at every change, until the page is built again.</summary>
    private void Bind(LiveWatchViewModel vm, Action sync)
    {
        void Changed(object? s, System.ComponentModel.PropertyChangedEventArgs e) => sync();
        vm.PropertyChanged += Changed;
        _unbindWatch += () => vm.PropertyChanged -= Changed;
        sync();
    }

    private static void Inset(Gtk.Widget widget, int x, int y)
    {
        widget.SetMarginStart(x);
        widget.SetMarginEnd(x);
        widget.SetMarginTop(y);
        widget.SetMarginBottom(y);
    }

    private static void Clear(Gtk.Box box)
    {
        while (box.GetFirstChild() is { } child) box.Remove(child);
    }
}
