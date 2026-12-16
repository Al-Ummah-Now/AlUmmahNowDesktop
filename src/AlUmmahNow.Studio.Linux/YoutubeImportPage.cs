using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.YoutubeImport;

namespace AlUmmahNow.Studio.Linux;

/// <summary>
/// Studio → Move from YouTube (web YoutubeImportTab): connect, choose videos, add the Google Takeout files, check the
/// matches, import. The view model holds the wizard; this page draws its step again whenever it changes.
/// </summary>
public sealed class YoutubeImportPage
{
    private const int ThumbWidth = 128, ThumbHeight = 72;

    private readonly Localizer _l;
    private readonly YoutubeImportViewModel _vm;
    private readonly Gtk.Window _window;
    private readonly YoutubeImportLinks _links;
    private readonly Action _showVideos;
    private readonly Gtk.Box _stepper = Gtk.Box.New(Gtk.Orientation.Horizontal, 6);
    private readonly Gtk.Box _body = Gtk.Box.New(Gtk.Orientation.Vertical, 14);
    private readonly Gtk.SearchEntry _search = Gtk.SearchEntry.New();
    private readonly Dictionary<string, Gdk.Texture> _thumbs = new(StringComparer.Ordinal);
    private string _pickTab = "videos";
    private bool _pending;
    private bool _syncing;

    public YoutubeImportPage(Localizer l, YoutubeImportViewModel vm, Gtk.Window window, YoutubeImportLinks links, Action showVideos)
    {
        _l = l;
        _vm = vm;
        _window = window;
        _links = links;
        _showVideos = showVideos;
        Root = Gtk.ScrolledWindow.New();
        var page = Ui.Page(14);
        Root.SetChild(page);

        var hero = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
        hero.Append(Ui.Heading(l["studio.youtube.title"]));
        hero.Append(Ui.Label(l["studio.youtube.intro"], dim: true));
        page.Append(hero);
        Ui.Say(_stepper, l["studio.youtube.steps.label"]);
        page.Append(_stepper);
        page.Append(_body);

        _search.SetPlaceholderText(l["studio.youtube.pick.search"]);
        Ui.Say(_search, l["studio.youtube.pick.search"]);
        _search.SetHexpand(true);
        _search.OnSearchChanged += (_, _) =>
        {
            if (!_syncing) _vm.SetQuery(_search.GetText());
        };

        _vm.Changed += (_, _) => Later();
        Render();
    }

    public Gtk.ScrolledWindow Root { get; }

    /// <summary>The cancel confirmation is open (review scene).</summary>
    public bool CancelAsked { get; private set; }

    /// <summary>The review scene <c>youtube-cancel</c>: the confirmation over the Import step.</summary>
    public void RunScene(string scene)
    {
        if (scene == "youtube-cancel") _ = CancelAsync();
    }

    /// <summary>Many changes in a row (an upload's progress) draw once.</summary>
    private void Later()
    {
        if (_pending) return;
        _pending = true;
        GLib.Functions.IdleAdd(0, () =>
        {
            _pending = false;
            Render();
            return false;
        });
    }

    private void Render()
    {
        RenderStepper();
        if (_search.GetParent() is Gtk.Box holder) holder.Remove(_search);
        Ui.Clear(_body);
        switch (_vm.Load)
        {
            case ImportLoad.Loading:
                var spinner = Gtk.Spinner.New();
                spinner.Start();
                spinner.SetHalign(Gtk.Align.Start);
                _body.Append(spinner);
                return;
            case ImportLoad.Failed:
                if (_vm.IsHidden) return;
                var failed = Gtk.Box.New(Gtk.Orientation.Vertical, 10);
                var message = Ui.Label(_l[_vm.LoadErrorKey ?? "studio.youtube.errors.load"]);
                message.AddCssClass("error");
                failed.Append(message);
                var retry = Ui.Button(_l["studio.shell.retry"], () => _ = _vm.LoadAsync());
                retry.SetHalign(Gtk.Align.Start);
                failed.Append(retry);
                _body.Append(Ui.Card(failed));
                return;
        }

        switch (_vm.Step)
        {
            case ImportStep.Connect:
                RenderConnect();
                break;
            case ImportStep.Pick:
                RenderPick();
                break;
            case ImportStep.Files:
                _body.Append(Ui.Card(FilesPanel(resume: false)));
                break;
            case ImportStep.Review:
                RenderReview();
                break;
            case ImportStep.Import:
                RenderImport();
                break;
        }
    }

    // ------------------------------------------------------------------ pieces

    private string StepLabel(int index) =>
        _l.Format("studio.youtube.steps.current", index + 1, ImportWizard.Steps.Count, _l[ImportWizard.StepKey(ImportWizard.Steps[index])]);

