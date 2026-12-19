using AlUmmahNow.App.Theme;
using AlUmmahNow.App.I18n;
using AlUmmahNow.Studio.Encode;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Path = System.IO.Path;

namespace AlUmmahNow.Studio.WindowsApp;

internal static class Rows
{
    public static FrameworkElement Progress(string name, double fraction, string status)
    {
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(320) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis });
        var bar = new ProgressBar { Minimum = 0, Maximum = 1, Value = fraction, VerticalAlignment = VerticalAlignment.Center };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(bar, name);
        Grid.SetColumn(bar, 1);
        grid.Children.Add(bar);
        var text = new TextBlock { Text = status };
        Grid.SetColumn(text, 2);
        grid.Children.Add(text);
        return grid;
    }
}

/// <summary>Encode queue (Lantern Glass card): preset + add file, pause/resume, and jobs with progress and cancel.</summary>
internal sealed class EncodePage
{
    private readonly Localizer _l;
    private readonly EncodeQueue _encode;
    private readonly Func<Task<string?>> _pickMedia;
    private readonly Microsoft.UI.Dispatching.DispatcherQueue _queue;
    private readonly ComboBox _preset;
    private readonly Button _pauseResume;
    private readonly StackPanel _rows = new() { Spacing = 10 };
    private readonly TextBlock _empty;
    private int _dirty = 1;

