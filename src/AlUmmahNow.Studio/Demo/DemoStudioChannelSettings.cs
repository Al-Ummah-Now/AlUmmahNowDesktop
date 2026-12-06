#if DEMO_HOOKS
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Settings;

namespace AlUmmahNow.Studio.Demo;

/// <summary>
/// Settings → General and Permissions for CI frames (AUN_DEMO=1), in the frame's language: the demo owner's team (an
/// admin, an editor and a moderator, a pending @handle invitation and an email one), its activity log over two pages, the
/// Creator tier's limits, one admin who could receive the channel, and two upload defaults (one the default). Nothing is
/// sent anywhere.
/// </summary>
public sealed class DemoStudioChannelSettings : IStudioChannelSettingsApi
{
    private readonly object _gate = new();
    private readonly Func<DateTimeOffset> _now;
    private readonly bool _ar;
    private readonly List<TeamMember> _members;
    private readonly List<TeamInvite> _invites;
    private readonly List<UploadTemplate> _templates;
    private string? _defaultId;
    private MoveOffer? _offer;
    private int _ids;

    public DemoStudioChannelSettings(string language = "en", Func<DateTimeOffset>? now = null)
    {
        _now = now ?? (() => AlUmmahNow.App.Demo.DemoClock.Now);
        _ar = language == "ar";
        var at = _now();
        _members = new List<TeamMember>
        {
            new() { UserId = "demo-1", Role = ChannelRole.Owner, DisplayName = _ar ? "عبد الله الأمين" : "Abdullah Al-Amin", IsYou = true },
            new() { UserId = "demo-21", Role = ChannelRole.Admin, DisplayName = _ar ? "فاطمة الزهراء" : "Fatima Al-Zahra" },
            new() { UserId = "demo-22", Role = ChannelRole.Editor, DisplayName = _ar ? "يوسف أحمد" : "Yusuf Ahmed" },
            new() { UserId = "demo-23", Role = ChannelRole.Moderator, DisplayName = _ar ? "مريم علي" : "Maryam Ali" },
        };
        _invites = new List<TeamInvite>
        {
            new() { Id = "inv-1", Role = ChannelRole.Editor, InviteeName = _ar ? "إبراهيم خليل" : "Ibrahim Khalil", ExpiresAt = at.AddDays(5).AddHours(3) },
            new() { Id = "inv-2", Role = ChannelRole.Moderator, InviteeEmail = "volunteer@example.org", ExpiresAt = at.AddHours(6) },
        };
        _templates = new List<UploadTemplate>
        {
            new()
            {
                Id = "tpl-1", NameEn = "Friday khutbah", NameAr = "خطبة الجمعة", IsDefault = true, UsageCount = 14,
                TitleEn = "Friday khutbah | {{date}}", TitleAr = "خطبة الجمعة | {{hijri_date}}",
                DescriptionEn = "Recorded at {{channel_name}} on {{weekday}}.", DescriptionAr = "سُجّلت في {{channel_name}} يوم {{weekday}}.",
                Tags = new[] { "khutbah", "Friday", "جمعة" }, Category = "khutbah", Visibility = "public", Language = "ar",
            },
            new()
            {
                Id = "tpl-2", NameEn = "Quran recitation", NameAr = "تلاوة القرآن", UsageCount = 3,
                TitleEn = "Surah {{surah}}, ayat {{ayah}}", TitleAr = "سورة {{surah}}، الآيات {{ayah}}",
                Tags = new[] { "Quran", "tilawah" }, Category = "quran_recitation", Visibility = "unlisted", Language = "ar",
            },
        };
        _defaultId = "tpl-1";
    }

    public Task<TeamState> TeamAsync(string channelId, CancellationToken cancellationToken = default) => Task.FromResult(Team());

    private TeamState Team()
    {
        lock (_gate) return new TeamState { Members = _members.ToList(), Invites = _invites.ToList(), MaxMembers = 20 };
    }

    public Task<TeamState> InviteAsync(string channelId, string who, ChannelRole role, CancellationToken cancellationToken = default)
    {
        var (email, handle) = ChannelSettingsRules.InviteTarget(who);
        if (handle is "missing") throw StudioApiException.FromServer("No such handle", 404, "person_not_found");
        lock (_gate)
        {
            _invites.Insert(0, new TeamInvite
            {
                Id = "inv-new-" + ++_ids,
                Role = role,
                InviteeEmail = email,
                InviteeName = handle == null ? null : _ar ? "أكاديمية النور" : "Noor Academy",
                ExpiresAt = _now().AddDays(7),
            });
        }

        return Task.FromResult(Team());
    }