    private void RenderStepper()
    {
        Ui.Clear(_stepper);
        var current = ImportWizard.Steps.ToList().IndexOf(_vm.Step);
        for (var i = 0; i < ImportWizard.Steps.Count; i++)
        {
            var state = i < current ? "done" : i == current ? "current" : "todo";
            var item = Gtk.Box.New(Gtk.Orientation.Horizontal, 6);
            var mark = Gtk.Label.New(state == "done" ? "✓" : _l.Number(i + 1));
            mark.SetSizeRequest(26, 26);
            mark.AddCssClass("studio-avatar");
            mark.AddCssClass(state == "current" ? "channel" : "person");
            item.Append(mark);
            var name = Gtk.Label.New(_l[ImportWizard.StepKey(ImportWizard.Steps[i])]);
            if (state == "current") name.AddCssClass("heading");
            else name.AddCssClass("dim-label");
            item.Append(name);
            Ui.Say(item, StepLabel(i));
            _stepper.Append(item);
            if (i < ImportWizard.Steps.Count - 1)
            {
                var line = Gtk.Separator.New(Gtk.Orientation.Horizontal);
                line.SetValign(Gtk.Align.Center);
                line.SetSizeRequest(28, -1);
                _stepper.Append(line);
            }
        }
    }

    private Gtk.Widget Thumb(string? url, double? seconds)
    {
        var frame = Gtk.Overlay.New();
        frame.SetSizeRequest(ThumbWidth, ThumbHeight);
        frame.SetValign(Gtk.Align.Center);
        frame.SetOverflow(Gtk.Overflow.Hidden);
        frame.AddCssClass("file-tile");
        frame.SetChild(Ui.FileTile(ThumbWidth, ThumbHeight));
        if (url is { Length: > 0 })
        {
            if (_thumbs.TryGetValue(url, out var known)) Show(known);
            else _ = LoadAsync(url);
        }

        if (seconds is { } s && s >= 0)
        {
            var length = Gtk.Label.New(_l.Duration(s));
            length.SetHalign(Gtk.Align.End);
            length.SetValign(Gtk.Align.End);
            length.SetMarginEnd(4);
            length.SetMarginBottom(4);
            length.AddCssClass("osd");
            length.AddCssClass("caption");
            length.SetDirection(Gtk.TextDirection.Ltr);
            frame.AddOverlay(length);
        }

        return frame;

        void Show(Gdk.Texture texture)
        {
            var picture = Gtk.Picture.NewForPaintable(texture);
            picture.SetContentFit(Gtk.ContentFit.Cover);
            picture.SetCanShrink(true);
            frame.AddOverlay(picture);
        }

        async Task LoadAsync(string address)
        {
            try
            {
                var texture = Gdk.Texture.NewFromBytes(GLib.Bytes.New(await Ui.ThumbnailBytesAsync(address)));
                _thumbs[address] = texture;
                Show(texture);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException or GLib.GException)
            {
                // The night tile stays.
            }
        }
    }

    private Gtk.Label Badge(string visibility, bool scheduled = false)
    {
        var badge = Gtk.Label.New(_l["studio.youtube.visibility." + (scheduled ? "scheduled" : visibility)]);
        badge.AddCssClass("caption");
        badge.AddCssClass(visibility == "public" && !scheduled ? "success" : "dim-label");
        return badge;
    }

    private static Gtk.Label Title(string text)
    {
        var title = Ui.Label(Localizer.Isolate(text));
        title.SetEllipsize(Pango.EllipsizeMode.End);
        title.SetLines(2);
        return title;
    }

    private Gtk.Label Error(string? key)
    {
        var label = Ui.Label(key == null ? "" : _l[key]);
        label.AddCssClass("error");
        label.SetVisible(key != null);
        return label;
    }

    private static Gtk.Box Row(int spacing = 10) => Gtk.Box.New(Gtk.Orientation.Horizontal, spacing);

    private static Gtk.Box Column(int spacing = 6) => Gtk.Box.New(Gtk.Orientation.Vertical, spacing);

    private static Gtk.Widget Footer(params Gtk.Widget[] items)
    {
        var bar = Row(8);
        bar.SetHalign(Gtk.Align.End);
        foreach (var item in items) bar.Append(item);
        return bar;
    }

    // ------------------------------------------------------------------ connect

