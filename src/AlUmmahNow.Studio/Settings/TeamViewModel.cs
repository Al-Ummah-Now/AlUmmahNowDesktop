using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Shell;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.Settings;

/// <summary>A line on a Settings page: an i18n key, its arguments, and whether it is an error.</summary>
public sealed record SettingsNotice(string Key, bool IsError)
{
    public object[] Args { get; init; } = Array.Empty<object>();

    public string Text(Localizer l) => Args.Length == 0 ? l[Key] : l.Format(Key, Args);
}

/// <summary>
/// Studio → Settings → Permissions, as on the web (<c>components/ChannelTeam</c>, <c>TeamActivity.tsx</c>;
/// docs/specs/CHANNEL-ROLES.md): the channel's team with Invite (email or @handle, with suggestions), each member's role
/// and Remove, pending invitations with Cancel, Leave for everyone but the owner, and the Activity log (newest first,
/// Show more). Shown to roles with <c>members.view</c>; the API checks every call again.
/// </summary>
public sealed partial class TeamViewModel : ObservableObject
{
    private static readonly Logger Logger = Log.For("team");
    public static readonly TimeSpan SuggestDelay = TimeSpan.FromMilliseconds(200);

    private readonly StudioShellViewModel _shell;
    private readonly IStudioChannelSettingsApi _api;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private int _generation;

    /// <summary>Bumped on a channel change only (a reload keeps it): invitations, roles, removals and suggestions
    /// that finish after it belong to the channel left behind and change nothing.</summary>
    private int _channelGeneration;
    private CancellationTokenSource? _suggest;

    [ObservableProperty] private TeamState? _team;
    [ObservableProperty] private bool _isLoading;

    /// <summary>studio.team.noAccess or studio.team.error.loadFailed (with Retry).</summary>
    [ObservableProperty] private string? _loadErrorKey;

    /// <summary>"team" or "activity".</summary>
    [ObservableProperty] private string _tab = "team";

    [ObservableProperty] private string _inviteWho = "";
    [ObservableProperty] private ChannelRole _inviteRole = ChannelRole.Editor;
    [ObservableProperty] private IReadOnlyList<TeamPerson> _people = Array.Empty<TeamPerson>();

    /// <summary>What is running: "invite", an invitation's id, a member's user id, "leave".</summary>
    [ObservableProperty] private string? _busy;

    [ObservableProperty] private SettingsNotice? _notice;

    [ObservableProperty] private IReadOnlyList<TeamActivityEntry> _activity = Array.Empty<TeamActivityEntry>();
    [ObservableProperty] private string? _activityCursor;
    [ObservableProperty] private bool _activityLoading;
    [ObservableProperty] private bool _activityFailed;

    /// <summary>What a failed Activity load says: the activity did not load, the team may have (web activityLoadFailed).</summary>
    public const string ActivityFailedKey = "studio.team.error.activityLoadFailed";

    [ObservableProperty] private bool _activityLoaded;

    public TeamViewModel(StudioShellViewModel shell, IStudioChannelSettingsApi api, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _shell = shell;
        _api = api;
        _delay = delay ?? ((t, ct) => Task.Delay(t, ct));
        _shell.ChannelChanged += (_, _) => OnChannelChanged();
    }

    /// <summary>Asks before Remove and Leave, by i18n key ("&lt;key&gt;.heading", "&lt;key&gt;", "&lt;key&gt;.ok").</summary>
    public Func<string, object[], Task<bool>> Confirm { get; set; } = (_, _) => Task.FromResult(false);

    public StudioChannel? Channel => _shell.ActiveChannel;

    /// <summary>The nav item: roles with <c>members.view</c> (web nav Settings → Permissions).</summary>
    public bool IsAvailable => Channel?.Can("members.view") == true;

    public bool CanManage => Channel?.Can("members.manage") == true;

    public bool IsOwner => Channel?.Role == ChannelRole.Owner;

    /// <summary>The roles the viewer may give, in the web's order.</summary>
    public IReadOnlyList<ChannelRole> Grantable => ChannelSettingsRules.Grantable(Channel);

    public bool CanInvite => CanManage && InviteWho.Trim().Length > 0 && Busy == null && Grantable.Contains(InviteRole);

    /// <summary>Only the owner on the team so far (web noMembers).</summary>
    public bool OnlyOwner => Team is { Members.Count: 1 };

