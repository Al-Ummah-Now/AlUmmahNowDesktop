using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AlUmmahNow.CoreBridge.Temporary;

namespace AlUmmahNow.CoreBridge.Studio
{
    /// <summary>
    /// Channel collaborations on a video (api-videos <c>collaborations.ts</c>): a channel names others on its video or
    /// recording, each one is invited and appears once it accepts. It gives nobody a role on the video.
    /// </summary>
    public enum CollaborationState { Waiting, Accepted, Declined, Cancelled, Expired, Removed, Withdrawn }

    /// <summary>What channels are named on: a video, or the recording of a stream.</summary>
    public sealed record CreditedItem(string Id, bool IsStream = false);

    /// <summary>A channel as the collaboration routes name it. The name is empty when the channel is gone or hidden.</summary>
    public sealed class CollaborationChannel
    {
        public CollaborationChannel(string id, LocalizedText name, string? handle = null, string? avatarUrl = null)
        {
            Id = id;
            Name = name;
            Handle = handle;
            AvatarUrl = avatarUrl;
        }

        public string Id { get; }
        public LocalizedText Name { get; }
        public string? Handle { get; }
        public string? AvatarUrl { get; }
    }

    /// <summary>The channels named on one video, as its own channel edits them.</summary>
    public sealed class CollaboratorList
    {
        /// <summary>One channel. <see cref="Link"/> (waiting only) opens the invitation for the invited channel's team, and for nobody else.</summary>
        public sealed record Entry(string Id, CollaborationChannel Channel, CollaborationState State, bool Analytics = false, DateTimeOffset? ExpiresAt = null, string? Link = null);

        public CollaboratorList(string revision, int limit, IReadOnlyList<Entry> collaborators, IReadOnlyList<string>? refused = null)
        {
            Revision = revision;
            Limit = limit;
            Collaborators = collaborators;
            Refused = refused ?? Array.Empty<string>();
        }

        /// <summary>Goes back with the next save, which is refused when somebody saved another list meanwhile.</summary>
        public string Revision { get; }

        /// <summary>Open ones a video can have.</summary>
        public int Limit { get; }

        /// <summary>The open ones in the owner's order, then the last closed one of other channels.</summary>
        public IReadOnlyList<Entry> Collaborators { get; }

        /// <summary>The channels a save could not invite, by id; the rest was saved.</summary>
        public IReadOnlyList<string> Refused { get; }
    }

    /// <summary>One channel of a save.</summary>
    public sealed record CollaboratorChange(string ChannelId, bool Analytics);

    /// <summary>The video of an invitation, as the invited channel may see it.</summary>
    public sealed class CollaborationItem
    {
        public string Id { get; set; } = "";
        public bool IsStream { get; set; }
        public LocalizedText Title { get; set; } = new LocalizedText("");
        public string? ThumbnailUrl { get; set; }
        public bool IsShort { get; set; }
        public DateTimeOffset? ScheduledFor { get; set; }

        /// <summary>Seconds. A server that leaves it out says it with the preview.</summary>
        public double? Duration { get; set; }
    }

    /// <summary>An invitation or a joined video, as the invited channel's team sees it.</summary>
    public sealed class Collaboration
    {
        public string Id { get; set; } = "";
        public CollaborationState State { get; set; }

        /// <summary>The invited channel.</summary>
        public CollaborationChannel Channel { get; set; } = new CollaborationChannel("", new LocalizedText(""));
        public CollaborationChannel OwnerChannel { get; set; } = new CollaborationChannel("", new LocalizedText(""));

        /// <summary>Missing when the video can't be shown to this channel: closed, gone, held by review, or the channel is hidden.</summary>
        public CollaborationItem? Item { get; set; }

        /// <summary>The person's role on the invited channel may accept, decline and leave.</summary>
        public bool CanAnswer { get; set; }
        public DateTimeOffset? ExpiresAt { get; set; }

        /// <summary>The video's channel shares its analytics with the invited channel.</summary>
        public bool Analytics { get; set; }

        /// <summary>This person may open the video's analytics now. A recording has none.</summary>
        public bool OpensAnalytics => State == CollaborationState.Accepted && Analytics && CanAnswer && Item is { IsStream: false };

        public bool IsOpen => State is CollaborationState.Waiting or CollaborationState.Accepted;
    }

    /// <summary>A page of invitations or joined videos. <see cref="Waiting"/> is the number of invitations without an answer.</summary>
    public sealed record CollaborationPage(IReadOnlyList<Collaboration> Items, string? Cursor, int Waiting);