    private void RenderConnect()
    {
        if (_vm.NoticeKey is { } notice)
        {
            var ok = Ui.Label(_l[notice]);
            ok.AddCssClass("success");
            _body.Append(ok);
        }

        var panel = Column(12);
        if (_vm.IsWaitingForBrowser)
        {
            panel.Append(Ui.CardTitle(_l["studio.youtube.connect.waitingTitle"]));
            var line = Row();
            var spinner = Gtk.Spinner.New();
            spinner.Start();
            line.Append(spinner);
            line.Append(Ui.Label(_l["studio.youtube.connect.waitingBody"], dim: true));
            panel.Append(line);
            var stop = Ui.Button(_l["studio.youtube.connect.stopWaiting"], _vm.StopWaiting);
            stop.SetHalign(Gtk.Align.Start);
            panel.Append(stop);
            _body.Append(Ui.Card(panel));
            return;
        }

        if (_vm.Current is { Status: "listing" } listing)
        {
            panel.Append(Ui.CardTitle(_l["studio.youtube.connect.readingTitle"]));
            panel.Append(Ui.Label(_l["studio.youtube.connect.readingBody"], dim: true));
            var channel = Row(12);
            channel.Append(Thumb(listing.YtChannel?.ThumbnailUrl, null));
            var who = Column(2);
            who.SetHexpand(true);
            if (listing.YtChannel != null)
            {
                who.Append(Ui.Label(_l["studio.youtube.connect.connectedAs"], dim: true));
                who.Append(Title(listing.YtChannel.Title));
                if (listing.YtChannel.VideoCount is { } count) who.Append(Ui.Label(_l.Format("studio.youtube.connect.videosCount", count), dim: true));
            }

            channel.Append(who);
            var spin = Gtk.Spinner.New();
            spin.Start();
            channel.Append(spin);
            panel.Append(channel);
            _body.Append(Ui.Card(panel));
            return;
        }

        panel.Append(Ui.CardTitle(_l["studio.youtube.connect.heading"]));
        panel.Append(Ui.Label(_l["studio.youtube.connect.body"], dim: true));
        var split = Row(20);
        var start = Column(10);
        start.SetHexpand(true);
        start.Append(Ui.Label(_l["studio.youtube.connect.whatWeRead"]));
        for (var i = 0; i < 3; i++)
        {
            var read = Row(8);
            var tick = Gtk.Image.NewFromIconName("aun-object-select-symbolic");
            tick.AddCssClass("success");
            read.Append(tick);
            read.Append(Ui.Label(_l["studio.youtube.connect.reads." + i]));
            start.Append(read);
        }

        if (_vm.CaptionsAvailable)
        {
            var captions = Row(12);
            var toggle = Gtk.Switch.New();
            toggle.SetValign(Gtk.Align.Start);
            toggle.SetActive(_vm.Captions);
            toggle.OnStateSet += (_, args) =>
            {
                _vm.Captions = args.State;
                return false;
            };
            Ui.Say(toggle, _l["studio.youtube.connect.captionsLabel"]);
            captions.Append(toggle);
            var text = Column(2);
            text.Append(Ui.Label(_l["studio.youtube.connect.captionsLabel"]));
            text.Append(Ui.Label(_l["studio.youtube.connect.captionsHelp"], dim: true));
            captions.Append(text);
            start.Append(Ui.Card(captions));
        }

        start.Append(Error(_vm.ConnectErrorKey == null ? null : "studio.youtube.errors." + _vm.ConnectErrorKey));
        var connect = Ui.Button(_l[_vm.IsConnecting ? "studio.youtube.connect.connecting" : _vm.ConnectErrorKey != null ? "studio.youtube.connect.again" : "studio.youtube.connect.button"],
            () => _ = _vm.ConnectAsync(), "suggested-action");
        connect.SetSensitive(!_vm.IsConnecting);
        connect.SetHalign(Gtk.Align.Start);
        start.Append(connect);
        split.Append(start);

        var note = Row(8);
        note.SetValign(Gtk.Align.Start);
        note.SetSizeRequest(300, -1);
        note.Append(Gtk.Image.NewFromIconName("aun-security-high-symbolic"));
        var noteText = Ui.Label(_l["studio.youtube.connect.revokeNote"], dim: true);
        noteText.SetMaxWidthChars(36);
        note.Append(noteText);
        split.Append(Ui.Card(note));
        panel.Append(split);
        _body.Append(Ui.Card(panel));
    }

    // ------------------------------------------------------------------ pick

    private void RenderPick()
    {
        var panel = Column(12);
        panel.Append(Ui.CardTitle(_l["studio.youtube.pick.heading"]));
        var stack = Gtk.Stack.New();
        stack.AddTitled(VideosTab(), "videos", _l["studio.youtube.pick.videosTab"] + " " + Localizer.Isolate(_l.Number(_vm.Items.Count)));
        stack.AddTitled(PlaylistsTab(), "playlists", _l["studio.youtube.pick.playlistsTab"] + " " + Localizer.Isolate(_l.Number(_vm.Playlists.Count)));
        stack.SetVisibleChildName(_pickTab);
        stack.OnNotify += (_, e) =>
        {
            if (e.Pspec.GetName() == "visible-child-name" && stack.GetVisibleChildName() is { } name) _pickTab = name;
        };
        var switcher = Gtk.StackSwitcher.New();
        switcher.SetStack(stack);
        switcher.SetHalign(Gtk.Align.Start);
        panel.Append(switcher);
        panel.Append(stack);

        panel.Append(Ui.Label(_l["studio.youtube.pick.visibilityHeading"]));
        var options = Row(12);
        options.SetHomogeneous(true);
        Gtk.CheckButton? first = null;
        foreach (var (mode, title, help) in new[] { ("keep", "keepVisibility", "keepVisibilityHelp"), ("private", "allPrivate", "allPrivateHelp") })
        {
            var option = Gtk.CheckButton.New();
            if (first == null) first = option;
            else option.SetGroup(first);
            option.SetActive(_vm.VisibilityMode == mode);
            var text = Column(2);
            text.Append(Ui.Label(_l["studio.youtube.pick." + title]));
            text.Append(Ui.Label(_l["studio.youtube.pick." + help], dim: true));
            option.SetChild(text);
            Ui.Say(option, _l["studio.youtube.pick." + title]);
            option.OnToggled += (_, _) =>
            {
                if (option.GetActive()) _vm.SetVisibilityMode(mode);
            };
            options.Append(Ui.Card(option));
        }

        panel.Append(options);

        var footer = Row(12);
        var counter = Ui.Label(_l.Format("studio.youtube.pick.selectedCount", _vm.SelectedItems.Count, _vm.PickableTotal));
        counter.SetHexpand(true);
        footer.Append(counter);
        footer.Append(Error(_vm.NothingSelectedHint ? "studio.youtube.pick.nothingSelected" : _vm.StepErrorKey));
        var next = Ui.Button(_l["studio.youtube.pick.next"], () => _ = _vm.ToFilesAsync(), "suggested-action");
        next.SetSensitive(!_vm.IsSaving);
        footer.Append(next);
        panel.Append(footer);
        _body.Append(Ui.Card(panel));
    }

