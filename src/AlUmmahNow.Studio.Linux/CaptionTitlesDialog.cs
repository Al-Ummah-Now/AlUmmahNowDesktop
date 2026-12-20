using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Videos;

namespace AlUmmahNow.Studio.Linux;

/// <summary>Web Studio's "Replace titles with suggestions": preview, confirm, progress, results with per-video Undo and Retry.</summary>
internal sealed class CaptionTitlesDialog
{
    private readonly Localizer _l;
    private readonly CaptionTitlesViewModel _vm;
    private readonly Func<string, string> _label;
    private readonly Adw.Dialog _dialog = Adw.Dialog.New();
    private readonly Gtk.Box _body = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
    private readonly Gtk.Box _footer = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
    private bool _details;

    /// <param name="label">A video's title on the list, for the results.</param>
    public CaptionTitlesDialog(Localizer l, CaptionTitlesViewModel vm, Func<string, string> label)
    {
        _l = l;
        _vm = vm;
        _label = label;
        _dialog.SetContentWidth(720);
        _dialog.SetContentHeight(680);
        var view = Adw.ToolbarView.New();
        view.AddTopBar(Adw.HeaderBar.New());
        var scroll = Gtk.ScrolledWindow.New();
        scroll.SetVexpand(true);
        _body.SetMarginStart(20);
        _body.SetMarginEnd(20);
        _body.SetMarginTop(8);
        _body.SetMarginBottom(12);
        scroll.SetChild(_body);
        view.SetContent(scroll);
        _footer.SetHalign(Gtk.Align.End);
        _footer.SetMarginStart(20);
        _footer.SetMarginEnd(20);
        _footer.SetMarginBottom(12);
        view.AddBottomBar(_footer);
        _dialog.SetChild(view);
        _vm.PropertyChanged += (sender, e) =>
        {
            if (e.PropertyName is nameof(CaptionTitlesViewModel.Preview) or nameof(CaptionTitlesViewModel.Job) or nameof(CaptionTitlesViewModel.Busy)
                or nameof(CaptionTitlesViewModel.Error) or nameof(CaptionTitlesViewModel.Page)) Render();
        };
        _dialog.OnClosed += (_, _) => _vm.Close();
        Render();
    }

    public void Present(Gtk.Widget parent) => _dialog.Present(parent);

    private void Render()
    {
        Ui.Clear(_body);
        Ui.Clear(_footer);
        var job = _vm.Job;
        _dialog.SetTitle(job != null && !job.IsRunning ? _l["studio.captionTitles.resultTitle"] : _l["studio.captionTitles.action"]);
        _body.Append(Ui.Label(job != null ? job.IsRunning ? _l["studio.captionTitles.runningDescription"] : _l["studio.captionTitles.resultDescription"] : _l["studio.captionTitles.description"], dim: true));
        if (_vm.Error is { } error)
        {
            var alert = Ui.Label(error == "title_changed" ? _l["studio.captionTitles.undoChanged"] : _l["studio.captionTitles.failed"]);
            alert.AddCssClass("error");
            _body.Append(alert);
        }

        if (job != null) RenderJob(job);
        else if (_vm.Preview != null) RenderPreview();
        else if (_vm.Error != null) _footer.Append(Ui.Button(_l["studio.captionTitles.retry"], () => _ = _vm.LoadAsync()));
        else _body.Append(Ui.Label(_l["studio.captionTitles.loading"]));
    }

    private void RenderPreview()
    {
        var counts = new List<string> { _l.Format("studio.captionTitles.selected", _vm.CheckedCount) };
        if (_vm.Skipped > 0) counts.Add(_l.Format("studio.captionTitles.skipped", _vm.Skipped));
        if (_vm.PreviewFailed > 0) counts.Add(_l.Format("studio.captionTitles.failedCount", _vm.PreviewFailed));
        var heading = Ui.Label(string.Join("   ", counts));
        heading.AddCssClass("heading");
        _body.Append(heading);
        foreach (var row in _vm.Shown.Skip(_vm.Page * CaptionTitlesViewModel.PageSize).Take(CaptionTitlesViewModel.PageSize))
        {
            var card = Ui.Card(4);
            var lang = _l.Language == "ar" ? "ar" : "en";
            var title = row.Current.TryGetValue(lang, out var t) ? t : _label(row.VideoId);
            card.Append(Ui.Clamp(Ui.Heading(title)));
            var check = Gtk.CheckButton.NewWithLabel(row.HandSet ? _l["studio.captionTitles.overwrite"] : _l["studio.captionTitles.use"]);
            check.SetActive(_vm.IsChecked(row.VideoId));
            check.OnToggled += (_, _) => _vm.SetChecked(row.VideoId, check.GetActive());
            card.Append(check);
            if (row.HandSet) card.Append(Ui.Label(_l["studio.captionTitles.handSet"], dim: true));
            var grid = Gtk.Grid.New();
            grid.SetColumnSpacing(12);
            grid.SetRowSpacing(4);
            grid.Attach(Ui.Label(_l["studio.captionTitles.language"], dim: true), 0, 0, 1, 1);
            grid.Attach(Ui.Label(_l["studio.captionTitles.current"], dim: true), 1, 0, 1, 1);
            grid.Attach(Ui.Label(_l["studio.captionTitles.suggested"], dim: true), 2, 0, 1, 1);
            var at = 1;
            foreach (var language in BulkRename.Languages)
            {
                var current = row.Current.TryGetValue(language, out var c) ? c : null;
                var suggested = row.Suggestion.TryGetValue(language, out var s) ? s : null;
                if (current == null && suggested == null) continue;
                grid.Attach(Ui.Label(_l["studio.captionTitles." + language]), 0, at, 1, 1);
                var before = Ui.Label(current ?? "—");
                var after = Ui.Label(suggested ?? "—");
                after.AddCssClass("heading");
                Ui.SetTextDirection(before, language == "ar");
                Ui.SetTextDirection(after, language == "ar");
                before.SetHexpand(true);
                after.SetHexpand(true);
                grid.Attach(before, 1, at, 1, 1);
                grid.Attach(after, 2, at, 1, 1);
                at++;
            }

            card.Append(grid);
            _body.Append(card);
        }

        Pagination();
        _footer.Append(Ui.Button(_l["studio.captionTitles.cancel"], () => _dialog.Close()));
        var confirm = Ui.Button(_l["studio.captionTitles.confirm"], () => _ = _vm.ApplyAsync(), "suggested-action");
        confirm.SetSensitive(_vm.CanApply);
        _footer.Append(confirm);
    }