    /// <summary>Change role and Remove: not the owner, not you, and a role the viewer may manage.</summary>
    public bool CanManageMember(TeamMember member) =>
        member.Role != ChannelRole.Owner && !member.IsYou && ChannelSettingsRules.CanManageRole(Channel, member.Role);

    public bool CanCancel(TeamInvite invite) => ChannelSettingsRules.CanManageRole(Channel, invite.Role);

    public static string RoleName(Localizer l, ChannelRole role) => l["studio.team.role." + ChannelSettingsRules.RoleKey(role)];

    /// <summary>"You", the member's name, or their role's name.</summary>
    public static string NameOf(Localizer l, TeamMember member) =>
        member.IsYou ? l["studio.team.you"] : !string.IsNullOrWhiteSpace(member.DisplayName) ? member.DisplayName! : RoleName(l, member.Role);

    /// <summary>Who an invitation is for: their name, the address that was typed, or "Someone".</summary>
    public static string InviteeOf(Localizer l, TeamInvite invite) => Invitee(invite) ?? AtStart(l["studio.team.someone"]);

    /// <summary>Cancel's spoken name: "Cancel the invitation for someone".</summary>
    public static string CancelInviteLabel(Localizer l, TeamInvite invite) =>
        l.Format("studio.team.cancelInviteLabel", Invitee(invite) ?? l["studio.team.someone"]);

    private static string? Invitee(TeamInvite invite) =>
        !string.IsNullOrWhiteSpace(invite.InviteeName) ? invite.InviteeName : !string.IsNullOrWhiteSpace(invite.InviteeEmail) ? invite.InviteeEmail : null;

    /// <summary>Our own word for an unnamed person where it starts the line; a person's name keeps its spelling.</summary>
    private static string AtStart(string word) => word.Length == 0 ? word : char.ToUpperInvariant(word[0]) + word.Substring(1);

    /// <summary>"Editor, expires in 3 days" (web pendingMeta).</summary>
    public static string InviteMeta(Localizer l, TeamInvite invite, DateTimeOffset now)
    {
        var days = invite.ExpiresAt is { } at ? ChannelSettingsRules.DaysUntil(at, now) : 0;
        var role = RoleName(l, invite.Role);
        return l.Format("studio.team.pendingMeta", role, days > 0 ? l.Plural("studio.team.expiresIn", days) : l["studio.team.expiresToday"]);
    }

    /// <summary>One activity row in the reader's language (web activityLine).</summary>
    public static string ActivityLine(Localizer l, TeamActivityEntry entry)
    {
        var key = "studio.team.activity." + ChannelSettingsRules.ActivityKey(entry);
        string Person(string place, string? id, string? name)
        {
            var deleted = id == ChannelSettingsRules.DeletedUserId;
            if (!deleted && !string.IsNullOrWhiteSpace(name)) return name!;
            var word = l[deleted ? "studio.team.deletedAccount" : "studio.team.someone"];
            return l[key].StartsWith(place, StringComparison.Ordinal) ? AtStart(word) : word;
        }

        return l.Format(key,
            Person("{0}", entry.ActorId, entry.ActorName),
            Person("{1}", entry.TargetUserId, entry.TargetName),
            entry.NewRole is { } r ? RoleName(l, r) : "",
            entry.OldRole is { } o ? RoleName(l, o) : "");
    }

    partial void OnInviteWhoChanged(string value) => OnPropertyChanged(nameof(CanInvite));

    partial void OnInviteRoleChanged(ChannelRole value) => OnPropertyChanged(nameof(CanInvite));

    partial void OnBusyChanged(string? value) => OnPropertyChanged(nameof(CanInvite));

    partial void OnTeamChanged(TeamState? value) => OnPropertyChanged(nameof(OnlyOwner));

    partial void OnTabChanged(string value)
    {
        if (value == "activity" && !ActivityLoaded && !ActivityLoading) _ = LoadActivityAsync(null);
    }

    private void OnChannelChanged()
    {
        Interlocked.Increment(ref _generation);
        Interlocked.Increment(ref _channelGeneration);
        _suggest?.Cancel();
        _suggest = null;
        Team = null;
        LoadErrorKey = null;
        Notice = null;
        Busy = null;
        InviteWho = "";
        People = Array.Empty<TeamPerson>();
        Activity = Array.Empty<TeamActivityEntry>();
        ActivityCursor = null;
        ActivityLoaded = false;
        ActivityFailed = false;
        Tab = "team";
        InviteRole = Grantable.Contains(ChannelRole.Editor) ? ChannelRole.Editor : Grantable.FirstOrDefault(ChannelRole.Moderator);
        OnPropertyChanged(nameof(IsAvailable));
        OnPropertyChanged(nameof(CanManage));
        OnPropertyChanged(nameof(IsOwner));
        OnPropertyChanged(nameof(Grantable));
        OnPropertyChanged(nameof(CanInvite));
        if (IsAvailable) _ = LoadAsync();
    }

