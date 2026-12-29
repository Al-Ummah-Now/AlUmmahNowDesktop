using AlUmmahNow.App.Credits;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.App.Identity;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.Updates.Views;

namespace AlUmmahNow.Linux;

/// <summary>A video that credits other channels: their pictures and names, and "Channels in this video".</summary>
public sealed partial class MainWindow
{
    private const int CreditSheetWidth = 520, CreditNameWidth = 420;

    /// <summary>The credit of the page that is there, and whether its list is open (CI's scenarios ask).</summary>
    public CreditedChannelsViewModel? WatchCredit { get; private set; }
    public bool CreditSheetOpen { get; private set; }
    private Action? _openCreditSheet;

    /// <summary>Opens the list of the page that is there (CI's scenarios).</summary>
    public void OpenCreditSheet() => _openCreditSheet?.Invoke();

    private CreditedChannelsViewModel CreditedChannels(ChannelCredit credit) => new(credit, _search?.CardActions, _identity, _localizer,
        _search?.Browse != null && _browseNavigation != null ? id => _navigator.Push(new Route.Channel(id)) : null, () => _auth.SignInAsync());

    /// <summary>
    /// The channels' pictures, each tucked behind the one before it. A picture that is only a letter has it in the part
    /// that shows.
    /// </summary>
    private Gtk.Widget PictureStack(ChannelCredit credit, int size)
    {
        var covered = (int)Math.Round(size * 0.3);
        var channels = credit.Stack.ToList();
        var stack = Gtk.Overlay.New();
        var room = Gtk.Box.New(Gtk.Orientation.Horizontal, 0);
        room.SetSizeRequest(size + (channels.Count - 1) * (size - covered), size);
        stack.SetChild(room);
        stack.SetValign(Gtk.Align.Center);
        stack.SetHalign(Gtk.Align.Start);
        for (var i = channels.Count - 1; i >= 0; i--)
        {
            var picture = StackedPicture(channels[i], size, i == 0 ? 0 : covered);
            picture.SetMarginStart(i * (size - covered));
            stack.AddOverlay(picture);
        }
        return stack;
    }

    private Gtk.Widget StackedPicture(CreditedChannel channel, int size, int covered)
    {
        var ring = Gtk.Overlay.New();
        ring.SetHalign(Gtk.Align.Start);
        ring.SetValign(Gtk.Align.Center);
        ring.AddCssClass("credit-ring");
        ring.SetChild(CreditPicture(channel, size, covered));
        return ring;
    }

    /// <summary>The channel's picture, or its first letter: the same in the stack and in the list it opens.</summary>
    private Gtk.Overlay CreditPicture(CreditedChannel channel, int size, int covered = 0)
    {
        var picture = Gtk.Overlay.New();
        picture.SetHalign(Gtk.Align.Start);
        picture.SetValign(Gtk.Align.Center);
        picture.SetOverflow(Gtk.Overflow.Hidden);
        picture.AddCssClass("credit-picture");
        if (size < 30) picture.AddCssClass("small");
        var letter = Gtk.Label.New(Initials.FirstLetter(channel.Name(_localizer.Language)));
        letter.AddCssClass("credit-letter");
        var content = Gtk.CenterBox.New();
        content.SetSizeRequest(size, size);
        letter.SetMarginStart(covered);
        content.SetCenterWidget(letter);
        picture.SetChild(content);
        if (!string.IsNullOrEmpty(channel.AvatarUrl))
        {
            var image = Gtk.Picture.New();
            image.SetContentFit(Gtk.ContentFit.Cover);
            picture.AddOverlay(image);
            _ = LoadThumbnailAsync(image, channel.AvatarUrl);
        }
        return picture;
    }

