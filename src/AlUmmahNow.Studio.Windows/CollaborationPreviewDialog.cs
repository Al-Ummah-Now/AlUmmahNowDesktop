using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Theme;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Collaborations;
using AlUmmahNow.Updates.Views;
using AlUmmahNow.Windows;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace AlUmmahNow.Studio.WindowsApp;

/// <summary>
/// Watching the video of an invitation before answering it. It plays here for this channel's team only: nothing copies or
/// shares its address.
/// </summary>
internal sealed class CollaborationPreviewDialog
{
    private const double StageWidth = 640, StageHeight = 360;

    internal enum Choice { None, Accept, Decline }

    private readonly Localizer _l;
    private readonly CollaborationPreviewViewModel _vm;
    private readonly WindowsMediaPlayer _player;
    private readonly ContentDialog _dialog;
    private readonly MediaPlayerElement _picture;
    // Over the picture until there is one. The picture itself is always drawn: a video surface that began unseen can stay black.
    private readonly Border _cover = new() { Background = LanternGlass.Brush(Microsoft.UI.Colors.Black, HighContrastRole.Window) };
    private readonly TextBlock _caption = new() { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, FontSize = 16 };
    private readonly Border _said;
    private readonly TextBlock _state = new() { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
    private readonly Button _again;
    private readonly FontIcon _toggleIcon = new() { FontSize = 14 };
    private readonly Button _toggle;
    private readonly Slider _seek = new() { Minimum = 0, VerticalAlignment = VerticalAlignment.Center, IsThumbToolTipEnabled = false, FlowDirection = FlowDirection.LeftToRight };
    private readonly TextBlock _clock = new() { VerticalAlignment = VerticalAlignment.Center, FlowDirection = FlowDirection.LeftToRight };
    private readonly ComboBox _captions = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Grid _controls;
    private bool _syncing;

    public CollaborationPreviewDialog(Localizer l, CollaborationsViewModel list, Collaboration row, Func<DateTimeOffset> now, DispatcherQueue ui)
    {
        _l = l;
        _player = new WindowsMediaPlayer(ui);
        _vm = new CollaborationPreviewViewModel(list, row, _player);

        var body = new StackPanel { Spacing = 12, Width = StageWidth };
        var stage = new Grid { Height = StageHeight, Background = LanternGlass.Brush(Microsoft.UI.Colors.Black, HighContrastRole.Window), CornerRadius = new CornerRadius(10) };
        _picture = _player.CreateSurface(() => { });
        stage.Children.Add(_picture);
        stage.Children.Add(_cover);
        _said = CollaborationsView.Over(_caption, 6, new Thickness(10, 4, 10, 5));
        _said.Margin = new Thickness(24, 0, 24, 14);
        _said.HorizontalAlignment = HorizontalAlignment.Center;
        _said.VerticalAlignment = VerticalAlignment.Bottom;
        stage.Children.Add(_said);
        var wait = new StackPanel { Spacing = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(24, 0, 24, 0) };
        _state.Foreground = LanternGlass.Brush(Microsoft.UI.Colors.White, HighContrastRole.Text);
        AutomationProperties.SetLiveSetting(_state, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        AutomationProperties.SetAutomationId(_state, "PreviewState");
        wait.Children.Add(_state);
        _again = Ui.Button(l["studio.shell.retry"], () => _vm.LoadAsync(), id: "PreviewRetry");
        _again.HorizontalAlignment = HorizontalAlignment.Center;
        // The stage is black in either theme, and the button on it as in the dark one
        _again.RequestedTheme = ElementTheme.Dark;
        wait.Children.Add(_again);
        stage.Children.Add(wait);
        body.Children.Add(stage);

        _controls = CollaboratorsField.Columns(10, 0, 1, 0, 0);
        _toggle = new Button { Content = _toggleIcon, Width = 40, Height = 34, Padding = new Thickness(0) };
        _toggle.Click += (_, _) => _vm.Toggle();
        AutomationProperties.SetAutomationId(_toggle, "PreviewPlay");
        _controls.Children.Add(_toggle);
        AutomationProperties.SetName(_seek, l["player.progress"]);
        _seek.ValueChanged += (_, e) =>
        {
            if (!_syncing) _vm.Seek(e.NewValue);
        };
        CollaboratorsField.Put(_controls, _seek, 1);
        CollaboratorsField.Put(_controls, _clock, 2);
        AutomationProperties.SetName(_captions, l["player.subtitles"]);
        AutomationProperties.SetAutomationId(_captions, "PreviewSubtitles");
        _captions.SelectionChanged += (_, _) =>
        {
            var at = _captions.SelectedIndex - 1;
            if (!_syncing) Ui.Observe(_vm.ChooseAsync(at >= 0 && at < _vm.Captions.Count ? _vm.Captions[at] : null), "choose a preview's subtitles");
        };
        CollaboratorsField.Put(_controls, _captions, 3);
        body.Children.Add(_controls);

        var title = Ui.Clamp(Ui.Text(CollaborationWords.Title(l, row)), 3);
        title.FontSize = 18;
        title.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        body.Children.Add(title);
        body.Children.Add(CollaborationsView.From(l, row));
        if (CollaborationWords.Premieres(l, row, now()) is { } premieres) body.Children.Add(Ui.Text(premieres, dim: true));
        body.Children.Add(Ui.Text(l["studio.collab.invitationsHelp"], dim: true));

        _dialog = LanternGlass.Dialog(new ContentDialog
        {
            FlowDirection = l.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
            Title = l["studio.collab.preview"],
            Content = ScrollRoom.Dialog(body, 620),
            PrimaryButtonText = row.CanAnswer ? l["studio.collab.accept"] : "",
            SecondaryButtonText = row.CanAnswer ? l["studio.collab.decline"] : "",
            CloseButtonText = l["common.close"],
        }, destructive: false);
        _dialog.Resources["ContentDialogMaxWidth"] = StageWidth + 60;
        _dialog.Resources["ContentDialogMaxHeight"] = 860.0;
        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(CollaborationPreviewViewModel.Captions)) FillCaptions();
            Render();
        };
        FillCaptions();
        Render();
    }