    public Task<IReadOnlyList<TeamPerson>> PeopleAsync(string channelId, string query, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<TeamPerson> people = new[]
        {
            new TeamPerson { Id = "demo-c7", Name = _ar ? "أكاديمية النور" : "Noor Academy", Handle = "nooracademy" },
            new TeamPerson { Id = "demo-c8", Name = _ar ? "نور الهدى" : "Noor Al-Huda", Handle = "noorhuda" },
        };
        var q = query.Trim().TrimStart('@');
        return Task.FromResult<IReadOnlyList<TeamPerson>>(people.Where(p => p.Handle.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList());
    }

    public Task<TeamState> CancelInviteAsync(string channelId, string inviteId, CancellationToken cancellationToken = default)
    {
        lock (_gate) _invites.RemoveAll(i => i.Id == inviteId);
        return Task.FromResult(Team());
    }

    public Task<TeamState> ChangeRoleAsync(string channelId, string userId, ChannelRole role, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var i = _members.FindIndex(m => m.UserId == userId);
            if (i >= 0) _members[i] = new TeamMember { UserId = userId, Role = role, DisplayName = _members[i].DisplayName };
        }

        return Task.FromResult(Team());
    }

    public Task RemoveMemberAsync(string channelId, string userId, CancellationToken cancellationToken = default)
    {
        lock (_gate) _members.RemoveAll(m => m.UserId == userId);
        return Task.CompletedTask;
    }

    public Task<TeamActivityPage> ActivityAsync(string channelId, string? cursor, CancellationToken cancellationToken = default)
    {
        var at = _now();
        string Name(string en, string ar) => _ar ? ar : en;
        if (cursor == "page-2")
        {
            return Task.FromResult(new TeamActivityPage
            {
                Entries = new[]
                {
                    new TeamActivityEntry { Id = "a7", Action = "role_changed", ActorId = "demo-1", ActorName = Name("Abdullah Al-Amin", "عبد الله الأمين"), TargetUserId = "demo-23", TargetName = Name("Maryam Ali", "مريم علي"), OldRole = ChannelRole.Editor, NewRole = ChannelRole.Moderator, CreatedAt = at.AddDays(-9) },
                    new TeamActivityEntry { Id = "a8", Action = "invite_accepted", ActorId = "demo-21", ActorName = Name("Fatima Al-Zahra", "فاطمة الزهراء"), NewRole = ChannelRole.Admin, CreatedAt = at.AddDays(-12) },
                    new TeamActivityEntry { Id = "a9", Action = "member_removed_account_deleted", ActorId = "system", TargetUserId = ChannelSettingsRules.DeletedUserId, CreatedAt = at.AddDays(-20) },
                },
            });
        }

        return Task.FromResult(new TeamActivityPage
        {
            Entries = new[]
            {
                new TeamActivityEntry { Id = "a1", Action = "invite_sent", ActorId = "demo-1", ActorName = Name("Abdullah Al-Amin", "عبد الله الأمين"), TargetUserId = "demo-24", TargetName = Name("Ibrahim Khalil", "إبراهيم خليل"), NewRole = ChannelRole.Editor, CreatedAt = at.AddHours(-2) },
                new TeamActivityEntry { Id = "a2", Action = "invite_sent", ActorId = "demo-1", ActorName = Name("Abdullah Al-Amin", "عبد الله الأمين"), NewRole = ChannelRole.Moderator, CreatedAt = at.AddHours(-3) },
                new TeamActivityEntry { Id = "a3", Action = "video_deleted", ActorId = "demo-22", ActorName = Name("Yusuf Ahmed", "يوسف أحمد"), CreatedAt = at.AddDays(-1) },
                new TeamActivityEntry { Id = "a4", Action = "comment_removed", ActorId = "demo-23", ActorName = Name("Maryam Ali", "مريم علي"), CreatedAt = at.AddDays(-2) },
                new TeamActivityEntry { Id = "a5", Action = "channel_edited", ActorId = "demo-21", ActorName = Name("Fatima Al-Zahra", "فاطمة الزهراء"), CreatedAt = at.AddDays(-4) },
                new TeamActivityEntry { Id = "a6", Action = "member_left", ActorId = "demo-25", ActorName = Name("Hamza Saleh", "حمزة صالح"), CreatedAt = at.AddDays(-6) },
            },
            NextCursor = "page-2",
        });
    }

