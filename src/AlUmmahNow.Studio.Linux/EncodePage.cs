using AlUmmahNow.App.I18n;
using AlUmmahNow.Studio.Encode;

namespace AlUmmahNow.Studio.Linux;

/// <summary>Encode queue (Lantern Glass card): preset + add file, pause/resume, and jobs with progress and cancel.</summary>
public sealed class EncodePage
{
    private readonly Localizer _l;
    private readonly EncodeQueue _encode;
    private readonly Gtk.Window _window;
    private readonly Gtk.DropDown _preset;
    private readonly Gtk.Button _pauseResume;
    private readonly Gtk.Box _rows = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
    private readonly Gtk.Label _empty;
    private int _dirty = 1;

    public EncodePage(Localizer localizer, EncodeQueue encode, Gtk.Window window)
    {
        _l = localizer;
        _encode = encode;
        _window = window;
        _empty = Ui.Label(localizer["studio.encode.empty"], dim: true);
        Root = Gtk.Box.New(Gtk.Orientation.Vertical, 18);
        Root.SetMarginStart(24);
        Root.SetMarginEnd(24);
        Root.SetMarginTop(18);
        Root.SetMarginBottom(24);
        var body = Gtk.Box.New(Gtk.Orientation.Vertical, 12);

        var header = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        var title = Ui.CardTitle(localizer["studio.tab.encode"]);
        title.SetHexpand(true);
        header.Append(title);
        _pauseResume = Ui.Button(localizer["studio.encode.pause"], TogglePause);
        _pauseResume.SetValign(Gtk.Align.Center);
        _pauseResume.SetVisible(false);
        header.Append(_pauseResume);
        body.Append(header);

        var controls = Gtk.Box.New(Gtk.Orientation.Horizontal, 10);
        _preset = Gtk.DropDown.NewFromStrings(EncodePreset.All.Select(p => localizer["studio.preset." + p.Key]).ToArray());
        _preset.SetSelected(0);
        _preset.SetValign(Gtk.Align.Center);
        controls.Append(Ui.Labelled(localizer["studio.encode.preset"], _preset));
        var addFile = Ui.Button(localizer["studio.encode.addFile"], () => _ = PickAndAddAsync(), "suggested-action");
        addFile.SetValign(Gtk.Align.Center);
        controls.Append(addFile);
        body.Append(controls);

        // Never an empty page: say so while nothing is encoding.
        _empty.SetVisible(true);
        body.Append(_empty);
        body.Append(_rows);
        // The card keeps its rows' own height: it never spreads the jobs over the page.
        _rows.SetValign(Gtk.Align.Start);
        var card = Ui.Card(body);
        card.SetValign(Gtk.Align.Start);
        card.SetVexpand(false);
        Root.Append(card);
        encode.Changed += (_, _) =>
        {
            if (Interlocked.Exchange(ref _dirty, 1) == 0)
            {
                GLib.Functions.IdleAdd(0, () =>
                {
                    Tick();
                    return false;
                });
            }
        };
        Tick();
    }

    public Gtk.Box Root { get; }

    private EncodePreset SelectedPreset
    {
        get
        {
            var i = (int)_preset.GetSelected();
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
        try
        {
            var dialog = Gtk.FileDialog.New();
            dialog.SetTitle(_l["studio.encode.pickFile"]);
            var file = await dialog.OpenAsync(_window);
            if (file?.GetPath() is { Length: > 0 } path)
            {
                var preset = SelectedPreset;
                var output = _encode.NextOutputPath(path, preset);
                _encode.Add(new EncodeRequest(path, output, preset));
            }
        }
        catch (GLib.GException)
        {
            // dismissed
        }
    }

    /// <summary>While running: the percent done, then the time left once there is an estimate (joined by Localizer.Join).</summary>
    private string? Pace(EncodeJob job) => job.Status != EncodeStatus.Running ? null
        : _l.Join(_l.Percent(job.Progress), job.Remaining is { } left ? _l.Format("studio.encode.remaining", _l.Duration(Math.Ceiling(left.TotalSeconds))) : null);

    public void Tick()
    {
        if (Interlocked.Exchange(ref _dirty, 0) == 0) return;
        var jobs = _encode.Snapshot();
        var paused = _encode.IsPaused;
        var hasActiveOrQueued = jobs.Any(j => j.Status is EncodeStatus.Running or EncodeStatus.Queued);
        var pauseText = _l[paused ? "studio.encode.resume" : "studio.encode.pause"];
        _pauseResume.SetLabel(pauseText);
        _pauseResume.SetTooltipText(pauseText);
        _pauseResume.SetVisible(hasActiveOrQueued || paused);

        Ui.Clear(_rows);
        _empty.SetVisible(jobs.Count == 0);
        foreach (var job in jobs)
        {
            var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
            row.Append(Ui.FileTile(80, 45));
            var text = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
            text.SetHexpand(true);
            text.SetValign(Gtk.Align.Center);
            var fileName = Path.GetFileName(job.Request.Source);
            var name = Ui.Label(_l.JoinFileName(fileName, _l["studio.preset." + job.Request.Preset.Key]));
            name.AddCssClass("heading");
            var bar = Gtk.ProgressBar.New();
            bar.SetFraction(job.Progress);
            bar.SetHexpand(true);
            var status = job.Status switch
            {
                EncodeStatus.Running => _l["studio.encode.running"],
                EncodeStatus.Completed => _l["studio.status.completed"],
                EncodeStatus.Failed => _l["studio.status.failed"],
                EncodeStatus.Canceled => _l["studio.encode.canceled"],
                _ => _l[paused ? "studio.status.paused" : _encode.IsHeld ? "studio.phase.held" : "studio.status.queued"],
            };
            var encoder = job.UsedEncoder is { } e ? _l[e.Kind == EncoderKind.Hardware ? "studio.encode.hardware" : "studio.encode.software"] + " (" + e.Name + ")" : "";
            text.Append(name);
            text.Append(bar);
            var line = Ui.Label(_l.Join(status, Pace(job), encoder), dim: true);
            line.AddCssClass("caption");
            text.Append(line);
            row.Append(text);
            if (job.Status is EncodeStatus.Running or EncodeStatus.Queued)
            {
                var target = job;
                var cancel = Ui.Named(
                    Ui.Button(_l["common.cancel"], () =>
                    {
                        if (target.Status == EncodeStatus.Running) _encode.CancelCurrent();
                        else _encode.Cancel(target);
                    }, "flat"),
                    _l.Format("studio.encode.cancelJob", fileName));
                cancel.SetValign(Gtk.Align.Center);
                row.Append(cancel);
            }

            _rows.Append(row);
        }
    }
}