    private Gtk.Widget VideosTab()
    {
        var tab = Column(8);
        var tools = Row(8);
        _syncing = true;
        if (_search.GetText() != _vm.Query) _search.SetText(_vm.Query);
        _syncing = false;
        tools.Append(_search);
        var shownPickable = _vm.Shown.Any(ImportWizard.Pickable);
        var all = Ui.Button(_l[_vm.AllShownSelected ? "studio.youtube.pick.clear" : "studio.youtube.pick.selectAll"], _vm.ToggleAllShown);
        all.SetSensitive(shownPickable);
        tools.Append(all);
        tab.Append(tools);

        var shown = _vm.Shown;
        if (shown.Count == 0)
        {
            tab.Append(Ui.Label(_l["studio.youtube.pick.noResults"], dim: true));
            return tab;
        }

        var list = Gtk.ListBox.New();
        list.SetSelectionMode(Gtk.SelectionMode.None);
        list.AddCssClass("boxed-list");
        Ui.Say(list, _l["studio.youtube.pick.videosTab"]);
        var now = DateTimeOffset.UtcNow;
        foreach (var item in shown.Take(_vm.Limit))
        {
            var disabled = !ImportWizard.Pickable(item);
            var check = Gtk.CheckButton.New();
            check.SetActive(!disabled && _vm.Selected.Contains(item.Id));
            check.SetSensitive(!disabled);
            var id = item.Id;
            check.OnToggled += (_, _) =>
            {
                if (check.GetActive() != _vm.Selected.Contains(id)) _vm.Toggle(id);
            };
            var row = Row(12);
            row.Append(Thumb(item.ThumbnailUrl, item.DurationSeconds));
            var text = Column(4);
            text.SetHexpand(true);
            text.Append(Title(item.Title));
            var meta = Row(8);
            meta.Append(Badge(item.YtVisibility, ImportWizard.IsScheduled(item, now)));
            if (item.PublishedAt is { } published) meta.Append(Ui.Label(_l.Date(published), dim: true));
            if (item.MadeForKids) meta.Append(Ui.Label(_l["studio.youtube.pick.madeForKids"], dim: true));
            if (disabled)
            {
                var done = Ui.Label(_l["studio.youtube.pick.imported"]);
                done.AddCssClass("success");
                meta.Append(done);
            }

            text.Append(meta);
            row.Append(text);
            row.SetMarginTop(6);
            row.SetMarginBottom(6);
            check.SetChild(row);
            Ui.Say(check, item.Title);
            list.Append(check);
        }

        tab.Append(list);
        if (shown.Count > _vm.Limit)
        {
            var more = Ui.Button(_l["studio.youtube.pick.showMore"], _vm.ShowMore, "flat");
            more.SetHalign(Gtk.Align.Center);
            tab.Append(more);
        }

        return tab;
    }

    private Gtk.Widget PlaylistsTab()
    {
        var grid = Gtk.FlowBox.New();
        grid.SetSelectionMode(Gtk.SelectionMode.None);
        grid.SetMaxChildrenPerLine(2);
        grid.SetMinChildrenPerLine(1);
        grid.SetHomogeneous(true);
        grid.SetColumnSpacing(12);
        grid.SetRowSpacing(12);
        foreach (var playlist in _vm.Playlists)
        {
            var card = Column(8);
            var head = Row(10);
            head.Append(Gtk.Image.NewFromIconName("aun-view-list-symbolic"));
            var text = Column(2);
            text.Append(Title(playlist.Title));
            var meta = Row(8);
            meta.Append(Badge(playlist.YtVisibility));
            meta.Append(Ui.Label(_l.Format("studio.youtube.pick.playlistVideos", playlist.YtVideoIds.Count), dim: true));
            text.Append(meta);
            head.Append(text);
            card.Append(head);
            var actions = Row(12);
            var recreate = Gtk.CheckButton.NewWithLabel(_l["studio.youtube.pick.playlistImport"]);
            recreate.SetActive(_vm.SelectedPlaylists.Contains(playlist.YtPlaylistId));
            Ui.Say(recreate, _l.Format("studio.youtube.pick.recreate", playlist.Title));
            var id = playlist.YtPlaylistId;
            recreate.OnToggled += (_, _) =>
            {
                if (recreate.GetActive() != _vm.SelectedPlaylists.Contains(id)) _vm.TogglePlaylist(id);
            };
            actions.Append(recreate);
            var select = Ui.Button(_l["studio.youtube.pick.selectPlaylistVideos"], () => _vm.SelectPlaylistVideos(id));
            select.SetSensitive(!_vm.PlaylistVideosChosen(playlist));
            actions.Append(select);
            card.Append(actions);
            grid.Append(Ui.Card(card));
        }

        return grid;
    }