    /// <summary>Reads the team (members, invitations and the size limit).</summary>
    public async Task LoadAsync()
    {
        if (Channel is not { } channel || !IsAvailable) return;
        var generation = Interlocked.Increment(ref _generation);
        IsLoading = true;
        LoadErrorKey = null;
        try
        {
            var team = await _api.TeamAsync(channel.Id);
            if (generation != _generation) return;
            Team = team;
        }
        catch (Exception ex) when (Failure(ex))
        {
            if (generation != _generation) return;
            Logger.Warn("team did not load", ex);
            LoadErrorKey = ex is StudioApiException { Code: "forbidden" } or StudioApiException { Status: 403 } ? "studio.team.noAccess" : "studio.team.error.loadFailed";
        }
        finally
        {
            if (generation == _generation) IsLoading = false;
        }
    }

    /// <summary>The Activity tab's first page, or the next one after <paramref name="cursor"/> (Show more).</summary>
    public async Task LoadActivityAsync(string? cursor)
    {
        if (Channel is not { } channel || !IsAvailable) return;
        var generation = _generation;
        ActivityLoading = true;
        ActivityFailed = false;
        try
        {
            var page = await _api.ActivityAsync(channel.Id, cursor);
            if (generation != _generation) return;
            Activity = cursor != null ? Activity.Concat(page.Entries).ToList() : page.Entries;
            ActivityCursor = page.NextCursor;
            ActivityLoaded = true;
        }
        catch (Exception ex) when (Failure(ex))
        {
            if (generation != _generation) return;
            Logger.Warn("team activity did not load", ex);
            ActivityFailed = true;
        }
        finally
        {
            if (generation == _generation) ActivityLoading = false;
        }
    }

    /// <summary>Show more, or Retry after a failure (from the cursor when some rows are already shown).</summary>
    public Task MoreActivityAsync() => LoadActivityAsync(Activity.Count > 0 ? ActivityCursor : null);

