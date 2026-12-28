using AlUmmahNow.App.Theme;
using AlUmmahNow.App.I18n;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.Contrast;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.Updates.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace AlUmmahNow.Notifications;

internal sealed class NotificationsView
{
    private readonly NotificationsSession _notifications;
    private readonly Localizer _l;
    private readonly Action<NotificationEntry> _open;
    private readonly Flyout _flyout = new() { Placement = FlyoutPlacementMode.Bottom };
    private readonly StackPanel _panel = new() { Width = 320, Spacing = 8 };
    private readonly TextBlock _badgeText = new() { FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.Bold, FlowDirection = FlowDirection.LeftToRight };
    private readonly Border _badge;
    private bool _flyoutOpened;

    public Button Button { get; }

    public NotificationsView(Button button, NotificationsSession notifications, Localizer localizer, Action<NotificationEntry> open)
    {
        Button = button;
        _notifications = notifications;
        _l = localizer;
        _open = open;
        _badgeText.Foreground = SystemBrushes.Brush(Microsoft.UI.Colors.White, HighContrastRole.HighlightText);
        _badge = new Border
        {
            Child = _badgeText,
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(5, 0, 5, 0),
            Background = SystemBrushes.Brush(global::Windows.UI.Color.FromArgb(255, 169, 29, 52), HighContrastRole.Highlight),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var face = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        face.Children.Add(new FontIcon { Glyph = "\uEA8F", FontSize = 16 });
        face.Children.Add(_badge);
        Button.Content = face;
        Button.Flyout = _flyout;
        AutomationProperties.SetAutomationId(Button, "NotificationsBell");
        ShowLoading();
        _flyout.Content = _panel;
        // Give WinUI measurable content before it places the presenter. An empty
        // presenter can be dismissed before Opened, so start loading in Opening.
        _flyout.Opening += (_, _) =>
        {
            ShowLoading();
            CrashLog.Observe(notifications.OpenAsync(), "open notifications");
        };
        _flyout.Opened += (_, _) => _flyoutOpened = true;
        _flyout.Closed += (_, _) =>
        {
            _flyoutOpened = false;
            notifications.Close();
        };
        notifications.Changed += Render;
        Render();
    }

    public bool CanShow => Button is { IsLoaded: true, ActualWidth: > 0, Visibility: Visibility.Visible, XamlRoot: not null };

    /// <summary>Opens the panel for a review picture. It opens at once: a picture taken during its fade is see-through.</summary>
    public void Show()
    {
        if (!CanShow) return;
        _flyout.AreOpenCloseAnimationsEnabled = false;
        ShowLoading();
        _flyout.ShowAt(Button);
    }

    public void Close() => _flyout.Hide();

    public bool IsInboxLoaded => _flyoutOpened && _panel.ActualHeight > 0 && _notifications.Inbox?.State == LoadState.Content;
    public string CaptureState => $"anchor={CanShow},opened={_flyoutOpened},height={(int)Math.Round(_panel.ActualHeight)},inbox={_notifications.Inbox?.State}";

    private void ShowLoading()
    {
        _panel.Children.Clear();
        _panel.Children.Add(Heading(_l["notifications.title"]));
        _panel.Children.Add(Label(_l["notifications.loading"]));
    }

    private void Render()
    {
        var inbox = _notifications.Inbox;
        _panel.FlowDirection = _l.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        Button.Visibility = inbox?.IsAvailable == true ? Visibility.Visible : Visibility.Collapsed;
        if (inbox?.IsAvailable != true)
        {
            _flyout.Hide();
            ShowLoading();
            return;
        }

        _badgeText.Text = inbox.BadgeText;
        _badge.Visibility = inbox.HasBadge ? Visibility.Visible : Visibility.Collapsed;
        AutomationProperties.SetName(Button, inbox.BellLabel);
        ToolTipService.SetToolTip(Button, _l["notifications.title"]);
        if (!_notifications.IsOpen) return;

        _panel.Children.Clear();
        _panel.Children.Add(Heading(_l["notifications.title"]));
        if (inbox.State != LoadState.Content)
        {
            var key = inbox.State switch
            {
                LoadState.Loading => "notifications.loading",
                LoadState.Empty => "notifications.empty",
                _ => "notifications.error",
            };
            _panel.Children.Add(Label(_l[key]));
            if (inbox.State == LoadState.Error) AddAction(_l["action.retry"], _notifications.OpenAsync);
        }
        else
        {
            if (inbox.HasUnread) AddAction(_l["notifications.markAllRead"], _notifications.MarkAllReadAsync);
            var list = new StackPanel { Spacing = 4 };
            var scroll = ScrollRoom.List(new ScrollViewer { Content = list, MaxHeight = 320, HorizontalScrollMode = ScrollMode.Disabled });
            _panel.Children.Add(scroll);
            foreach (var item in inbox.Items)
            {
                var row = new Grid { ColumnSpacing = 8 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(7) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var title = Label(inbox.TitleFor(item));
                if (item.IsUnread)
                {
                    title.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
                    var dot = new TextBlock { Text = "●", FontSize = 8, Margin = new Thickness(0, 3, 0, 0) };
                    AutomationProperties.SetAccessibilityView(dot, AccessibilityView.Raw);
                    row.Children.Add(dot);
                }
                Grid.SetColumn(title, 1);
                row.Children.Add(title);
                var accessibleName = inbox.AccessibleTitleFor(item);
                if (item.ActionUrl is not { Length: > 0 })
                {
                    AutomationProperties.SetName(title, accessibleName);
                    list.Children.Add(row);
                    continue;
                }
                var button = new Button
                {
                    Content = row,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch,
                };
                AutomationProperties.SetName(button, accessibleName);
                button.Click += (_, _) =>
                {
                    CrashLog.Observe(_notifications.MarkReadAsync(item), "mark notification read");
                    _flyout.Hide();
                    _open(item);
                };
                list.Children.Add(button);
            }
        }

        if (inbox.IsQuietHoursEnabled && inbox.State is LoadState.Content or LoadState.Empty)
        {
            _panel.Children.Add(Heading(_l["notifications.quietHours"]));
            _panel.Children.Add(Label(inbox.QuietWindowLabel));
            AddToggle(_l["notifications.quietDaily"], inbox.QuietHours.Enabled, _notifications.SetDailyQuietAsync);
            if (inbox.IsPrayerQuietVisible)
                AddToggle(_l["notifications.quietPrayer"], inbox.QuietHours.PrayerQuietEnabled, _notifications.SetPrayerQuietAsync);
        }

        if (inbox.CollaborationNotices is { } notices && inbox.State is LoadState.Content or LoadState.Empty)
        {
            AddToggle(_l["notifications.collaborations"], notices, _notifications.SetCollaborationNoticesAsync);
            _panel.Children.Add(Label(_l["notifications.collaborationsHelp"]));
        }
    }

    private static TextBlock Label(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };
    private static TextBlock Heading(string text) => new() { Text = text, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };

    private void AddAction(string label, Func<Task> action)
    {
        var button = new Button { Content = label };
        button.Click += (_, _) => CrashLog.Observe(action(), "run inbox action");
        _panel.Children.Add(button);
    }

    private void AddToggle(string label, bool active, Func<bool, Task> action)
    {
        var toggle = new CheckBox { Content = label, IsChecked = active };
        toggle.Checked += (_, _) => CrashLog.Observe(action(true), "turn a notification setting on");
        toggle.Unchecked += (_, _) => CrashLog.Observe(action(false), "turn a notification setting off");
        _panel.Children.Add(toggle);
    }
}