    public Task<CreatorLimits> CreatorAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new CreatorLimits { HasTier = true, TierName = "Creator", TierNameAr = "صانع محتوى", PerHour = 10, PerDay = 50 });

    public Task<MoveState> MoveStateAsync(string channelId, CancellationToken cancellationToken = default)
    {
        lock (_gate) return Task.FromResult(new MoveState { Offer = _offer });
    }

    private MovePerson Fatima => new()
    {
        UserId = "demo-21",
        Name = "Fatima Al-Zahra",
        NameLocalized = new Dictionary<string, string> { ["en"] = "Fatima Al-Zahra", ["ar"] = "فاطمة الزهراء" },
    };

    public Task<IReadOnlyList<MovePerson>> MoveReceiversAsync(string channelId, string query, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<MovePerson> all = new[] { Fatima };
        return Task.FromResult<IReadOnlyList<MovePerson>>(all.Where(p => query.Length == 0 || (p.Name ?? "").Contains(query, StringComparison.OrdinalIgnoreCase) || p.NameLocalized.Values.Any(n => n.Contains(query, StringComparison.Ordinal))).ToList());
    }

    public Task OfferMoveAsync(string channelId, string toUserId, string confirm, bool keepContactEmail, CancellationToken cancellationToken = default)
    {
        if (!ChannelSettingsRules.MoveConfirmed(confirm, "alnoor")) throw StudioApiException.FromServer("Type the handle", 400, "move_confirm_mismatch");
        lock (_gate) _offer = new MoveOffer { Id = "offer-1", Status = "offered", ExpiresAt = _now().AddDays(6).AddHours(2), To = Fatima };
        return Task.CompletedTask;
    }

    public Task WithdrawMoveAsync(string offerId, CancellationToken cancellationToken = default)
    {
        lock (_gate) _offer = null;
        return Task.CompletedTask;
    }

    public Task<string?> DeleteChannelAsync(string channelId, string? newMainChannelId, CancellationToken cancellationToken = default) =>
        throw StudioApiException.FromServer("The demo channel stays", 403, "forbidden");

    public Task<UploadTemplateList> TemplatesAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate) return Task.FromResult(new UploadTemplateList { Templates = _templates.Select(t => t.Clone()).ToList(), DefaultId = _defaultId });
    }

    public Task SaveTemplateAsync(UploadTemplate template, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var copy = template.Clone();
            if (copy.Id.Length == 0)
            {
                copy.Id = "tpl-new-" + ++_ids;
                _templates.Add(copy);
            }
            else
            {
                var i = _templates.FindIndex(t => t.Id == copy.Id);
                if (i >= 0) _templates[i] = copy;
            }

            if (copy.IsDefault) _defaultId = copy.Id;
        }

        return Task.CompletedTask;
    }

    public Task DeleteTemplateAsync(string templateId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _templates.RemoveAll(t => t.Id == templateId);
            if (_defaultId == templateId) _defaultId = null;
        }

        return Task.CompletedTask;
    }

    public Task SetDefaultTemplateAsync(string templateId, CancellationToken cancellationToken = default)
    {
        lock (_gate) _defaultId = templateId;
        return Task.CompletedTask;
    }
}

/// <summary>The General and Permissions CI scenes (AUN_DEMO_SCENE).</summary>
public static class SettingsScenes
{
    public static readonly IReadOnlyList<string> General = new[] { "general-move", "general-offer", "general-template", "general-delete" };
    public static readonly IReadOnlyList<string> Permissions = new[] { "permissions-activity", "permissions-invite" };

    public static bool Is(string? scene) => scene != null && (General.Contains(scene) || Permissions.Contains(scene));

    /// <summary>The page a scene is on.</summary>
    public static string PageOf(string scene) => Permissions.Contains(scene) ? "permissions" : "general";

    /// <summary>The section the frame scrolls to; null for the top.</summary>
    public static string? Section(string scene) => scene switch
    {
        "general-template" => "uploadDefaults",
        "general-delete" => "danger",
        _ => null,
    };

    public static async Task RunAsync(GeneralViewModel general, TeamViewModel team, string scene)
    {
        switch (scene)
        {
            case "general-move":
            case "general-offer":
                await general.OpenMoveAsync();
                if (general.Receivers.FirstOrDefault() is { } person) general.ChooseReceiver(person);
                general.KeepContactEmail = true;
                general.MoveTyped = "@alnoor";
                if (scene == "general-offer") await general.SendOfferAsync();
                break;
            case "general-template":
                await general.UploadDefaults.LoadAsync();
                if (general.UploadDefaults.Templates.FirstOrDefault() is { } template) general.UploadDefaults.Edit(template);
                break;
            case "general-delete":
                general.OpenDelete();
                general.DeleteTyped = general.DeleteName.Length > 3 ? general.DeleteName.Substring(0, 3) : "";
                break;
            case "permissions-activity":
                team.Tab = "activity";
                await team.LoadActivityAsync(null);
                break;
            case "permissions-invite":
                team.InviteRole = ChannelRole.Moderator;
                await team.TypedAsync("@noor");
                break;
        }
    }

    public static bool GeneralOk(GeneralViewModel vm, string? scene) => !vm.IsLoading && vm.IsOwner && vm.Limits != null && vm.UploadDefaults.Loaded && scene switch
    {
        "general-move" => vm.MoveOpen && vm.CanSendOffer,
        "general-offer" => vm.Move?.Offer != null && vm.MoveNotice is { IsError: false },
        "general-template" => vm.UploadDefaults.Editing != null,
        "general-delete" => vm.DeleteOpen && !vm.DeleteConfirmed,
        _ => !vm.MoveOpen && vm.Move != null,
    };

    public static bool PermissionsOk(TeamViewModel vm, string? scene) => !vm.IsLoading && vm.Team != null && scene switch
    {
        "permissions-activity" => vm.Tab == "activity" && vm.ActivityLoaded && !vm.ActivityLoading,
        "permissions-invite" => vm.People.Count > 0,
        _ => vm.Tab == "team",
    };
}
#endif
