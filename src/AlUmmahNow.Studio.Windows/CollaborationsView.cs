using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Theme;
using AlUmmahNow.Contrast;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Collaborations;
using AlUmmahNow.Updates.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace AlUmmahNow.Studio.WindowsApp;

/// <summary>
/// Videos → Collaborations, as web Studio's: the invitations waiting for this channel, each with its preview, and the
/// videos it joined.
/// </summary>
internal sealed class CollaborationsView
{
    private const double PictureWidth = 240, PictureHeight = 135, CardWidth = 900;

    private readonly Localizer _l;
    private readonly CollaborationsViewModel _vm;
    private readonly Func<XamlRoot?> _root;
    private readonly string _webHost;
    private readonly Action<string> _open;
    private readonly Func<DateTimeOffset> _now;
    private readonly ToggleButton _invitations = new();
    private readonly ToggleButton _joined = new();
    private readonly Border _waiting = Count();
    private readonly Button _settings;
    private readonly TextBlock _notice = Ui.Text("");
    private readonly TextBlock _help;
    private readonly StackPanel _rows = new() { Spacing = 12 };
    private bool _pending;
    private CollaborationNotice? _said;

    /// <summary>Opens the analytics of a joined video, whose channel shares them.</summary>
    public Action<Collaboration> OpenAnalytics { get; init; } = _ => { };

    /// <summary>The channel has an Analytics page to open them on.</summary>
    public Func<bool> AnalyticsExist { get; init; } = () => false;

    /// <param name="open">Opens a page of the website.</param>
    public CollaborationsView(Localizer l, CollaborationsViewModel vm, Func<XamlRoot?> root, string webHost, Action<string> open, Func<DateTimeOffset>? now = null)
    {
        _l = l;
        _vm = vm;
        _root = root;
        _webHost = webHost;
        _open = open;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        AutomationProperties.SetAutomationId(Root, "Collaborations");

        var pills = Ui.Row();
        var words = Ui.Row();
        words.Children.Add(new TextBlock { Text = l["studio.collab.invitations"] });
        words.Children.Add(_waiting);
        _invitations.Content = words;
        _joined.Content = l["studio.collab.joined"];
        AutomationProperties.SetAutomationId(_invitations, "CollaborationInvitations");
        AutomationProperties.SetAutomationId(_joined, "CollaborationJoined");
        foreach (var (pill, joined) in new[] { (_invitations, false), (_joined, true) })
        {
            pill.CornerRadius = new CornerRadius(16);
            pill.Click += (_, _) =>
            {
                // Pressed again it would turn itself off
                pill.IsChecked = true;
                Ui.Observe(_vm.ShowAsync(joined), "show collaborations");
            };
            pills.Children.Add(pill);
        }

        _settings = Ui.Button(l["studio.tab.settings"], OpenSettingsAsync, name: l["studio.collab.settings.settingsTitle"], id: "CollaborationSettings");
        _settings.CornerRadius = new CornerRadius(16);
        pills.Children.Add(_settings);
        Root.Children.Add(pills);
        Root.Children.Add(_notice);
        _help = Ui.Text(l["studio.collab.invitationsHelp"], dim: true);
        Root.Children.Add(_help);
        Root.Children.Add(_rows);
        _vm.PropertyChanged += (_, _) => Redraw();
        Render();
    }

    public StackPanel Root { get; } = new() { Spacing = 12 };
    public CollaborationsViewModel Vm => _vm;

    /// <summary>The settings are open (CI frames).</summary>
    public CollaborationSettingsDialog? Settings { get; private set; }

    /// <summary>The preview is open (CI frames).</summary>
    public CollaborationPreviewDialog? Preview { get; private set; }

    /// <summary>A question is open (CI frames).</summary>
    public bool Asks { get; private set; }

    private FlowDirection Direction => _l.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    /// <summary>A number in the notifications' red.</summary>
    public static Border Count() => new()
    {
        Child = new TextBlock
        {
            FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.Bold, FlowDirection = FlowDirection.LeftToRight, HorizontalAlignment = HorizontalAlignment.Center,
            Foreground = LanternGlass.Brush(Microsoft.UI.Colors.White, HighContrastRole.HighlightText),
        },
        CornerRadius = new CornerRadius(9),
        MinWidth = 18,
        Padding = new Thickness(5, 0, 5, 1),
        Background = LanternGlass.Brush(global::Windows.UI.Color.FromArgb(255, 169, 29, 52), HighContrastRole.Highlight),
        VerticalAlignment = VerticalAlignment.Center,
        Visibility = Visibility.Collapsed,
    };

