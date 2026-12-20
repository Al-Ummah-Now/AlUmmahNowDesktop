using AlUmmahNow.App.I18n;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.CoreBridge.Duplicates;

namespace AlUmmahNow.Studio.Linux;

/// <summary>
/// Reusable GTK view for <see cref="PlaylistDuplicatesViewModel"/> (Studio playlist editor › Find duplicates).
/// </summary>
public sealed class PlaylistDuplicatesView
{
    private readonly Localizer _l;
    private readonly PlaylistDuplicatesViewModel _vm;
    private readonly Action _onClose;
    private readonly Gtk.Box _root = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
    private readonly Gtk.Box _jobsBox = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
    private readonly Gtk.Label _error = Ui.Label("");
    private readonly Gtk.Button _retryLoad;
    private readonly Gtk.Label _status = Ui.Label("", dim: true);
    private readonly Gtk.Box _list = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
    private readonly Gtk.Button _more;
    private readonly Gtk.Button _remove;

    public PlaylistDuplicatesView(Localizer l, PlaylistDuplicatesViewModel vm, Action onClose)
    {
        _l = l;
        _vm = vm;
        _onClose = onClose;

        var head = Gtk.Box.New(Gtk.Orientation.Horizontal, 10);
        var heading = Ui.CardTitle(l["duplicates.playlist.heading"]);
        heading.SetHexpand(true);
        head.Append(heading);
        var close = Ui.Button(l["duplicates.close"], _onClose, "flat");
        Ui.SayButton(close, l["duplicates.close"]);
        head.Append(close);
        _root.Append(head);

        _root.Append(_jobsBox);
        _error.AddCssClass("error");
        _root.Append(_error);
        _retryLoad = Ui.Button(l["duplicates.retry"], () => _ = _vm.LoadAsync());
        _retryLoad.SetHalign(Gtk.Align.Start);
        _root.Append(_retryLoad);
        _root.Append(_status);
        _root.Append(_list);

        _more = Ui.Button(l["duplicates.loadMore"], () => _ = _vm.LoadAsync(more: true));
        _more.SetHalign(Gtk.Align.Center);
        _root.Append(_more);

        var footer = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        footer.SetHalign(Gtk.Align.End);
        _remove = Ui.Button(l["duplicates.removeDuplicates"], () => _ = _vm.RemoveSelectedAsync(), "destructive-action");
        Ui.SayButton(_remove, l["duplicates.removeDuplicates"]);
        footer.Append(_remove);
        _root.Append(footer);

        Root = Ui.Card(_root);
        _vm.PropertyChanged += (_, _) => Render();
        Render();
    }

    public Gtk.Widget Root { get; }

    private void Render()
    {
        Ui.Clear(_jobsBox);
        foreach (var job in _vm.ActiveJobs)
        {
            var banner = Gtk.Box.New(Gtk.Orientation.Horizontal, 10);
            banner.AddCssClass("dup-job-banner");
            var label = Ui.Label(_l.Join(DuplicateText.JobKind(_l, job.Kind), DuplicateText.JobStatus(_l, job)));
            label.SetHexpand(true);
            banner.Append(label);
            _jobsBox.Append(banner);
        }

        if (_vm.FailedJob is { } failed)
        {
            var banner = Gtk.Box.New(Gtk.Orientation.Horizontal, 10);
            banner.AddCssClass("dup-job-banner");
            banner.AddCssClass("failed");
            var label = Ui.Label(_l.Join(DuplicateText.JobKind(_l, failed.Kind), DuplicateText.JobStatus(_l, failed)));
            label.SetHexpand(true);
            banner.Append(label);
            if (_vm.CanRetryFailedJob)
            {
                var retry = Ui.Button(_l["duplicates.retry"], () => _ = _vm.RetryFailedJobAsync());
                Ui.SayButton(retry, _l["duplicates.retry"]);
                banner.Append(retry);
            }
            _jobsBox.Append(banner);
        }
        _jobsBox.SetVisible(_vm.ActiveJobs.Count > 0 || _vm.FailedJob != null);

        Ui.Status(_error, _vm.ErrorKey is { } errKey ? _l[errKey] : null);
        _retryLoad.SetVisible(_vm.LoadFailed);
        Ui.Status(_status, _vm.IsLoading ? _l["duplicates.loading"] : _vm.IsEmpty ? _l["duplicates.emptyEntries"] : null);
        _more.SetVisible(!string.IsNullOrEmpty(_vm.NextCursor) && !_vm.IsLoading);
        _more.SetSensitive(!_vm.IsLoadingMore);
        _remove.SetVisible(_vm.Groups.Count > 0);
        _remove.SetSensitive(_vm.CanRemove);
        _remove.SetLabel(_vm.SelectedRemovalCount > 0
            ? _l["duplicates.removeDuplicates"] + " (" + _l.Number(_vm.SelectedRemovalCount) + ")"
            : _l["duplicates.removeDuplicates"]);

        Ui.Clear(_list);
        foreach (var group in _vm.Groups) _list.Append(GroupCard(group));
    }