    /// <summary>What plays before an invitation is answered. No <see cref="PlayUrl"/>: the video isn't ready to watch yet.</summary>
    public sealed class CollaborationPreview
    {
        /// <summary>A caption track; <see cref="Url"/> is a path on the API, read with the person's own token.</summary>
        public sealed record Caption(string Language, LocalizedText Label, bool IsDefault, string Url);

        public string? PlayUrl { get; set; }
        public string? ThumbnailUrl { get; set; }
        public double? Duration { get; set; }
        public IReadOnlyList<Caption> Captions { get; set; } = Array.Empty<Caption>();
    }

    public enum CollaborationAudience { Anyone, Subscribed, Nobody }

    public enum CollaborationAnswer
    {
        Accept,
        Decline,

        /// <summary>Decline, and take no more invitations from the channel that sent it.</summary>
        DeclineAndRefuse,

        /// <summary>Leave a video already joined.</summary>
        Withdraw,
    }

    public sealed class CollaborationSettings
    {
        /// <summary>What one save can allow again.</summary>
        public const int MaxAllow = 50;

        public bool ShowInTabs { get; set; } = true;
        public CollaborationAudience WhoCanInvite { get; set; }

        /// <summary>One page of the channels it takes no invitations from, the latest first.</summary>
        public IReadOnlyList<CollaborationChannel> RefusedChannels { get; set; } = Array.Empty<CollaborationChannel>();
        public string? RefusedCursor { get; set; }
    }

    /// <summary>The parts of the settings that changed; what is null stays as it is.</summary>
    public sealed record CollaborationSettingsChange(bool? ShowInTabs = null, CollaborationAudience? WhoCanInvite = null, IReadOnlyList<string>? AllowChannels = null);

    /// <summary>Collaborations for Studio. The server checks every call again.</summary>
    public interface ICollaborationsApi
    {
        Task<CollaboratorList> CollaboratorsAsync(string channelId, CreditedItem item, CancellationToken cancellationToken = default);

        /// <summary>The whole list in order: new channels are invited, missing ones removed.</summary>
        Task<CollaboratorList> SaveCollaboratorsAsync(string channelId, CreditedItem item, string revision, IReadOnlyList<CollaboratorChange> channels, CancellationToken cancellationToken = default);

        /// <summary>Public channels by name or handle.</summary>
        Task<IReadOnlyList<CollaborationChannel>> ChannelsToInviteAsync(string query, CancellationToken cancellationToken = default);

        /// <param name="joined">The videos the channel joined; else the invitations without an answer.</param>
        Task<CollaborationPage> CollaborationsAsync(string channelId, bool joined, string? cursor = null, CancellationToken cancellationToken = default);

        Task<Collaboration> CollaborationAsync(string id, CancellationToken cancellationToken = default);

        Task<Collaboration> AnswerCollaborationAsync(string id, CollaborationAnswer answer, CancellationToken cancellationToken = default);

        Task<CollaborationPreview> CollaborationPreviewAsync(string id, CancellationToken cancellationToken = default);

        /// <summary>WebVTT.</summary>
        Task<string> CollaborationCaptionAsync(CollaborationPreview.Caption caption, CancellationToken cancellationToken = default);

        Task<CollaborationSettings> CollaborationSettingsAsync(string channelId, string? refusedCursor = null, CancellationToken cancellationToken = default);

        Task<CollaborationSettings> SaveCollaborationSettingsAsync(string channelId, CollaborationSettingsChange change, CancellationToken cancellationToken = default);
    }

    /// <summary>The answers of the collaboration routes, <c>{data: …}</c>.</summary>
    internal static class CollaborationJson
    {
        internal static CollaborationState? State(string? value) => value switch
        {
            "waiting" => CollaborationState.Waiting,
            "accepted" => CollaborationState.Accepted,
            "declined" => CollaborationState.Declined,
            "cancelled" => CollaborationState.Cancelled,
            "expired" => CollaborationState.Expired,
            "removed" => CollaborationState.Removed,
            "withdrawn" => CollaborationState.Withdrawn,
            _ => null,
        };

        private static JsonElement Object(JsonElement e, string name) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object ? v : default;

        internal static CollaborationChannel? Channel(JsonElement e) => J.Str(e, "id") is { Length: > 0 } id
            ? new CollaborationChannel(id, HttpCatalogClient.ChannelNameOf(e, "name", "nameLocalized"), J.Str(e, "handle"), CollaboratorJson.SafeImage(J.Str(e, "avatarUrl")))
            : null;

