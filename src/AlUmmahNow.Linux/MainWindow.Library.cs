using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.CoreBridge.Duplicates;

namespace AlUmmahNow.Linux;

/// <summary>
/// Signed-in viewer library ("You"): Watch later and personal playlists with "Remove duplicates"
/// gated by the <c>duplicates</c> key in GET /api/me/features (AUN-DUPLICATES).
/// </summary>
public sealed partial class MainWindow
{
    private ViewerLibraryViewModel _library = null!;
    private bool _libraryLoaded;

    public ViewerLibraryViewModel Library => _library;

    private void InitLibrary(IViewerLibraryApi libraryApi, IDuplicatesApi duplicatesApi)
    {
        _library = new ViewerLibraryViewModel(libraryApi, duplicatesApi, _auth);
        _library.PropertyChanged += (_, _) =>
        {
            if (_navigator.Current is Route.Library) Render();
        };
    }

    private Gtk.Widget BuildLibrary(Route.Library route)
    {
        if (!_libraryLoaded)
        {
            _libraryLoaded = true;
            _page.After(() => _ = LoadLibraryForRouteAsync(route));
        }

        var scroll = Gtk.ScrolledWindow.New();
        scroll.SetVexpand(true);
        scroll.SetHexpand(true);
        var column = Gtk.Box.New(Gtk.Orientation.Vertical, 16);
        column.SetMarginTop(18);
        column.SetMarginBottom(24);
        column.SetMarginStart(24);
        column.SetMarginEnd(24);
        scroll.SetChild(column);

        var heading = Gtk.Label.New(_localizer["viewer.nav.managePlaylists"]);
        heading.SetHalign(Gtk.Align.Start);
        heading.AddCssClass("title-1");
        column.Append(heading);

        if (!_library.IsSignedIn)
        {
            var prompt = Gtk.Label.New(_localizer["duplicates.library.signInPrompt"]);
            prompt.SetHalign(Gtk.Align.Start);
            prompt.SetWrap(true);
            prompt.AddCssClass("dim-label");
            column.Append(prompt);
            var signIn = Gtk.Button.NewWithLabel(_localizer["auth.signIn"]);
            signIn.AddCssClass("suggested-action");
            signIn.SetHalign(Gtk.Align.Start);
            signIn.OnClicked += async (_, _) => await _auth.SignInAsync();
            column.Append(signIn);
            return scroll;
        }

        if (_search?.Subscriptions is { } subscriptions)
        {
            var channels = SearchButton(_localizer["viewer.subscriptions.all"], subscriptions.OpenAll);
            channels.SetHalign(Gtk.Align.Start);
            column.Append(channels);
        }

        if (_library.IsLoading)
        {
            var loading = Gtk.Label.New(_localizer["duplicates.loading"]);
            loading.SetHalign(Gtk.Align.Start);
            loading.AddCssClass("dim-label");
            column.Append(loading);
            return scroll;
        }

        if (_library.LoadFailed)
        {
            var err = Gtk.Label.New(_localizer["duplicates.error.unknown"]);
            err.SetHalign(Gtk.Align.Start);
            column.Append(err);
            var retry = Gtk.Button.NewWithLabel(_localizer["duplicates.retry"]);
            retry.AddCssClass("suggested-action");
            retry.SetHalign(Gtk.Align.Start);
            retry.OnClicked += (_, _) => _ = _library.LoadAsync();
            column.Append(retry);
            return scroll;
        }

        if (_library.ActiveCleanup is { } cleanup)
        {
            column.Append(BuildCleanupPanel(cleanup));
        }

        if (_library.Collections.Count == 0)
        {
            var empty = Gtk.Label.New(_localizer["duplicates.library.empty"]);
            empty.SetHalign(Gtk.Align.Start);
            empty.AddCssClass("dim-label");
            column.Append(empty);
            return scroll;
        }

        foreach (var col in _library.Collections)
        {
            column.Append(BuildCollectionRow(col));
        }

        return scroll;
    }

    private async Task LoadLibraryForRouteAsync(Route.Library route)
    {
        await _library.LoadAsync();
        if (!string.IsNullOrEmpty(route.OpenCollectionId) && _library.CanRemoveDuplicates)
        {
            var match = _library.Collections.FirstOrDefault(c => c.Id == route.OpenCollectionId);
            if (match != null)
            {
                await OpenLibraryCleanupAsync(match);
            }
        }
        Render();
    }