    // ------------------------------------------------------------------ files

    private Gtk.Widget FilesPanel(bool resume)
    {
        var panel = Column(12);
        panel.Append(Ui.CardTitle(_l[resume ? "studio.youtube.files.resumeTitle" : "studio.youtube.files.heading"]));
        panel.Append(Ui.Label(_l[resume ? "studio.youtube.files.resumeBody" : "studio.youtube.files.body"], dim: true));
        var split = Row(20);
        if (!resume)
        {
            var how = Column(8);
            how.SetSizeRequest(320, -1);
            how.Append(Ui.Label(_l["studio.youtube.files.howTitle"]));
            for (var i = 0; i < 4; i++)
            {
                var step = Row(8);
                var n = Gtk.Label.New(_l.Number(i + 1));
                n.SetValign(Gtk.Align.Start);
                n.AddCssClass("heading");
                step.Append(n);
                var text = Ui.Label(_l["studio.youtube.files.how." + i]);
                text.SetMaxWidthChars(34);
                step.Append(text);
                how.Append(step);
            }

            var open = Ui.Button(_l["studio.youtube.files.openTakeout"], () => _links.Open(new Uri(Takeout.TakeoutUrl)));
            open.SetHalign(Gtk.Align.Start);
            how.Append(open);
            split.Append(how);
        }

        var files = Column(8);
        files.SetHexpand(true);
        var choose = Row(12);
        var button = Ui.Button(_l["studio.youtube.files.choose"], () => _ = ChooseAsync(), "suggested-action");
        button.SetSensitive(_vm.Reading == null);
        button.SetValign(Gtk.Align.Start);
        choose.Append(button);
        choose.Append(Ui.Label(_l["studio.youtube.files.chooseHelp"], dim: true));
        files.Append(Ui.Card(choose));

        var takeout = _vm.Takeout;
        var status = Ui.Label(_vm.Reading is { } reading ? _l.Format("studio.youtube.files.reading", Localizer.Isolate(reading))
            : takeout.Picked.Count > 0 ? _l.Format("studio.youtube.files.found", takeout.Files.Count, takeout.Picked.Count) : "", dim: true);
        status.SetVisible(status.GetText().Length > 0);
        files.Append(status);
        foreach (var problem in takeout.Problems)
        {
            var line = Ui.Label(_l.Format(problem.Code == "encrypted" ? "studio.youtube.files.encrypted" : "studio.youtube.files.unreadable", Localizer.Isolate(problem.FileName)));
            line.AddCssClass("warning");
            files.Append(line);
        }

        if (takeout.Picked.Count > 0)
        {
            var list = Gtk.ListBox.New();
            list.SetSelectionMode(Gtk.SelectionMode.None);
            list.AddCssClass("boxed-list");
            foreach (var name in takeout.Picked)
            {
                var row = Row(10);
                row.SetMarginStart(10);
                row.SetMarginEnd(6);
                row.SetMarginTop(4);
                row.SetMarginBottom(4);
                row.Append(Gtk.Image.NewFromIconName(takeout.IsZip(name) ? "aun-package-x-generic-symbolic" : "aun-video-x-generic-symbolic"));
                var text = Column(2);
                text.SetHexpand(true);
                var file = Ui.Label(Localizer.Isolate(name));
                file.SetEllipsize(Pango.EllipsizeMode.Middle);
                text.Append(file);
                if (takeout.IsZip(name)) text.Append(Ui.Label(_l.Format("studio.youtube.files.inZip", takeout.InZip(name)), dim: true));
                row.Append(text);
                var remove = Gtk.Button.NewFromIconName("aun-window-close-symbolic");
                remove.AddCssClass("flat");
                var picked = name;
                remove.OnClicked += (_, _) => _vm.RemoveFile(picked);
                Ui.Say(remove, _l.Format("studio.youtube.files.remove", name));
                Ui.Named(remove, _l.Format("studio.youtube.files.remove", name));
                row.Append(remove);
                list.Append(row);
            }

            files.Append(list);
            var csv = Ui.Label(_l[takeout.Csv.Count > 0 ? "studio.youtube.files.csvFound" : "studio.youtube.files.csvMissing"]);
            csv.AddCssClass(takeout.Csv.Count > 0 ? "success" : "warning");
            files.Append(csv);
        }

        split.Append(files);
        panel.Append(split);
        if (!resume)
        {
            var footer = Row(12);
            var matched = Ui.Label(takeout.Picked.Count > 0 ? _l.Format("studio.youtube.files.matched", _vm.MatchedCount, _vm.SelectedItems.Count) : "");
            matched.SetHexpand(true);
            footer.Append(matched);
            footer.Append(Ui.Button(_l["studio.youtube.files.back"], _vm.Back, "flat"));
            var next = Ui.Button(_l["studio.youtube.files.next"], _vm.ToReview, "suggested-action");
            next.SetSensitive(_vm.Reading == null && takeout.Files.Count > 0);
            footer.Append(next);
            panel.Append(footer);
        }

        return panel;
    }

