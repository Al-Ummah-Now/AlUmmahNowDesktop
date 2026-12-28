using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Collaborations;
using AlUmmahNow.Updates.Views;

namespace AlUmmahNow.Studio.Linux;

/// <summary>
/// The channels named on a video, as web Studio's Collaborators field: a search, then each channel with its state, who sees
/// the analytics, and the order viewers see. Nothing is sent before the page's own Save.
/// </summary>
public sealed class CollaboratorsField
{
    private readonly Localizer _l;
    private readonly CollaboratorsViewModel _vm;
    private readonly Gtk.Window _window;
    private readonly bool _narrow;
    private readonly Gtk.Label _count = Ui.Label("", dim: true);
    private readonly Gtk.SearchEntry _search = Gtk.SearchEntry.New();
    private readonly Gtk.Box _found = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
    private readonly Gtk.Box _rows = Gtk.Box.New(Gtk.Orientation.Vertical, 6);
    private bool _forKids;
    private bool _pending;
    private string? _said;

    /// <param name="narrow">A form's narrow column: a channel's state goes under its name.</param>
    /// <param name="titled">The field says its own name; else the form around it does.</param>
    public CollaboratorsField(Localizer l, CollaboratorsViewModel vm, Gtk.Window window, bool narrow = false, bool titled = true)
    {
        _l = l;
        _vm = vm;
        _window = window;
        _narrow = narrow;
        var head = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        var title = titled ? Ui.Heading(l["studio.collab.field"]) : Ui.Label("");
        title.SetHexpand(true);
        head.Append(title);
        _count.SetWrap(false);
        head.Append(_count);
        Root.Append(head);
        Root.Append(Ui.Label(l["studio.collab.fieldHelp"], dim: true));
        _search.SetPlaceholderText(l["studio.collab.search"]);
        Ui.Say(_search, l["studio.collab.search"]);
        _search.SetSearchDelay(0);
        _search.OnSearchChanged += (_, _) => _ = _vm.FindAsync(_search.GetText());
        Root.Append(_search);
        Root.Append(_found);
        Root.Append(_rows);
        _vm.PropertyChanged += (_, _) => Redraw();
        Render();
    }

    public Gtk.Box Root { get; } = Gtk.Box.New(Gtk.Orientation.Vertical, 8);

    /// <summary>Viewers of a video made for kids see the names without links.</summary>
    public bool ForKids
    {
        set
        {
            if (_forKids == value) return;
            _forKids = value;
            Redraw();
        }
    }

    /// <summary>Types in the search (CI frames).</summary>
    public void Type(string text) => _search.SetText(text);

    private void Redraw()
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
        Root.SetVisible(_vm.Phase != CollaboratorsPhase.Hidden);
        var ready = _vm.Phase == CollaboratorsPhase.Ready;
        Ui.Status(_count, ready ? _l.Format("studio.collab.count", _vm.Used, _vm.Limit) : null);
        _search.SetVisible(ready && !_vm.IsFull);
        RenderFound(ready);
        // The control the keyboard is on stays the one it is on
        var focus = _window.GetFocus()?.GetName();
        Ui.Clear(_rows);
        if (_vm.Phase == CollaboratorsPhase.Loading) _rows.Append(Ui.Label(_l["studio.edit.loading"], dim: true));
        if (_vm.Phase == CollaboratorsPhase.Failed)
        {
            _rows.Append(Ui.Label(_l["studio.collab.loadFailed"]));
            var again = Ui.Button(_l["studio.shell.retry"], () => _ = _vm.LoadAsync());
            again.SetHalign(Gtk.Align.Start);
            _rows.Append(again);
        }

        if (!ready) return;
        if (_vm.ErrorKey is { } error)
        {
            var said = Ui.Label(_l[error]);
            said.AddCssClass("error");
            _rows.Append(said);
        }

        foreach (var row in _vm.Rows)
        {
            if (row != _vm.Rows[0]) _rows.Append(Gtk.Separator.New(Gtk.Orientation.Horizontal));
            _rows.Append(Row(row));
        }