    private async Task OpenLibraryCleanupAsync(ViewerLibraryCollection col)
    {
        var vm = await _library.OpenCleanupAsync(col, col.TitleFor(_localizer.Language));
        if (vm != null)
        {
            vm.Confirm = (key, args) => AskLibraryConfirmAsync(key, args);
            vm.PropertyChanged += (_, _) =>
            {
                if (_navigator.Current is Route.Library) Render();
            };
            Render();
        }
    }

    private Task<bool> AskLibraryConfirmAsync(string key, object[] args)
    {
        var done = new TaskCompletionSource<bool>();
        var heading = DuplicateText.ConfirmHeading(_localizer, key, args);
        var body = _localizer[key];
        var ok = _localizer[key + ".ok"];
        var dialog = Adw.AlertDialog.New(heading, body);
        dialog.AddResponse("cancel", _localizer["common.cancel"]);
        dialog.AddResponse("confirm", ok);
        dialog.SetResponseAppearance("confirm", Adw.ResponseAppearance.Destructive);
        dialog.SetDefaultResponse("cancel");
        dialog.SetCloseResponse("cancel");
        dialog.OnResponse += (_, a) => done.TrySetResult(a.Response == "confirm");
        dialog.Present(_window);
        return done.Task;
    }

    private Gtk.Widget BuildCollectionRow(ViewerLibraryCollection col)
    {
        var card = Gtk.Box.New(Gtk.Orientation.Horizontal, 14);
        card.AddCssClass("update-card");
        card.SetMarginTop(2);
        card.SetMarginBottom(2);

        var info = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
        info.SetHexpand(true);
        info.SetValign(Gtk.Align.Center);

        var titleText = col.CollectionType == DuplicatePlaylistCollectionType.WatchLater
            ? _localizer["duplicates.library.watchLater"]
            : col.TitleFor(_localizer.Language);
        var title = Gtk.Label.New(Localizer.Isolate(titleText));
        title.SetHalign(Gtk.Align.Start);
        title.AddCssClass("title-4");
        info.Append(title);

        var meta = Gtk.Label.New(DuplicateText.VideosCount(_localizer, col.VideoCount));
        meta.SetHalign(Gtk.Align.Start);
        meta.AddCssClass("dim-label");
        info.Append(meta);
        var openCollection = Gtk.Button.New();
        openCollection.SetChild(info);
        openCollection.SetHexpand(true);
        openCollection.OnClicked += (_, _) => _navigator.Push(col.CollectionType == DuplicatePlaylistCollectionType.WatchLater
            ? new Route.Collection(AlUmmahNow.CoreBridge.ViewerCollection.WatchLater) : new Route.Playlist(col.Id));
        card.Append(openCollection);

        if (_library.CanRemoveDuplicates)
        {
            var clean = Gtk.Button.NewWithLabel(_localizer["duplicates.removeDuplicates"]);
            clean.AddCssClass("library-action");
            clean.SetValign(Gtk.Align.Center);
            clean.SetTooltipText(_localizer["duplicates.removeDuplicates"] + ": " + titleText);
            clean.OnClicked += (_, _) => _ = OpenLibraryCleanupAsync(col);
            card.Append(clean);
        }

        return card;
    }

