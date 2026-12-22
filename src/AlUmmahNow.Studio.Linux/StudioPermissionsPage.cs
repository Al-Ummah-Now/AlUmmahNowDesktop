using System.ComponentModel;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Settings;
using AlUmmahNow.Studio.Shell;

namespace AlUmmahNow.Studio.Linux;

/// <summary>
/// Settings → Permissions (web PermissionsTab and TeamPanel): the channel's team with Invite (email or @handle, with
/// matching public channels), Change role, Remove, pending invitations with Cancel, Leave, and the team's Activity.
/// Rebuilt in parts on the GLib idle loop; typing in the invite field never rebuilds it.
/// </summary>
public sealed class StudioPermissionsPage
{
    [Flags]
    private enum Part
    {
        None = 0,
        Tabs = 1,
        Invite = 2,
        People = 4,
        Team = 8,
        Activity = 16,
        Notice = 32,
        All = 63,
    }

    private readonly Localizer _l;
    private readonly TeamViewModel _vm;
    private readonly Func<DateTimeOffset> _now;
    private readonly Gtk.ScrolledWindow _scroll = Gtk.ScrolledWindow.New();
    private readonly Gtk.Box _page;
    private readonly Gtk.Label _notice = Ui.Label("");
    private readonly Gtk.ToggleButton _tabTeam;
    private readonly Gtk.ToggleButton _tabActivity;
    private readonly Gtk.Box _teamView = Gtk.Box.New(Gtk.Orientation.Vertical, 16);
    private readonly Gtk.Box _inviteCard = Ui.Card(10);
    private readonly Gtk.Entry _who = Gtk.Entry.New();
    private readonly Gtk.Box _people = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
    private readonly Gtk.Box _inviteRow = Gtk.Box.New(Gtk.Orientation.Horizontal, 8);
    private readonly Gtk.Label _roleHelp = Ui.Label("", dim: true);
    private readonly Gtk.Label _limit = Ui.Label("", dim: true);
    private readonly Gtk.Box _team = Gtk.Box.New(Gtk.Orientation.Vertical, 12);
    private readonly Gtk.Box _activity = Gtk.Box.New(Gtk.Orientation.Vertical, 8);
    private Gtk.Button? _send;
    private Part _pending;
    private bool _syncing;

    public StudioPermissionsPage(Localizer l, TeamViewModel vm, Gtk.Window window, Func<DateTimeOffset>? now = null)
    {
        _l = l;
        _vm = vm;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _vm.Confirm = ConfirmKeys.For(window, l);

        _page = Ui.Page(16);
        _scroll.SetChild(_page);
        _scroll.SetVexpand(true);
        _scroll.SetHexpand(true);
        Root = _scroll;

        _page.Append(Ui.Heading(l["studio.tab.permissions"]));
        _page.Append(Ui.Label(l["studio.team.description"], dim: true));

        var tabs = Gtk.Box.New(Gtk.Orientation.Horizontal, 0);
        tabs.AddCssClass("linked");
        tabs.SetHalign(Gtk.Align.Start);
        _tabTeam = Gtk.ToggleButton.NewWithLabel(l["studio.team.tabTeam"]);
        _tabActivity = Gtk.ToggleButton.NewWithLabel(l["studio.team.tabActivity"]);
        _tabActivity.SetGroup(_tabTeam);
        _tabTeam.OnToggled += (_, _) =>
        {
            if (!_syncing && _tabTeam.GetActive()) _vm.Tab = "team";
        };
        _tabActivity.OnToggled += (_, _) =>
        {
            if (!_syncing && _tabActivity.GetActive()) _vm.Tab = "activity";
        };
        tabs.Append(_tabTeam);
        tabs.Append(_tabActivity);
        _page.Append(tabs);
        _page.Append(_notice);
        _notice.SetVisible(false);

        // Invite someone
        _inviteCard.Append(Ui.CardTitle(l["studio.team.inviteTitle"]));
        _who.SetPlaceholderText(l["studio.team.invitePlaceholder"]);
        _who.SetMaxLength(254);
        _who.SetHexpand(true);
        Ui.SetTextDirection(_who, false);
        Ui.Say(_who, l["studio.team.inviteLabel"]);
        _who.OnChanged += (_, _) =>
        {
            if (_syncing) return;
            _vm.InviteWho = _who.GetText();
            _ = _vm.TypedAsync(_who.GetText());
        };
        _who.OnActivate += (_, _) => _ = _vm.InviteAsync();
        var whoField = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
        whoField.SetHexpand(true);
        whoField.Append(Ui.Label(l["studio.team.inviteLabel"]));
        whoField.Append(_who);
        _inviteRow.Append(whoField);
        _inviteCard.Append(_inviteRow);
        _inviteCard.Append(_people);
        _inviteCard.Append(_roleHelp);
        _inviteCard.Append(_limit);
        _teamView.Append(_inviteCard);
        _teamView.Append(_team);
        _page.Append(_teamView);
        _page.Append(_activity);

        _vm.PropertyChanged += OnChanged;
        Render(Part.All);
    }

