using System.ComponentModel;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Timeline;
using AlUmmahNow.Studio.Upload;

namespace AlUmmahNow.Studio.Linux;

/// <summary>
/// The editor (E19 19.5): add videos, cut them on one video track, export an MP4 with GStreamer Editing Services and
/// queue it for upload. The timeline is drawn with time running left to right in both languages (only the toolbars,
/// labels and clip list follow Arabic's direction); the clip list under it gives the same clips to the
/// keyboard and to screen readers. Lantern Glass: the project, tools and lanes in one card with a gold
/// playhead, and the clips in a card under it. The lanes keep the first Timeline picture's look (TrackLanes): a
/// labelled Video lane of clip blocks and an Audio lane with each clip's real waveform.
/// </summary>
public sealed class TimelinePage
{
    private static readonly IReadOnlyList<Lane> Lanes = TrackLanes.Layout();
    private readonly WaveformCache _waves = new(new GstAudioPeaks());
    private readonly Localizer _l;
    private readonly EditorViewModel _vm;
    private readonly UploadsViewModel _uploads;
    private readonly Gtk.Window _window;
    private readonly Gtk.DrawingArea _area = Gtk.DrawingArea.New();
    private readonly Gtk.ListBox _clips = Gtk.ListBox.New();
    private readonly Gtk.Label _empty;
    private readonly Gtk.Label _position;
    private readonly Gtk.Label _error;
    private readonly Gtk.Label _done;
    private readonly Gtk.Box _exportRow = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
    private readonly Gtk.ProgressBar _progress = Gtk.ProgressBar.New();
    private readonly Gtk.Box _doneRow = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
    private readonly Dictionary<string, Gtk.Button> _buttons = new();
    private bool _rendering;