    public static void SetCount(Border badge, Localizer l, int count)
    {
        ((TextBlock)badge.Child).Text = l.Number(count);
        badge.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Redraw()
    {
        if (_pending) return;
        _pending = true;
        Root.DispatcherQueue.TryEnqueue(() =>
        {
            _pending = false;
            Render();
        });
    }

    private void Render()
    {
        _invitations.IsChecked = !_vm.Joined;
        _joined.IsChecked = _vm.Joined;
        SetCount(_waiting, _l, _vm.Waiting);
        AutomationProperties.SetName(_invitations, _vm.Waiting > 0 ? _l.Join(_l["studio.collab.invitations"], _l.Number(_vm.Waiting)) : _l["studio.collab.invitations"]);
        _settings.Visibility = _vm.ShowsSettings ? Visibility.Visible : Visibility.Collapsed;
        var notice = _vm.Notice is { } n ? CollaborationWords.Notice(_l, n) : null;
        Ui.Status(_notice, notice);
        _notice.Foreground = LanternGlass.Res(_vm.Notice?.IsError == true ? "StudioDangerBrush" : "StudioTextBrush");
        if (notice != null && _vm.Notice != _said) Ui.Announce(_invitations, notice);
        _said = _vm.Notice;
        _help.Visibility = !_vm.Joined && _vm.Rows.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        _rows.Children.Clear();
        if (_vm.Rows.Count == 0)
        {
            if (_vm.Phase == CollaboratorsPhase.Loading) _rows.Children.Add(Ui.Text(_l["studio.edit.loading"], dim: true));
            else if (_vm.Phase == CollaboratorsPhase.Failed)
            {
                _rows.Children.Add(Ui.Text(_l["studio.collab.loadFailed"]));
                _rows.Children.Add(Ui.Button(_l["studio.shell.retry"], () => _vm.LoadAsync(), id: "CollaborationsRetry"));
            }
            else
            {
                _rows.Children.Add(Ui.Heading(_l[_vm.Joined ? "studio.collab.noJoined" : "studio.collab.noInvitations"]));
                _rows.Children.Add(Ui.Text(_l[_vm.Joined ? "studio.collab.noJoinedHelp" : "studio.collab.noInvitationsHelp"], dim: true));
            }

            return;
        }

        foreach (var row in _vm.Rows) _rows.Children.Add(Card(row));
        if (!_vm.HasMore) return;
        var more = Ui.Button(_l["studio.collab.loadMore"], () => _vm.LoadMoreAsync(), id: "CollaborationsMore");
        more.IsEnabled = !_vm.LoadingMore;
        _rows.Children.Add(more);
    }

    private Grid Card(Collaboration row)
    {
        var line = CollaboratorsField.Columns(18, 0, 1);
        line.Children.Add(Picture(row));
        // The actions stay at the card's bottom, however short its text
        var text = new Grid { RowSpacing = 10 };
        text.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        text.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var says = new StackPanel { Spacing = 6 };
        var title = Ui.Clamp(Ui.Text(CollaborationWords.Title(_l, row), dim: row.Item == null), 3);
        title.FontSize = 16;
        title.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        says.Children.Add(title);
        says.Children.Add(From(_l, row));
        if (CollaborationWords.Premieres(_l, row, _now()) is { } premieres) says.Children.Add(Ui.Text(premieres, dim: true));
        if (CollaborationWords.Expires(_l, row, _now()) is { } expires)
        {
            var until = Ui.Row(6);
            until.Children.Add(new FontIcon { Glyph = "\uE823", FontSize = 13, Foreground = Ui.Brush("TextFillColorSecondaryBrush") });
            until.Children.Add(Ui.Text(expires, dim: true));
            says.Children.Add(until);
        }

        text.Children.Add(says);
        var actions = Ui.Row();
        actions.HorizontalAlignment = HorizontalAlignment.Right;
        if (row.CanAnswer) foreach (var button in Actions(row)) actions.Children.Add(button);
        else actions.Children.Add(Ui.Text(_l["studio.collab.ownerDecides"], dim: true));
        Grid.SetRow(actions, 1);
        text.Children.Add(actions);
        CollaboratorsField.Put(line, text, 1);

        // At the reading side, not in the middle, and never wider than a card reads well
        var place = new Grid();
        place.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10000, GridUnitType.Star), MaxWidth = CardWidth });
        place.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var card = LanternGlass.Card(line);
        AutomationProperties.SetAutomationId(card, "Collaboration-" + row.Id);
        place.Children.Add(card);
        return place;
    }

    /// <summary>The channel that sent it, with its picture.</summary>
    public static FrameworkElement From(Localizer l, Collaboration row)
    {
        var from = CollaboratorsField.Columns(8, 0, 1);
        var name = CollaborationWords.Name(l, row.OwnerChannel);
        if (name.Length > 0) from.Children.Add(CollaboratorsField.Picture(name, row.OwnerChannel.AvatarUrl, 28));
        var words = Ui.Text(CollaborationWords.From(l, row));
        words.VerticalAlignment = VerticalAlignment.Center;
        CollaboratorsField.Put(from, words, 1);
        return from;
    }

    private IEnumerable<Button> Actions(Collaboration row)
    {
        Button Act(string key, Func<Task> run, string id, bool accent = false, bool can = true)
        {
            var button = Ui.Button(_l[key], run, accent, name: _l.Join(_l[key], Localizer.Isolate(CollaborationWords.Title(_l, row))), id: id + "-" + row.Id);
            button.IsEnabled = _vm.BusyId == null && can;
            return button;
        }

        if (row.State == CollaborationState.Accepted)
        {
            if (row.OpensAnalytics && AnalyticsExist())
            {
                yield return Act("studio.collab.analytics", () =>
                {
                    OpenAnalytics(row);
                    return Task.CompletedTask;
                }, "CollaborationAnalytics");
            }

            yield return Act("studio.collab.leave", () => LeaveAsync(row), "CollaborationLeave");
            yield break;
        }

        yield return Act("studio.collab.decline", () => DeclineAsync(row), "CollaborationDecline");
        // A video that can't be shown can't be joined; the invitation may still be declined
        yield return Act("studio.collab.accept", () => _vm.AnswerAsync(row, CollaborationAnswer.Accept), "CollaborationAccept", accent: true, can: row.Item != null);
    }

    // The picture: an invitation's opens the preview, a joined video's its page on the website

    private FrameworkElement Picture(Collaboration row)
    {
        var box = new Grid { Width = PictureWidth, Height = PictureHeight, VerticalAlignment = VerticalAlignment.Top };
        box.Children.Add(Still(row.Item?.ThumbnailUrl));
        if (row.Item is not { } item) return box;
        var duration = Over(new TextBlock { FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold }, 4, new Thickness(6, 1, 6, 1));
        duration.HorizontalAlignment = HorizontalAlignment.Right;
        duration.VerticalAlignment = VerticalAlignment.Bottom;
        duration.Visibility = Visibility.Collapsed;
        box.Children.Add(duration);
        Ui.Observe(ShowDurationAsync(row, item, duration), "the length of an invitation's video");
        var title = Localizer.Isolate(CollaborationWords.Title(_l, row));
        if (row.State != CollaborationState.Waiting)
        {
            if (CollaborationWords.Address(_webHost, _l.Language, row) is not { } address) return box;
            var open = new Button { Content = box, Padding = new Thickness(0), BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(10), VerticalAlignment = VerticalAlignment.Top };
            AutomationProperties.SetName(open, title);
            AutomationProperties.SetAutomationId(open, "CollaborationOpen-" + row.Id);
            open.Click += (_, _) => _open(address);
            return open;
        }

        var words = Ui.Row(6);
        words.Children.Add(new FontIcon { Glyph = "\uE768", FontSize = 12 });
        words.Children.Add(new TextBlock { Text = _l["studio.collab.watchFirst"], FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        var watch = new Button
        {
            Content = words, CornerRadius = new CornerRadius(16), Margin = new Thickness(8), Padding = new Thickness(12, 5, 14, 6), BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom,
        };
        // On a picture, so dark in either theme
        foreach (var state in new[] { "", "PointerOver", "Pressed" })
        {
            watch.Resources["ButtonBackground" + state] = LanternGlass.Brush(global::Windows.UI.Color.FromArgb((byte)(state.Length == 0 ? 0xDC : 0xFF), 0x09, 0x15, 0x1E), HighContrastRole.Window);
            watch.Resources["ButtonForeground" + state] = LanternGlass.Brush(LanternGlass.OnNight, HighContrastRole.Text);
            watch.Resources["ButtonBorderBrush" + state] = LanternGlass.Brush(Microsoft.UI.Colors.Transparent, HighContrastRole.Text);
        }

        AutomationProperties.SetName(watch, _l.Join(_l["studio.collab.preview"], title));
        AutomationProperties.SetAutomationId(watch, "CollaborationPreview-" + row.Id);
        watch.Click += (_, _) => Ui.Observe(OpenPreviewAsync(row), "preview an invitation's video");
        box.Children.Add(watch);
        return box;
    }

    private static FrameworkElement Still(string? url)
    {
        var corners = new CornerRadius(10);
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri)) return LanternGlass.Picture(new BitmapImage(uri) { DecodePixelWidth = (int)(PictureWidth * 2) }, corners);
        return new Border
        {
            CornerRadius = corners,
            Background = LanternGlass.Brush(global::Windows.UI.Color.FromArgb(0xFF, 0x18, 0x44, 0x56), HighContrastRole.Window),
            Child = new FontIcon { Glyph = "\uE714", FontSize = 28, Foreground = LanternGlass.Brush(LanternGlass.Gold, HighContrastRole.Highlight) },
        };
    }

    /// <summary>Words on a picture: light on the night, whichever the theme.</summary>
    internal static Border Over(TextBlock text, double radius, Thickness padding)
    {
        text.Foreground = LanternGlass.Brush(LanternGlass.OnNight, HighContrastRole.Text);
        return new Border
        {
            Child = text, CornerRadius = new CornerRadius(radius), Padding = padding, Margin = new Thickness(8),
            BorderThickness = new Thickness(1), BorderBrush = LanternGlass.Brush(Microsoft.UI.Colors.Transparent, HighContrastRole.Text),
            Background = LanternGlass.Brush(global::Windows.UI.Color.FromArgb(0xD8, 0x09, 0x15, 0x1E), HighContrastRole.Window),
        };
    }

    /// <summary>The server may leave the length out of the list; the preview has it.</summary>
    private async Task ShowDurationAsync(Collaboration row, CollaborationItem item, Border label)
    {
        var seconds = item.Duration ?? (row.State == CollaborationState.Waiting ? (await _vm.PreviewAsync(row))?.Duration : null);
        if (seconds is not > 0) return;
        ((TextBlock)label.Child).Text = _l.Duration(seconds.Value);
        label.Visibility = Visibility.Visible;
    }

    private async Task OpenPreviewAsync(Collaboration row)
    {
        if (Preview != null || _root() is not { } root) return;
        var dialog = Preview = new CollaborationPreviewDialog(_l, _vm, row, _now, Root.DispatcherQueue);
        CollaborationPreviewDialog.Choice choice;
        try
        {
            choice = await dialog.ShowAsync(root);
        }
        finally
        {
            Preview = null;
        }

        // One dialog at a time: the question about declining comes once the preview is gone
        if (choice == CollaborationPreviewDialog.Choice.Accept) await _vm.AnswerAsync(row, CollaborationAnswer.Accept);
        else if (choice == CollaborationPreviewDialog.Choice.Decline) await DeclineAsync(row);
    }

    private async Task LeaveAsync(Collaboration row)
    {
        if (_root() is not { } root) return;
        Asks = true;
        var leave = await Confirm.AskAsync(root, Direction, _l["studio.collab.leaveTitle"],
            _l.Format("studio.collab.leaveBody", Localizer.Isolate(CollaborationWords.Title(_l, row)), Localizer.Isolate(CollaborationWords.Name(_l, row.OwnerChannel))),
            _l["studio.collab.leave"], _l["common.cancel"]);
        Asks = false;
        if (leave) await _vm.AnswerAsync(row, CollaborationAnswer.Withdraw);
    }

    /// <summary>Asks first, and may take no more invitations from the channel that sent it.</summary>
    private async Task DeclineAsync(Collaboration row)
    {
        var said = new StackPanel { Spacing = 2 };
        said.Children.Add(Ui.Text(_l["studio.collab.refuseChannel"]));
        said.Children.Add(Ui.Text(_l["studio.collab.refuseHelp"], dim: true));
        var refuse = new CheckBox { Content = said };
        AutomationProperties.SetName(refuse, _l["studio.collab.refuseChannel"]);
        AutomationProperties.SetAutomationId(refuse, "CollaborationRefuse");
        var body = new StackPanel { Spacing = 12 };
        body.Children.Add(Ui.Text(_l.Format("studio.collab.declineBody", Localizer.Isolate(CollaborationWords.Name(_l, row.OwnerChannel)))));
        body.Children.Add(refuse);
        var dialog = LanternGlass.Dialog(new ContentDialog
        {
            FlowDirection = Direction,
            Title = _l["studio.collab.declineTitle"],
            Content = body,
            PrimaryButtonText = _l["studio.collab.decline"],
            CloseButtonText = _l["common.cancel"],
        }, destructive: true);
        Asks = true;
        var decline = await DialogAvailability.ShowAsync(dialog, _root()) == ContentDialogResult.Primary;
        Asks = false;
        if (decline) await _vm.AnswerAsync(row, refuse.IsChecked == true ? CollaborationAnswer.DeclineAndRefuse : CollaborationAnswer.Decline);
    }

    public async Task OpenSettingsAsync()
    {
        if (Settings != null || _vm.ChannelId is not { } channelId || _root() is not { } root) return;
        var dialog = Settings = new CollaborationSettingsDialog(_l, new CollaborationSettingsViewModel(_vm.Api, channelId, _vm.ReportAuthRequired));
        try
        {
            Ui.Observe(dialog.LoadAsync(), "load the collaboration settings");
            await dialog.ShowAsync(root);
        }
        finally
        {
            Settings = null;
        }
    }