        internal static CollaboratorList List(JsonElement root)
        {
            var data = J.Data(root);
            var rows = new List<CollaboratorList.Entry>();
            foreach (var row in J.Array(data, "collaborators"))
            {
                if (J.Str(row, "id") is not { } id || Channel(Object(row, "channel")) is not { } channel || State(J.Str(row, "state")) is not { } state) continue;
                rows.Add(new CollaboratorList.Entry(id, channel, state, J.Bool(row, "analytics"), J.Date(row, "expiresAt"), J.Str(row, "link")));
            }

            return new CollaboratorList(J.Str(data, "revision") ?? throw new StudioApiException("The collaborators were not returned"),
                (int)(J.LongOrNull(data, "limit") ?? 10), rows, J.Array(data, "refused").Select(r => J.Str(r, "channelId")).OfType<string>().ToList());
        }

        internal static string SaveBody(string revision, IReadOnlyList<CollaboratorChange> channels) => CaptionJson.Write(w =>
        {
            w.WriteStartObject();
            w.WriteString("revision", revision);
            w.WriteStartArray("collaborators");
            foreach (var channel in channels)
            {
                w.WriteStartObject();
                w.WriteString("channelId", channel.ChannelId);
                w.WriteBoolean("analytics", channel.Analytics);
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteEndObject();
        });

        /// <summary>GET /api/search/suggestions?types=channel: an array, or <c>{data: […]}</c>.</summary>
        internal static IReadOnlyList<CollaborationChannel> Found(JsonElement root)
        {
            var list = J.Data(root);
            if (list.ValueKind != JsonValueKind.Array) return Array.Empty<CollaborationChannel>();
            var found = new List<CollaborationChannel>();
            foreach (var row in list.EnumerateArray())
            {
                var name = HttpCatalogClient.ChannelNameOf(row, "text", "titleLocalized");
                if (name.Fallback.Length == 0 && J.Str(row, "handle") is { Length: > 0 } handle) name = new LocalizedText(handle);
                if (J.Str(row, "id") is not { Length: > 0 } id || name.Fallback.Length == 0) continue;
                found.Add(new CollaborationChannel(id, name, J.Str(row, "handle"), CollaboratorJson.SafeImage(J.Str(row, "thumbnailUrl"))));
            }

            return found;
        }

        internal static Collaboration? Row(JsonElement e)
        {
            if (J.Str(e, "id") is not { } id || State(J.Str(e, "state")) is not { } state || Channel(Object(e, "channel")) is not { } channel
                || Channel(Object(e, "ownerChannel")) is not { } owner) return null;
            var item = Object(e, "item");
            return new Collaboration
            {
                Id = id,
                State = state,
                Channel = channel,
                OwnerChannel = owner,
                CanAnswer = J.Bool(e, "canAnswer"),
                Analytics = J.Bool(e, "analytics"),
                ExpiresAt = J.Date(e, "expiresAt"),
                Item = J.Str(item, "id") is not { } itemId ? null : new CollaborationItem
                {
                    Id = itemId,
                    IsStream = J.Str(item, "kind") == "stream",
                    Title = HttpCatalogClient.ChannelNameOf(item, "title", "titleLocalized"),
                    ThumbnailUrl = CollaboratorJson.SafeImage(J.Str(item, "thumbnailUrl")),
                    IsShort = J.Bool(item, "isShort"),
                    ScheduledFor = J.Date(item, "scheduledFor"),
                    Duration = J.NumOrNull(item, "duration"),
                },
            };
        }

        internal static Collaboration One(JsonElement root) => Row(J.Data(root)) ?? throw new StudioApiException("The invitation was not returned");

        internal static CollaborationPage Page(JsonElement root)
        {
            var data = J.Data(root);
            return new CollaborationPage(J.Array(data, "items").Select(Row).OfType<Collaboration>().ToList(), J.Str(data, "cursor"), (int)J.Long(data, "waiting"));
        }

        internal static CollaborationPreview Preview(JsonElement root)
        {
            var data = J.Data(root);
            return new CollaborationPreview
            {
                PlayUrl = CollaboratorJson.SafeImage(J.Str(data, "playUrl")),
                ThumbnailUrl = CollaboratorJson.SafeImage(J.Str(data, "thumbnailUrl")),
                Duration = J.NumOrNull(data, "duration"),
                Captions = J.Array(data, "captions").Where(c => J.Str(c, "language") != null && J.Str(c, "url")?.StartsWith("/api/", StringComparison.Ordinal) == true)
                    .Select(c => new CollaborationPreview.Caption(J.Str(c, "language")!, HttpCatalogClient.ChannelNameOf(c, "label", "labelLocalized"), J.Bool(c, "isDefault"), J.Str(c, "url")!))
                    .ToList(),
            };
        }

        internal static CollaborationSettings Settings(JsonElement root)
        {
            var data = J.Data(root);
            return new CollaborationSettings
            {
                ShowInTabs = J.BoolOr(data, "showInTabs", true),
                WhoCanInvite = J.Str(data, "whoCanInvite") switch
                {
                    "nobody" => CollaborationAudience.Nobody,
                    "subscribed" => CollaborationAudience.Subscribed,
                    _ => CollaborationAudience.Anyone,
                },
                RefusedChannels = J.Array(data, "refusedChannels").Select(Channel).OfType<CollaborationChannel>().ToList(),
                RefusedCursor = J.Str(data, "refusedCursor"),
            };
        }

        internal static string SettingsBody(CollaborationSettingsChange change) => CaptionJson.Write(w =>
        {
            w.WriteStartObject();
            if (change.ShowInTabs is bool show) w.WriteBoolean("showInTabs", show);
            if (change.WhoCanInvite is { } who) w.WriteString("whoCanInvite", who.ToString().ToLowerInvariant());
            if (change.AllowChannels is { Count: > 0 } allow)
            {
                w.WriteStartArray("allowChannels");
                foreach (var id in allow) w.WriteStringValue(id);
                w.WriteEndArray();
            }

            w.WriteEndObject();
        });
    }

