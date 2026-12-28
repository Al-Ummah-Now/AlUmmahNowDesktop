using AlUmmahNow.App.I18n;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.Updates.Views;

namespace AlUmmahNow.Notifications;

internal sealed class NotificationsView
{
    private static Gtk.CssProvider? _style;
    private readonly NotificationsSession _notifications;
    private readonly Localizer _l;
    private readonly Gtk.Popover _popover = Gtk.Popover.New();
    private readonly Gtk.Box _panel = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
    private readonly Gtk.Label _badge = Gtk.Label.New("");

    public Gtk.MenuButton Button { get; } = Gtk.MenuButton.New();

    public NotificationsView(NotificationsSession notifications, Localizer localizer, Action<NotificationEntry> open)
    {
        _notifications = notifications;
        _l = localizer;
        Open = open;
        if (_style == null && Gdk.Display.GetDefault() is { } display)
        {
            _style = Gtk.CssProvider.New();
            _style.LoadFromString("""
                .notification-count { background-color: #a91d34; color: white; border-radius: 9px; padding: 0 5px; font-weight: bold; }
                popover.notifications {
                    background: none;
                    border: none;
                    box-shadow: none;
                    margin: 0;
                    padding: 0;
                }
                popover.notifications > contents {
                    background: @popover_bg_color;
                    border: 1px solid alpha(@popover_fg_color, 0.16);
                    border-radius: 0;
                    box-shadow: none;
                    margin: 0;
                    padding: 0;
                }
                popover.notifications.composited > contents { border-radius: 12px; }
                popover.notifications label { color: @popover_fg_color; }
                popover.notifications .notification-detail { font-size: 0.9em; }
                popover.notifications .notification-title { font-weight: 400; }
                popover.notifications .notification-title.unread { font-weight: 700; }
                popover.notifications .notification-dot {
                    background-color: @popover_fg_color;
                    border-radius: 4px;
                    min-width: 7px;
                    min-height: 7px;
                    margin-top: 6px;
                }
                """);
            Gtk.StyleContext.AddProviderForDisplay(display, _style, Gtk.Constants.STYLE_PROVIDER_PRIORITY_APPLICATION + 4);
        }
        var face = Gtk.Box.New(Gtk.Orientation.Horizontal, 4);
        face.Append(Gtk.Image.NewFromIconName("aun-bell-symbolic"));
        _badge.SetDirection(Gtk.TextDirection.Ltr);
        _badge.AddCssClass("notification-count");
        face.Append(_badge);
        Button.SetChild(face);
        Button.AddCssClass("flat");
        Button.SetPopover(_popover);
        _popover.SetHasArrow(false);
        _popover.SetPosition(Gtk.PositionType.Bottom);
        _popover.AddCssClass("notifications");
        _popover.SetChild(_panel);
        _panel.SetSizeRequest(320, -1);
        _panel.SetMarginStart(8);
        _panel.SetMarginEnd(8);
        _panel.SetMarginTop(8);
        _panel.SetMarginBottom(8);
        _popover.OnShow += async (_, _) =>
        {
            // An X11 popup needs a compositor for transparent corners. Otherwise
            // make the card fill its surface so there is no backdrop around it.
            if (_popover.GetDisplay().IsComposited()) _popover.AddCssClass("composited");
            else _popover.RemoveCssClass("composited");
            await notifications.OpenAsync();
        };
        _popover.OnClosed += (_, _) => notifications.Close();
        notifications.Changed += Render;
        Render();
    }

    private Action<NotificationEntry> Open { get; }

    public void Close() => _popover.Popdown();

    public bool IsInboxLoaded => _notifications.IsOpen && _notifications.Inbox?.State == LoadState.Content;

    private void Clear()
    {
        while (_panel.GetFirstChild() is { } child) _panel.Remove(child);
    }

    private static Gtk.Label Label(string text, bool detail = false)
    {
        var label = Gtk.Label.New(text);
        label.SetXalign(0);
        label.SetHalign(Gtk.Align.Start);
        label.SetWrap(true);
        if (detail) label.AddCssClass("notification-detail");
        return label;
    }