    private async Task ChooseAsync()
    {
        try
        {
            var dialog = Gtk.FileDialog.New();
            dialog.SetTitle(_l["studio.youtube.files.pickTitle"]);
            var filter = Gtk.FileFilter.New();
            filter.SetName(_l["studio.youtube.files.pickFilter"]);
            foreach (var ext in Takeout.PickExtensions) filter.AddSuffix(ext.TrimStart('.'));
            var filters = Gio.ListStore.New(Gtk.FileFilter.GetGType());
            filters.Append(filter);
            dialog.SetFilters(filters);
            var picked = await dialog.OpenMultipleAsync(_window);
            if (picked == null) return;
            var paths = new List<string>();
            for (uint i = 0; i < picked.GetNItems(); i++)
            {
                if (picked.GetObject(i) is Gio.File f && f.GetPath() is { } p) paths.Add(p);
            }

            await _vm.AddFilesAsync(paths);
        }
        catch (GLib.GException)
        {
            // dismissed
        }
    }

    // ------------------------------------------------------------------ review

    private void RenderReview()
    {
        var panel = Column(12);
        panel.Append(Ui.CardTitle(_l["studio.youtube.review.heading"]));
        foreach (var group in ImportWizard.ReviewGroups)
        {
            var items = _vm.InGroup(group);
            if (items.Count == 0) continue;
            var list = Gtk.ListBox.New();
            list.SetSelectionMode(Gtk.SelectionMode.None);
            list.AddCssClass("boxed-list");
            foreach (var item in items) list.Append(ReviewRow(item));
            var disclosure = new Disclosure(_l, _l["studio.youtube.review." + group] + " (" + _l.Number(items.Count) + ")", list);
            if (group != "byId" || items.Count <= ImportWizard.OpenByIdUpTo) disclosure.Open();
            panel.Append(disclosure.Root);
        }

        if (_vm.LeftOut > 0)
        {
            var left = Ui.Label(_l.Format("studio.youtube.review.leftOut", _vm.LeftOut));
            left.AddCssClass("warning");
            panel.Append(left);
        }

        panel.Append(Error(_vm.StepErrorKey));
        var start = Ui.Button(_l[_vm.IsSaving ? "studio.youtube.review.starting" : "studio.youtube.review.start"], () => _ = _vm.StartAsync(), "suggested-action");
        start.SetSensitive(_vm.CanStart);
        panel.Append(Footer(Ui.Button(_l["studio.youtube.review.back"], _vm.Back, "flat"), start));
        _body.Append(Ui.Card(panel));
    }

    private Gtk.Widget ReviewRow(YtImportItem item)
    {
        var row = Row(12);
        row.SetMarginStart(10);
        row.SetMarginEnd(10);
        row.SetMarginTop(8);
        row.SetMarginBottom(8);
        row.Append(Thumb(item.ThumbnailUrl, item.DurationSeconds));
        var text = Column(6);
        text.SetHexpand(true);
        text.Append(Title(item.Title));
        var options = _vm.FilesFor(item.Id);
        var names = new List<string> { _l["studio.youtube.review.noFileOption"] };
        names.AddRange(options.Select(f => Localizer.Isolate(f.FileName)));
        var pick = Gtk.DropDown.NewFromStrings(names.ToArray());
        var chosen = _vm.ChosenFile(item.Id);
        var index = chosen == null ? 0 : options.ToList().FindIndex(f => f.Key == chosen.Key) + 1;
        pick.SetSelected((uint)Math.Max(0, index));
        Ui.Say(pick, _l.Format("studio.youtube.review.chooseFile", item.Title));
        var id = item.Id;
        pick.OnNotify += (_, e) =>
        {
            if (e.Pspec.GetName() != "selected") return;
            var at = (int)pick.GetSelected();
            var file = at <= 0 || at > options.Count ? null : options[at - 1];
            if (file?.Key != _vm.ChosenFile(id)?.Key) _vm.SetMatch(id, file);
        };
        text.Append(pick);
        if (chosen != null)
        {
            var meta = Ui.Label(chosen.ZipName.Length > 0
                ? _l.Format("studio.youtube.review.fileMeta", Localizer.Isolate(_l.Bytes(chosen.Size)), Localizer.Isolate(chosen.ZipName))
                : _l.Bytes(chosen.Size), dim: true);
            meta.SetEllipsize(Pango.EllipsizeMode.Middle);
            text.Append(meta);
        }

        row.Append(text);
        return row;
    }

    // ------------------------------------------------------------------ import