    public Gtk.Widget Root { get; }

    /// <summary>Nothing is loading or waiting to be drawn, for CI frames.</summary>
    public bool IsSettled => !_vm.IsLoading && !_vm.ActivityLoading && _vm.Busy == null && _pending == Part.None;

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TeamViewModel.CanInvite))
        {
            _send?.SetSensitive(_vm.CanInvite);
            return;
        }

        Queue(e.PropertyName switch
        {
            nameof(TeamViewModel.Tab) => Part.Tabs,
            nameof(TeamViewModel.InviteWho) => _who.GetText() == _vm.InviteWho ? Part.None : Part.Invite,
            nameof(TeamViewModel.InviteRole) => Part.Invite,
            nameof(TeamViewModel.People) => Part.People,
            nameof(TeamViewModel.Team) or nameof(TeamViewModel.IsLoading) or nameof(TeamViewModel.LoadErrorKey) or nameof(TeamViewModel.OnlyOwner) => Part.Team | Part.Invite,
            nameof(TeamViewModel.Busy) => Part.Team | Part.Invite,
            nameof(TeamViewModel.Notice) => Part.Notice,
            nameof(TeamViewModel.Activity) or nameof(TeamViewModel.ActivityLoading) or nameof(TeamViewModel.ActivityFailed)
                or nameof(TeamViewModel.ActivityLoaded) or nameof(TeamViewModel.ActivityCursor) => Part.Activity,
            nameof(TeamViewModel.IsAvailable) or nameof(TeamViewModel.CanManage) or nameof(TeamViewModel.Grantable) or nameof(TeamViewModel.IsOwner) => Part.All,
            null => Part.All,
            _ => Part.None,
        });
    }

    private void Queue(Part part)
    {
        if (part == Part.None) return;
        var idle = _pending == Part.None;
        _pending |= part;
        if (!idle) return;
        GLib.Functions.IdleAdd(0, () =>
        {
            var parts = _pending;
            _pending = Part.None;
            Render(parts);
            return false;
        });
    }

    private void Render(Part parts)
    {
        _syncing = true;
        try
        {
            if (parts.HasFlag(Part.Tabs)) RenderTabs();
            if (parts.HasFlag(Part.Notice)) RenderNotice();
            if (parts.HasFlag(Part.Invite)) RenderInvite();
            if (parts.HasFlag(Part.People)) RenderPeople();
            if (parts.HasFlag(Part.Team)) RenderTeam();
            if (parts.HasFlag(Part.Activity)) RenderActivity();
        }
        finally
        {
            _syncing = false;
        }
    }

    private void RenderTabs()
    {
        var activity = _vm.Tab == "activity";
        _tabTeam.SetActive(!activity);
        _tabActivity.SetActive(activity);
        _teamView.SetVisible(!activity);
        _activity.SetVisible(activity);
        if (activity) RenderActivity();
    }

    private void RenderNotice()
    {
        _notice.RemoveCssClass("error");
        _notice.RemoveCssClass("success");
        if (_vm.Notice is { } notice) _notice.AddCssClass(notice.IsError ? "error" : "success");
        Ui.Status(_notice, _vm.Notice?.Text(_l));
    }

    private static Gtk.Label Muted(string text)
    {
        var label = Ui.Label(text, dim: true);
        label.AddCssClass("caption");
        return label;
    }

    private static Gtk.Label Pill(string text)
    {
        var pill = Gtk.Label.New(text);
        pill.AddCssClass("pill-tag");
        pill.AddCssClass("inline");
        pill.AddCssClass("quiet");
        pill.SetValign(Gtk.Align.Center);
        return pill;
    }

    private static Gtk.DropDown Roles(Localizer l, IReadOnlyList<ChannelRole> roles, ChannelRole selected, Action<ChannelRole> chosen)
    {
        var drop = Gtk.DropDown.NewFromStrings(roles.Select(r => TeamViewModel.RoleName(l, r)).ToArray());
        drop.SetSelected((uint)Math.Max(0, roles.ToList().IndexOf(selected)));
        drop.OnNotify += (_, e) =>
        {
            if (e.Pspec.GetName() == "selected" && drop.GetSelected() < roles.Count) chosen(roles[(int)drop.GetSelected()]);
        };
        return drop;
    }

    private void RenderInvite()
    {
        _inviteCard.SetVisible(_vm.CanManage);
        if (!_vm.CanManage) return;
        if (_who.GetText() != _vm.InviteWho) _who.SetText(_vm.InviteWho);
        _who.SetSensitive(_vm.Busy != "invite");

        // The role and Send sit after the field; rebuilt (the field is not)
        while (_inviteRow.GetFirstChild() is { } first && first.GetNextSibling() is { } extra) _inviteRow.Remove(extra);
        var grantable = _vm.Grantable;
        var roleField = Gtk.Box.New(Gtk.Orientation.Vertical, 4);
        roleField.Append(Ui.Label(_l["studio.team.roleLabel"]));
        var role = Roles(_l, grantable, _vm.InviteRole, r =>
        {
            if (!_syncing) _vm.InviteRole = r;
        });
        Ui.Say(role, _l["studio.team.roleLabel"]);
        roleField.Append(role);
        _inviteRow.Append(roleField);
        _send = Ui.Button(_vm.Busy == "invite" ? _l["studio.team.inviting"] : _l["studio.team.invite"], () => _ = _vm.InviteAsync(), "suggested-action");
        _send.SetValign(Gtk.Align.End);
        _send.SetSensitive(_vm.CanInvite);
        _inviteRow.Append(_send);

        Ui.Status(_roleHelp, _l["studio.team.roleHelp." + ChannelSettingsRules.RoleKey(_vm.InviteRole)]);
        Ui.Status(_limit, _vm.Team is { } team ? _l.Plural("studio.team.limit", team.MaxMembers) : null);
    }

    private void RenderPeople()
    {
        Ui.Clear(_people);
        if (_vm.People.Count == 0) return;
        _people.Append(Muted(_l["studio.team.suggestions"]));
        foreach (var person in _vm.People)
        {
            var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 10);
            row.Append(Ui.Avatar(Initials.For(person.Name), null, 32, person: true));
            var text = Gtk.Box.New(Gtk.Orientation.Vertical, 0);
            text.Append(Ui.Label(person.Name));
            var handle = Muted(Localizer.IsolateLtr("@" + person.Handle));
            text.Append(handle);
            row.Append(text);
            var button = Gtk.Button.New();
            button.AddCssClass("flat");
            button.SetChild(row);
            button.OnClicked += (_, _) => _vm.Pick(person);
            Ui.Say(button, person.Name);
            _people.Append(button);
        }
    }

    private void RenderTeam()
    {
        Ui.Clear(_team);
        if (!_vm.IsAvailable)
        {
            _team.Append(Ui.Label(_l["studio.team.noAccess"], dim: true));
            return;
        }

        if (_vm.IsLoading && _vm.Team == null)
        {
            _team.Append(Muted(_l["studio.team.teamLoading"]));
            return;
        }

        if (_vm.LoadErrorKey is { } error)
        {
            var message = Ui.Label(_l[error]);
            message.AddCssClass("error");
            _team.Append(message);
            var retry = Ui.Button(_l["studio.team.retry"], () => _ = _vm.LoadAsync());
            retry.SetHalign(Gtk.Align.Start);
            _team.Append(retry);
            return;
        }

        if (_vm.Team is not { } team) return;

        var members = Ui.Card(10);
        members.Append(Ui.CardTitle(_l["studio.team.team"]));
        foreach (var member in team.Members) members.Append(MemberRow(member));
        if (_vm.OnlyOwner) members.Append(Muted(_l["studio.team.noMembers"]));
        _team.Append(members);

        if (team.Invites.Count > 0)
        {
            var pending = Ui.Card(10);
            pending.Append(Ui.CardTitle(_l["studio.team.pendingTitle"]));
            foreach (var invite in team.Invites)
            {
                var who = TeamViewModel.InviteeOf(_l, invite);
                var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
                row.Append(Ui.Avatar(Initials.For(who), null, 36, person: true));
                var text = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
                text.SetHexpand(true);
                var name = Ui.Label(who);
                if (invite.InviteeName == null && invite.InviteeEmail != null) name.SetDirection(Gtk.TextDirection.Ltr);
                text.Append(name);
                text.Append(Muted(TeamViewModel.InviteMeta(_l, invite, _now())));
                row.Append(text);
                if (_vm.CanCancel(invite))
                {
                    var cancel = Ui.Button(_vm.Busy == invite.Id ? _l["studio.team.inviting"] : _l["studio.team.cancelInvite"], () => _ = _vm.CancelInviteAsync(invite), "flat");
                    cancel.SetSensitive(_vm.Busy == null);
                    cancel.SetValign(Gtk.Align.Center);
                    if (_vm.Busy != invite.Id) Ui.Say(cancel, _l.Format("studio.team.cancelInviteLabel", who));
                    row.Append(cancel);
                }

                pending.Append(row);
            }

            _team.Append(pending);
        }

        if (!_vm.IsOwner && team.Members.Any(m => m.IsYou))
        {
            var leave = Ui.Button(_l["studio.team.leave"], () => _ = _vm.LeaveAsync(), "destructive-action");
            leave.SetSensitive(_vm.Busy == null);
            leave.SetHalign(Gtk.Align.Start);
            _team.Append(leave);
        }
    }

    private Gtk.Widget MemberRow(TeamMember member)
    {
        var name = TeamViewModel.NameOf(_l, member);
        var row = Gtk.Box.New(Gtk.Orientation.Horizontal, 12);
        row.Append(Ui.Avatar(Initials.For(name), null, 40, person: true));
        var text = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
        text.SetHexpand(true);
        text.Append(Ui.Label(name));
        if (member.IsYou && !string.IsNullOrWhiteSpace(member.DisplayName)) text.Append(Muted(member.DisplayName!));
        row.Append(text);
        if (_vm.CanManageMember(member))
        {
            var roles = _vm.Grantable;
            var role = Roles(_l, roles, member.Role, r =>
            {
                if (!_syncing && r != member.Role) _ = _vm.ChangeRoleAsync(member, r);
            });
            role.SetSensitive(_vm.Busy == null);
            role.SetValign(Gtk.Align.Center);
            Ui.Say(role, _l.Format("studio.team.changeRole", name));
            row.Append(role);
            var remove = Ui.Button(_l["studio.team.remove"], () => _ = _vm.RemoveAsync(member, _l), "flat");
            remove.AddCssClass("destructive-action");
            remove.SetSensitive(_vm.Busy == null);
            remove.SetValign(Gtk.Align.Center);
            Ui.Say(remove, _l.Format("studio.team.removeLabel", name));
            row.Append(remove);
        }
        else
        {
            row.Append(Pill(TeamViewModel.RoleName(_l, member.Role)));
        }

        return row;
    }

    private void RenderActivity()
    {
        Ui.Clear(_activity);
        if (_vm.Tab != "activity") return;
        var card = Ui.Card(10);
        card.Append(Ui.CardTitle(_l["studio.team.tabActivity"]));
        if (_vm.ActivityLoading && _vm.Activity.Count == 0)
        {
            card.Append(Muted(_l["studio.team.activityLoading"]));
        }
        else if (_vm.ActivityFailed && _vm.Activity.Count == 0)
        {
            var message = Ui.Label(_l["studio.team.error.loadFailed"]);
            message.AddCssClass("error");
            card.Append(message);
            var retry = Ui.Button(_l["studio.team.retry"], () => _ = _vm.LoadActivityAsync(null));
            retry.SetHalign(Gtk.Align.Start);
            card.Append(retry);
        }
        else if (_vm.ActivityLoaded && _vm.Activity.Count == 0)
        {
            card.Append(Muted(_l["studio.team.noActivity"]));
        }
        else
        {
            foreach (var entry in _vm.Activity)
            {
                var row = Gtk.Box.New(Gtk.Orientation.Vertical, 2);
                var line = Ui.Label(TeamViewModel.ActivityLine(_l, entry));
                line.SetWrap(true);
                row.Append(line);
                if (entry.CreatedAt is { } at) row.Append(Muted(RelativeTime.Ago(_l, at, _now())));
                card.Append(row);
            }

            if (_vm.ActivityFailed)
            {
                var message = Ui.Label(_l["studio.team.error.loadFailed"]);
                message.AddCssClass("error");
                card.Append(message);
            }

            if (_vm.ActivityCursor != null)
            {
                var more = Ui.Button(_vm.ActivityLoading ? _l["studio.team.activityLoading"] : _l["studio.team.loadMore"], () => _ = _vm.MoreActivityAsync());
                more.SetSensitive(!_vm.ActivityLoading);
                more.SetHalign(Gtk.Align.Start);
                card.Append(more);
            }
        }

        _activity.Append(card);
    }
}
