using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AlUmmahNow.CoreBridge.Studio
{
    /// <summary>
    /// Studio → Settings → General and Permissions (web <c>components/studio/settings/GeneralTab.tsx</c>,
    /// <c>components/ChannelTeam</c>, <c>components/ChannelMoves/MoveChannel.tsx</c>, <c>DeleteChannelDialog.tsx</c> and
    /// <c>app/[locale]/settings/upload-defaults</c>): the rules the web applies before it calls the API.
    /// </summary>
    public static class ChannelSettingsRules
    {
        /// <summary>The roles a member can hold, in the web's order (shared-types CHANNEL_MEMBER_ROLES).</summary>
        public static readonly IReadOnlyList<ChannelRole> MemberRoles = new[] { ChannelRole.Admin, ChannelRole.Editor, ChannelRole.Moderator };

        /// <summary>Team failure codes the page has words for (web lib/channels/team.ts KNOWN); anything else is <c>generic</c>.</summary>
        public static readonly IReadOnlyList<string> TeamErrors = new[]
        {
            "person_not_found", "already_member", "cannot_invite_owner", "member_limit", "forbidden", "already_invited", "pending_limit",
            "rate_limited", "shared_limit", "invite_not_found", "invalid_email",
        };

        /// <summary>Activity log actions with their own sentence (shared-types CHANNEL_AUDIT_ACTIONS); others read as <c>channel_edited</c>.</summary>
        public static readonly IReadOnlyList<string> ActivityActions = new[]
        {
            "invite_sent", "invite_sent_email", "invite_cancelled", "invite_accepted", "invite_declined", "invite_expired", "role_changed",
            "member_removed", "member_left", "member_removed_account_deleted", "transfer_kept_old_owner", "video_deleted", "channel_edited",
            "stream_key_rotated", "comment_removed", "post_deleted",
        };

        /// <summary>Move refusals with the API error catalogue's own sentence (shared-types api-error.ts); others are <c>server_error</c>.</summary>
        public static readonly IReadOnlyList<string> MoveErrors = new[]
        {
            "move_not_owner", "move_already_owner", "reauth_required", "move_confirm_mismatch", "receiver_not_channel_admin", "official_handle",
            "move_in_progress", "move_channel_live", "move_channel_has_support", "move_channel_suspended", "channel_under_review",
            "move_check_unavailable", "move_receiver_not_allowed", "move_receiver_channel_limit", "moved_recently", "offer_not_found",
            "channel_not_found", "rate_limited", "feature_off", "service_unavailable", "server_error",
        };

        /// <summary>Days between an owner's moves of a channel (api-videos MOVE_COOLDOWN_DAYS).</summary>
        public const int MoveCooldownDays = 30;

        /// <summary>The deleted-account id the activity log uses for someone whose account is gone.</summary>
        public const string DeletedUserId = "deleted-user";

        public static string RoleKey(ChannelRole role) => role switch
        {
            ChannelRole.Owner => "owner",
            ChannelRole.Admin => "admin",
            ChannelRole.Editor => "editor",
            _ => "moderator",
        };

        public static ChannelRole? ParseRole(string? value) => value switch
        {
            "owner" => ChannelRole.Owner,
            "admin" => ChannelRole.Admin,
            "editor" => ChannelRole.Editor,
            "moderator" => ChannelRole.Moderator,
            _ => null,
        };

        /// <summary>shared-types canManageRole: channel admins need <c>members.manage_admins</c>, other roles <c>members.manage</c>.</summary>
        public static bool CanManageRole(StudioChannel? actor, ChannelRole target) =>
            actor != null && target != ChannelRole.Owner && actor.Can(target == ChannelRole.Admin ? "members.manage_admins" : "members.manage");

        /// <summary>The roles the viewer can give (Invite and Change role).</summary>
        public static IReadOnlyList<ChannelRole> Grantable(StudioChannel? actor) => MemberRoles.Where(r => CanManageRole(actor, r)).ToList();

        /// <summary>
        /// Who an invitation goes to (web inviteTarget, CHANNEL-ROLES §4.1): an email when it has an @ that is not the first
        /// character, otherwise an @handle without its leading @s.
        /// </summary>
        public static (string? Email, string? Handle) InviteTarget(string input)
        {
            var value = (input ?? "").Trim();
            if (!value.StartsWith("@", StringComparison.Ordinal) && value.IndexOf('@') >= 0) return (value, null);
            return (null, value.TrimStart('@'));
        }

        /// <summary>Whole days until <paramref name="at"/> (0 = today), never negative (web daysUntil).</summary>
        public static int DaysUntil(DateTimeOffset at, DateTimeOffset now)
        {
            var days = Math.Floor((at - now).TotalDays);
            return days > 0 ? (int)days : 0;
        }

        /// <summary>The team failure's string key under <c>studio.team.error.</c>.</summary>
        public static string TeamErrorKey(string? code) => code != null && TeamErrors.Contains(code) ? code : "generic";

        /// <summary>The move refusal's string key under <c>studio.move.error.</c> (web moveErrorMessage).</summary>
        public static string MoveErrorKey(string? code, int? status)
        {
            if (code != null && MoveErrors.Contains(code)) return code;
            return status == 503 ? "service_unavailable" : "server_error";
        }

        /// <summary>The activity sentence's key: an email invitation has no target account and never shows the address.</summary>
        public static string ActivityKey(TeamActivityEntry entry)
        {
            var key = entry.Action == "invite_sent" && string.IsNullOrEmpty(entry.TargetUserId) ? "invite_sent_email" : entry.Action;
            return ActivityActions.Contains(key) ? key : "channel_edited";
        }

        /// <summary>
        /// Delete channel's typed check (web DeleteChannelDialog): the channel's name, or, for a channel with no name, its
        /// id, trimmed.
        /// </summary>
        public static bool DeleteConfirmed(string typed, StudioChannel channel)
        {
            var value = (typed ?? "").Trim();
            if (value.Length == 0) return false;
            var name = (channel.Name ?? "").Trim();
            return value == name || (name.Length == 0 && value == channel.Id);
        }

        /// <summary>
        /// Move channel's typed check (web MoveForm): the @handle, with or without its @, any case, without the bidi
        /// isolates a copied label brings.
        /// </summary>
        public static bool MoveConfirmed(string typed, string? handle)
        {
            if (string.IsNullOrEmpty(handle)) return false;
            var value = StripBidi(typed ?? "").Trim();
            if (value.StartsWith("@", StringComparison.Ordinal)) value = value.Substring(1);
            return string.Equals(value, handle, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>What the API is sent as <c>confirm</c>: the typed text without bidi controls, trimmed.</summary>
        public static string MoveConfirmText(string typed) => StripBidi(typed ?? "").Trim();

        private static string StripBidi(string s) =>
            new string(s.Where(c => !(c >= '‪' && c <= '‮') && !(c >= '⁦' && c <= '⁩') && c != '‎' && c != '‏' && c != '؜').ToArray());

        /// <summary>A move person's name in <paramref name="language"/>: their localized name, else their name, else null.</summary>
        public static string? MoveName(MovePerson person, string language)
        {
            if (person.NameLocalized.TryGetValue(language, out var local) && !string.IsNullOrWhiteSpace(local)) return local.Trim();
            return string.IsNullOrWhiteSpace(person.Name) ? null : person.Name!.Trim();
        }
    }

    /// <summary>One person on the channel's team (GET /api/channels/:id/members).</summary>
    public sealed class TeamMember
    {
        public string UserId { get; set; } = "";
        public ChannelRole Role { get; set; }
        public string? DisplayName { get; set; }
        public string? AvatarUrl { get; set; }
        public bool IsYou { get; set; }

        public static TeamMember Read(JsonElement m) => new TeamMember
        {
            UserId = J.Str(m, "userId") ?? "",
            Role = ChannelSettingsRules.ParseRole(J.Str(m, "role")) ?? ChannelRole.Moderator,
            DisplayName = J.Str(m, "displayName"),
            AvatarUrl = J.Str(m, "avatarUrl"),
            IsYou = J.Bool(m, "isYou"),
        };
    }

    /// <summary>A pending invitation (shared-types ChannelInviteView).</summary>
    public sealed class TeamInvite
    {
        public string Id { get; set; } = "";
        public ChannelRole Role { get; set; }
        public string? InviteeName { get; set; }
        public string? InviteeEmail { get; set; }
        public DateTimeOffset? ExpiresAt { get; set; }

        public static TeamInvite Read(JsonElement i) => new TeamInvite
        {
            Id = J.Str(i, "id") ?? "",
            Role = ChannelSettingsRules.ParseRole(J.Str(i, "role")) ?? ChannelRole.Moderator,
            InviteeName = J.Str(i, "inviteeName"),
            InviteeEmail = J.Str(i, "inviteeEmail"),
            ExpiresAt = J.Date(i, "expiresAt"),
        };
    }

    public sealed class TeamState
    {
        public IReadOnlyList<TeamMember> Members { get; set; } = Array.Empty<TeamMember>();
        public IReadOnlyList<TeamInvite> Invites { get; set; } = Array.Empty<TeamInvite>();
        public int MaxMembers { get; set; } = 20;

        public static TeamState Read(JsonElement root)
        {
            var d = J.Result(root);
            return new TeamState
            {
                Members = J.Array(d, "members").Select(TeamMember.Read).Where(m => m.UserId.Length > 0).ToList(),
                Invites = J.Array(d, "invites").Select(TeamInvite.Read).Where(i => i.Id.Length > 0).ToList(),
                MaxMembers = (int)(J.NumOrNull(d, "maxMembers") ?? 20),
            };
        }
    }

    /// <summary>One activity log row (shared-types ChannelAuditEntry; never an email address).</summary>
    public sealed class TeamActivityEntry
    {
        public string Id { get; set; } = "";
        public string Action { get; set; } = "";
        public string? ActorId { get; set; }
        public string? ActorName { get; set; }
        public string? TargetUserId { get; set; }
        public string? TargetName { get; set; }
        public ChannelRole? OldRole { get; set; }
        public ChannelRole? NewRole { get; set; }
        public DateTimeOffset? CreatedAt { get; set; }

        public static TeamActivityEntry Read(JsonElement e) => new TeamActivityEntry
        {
            Id = J.Str(e, "id") ?? "",
            Action = J.Str(e, "action") ?? "",
            ActorId = J.Str(e, "actorId"),
            ActorName = J.Str(e, "actorName"),
            TargetUserId = J.Str(e, "targetUserId"),
            TargetName = J.Str(e, "targetName"),
            OldRole = ChannelSettingsRules.ParseRole(J.Str(e, "oldRole")),
            NewRole = ChannelSettingsRules.ParseRole(J.Str(e, "newRole")),
            CreatedAt = J.Date(e, "createdAt"),
        };
    }

    public sealed class TeamActivityPage
    {
        public IReadOnlyList<TeamActivityEntry> Entries { get; set; } = Array.Empty<TeamActivityEntry>();
        public string? NextCursor { get; set; }

        public static TeamActivityPage Read(JsonElement root)
        {
            var d = J.Result(root);
            return new TeamActivityPage
            {
                Entries = J.Array(d, "entries").Select(TeamActivityEntry.Read).Where(e => e.Id.Length > 0).ToList(),
                NextCursor = J.Str(d, "nextCursor") is { Length: > 0 } c ? c : null,
            };
        }
    }

    /// <summary>The owner's creator tier and its upload limits (GET /api/me/creator: tier, limits).</summary>
    public sealed class CreatorLimits
    {
        /// <summary>No tier: nobody can upload to the owner's channels.</summary>
        public bool HasTier { get; set; }

        public string? TierName { get; set; }
        public string? TierNameAr { get; set; }

        /// <summary>Null with a tier: no limits.</summary>
        public int? PerHour { get; set; }

        public int? PerDay { get; set; }

        public bool Unlimited => HasTier && (PerHour == null || PerDay == null);

        /// <summary>The tier's own Arabic name in Arabic, its name otherwise (web GeneralTab).</summary>
        public string? NameIn(string language) => language == "ar" && !string.IsNullOrWhiteSpace(TierNameAr) ? TierNameAr : TierName;

        public static CreatorLimits Read(JsonElement root)
        {
            var d = J.Result(root);
            var tier = d.ValueKind == JsonValueKind.Object && d.TryGetProperty("tier", out var t) && t.ValueKind == JsonValueKind.Object ? t : default;
            var limits = d.ValueKind == JsonValueKind.Object && d.TryGetProperty("limits", out var l) && l.ValueKind == JsonValueKind.Object ? l : default;
            return new CreatorLimits
            {
                HasTier = tier.ValueKind == JsonValueKind.Object,
                TierName = tier.ValueKind == JsonValueKind.Object ? J.Str(tier, "name") : null,
                TierNameAr = tier.ValueKind == JsonValueKind.Object ? J.Str(tier, "nameAr") : null,
                PerHour = limits.ValueKind == JsonValueKind.Object && J.NumOrNull(limits, "perHour") is double h ? (int?)h : null,
                PerDay = limits.ValueKind == JsonValueKind.Object && J.NumOrNull(limits, "perDay") is double dd ? (int?)dd : null,
            };
        }
    }

    /// <summary>A person in a move offer, or an admin who could receive the channel.</summary>
    public sealed class MovePerson
    {
        public string UserId { get; set; } = "";
        public string? Name { get; set; }
        public IReadOnlyDictionary<string, string> NameLocalized { get; set; } = new Dictionary<string, string>();
        public string? AvatarUrl { get; set; }

        public static MovePerson Read(JsonElement p)
        {
            var names = new Dictionary<string, string>();
            if (p.ValueKind == JsonValueKind.Object && p.TryGetProperty("nameLocalized", out var nl) && nl.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in nl.EnumerateObject())
                {
                    if (prop.Value.ValueKind == JsonValueKind.String) names[prop.Name] = prop.Value.GetString() ?? "";
                }
            }

            return new MovePerson { UserId = J.Str(p, "userId") ?? "", Name = J.Str(p, "name"), NameLocalized = names, AvatarUrl = J.Str(p, "avatarUrl") };
        }
    }

    /// <summary>An open offer to move the channel (web MoveOffer).</summary>
    public sealed class MoveOffer
    {
        public string Id { get; set; } = "";

        /// <summary>offered, accepting, moved, declined, cancelled, expired, stopped, refused.</summary>
        public string Status { get; set; } = "offered";

        public DateTimeOffset? ExpiresAt { get; set; }
        public MovePerson To { get; set; } = new MovePerson();

        public static MoveOffer Read(JsonElement o) => new MoveOffer
        {
            Id = J.Str(o, "id") ?? "",
            Status = J.Str(o, "status") ?? "offered",
            ExpiresAt = J.Date(o, "expiresAt"),
            To = o.TryGetProperty("to", out var to) ? MovePerson.Read(to) : new MovePerson(),
        };
    }

    /// <summary>GET /api/channels/:id/move-offers: the open offer, or when the channel may move again.</summary>
    public sealed class MoveState
    {
        public MoveOffer? Offer { get; set; }

        /// <summary>From when the owner may move the channel again; null: now.</summary>
        public DateTimeOffset? MovableAt { get; set; }

        public static MoveState Read(JsonElement root)
        {
            var d = J.Result(root);
            return new MoveState
            {
                Offer = d.ValueKind == JsonValueKind.Object && d.TryGetProperty("offer", out var o) && o.ValueKind == JsonValueKind.Object ? MoveOffer.Read(o) : null,
                MovableAt = J.Date(d, "movableAt"),
            };
        }
    }

    /// <summary>An upload default (shared-types UploadTemplate): the fields the web's template editor reads and writes.</summary>
    public sealed class UploadTemplate
    {
        public static readonly IReadOnlyList<string> Visibilities = new[] { "public", "private", "unlisted" };
        public static readonly IReadOnlyList<string> Languages = new[] { "en", "ar" };

        public string Id { get; set; } = "";
        public string NameEn { get; set; } = "";
        public string NameAr { get; set; } = "";
        public string Description { get; set; } = "";
        public bool IsDefault { get; set; }
        public int UsageCount { get; set; }
        public string TitleEn { get; set; } = "";
        public string TitleAr { get; set; } = "";
        public string DescriptionEn { get; set; } = "";
        public string DescriptionAr { get; set; } = "";
        public IReadOnlyList<string> Tags { get; set; } = Array.Empty<string>();
        public string? Category { get; set; }
        public string Visibility { get; set; } = "public";
        public string Language { get; set; } = "en";

        public UploadTemplate Clone() => (UploadTemplate)MemberwiseClone();

        /// <summary>The name in <paramref name="language"/>: Arabic when there is one, the name otherwise (web list).</summary>
        public string NameIn(string language) => language == "ar" && NameAr.Trim().Length > 0 ? NameAr.Trim() : NameEn.Trim().Length > 0 ? NameEn.Trim() : NameAr.Trim();

        /// <summary>Why it can't be saved (web TemplateEditorModal): <c>nameRequired</c>, <c>titleRequired</c>, or null.</summary>
        public string? Problem()
        {
            if (NameEn.Trim().Length == 0 && NameAr.Trim().Length == 0) return "nameRequired";
            if (TitleEn.Trim().Length == 0 && TitleAr.Trim().Length == 0) return "titleRequired";
            return null;
        }

        /// <summary>Tags as the web splits them: commas (Latin or Arabic) and new lines, trimmed, no empties, no repeats.</summary>
        public static IReadOnlyList<string> SplitTags(string text) =>
            (text ?? "").Split(new[] { ',', '،', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(t => t.Trim()).Where(t => t.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        public static UploadTemplate Read(JsonElement t)
        {
            var fields = t.TryGetProperty("template", out var f) && f.ValueKind == JsonValueKind.Object ? f : default;
            string Pair(JsonElement e, string name, string lang) =>
                e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Object ? J.Str(p, lang) ?? "" : "";
            var name = J.Str(t, "name") ?? "";
            var language = J.Str(fields, "language");
            return new UploadTemplate
            {
                Id = J.Str(t, "id") ?? "",
                NameEn = Pair(t, "nameLocalized", "en") is { Length: > 0 } ne ? ne : name,
                NameAr = Pair(t, "nameLocalized", "ar"),
                Description = J.Str(t, "description") ?? "",
                IsDefault = J.Bool(t, "isDefault"),
                UsageCount = (int)J.Num(t, "usageCount"),
                TitleEn = Pair(fields, "titleLocalized", "en") is { Length: > 0 } te ? te : J.Str(fields, "title") ?? "",
                TitleAr = Pair(fields, "titleLocalized", "ar"),
                DescriptionEn = Pair(fields, "descriptionLocalized", "en") is { Length: > 0 } de ? de : J.Str(fields, "description") ?? "",
                DescriptionAr = Pair(fields, "descriptionLocalized", "ar"),
                Tags = J.Array(fields, "tags").Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToList(),
                Category = J.Str(fields, "category") is { Length: > 0 } c ? c : null,
                Visibility = J.Str(fields, "visibility") is { } v && Visibilities.Contains(v) ? v : "public",
                Language = language == "ar" ? "ar" : "en",
            };
        }

        /// <summary>The create/update body, as the web's editor sends it.</summary>
        public string Body() => CaptionJson.Write(w =>
        {
            var nameEn = NameEn.Trim();
            var nameAr = NameAr.Trim();
            var titleEn = TitleEn.Trim();
            var titleAr = TitleAr.Trim();
            w.WriteStartObject();
            w.WriteString("name", nameEn.Length > 0 ? nameEn : nameAr);
            if (nameAr.Length > 0) WritePair(w, "nameLocalized", nameEn, nameAr);
            if (Description.Length > 0) w.WriteString("description", Description);
            w.WriteBoolean("isDefault", IsDefault);
            w.WritePropertyName("template");
            w.WriteStartObject();
            w.WriteString("title", titleEn.Length > 0 ? titleEn : titleAr);
            if (titleAr.Length > 0) WritePair(w, "titleLocalized", titleEn, titleAr);
            if (DescriptionEn.Length > 0) w.WriteString("description", DescriptionEn);
            if (DescriptionAr.Length > 0) WritePair(w, "descriptionLocalized", DescriptionEn, DescriptionAr);
            if (Tags.Count > 0)
            {
                w.WritePropertyName("tags");
                w.WriteStartArray();
                foreach (var tag in Tags) w.WriteStringValue(tag);
                w.WriteEndArray();
            }

            if (!string.IsNullOrEmpty(Category)) w.WriteString("category", Category);
            w.WriteString("visibility", Visibility);
            w.WriteString("language", Language);
            w.WriteEndObject();
            w.WriteEndObject();
        });

        private static void WritePair(Utf8JsonWriter w, string name, string en, string ar)
        {
            w.WritePropertyName(name);
            w.WriteStartObject();
            w.WriteString("en", en);
            w.WriteString("ar", ar);
            w.WriteEndObject();
        }
    }

    /// <summary>GET /api/upload-defaults: <c>{result: {templates, defaultTemplateId}}</c>, or the list unwrapped (web parseTemplateListResponse).</summary>
    public sealed class UploadTemplateList
    {
        public IReadOnlyList<UploadTemplate> Templates { get; set; } = Array.Empty<UploadTemplate>();
        public string? DefaultId { get; set; }

        public static UploadTemplateList Read(JsonElement root)
        {
            var d = J.Result(root);
            var templates = J.Array(d, "templates").Select(UploadTemplate.Read).Where(t => t.Id.Length > 0).ToList();
            var id = J.Str(d, "defaultTemplateId") is { Length: > 0 } x ? x : templates.FirstOrDefault(t => t.IsDefault)?.Id;
            return new UploadTemplateList { Templates = templates, DefaultId = id };
        }
    }

    /// <summary>The template variables (web lib/upload/template-variables.ts TEMPLATE_VARIABLES), in its order and groups.</summary>
    public sealed class TemplateVariable
    {
        public TemplateVariable(string token, string group, bool requiresInput = false)
        {
            Token = token;
            Group = group;
            RequiresInput = requiresInput;
        }

        /// <summary><c>{{date}}</c> … ; its description is <c>studio.uploadDefaults.variable.{Key}</c>.</summary>
        public string Token { get; }

        public string Key => Token.Trim('{', '}');

        /// <summary>datetime, islamic, episode, quran, channel, video.</summary>
        public string Group { get; }

        public bool RequiresInput { get; }

        public static readonly IReadOnlyList<string> Groups = new[] { "datetime", "islamic", "episode", "quran", "channel", "video" };

        public static readonly IReadOnlyList<TemplateVariable> All = new[]
        {
            new TemplateVariable("{{date}}", "datetime"), new TemplateVariable("{{time}}", "datetime"), new TemplateVariable("{{datetime}}", "datetime"),
            new TemplateVariable("{{year}}", "datetime"), new TemplateVariable("{{month}}", "datetime"), new TemplateVariable("{{day}}", "datetime"),
            new TemplateVariable("{{weekday}}", "datetime"),
            new TemplateVariable("{{hijri_date}}", "islamic"), new TemplateVariable("{{hijri_year}}", "islamic"), new TemplateVariable("{{hijri_month}}", "islamic"),
            new TemplateVariable("{{islamic_month}}", "islamic"),
            new TemplateVariable("{{episode}}", "episode", true), new TemplateVariable("{{season}}", "episode", true),
            new TemplateVariable("{{series_name}}", "episode", true), new TemplateVariable("{{part}}", "episode", true),
            new TemplateVariable("{{surah}}", "quran", true), new TemplateVariable("{{ayah}}", "quran", true), new TemplateVariable("{{juz}}", "quran", true),
            new TemplateVariable("{{channel_name}}", "channel"), new TemplateVariable("{{uploader_name}}", "channel"),
            new TemplateVariable("{{video_title}}", "video"), new TemplateVariable("{{video_duration}}", "video"), new TemplateVariable("{{upload_date}}", "video"),
        };
    }

    /// <summary>A public channel offered while typing who to invite (found by name or @handle).</summary>
    public sealed class TeamPerson
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Handle { get; set; } = "";
        public string? AvatarUrl { get; set; }

        /// <summary>GET /api/search/suggestions: an array, or <c>{data: [...]}</c>; only channels with a handle.</summary>
        public static IReadOnlyList<TeamPerson> ReadList(JsonElement root, string? exceptChannelId)
        {
            var items = root.ValueKind == JsonValueKind.Array ? root.EnumerateArray().ToList() : J.Array(root, "data").ToList();
            return items.Select(i => new TeamPerson
                {
                    Id = J.Str(i, "id") ?? "",
                    Name = J.Str(i, "text") ?? "",
                    Handle = J.Str(i, "handle") ?? "",
                    AvatarUrl = J.Str(i, "thumbnailUrl"),
                })
                .Where(p => p.Handle.Length > 0 && p.Id != exceptChannelId)
                .ToList();
        }
    }

    /// <summary>The General and Permissions pages' API (api-videos).</summary>
    public interface IStudioChannelSettingsApi
    {
        /// <summary>GET /api/channels/:id/members: members, pending invitations and the team's size limit.</summary>
        Task<TeamState> TeamAsync(string channelId, CancellationToken cancellationToken = default);

        /// <summary>POST /api/channels/:id/invites {email|handle, role}: the team after inviting.</summary>
        Task<TeamState> InviteAsync(string channelId, string who, ChannelRole role, CancellationToken cancellationToken = default);

        /// <summary>
        /// GET /api/search/suggestions?types=channel&amp;limit=6: public channels for what was typed (never for an email, and
        /// not this channel).
        /// </summary>
        Task<IReadOnlyList<TeamPerson>> PeopleAsync(string channelId, string query, CancellationToken cancellationToken = default);

        /// <summary>DELETE /api/channels/:id/invites/:inviteId: the team after cancelling.</summary>
        Task<TeamState> CancelInviteAsync(string channelId, string inviteId, CancellationToken cancellationToken = default);

        /// <summary>PUT /api/channels/:id/members/:userId {role}: the team after the change.</summary>
        Task<TeamState> ChangeRoleAsync(string channelId, string userId, ChannelRole role, CancellationToken cancellationToken = default);

        /// <summary>DELETE /api/channels/:id/members/:userId (also Leave, with the caller's own id).</summary>
        Task RemoveMemberAsync(string channelId, string userId, CancellationToken cancellationToken = default);

        /// <summary>GET /api/channels/:id/audit?cursor: the activity log, newest first.</summary>
        Task<TeamActivityPage> ActivityAsync(string channelId, string? cursor, CancellationToken cancellationToken = default);

        /// <summary>GET /api/me/creator: the signed-in owner's tier and upload limits.</summary>
        Task<CreatorLimits> CreatorAsync(CancellationToken cancellationToken = default);

        /// <summary>GET /api/channels/:id/move-offers.</summary>
        Task<MoveState> MoveStateAsync(string channelId, CancellationToken cancellationToken = default);

        /// <summary>GET /api/channels/:id/move-receivers?q: the channel's admins who could receive it.</summary>
        Task<IReadOnlyList<MovePerson>> MoveReceiversAsync(string channelId, string query, CancellationToken cancellationToken = default);

        /// <summary>POST /api/channels/:id/move-offers {toUserId, confirm, keepContactEmail}. 403 <c>reauth_required</c> without a recent sign-in.</summary>
        Task OfferMoveAsync(string channelId, string toUserId, string confirm, bool keepContactEmail, CancellationToken cancellationToken = default);

        /// <summary>DELETE /api/move-offers/:id.</summary>
        Task WithdrawMoveAsync(string offerId, CancellationToken cancellationToken = default);

        /// <summary>DELETE /api/channels/:id?newMainChannelId=: the new main channel's id, if the server set one.</summary>
        Task<string?> DeleteChannelAsync(string channelId, string? newMainChannelId, CancellationToken cancellationToken = default);

        /// <summary>GET /api/upload-defaults (the account's templates, for every channel).</summary>
        Task<UploadTemplateList> TemplatesAsync(CancellationToken cancellationToken = default);

        /// <summary>POST /api/upload-defaults, or PUT /api/upload-defaults/:id when <see cref="UploadTemplate.Id"/> is set.</summary>
        Task SaveTemplateAsync(UploadTemplate template, CancellationToken cancellationToken = default);

        /// <summary>DELETE /api/upload-defaults/:id.</summary>
        Task DeleteTemplateAsync(string templateId, CancellationToken cancellationToken = default);

        /// <summary>PUT /api/upload-defaults/:id/default (the API has no POST route).</summary>
        Task SetDefaultTemplateAsync(string templateId, CancellationToken cancellationToken = default);
    }

    /// <summary><see cref="IStudioChannelSettingsApi"/> over <see cref="StudioHttpClient"/>.</summary>
    public sealed class StudioChannelSettingsClient : IStudioChannelSettingsApi
    {
        private readonly StudioHttpClient _http;

        public StudioChannelSettingsClient(StudioHttpClient http) => _http = http ?? throw new ArgumentNullException(nameof(http));

        private static string Channel(string channelId) => "/api/channels/" + StudioHttpClient.Segment(channelId);

        private async Task<T> Read<T>(HttpMethod method, string path, string? channelId, string? body, Func<JsonElement, T> read, IReadOnlyDictionary<string, string>? query, CancellationToken ct)
        {
            using var doc = await _http.SendJsonAsync(method, path, channelId, body, query, ct).ConfigureAwait(false);
            if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("success", out var ok) && ok.ValueKind == JsonValueKind.False)
            {
                throw StudioApiException.FromServer("The request was refused", 200, J.Str(doc.RootElement, "code") ?? J.Str(doc.RootElement, "error"));
            }

            return read(doc.RootElement);
        }

        private Task Send(HttpMethod method, string path, string? channelId, string? body, CancellationToken ct) =>
            Read<bool>(method, path, channelId, body, _ => true, null, ct);

        public Task<TeamState> TeamAsync(string channelId, CancellationToken cancellationToken = default) =>
            Read(HttpMethod.Get, Channel(channelId) + "/members", channelId, null, TeamState.Read, null, cancellationToken);

        public static string InviteBody(string who, ChannelRole role)
        {
            var (email, handle) = ChannelSettingsRules.InviteTarget(who);
            return CaptionJson.Write(w =>
            {
                w.WriteStartObject();
                if (email != null) w.WriteString("email", email);
                else w.WriteString("handle", handle);
                w.WriteString("role", ChannelSettingsRules.RoleKey(role));
                w.WriteEndObject();
            });
        }

        public Task<TeamState> InviteAsync(string channelId, string who, ChannelRole role, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(who)) throw new ArgumentException("Who to invite is empty", nameof(who));
            if (role == ChannelRole.Owner) throw new ArgumentException("The owner role can't be given", nameof(role));
            return Read(HttpMethod.Post, Channel(channelId) + "/invites", channelId, InviteBody(who, role), TeamState.Read, null, cancellationToken);
        }

        public async Task<IReadOnlyList<TeamPerson>> PeopleAsync(string channelId, string query, CancellationToken cancellationToken = default)
        {
            var q = (query ?? "").Trim().TrimStart('@');
            if (q.Length < 2 || ChannelSettingsRules.InviteTarget(query ?? "").Email != null) return Array.Empty<TeamPerson>();
            if (q.Length > 100) q = q.Substring(0, 100);
            var parameters = new Dictionary<string, string> { ["q"] = q, ["limit"] = "6", ["types"] = "channel" };
            return await Read(HttpMethod.Get, "/api/search/suggestions", null, null, root => TeamPerson.ReadList(root, channelId), parameters, cancellationToken).ConfigureAwait(false);
        }

        public Task<TeamState> CancelInviteAsync(string channelId, string inviteId, CancellationToken cancellationToken = default) =>
            Read(HttpMethod.Delete, Channel(channelId) + "/invites/" + StudioHttpClient.Segment(inviteId), channelId, null, TeamState.Read, null, cancellationToken);

        public Task<TeamState> ChangeRoleAsync(string channelId, string userId, ChannelRole role, CancellationToken cancellationToken = default)
        {
            if (role == ChannelRole.Owner) throw new ArgumentException("The owner role can't be given", nameof(role));
            var body = CaptionJson.Write(w =>
            {
                w.WriteStartObject();
                w.WriteString("role", ChannelSettingsRules.RoleKey(role));
                w.WriteEndObject();
            });
            return Read(HttpMethod.Put, Channel(channelId) + "/members/" + StudioHttpClient.Segment(userId), channelId, body, TeamState.Read, null, cancellationToken);
        }

        public Task RemoveMemberAsync(string channelId, string userId, CancellationToken cancellationToken = default) =>
            Send(HttpMethod.Delete, Channel(channelId) + "/members/" + StudioHttpClient.Segment(userId), channelId, null, cancellationToken);

        public Task<TeamActivityPage> ActivityAsync(string channelId, string? cursor, CancellationToken cancellationToken = default) =>
            Read(HttpMethod.Get, Channel(channelId) + "/audit", channelId, null, TeamActivityPage.Read,
                string.IsNullOrEmpty(cursor) ? null : new Dictionary<string, string> { ["cursor"] = cursor! }, cancellationToken);

        public Task<CreatorLimits> CreatorAsync(CancellationToken cancellationToken = default) =>
            Read(HttpMethod.Get, "/api/me/creator", null, null, CreatorLimits.Read, null, cancellationToken);

        public Task<MoveState> MoveStateAsync(string channelId, CancellationToken cancellationToken = default) =>
            Read(HttpMethod.Get, Channel(channelId) + "/move-offers", channelId, null, MoveState.Read, null, cancellationToken);

        public Task<IReadOnlyList<MovePerson>> MoveReceiversAsync(string channelId, string query, CancellationToken cancellationToken = default) =>
            Read<IReadOnlyList<MovePerson>>(HttpMethod.Get, Channel(channelId) + "/move-receivers", channelId, null,
                root => J.Array(J.Result(root), "items").Select(MovePerson.Read).Where(p => p.UserId.Length > 0).ToList(),
                string.IsNullOrWhiteSpace(query) ? null : new Dictionary<string, string> { ["q"] = query }, cancellationToken);

        public static string OfferBody(string toUserId, string confirm, bool keepContactEmail) => CaptionJson.Write(w =>
        {
            w.WriteStartObject();
            w.WriteString("toUserId", toUserId);
            w.WriteString("confirm", confirm);
            w.WriteBoolean("keepContactEmail", keepContactEmail);
            w.WriteEndObject();
        });

        public Task OfferMoveAsync(string channelId, string toUserId, string confirm, bool keepContactEmail, CancellationToken cancellationToken = default) =>
            Send(HttpMethod.Post, Channel(channelId) + "/move-offers", channelId, OfferBody(toUserId, confirm, keepContactEmail), cancellationToken);

        public Task WithdrawMoveAsync(string offerId, CancellationToken cancellationToken = default) =>
            Send(HttpMethod.Delete, "/api/move-offers/" + StudioHttpClient.Segment(offerId), null, null, cancellationToken);

        public Task<string?> DeleteChannelAsync(string channelId, string? newMainChannelId, CancellationToken cancellationToken = default) =>
            Read(HttpMethod.Delete, Channel(channelId), channelId, null, root => J.Str(J.Result(root), "newMainChannelId"),
                string.IsNullOrEmpty(newMainChannelId) ? null : new Dictionary<string, string> { ["newMainChannelId"] = newMainChannelId! }, cancellationToken);

        public Task<UploadTemplateList> TemplatesAsync(CancellationToken cancellationToken = default) =>
            Read(HttpMethod.Get, "/api/upload-defaults", null, null, UploadTemplateList.Read, null, cancellationToken);

        public Task SaveTemplateAsync(UploadTemplate template, CancellationToken cancellationToken = default)
        {
            if (template.Problem() is { } problem) throw new ArgumentException("The template can't be saved: " + problem, nameof(template));
            return template.Id.Length == 0
                ? Send(HttpMethod.Post, "/api/upload-defaults", null, template.Body(), cancellationToken)
                : Send(HttpMethod.Put, "/api/upload-defaults/" + StudioHttpClient.Segment(template.Id), null, template.Body(), cancellationToken);
        }

        public Task DeleteTemplateAsync(string templateId, CancellationToken cancellationToken = default) =>
            Send(HttpMethod.Delete, "/api/upload-defaults/" + StudioHttpClient.Segment(templateId), null, null, cancellationToken);

        public Task SetDefaultTemplateAsync(string templateId, CancellationToken cancellationToken = default) =>
            Send(HttpMethod.Put, "/api/upload-defaults/" + StudioHttpClient.Segment(templateId) + "/default", null, null, cancellationToken);
    }
}