    /// <summary>The invite field changed: public channels matching it, after a short pause (none for an email).</summary>
    public async Task TypedAsync(string text)
    {
        InviteWho = (text ?? "").Replace(" ", "").Replace("\t", "");
        _suggest?.Cancel();
        var cts = _suggest = new CancellationTokenSource();
        var gen = _channelGeneration;
        var query = InviteWho;
        if (query.TrimStart('@').Length < 2 || ChannelSettingsRules.InviteTarget(query).Email != null || Channel is not { } channel)
        {
            People = Array.Empty<TeamPerson>();
            return;
        }

        try
        {
            await _delay(SuggestDelay, cts.Token);
            var people = await _api.PeopleAsync(channel.Id, query, cts.Token);
            if (!cts.IsCancellationRequested && gen == _channelGeneration) People = people;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (Failure(ex))
        {
            // Suggestions are a help only: the address can still be typed in full
            Logger.Warn("people suggestions did not load", ex);
            if (!cts.IsCancellationRequested && gen == _channelGeneration) People = Array.Empty<TeamPerson>();
        }
    }

    /// <summary>A suggestion was picked: its @handle goes in the field.</summary>
    public void Pick(TeamPerson person)
    {
        _suggest?.Cancel();
        InviteWho = "@" + person.Handle;
        People = Array.Empty<TeamPerson>();
    }

    public async Task InviteAsync()
    {
        if (!CanInvite || Channel is not { } channel) return;
        var gen = _channelGeneration;
        Busy = "invite";
        Notice = null;
        People = Array.Empty<TeamPerson>();
        try
        {
            var team = await _api.InviteAsync(channel.Id, InviteWho, InviteRole);
            if (gen != _channelGeneration) return;
            Team = team;
            Notice = new SettingsNotice("studio.team.invited", false);
            InviteWho = "";
        }
        catch (Exception ex) when (Failure(ex))
        {
            Logger.Warn("invitation was not sent", ex);
            if (gen != _channelGeneration) return;
            Notice = ErrorNotice(ex);
        }
        finally
        {
            if (gen == _channelGeneration) Busy = null;
        }
    }

    public async Task CancelInviteAsync(TeamInvite invite)
    {
        if (Busy != null || Channel is not { } channel || !CanCancel(invite)) return;
        var gen = _channelGeneration;
        Busy = invite.Id;
        Notice = null;
        try
        {
            var team = await _api.CancelInviteAsync(channel.Id, invite.Id);
            if (gen != _channelGeneration) return;
            Team = team;
            Notice = new SettingsNotice("studio.team.inviteCancelled", false);
        }
        catch (Exception ex) when (Failure(ex))
        {
            Logger.Warn("invitation was not cancelled", ex);
            if (gen != _channelGeneration) return;
            Notice = ErrorNotice(ex);
        }
        finally
        {
            if (gen == _channelGeneration) Busy = null;
        }
    }

    public async Task ChangeRoleAsync(TeamMember member, ChannelRole role)
    {
        if (Busy != null || role == member.Role || Channel is not { } channel || !CanManageMember(member) || !Grantable.Contains(role)) return;
        var gen = _channelGeneration;
        Busy = member.UserId;
        Notice = null;
        try
        {
            var team = await _api.ChangeRoleAsync(channel.Id, member.UserId, role);
            if (gen != _channelGeneration) return;
            Team = team;
            Notice = new SettingsNotice("studio.team.roleSaved", false);
        }
        catch (Exception ex) when (Failure(ex))
        {
            Logger.Warn("role was not changed", ex);
            if (gen != _channelGeneration) return;
            Notice = ErrorNotice(ex);
            // The list shows the role the server still has
            OnPropertyChanged(nameof(Team));
        }
        finally
        {
            if (gen == _channelGeneration) Busy = null;
        }
    }

    /// <summary>Removes a member after asking (studio.team.removeConfirm takes their name).</summary>
    public async Task RemoveAsync(TeamMember member, Localizer l)
    {
        if (Busy != null || Channel is not { } channel || !CanManageMember(member)) return;
        var gen = _channelGeneration;
        if (!await Confirm("studio.team.removeConfirm", new object[] { NameOf(l, member) }) || gen != _channelGeneration || Busy != null) return;
        Busy = member.UserId;
        Notice = null;
        try
        {
            await _api.RemoveMemberAsync(channel.Id, member.UserId);
            if (gen != _channelGeneration) return;
            if (Team is { } team)
            {
                Team = new TeamState { Members = team.Members.Where(m => m.UserId != member.UserId).ToList(), Invites = team.Invites, MaxMembers = team.MaxMembers };
            }

            Notice = new SettingsNotice("studio.team.removed", false);
        }
        catch (Exception ex) when (Failure(ex))
        {
            Logger.Warn("member was not removed", ex);
            if (gen != _channelGeneration) return;
            Notice = ErrorNotice(ex);
        }
        finally
        {
            if (gen == _channelGeneration) Busy = null;
        }
    }

    /// <summary>Leave this channel (not for the owner), after asking; Studio then opens another channel.</summary>
    public async Task LeaveAsync()
    {
        if (Busy != null || IsOwner || Channel is not { } channel || _shell.ActiveAccount is not { } account) return;
        var gen = _channelGeneration;
        if (!await Confirm("studio.team.leaveConfirm", Array.Empty<object>()) || gen != _channelGeneration || Busy != null) return;
        Busy = "leave";
        Notice = null;
        try
        {
            await _api.RemoveMemberAsync(channel.Id, account.UserId);
            // The channel list is read again even after a switch: the person is no longer in the channel they left
            if (gen == _channelGeneration) Busy = null;
            await _shell.RetryAsync();
        }
        catch (Exception ex) when (Failure(ex))
        {
            Logger.Warn("leaving the channel failed", ex);
            if (gen != _channelGeneration) return;
            Notice = ErrorNotice(ex);
        }
        finally
        {
            if (gen == _channelGeneration) Busy = null;
        }
    }

    private SettingsNotice ErrorNotice(Exception ex) =>
        new("studio.team.error." + ChannelSettingsRules.TeamErrorKey(ex is StudioApiException api ? api.Code : ex is RateLimitedException ? "rate_limited" : null), true);

    private bool Failure(Exception ex)
    {
        if (ex is AuthRequiredException)
        {
            _shell.ReportAuthRequired();
            return true;
        }

        return ex is StudioApiException or RateLimitedException or OperationCanceledException or HttpRequestException;
    }
}