    private void Render()
    {
        var inbox = _notifications.Inbox;
        Button.SetVisible(inbox?.IsAvailable == true);
        if (inbox?.IsAvailable != true)
        {
            _popover.Popdown();
            Clear();
            return;
        }

        _badge.SetLabel(inbox.BadgeText);
        _badge.SetVisible(inbox.HasBadge);
        AccessibleName.Set(Button, inbox.BellLabel);
        Button.SetTooltipText(_l["notifications.title"]);
        if (!_notifications.IsOpen) return;

        Clear();
        var header = Label(_l["notifications.title"]);
        header.AddCssClass("heading");
        _panel.Append(header);

        if (inbox.State != LoadState.Content)
        {
            var key = inbox.State switch
            {
                LoadState.Loading => "notifications.loading",
                LoadState.Empty => "notifications.empty",
                _ => "notifications.error",
            };
            _panel.Append(Label(_l[key]));
            if (inbox.State == LoadState.Error)
                AddAction(_panel, _l["action.retry"], _notifications.OpenAsync);
        }
        else
        {
            if (inbox.HasUnread) AddAction(_panel, _l["notifications.markAllRead"], _notifications.MarkAllReadAsync);
            var list = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
            var scroll = Gtk.ScrolledWindow.New();
            scroll.SetPolicy(Gtk.PolicyType.Never, Gtk.PolicyType.Automatic);
            scroll.SetPropagateNaturalHeight(true);
            scroll.SetMaxContentHeight(320);
            ScrollRoom.List(scroll, list);
            _panel.Append(scroll);
            foreach (var item in inbox.Items)
            {
                var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
                var dot = Gtk.Box.New(Gtk.Orientation.Horizontal, 0);
                dot.AddCssClass("notification-dot");
                dot.SetValign(Gtk.Align.Start);
                dot.SetOpacity(item.IsUnread ? 1 : 0);
                row.Append(dot);
                var title = Label(inbox.TitleFor(item));
                title.AddCssClass("notification-title");
                if (item.IsUnread) title.AddCssClass("unread");
                title.SetMaxWidthChars(42);
                row.Append(title);
                var accessibleName = inbox.AccessibleTitleFor(item);
                if (item.ActionUrl is not { Length: > 0 })
                {
                    AccessibleName.Set(title, accessibleName);
                    list.Append(row);
                    continue;
                }
                var button = Gtk.Button.New();
                button.AddCssClass("notification-row");
                button.SetChild(row);
                AccessibleName.Set(button, accessibleName);
                button.OnClicked += (_, _) =>
                {
                    _ = _notifications.MarkReadAsync(item);
                    _popover.Popdown();
                    Open(item);
                };
                list.Append(button);
            }
        }
        if (inbox.IsQuietHoursEnabled && inbox.State is LoadState.Content or LoadState.Empty)
        {
            var quiet = Label(_l["notifications.quietHours"]);
            quiet.AddCssClass("heading");
            _panel.Append(quiet);
            _panel.Append(Label(inbox.QuietWindowLabel, detail: true));
            AddToggle(_l["notifications.quietDaily"], inbox.QuietHours.Enabled, _notifications.SetDailyQuietAsync);
            if (inbox.IsPrayerQuietVisible)
                AddToggle(_l["notifications.quietPrayer"], inbox.QuietHours.PrayerQuietEnabled, _notifications.SetPrayerQuietAsync);
        }
        if (inbox.CollaborationNotices is { } notices && inbox.State is LoadState.Content or LoadState.Empty)
        {
            AddToggle(_l["notifications.collaborations"], notices, _notifications.SetCollaborationNoticesAsync);
            var help = Label(_l["notifications.collaborationsHelp"], detail: true);
            help.SetMaxWidthChars(42);
            _panel.Append(help);
        }
    }

    private static void AddAction(Gtk.Box box, string label, Func<Task> action)
    {
        var button = Gtk.Button.NewWithLabel(label);
        button.AddCssClass("notification-row");
        button.OnClicked += async (_, _) => await action();
        box.Append(button);
    }

    private void AddToggle(string label, bool active, Func<bool, Task> action)
    {
        var toggle = Gtk.CheckButton.NewWithLabel(label);
        toggle.SetActive(active);
        toggle.OnToggled += async (_, _) => await action(toggle.GetActive());
        _panel.Append(toggle);
    }
}