    public sealed partial class StudioServicesClient : ICollaborationsApi
    {
        private static string CollaboratorsPath(CreditedItem item) => (item.IsStream ? "/api/live-streams/" : "/api/videos/") + Seg(item.Id) + "/collaborators";

        private static string CollaborationPath(string id) => "/api/collaborations/" + Seg(id);

        private static string CollaborationSettingsPath(string channelId) => "/api/channels/" + Seg(channelId) + "/collaboration-settings";

        public Task<CollaboratorList> CollaboratorsAsync(string channelId, CreditedItem item, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Get, CollaboratorsPath(item), channelId, null, CollaborationJson.List, null, cancellationToken);

        public Task<CollaboratorList> SaveCollaboratorsAsync(string channelId, CreditedItem item, string revision, IReadOnlyList<CollaboratorChange> channels, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Put, CollaboratorsPath(item), channelId, CollaborationJson.SaveBody(revision, channels), CollaborationJson.List, null, cancellationToken);

        public Task<IReadOnlyList<CollaborationChannel>> ChannelsToInviteAsync(string query, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Get, "/api/search/suggestions", null, null, CollaborationJson.Found, new Dictionary<string, string>
            {
                ["q"] = query.Length > 100 ? query.Substring(0, 100) : query, ["limit"] = "6", ["types"] = "channel",
            }, cancellationToken);

        public Task<CollaborationPage> CollaborationsAsync(string channelId, bool joined, string? cursor = null, CancellationToken cancellationToken = default)
        {
            var query = new Dictionary<string, string> { ["view"] = joined ? "joined" : "invitations" };
            if (cursor != null) query["cursor"] = cursor;
            return Json(HttpMethod.Get, "/api/channels/" + Seg(channelId) + "/collaborations", channelId, null, CollaborationJson.Page, query, cancellationToken);
        }

        public Task<Collaboration> CollaborationAsync(string id, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Get, CollaborationPath(id), null, null, CollaborationJson.One, null, cancellationToken);

        public Task<Collaboration> AnswerCollaborationAsync(string id, CollaborationAnswer answer, CancellationToken cancellationToken = default)
        {
            var (route, body) = answer switch
            {
                CollaborationAnswer.Accept => ("/accept", (string?)null),
                CollaborationAnswer.Withdraw => ("/withdraw", null),
                _ => ("/decline", answer == CollaborationAnswer.DeclineAndRefuse ? "{\"refuseChannel\":true}" : "{\"refuseChannel\":false}"),
            };
            return Json(HttpMethod.Post, CollaborationPath(id) + route, null, body, CollaborationJson.One, null, cancellationToken);
        }

        public Task<CollaborationPreview> CollaborationPreviewAsync(string id, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Get, CollaborationPath(id) + "/preview", null, null, CollaborationJson.Preview, null, cancellationToken);

        public async Task<string> CollaborationCaptionAsync(CollaborationPreview.Caption caption, CancellationToken cancellationToken = default) =>
            Encoding.UTF8.GetString(await _http.GetBytesAsync(caption.Url, null, cancellationToken).ConfigureAwait(false));

        public Task<CollaborationSettings> CollaborationSettingsAsync(string channelId, string? refusedCursor = null, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Get, CollaborationSettingsPath(channelId), channelId, null, CollaborationJson.Settings,
                refusedCursor == null ? null : new Dictionary<string, string> { ["refusedCursor"] = refusedCursor }, cancellationToken);

        public Task<CollaborationSettings> SaveCollaborationSettingsAsync(string channelId, CollaborationSettingsChange change, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Put, CollaborationSettingsPath(channelId), channelId, CollaborationJson.SettingsBody(change), CollaborationJson.Settings, null, cancellationToken);
    }
}