    public EncodePage(Localizer l, EncodeQueue encode, Func<Task<string?>> pickMedia)
    {
        _l = l;
        _encode = encode;
        _pickMedia = pickMedia;
        _queue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();

        var body = new StackPanel { Spacing = 12 };
        var header = new Grid { ColumnSpacing = 12 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(new TextBlock
        {
            Text = l["studio.tab.encode"],
            Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"],
            VerticalAlignment = VerticalAlignment.Center,
        });
        _pauseResume = Ui.Button(l["studio.encode.pause"], TogglePause, id: "EncodePauseResume");
        _pauseResume.VerticalAlignment = VerticalAlignment.Center;
        _pauseResume.Visibility = Visibility.Collapsed;
        Grid.SetColumn(_pauseResume, 1);
        header.Children.Add(_pauseResume);
        body.Children.Add(header);

        var controls = new WrapRow();
        var presetLabel = new TextBlock { Text = l["studio.encode.preset"], VerticalAlignment = VerticalAlignment.Center };
        _preset = new ComboBox
        {
            ItemsSource = EncodePreset.All.Select(p => l["studio.preset." + p.Key]).ToList(),
            SelectedIndex = 0,
            MinWidth = 200,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_preset, l["studio.encode.preset"]);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(_preset, "EncodePreset");
        var addFile = Ui.Button(l["studio.encode.addFile"], () => PickAndAddAsync(), accent: true, id: "EncodeAddFile");
        addFile.VerticalAlignment = VerticalAlignment.Center;
        controls.Children.Add(presetLabel);
        controls.Children.Add(_preset);
        controls.Children.Add(addFile);
        body.Children.Add(controls);

        // Never an empty page: say so while nothing is encoding.
        _empty = new TextBlock { Text = l["studio.encode.empty"], Foreground = LanternGlass.Res("StudioMutedBrush") };
        body.Children.Add(_empty);
        body.Children.Add(_rows);
        Root = new StackPanel { Padding = new Thickness(16, 4, 16, 8) };
        Root.Children.Add(LanternGlass.Card(body));
        encode.Changed += (_, _) =>
        {
            if (Interlocked.Exchange(ref _dirty, 1) == 0) _queue.TryEnqueue(Tick);
        };
        Tick();
    }

    public StackPanel Root { get; }

    /// <summary>CI: whether the rendered job rows match the current encode queue and have completed layout.</summary>
    public bool IsSettled =>
        Volatile.Read(ref _dirty) == 0
        && _rows.Children.Count == _encode.Snapshot().Count
        && _rows.Children.OfType<FrameworkElement>().All(r => r.ActualHeight > 0);

    private EncodePreset SelectedPreset
    {
        get
        {
            var i = _preset.SelectedIndex;
            return i >= 0 && i < EncodePreset.All.Count ? EncodePreset.All[i] : EncodePreset.Lecture;
        }
    }

    private void TogglePause()
    {
        if (_encode.IsPaused) _encode.Resume();
        else _encode.Pause();
    }

    private async Task PickAndAddAsync()
    {
        if (await _pickMedia() is not { Length: > 0 } path) return;
        var preset = SelectedPreset;
        var output = _encode.NextOutputPath(path, preset);
        _encode.Add(new EncodeRequest(path, output, preset));
    }

    public void Tick()
    {
        if (Interlocked.Exchange(ref _dirty, 0) == 0) return;
        var jobs = _encode.Snapshot();
        var paused = _encode.IsPaused;
        var hasActiveOrQueued = jobs.Any(j => j.Status is EncodeStatus.Running or EncodeStatus.Queued);
        var pauseText = _l[paused ? "studio.encode.resume" : "studio.encode.pause"];
        _pauseResume.Content = pauseText;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_pauseResume, pauseText);
        _pauseResume.Visibility = hasActiveOrQueued || paused ? Visibility.Visible : Visibility.Collapsed;

        _rows.Children.Clear();
        _empty.Visibility = jobs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        for (var i = 0; i < jobs.Count; i++)
        {
            var job = jobs[i];
            var status = job.Status switch
            {
                EncodeStatus.Running => _l["studio.encode.running"],
                EncodeStatus.Completed => _l["studio.status.completed"],
                EncodeStatus.Failed => _l["studio.status.failed"],
                EncodeStatus.Canceled => _l["studio.encode.canceled"],
                _ => _l[paused ? "studio.status.paused" : _encode.IsHeld ? "studio.phase.held" : "studio.status.queued"],
            };
            var fileName = Path.GetFileName(job.Request.Source);
            var name = _l.JoinFileName(fileName, _l["studio.preset." + job.Request.Preset.Key]);
            var encoder = job.UsedEncoder is { } e ? _l[e.Kind == EncoderKind.Hardware ? "studio.encode.hardware" : "studio.encode.software"] : null;
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(Tile.Film(80, 45));
            var text = new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = name, TextReadingOrder = TextReadingOrder.UseFlowDirection, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            var bar = new ProgressBar { Minimum = 0, Maximum = 1, Value = job.Progress };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(bar, name);
            text.Children.Add(bar);
            var pace = job.Status != EncodeStatus.Running ? null
                : _l.Join(_l.Percent(job.Progress), job.Remaining is { } left ? _l.Format("studio.encode.remaining", _l.Duration(Math.Ceiling(left.TotalSeconds))) : null);
            text.Children.Add(new TextBlock { Text = _l.Join(status, pace, encoder), FontSize = 12, Foreground = LanternGlass.Res("StudioMutedBrush") });
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            if (job.Status is EncodeStatus.Running or EncodeStatus.Queued)
            {
                var target = job;
                var cancelName = _l.Format("studio.encode.cancelJob", fileName);
                var cancel = Ui.Button(
                    _l["common.cancel"],
                    () =>
                    {
                        if (target.Status == EncodeStatus.Running) _encode.CancelCurrent();
                        else _encode.Cancel(target);
                    },
                    name: cancelName,
                    id: "EncodeCancel-" + i);
                cancel.VerticalAlignment = VerticalAlignment.Center;
                ToolTipService.SetToolTip(cancel, cancelName);
                Grid.SetColumn(cancel, 2);
                row.Children.Add(cancel);
            }

            _rows.Children.Add(row);
        }
    }
}

/// <summary>A video file's tile: night blue with a gold film glyph.</summary>
internal static class Tile
{
    public static Border Film(double width, double height) => new()
    {
        Width = width,
        Height = height,
        CornerRadius = new CornerRadius(8),
        VerticalAlignment = VerticalAlignment.Center,
        Background = LanternGlass.Film(),
        BorderThickness = new Thickness(1),
        BorderBrush = LanternGlass.Brush(Microsoft.UI.Colors.Transparent, HighContrastRole.Text),
        BackgroundSizing = BackgroundSizing.OuterBorderEdge,
        Child = new FontIcon { Glyph = "\uE8B2", FontSize = height * 0.4, Foreground = LanternGlass.Brush(LanternGlass.Gold, HighContrastRole.Highlight) },
    };
}
