using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Theme;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.CoreBridge.Duplicates;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

namespace AlUmmahNow.Studio.WindowsApp;

/// <summary>
/// Reusable WinUI view for <see cref="PlaylistDuplicatesViewModel"/> (Studio playlist editor › Find duplicates).
/// </summary>
internal sealed class PlaylistDuplicatesView
{
    private readonly Localizer _l;
    private readonly PlaylistDuplicatesViewModel _vm;
    private readonly Action _onClose;
    private readonly StackPanel _jobs = new() { Spacing = 8 };
    private readonly InfoBar _error = Ui.Bar(InfoBarSeverity.Error);
    private readonly Button _retryLoad;
    private readonly TextBlock _status = Ui.Text("", dim: true);
    private readonly StackPanel _list = new() { Spacing = 10 };
    private readonly Button _more;
    private readonly Button _remove;

    public PlaylistDuplicatesView(Localizer l, PlaylistDuplicatesViewModel vm, Action onClose)
    {
        _l = l;
        _vm = vm;
        _onClose = onClose;

        var body = new StackPanel { Spacing = 10 };
        var head = new Grid { ColumnSpacing = 12 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var heading = Ui.Heading(l["duplicates.playlist.heading"]);
        heading.Margin = new Thickness(0);
        head.Children.Add(heading);
        var close = Ui.Button(l["duplicates.close"], _onClose, id: "PlaylistDuplicatesClose");
        Grid.SetColumn(close, 1);
        head.Children.Add(close);
        body.Children.Add(head);

        body.Children.Add(_jobs);
        body.Children.Add(_error);
        _retryLoad = Ui.Button(l["duplicates.retry"], () => _vm.LoadAsync(), id: "PlaylistDuplicatesRetry");
        body.Children.Add(_retryLoad);
        body.Children.Add(_status);
        body.Children.Add(_list);

        _more = Ui.Button(l["duplicates.loadMore"], () => _vm.LoadAsync(more: true));
        _more.HorizontalAlignment = HorizontalAlignment.Center;
        body.Children.Add(_more);

        _remove = Ui.Button(l["duplicates.removeDuplicates"], () => _vm.RemoveSelectedAsync(), accent: true, id: "PlaylistDuplicatesRemove");
        var footer = Ui.Row();
        footer.Children.Add(_remove);

        Root = LanternGlass.Card(body, footer);
        _vm.PropertyChanged += (_, _) => Render();
        Render();
    }

    public FrameworkElement Root { get; }

    private void Render()
    {
        _jobs.Children.Clear();
        foreach (var job in _vm.ActiveJobs)
        {
            var bar = Ui.Bar(InfoBarSeverity.Informational);
            Ui.Show(bar, _l.Join(DuplicateText.JobKind(_l, job.Kind), DuplicateText.JobStatus(_l, job)));
            _jobs.Children.Add(bar);
        }

        if (_vm.FailedJob is { } failed)
        {
            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var bar = Ui.Bar(InfoBarSeverity.Error);
            Ui.Show(bar, _l.Join(DuplicateText.JobKind(_l, failed.Kind), DuplicateText.JobStatus(_l, failed)));
            row.Children.Add(bar);
            if (_vm.CanRetryFailedJob)
            {
                var retry = Ui.Button(_l["duplicates.retry"], () => _vm.RetryFailedJobAsync(), id: "PlaylistDuplicatesJobRetry");
                retry.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(retry, 1);
                row.Children.Add(retry);
            }
            _jobs.Children.Add(row);
        }
        _jobs.Visibility = _jobs.Children.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        Ui.Show(_error, _vm.ErrorKey is { } errKey ? _l[errKey] : null);
        _retryLoad.Visibility = _vm.LoadFailed ? Visibility.Visible : Visibility.Collapsed;
        Ui.Status(_status, _vm.IsLoading ? _l["duplicates.loading"] : _vm.IsEmpty ? _l["duplicates.emptyEntries"] : null);
        _more.Visibility = !string.IsNullOrEmpty(_vm.NextCursor) && !_vm.IsLoading ? Visibility.Visible : Visibility.Collapsed;
        _more.IsEnabled = !_vm.IsLoadingMore;

        _remove.Visibility = _vm.Groups.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _remove.IsEnabled = _vm.CanRemove;
        _remove.Content = _vm.SelectedRemovalCount > 0
            ? _l["duplicates.removeDuplicates"] + " (" + _l.Number(_vm.SelectedRemovalCount) + ")"
            : _l["duplicates.removeDuplicates"];

        _list.Children.Clear();
        foreach (var group in _vm.Groups) _list.Children.Add(GroupCard(group));
    }

    private FrameworkElement GroupCard(DuplicatePlaylistGroup group)
    {
        var box = new StackPanel { Spacing = 8 };
        var head = new Grid { ColumnSpacing = 12 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.Children.Add(PlaylistsPage.Thumb(group.Available ? group.Video?.ThumbnailUrl : null, 96, 54));

        var info = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        var titleText = group.Available && group.Video != null
            ? group.Video.TitleFor(_l.Language)
            : _l["duplicates.playlist.unavailableVideo"];
        var title = new TextBlock { Text = Localizer.Isolate(titleText), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.DetectFromContent };
        info.Children.Add(title);
        if (group.Available && group.Video?.DurationSeconds is double dur)
            info.Children.Add(Ui.Text(_l.Duration(dur), dim: true));
        Grid.SetColumn(info, 1);
        head.Children.Add(info);
        box.Children.Add(head);

        var keeperId = _vm.KeeperOf(group.VideoId);
        foreach (var entry in group.Entries)
        {
            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var isKeeper = entry.Id == keeperId;
            var posText = _l.Format("duplicates.playlist.position", entry.Position);
            var addedText = entry.AddedAt is DateTimeOffset added
                ? _l.Format("duplicates.playlist.addedAt", _l.Date(added))
                : _l["duplicates.compare.unavailable"];
            var details = Ui.Text(_l.Join(posText, addedText), dim: !isKeeper);
            details.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(details);

            var controls = Ui.Row(8);
            controls.VerticalAlignment = VerticalAlignment.Center;
            if (isKeeper)
            {
                var keptRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
                keptRow.Children.Add(new FontIcon
                {
                    Glyph = "\uE73E",
                    FontSize = 12,
                    Foreground = LanternGlass.Brush(LanternGlass.GoldEdge, HighContrastRole.HighlightText),
                    VerticalAlignment = VerticalAlignment.Center,
                });
                keptRow.Children.Add(new TextBlock
                {
                    Text = _l["duplicates.playlist.keptEntry"],
                    FontSize = 12,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = LanternGlass.Brush(LanternGlass.GoldEdge, HighContrastRole.HighlightText),
                    VerticalAlignment = VerticalAlignment.Center,
                });
                var badge = new Border
                {
                    CornerRadius = new CornerRadius(12),
                    Padding = new Thickness(10, 4, 10, 4),
                    BorderThickness = new Thickness(0),
                    Background = LanternGlass.Brush(global::Windows.UI.Color.FromArgb(44, 0xF4, 0xAE, 0x3A), HighContrastRole.Highlight),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = keptRow,
                };
                AutomationProperties.SetName(badge, _l["duplicates.playlist.keptEntry"]);
                controls.Children.Add(badge);
            }
            else
            {
                controls.Children.Add(Ui.Button(_l["duplicates.playlist.keepEntry"], () => _vm.SetKeeper(group.VideoId, entry.Id), name: _l["duplicates.playlist.keepEntry"] + ": " + posText));
                var check = new CheckBox
                {
                    Content = _l["duplicates.playlist.removeEntry"],
                    IsChecked = _vm.IsSelectedForRemoval(group.VideoId, entry.Id),
                    MinWidth = 0,
                };
                AutomationProperties.SetName(check, _l["duplicates.playlist.removeEntry"] + ": " + posText);
                check.Click += (_, _) => _vm.ToggleRemove(group.VideoId, entry.Id);
                controls.Children.Add(check);
            }

            Grid.SetColumn(controls, 1);
            row.Children.Add(controls);
            box.Children.Add(row);
        }

        return LanternGlass.Card(box);
    }
}