    public TimelinePage(Localizer l, EditorViewModel vm, UploadsViewModel uploads, Gtk.Window window)
    {
        _l = l;
        _vm = vm;
        _uploads = uploads;
        _window = window;
        // The page scrolls itself, as the other Studio pages do.
        var page = Gtk.Box.New(Gtk.Orientation.Vertical, 18);
        page.SetMarginStart(24);
        page.SetMarginEnd(24);
        page.SetMarginTop(18);
        page.SetMarginBottom(24);
        Root = Gtk.ScrolledWindow.New();
        Root.SetPolicy(Gtk.PolicyType.Never, Gtk.PolicyType.Automatic);
        Root.SetChild(page);
        var body = Gtk.Box.New(Gtk.Orientation.Vertical, 12);

        var project = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        var title = Ui.CardTitle(l["studio.editor.timeline"]);
        title.SetHexpand(true);
        project.Append(title);
        project.Append(Add("new", Ui.Button(l["studio.editor.new"], _vm.New)));
        project.Append(Add("open", Ui.Button(l["studio.editor.open"], () => _ = OpenAsync())));
        project.Append(Add("save", Ui.Button(l["studio.editor.save"], () => _ = SaveAsync())));
        project.Append(Add("export", Ui.Button(l["studio.editor.export"], () => _ = ExportAsync())));
        project.Append(Add("add", Ui.Button(l["studio.editor.addVideos"], () => _ = PickVideosAsync(), "suggested-action")));
        body.Append(project);

        // Edit tools wrap onto a second line rather than run off a narrow window.
        var tools = Gtk.FlowBox.New();
        tools.SetSelectionMode(Gtk.SelectionMode.None);
        tools.SetColumnSpacing(8);
        tools.SetRowSpacing(8);
        tools.SetMaxChildrenPerLine(12);
        tools.SetHomogeneous(false);
        tools.Append(Add("split", Ui.Button(l["studio.editor.split"], () => _vm.Split())));
        tools.Append(Add("trimStart", Ui.Button(l["studio.editor.trimStart"], () => _vm.TrimStartToPlayhead())));
        tools.Append(Add("trimEnd", Ui.Button(l["studio.editor.trimEnd"], () => _vm.TrimEndToPlayhead())));
        tools.Append(Add("join", Ui.Button(l["studio.editor.join"], () => _vm.JoinWithNext())));
        tools.Append(Add("earlier", Ui.Button(l["studio.editor.moveEarlier"], () => _vm.MoveBy(-1))));
        tools.Append(Add("later", Ui.Button(l["studio.editor.moveLater"], () => _vm.MoveBy(1))));
        tools.Append(Add("delete", Ui.Button(l["studio.editor.delete"], () => _vm.Delete(), "destructive-action")));
        tools.Append(Add("undo", Ui.Button(l["studio.editor.undo"], _vm.Undo)));
        tools.Append(Add("redo", Ui.Button(l["studio.editor.redo"], _vm.Redo)));
        body.Append(tools);

        _position = Ui.Label("", dim: true);
        _position.AddCssClass("timecode");
        body.Append(_position);
        _error = Ui.Label("");
        _error.AddCssClass("error");
        Ui.Status(_error, null);
        body.Append(_error);

        _progress.SetHexpand(true);
        _progress.SetValign(Gtk.Align.Center);
        _exportRow.Append(_progress);
        _exportRow.Append(Ui.Button(l["studio.editor.cancelExport"], _vm.CancelExport));
        _exportRow.SetVisible(false);
        body.Append(_exportRow);

        _done = Ui.Label("");
        _done.SetHexpand(true);
        _doneRow.Append(_done);
        _doneRow.Append(Ui.Button(l["studio.editor.upload"], QueueUpload, "suggested-action"));
        _doneRow.SetVisible(false);
        body.Append(_doneRow);

        // The label column at the page's start side, the lanes beside it; time in the lanes runs left to right.
        var lanes = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        lanes.SetValign(Gtk.Align.Start);
        lanes.Append(LaneNames());
        _area.SetContentHeight((int)Math.Ceiling(TrackLanes.Height(Lanes)));
        _area.SetHexpand(true);
        _area.SetVexpand(false);
        _area.SetFocusable(true);
        _area.SetDrawFunc((_, cr, w, h) => Draw(cr, w, h));
        lanes.Append(_area);
        body.Append(lanes);
        // A clip's waveform arrives once its file is read.
        _waves.Ready += _ => GLib.Functions.TimeoutAdd(0, 0, () =>
        {
            _area.QueueDraw();
            return false;
        });

        var click = Gtk.GestureClick.New();
        click.OnPressed += (_, a) =>
        {
            _area.GrabFocus();
            _vm.ClickAt(Viewport().ToMs(a.X));
        };
        _area.AddController(click);
        var drag = Gtk.GestureDrag.New();
        double startX = 0;
        string? dragged = null;
        drag.OnDragBegin += (_, a) =>
        {
            startX = a.StartX;
            dragged = _vm.ClipAt(Viewport().ToMs(a.StartX))?.ClipId;
        };
        drag.OnDragEnd += (_, a) =>
        {
            // A drag of a few pixels is a click; a longer one moves the clip by that much time.
            if (dragged == null || Math.Abs(a.OffsetX) < 6 || _vm.Selected is not { } c || c.ClipId != dragged) return;
            var v = Viewport();
            _vm.MoveTo(c.TimelineStartMs + (v.ToMs(startX + a.OffsetX) - v.ToMs(startX)));
        };
        _area.AddController(drag);
        var keys = Gtk.EventControllerKey.New();
        keys.OnKeyPressed += (_, a) =>
        {
            var step = (a.State & Gdk.ModifierType.ShiftMask) != 0 ? 1000 : 100;
            // Time runs left to right in both languages, so Right always moves forward.
            var forward = Gdk.Constants.KEY_Right;
            var back = Gdk.Constants.KEY_Left;
            if (a.Keyval == forward) _vm.Seek(_vm.PlayheadMs + step);
            else if (a.Keyval == back) _vm.Seek(_vm.PlayheadMs - step);
            else if (a.Keyval == Gdk.Constants.KEY_Delete) _vm.Delete();
            else if (a.Keyval == Gdk.Constants.KEY_s && (a.State & Gdk.ModifierType.ControlMask) == 0) _vm.Split();
            else return false;
            return true;
        };
        _area.AddController(keys);

        var shortcuts = Gtk.ShortcutController.New();
        shortcuts.SetScope(Gtk.ShortcutScope.Managed);
        shortcuts.AddShortcut(Gtk.Shortcut.New(Gtk.ShortcutTrigger.ParseString("<Control>z"), Gtk.CallbackAction.New((_, _) => { _vm.Undo(); return true; })));
        shortcuts.AddShortcut(Gtk.Shortcut.New(Gtk.ShortcutTrigger.ParseString("<Control><Shift>z"), Gtk.CallbackAction.New((_, _) => { _vm.Redo(); return true; })));
        Root.AddController(shortcuts);

        _empty = Ui.Label(l["studio.editor.empty"], dim: true);
        body.Append(_empty);
        body.Append(Ui.Label(l["studio.editor.hint"], dim: true));
        page.Append(Ui.Card(body));

        var clipsBody = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        clipsBody.Append(Ui.CardTitle(l["studio.editor.clips"]));
        _clips.AddCssClass("boxed-list");
        _clips.SetSelectionMode(Gtk.SelectionMode.Single);
        _clips.OnRowSelected += (_, a) =>
        {
            if (_rendering || a.Row is not { } row) return;
            var clip = _vm.Clips.ElementAtOrDefault(row.GetIndex());
            if (clip == null) return;
            _vm.Seek(clip.TimelineStartMs);
            _vm.Select(clip.ClipId);
        };
        var scroll = Gtk.ScrolledWindow.New();
        scroll.SetChild(_clips);
        scroll.SetVexpand(true);
        scroll.SetPolicy(Gtk.PolicyType.Never, Gtk.PolicyType.Automatic);
        scroll.SetPropagateNaturalHeight(true);
        scroll.SetMaxContentHeight(280);
        clipsBody.Append(scroll);
        var clipsCard = Ui.Card(clipsBody);
        clipsCard.SetVexpand(true);
        page.Append(clipsCard);

        _vm.PropertyChanged += OnChanged;
        Render();
    }