    private Gtk.Widget GroupCard(DuplicatePlaylistGroup group)
    {
        var box = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
        var header = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        header.Append(Ui.Thumbnail(group.Available ? group.Video?.ThumbnailUrl : null, 96, 54));

        var info = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
        info.SetHexpand(true);
        info.SetValign(Gtk.Align.Center);
        var titleText = group.Available && group.Video != null
            ? group.Video.TitleFor(_l.Language)
            : _l["duplicates.playlist.unavailableVideo"];
        var title = Ui.VideoTitle(Localizer.Isolate(titleText));
        title.AddCssClass("heading");
        info.Append(title);
        if (group.Available && group.Video?.DurationSeconds is double dur)
            info.Append(Ui.Label(_l.Duration(dur), dim: true));
        header.Append(info);
        box.Append(header);

        var keeperId = _vm.KeeperOf(group.VideoId);
        foreach (var entry in group.Entries)
        {
            var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 10);
            var isKeeper = entry.Id == keeperId;
            var posText = _l.Format("duplicates.playlist.position", entry.Position);
            var addedText = entry.AddedAt is DateTimeOffset added
                ? _l.Format("duplicates.playlist.addedAt", _l.Date(added))
                : _l["duplicates.compare.unavailable"];
            var details = Ui.Label(_l.Join(posText, addedText), dim: !isKeeper);
            details.SetHexpand(true);
            details.SetValign(Gtk.Align.Center);
            row.Append(details);

            if (isKeeper)
            {
                var badge = Gtk.Box.New(Gtk.Orientation.Horizontal, 6);
                badge.AddCssClass("dup-kept-status");
                badge.SetValign(Gtk.Align.Center);
                var icon = Gtk.Image.NewFromIconName("aun-object-select-symbolic");
                icon.SetPixelSize(14);
                badge.Append(icon);
                badge.Append(Gtk.Label.New(_l["duplicates.playlist.keptEntry"]));
                Ui.Say(badge, _l["duplicates.playlist.keptEntry"]);
                row.Append(badge);
            }
            else
            {
                var keepBtn = Ui.Button(_l["duplicates.playlist.keepEntry"], () => _vm.SetKeeper(group.VideoId, entry.Id));
                Ui.SayButton(keepBtn, _l["duplicates.playlist.keepEntry"] + ": " + posText);
                row.Append(keepBtn);

                var check = Gtk.CheckButton.NewWithLabel(_l["duplicates.playlist.removeEntry"]);
                check.SetActive(_vm.IsSelectedForRemoval(group.VideoId, entry.Id));
                Ui.Say(check, _l["duplicates.playlist.removeEntry"] + ": " + posText);
                check.OnToggled += (_, _) => _vm.ToggleRemove(group.VideoId, entry.Id);
                row.Append(check);
            }

            box.Append(row);
        }

        return Ui.Card(box);
    }
}
