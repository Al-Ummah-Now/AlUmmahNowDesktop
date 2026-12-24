using AlUmmahNow.Studio.Live;

namespace AlUmmahNow.Studio.Linux;

/// <summary>Premieres whose video is on its way from this computer, in the list of streams.</summary>
public sealed partial class LivePage
{
    private Gtk.Label FileLine(PremiereUpload entry)
    {
        var line = Ui.Label(StudioLiveViewModel.FileLine(_l, entry) ?? "");
        if (entry.HasFailed) line.AddCssClass("error");
        _fileLines[entry] = line;
        return line;
    }

    private void RenderFileLines()
    {
        foreach (var (entry, line) in _fileLines) line.SetText(StudioLiveViewModel.FileLine(_l, entry) ?? "");
        _plan.RenderFile();
    }

    /// <summary>What the server does not have yet, or refused, stands above its streams.</summary>
    private void RenderWaiting()
    {
        _fileLines.Clear();
        Ui.Clear(_waiting);
        var waiting = _vm.WaitingPremieres;
        _waiting.SetVisible(waiting.Count > 0);
        foreach (var entry in waiting)
        {
            var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
            row.AddCssClass("card");
            row.AddCssClass("aun-pad");
            var text = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
            text.SetHexpand(true);
            var title = Ui.VideoTitle(entry.Title);
            title.AddCssClass("heading");
            text.Append(title);
            text.Append(Ui.Label(_l.Format("studio.live.premiereOn", _l.DateTime(entry.Start)), dim: true));
            text.Append(FileLine(entry));
            row.Append(text);
            var actions = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
            actions.SetValign(Gtk.Align.Center);
            if (entry.Stage == PremiereFileStage.UploadFailed) actions.Append(Ui.Button(_l["studio.live.file.retry"], () => _vm.Files?.Retry(entry)));
            var refused = entry.Stage == PremiereFileStage.NotScheduled;
            actions.Append(Ui.Button(_l[refused ? "common.close" : "studio.live.cancelPremiere"], () => _ = _vm.CancelWaitingPremiereAsync(entry), "flat"));
            row.Append(actions);
            _waiting.Append(row);
        }
    }
}
