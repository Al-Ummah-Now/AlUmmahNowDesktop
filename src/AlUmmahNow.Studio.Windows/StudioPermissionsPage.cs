using System.ComponentModel;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Settings;
using AlUmmahNow.Studio.Shell;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace AlUmmahNow.Studio.WindowsApp;

/// <summary>
/// Settings → Permissions, as on the web and on Linux: the channel's team with Invite (email or @handle, with matching
/// public channels), Change role, Remove, pending invitations with Cancel, Leave, and the team's Activity. Rebuilt in
/// parts on the dispatcher; typing in the invite field never rebuilds it.
/// </summary>
internal sealed class StudioPermissionsPage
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
    private readonly DispatcherQueue _queue;
    private readonly TextBlock _notice = new() { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
    private readonly ToggleButton _tabTeam;
    private readonly ToggleButton _tabActivity;
    private readonly StackPanel _teamView = new() { Spacing = 16 };
    private readonly FrameworkElement _inviteCard;
    private readonly TextBox _who = new() { MaxLength = 254, FlowDirection = FlowDirection.LeftToRight };
    private readonly StackPanel _people = new() { Spacing = 4 };
    private readonly Grid _inviteRow = new() { ColumnSpacing = 8 };
    private readonly TextBlock _roleHelp = Ui.Text("", dim: true);
    private readonly TextBlock _limit = Ui.Text("", dim: true);
    private readonly StackPanel _team = new() { Spacing = 12 };
    private readonly StackPanel _activity = new() { Spacing = 8 };
    private Button? _send;
    private Part _pending;
    private bool _syncing;

    public StudioPermissionsPage(Localizer l, TeamViewModel vm, Func<XamlRoot?> root, Func<DateTimeOffset>? now = null)
    {
        _l = l;
        _vm = vm;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _queue = DispatcherQueue.GetForCurrentThread();
        _vm.Confirm = ConfirmKeys.For(root, l);

        Root = new StackPanel { Spacing = 16, Padding = new Thickness(20) };
        AutomationProperties.SetAutomationId(Root, "PermissionsPage");
        Root.Children.Add(Ui.Heading(l["studio.tab.permissions"]));
        Root.Children.Add(Ui.Text(l["studio.team.description"], dim: true));

        var tabs = Ui.Row(4);
        _tabTeam = Tab(l["studio.team.tabTeam"], "TeamTabTeam", "team");
        _tabActivity = Tab(l["studio.team.tabActivity"], "TeamTabActivity", "activity");
        tabs.Children.Add(_tabTeam);
        tabs.Children.Add(_tabActivity);
        Root.Children.Add(tabs);
        AutomationProperties.SetAutomationId(_notice, "TeamNotice");
        AutomationProperties.SetLiveSetting(_notice, AutomationLiveSetting.Polite);
        Root.Children.Add(_notice);

        // Invite someone
        var invite = new StackPanel { Spacing = 10 };
        var inviteTitle = new TextBlock { Text = l["studio.team.inviteTitle"], Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] };
        AutomationProperties.SetHeadingLevel(inviteTitle, AutomationHeadingLevel.Level2);
        invite.Children.Add(inviteTitle);
        _who.PlaceholderText = l["studio.team.invitePlaceholder"];
        AutomationProperties.SetName(_who, l["studio.team.inviteLabel"]);
        AutomationProperties.SetAutomationId(_who, "TeamInviteWho");
        _who.TextChanged += (_, _) =>
        {
            if (_syncing) return;
            _vm.InviteWho = _who.Text;
            Ui.Observe(_vm.TypedAsync(_who.Text), "TypedAsync");
        };
        _who.KeyDown += (_, e) =>
        {
            if (e.Key == global::Windows.System.VirtualKey.Enter) Ui.Observe(_vm.InviteAsync(), "InviteAsync");
        };
        _inviteRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _inviteRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _inviteRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var whoField = new StackPanel { Spacing = 4 };
        whoField.Children.Add(new TextBlock { Text = l["studio.team.inviteLabel"] });
        whoField.Children.Add(_who);
        _inviteRow.Children.Add(whoField);
        invite.Children.Add(_inviteRow);
        invite.Children.Add(_people);
        invite.Children.Add(_roleHelp);
        invite.Children.Add(_limit);
        _inviteCard = LanternGlass.Card(invite);
        AutomationProperties.SetAutomationId(_inviteCard, "TeamInvite");
        _teamView.Children.Add(_inviteCard);
        _teamView.Children.Add(_team);
        Root.Children.Add(_teamView);
        Root.Children.Add(_activity);

        _vm.PropertyChanged += OnChanged;
        Render(Part.All);
    }

    public StackPanel Root { get; }

    /// <summary>Nothing is loading or waiting to be drawn, for CI frames.</summary>
    public bool IsSettled => !_vm.IsLoading && !_vm.ActivityLoading && _vm.Busy == null && _pending == Part.None;

    private ToggleButton Tab(string text, string id, string tab)
    {
        var button = new ToggleButton { Content = text };
        AutomationProperties.SetAutomationId(button, id);
        button.Click += (_, _) =>
        {
            if (!_syncing) _vm.Tab = tab;
            // A toggle button unchecks itself on a second click: the tab stays chosen
            Queue(Part.Tabs);
        };
        return button;
    }

    private void OnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TeamViewModel.CanInvite))
        {
            if (_send != null) _send.IsEnabled = _vm.CanInvite;
            return;
        }

        Queue(e.PropertyName switch
        {
            nameof(TeamViewModel.Tab) => Part.Tabs,
            nameof(TeamViewModel.InviteWho) => _who.Text == _vm.InviteWho ? Part.None : Part.Invite,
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
        var first = _pending == Part.None;
        _pending |= part;
        if (!first) return;
        _queue.TryEnqueue(() =>
        {
            var parts = _pending;
            _pending = Part.None;
            Render(parts);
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
        _tabTeam.IsChecked = !activity;
        _tabActivity.IsChecked = activity;
        _teamView.Visibility = activity ? Visibility.Collapsed : Visibility.Visible;
        _activity.Visibility = activity ? Visibility.Visible : Visibility.Collapsed;
        if (activity) RenderActivity();
    }

    private void RenderNotice()
    {
        _notice.Foreground = _vm.Notice is { IsError: true } ? Ui.Brush("SystemFillColorCriticalBrush") : Ui.Brush("SystemFillColorSuccessBrush");
        Ui.Status(_notice, _vm.Notice?.Text(_l));
    }

    private static TextBlock Muted(string text) => new()
    {
        Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap, Foreground = LanternGlass.Res("StudioMutedBrush"),
        TextReadingOrder = TextReadingOrder.DetectFromContent, VerticalAlignment = VerticalAlignment.Center,
    };

    private static TextBlock Error(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = Ui.Brush("SystemFillColorCriticalBrush") };

    private static Border Pill(string text)
    {
        var brush = Ui.Brush("TextFillColorSecondaryBrush");
        return new Border
        {
            Child = new TextBlock { Text = text, FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = brush },
            Padding = new Thickness(10, 2, 10, 2), CornerRadius = new CornerRadius(999), BorderThickness = new Thickness(1), BorderBrush = brush,
            Background = LanternGlass.Res("StudioSelectedBrush"), VerticalAlignment = VerticalAlignment.Center,
        };
    }

    private ComboBox Roles(IReadOnlyList<ChannelRole> roles, ChannelRole selected, string name, string id, Action<ChannelRole> chosen)
    {
        var box = new ComboBox { MinWidth = 170, VerticalAlignment = VerticalAlignment.Center };
        foreach (var r in roles) box.Items.Add(TeamViewModel.RoleName(_l, r));
        box.SelectedIndex = Math.Max(0, roles.ToList().IndexOf(selected));
        AutomationProperties.SetName(box, name);
        AutomationProperties.SetAutomationId(box, id);
        box.SelectionChanged += (_, _) =>
        {
            if (!_syncing && box.SelectedIndex >= 0 && box.SelectedIndex < roles.Count) chosen(roles[box.SelectedIndex]);
        };
        return box;
    }

    private void RenderInvite()
    {
        _inviteCard.Visibility = _vm.CanManage ? Visibility.Visible : Visibility.Collapsed;
        if (!_vm.CanManage) return;
        if (_who.Text != _vm.InviteWho) _who.Text = _vm.InviteWho;
        _who.IsEnabled = _vm.Busy != "invite";

        // The role and Send sit after the field; rebuilt (the field is not)
        while (_inviteRow.Children.Count > 1) _inviteRow.Children.RemoveAt(1);
        var roleField = new StackPanel { Spacing = 4 };
        roleField.Children.Add(new TextBlock { Text = _l["studio.team.roleLabel"] });
        roleField.Children.Add(Roles(_vm.Grantable, _vm.InviteRole, _l["studio.team.roleLabel"], "TeamInviteRole", r => _vm.InviteRole = r));
        Grid.SetColumn(roleField, 1);
        _inviteRow.Children.Add(roleField);
        _send = Ui.Button(_vm.Busy == "invite" ? _l["studio.team.inviting"] : _l["studio.team.invite"], () => _vm.InviteAsync(), accent: true, id: "TeamInviteSend");
        _send.VerticalAlignment = VerticalAlignment.Bottom;
        _send.IsEnabled = _vm.CanInvite;
        Grid.SetColumn(_send, 2);
        _inviteRow.Children.Add(_send);

        Ui.Status(_roleHelp, _l["studio.team.roleHelp." + ChannelSettingsRules.RoleKey(_vm.InviteRole)]);
        Ui.Status(_limit, _vm.Team is { } team ? _l.Plural("studio.team.limit", team.MaxMembers) : null);
    }

    private void RenderPeople()
    {
        _people.Children.Clear();
        if (_vm.People.Count == 0) return;
        _people.Children.Add(Muted(_l["studio.team.suggestions"]));
        foreach (var person in _vm.People)
        {
            var row = Ui.Row(10);
            row.Children.Add(LanternGlass.Avatar(Initials.For(person.Name), person.AvatarUrl, 32, person: true));
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = person.Name });
            text.Children.Add(Muted(Localizer.IsolateLtr("@" + person.Handle)));
            row.Children.Add(text);
            var button = new Button { Content = row, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left };
            AutomationProperties.SetName(button, person.Name);
            AutomationProperties.SetAutomationId(button, "TeamPerson-" + person.Handle);
            button.Click += (_, _) => _vm.Pick(person);
            _people.Children.Add(button);
        }
    }

    private void RenderTeam()
    {
        _team.Children.Clear();
        if (!_vm.IsAvailable)
        {
            _team.Children.Add(Ui.Text(_l["studio.team.noAccess"], dim: true));
            return;
        }

        if (_vm.IsLoading && _vm.Team == null)
        {
            _team.Children.Add(Muted(_l["studio.team.teamLoading"]));
            return;
        }

        if (_vm.LoadErrorKey is { } error)
        {
            _team.Children.Add(Error(_l[error]));
            _team.Children.Add(Ui.Button(_l["studio.team.retry"], () => _vm.LoadAsync(), id: "TeamRetry"));
            return;
        }

        if (_vm.Team is not { } team) return;

        var members = new StackPanel { Spacing = 10 };
        members.Children.Add(Title(_l["studio.team.team"]));
        foreach (var member in team.Members) members.Children.Add(MemberRow(member));
        if (_vm.OnlyOwner) members.Children.Add(Muted(_l["studio.team.noMembers"]));
        var membersCard = LanternGlass.Card(members);
        AutomationProperties.SetAutomationId(membersCard, "TeamMembers");
        _team.Children.Add(membersCard);

        if (team.Invites.Count > 0)
        {
            var pending = new StackPanel { Spacing = 10 };
            pending.Children.Add(Title(_l["studio.team.pendingTitle"]));
            foreach (var invite in team.Invites)
            {
                var who = TeamViewModel.InviteeOf(_l, invite);
                var text = new StackPanel { Spacing = 2 };
                var name = new TextBlock { Text = who, TextWrapping = TextWrapping.Wrap };
                if (invite.InviteeName == null && invite.InviteeEmail != null) name.FlowDirection = FlowDirection.LeftToRight;
                text.Children.Add(name);
                text.Children.Add(Muted(TeamViewModel.InviteMeta(_l, invite, _now())));
                var face = LanternGlass.Avatar(Initials.For(who), null, 36, person: true);
                if (_vm.CanCancel(invite))
                {
                    var cancel = Ui.Button(_l["studio.team.cancelInvite"], () => _vm.CancelInviteAsync(invite),
                        name: _l.Format("studio.team.cancelInviteLabel", who), id: "TeamInviteCancel-" + invite.Id);
                    cancel.IsEnabled = _vm.Busy == null;
                    pending.Children.Add(Row(face, text, cancel));
                }
                else
                {
                    pending.Children.Add(Row(face, text));
                }
            }

            var pendingCard = LanternGlass.Card(pending);
            AutomationProperties.SetAutomationId(pendingCard, "TeamPending");
            _team.Children.Add(pendingCard);
        }

        if (!_vm.IsOwner && team.Members.Any(m => m.IsYou))
        {
            var leave = Ui.Button(_l["studio.team.leave"], () => _vm.LeaveAsync(), id: "TeamLeave");
            leave.Foreground = Ui.Brush("SystemFillColorCriticalBrush");
            leave.IsEnabled = _vm.Busy == null;
            _team.Children.Add(leave);
        }
    }

    private static TextBlock Title(string text)
    {
        var title = new TextBlock { Text = text, Style = (Style)Application.Current.Resources["SubtitleTextBlockStyle"] };
        AutomationProperties.SetHeadingLevel(title, AutomationHeadingLevel.Level2);
        return title;
    }

    /// <summary>Avatar, the text (filling the line) and the actions at the end.</summary>
    private static Grid Row(FrameworkElement face, FrameworkElement text, params FrameworkElement[] actions)
    {
        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        face.VerticalAlignment = VerticalAlignment.Center;
        grid.Children.Add(face);
        text.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        for (var i = 0; i < actions.Length; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            actions[i].VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(actions[i], i + 2);
            grid.Children.Add(actions[i]);
        }

        return grid;
    }

    private FrameworkElement MemberRow(TeamMember member)
    {
        var name = TeamViewModel.NameOf(_l, member);
        var text = new StackPanel { Spacing = 2 };
        text.Children.Add(new TextBlock { Text = name, TextWrapping = TextWrapping.Wrap });
        if (member.IsYou && !string.IsNullOrWhiteSpace(member.DisplayName)) text.Children.Add(Muted(member.DisplayName!));
        var face = LanternGlass.Avatar(Initials.For(name), member.AvatarUrl, 40, person: true);
        Grid row;
        if (_vm.CanManageMember(member))
        {
            var role = Roles(_vm.Grantable, member.Role, _l.Format("studio.team.changeRole", name), "TeamMemberRole-" + member.UserId, r =>
            {
                if (r != member.Role) Ui.Observe(_vm.ChangeRoleAsync(member, r), "ChangeRoleAsync");
            });
            role.IsEnabled = _vm.Busy == null;
            var remove = Ui.Button(_l["studio.team.remove"], () => _vm.RemoveAsync(member, _l), name: _l.Format("studio.team.removeLabel", name), id: "TeamMemberRemove-" + member.UserId);
            remove.Foreground = Ui.Brush("SystemFillColorCriticalBrush");
            remove.IsEnabled = _vm.Busy == null;
            row = Row(face, text, role, remove);
        }
        else
        {
            row = Row(face, text, Pill(TeamViewModel.RoleName(_l, member.Role)));
        }

        AutomationProperties.SetAutomationId(row, "TeamMember-" + member.UserId);
        return row;
    }

    private void RenderActivity()
    {
        _activity.Children.Clear();
        if (_vm.Tab != "activity") return;
        var card = new StackPanel { Spacing = 10 };
        card.Children.Add(Title(_l["studio.team.tabActivity"]));
        if (_vm.ActivityLoading && _vm.Activity.Count == 0)
        {
            card.Children.Add(Muted(_l["studio.team.activityLoading"]));
        }
        else if (_vm.ActivityFailed && _vm.Activity.Count == 0)
        {
            card.Children.Add(Error(_l["studio.team.error.loadFailed"]));
            card.Children.Add(Ui.Button(_l["studio.team.retry"], () => _vm.LoadActivityAsync(null), id: "ActivityRetry"));
        }
        else if (_vm.ActivityLoaded && _vm.Activity.Count == 0)
        {
            card.Children.Add(Muted(_l["studio.team.noActivity"]));
        }
        else
        {
            foreach (var entry in _vm.Activity)
            {
                var row = new StackPanel { Spacing = 2 };
                row.Children.Add(Ui.Text(TeamViewModel.ActivityLine(_l, entry)));
                if (entry.CreatedAt is { } at) row.Children.Add(Muted(RelativeTime.Ago(_l, at, _now())));
                AutomationProperties.SetAutomationId(row, "Activity-" + entry.Id);
                card.Children.Add(row);
            }

            if (_vm.ActivityFailed) card.Children.Add(Error(_l["studio.team.error.loadFailed"]));
            if (_vm.ActivityCursor != null)
            {
                var more = Ui.Button(_vm.ActivityLoading ? _l["studio.team.activityLoading"] : _l["studio.team.loadMore"], () => _vm.MoreActivityAsync(), id: "ActivityMore");
                more.IsEnabled = !_vm.ActivityLoading;
                card.Children.Add(more);
            }
        }

        var glass = LanternGlass.Card(card);
        AutomationProperties.SetAutomationId(glass, "TeamActivity");
        _activity.Children.Add(glass);
    }
}