    private Gtk.Widget BuildCleanupPanel(PlaylistDuplicatesViewModel vm)
    {
        var card = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
        card.AddCssClass("update-card");

        var head = Gtk.Box.New(Gtk.Orientation.Horizontal, 10);
        var heading = Gtk.Label.New(_localizer.Join(vm.Title, _localizer["duplicates.playlist.heading"]));
        heading.SetHalign(Gtk.Align.Start);
        heading.SetHexpand(true);
        heading.AddCssClass("title-3");
        head.Append(heading);

        var close = Gtk.Button.NewWithLabel(_localizer["duplicates.close"]);
        close.AddCssClass("flat");
        close.OnClicked += (_, _) =>
        {
            _library.CloseCleanup();
            Render();
        };
        head.Append(close);
        card.Append(head);

        foreach (var job in vm.ActiveJobs)
        {
            var banner = Gtk.Label.New(_localizer.Join(DuplicateText.JobKind(_localizer, job.Kind), DuplicateText.JobStatus(_localizer, job)));
            banner.SetHalign(Gtk.Align.Start);
            banner.SetWrap(true);
            card.Append(banner);
        }

        if (vm.FailedJob is { } failed)
        {
            var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
            var msg = Gtk.Label.New(_localizer.Join(DuplicateText.JobKind(_localizer, failed.Kind), DuplicateText.JobStatus(_localizer, failed)));
            msg.SetHalign(Gtk.Align.Start);
            msg.SetHexpand(true);
            msg.SetWrap(true);
            row.Append(msg);
            if (vm.CanRetryFailedJob)
            {
                var retry = Gtk.Button.NewWithLabel(_localizer["duplicates.retry"]);
                retry.OnClicked += (_, _) => _ = vm.RetryFailedJobAsync();
                row.Append(retry);
            }
            card.Append(row);
        }

        if (vm.ErrorKey is { } errKey)
        {
            var err = Gtk.Label.New(_localizer[errKey]);
            err.SetHalign(Gtk.Align.Start);
            err.SetWrap(true);
            card.Append(err);
        }

        if (vm.IsLoading)
        {
            var loading = Gtk.Label.New(_localizer["duplicates.loading"]);
            loading.SetHalign(Gtk.Align.Start);
            loading.AddCssClass("dim-label");
            card.Append(loading);
        }
        else if (vm.IsEmpty)
        {
            var empty = Gtk.Label.New(_localizer["duplicates.emptyEntries"]);
            empty.SetHalign(Gtk.Align.Start);
            empty.AddCssClass("dim-label");
            card.Append(empty);
        }
        else
        {
            foreach (var group in vm.Groups)
            {
                var gbox = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
                var gtitle = group.Available && group.Video != null
                    ? group.Video.TitleFor(_localizer.Language)
                    : _localizer["duplicates.playlist.unavailableVideo"];
                var label = Gtk.Label.New(Localizer.Isolate(gtitle));
                label.SetHalign(Gtk.Align.Start);
                label.AddCssClass("heading");
                gbox.Append(label);

                var keeperId = vm.KeeperOf(group.VideoId);
                foreach (var entry in group.Entries)
                {
                    var erow = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
                    var isKeeper = entry.Id == keeperId;
                    var pos = _localizer.Format("duplicates.playlist.position", entry.Position);
                    var added = entry.AddedAt is DateTimeOffset at
                        ? _localizer.Format("duplicates.playlist.addedAt", _localizer.Date(at))
                        : _localizer["duplicates.compare.unavailable"];
                    var info = Gtk.Label.New(_localizer.Join(pos, added));
                    info.SetHalign(Gtk.Align.Start);
                    info.SetHexpand(true);
                    if (!isKeeper) info.AddCssClass("dim-label");
                    erow.Append(info);

                    if (isKeeper)
                    {
                        var kept = Gtk.Box.New(Gtk.Orientation.Horizontal, 6);
                        kept.AddCssClass("aun-status-badge");
                        kept.SetValign(Gtk.Align.Center);
                        var icon = Gtk.Image.NewFromIconName("aun-object-select-symbolic");
                        icon.SetPixelSize(14);
                        kept.Append(icon);
                        kept.Append(Gtk.Label.New(_localizer["duplicates.playlist.keptEntry"]));
                        erow.Append(kept);
                    }
                    else
                    {
                        var keepBtn = Gtk.Button.NewWithLabel(_localizer["duplicates.playlist.keepEntry"]);
                        keepBtn.AddCssClass("library-action");
                        keepBtn.OnClicked += (_, _) => vm.SetKeeper(group.VideoId, entry.Id);
                        erow.Append(keepBtn);

                        var check = Gtk.CheckButton.NewWithLabel(_localizer["duplicates.playlist.removeEntry"]);
                        check.SetActive(vm.IsSelectedForRemoval(group.VideoId, entry.Id));
                        check.OnToggled += (_, _) => vm.ToggleRemove(group.VideoId, entry.Id);
                        erow.Append(check);
                    }

                    gbox.Append(erow);
                }

                card.Append(gbox);
            }

            var actions = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
            actions.SetHalign(Gtk.Align.End);
            var remove = Gtk.Button.NewWithLabel(vm.SelectedRemovalCount > 0
                ? _localizer["duplicates.removeDuplicates"] + " (" + _localizer.Number(vm.SelectedRemovalCount) + ")"
                : _localizer["duplicates.removeDuplicates"]);
            remove.AddCssClass("destructive-action");
            remove.SetSensitive(vm.CanRemove);
            remove.OnClicked += (_, _) => _ = vm.RemoveSelectedAsync();
            actions.Append(remove);
            card.Append(actions);
        }

        return card;
    }
}