#if DEMO_HOOKS
    /// <summary>CI frames: the tab in one of <see cref="AlUmmahNow.Studio.Demo.CollaborationScenes"/>'s states.</summary>
    public async Task RunSceneAsync(string scene)
    {
        for (var i = 0; i < 100 && !_vm.IsVisible; i++) await Task.Delay(100);
        if (scene is AlUmmahNow.Studio.Demo.CollaborationScenes.Joined or AlUmmahNow.Studio.Demo.CollaborationScenes.Leave) await _vm.ShowAsync(joined: true);
        else await _vm.LoadAsync();
        await Task.Delay(300);
        switch (scene)
        {
            case AlUmmahNow.Studio.Demo.CollaborationScenes.Decline: Ui.Observe(DeclineAsync(_vm.Rows[0]), scene); break;
            case AlUmmahNow.Studio.Demo.CollaborationScenes.Leave: Ui.Observe(LeaveAsync(_vm.Rows[0]), scene); break;
            case AlUmmahNow.Studio.Demo.CollaborationScenes.Preview: Ui.Observe(OpenPreviewAsync(_vm.Rows[0]), scene); break;
            case AlUmmahNow.Studio.Demo.CollaborationScenes.PreviewWaits: Ui.Observe(OpenPreviewAsync(_vm.Rows[1]), scene); break;
            case AlUmmahNow.Studio.Demo.CollaborationScenes.Settings: Ui.Observe(OpenSettingsAsync(), scene); break;
        }
    }

    public bool SceneOk(string scene) => AlUmmahNow.Studio.Demo.CollaborationScenes.TabOk(_vm, scene) && scene switch
    {
        AlUmmahNow.Studio.Demo.CollaborationScenes.Decline or AlUmmahNow.Studio.Demo.CollaborationScenes.Leave => Asks,
        AlUmmahNow.Studio.Demo.CollaborationScenes.Preview => Preview?.IsReady == true,
        AlUmmahNow.Studio.Demo.CollaborationScenes.PreviewWaits => Preview?.IsWaiting == true,
        AlUmmahNow.Studio.Demo.CollaborationScenes.Settings => Settings?.IsReady == true,
        _ => true,
    };
#endif
}
