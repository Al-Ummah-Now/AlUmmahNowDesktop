using AlUmmahNow.App.Theme;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Timeline;
using AlUmmahNow.Studio.Upload;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Path = System.IO.Path;

namespace AlUmmahNow.Studio.WindowsApp;

/// <summary>
/// The editor (E19 19.5): add videos, cut them on one video track, export an MP4 with MediaComposition and queue it
/// for upload. The timeline is drawn with time running left to right in both languages (only the toolbars, labels and
/// clip list follow Arabic's direction); the clip list under it gives the same clips to the keyboard
/// and to screen readers. Lantern Glass: the project, tools and lanes in one card with a gold playhead, and the
/// clips in a card under it. The lanes keep the first Timeline picture's look (TrackLanes): a labelled Video lane of
/// clip blocks and an Audio lane with each clip's real waveform.
/// </summary>
internal sealed class TimelinePage
{
    private static readonly IReadOnlyList<Lane> Lanes = TrackLanes.Layout();
    private readonly WaveformCache _waves = new(new TranscoderAudioPeaks());
    private readonly Localizer _l;
    private readonly EditorViewModel _vm;
    private readonly UploadsViewModel _uploads;
    private readonly Func<Task<IReadOnlyList<string>>> _pickVideos;
    private readonly Func<Task<string?>> _pickProject;
    private readonly Func<string, string, string, Task<string?>> _pickSave;
    private readonly Canvas _canvas;
    private readonly ListView _clips = new() { SelectionMode = ListViewSelectionMode.Single, MaxHeight = 260 };
    private readonly TextBlock _empty;
    private readonly TextBlock _position;
    private readonly InfoBar _error = Ui.Bar(InfoBarSeverity.Error);
    private readonly StackPanel _exportRow = Ui.Row();
    private readonly ProgressBar _progress = new() { Minimum = 0, Maximum = 1, Width = 360, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _progressText = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel _doneRow = Ui.Row();
    private readonly TextBlock _done = new() { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly Dictionary<string, Button> _buttons = new();
    private double _dragStart;
    private string? _dragged;
    private bool _rendering;

    public TimelinePage(Localizer l, EditorViewModel vm, UploadsViewModel uploads, Func<Task<IReadOnlyList<string>>> pickVideos, Func<Task<string?>> pickProject, Func<string, string, string, Task<string?>> pickSave)
    {
        _l = l;
        _vm = vm;
        _uploads = uploads;
        _pickVideos = pickVideos;
        _pickProject = pickProject;
        _pickSave = pickSave;

        var project = new Grid { ColumnSpacing = 8 };
        project.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        project.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var title = new TextBlock { Text = l["studio.editor.timeline"], Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] };
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level2);
        title.VerticalAlignment = VerticalAlignment.Center;
        project.Children.Add(title);
        var projectButtons = Ui.Row();
        projectButtons.Children.Add(Icon("undo", Symbol.Undo, l["studio.editor.undo"], _vm.Undo));
        projectButtons.Children.Add(Icon("redo", Symbol.Redo, l["studio.editor.redo"], _vm.Redo));
        projectButtons.Children.Add(Add("new", Ui.Button(l["studio.editor.new"], _vm.New)));
        projectButtons.Children.Add(Add("open", Ui.Button(l["studio.editor.open"], () => _ = OpenAsync())));
        projectButtons.Children.Add(Add("save", Ui.Button(l["studio.editor.save"], () => _ = SaveAsync())));
        projectButtons.Children.Add(Add("export", Ui.Button(l["studio.editor.export"], () => _ = ExportAsync())));
        projectButtons.Children.Add(Add("add", Ui.Button(l["studio.editor.addVideos"], () => _ = AddVideosAsync(), accent: true, name: "EditorAddVideos")));
        Grid.SetColumn(projectButtons, 1);
        project.Children.Add(projectButtons);

        var tools = Ui.Row();
        tools.Children.Add(Add("split", Ui.Button(l["studio.editor.split"], () => _vm.Split())));
        tools.Children.Add(Add("trimStart", Ui.Button(l["studio.editor.trimStart"], () => _vm.TrimStartToPlayhead())));
        tools.Children.Add(Add("trimEnd", Ui.Button(l["studio.editor.trimEnd"], () => _vm.TrimEndToPlayhead())));
        tools.Children.Add(Add("join", Ui.Button(l["studio.editor.join"], () => _vm.JoinWithNext())));
        tools.Children.Add(Add("earlier", Ui.Button(l["studio.editor.moveEarlier"], () => _vm.MoveBy(-1))));
        tools.Children.Add(Add("later", Ui.Button(l["studio.editor.moveLater"], () => _vm.MoveBy(1))));
        tools.Children.Add(Add("delete", Ui.Button(l["studio.editor.delete"], () => _vm.Delete())));

        _position = Ui.Text("", dim: true);

        _exportRow.Children.Add(_progress);
        _exportRow.Children.Add(_progressText);
        _exportRow.Children.Add(Ui.Button(l["studio.editor.cancelExport"], _vm.CancelExport));
        _exportRow.Visibility = Visibility.Collapsed;
        _doneRow.Children.Add(_done);
        _doneRow.Children.Add(Ui.Button(l["studio.editor.upload"], QueueUpload, accent: true));
        _doneRow.Visibility = Visibility.Collapsed;

        // Time runs left to right in both languages, so the canvas is never mirrored by the page's RTL flow.
        _canvas = new Canvas
        {
            Height = Math.Ceiling(TrackLanes.Height(Lanes)),
            FlowDirection = FlowDirection.LeftToRight,
            Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
            IsTabStop = true,
            UseSystemFocusVisuals = true,
        };
        AutomationProperties.SetName(_canvas, l["studio.editor.timeline"]);
        // The label column at the page's start side, the lanes beside it.
        var frame = new Grid { ColumnSpacing = 8 };
        frame.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(TrackLanes.LabelWidth) });
        frame.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        frame.Children.Add(LaneNames());
        Grid.SetColumn(_canvas, 1);
        frame.Children.Add(_canvas);
        // A clip's waveform arrives once its file is read.
        _waves.Ready += _ => _canvas.DispatcherQueue.TryEnqueue(Draw);
        _canvas.SizeChanged += (_, _) => Draw();
        _canvas.PointerPressed += OnPressed;
        _canvas.PointerReleased += OnReleased;
        _canvas.KeyDown += OnKey;
        _canvas.ActualThemeChanged += (_, _) => Draw();

        _empty = Ui.Text(l["studio.editor.empty"], dim: true);
        _clips.SelectionChanged += (_, _) =>
        {
            if (_rendering || _clips.SelectedIndex < 0) return;
            if (_vm.Clips.ElementAtOrDefault(_clips.SelectedIndex) is not { } clip) return;
            _vm.Seek(clip.TimelineStartMs);
            _vm.Select(clip.ClipId);
        };
        AutomationProperties.SetName(_clips, l["studio.editor.clips"]);

        _position.Foreground = LanternGlass.Res("StudioLinkBrush");
        var body = new StackPanel { Spacing = 12 };
        body.Children.Add(project);
        body.Children.Add(tools);
        body.Children.Add(_position);
        body.Children.Add(_error);
        body.Children.Add(_exportRow);
        body.Children.Add(_doneRow);
        body.Children.Add(frame);
        body.Children.Add(_empty);
        body.Children.Add(Ui.Text(l["studio.editor.hint"], dim: true));
        var clipsTitle = new TextBlock { Text = l["studio.editor.clips"], Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] };
        AutomationProperties.SetHeadingLevel(clipsTitle, AutomationHeadingLevel.Level2);
        var clipsBody = new StackPanel { Spacing = 10 };
        clipsBody.Children.Add(clipsTitle);
        clipsBody.Children.Add(_clips);
        var page = new StackPanel { Spacing = 18, Padding = new Thickness(24, 16, 24, 24) };
        page.Children.Add(LanternGlass.Card(body));
        page.Children.Add(LanternGlass.Card(clipsBody));
        Root = new ScrollViewer { Content = page };

        var undo = new KeyboardAccelerator { Key = global::Windows.System.VirtualKey.Z, Modifiers = global::Windows.System.VirtualKeyModifiers.Control };
        undo.Invoked += (_, e) => { _vm.Undo(); e.Handled = true; };
        var redo = new KeyboardAccelerator { Key = global::Windows.System.VirtualKey.Y, Modifiers = global::Windows.System.VirtualKeyModifiers.Control };
        redo.Invoked += (_, e) => { _vm.Redo(); e.Handled = true; };
        page.KeyboardAccelerators.Add(undo);
        page.KeyboardAccelerators.Add(redo);

        _vm.PropertyChanged += (_, _) => Render();
        Render();
    }

    public ScrollViewer Root { get; }

    /// <summary>An icon and a name for each lane, level with it, as in the first Timeline picture.</summary>
    private StackPanel LaneNames()
    {
        var names = new StackPanel();
        var y = 0.0;
        foreach (var lane in Lanes)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Height = lane.Height, Margin = new Thickness(0, lane.Top - y, 0, 0) };
            var icon = new SymbolIcon(lane.Kind == LaneKind.Video ? Symbol.Video : Symbol.Audio) { VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(icon);
            row.Children.Add(new TextBlock { Text = _l[lane.Kind == LaneKind.Video ? "studio.timeline.video" : "studio.timeline.audio"], FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            names.Children.Add(row);
            y = lane.Bottom;
        }

        return names;
    }

    /// <summary>CI scene: two videos, the first split in the middle and its second half selected.</summary>
    public async Task RunSceneAsync(IReadOnlyList<string> files)
    {
        await _vm.AddVideosAsync(files);
        if (_vm.Clips.FirstOrDefault() is { } first)
        {
            _vm.ClickAt(first.TimelineStartMs + (first.TimelineDurationMs / 2));
            _vm.Split();
            _vm.ClickAt(_vm.PlayheadMs + 400);
        }
    }

    private Button Add(string name, Button button)
    {
        _buttons[name] = button;
        return button;
    }

    private Button Icon(string name, Symbol symbol, string label, Action click)
    {
        var b = new Button { Content = new SymbolIcon(symbol) };
        AutomationProperties.SetName(b, label);
        ToolTipService.SetToolTip(b, label);
        b.Click += (_, _) => click();
        return Add(name, b);
    }

    private void Render()
    {
        _rendering = true;
        try
        {
            var clips = _vm.Clips;
            var busy = _vm.IsBusy || _vm.IsExporting;
            _buttons["split"].IsEnabled = !busy && _vm.CanSplit;
            _buttons["trimStart"].IsEnabled = !busy && _vm.CanTrimStart;
            _buttons["trimEnd"].IsEnabled = !busy && _vm.CanTrimEnd;
            _buttons["join"].IsEnabled = !busy && _vm.CanJoin;
            var index = _vm.Target is { } t ? clips.ToList().FindIndex(c => c.ClipId == t.ClipId) : -1;
            _buttons["earlier"].IsEnabled = !busy && index > 0;
            _buttons["later"].IsEnabled = !busy && index >= 0 && index < clips.Count - 1;
            _buttons["delete"].IsEnabled = !busy && _vm.Target != null;
            _buttons["undo"].IsEnabled = !busy && _vm.CanUndo;
            _buttons["redo"].IsEnabled = !busy && _vm.CanRedo;
            _buttons["export"].IsEnabled = _vm.CanExport;
            _buttons["save"].IsEnabled = !busy && clips.Count > 0;
            _buttons["add"].IsEnabled = !busy;
            _buttons["open"].IsEnabled = !busy;
            _buttons["new"].IsEnabled = !busy && (clips.Count > 0 || _vm.CanUndo);

            _empty.Visibility = clips.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            _position.Text = _l.Join(
                _l.Format("studio.editor.playhead", Localizer.IsolateLtr(Time(_vm.PlayheadMs))),
                _l.Format("studio.editor.length", Localizer.IsolateLtr(Time(_vm.Timeline.DurationMs))));
            Ui.Show(_error, _vm.ErrorKey is { } key ? (_vm.ErrorDetail is { } d ? _l.Format(key, Localizer.Isolate(d)) : _l[key]) : null);
            _exportRow.Visibility = _vm.IsExporting ? Visibility.Visible : Visibility.Collapsed;
            _progress.Value = _vm.ExportProgress;
            _progressText.Text = _l.Format("studio.editor.exporting", _l.Number((long)Math.Round(_vm.ExportProgress * 100)));
            _doneRow.Visibility = _vm.ExportedPath != null && !_vm.IsExporting ? Visibility.Visible : Visibility.Collapsed;
            if (_vm.ExportedPath is { } exported) _done.Text = _l.Format("studio.editor.exported", Localizer.Isolate(Path.GetFileName(exported)));

            _clips.Items.Clear();
            foreach (var c in clips)
            {
                var text = _l.LineStart + _l.Format("studio.editor.clip", Localizer.Isolate(Name(c)), Localizer.IsolateLtr(Time(c.TimelineStartMs)), Localizer.IsolateLtr(Time(EditorViewModel.End(c))));
                _clips.Items.Add(new TextBlock { Text = text });
            }

            _clips.SelectedIndex = _vm.Selected is { } s ? clips.ToList().FindIndex(c => c.ClipId == s.ClipId) : -1;
        }
        finally
        {
            _rendering = false;
        }

        Draw();
    }

    private TimelineViewport Viewport() => TimelineViewport.Fit(_vm.Timeline.DurationMs, Math.Max(1, _canvas.ActualWidth), EditorTime.TimeIsRtl);

    private void Draw()
    {
        _canvas.Children.Clear();
        if (_canvas.ActualWidth <= 0) return;
        var v = Viewport();
        var dim = Ui.Brush("TextFillColorSecondaryBrush");
        var duration = Math.Max(1000, _vm.Timeline.DurationMs);
        var step = duration > 120_000 ? 10_000 : duration > 30_000 ? 5_000 : 1_000;
        for (long ms = 0; ms <= duration; ms += step)
        {
            var x = v.ToX(ms);
            var major = ms % (step * 5) == 0;
            var length = major ? TimelineRuler.Tick + 4 : TimelineRuler.Tick;
            var tick = new Rectangle { Width = 1, Height = length, Fill = dim };
            Canvas.SetLeft(tick, x);
            Canvas.SetTop(tick, TimelineRuler.Height - length);
            _canvas.Children.Add(tick);
            if (major)
            {
                var label = new TextBlock { Text = Time(ms), FontSize = 11, Foreground = dim };
                label.Measure(new global::Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
                Place(label, TimelineRuler.LabelLeft(x, label.DesiredSize.Width, v.Width), 2, alignEnd: false);
            }
        }

        // Lantern Glass clips: a deep teal gradient with a gold edge, the clip's sound an amber block under it with its
        // own waveform; the selected clip glows.
        var video = TrackLanes.Of(Lanes, LaneKind.Video);
        var audio = TrackLanes.Of(Lanes, LaneKind.Audio);
        var fill = LanternGlass.Down(global::Windows.UI.Color.FromArgb(0xFF, 0x1F, 0x4C, 0x60), global::Windows.UI.Color.FromArgb(0xFF, 0x11, 0x33, 0x44));
        var sound = LanternGlass.Down(global::Windows.UI.Color.FromArgb(0xFF, 0x8E, 0x6C, 0x53), global::Windows.UI.Color.FromArgb(0xFF, 0x6B, 0x4F, 0x3C));
        var bars = LanternGlass.Brush(global::Windows.UI.Color.FromArgb(0xD9, 0xF5, 0xCF, 0x92), HighContrastRole.Text);
        var onFill = LanternGlass.Brush(LanternGlass.OnNight, HighContrastRole.Text);
        var edge = LanternGlass.Brush(global::Windows.UI.Color.FromArgb(0x73, 0xFF, 0xD9, 0x8A), HighContrastRole.Text);
        var glowEdge = LanternGlass.Brush(LanternGlass.GoldEdge, HighContrastRole.Highlight);
        var gold = LanternGlass.Brush(LanternGlass.Gold, HighContrastRole.Highlight);
        foreach (var c in _vm.Clips)
        {
            var (left, w) = Span(v, c);
            var selected = c.ClipId == _vm.SelectedClipId;
            Block(left, video, w, fill, selected ? glowEdge : edge, selected);
            Block(left, audio, w, sound, selected ? glowEdge : edge, selected);
            Wave(c, left, w, audio, bars);
        }

        // The line runs through every lane; it begins under the labels, so a time label is never covered.
        var px = v.ToX(_vm.PlayheadMs);
        const double under = TimelineRuler.LabelRoom;
        var below = Math.Max(0, Lanes[^1].Bottom + 2 - under);
        var glow = new Rectangle { Width = 8, Height = below, Fill = LanternGlass.Brush(global::Windows.UI.Color.FromArgb(0x40, 0xF4, 0xAE, 0x3A), HighContrastRole.None) };
        Canvas.SetLeft(glow, px - 4);
        Canvas.SetTop(glow, under);
        _canvas.Children.Add(glow);
        var head = new Rectangle { Width = 2, Height = below, Fill = gold };
        Canvas.SetLeft(head, px - 1);
        Canvas.SetTop(head, under);
        _canvas.Children.Add(head);
        var cap = new Polygon { Fill = gold, Points = { new global::Windows.Foundation.Point(px - 7, under), new global::Windows.Foundation.Point(px + 7, under), new global::Windows.Foundation.Point(px + 7, under + 6), new global::Windows.Foundation.Point(px, under + TimelineRuler.HandleHeight), new global::Windows.Foundation.Point(px - 7, under + 6) } };
        _canvas.Children.Add(cap);

        // The names and lengths last, each on a chip of its clip's colour: the playhead passes under them.
        foreach (var c in _vm.Clips)
        {
            var (left, w) = Span(v, c);
            var room = Math.Max(0, w - (2 * TrackLanes.TextInset));
            Chip(Name(c), left + TrackLanes.TextInset, video, TrackLanes.NameTop, room, 14, onFill);
            Chip(Time(c.TimelineDurationMs), left + TrackLanes.TextInset, video, TrackLanes.LengthTop, room, 11, onFill);
        }
    }

    /// <summary>A video block's teal at <paramref name="y"/> below its top (its gradient runs top to foot).</summary>
    private static global::Windows.UI.Color Teal(Lane lane, double y)
    {
        var t = Math.Clamp(y / lane.Height, 0, 1);
        byte Mix(double a, double b) => (byte)Math.Round(255 * (a + ((b - a) * t)));
        return global::Windows.UI.Color.FromArgb(0xFF, Mix(TrackLanes.VideoTop.R, TrackLanes.VideoFoot.R), Mix(TrackLanes.VideoTop.G, TrackLanes.VideoFoot.G), Mix(TrackLanes.VideoTop.B, TrackLanes.VideoFoot.B));
    }

    private static (double Left, double Width) Span(TimelineViewport v, FlatClip c)
    {
        var a = v.ToX(c.TimelineStartMs);
        var b = v.ToX(EditorViewModel.End(c));
        return (Math.Min(a, b) + 1, Math.Max(2, Math.Abs(b - a) - 2));
    }

    private void Block(double left, Lane lane, double w, Brush fill, Brush edge, bool selected)
    {
        var block = new Border { Width = w, Height = lane.Height, CornerRadius = new CornerRadius(8), Background = fill, BorderBrush = edge, BorderThickness = new Thickness(selected ? 2.5 : 1) };
        Canvas.SetLeft(block, left);
        Canvas.SetTop(block, lane.Top);
        _canvas.Children.Add(block);
    }

    /// <summary>The clip's part of its file's waveform: a bar every 4 px, as tall as the loudest sound under it.</summary>
    private void Wave(FlatClip c, double left, double w, Lane lane, Brush brush)
    {
        if (!_waves.TryGet(c.Path, out var peaks) || peaks == null) return;
        const double inset = 6;
        var heights = Waveform.Columns(peaks, c.InMs, c.OutMs, (int)Math.Max(0, (w - (2 * inset)) / 4));
        var room = lane.Height - 14;
        var middle = lane.Top + (lane.Height / 2);
        var shapes = new GeometryGroup();
        for (var i = 0; i < heights.Length; i++)
        {
            var amp = Math.Max(1, heights[i] * room);
            // Bars follow time, which runs left to right.
            var x = EditorTime.TimeIsRtl ? left + w - inset - (i * 4) - 2 : left + inset + (i * 4);
            shapes.Children.Add(new RectangleGeometry { Rect = new global::Windows.Foundation.Rect(x, middle - (amp / 2), 2, amp) });
        }

        _canvas.Children.Add(new Microsoft.UI.Xaml.Shapes.Path { Data = shapes, Fill = brush });
    }

    /// <summary>
    /// Text on a rounded chip of the block's own teal, so the playhead line never runs through it: the chip's gradient
    /// is the block's between the chip's edges, so it shows only where it hides the line.
    /// </summary>
    private void Chip(string text, double x, Lane lane, double y, double room, double size, Brush foreground)
    {
        if (room < 12) return;
        var chip = new Border
        {
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(4, 0, 4, 1),
            MaxWidth = room + 8,
            // Names start at the clip's start (its left edge); Arabic names still shape right to left inside.
            FlowDirection = FlowDirection.LeftToRight,
            Child = new TextBlock { Text = text, FontSize = size, Foreground = foreground, TextTrimming = TextTrimming.CharacterEllipsis, TextReadingOrder = TextReadingOrder.DetectFromContent },
        };
        chip.Measure(new global::Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        var top = y - 1;
        chip.Background = LanternGlass.Down(Teal(lane, top), Teal(lane, top + chip.DesiredSize.Height));
        Canvas.SetLeft(chip, x - 4);
        Canvas.SetTop(chip, lane.Top + top);
        _canvas.Children.Add(chip);
    }

    private void Place(TextBlock text, double x, double y, bool alignEnd)
    {
        text.Measure(new global::Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(text, alignEnd ? x - text.DesiredSize.Width : x);
        Canvas.SetTop(text, y);
        _canvas.Children.Add(text);
    }

    private void OnPressed(object sender, PointerRoutedEventArgs e)
    {
        _canvas.Focus(FocusState.Pointer);
        _canvas.CapturePointer(e.Pointer);
        _dragStart = e.GetCurrentPoint(_canvas).Position.X;
        var ms = Viewport().ToMs(_dragStart);
        _dragged = _vm.ClipAt(ms)?.ClipId;
        _vm.ClickAt(ms);
    }

    private void OnReleased(object sender, PointerRoutedEventArgs e)
    {
        _canvas.ReleasePointerCapture(e.Pointer);
        var x = e.GetCurrentPoint(_canvas).Position.X;
        // A drag of a few pixels is a click; a longer one moves the clip by that much time.
        if (_dragged == null || Math.Abs(x - _dragStart) < 6 || _vm.Selected is not { } c || c.ClipId != _dragged) return;
        var v = Viewport();
        _vm.MoveTo(c.TimelineStartMs + (v.ToMs(x) - v.ToMs(_dragStart)));
        _dragged = null;
    }

    private void OnKey(object sender, KeyRoutedEventArgs e)
    {
        var shift = Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(global::Windows.System.VirtualKey.Shift).HasFlag(global::Windows.UI.Core.CoreVirtualKeyStates.Down);
        var step = shift ? 1000 : 100;
        // Time runs left to right in both languages, so Right always moves forward.
        var forward = global::Windows.System.VirtualKey.Right;
        var back = global::Windows.System.VirtualKey.Left;
        if (e.Key == forward) _vm.Seek(_vm.PlayheadMs + step);
        else if (e.Key == back) _vm.Seek(_vm.PlayheadMs - step);
        else if (e.Key == global::Windows.System.VirtualKey.Delete) _vm.Delete();
        else if (e.Key == global::Windows.System.VirtualKey.S) _vm.Split();
        else return;
        e.Handled = true;
    }

    private string Name(FlatClip c) => _vm.SourceNames.TryGetValue(c.SourceId, out var n) ? n : c.SourceId;

    private async Task AddVideosAsync()
    {
        var files = await _pickVideos();
        if (files.Count > 0) await _vm.AddVideosAsync(files);
    }

    private async Task OpenAsync()
    {
        if (await _pickProject() is { } path) await _vm.OpenAsync(path);
    }

    private async Task SaveAsync()
    {
        if (await _pickSave(_l["studio.editor.projectFile"], _l["studio.editor.projectFile"], EditorTime.ProjectExtension) is { } path) await _vm.SaveAsync(path);
    }

    private async Task ExportAsync()
    {
        if (await _pickSave(_l["studio.editor.exportName"], "MP4", ".mp4") is { } path) await _vm.ExportAsync(path);
    }

    private void QueueUpload()
    {
        if (_vm.ExportedPath is not { } path) return;
        _uploads.AddFiles(new[] { path });
        _done.Text = _l["studio.editor.uploadAdded"];
    }

    /// <summary>An editor time in the interface's digits.</summary>
    private string Time(long ms) => _l.CueTime(EditorTime.Format(ms));
}