    public Gtk.ScrolledWindow Root { get; }

    /// <summary>An icon and a name for each lane, level with it, as in the first Timeline picture.</summary>
    private Gtk.Box LaneNames()
    {
        var names = Gtk.Box.New(Gtk.Orientation.Vertical, 0);
        names.SetSizeRequest((int)TrackLanes.LabelWidth, -1);
        var y = 0.0;
        foreach (var lane in Lanes)
        {
            var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 6);
            row.SetMarginTop((int)Math.Round(lane.Top - y));
            row.SetSizeRequest(-1, (int)lane.Height);
            var icon = Gtk.Image.NewFromIconName(lane.Kind == LaneKind.Video ? "video-x-generic-symbolic" : "audio-x-generic-symbolic");
            icon.SetValign(Gtk.Align.Center);
            row.Append(icon);
            var name = Gtk.Label.New(_l[lane.Kind == LaneKind.Video ? "studio.timeline.video" : "studio.timeline.audio"]);
            name.AddCssClass("heading");
            name.SetValign(Gtk.Align.Center);
            row.Append(name);
            names.Append(row);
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

    private Gtk.Button Add(string name, Gtk.Button button)
    {
        _buttons[name] = button;
        return button;
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e) => Render();

    private void Render()
    {
        _rendering = true;
        try
        {
            var clips = _vm.Clips;
            var busy = _vm.IsBusy || _vm.IsExporting;
            _buttons["split"].SetSensitive(!busy && _vm.CanSplit);
            _buttons["trimStart"].SetSensitive(!busy && _vm.CanTrimStart);
            _buttons["trimEnd"].SetSensitive(!busy && _vm.CanTrimEnd);
            _buttons["join"].SetSensitive(!busy && _vm.CanJoin);
            var index = _vm.Target is { } t ? clips.ToList().FindIndex(c => c.ClipId == t.ClipId) : -1;
            _buttons["earlier"].SetSensitive(!busy && index > 0);
            _buttons["later"].SetSensitive(!busy && index >= 0 && index < clips.Count - 1);
            _buttons["delete"].SetSensitive(!busy && _vm.Target != null);
            _buttons["undo"].SetSensitive(!busy && _vm.CanUndo);
            _buttons["redo"].SetSensitive(!busy && _vm.CanRedo);
            _buttons["export"].SetSensitive(_vm.CanExport);
            _buttons["save"].SetSensitive(!busy && clips.Count > 0);
            _buttons["add"].SetSensitive(!busy);
            _buttons["open"].SetSensitive(!busy);
            _buttons["new"].SetSensitive(!busy && (clips.Count > 0 || _vm.CanUndo));

            _empty.SetVisible(clips.Count == 0);
            _position.SetText(_l.Join(
                _l.Format("studio.editor.playhead", Localizer.IsolateLtr(Time(_vm.PlayheadMs))),
                _l.Format("studio.editor.length", Localizer.IsolateLtr(Time(_vm.Timeline.DurationMs)))));
            Ui.Status(_error, _vm.ErrorKey is { } key ? (_vm.ErrorDetail is { } d ? _l.Format(key, Localizer.Isolate(d)) : _l[key]) : null);
            _exportRow.SetVisible(_vm.IsExporting);
            _progress.SetFraction(_vm.ExportProgress);
            _progress.SetText(_l.Format("studio.editor.exporting", _l.Number((long)Math.Round(_vm.ExportProgress * 100))));
            _progress.SetShowText(true);
            _doneRow.SetVisible(_vm.ExportedPath != null && !_vm.IsExporting);
            if (_vm.ExportedPath is { } exported) _done.SetText(_l.Format("studio.editor.exported", Localizer.Isolate(Path.GetFileName(exported))));

            _clips.RemoveAll();
            foreach (var c in clips)
            {
                var label = Ui.Label(_l.LineStart + _l.Format("studio.editor.clip", Localizer.Isolate(Name(c)), Localizer.IsolateLtr(Time(c.TimelineStartMs)), Localizer.IsolateLtr(Time(EditorViewModel.End(c)))));
                label.AddCssClass("aun-pad");
                _clips.Append(label);
            }

            var selected = _vm.Selected is { } s ? clips.ToList().FindIndex(c => c.ClipId == s.ClipId) : -1;
            if (selected >= 0) _clips.SelectRow(_clips.GetRowAtIndex(selected));
            else _clips.UnselectAll();
        }
        finally
        {
            _rendering = false;
        }

        _area.QueueDraw();
    }

    private TimelineViewport Viewport() => TimelineViewport.Fit(_vm.Timeline.DurationMs, Math.Max(1, _area.GetWidth()), EditorTime.TimeIsRtl);

    private void Draw(Cairo.Context cr, int width, int height)
    {
        var dark = Adw.StyleManager.GetDefault().GetDark();
        var v = TimelineViewport.Fit(_vm.Timeline.DurationMs, width, EditorTime.TimeIsRtl);
        var fg = dark ? (0.92, 0.92, 0.92) : (0.12, 0.12, 0.12);

        // Ruler: a tick every second or every five, labelled every 5 or 10.
        var duration = Math.Max(1000, _vm.Timeline.DurationMs);
        var step = duration > 120_000 ? 10_000 : duration > 30_000 ? 5_000 : 1_000;
        cr.SetSourceRgba(fg.Item1, fg.Item2, fg.Item3, 0.45);
        for (long ms = 0; ms <= duration; ms += step)
        {
            var x = v.ToX(ms);
            var major = ms % (step * 5) == 0;
            var tick = major ? TimelineRuler.Tick + 4 : TimelineRuler.Tick;
            cr.Rectangle(x, TimelineRuler.Height - tick, 1, tick);
            cr.Fill();
            if (major) Text(cr, Time(ms), x, 2, fg, 0.7, alignEnd: false, small: true, rulerWidth: width);
        }

        var video = TrackLanes.Of(Lanes, LaneKind.Video);
        var audio = TrackLanes.Of(Lanes, LaneKind.Audio);
        foreach (var c in _vm.Clips)
        {
            var (left, w) = Span(v, c);
            var selected = c.ClipId == _vm.SelectedClipId;
            // Lantern Glass clip: a deep teal gradient with a gold edge; the selected clip glows.
            Block(cr, left, video, w, selected, TrackLanes.VideoTop, TrackLanes.VideoFoot);
            // Its sound under it: an amber block with the clip's own waveform.
            Block(cr, left, audio, w, selected, (0.557, 0.424, 0.325), (0.420, 0.310, 0.235));
            Wave(cr, c, left, w, audio);
        }

        // The playhead: a soft gold glow and the line through every lane, and a handle on the ruler. It begins under
        // the labels, so a time label is never covered.
        var px = v.ToX(_vm.PlayheadMs);
        var bottom = Lanes[^1].Bottom + 2;
        const double head = TimelineRuler.LabelRoom;
        cr.SetSourceRgba(0.957, 0.682, 0.227, 0.25);
        cr.Rectangle(px - 4, head, 8, bottom - head);
        cr.Fill();
        cr.SetSourceRgb(0.957, 0.682, 0.227);
        cr.Rectangle(px - 1, head, 2, bottom - head);
        cr.Fill();
        cr.MoveTo(px - 7, head);
        cr.LineTo(px + 7, head);
        cr.LineTo(px + 7, head + 6);
        cr.LineTo(px, head + TimelineRuler.HandleHeight);
        cr.LineTo(px - 7, head + 6);
        cr.ClosePath();
        cr.Fill();

        // The names and lengths last, each on a chip of its clip's colour: the playhead passes under them.
        foreach (var c in _vm.Clips)
        {
            var (left, w) = Span(v, c);
            cr.Save();
            cr.Rectangle(left + 2, video.Top, Math.Max(0, w - 4), video.Height);
            cr.Clip();
            // Labels start at the clip's start (its left edge); Arabic names still shape right to left inside.
            var x = left + TrackLanes.TextInset;
            Chip(cr, Name(c), x, video.Top + TrackLanes.NameTop, small: false);
            Chip(cr, Time(c.TimelineDurationMs), x, video.Top + TrackLanes.LengthTop, small: true);
            cr.Restore();
        }
    }

    private static (double Left, double Width) Span(TimelineViewport v, FlatClip c)
    {
        var a = v.ToX(c.TimelineStartMs);
        var b = v.ToX(EditorViewModel.End(c));
        return (Math.Min(a, b) + 1, Math.Max(2, Math.Abs(b - a) - 2));
    }

    private static void Block(Cairo.Context cr, double left, Lane lane, double w, bool selected, (double R, double G, double B) top, (double R, double G, double B) foot)
    {
        RoundRect(cr, left, lane.Top, w, lane.Height, 8);
        using (var fill = new Cairo.LinearGradient(0, lane.Top, 0, lane.Bottom))
        {
            fill.AddColorStopRgb(0, top.R, top.G, top.B);
            fill.AddColorStopRgb(1, foot.R, foot.G, foot.B);
            cr.SetSource(fill);
            cr.FillPreserve();
        }

        cr.SetSourceRgba(1, 0.851, 0.541, selected ? 1 : 0.45);
        cr.LineWidth = selected ? 2.5 : 1;
        cr.Stroke();
    }

    /// <summary>The clip's part of its file's waveform: a bar every 4 px, as tall as the loudest sound under it.</summary>
    private void Wave(Cairo.Context cr, FlatClip c, double left, double w, Lane lane)
    {
        if (!_waves.TryGet(c.Path, out var peaks) || peaks == null) return;
        const double inset = 6;
        var bars = Waveform.Columns(peaks, c.InMs, c.OutMs, (int)Math.Max(0, (w - (2 * inset)) / 4));
        var room = lane.Height - 14;
        var middle = lane.Top + (lane.Height / 2);
        cr.SetSourceRgba(0.961, 0.812, 0.573, 0.85);
        for (var i = 0; i < bars.Length; i++)
        {
            var amp = Math.Max(1, bars[i] * room);
            // Bars follow time, which runs left to right.
            var x = EditorTime.TimeIsRtl ? left + w - inset - (i * 4) - 2 : left + inset + (i * 4);
            cr.Rectangle(x, middle - (amp / 2), 2, amp);
        }

        cr.Fill();
    }

    /// <summary>Text on a rounded chip of the block's own teal, so the playhead line never runs through it.</summary>
    private void Chip(Cairo.Context cr, string text, double x, double y, bool small)
    {
        var layout = _area.CreatePangoLayout(text);
        if (small) layout.SetFontDescription(Pango.FontDescription.FromString("Sans 9"));
        layout.GetPixelSize(out var tw, out var th);
        // The block's own gradient, in the same place: the chip shows only where it hides the line.
        var video = TrackLanes.Of(Lanes, LaneKind.Video);
        RoundRect(cr, x - 4, y - 1, tw + 8, th + 2, 4);
        using (var fill = new Cairo.LinearGradient(0, video.Top, 0, video.Bottom))
        {
            fill.AddColorStopRgb(0, TrackLanes.VideoTop.R, TrackLanes.VideoTop.G, TrackLanes.VideoTop.B);
            fill.AddColorStopRgb(1, TrackLanes.VideoFoot.R, TrackLanes.VideoFoot.G, TrackLanes.VideoFoot.B);
            cr.SetSource(fill);
            cr.Fill();
        }

        cr.SetSourceRgba(0.969, 0.945, 0.910, small ? 0.85 : 1);
        cr.MoveTo(x, y);
        PangoCairo.Functions.ShowLayout(cr, layout);
    }

    private void Text(Cairo.Context cr, string text, double x, double y, (double R, double G, double B) color, double alpha, bool alignEnd, bool small = false, double? rulerWidth = null)
    {
        var layout = _area.CreatePangoLayout(text);
        if (small)
        {
            var font = Pango.FontDescription.FromString("Sans 9");
            layout.SetFontDescription(font);
        }

        layout.GetPixelSize(out var w, out _);
        cr.SetSourceRgba(color.R, color.G, color.B, alpha);
        cr.MoveTo(rulerWidth is { } rw ? TimelineRuler.LabelLeft(x, w, rw) : alignEnd ? x - w : x, y);
        PangoCairo.Functions.ShowLayout(cr, layout);
    }

    private static void RoundRect(Cairo.Context cr, double x, double y, double w, double h, double r)
    {
        r = Math.Min(r, Math.Min(w, h) / 2);
        cr.NewSubPath();
        cr.Arc(x + w - r, y + r, r, -Math.PI / 2, 0);
        cr.Arc(x + w - r, y + h - r, r, 0, Math.PI / 2);
        cr.Arc(x + r, y + h - r, r, Math.PI / 2, Math.PI);
        cr.Arc(x + r, y + r, r, Math.PI, 3 * Math.PI / 2);
        cr.ClosePath();
    }

    private string Name(FlatClip c) => _vm.SourceNames.TryGetValue(c.SourceId, out var n) ? n : c.SourceId;

    /// <summary>An editor time in the interface's digits.</summary>
    private string Time(long ms) => _l.CueTime(EditorTime.Format(ms));

    private async Task PickVideosAsync()
    {
        try
        {
            var dialog = Gtk.FileDialog.New();
            dialog.SetTitle(_l["studio.editor.pickVideos"]);
            var files = await dialog.OpenMultipleAsync(_window);
            if (files == null) return;
            var paths = new List<string>();
            for (uint i = 0; i < files.GetNItems(); i++)
            {
                if (files.GetObject(i) is Gio.File f && f.GetPath() is { } p) paths.Add(p);
            }

            await _vm.AddVideosAsync(paths);
        }
        catch (GLib.GException)
        {
            // dismissed
        }
    }

    private async Task OpenAsync()
    {
        try
        {
            var dialog = Gtk.FileDialog.New();
            dialog.SetTitle(_l["studio.editor.open"]);
            var file = await dialog.OpenAsync(_window);
            if (file?.GetPath() is { } path) await _vm.OpenAsync(path);
        }
        catch (GLib.GException)
        {
            // dismissed
        }
    }

    private async Task SaveAsync()
    {
        try
        {
            var dialog = Gtk.FileDialog.New();
            dialog.SetTitle(_l["studio.editor.save"]);
            dialog.SetInitialName(_l["studio.editor.projectFile"] + EditorTime.ProjectExtension);
            var file = await dialog.SaveAsync(_window);
            if (file?.GetPath() is { } path) await _vm.SaveAsync(path);
        }
        catch (GLib.GException)
        {
            // dismissed
        }
    }

    private async Task ExportAsync()
    {
        try
        {
            var dialog = Gtk.FileDialog.New();
            dialog.SetTitle(_l["studio.editor.export"]);
            dialog.SetInitialName(_l["studio.editor.exportName"] + ".mp4");
            var file = await dialog.SaveAsync(_window);
            if (file?.GetPath() is { } path) await _vm.ExportAsync(path);
        }
        catch (GLib.GException)
        {
            // dismissed
        }
    }

    private void QueueUpload()
    {
        if (_vm.ExportedPath is not { } path) return;
        _uploads.AddFiles(new[] { path });
        Ui.Status(_done, _l["studio.editor.uploadAdded"]);
    }
}