    private void RenderJob(CaptionTitleJob job)
    {
        if (job.IsRunning)
        {
            _body.Append(Ui.Label(_l.Format("studio.captionTitles.progress", job.Items.Count, job.Total)));
            var bar = Gtk.ProgressBar.New();
            bar.SetFraction(job.Total == 0 ? 0 : job.Items.Count / (double)job.Total);
            _body.Append(bar);
            _footer.Append(Ui.Button(_l["studio.captionTitles.done"], () => _dialog.Close()));
            return;
        }

        var counts = new List<string> { _l.Format("studio.captionTitles.replaced", _vm.Replaced), _l.Format("studio.captionTitles.skipped", _vm.Absent) };
        if (_vm.Failures > 0) counts.Add(_l.Format("studio.captionTitles.failedCount", _vm.Failures));
        var summary = Ui.Label(string.Join("   ", counts));
        summary.AddCssClass("heading");
        _body.Append(summary);
        if (job.Status is "failed" or "cancelled") _body.Append(Ui.Label(_l["studio.captionTitles.failed"]));
        if (job.Items.Count > 0)
        {
            var toggle = Gtk.ToggleButton.NewWithLabel(_l["studio.captionTitles.details"]);
            toggle.SetActive(_details);
            toggle.SetHalign(Gtk.Align.Start);
            toggle.OnToggled += (_, _) =>
            {
                _details = toggle.GetActive();
                Render();
            };
            _body.Append(toggle);
        }

        if (_details)
        {
            foreach (var item in job.Items.Skip(_vm.Page * CaptionTitlesViewModel.PageSize).Take(CaptionTitlesViewModel.PageSize))
            {
                var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
                var name = Ui.Label(_label(item.VideoId));
                name.SetHexpand(true);
                row.Append(name);
                if (item.Status == "replaced" && !_vm.IsUndone(item.VideoId))
                {
                    var undo = Ui.Button(_l["studio.captionTitles.undo"], () => _ = _vm.UndoAsync(item.VideoId));
                    undo.SetSensitive(!_vm.Busy);
                    row.Append(undo);
                }
                else
                {
                    row.Append(Ui.Label(item.Status == "replaced" ? _l["studio.captionTitles.undone"] : _l["studio.captionTitles." + item.Status], dim: true));
                }

                _body.Append(row);
            }

            Pagination();
        }

        if (_vm.CanRetry)
        {
            var retry = Ui.Button(_l["studio.captionTitles.retry"], () => _ = _vm.RetryAsync());
            retry.SetSensitive(!_vm.Busy);
            _footer.Append(retry);
        }

        _footer.Append(Ui.Button(_l["studio.captionTitles.done"], () => _dialog.Close(), "suggested-action"));
    }

    private void Pagination()
    {
        if (_vm.Pages <= 1) return;
        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        var previous = Ui.Button(_l["studio.captionTitles.previous"], () => _vm.Page--);
        previous.SetSensitive(_vm.Page > 0);
        var next = Ui.Button(_l["studio.captionTitles.next"], () => _vm.Page++);
        next.SetSensitive(_vm.Page + 1 < _vm.Pages);
        var page = Ui.Label(_l.Format("studio.captionTitles.page", _vm.Page + 1, _vm.Pages));
        page.SetHexpand(true);
        page.SetHalign(Gtk.Align.Center);
        row.Append(previous);
        row.Append(page);
        row.Append(next);
        _body.Append(row);
    }
}