    private void RenderImport()
    {
        var panel = Column(12);
        var counts = _vm.Counts;
        var done = _vm.IsDone;
        if (done)
        {
            panel.Append(Ui.CardTitle(_l["studio.youtube.done.heading"]));
            var failedPart = counts.Failed > 0 ? _l.Format("studio.youtube.done.failedPart", counts.Failed) : "";
            panel.Append(Ui.Label(_l.Format("studio.youtube.done.body", _l.Number(counts.Ready), failedPart)));
            var actions = Row(8);
            actions.Append(Ui.Button(_l["studio.youtube.done.viewChannel"], _links.OpenChannel, "suggested-action"));
            actions.Append(Ui.Button(_l["studio.youtube.done.viewContent"], _showVideos));
            actions.Append(Ui.Button(_l["studio.youtube.done.newImport"], () => _ = _vm.NewImportAsync(), "flat"));
            panel.Append(actions);
        }
        else
        {
            panel.Append(Ui.CardTitle(_l["studio.youtube.progress.heading"]));
            panel.Append(Ui.Label(_l["studio.youtube.progress.keepOpen"], dim: true));
            var summary = Row(12);
            var text = Ui.Label(_l.Format("studio.youtube.progress.summary", counts.Ready, counts.Active, counts.Failed, counts.Waiting));
            text.SetHexpand(true);
            summary.Append(text);
            summary.Append(Ui.Label(Localizer.IsolateLtr(_l.Number(counts.Ready) + "/" + _l.Number(counts.Total)), dim: true));
            panel.Append(summary);
            var bar = Gtk.ProgressBar.New();
            bar.SetFraction(ImportWizard.OverallPercent(counts) / 100.0);
            Ui.Say(bar, _l["studio.youtube.progress.heading"]);
            panel.Append(bar);
        }

        if (_vm.NoticeKey is { } notice) panel.Append(Ui.Label(_l[notice]));
        if (_vm.WaitingForFiles) panel.Append(Ui.Card(FilesPanel(resume: true)));
        if (_vm.TermsPaused)
        {
            var banner = Row(10);
            var say = Ui.Label(_l["studio.youtube.progress.errors.terms_required"]);
            say.SetHexpand(true);
            banner.Append(say);
            banner.Append(Ui.Button(_l["studio.youtube.progress.reviewTerms"], ReviewTerms));
            banner.Append(Ui.Button(_l["studio.youtube.progress.termsContinue"], _vm.ResumeAfterTerms, "suggested-action"));
            var card = Ui.Card(banner);
            card.AddCssClass("warning");
            panel.Append(card);
        }

        if (_vm.QuotaWaiting)
        {
            var quota = Row(8);
            quota.Append(Gtk.Image.NewFromIconName("aun-alarm-symbolic"));
            quota.Append(Ui.Label(_l["studio.youtube.progress.quotaNote"], dim: true));
            panel.Append(quota);
        }

        var list = Gtk.ListBox.New();
        list.SetSelectionMode(Gtk.SelectionMode.None);
        list.AddCssClass("boxed-list");
        foreach (var item in _vm.Followed) list.Append(ProgressRow(item));
        panel.Append(list);

        if (done && _vm.LinkBackItems.Count > 0)
        {
            var linkBack = Column(8);
            linkBack.Append(Ui.CardTitle(_l["studio.youtube.done.linkBackTitle"]));
            linkBack.Append(Ui.Label(_l["studio.youtube.done.linkBackBody"], dim: true));
            foreach (var item in _vm.LinkBackItems)
            {
                if (_links.Video(item.VideoId!) is not { } url) continue;
                var line = ImportWizard.LinkBackLine(url, _l.Language);
                var row = Row(10);
                var text = Column(2);
                text.SetHexpand(true);
                text.Append(Title(item.Title));
                var value = Ui.Label(line, dim: true);
                value.SetSelectable(true);
                text.Append(value);
                row.Append(text);
                var copy = Ui.Button(_l["studio.youtube.done.copy"], () => { });
                copy.OnClicked += (_, _) =>
                {
                    Gdk.Display.GetDefault()?.GetClipboard().SetText(line);
                    copy.SetLabel(_l["studio.youtube.done.copied"]);
                    Ui.Say(copy, _l["studio.youtube.done.copied"]);
                };
                Ui.Say(copy, _l.Format("studio.youtube.done.copyFor", item.Title));
                copy.SetValign(Gtk.Align.Center);
                row.Append(copy);
                linkBack.Append(row);
            }

            var csv = Ui.Button(_l["studio.youtube.done.downloadCsv"], () => _ = SaveCsvAsync());
            csv.SetHalign(Gtk.Align.Start);
            linkBack.Append(csv);
            panel.Append(Ui.Card(linkBack));
        }

        if (!done && _vm.Current?.Status == "importing")
        {
            var cancel = Ui.Button(_l["studio.youtube.progress.cancel"], () => _ = CancelAsync());
            panel.Append(Footer(cancel));
        }

        _body.Append(Ui.Card(panel));
    }