        if (_said is { } copied) _rows.Append(Ui.Label(copied, dim: true));
        if (_vm.Rows.Count > 1) _rows.Append(Ui.Label(_l["studio.collab.orderHelp"], dim: true));
        if (_forKids && _vm.Rows.Count > 0) _rows.Append(Ui.Label(_l["studio.collab.fieldKids"], dim: true));
        if (focus is { Length: > 0 } name && name.StartsWith("collab-", StringComparison.Ordinal)) FocusOn(_rows, name);
    }

    private static bool FocusOn(Gtk.Widget parent, string name)
    {
        for (var child = parent.GetFirstChild(); child != null; child = child.GetNextSibling())
        {
            if (child.GetName() == name) return child.GrabFocus();
            if (FocusOn(child, name)) return true;
        }

        return false;
    }

    private void RenderFound(bool ready)
    {
        Ui.Clear(_found);
        if (ready && _vm.IsFull) _found.Append(Ui.Label(_l.Format("studio.collab.limitReached", _vm.Limit)));
        var note = _vm.Search switch
        {
            CollaboratorSearch.Searching => "studio.edit.loading",
            CollaboratorSearch.Failed => "studio.collab.searchFailed",
            CollaboratorSearch.Found when _vm.Found.Count == 0 => "studio.collab.nobodyFound",
            _ => null,
        };
        if (note != null) _found.Append(Ui.Label(_l[note], dim: true));
        if (_vm.Found.Count > 0)
        {
            var list = Gtk.Box.New(Gtk.Orientation.Vertical, 0);
            list.AddCssClass("collab-found");
            Ui.Say(list, _l["studio.collab.searchList"]);
            foreach (var channel in _vm.Found) list.Append(Found(channel));
            _found.Append(list);
        }

        _found.SetVisible(_found.GetFirstChild() != null);
    }

    private Gtk.Button Found(CollaborationChannel channel)
    {
        var added = _vm.IsAdded(channel);
        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        row.Append(Identity(_l, channel, faded: added));
        if (added)
        {
            var already = Ui.Label(_l["studio.collab.alreadyAdded"], dim: true);
            already.SetWrap(false);
            row.Append(already);
        }
        else
        {
            row.Append(Gtk.Image.NewFromIconName("aun-list-add-symbolic"));
        }

        var button = Gtk.Button.New();
        button.SetChild(row);
        button.AddCssClass("flat");
        button.SetSensitive(!added);
        button.OnClicked += (_, _) =>
        {
            _vm.Add(channel);
            _search.SetText("");
            _search.GrabFocus();
        };
        return button;
    }

    /// <summary>A channel's picture, name and handle.</summary>
    public static Gtk.Widget Identity(Localizer l, CollaborationChannel channel, bool faded = false)
    {
        var name = CollaborationWords.Name(l, channel);
        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        row.SetHexpand(true);
        var picture = Picture(name, channel.AvatarUrl, 40);
        if (faded) picture.SetOpacity(0.6);
        row.Append(picture);
        var text = Gtk.Box.New(Gtk.Orientation.Vertical, 0);
        text.SetValign(Gtk.Align.Center);
        text.SetHexpand(true);
        var label = Ui.Label(Localizer.Isolate(name));
        label.SetWrap(false);
        label.SetEllipsize(Pango.EllipsizeMode.End);
        label.SetTooltipText(name);
        label.AddCssClass("collab-name");
        text.Append(label);
        if (channel.Handle is { Length: > 0 } handle)
        {
            var at = Ui.Label(Localizer.Handle(handle), dim: true);
            at.SetWrap(false);
            at.SetEllipsize(Pango.EllipsizeMode.End);
            at.AddCssClass("caption");
            text.Append(at);
        }

        row.Append(text);
        return row;
    }

    /// <summary>A channel's round picture: its letter until the picture is there.</summary>
    public static Gtk.Widget Picture(string name, string? url, int size)
    {
        var slot = Gtk.Box.New(Gtk.Orientation.Horizontal, 0);
        slot.SetValign(Gtk.Align.Center);
        var initials = AlUmmahNow.App.Identity.Initials.For(name);
        slot.Append(Ui.Avatar(initials, null, size, person: false));
        if (url is { Length: > 0 }) _ = LoadAsync();
        return slot;

        async Task LoadAsync()
        {
            try
            {
                var texture = Gdk.Texture.NewFromBytes(GLib.Bytes.New(await Ui.ThumbnailBytesAsync(url)));
                Ui.Clear(slot);
                slot.Append(Ui.Avatar(initials, texture, size, person: false));
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException or GLib.GException)
            {
                // The letter stays.
            }
        }
    }

    private Gtk.Widget Row(CollaboratorRow row)
    {
        var name = CollaborationWords.Name(_l, row.Channel);
        var box = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
        box.AddCssClass("collab-row");
        var line = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
        line.Append(Handle(row, name));
        line.Append(Identity(_l, row.Channel, faded: !row.HoldsPlace));
        var state = State(row, name);
        if (!_narrow) line.Append(state);
        line.Append(More(row, name));
        box.Append(line);
        if (_narrow)
        {
            state.SetHalign(Gtk.Align.Start);
            state.SetMarginStart(Inset);
            box.Append(state);
        }

        if (row.HelpKey is { } help)
        {
            var label = Ui.Label(_l[help], dim: row.State != CollaboratorState.Refused);
            if (row.State == CollaboratorState.Refused) label.AddCssClass("error");
            label.SetMarginStart(Inset);
            box.Append(label);
        }

        var drop = Gtk.DropTarget.New(GObject.Type.String, Gdk.DragAction.Move);
        drop.OnDrop += (_, e) => e.Value.GetString() is { } id && _vm.MoveOnto(id, row.Id);
        box.AddController(drop);
        return box;
    }

    /// <summary>Where the names begin: after the handle and the picture.</summary>
    private const int Inset = 24 + 8 + 40 + 12;

    /// <summary>Drags the row by mouse; the arrow keys move it too, and so does its menu.</summary>
    private Gtk.Widget Handle(CollaboratorRow row, string name)
    {
        var icon = Gtk.Image.NewFromIconName("aun-list-drag-handle-symbolic");
        icon.SetSizeRequest(24, 40);
        icon.AddCssClass("collab-handle");
        icon.SetFocusable(true);
        icon.SetName("collab-handle-" + row.Id);
        icon.SetCursorFromName("grab");
        var said = _l.Format("studio.collab.dragToReorder", Localizer.Isolate(name));
        Ui.Named(icon, said);
        Ui.Say(icon, said);
        var drag = Gtk.DragSource.New();
        drag.SetActions(Gdk.DragAction.Move);
        drag.OnPrepare += (_, _) => Gdk.ContentProvider.NewForValue(new GObject.Value(row.Id));
        icon.AddController(drag);
        var keys = Gtk.EventControllerKey.New();
        keys.OnKeyPressed += (_, e) =>
        {
            var step = e.Keyval switch { Gdk.Constants.KEY_Up => -1, Gdk.Constants.KEY_Down => 1, _ => 0 };
            if (step == 0 || !_vm.CanMove(row.Id, step)) return false;
            _vm.Move(row.Id, step);
            return true;
        };
        icon.AddController(keys);
        return icon;
    }

    private Gtk.Widget State(CollaboratorRow row, string name)
    {
        var box = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        box.SetValign(Gtk.Align.Center);
        box.Append(Chip(_l, row.State, row.StateKey));
        if (row.HoldsPlace)
        {
            var said = _l.Join(_l["studio.collab.shareAnalytics"], Localizer.Isolate(name));
            var label = Ui.Label(_l["studio.collab.analytics"], dim: true);
            label.SetWrap(false);
            box.Append(label);
            var share = Gtk.Switch.New();
            share.SetActive(row.Analytics);
            share.SetValign(Gtk.Align.Center);
            share.SetName("collab-analytics-" + row.Id);
            Ui.Named(share, _l["studio.collab.shareAnalytics"]);
            Ui.Say(share, said);
            share.OnNotify += (_, e) =>
            {
                if (e.Pspec.GetName() == "active") _vm.SetAnalytics(row.Id, share.GetActive());
            };
            box.Append(share);
            return box;
        }

        var button = row.CanInviteAgain
            ? Ui.Button(_l["studio.collab.inviteAgain"], () => _vm.InviteAgain(row.Id))
            : Ui.Button(_l["studio.collab.remove"], () => _vm.Remove(row.Id));
        Ui.Say(button, _l.Join(button.GetLabel(), Localizer.Isolate(name)));
        button.SetSensitive(!row.CanInviteAgain || !_vm.IsFull);
        box.Append(button);
        return box;
    }

    /// <summary>The state as an icon and a word, never by colour alone.</summary>
    private static Gtk.Widget Chip(Localizer l, CollaboratorState state, string key)
    {
        var (icon, tone) = state switch
        {
            CollaboratorState.Accepted => ("aun-object-select-symbolic", "good"),
            CollaboratorState.Waiting => ("aun-alarm-symbolic", "busy"),
            CollaboratorState.New => ("aun-document-send-symbolic", "quiet"),
            CollaboratorState.Refused => ("aun-window-close-symbolic", "bad"),
            CollaboratorState.Expired => ("aun-alarm-symbolic", "quiet"),
            _ => ("aun-window-close-symbolic", "quiet"),
        };
        var chip = Gtk.Box.New(Gtk.Orientation.Horizontal, 4);
        chip.AddCssClass("status-pill");
        chip.AddCssClass(tone);
        chip.SetValign(Gtk.Align.Center);
        var image = Gtk.Image.NewFromIconName(icon);
        image.SetPixelSize(12);
        chip.Append(image);
        chip.Append(Gtk.Label.New(l[key]));
        return chip;
    }

    private Gtk.MenuButton More(CollaboratorRow row, string name)
    {
        var more = Gtk.MenuButton.New();
        more.SetIconName("aun-view-more-symbolic");
        more.AddCssClass("flat");
        more.SetValign(Gtk.Align.Center);
        more.SetName("collab-more-" + row.Id);
        var said = _l.Format("studio.collab.options", Localizer.Isolate(name));
        Ui.Named(more, said);
        Ui.Say(more, said);
        var items = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
        var popover = Gtk.Popover.New();
        popover.SetHalign(Gtk.Align.End);
        popover.SetChild(items);
        more.SetPopover(popover);
        void Add(string key, Action run, bool danger = false, bool can = true)
        {
            var item = Gtk.Button.NewWithLabel(_l[key]);
            item.AddCssClass("flat");
            if (danger) item.AddCssClass("destructive-action");
            item.SetSensitive(can);
            if (item.GetChild() is Gtk.Label label) label.SetXalign(0);
            item.OnClicked += (_, _) =>
            {
                popover.Popdown();
                run();
            };
            items.Append(item);
        }

        Add("studio.collab.moveUp", () => _vm.Move(row.Id, -1), can: _vm.CanMove(row.Id, -1));
        Add("studio.collab.moveDown", () => _vm.Move(row.Id, 1), can: _vm.CanMove(row.Id, 1));
        if (row is { State: CollaboratorState.Waiting, Link: { } link })
        {
            Add("studio.collab.copyLink", () =>
            {
                if (!Ui.Copy(link)) return;
                _said = _l["studio.collab.copied"];
                Announcer.Say(_window, _said);
                Redraw();
            });
        }

        items.Append(Gtk.Separator.New(Gtk.Orientation.Horizontal));
        Add(row.State == CollaboratorState.Waiting ? "studio.collab.cancelInvite" : "studio.collab.remove", () => _ = RemoveAsync(row, name), danger: true);
        return more;
    }

    /// <summary>Only a channel viewers already see is asked about; the rest is undone by adding it again.</summary>
    private async Task RemoveAsync(CollaboratorRow row, string name)
    {
        if (row.IsShown && !await Confirm.AskAsync(_window, _l.Format("studio.collab.removeTitle", Localizer.Isolate(name)), _l["studio.collab.removeBody"],
                _l["studio.collab.remove"], _l["common.cancel"])) return;
        _vm.Remove(row.Id);
    }
}
