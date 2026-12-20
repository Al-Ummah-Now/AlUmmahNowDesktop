using AlUmmahNow.Updates.Views;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Videos;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace AlUmmahNow.Studio.WindowsApp;

/// <summary>Web Studio's "Replace titles with suggestions": preview, confirm, progress, results with per-video Undo and Retry.</summary>
internal sealed class CaptionTitlesDialog
{
    private readonly Localizer _l;
    private readonly CaptionTitlesViewModel _vm;
    private readonly Func<string, string> _label;
    private readonly ContentDialog _dialog;
    private readonly XamlRoot _root;
    private readonly StackPanel _body = new() { Spacing = 10 };
    private readonly StackPanel _footer = new() { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
    private bool _details;

    /// <param name="label">A video's title on the list, for the results.</param>
    public CaptionTitlesDialog(Localizer l, CaptionTitlesViewModel vm, Func<string, string> label, XamlRoot root)
    {
        _l = l;
        _vm = vm;
        _label = label;
        var content = new Grid { RowSpacing = 10, MinWidth = 560 };
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        content.Children.Add(new ScrollViewer { Content = _body, MaxHeight = 560, Padding = new Thickness(0, 0, 12, 0) });
        Grid.SetRow(_footer, 1);
        content.Children.Add(_footer);
        _root = root;
        _dialog = LanternGlass.Dialog(new ContentDialog
        {
            FlowDirection = l.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
            Content = content,
        }, destructive: false);
        _dialog.Resources["ContentDialogMaxWidth"] = 760.0;
        _vm.PropertyChanged += (sender, e) =>
        {
            if (e.PropertyName is nameof(CaptionTitlesViewModel.Preview) or nameof(CaptionTitlesViewModel.Job) or nameof(CaptionTitlesViewModel.Busy)
                or nameof(CaptionTitlesViewModel.Error) or nameof(CaptionTitlesViewModel.Page)) Render();
        };
        _dialog.Opened += (_, _) => Ui.Observe(_vm.LoadAsync(), "load caption titles");
        _dialog.Closed += (_, _) => _vm.Close();
        Render();
    }

    public Task ShowAsync() => DialogAvailability.ShowAsync(_dialog, _root);

    private void Render()
    {
        _body.Children.Clear();
        _footer.Children.Clear();
        var job = _vm.Job;
        _dialog.Title = job != null && !job.IsRunning ? _l["studio.captionTitles.resultTitle"] : _l["studio.captionTitles.action"];
        _body.Children.Add(Ui.Text(job != null ? job.IsRunning ? _l["studio.captionTitles.runningDescription"] : _l["studio.captionTitles.resultDescription"] : _l["studio.captionTitles.description"], dim: true));
        if (_vm.Error is { } error)
        {
            _body.Children.Add(new TextBlock
            {
                Text = error == "title_changed" ? _l["studio.captionTitles.undoChanged"] : _l["studio.captionTitles.failed"],
                TextWrapping = TextWrapping.Wrap,
                Foreground = LanternGlass.Res("StudioDangerBrush"),
            });
        }

        if (job != null) RenderJob(job);
        else if (_vm.Preview != null) RenderPreview();
        else
        {
            if (_vm.Error == null) _body.Children.Add(Ui.Text(_l["studio.captionTitles.loading"]));
            else _footer.Children.Add(Ui.Button(_l["studio.captionTitles.retry"], () => _vm.LoadAsync()));
            _footer.Children.Add(Ui.Button(_l["studio.captionTitles.cancel"], () => _dialog.Hide()));
        }
    }

    private static FlowDirection Direction(string language) => language == "ar" ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    private void RenderPreview()
    {
        var counts = new List<string> { _l.Format("studio.captionTitles.selected", _vm.CheckedCount) };
        if (_vm.Skipped > 0) counts.Add(_l.Format("studio.captionTitles.skipped", _vm.Skipped));
        if (_vm.PreviewFailed > 0) counts.Add(_l.Format("studio.captionTitles.failedCount", _vm.PreviewFailed));
        _body.Children.Add(Ui.Heading(string.Join("   ", counts)));
        foreach (var row in _vm.Shown.Skip(_vm.Page * CaptionTitlesViewModel.PageSize).Take(CaptionTitlesViewModel.PageSize))
        {
            var card = Ui.Card(4);
            var lang = _l.Language == "ar" ? "ar" : "en";
            var title = row.Current.TryGetValue(lang, out var t) ? t : _label(row.VideoId);
            card.Children.Add(new TextBlock { Text = title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis });
            var check = new CheckBox { Content = row.HandSet ? _l["studio.captionTitles.overwrite"] : _l["studio.captionTitles.use"], IsChecked = _vm.IsChecked(row.VideoId) };
            AutomationProperties.SetName(check, _l.JoinWrapped((string)check.Content, title));
            check.Click += (_, _) => _vm.SetChecked(row.VideoId, check.IsChecked == true);
            card.Children.Add(check);
            if (row.HandSet) card.Children.Add(Ui.Text(_l["studio.captionTitles.handSet"], dim: true));
            var grid = new Grid { ColumnSpacing = 12, RowSpacing = 4 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Put(grid, Ui.Text(_l["studio.captionTitles.language"], dim: true), 0, 0);
            Put(grid, Ui.Text(_l["studio.captionTitles.current"], dim: true), 1, 0);
            Put(grid, Ui.Text(_l["studio.captionTitles.suggested"], dim: true), 2, 0);
            var at = 1;
            foreach (var language in BulkRename.Languages)
            {
                var current = row.Current.TryGetValue(language, out var c) ? c : null;
                var suggested = row.Suggestion.TryGetValue(language, out var s) ? s : null;
                if (current == null && suggested == null) continue;
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Put(grid, Ui.Text(_l["studio.captionTitles." + language]), 0, at);
                var before = Ui.Text(current ?? "—");
                before.FlowDirection = Direction(language);
                var after = Ui.Text(suggested ?? "—");
                after.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
                after.FlowDirection = Direction(language);
                Put(grid, before, 1, at);
                Put(grid, after, 2, at);
                at++;
            }

            card.Children.Add(grid);
            _body.Children.Add(card);
        }

        Pagination();
        _footer.Children.Add(Ui.Button(_l["studio.captionTitles.cancel"], () => _dialog.Hide()));
        var confirm = Ui.Button(_l["studio.captionTitles.confirm"], () => _vm.ApplyAsync(), accent: true, id: "CaptionTitlesConfirm");
        confirm.IsEnabled = _vm.CanApply;
        _footer.Children.Add(confirm);
    }

    private static void Put(Grid grid, FrameworkElement e, int column, int row)
    {
        Grid.SetColumn(e, column);
        Grid.SetRow(e, row);
        grid.Children.Add(e);
    }

    private void RenderJob(CaptionTitleJob job)
    {
        if (job.IsRunning)
        {
            var text = _l.Format("studio.captionTitles.progress", job.Items.Count, job.Total);
            _body.Children.Add(Ui.Text(text));
            var bar = new ProgressBar { Maximum = Math.Max(1, job.Total), Value = job.Items.Count };
            AutomationProperties.SetName(bar, text);
            _body.Children.Add(bar);
            _footer.Children.Add(Ui.Button(_l["studio.captionTitles.done"], () => _dialog.Hide()));
            return;
        }

        var counts = new List<string> { _l.Format("studio.captionTitles.replaced", _vm.Replaced), _l.Format("studio.captionTitles.skipped", _vm.Absent) };
        if (_vm.Failures > 0) counts.Add(_l.Format("studio.captionTitles.failedCount", _vm.Failures));
        _body.Children.Add(Ui.Heading(string.Join("   ", counts)));
        if (job.Status is "failed" or "cancelled") _body.Children.Add(Ui.Text(_l["studio.captionTitles.failed"]));
        if (job.Items.Count > 0)
        {
            var toggle = new ToggleButton { Content = _l["studio.captionTitles.details"], IsChecked = _details };
            toggle.Click += (_, _) =>
            {
                _details = toggle.IsChecked == true;
                Render();
            };
            _body.Children.Add(toggle);
        }

        if (_details)
        {
            foreach (var item in job.Items.Skip(_vm.Page * CaptionTitlesViewModel.PageSize).Take(CaptionTitlesViewModel.PageSize))
            {
                var row = new Grid { ColumnSpacing = 8 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var name = Ui.Text(_label(item.VideoId));
                name.VerticalAlignment = VerticalAlignment.Center;
                row.Children.Add(name);
                FrameworkElement end;
                if (item.Status == "replaced" && !_vm.IsUndone(item.VideoId))
                {
                    var undo = Ui.Button(_l["studio.captionTitles.undo"], () => _vm.UndoAsync(item.VideoId), name: _l.JoinWrapped(_l["studio.captionTitles.undo"], _label(item.VideoId)));
                    undo.IsEnabled = !_vm.Busy;
                    end = undo;
                }
                else
                {
                    end = Ui.Text(item.Status == "replaced" ? _l["studio.captionTitles.undone"] : _l["studio.captionTitles." + item.Status], dim: true);
                }

                Grid.SetColumn(end, 1);
                row.Children.Add(end);
                _body.Children.Add(row);
            }

            Pagination();
        }

        if (_vm.CanRetry)
        {
            var retry = Ui.Button(_l["studio.captionTitles.retry"], () => _vm.RetryAsync());
            retry.IsEnabled = !_vm.Busy;
            _footer.Children.Add(retry);
        }

        _footer.Children.Add(Ui.Button(_l["studio.captionTitles.done"], () => _dialog.Hide(), accent: true));
    }

    private void Pagination()
    {
        if (_vm.Pages <= 1) return;
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var previous = Ui.Button(_l["studio.captionTitles.previous"], () => _vm.Page--);
        previous.IsEnabled = _vm.Page > 0;
        var page = new TextBlock { Text = _l.Format("studio.captionTitles.page", _vm.Page + 1, _vm.Pages), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        var next = Ui.Button(_l["studio.captionTitles.next"], () => _vm.Page++);
        next.IsEnabled = _vm.Page + 1 < _vm.Pages;
        Put(row, previous, 0, 0);
        Put(row, page, 1, 0);
        Put(row, next, 2, 0);
        _body.Children.Add(row);
    }
}