    private Gtk.Widget ProgressRow(YtImportItem item)
    {
        var phase = _vm.PhaseOf(item);
        var live = _vm.Live.GetValueOrDefault(item.Id);
        var row = Row(12);
        row.SetMarginStart(10);
        row.SetMarginEnd(10);
        row.SetMarginTop(8);
        row.SetMarginBottom(8);
        row.Append(Thumb(item.ThumbnailUrl, item.DurationSeconds));
        var text = Column(4);
        text.SetHexpand(true);
        text.Append(Title(item.Title));
        var line = Row(10);
        var label = phase switch
        {
            LivePhase.Uploading when live?.Reconnecting == true => _l["studio.youtube.progress.reconnecting"],
            LivePhase.Uploading => _l.Format("studio.youtube.progress.uploading", _l.Percent(ImportWizard.RowPercent(live) / 100.0)),
            LivePhase.NeedsFile => _l["studio.youtube.progress.needsFile"],
            _ => _l["studio.youtube.progress." + phase.ToString().ToLowerInvariant()],
        };
        var state = Row(4);
        state.Append(Gtk.Image.NewFromIconName(phase switch
        {
            LivePhase.Ready => "aun-object-select-symbolic",
            LivePhase.Failed or LivePhase.NeedsFile => "aun-dialog-warning-symbolic",
            LivePhase.Uploading => "aun-send-to-symbolic",
            LivePhase.Preparing or LivePhase.Processing => "aun-content-loading-symbolic",
            _ => "aun-alarm-symbolic",
        }));
        var stateText = Gtk.Label.New(label);
        if (phase == LivePhase.Ready) stateText.AddCssClass("success");
        if (phase is LivePhase.Failed or LivePhase.NeedsFile) stateText.AddCssClass("error");
        state.Append(stateText);
        line.Append(state);
        if (Step("thumbnail", item.Thumbnail) is { } thumb) line.Append(Ui.Label(thumb, dim: true));
        if (Step("captions", item.Captions) is { } captions) line.Append(Ui.Label(captions, dim: true));
        text.Append(line);
        if (phase == LivePhase.Uploading)
        {
            var bar = Gtk.ProgressBar.New();
            bar.SetFraction(ImportWizard.RowPercent(live) / 100.0);
            Ui.Say(bar, label);
            text.Append(bar);
        }

        if (phase == LivePhase.Failed)
        {
            var error = Ui.Label(_l["studio.youtube.progress.errors." + _vm.ErrorKeyOf(item)]);
            error.AddCssClass("error");
            text.Append(error);
        }

        if (item.Captions == "failed" && item.Error == "youtube_not_connected") text.Append(Ui.Label(_l["studio.youtube.progress.captionsDisconnected"], dim: true));
        row.Append(text);

        if (phase == LivePhase.Paused)
        {
            var review = Ui.Button(_l["studio.youtube.progress.reviewTerms"], ReviewTerms);
            review.SetValign(Gtk.Align.Center);
            row.Append(review);
        }
        else if (phase == LivePhase.Failed)
        {
            var retry = Ui.Button(_l["studio.youtube.progress.tryAgain"], () => _ = _vm.RetryAsync(item.Id));
            retry.SetSensitive(!_vm.IsRetrying(item.Id));
            retry.SetValign(Gtk.Align.Center);
            row.Append(retry);
        }
        else if (phase == LivePhase.Ready && item.VideoId is { } videoId)
        {
            var watch = Gtk.Button.NewFromIconName("adw-external-link-symbolic");
            watch.AddCssClass("flat");
            watch.SetValign(Gtk.Align.Center);
            Ui.Say(watch, _l.Format("studio.youtube.progress.watch", item.Title));
            Ui.Named(watch, _l.Format("studio.youtube.progress.watch", item.Title));
            watch.OnClicked += (_, _) => _links.OpenVideo(videoId);
            row.Append(watch);
        }

        return row;
    }

    /// <summary>"Thumbnail: done", or nothing while the step doesn't apply.</summary>
    private string? Step(string name, string state) =>
        state is "pending" or "waiting_quota" or "done" or "failed"
            ? _l["studio.youtube.progress." + name] + ": " + _l["studio.youtube.progress.step." + state]
            : null;

    /// <summary>The creator Terms are read and accepted on the web (its Upload page asks for them).</summary>
    private void ReviewTerms() => _links.Open(_links.Terms());

    private async Task CancelAsync()
    {
        CancelAsked = true;
        var yes = await Confirm.AskAsync(_window, _l["studio.youtube.progress.cancelTitle"], _l["studio.youtube.progress.cancelBody"],
            _l["studio.youtube.progress.cancelConfirm"], _l["studio.youtube.progress.cancelKeep"]);
        CancelAsked = false;
        if (yes) await _vm.CancelImportAsync();
    }

    private async Task SaveCsvAsync()
    {
        var bytes = await _vm.LinkBackCsvAsync();
        if (bytes == null) return;
        try
        {
            var dialog = Gtk.FileDialog.New();
            dialog.SetTitle(_l["studio.youtube.done.downloadCsv"]);
            dialog.SetInitialName(_l["studio.youtube.done.csvFile"]);
            var file = await dialog.SaveAsync(_window);
            if (file?.GetPath() is not { } path) return;
            await File.WriteAllBytesAsync(path, bytes);
            _vm.NoticeKey = "studio.youtube.done.csvSaved";
            Render();
        }
        catch (Exception e) when (e is GLib.GException or IOException or UnauthorizedAccessException)
        {
            // dismissed, or the folder can't be written
        }
    }
}