    /// <summary>
    /// The names on one line: the first may be cut, "and 3 more" never is, and the second of two is there only while it is
    /// whole.
    /// </summary>
    private (Gtk.Box Line, Gtk.Label First) CreditNames(ChannelCredit credit, params string[] classes)
    {
        var text = credit.Text(_localizer);
        var line = Gtk.Box.New(Gtk.Orientation.Horizontal, 5);
        line.SetHexpand(true);
        Gtk.Label Part(string part, bool cut)
        {
            var label = Gtk.Label.New(part);
            label.SetHalign(Gtk.Align.Start);
            label.SetXalign(0);
            if (cut) label.SetEllipsize(Pango.EllipsizeMode.End);
            foreach (var name in classes) label.AddCssClass(name);
            line.Append(label);
            return label;
        }

        var first = Part(text.First, cut: true);
        var more = Part(text.More, cut: false);
        if (text.Both is not { } both) return (line, first);
        var second = Part(both, cut: true);
        second.SetVisible(false);
        var last = -1;
        line.AddTickCallback((widget, _) =>
        {
            var width = widget.GetWidth();
            if (width <= 0 || width == last) return true;
            last = width;
            var fits = TextWidth(first, text.First) + line.GetSpacing() + TextWidth(second, both) <= width;
            second.SetVisible(fits);
            more.SetVisible(!fits);
            return true;
        });
        return (line, first);
    }