    /// <summary>The video plays (CI frames).</summary>
    public bool IsReady => _vm.Phase == PreviewPhase.Ready && _player.HasSurface && _player.Position >= 2;

    /// <summary>It says that the video is not ready to watch (CI frames).</summary>
    public bool IsWaiting => _vm.Phase == PreviewPhase.NotReady;

    public async Task<Choice> ShowAsync(XamlRoot root)
    {
        try
        {
            Ui.Observe(_vm.LoadAsync(), "load a preview");
            return await DialogAvailability.ShowAsync(_dialog, root) switch
            {
                ContentDialogResult.Primary => Choice.Accept,
                ContentDialogResult.Secondary => Choice.Decline,
                _ => Choice.None,
            };
        }
        finally
        {
            _vm.Dispose();
        }
    }

    private void FillCaptions()
    {
        _syncing = true;
        _captions.ItemsSource = _vm.Captions.Select(c => c.Label.For(_l.Language)).Prepend(_l.Join(_l["player.subtitles"], _l["player.subtitles.off"])).ToList();
        _syncing = false;
    }

    private void Render()
    {
        _syncing = true;
        var ready = _vm.Phase == PreviewPhase.Ready;
        _cover.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
        _controls.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        Ui.Status(_state, _vm.Phase switch
        {
            PreviewPhase.Loading => _l["player.starting"],
            PreviewPhase.NotReady => _l["studio.collab.notReady"],
            PreviewPhase.Failed => _l["player.error"],
            _ => null,
        });
        _again.Visibility = _vm.Phase is PreviewPhase.Failed or PreviewPhase.NotReady ? Visibility.Visible : Visibility.Collapsed;
        _caption.Text = _vm.CaptionText ?? "";
        _said.Visibility = _caption.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        _toggleIcon.Glyph = _vm.IsPlaying ? "\uE769" : "\uE768";
        var action = _l[_vm.IsPlaying ? "player.pause" : "player.play"];
        AutomationProperties.SetName(_toggle, action);
        ToolTipService.SetToolTip(_toggle, action);
        _seek.Maximum = Math.Max(1, _vm.Duration);
        _seek.Value = _vm.Position;
        _clock.Text = _l.PlayerClock(_vm.Position, _vm.Duration);
        _captions.Visibility = _vm.Captions.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var chosen = _vm.Caption is { } caption ? _vm.Captions.ToList().IndexOf(caption) + 1 : 0;
        if (_captions.SelectedIndex != chosen) _captions.SelectedIndex = chosen;
        _syncing = false;
    }
}