    /// <summary>Who wrote a comment as the video's channel or as one credited on it, with the badge that says which.</summary>
    private Gtk.Widget CommentAuthor(ViewerComment comment)
    {
        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 6);
        row.SetMarginTop(4);
        if (comment.Author != null)
        {
            var name = Gtk.Label.New(comment.Author.For(_localizer.Language));
            name.SetEllipsize(Pango.EllipsizeMode.End);
            name.SetXalign(0);
            name.AddCssClass("heading");
            row.Append(name);
        }
        var badge = Gtk.Label.New(_localizer["collab." + comment.Role]);
        badge.AddCssClass("credit-badge");
        if (comment.Role == "creator") badge.AddCssClass("creator");
        badge.SetValign(Gtk.Align.Center);
        row.Append(badge);
        return row;
    }

    private static int TextWidth(Gtk.Label label, string text)
    {
        label.CreatePangoLayout(text).GetPixelSize(out var width, out _);
        return width;
    }

    /// <summary>A card's channel line, with the pictures before the names.</summary>
    private (Gtk.Widget Line, Gtk.Label First) CreditLine(ChannelCredit credit)
    {
        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 7);
        row.Append(PictureStack(credit, 22));
        var (names, first) = CreditNames(credit, "dim-label");
        row.Append(names);
        return (row, first);
    }

    /// <summary>
    /// The channel row of a credited video: the first name over the others, and one Subscribe. Both open the list, where
    /// each channel has its own.
    /// </summary>
    private Gtk.Widget BuildCredit(ChannelCredit credit)
    {
        var model = WatchCredit = CreditedChannels(credit);
        var text = model.Text;
        var words = Gtk.Box.New(Gtk.Orientation.Vertical, 0);
        words.SetValign(Gtk.Align.Center);
        var name = Gtk.Label.New(text.First);
        name.SetHalign(Gtk.Align.Start);
        name.SetEllipsize(Pango.EllipsizeMode.End);
        name.SetMaxWidthChars(48);
        name.AddCssClass("heading");
        words.Append(name);
        var rest = Gtk.Label.New(text.More);
        rest.SetHalign(Gtk.Align.Start);
        rest.SetText(text.Rest(both => TextWidth(rest, both) <= CreditNameWidth));
        rest.AddCssClass("dim-label");
        rest.AddCssClass("caption");
        words.Append(rest);

        var open = _openCreditSheet = () => ShowCreditedChannels(model);
        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        row.Append(CreditLink(PictureStack(credit, 40), words, text.Line, open));
        if (model.HasSubscribe) row.Append(CreditSubscribe(model, open));
        LoadCredit(model);
        return row;
    }

    /// <summary>
    /// The same over a Short, on the video: the names have a line of their own, with Subscribe under it. Beside each other
    /// they are wider than the video and cover the buttons at its side.
    /// </summary>
    private Gtk.Widget BuildShortCredit(ChannelCredit credit)
    {
        var model = WatchCredit = CreditedChannels(credit);
        var open = _openCreditSheet = () => ShowCreditedChannels(model);
        var lines = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
        var link = CreditLink(PictureStack(credit, 30), CreditNames(credit, "shorts-channel").Line, model.Text.Line, open);
        lines.Append(link);
        if (model.HasSubscribe)
        {
            var subscribe = CreditSubscribe(model, open);
            subscribe.SetHalign(Gtk.Align.Start);
            subscribe.AddCssClass("shorts-subscribe");
            lines.Append(subscribe);
        }
        LoadCredit(model);
        return lines;
    }

    private void LoadCredit(CreditedChannelsViewModel model)
    {
        var left = new CancellationTokenSource();
        _unbindWatch += () =>
        {
            left.Cancel();
            if (ReferenceEquals(WatchCredit, model)) (WatchCredit, _openCreditSheet) = (null, null);
        };
        _ = model.LoadAsync(left.Token);
    }

    private Gtk.Button CreditLink(Gtk.Widget pictures, Gtk.Widget names, string label, Action open)
    {
        var content = Gtk.Box.New(Gtk.Orientation.Horizontal, 10);
        content.Append(pictures);
        content.Append(names);
        var link = Gtk.Button.New();
        link.AddCssClass("flat");
        link.AddCssClass(ChannelActionClass);
        link.SetChild(content);
        link.SetTooltipText(_localizer["collab.openChannels"]);
        AccessibleName.Set(link, label);
        link.OnClicked += (_, _) => open();
        return link;
    }

    /// <summary>Subscribe with a chevron: it opens the list, and says Subscribed once the viewer follows them all.</summary>
    private Gtk.Button CreditSubscribe(CreditedChannelsViewModel model, Action open)
    {
        var content = Gtk.Box.New(Gtk.Orientation.Horizontal, 6);
        var bell = Gtk.Image.NewFromIconName("aun-bell-symbolic");
        var label = Gtk.Label.New("");
        content.Append(bell);
        content.Append(label);
        content.Append(Gtk.Image.NewFromIconName("aun-pan-down-symbolic"));
        var button = Gtk.Button.New();
        button.SetValign(Gtk.Align.Center);
        button.AddCssClass(ChannelActionClass);
        button.SetChild(content);
        button.SetTooltipText(_localizer["collab.openChannels"]);
        button.OnClicked += (_, _) => open();

        void Sync(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            label.SetText(model.SubscribeText);
            bell.SetVisible(model.FollowsAll);
            if (model.FollowsAll) button.RemoveCssClass("suggested-action");
            else button.AddCssClass("suggested-action");
            AccessibleName.Set(button, model.SubscribeText);
        }

        model.PropertyChanged += Sync;
        _unbindWatch += () => model.PropertyChanged -= Sync;
        Sync(null, new System.ComponentModel.PropertyChangedEventArgs(null));
        return button;
    }

    /// <summary>"Channels in this video": each with its own Subscribe.</summary>
    private void ShowCreditedChannels(CreditedChannelsViewModel model)
    {
        if (CreditSheetOpen) return;
        var dialog = Adw.Dialog.New();
        dialog.SetTitle(model.Title);
        dialog.SetContentWidth(CreditSheetWidth);
        var header = Adw.HeaderBar.New();
        var list = Gtk.Box.New(Gtk.Orientation.Vertical, 0);
        list.SetMarginStart(20);
        list.SetMarginEnd(20);
        list.SetMarginBottom(12);
        Action? unbind = null;
        foreach (var row in model.Rows)
        {
            if (list.GetFirstChild() != null) list.Append(Gtk.Separator.New(Gtk.Orientation.Horizontal));
            list.Append(CreditedChannelRow(row, () => dialog.Close(), ref unbind));
        }
        var scroller = Gtk.ScrolledWindow.New();
        scroller.SetPolicy(Gtk.PolicyType.Never, Gtk.PolicyType.Automatic);
        scroller.SetPropagateNaturalHeight(true);
        scroller.SetChild(list);
        var view = Adw.ToolbarView.New();
        view.AddTopBar(header);
        view.SetContent(scroller);
        dialog.SetChild(view);
        // A name on two lines is taller than the dialog asks for by itself: it measures names on one line
        list.OnMap += (_, _) =>
        {
            list.Measure(Gtk.Orientation.Vertical, CreditSheetWidth, out _, out var rows, out _, out _);
            header.Measure(Gtk.Orientation.Vertical, -1, out _, out var top, out _, out _);
            dialog.SetContentHeight(rows + top);
        };
        // The page may be left with the list open, by a channel's link or the sign-in it asks for
        Action close = () => dialog.ForceClose();
        _unbindWatch += close;
        dialog.OnClosed += (_, _) =>
        {
            CreditSheetOpen = false;
            _unbindWatch -= close;
            unbind?.Invoke();
        };
        CreditSheetOpen = true;
        dialog.Present(_window);
    }

    private Gtk.Widget CreditedChannelRow(CreditedChannelRow channel, Action close, ref Action? unbind)
    {
        var name = Gtk.Label.New(channel.Name);
        name.SetXalign(0);
        name.SetWrap(true);
        name.SetWrapMode(Pango.WrapMode.WordChar);
        name.SetLines(2);
        name.SetEllipsize(Pango.EllipsizeMode.End);
        name.SetTooltipText(channel.Name);
        name.AddCssClass("heading");
        var count = Gtk.Label.New("");
        count.SetXalign(0);
        count.AddCssClass("dim-label");
        count.AddCssClass("caption");
        var error = Gtk.Label.New("");
        error.SetXalign(0);
        error.SetWrap(true);
        error.AddCssClass("watch-channel-error");
        var words = Gtk.Box.New(Gtk.Orientation.Vertical, 1);
        words.SetValign(Gtk.Align.Center);
        words.SetHexpand(true);
        foreach (var label in new[] { name, count, error }) words.Append(label);

        var content = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        content.Append(CreditPicture(channel.Channel, 44));
        content.Append(words);
        Gtk.Widget identity = content;
        if (channel.CanOpen)
        {
            var link = Gtk.Button.New();
            link.AddCssClass("flat");
            link.AddCssClass(ChannelActionClass);
            link.SetChild(content);
            AccessibleName.Set(link, channel.Name);
            link.OnClicked += (_, _) =>
            {
                close();
                channel.Open();
            };
            identity = link;
        }
        identity.SetHexpand(true);

        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 16);
        row.SetMarginTop(8);
        row.SetMarginBottom(8);
        row.SetSizeRequest(-1, 56);
        row.Append(identity);
        if (channel.IsOwn)
        {
            var own = Gtk.Label.New(_localizer["collab.yourChannel"]);
            own.AddCssClass("dim-label");
            row.Append(own);
        }
        var subscribe = Gtk.Button.New();
        subscribe.SetValign(Gtk.Align.Center);
        subscribe.OnClicked += (_, _) => _ = channel.ToggleAsync();
        if (channel.CanSubscribe) row.Append(subscribe);

        void Sync(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            count.SetText(channel.SubscribersText);
            count.SetVisible(channel.SubscribersText.Length > 0);
            error.SetText(channel.ErrorText);
            error.SetVisible(channel.Failed);
            subscribe.SetLabel(channel.SubscribeText);
            AccessibleName.Set(subscribe, channel.SubscribeLabel);
            subscribe.SetSensitive(!channel.IsBusy);
            if (channel.IsSubscribed == true) subscribe.RemoveCssClass("suggested-action");
            else subscribe.AddCssClass("suggested-action");
        }

        channel.PropertyChanged += Sync;
        unbind += () => channel.PropertyChanged -= Sync;
        Sync(null, new System.ComponentModel.PropertyChangedEventArgs(null));
        return row;
    }
}
