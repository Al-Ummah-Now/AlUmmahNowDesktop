using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AlUmmahNow.CoreBridge.Studio
{
    public enum StudioLiveStatus
    {
        Scheduled,
        Live,
        Ended,
        Cancelled,
    }

    public enum StudioLiveKind
    {
        Live,
        Premiere,
    }

    public enum StudioLiveProtocol
    {
        Rtmp,
        Srt,
        HttpsHls,
    }

    /// <summary>The channel owner's monthly live streaming allowance (<c>GET /api/me/creator</c>).</summary>
    public sealed class StudioLiveQuota
    {
        public bool Allowed { get; set; }
        public bool Unlimited { get; set; }
        public double? HoursMonth { get; set; }
        public double UsedMinutes { get; set; }
        public int? MaxStreamMinutes { get; set; }
        public string? Reason { get; set; }
        public bool TermsAccepted { get; set; }

        public static StudioLiveQuota? Read(JsonElement root)
        {
            var payload = J.Result(root);
            if (payload.ValueKind != JsonValueKind.Object || !payload.TryGetProperty("live", out var live) || live.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            return new StudioLiveQuota
            {
                Allowed = J.Bool(live, "allowed"),
                Unlimited = J.Bool(live, "unlimited"),
                HoursMonth = J.NumOrNull(live, "hoursMonth"),
                UsedMinutes = J.Num(live, "usedMinutes"),
                MaxStreamMinutes = J.LongOrNull(live, "maxStreamMinutes") is long m ? (int?)m : null,
                Reason = J.Str(live, "reason"),
                TermsAccepted = J.BoolOr(payload, "termsAccepted", true),
            };
        }
    }

    /// <summary>One live stream or premiere of the active channel (<c>/api/live-streams</c>).</summary>
    public sealed class StudioLiveStream
    {
        public const int MaxDescriptionChars = 5000;

        public string Id { get; set; } = "";
        public string? ChannelId { get; set; }
        public string Title { get; set; } = "";
        public string? Description { get; set; }
        public StudioLiveStatus Status { get; set; }
        public StudioLiveKind Kind { get; set; }
        public bool IsPrivate { get; set; }
        public DateTimeOffset? DateCreated { get; set; }
        public DateTimeOffset? ScheduledStartTime { get; set; }
        public DateTimeOffset? ActualStartTime { get; set; }
        public DateTimeOffset? ActualEndTime { get; set; }
        public string? PlaybackUrl { get; set; }
        public string? VodUrl { get; set; }
        public bool AllowChat { get; set; } = true;
        public bool ChatReplay { get; set; } = true;
        public int SlowModeSeconds { get; set; }
        public bool SubscribersOnly { get; set; }
        public string? AiHold { get; set; }

        /// <summary>The event tag (<see cref="StudioLiveEvents.Types"/>), or none.</summary>
        public string? EventType { get; set; }

        /// <summary>A premiere's video.</summary>
        public string? PremiereVideoId { get; set; }

        /// <summary>People who asked to be reminded when it starts.</summary>
        public int ReminderCount { get; set; }

        /// <summary>Live streams take an encoder signal; premieres play an existing uploaded video.</summary>
        public bool HasEncoderIngest => Kind != StudioLiveKind.Premiere;

        public bool IsSettled => Status == StudioLiveStatus.Ended || Status == StudioLiveStatus.Cancelled;

        internal static StudioLiveStatus ParseStatus(string? value) => value switch
        {
            "live" => StudioLiveStatus.Live,
            "ended" => StudioLiveStatus.Ended,
            "cancelled" => StudioLiveStatus.Cancelled,
            _ => StudioLiveStatus.Scheduled,
        };

        internal static StudioLiveKind ParseKind(string? value) =>
            string.Equals(value, "premiere", StringComparison.Ordinal) ? StudioLiveKind.Premiere : StudioLiveKind.Live;

        public static StudioLiveStream Read(JsonElement e) => new StudioLiveStream
        {
            Id = J.Str(e, "id") ?? "",
            ChannelId = J.Str(e, "channelId"),
            Title = J.Str(e, "title") ?? "",
            Description = J.Str(e, "description"),
            Status = ParseStatus(J.Str(e, "status")),
            Kind = ParseKind(J.Str(e, "kind")),
            IsPrivate = J.Bool(e, "isPrivate"),
            DateCreated = J.Date(e, "dateCreated"),
            ScheduledStartTime = J.Date(e, "scheduledStartTime"),
            ActualStartTime = J.Date(e, "actualStartTime"),
            ActualEndTime = J.Date(e, "actualEndTime"),
            PlaybackUrl = J.Str(e, "playbackUrl"),
            VodUrl = J.Str(e, "vodUrl"),
            AllowChat = J.BoolOr(e, "allowChat", true),
            ChatReplay = J.BoolOr(e, "chatReplay", true),
            SlowModeSeconds = (int)J.Long(e, "slowModeSeconds"),
            SubscribersOnly = J.Bool(e, "subscribersOnly"),
            AiHold = J.Str(e, "aiHold"),
            EventType = StudioLiveEvents.Parse(J.Str(e, "eventType")),
            PremiereVideoId = J.Str(e, "premiereVideoId"),
            ReminderCount = (int)J.Long(e, "reminderCount"),
        };
    }

    /// <summary>A stream's event tags (shared-types LIVE_EVENT_TYPES); the events calendar uses the same list.</summary>
    public static class StudioLiveEvents
    {
        public static readonly IReadOnlyList<string> Types = new[] { "jumuah", "taraweeh", "conference", "halqa" };

        public static string? Parse(string? value) => value != null && Types.Contains(value) ? value : null;
    }

    /// <summary>
    /// A change to one stream or premiere (<c>PATCH /api/live-streams/:id</c>): its start until it starts, its event tag
    /// (none clears it), or cancelling a premiere. Only what is set is sent.
    /// </summary>
    public sealed class StudioLiveUpdate
    {
        public DateTimeOffset? ScheduledStartTime { get; set; }

        /// <summary>The event tag is sent (null clears it).</summary>
        public bool SetsEventType { get; set; }

        public string? EventType { get; set; }

        public bool Cancel { get; set; }

        public bool IsEmpty => ScheduledStartTime == null && !SetsEventType && !Cancel;

        public string ToJson() => CaptionJson.Write(w =>
        {
            w.WriteStartObject();
            if (ScheduledStartTime is { } at) w.WriteString("scheduledStartTime", StudioLiveCreateRequest.Iso(at));
            if (SetsEventType)
            {
                if (StudioLiveEvents.Parse(EventType) is { } type) w.WriteString("eventType", type);
                else w.WriteNull("eventType");
            }

            if (Cancel) w.WriteString("status", "cancelled");
            w.WriteEndObject();
        });
    }

    /// <summary>Scheduling an uploaded video as a premiere (<c>POST /api/videos/:id/premiere</c>).</summary>
    public sealed class StudioPremiereRequest
    {
        public string? Title { get; set; }
        public DateTimeOffset ScheduledStartTime { get; set; }
        public string? EventType { get; set; }
        public StudioLiveChatSettings? Chat { get; set; }

        /// <summary>
        /// Also a video that is still uploading or processing. Not ready at the start: the premiere starts as soon as it is,
        /// within an hour; then the server cancels it.
        /// </summary>
        public bool WaitForVideo { get; set; }

        public string ToJson() => CaptionJson.Write(w =>
        {
            w.WriteStartObject();
            var title = (Title ?? "").Trim();
            if (title.Length > 0) w.WriteString("title", title);
            w.WriteString("scheduledStartTime", StudioLiveCreateRequest.Iso(ScheduledStartTime));
            if (WaitForVideo) w.WriteBoolean("waitForVideo", true);
            StudioLiveCreateRequest.WriteOptions(w, EventType, Chat);
            w.WriteEndObject();
        });
    }

    public sealed class StudioLivePage
    {
        public StudioLivePage(IReadOnlyList<StudioLiveStream> items, string? cursor)
        {
            Items = items;
            Cursor = string.IsNullOrEmpty(cursor) ? null : cursor;
        }

        public IReadOnlyList<StudioLiveStream> Items { get; }
        public string? Cursor { get; }

        public static StudioLivePage Read(JsonElement root)
        {
            var payload = J.Result(root);
            var items = J.Array(payload, "data")
                .Select(StudioLiveStream.Read)
                .Where(s => !string.IsNullOrEmpty(s.Id))
                .ToList();
            return new StudioLivePage(items, J.Str(payload, "cursor"));
        }
    }

    public sealed class StudioLiveCreateRequest
    {
        public string Title { get; set; } = "";
        public string? Description { get; set; }
        public bool IsPrivate { get; set; }
        public IReadOnlyList<string> Tags { get; set; } = System.Array.Empty<string>();

        /// <summary>When it is planned to start (reminders and the upcoming list); none starts it whenever.</summary>
        public DateTimeOffset? ScheduledStartTime { get; set; }

        public string? EventType { get; set; }

        /// <summary>Its chat, when chat is on for the channel.</summary>
        public StudioLiveChatSettings? Chat { get; set; }

        internal static string Iso(DateTimeOffset at) => at.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>The event tag and the chat, flat, as the API takes them.</summary>
        internal static void WriteOptions(Utf8JsonWriter w, string? eventType, StudioLiveChatSettings? chat)
        {
            if (StudioLiveEvents.Parse(eventType) is { } type) w.WriteString("eventType", type);
            if (chat == null) return;
            w.WriteBoolean("allowChat", chat.AllowChat);
            w.WriteBoolean("chatReplay", chat.ChatReplay);
            w.WriteNumber("slowModeSeconds", StudioLiveChatSettings.AllowedSlowModes.Contains(chat.SlowModeSeconds) ? chat.SlowModeSeconds : 0);
            w.WriteBoolean("subscribersOnly", chat.SubscribersOnly);
            w.WriteString("aiHold", StudioLiveChatSettings.AllowedAiHolds.Contains(chat.AiHold) ? chat.AiHold : "basic");
        }

        public string ToJson() => CaptionJson.Write(w =>
        {
            w.WriteStartObject();
            w.WriteString("title", (Title ?? "").Trim());
            var desc = (Description ?? "").Trim();
            if (desc.Length > 0) w.WriteString("description", desc);
            w.WriteBoolean("isPrivate", IsPrivate);
            if (Tags.Count > 0)
            {
                w.WriteStartArray("tags");
                foreach (var tag in TagRules.Clean(Tags)) w.WriteStringValue(tag);
                w.WriteEndArray();
            }

            if (ScheduledStartTime is { } at) w.WriteString("scheduledStartTime", Iso(at));
            WriteOptions(w, EventType, Chat);
            w.WriteEndObject();
        });
    }

    /// <summary>Provider-neutral encoder credentials (<c>GET /api/live-streams/:id/ingest</c>).</summary>
    public sealed class StudioLiveIngest
    {
        public StudioLiveProtocol Protocol { get; set; }
        public string Url { get; set; } = "";
        public string StreamKey { get; set; } = "";
        public string FfmpegExample { get; set; } = "";

        public string WireProtocol => Protocol switch
        {
            StudioLiveProtocol.Srt => "srt",
            StudioLiveProtocol.HttpsHls => "https-hls",
            _ => "rtmp",
        };

        public static StudioLiveProtocol ParseProtocol(string? value) => value switch
        {
            "srt" => StudioLiveProtocol.Srt,
            "https-hls" => StudioLiveProtocol.HttpsHls,
            _ => StudioLiveProtocol.Rtmp,
        };

        public static StudioLiveIngest? Read(JsonElement e)
        {
            if (e.ValueKind != JsonValueKind.Object) return null;
            var url = J.Str(e, "url") ?? "";
            var key = J.Str(e, "streamKey") ?? "";
            if (url.Length == 0 && key.Length == 0) return null;
            return new StudioLiveIngest
            {
                Protocol = ParseProtocol(J.Str(e, "protocol")),
                Url = url,
                StreamKey = key,
                FfmpegExample = J.Str(e, "ffmpegExample") ?? "",
            };
        }
    }

    public sealed class StudioLiveChatState
    {
        public bool Enabled { get; set; }
        public bool Replay { get; set; }
        public int SlowModeSeconds { get; set; }
        public bool SubscribersOnly { get; set; }
        public bool CanPost { get; set; }

        public static StudioLiveChatState Read(JsonElement e) => e.ValueKind != JsonValueKind.Object
            ? new StudioLiveChatState()
            : new StudioLiveChatState
            {
                Enabled = J.Bool(e, "enabled"),
                Replay = J.Bool(e, "replay"),
                SlowModeSeconds = (int)J.Long(e, "slowModeSeconds"),
                SubscribersOnly = J.Bool(e, "subscribersOnly"),
                CanPost = J.Bool(e, "canPost"),
            };
    }

    public sealed class StudioLiveState
    {
        public string StreamId { get; set; } = "";
        public string? SessionId { get; set; }
        public StudioLiveStatus Status { get; set; }
        public string? SessionStatus { get; set; }
        public bool Receiving { get; set; }
        public string? PlaybackUrl { get; set; }
        public string? VodUrl { get; set; }
        public DateTimeOffset? StartedAt { get; set; }
        public DateTimeOffset? EndedAt { get; set; }
        public int? BitrateKbps { get; set; }
        public long? DroppedFrames { get; set; }
        public int? Viewers { get; set; }
        public long? ServerNowMs { get; set; }
        public StudioLiveKind Kind { get; set; }
        public bool CanModerate { get; set; }
        public StudioLiveChatState Chat { get; set; } = new StudioLiveChatState();
        public int? PollAfterMs { get; set; }
        /// <summary>On air with the OBS settings exported before MPEG-TS pieces: OBS stops for good when the internet drops.</summary>
        public bool OldObsSettings { get; set; }

        public static StudioLiveState? Read(JsonElement e) => e.ValueKind != JsonValueKind.Object
            ? null
            : new StudioLiveState
            {
                StreamId = J.Str(e, "streamId") ?? "",
                SessionId = J.Str(e, "sessionId"),
                Status = StudioLiveStream.ParseStatus(J.Str(e, "status")),
                SessionStatus = J.Str(e, "sessionStatus"),
                Receiving = J.Bool(e, "receiving"),
                PlaybackUrl = J.Str(e, "playbackUrl"),
                VodUrl = J.Str(e, "vodUrl"),
                StartedAt = J.Date(e, "startedAt"),
                EndedAt = J.Date(e, "endedAt"),
                BitrateKbps = J.LongOrNull(e, "bitrateKbps") is long b ? (int?)b : null,
                DroppedFrames = J.LongOrNull(e, "droppedFrames"),
                Viewers = J.LongOrNull(e, "viewers") is long v ? (int?)v : null,
                ServerNowMs = J.LongOrNull(e, "serverNow"),
                Kind = StudioLiveStream.ParseKind(J.Str(e, "kind")),
                CanModerate = J.Bool(e, "canModerate"),
                Chat = e.TryGetProperty("chat", out var chat) ? StudioLiveChatState.Read(chat) : new StudioLiveChatState(),
                PollAfterMs = J.LongOrNull(e, "pollAfterMs") is long p ? (int?)p : null,
                OldObsSettings = J.Bool(e, "oldObsSettings"),
            };
    }

    public sealed class StudioLiveIngestView
    {
        public StudioLiveIngestView(StudioLiveIngest? ingest, StudioLiveState? state)
        {
            Ingest = ingest;
            State = state;
        }

        public StudioLiveIngest? Ingest { get; }
        public StudioLiveState? State { get; }

        public static StudioLiveIngestView Read(JsonElement root)
        {
            var payload = J.Result(root);
            var ingest = payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("ingest", out var i) ? StudioLiveIngest.Read(i) : null;
            var state = payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("state", out var s) ? StudioLiveState.Read(s) : null;
            return new StudioLiveIngestView(ingest, state);
        }
    }

    public enum StudioLiveChatAction
    {
        Remove,
        Restore,
        Pin,
        Unpin,
        BlockAuthor,
    }

    /// <summary>One message in a live stream's chat or held-for-review queue (<c>/api/live-streams/:id/chat</c>).</summary>
    public sealed class StudioLiveChatMessage
    {
        public const int MaxLength = 500;

        public string Id { get; set; } = "";
        public string StreamId { get; set; } = "";
        public string UserId { get; set; } = "";
        public string AuthorName { get; set; } = "";
        public string? AuthorHandle { get; set; }
        public string? AuthorAvatar { get; set; }
        public string? AuthorRole { get; set; }
        public string Text { get; set; } = "";
        public long OffsetMs { get; set; }
        public bool IsPinned { get; set; }
        public DateTimeOffset? CreatedAt { get; set; }
        public string CreatedAtRaw { get; set; } = "";

        public bool IsTeamAuthor => AuthorRole == "owner" || AuthorRole == "moderator";

        public static StudioLiveChatMessage Read(JsonElement e) => new StudioLiveChatMessage
        {
            Id = J.Str(e, "id") ?? "",
            StreamId = J.Str(e, "streamId") ?? "",
            UserId = J.Str(e, "userId") ?? "",
            AuthorName = J.Str(e, "authorName") ?? "",
            AuthorHandle = J.Str(e, "authorHandle"),
            AuthorAvatar = J.Str(e, "authorAvatar"),
            AuthorRole = J.Str(e, "authorRole"),
            Text = J.Str(e, "text") ?? "",
            OffsetMs = J.Long(e, "offsetMs"),
            IsPinned = J.Bool(e, "isPinned"),
            CreatedAt = J.Date(e, "createdAt"),
            CreatedAtRaw = J.Str(e, "createdAt") ?? "",
        };

        public static int CompareChronological(StudioLiveChatMessage a, StudioLiveChatMessage b)
        {
            if (a.CreatedAt is DateTimeOffset ta && b.CreatedAt is DateTimeOffset tb)
            {
                var cmp = ta.CompareTo(tb);
                if (cmp != 0) return cmp;
            }
            else
            {
                var rawCmp = string.CompareOrdinal(a.CreatedAtRaw, b.CreatedAtRaw);
                if (rawCmp != 0) return rawCmp;
            }

            return string.CompareOrdinal(a.Id, b.Id);
        }
    }

    public sealed class StudioLiveChatPage
    {
        public StudioLiveChatPage(IReadOnlyList<StudioLiveChatMessage> messages, StudioLiveChatMessage? pinned, bool resync, bool hasMore, int? pollAfterMs)
        {
            Messages = messages;
            Pinned = pinned;
            Resync = resync;
            HasMore = hasMore;
            PollAfterMs = pollAfterMs;
        }

        public IReadOnlyList<StudioLiveChatMessage> Messages { get; }
        public StudioLiveChatMessage? Pinned { get; }
        public bool Resync { get; }
        public bool HasMore { get; }
        public int? PollAfterMs { get; }

        public static StudioLiveChatPage Read(JsonElement root)
        {
            var payload = J.Result(root);
            var messages = J.Array(payload, "messages")
                .Select(StudioLiveChatMessage.Read)
                .Where(m => !string.IsNullOrEmpty(m.Id))
                .ToList();
            messages.Sort(StudioLiveChatMessage.CompareChronological);
            StudioLiveChatMessage? pinned = null;
            if (payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("pinned", out var p) && p.ValueKind == JsonValueKind.Object)
            {
                var parsed = StudioLiveChatMessage.Read(p);
                if (!string.IsNullOrEmpty(parsed.Id)) pinned = parsed;
            }

            var poll = J.LongOrNull(payload, "pollAfterMs") is long ms ? (int?)ms : null;
            return new StudioLiveChatPage(messages, pinned, J.Bool(payload, "resync"), J.Bool(payload, "hasMore"), poll);
        }
    }

    public sealed class StudioLiveChatSettings
    {
        public static readonly IReadOnlyList<int> AllowedSlowModes = new[] { 0, 5, 10, 30, 60 };
        public static readonly IReadOnlyList<string> AllowedAiHolds = new[] { "none", "basic", "strict" };

        public bool AllowChat { get; set; } = true;
        public bool ChatReplay { get; set; } = true;
        public int SlowModeSeconds { get; set; }
        public bool SubscribersOnly { get; set; }
        public string AiHold { get; set; } = "basic";

        public StudioLiveChatSettings Clone() => new StudioLiveChatSettings
        {
            AllowChat = AllowChat,
            ChatReplay = ChatReplay,
            SlowModeSeconds = SlowModeSeconds,
            SubscribersOnly = SubscribersOnly,
            AiHold = AiHold,
        };

        public static StudioLiveChatSettings FromStream(StudioLiveStream stream) => new StudioLiveChatSettings
        {
            AllowChat = stream.AllowChat,
            ChatReplay = stream.ChatReplay,
            SlowModeSeconds = AllowedSlowModes.Contains(stream.SlowModeSeconds) ? stream.SlowModeSeconds : 0,
            SubscribersOnly = stream.SubscribersOnly,
            AiHold = !string.IsNullOrEmpty(stream.AiHold) && AllowedAiHolds.Contains(stream.AiHold!) ? stream.AiHold! : "basic",
        };

        internal string ToJson() => CaptionJson.Write(w =>
        {
            w.WriteStartObject();
            w.WriteBoolean("allowChat", AllowChat);
            w.WriteBoolean("chatReplay", ChatReplay);
            w.WriteNumber("slowModeSeconds", AllowedSlowModes.Contains(SlowModeSeconds) ? SlowModeSeconds : 0);
            w.WriteBoolean("subscribersOnly", SubscribersOnly);
            var hold = AllowedAiHolds.Contains(AiHold) ? AiHold : "basic";
            w.WriteString("aiHold", hold);
            w.WriteEndObject();
        });

        public static StudioLiveChatSettings Read(JsonElement root)
        {
            var payload = J.Result(root);
            var s = payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("settings", out var inner) && inner.ValueKind == JsonValueKind.Object
                ? inner
                : payload;
            var slow = (int)J.Long(s, "slowModeSeconds");
            var hold = J.Str(payload, "aiHold") ?? J.Str(s, "aiHold") ?? "basic";
            return new StudioLiveChatSettings
            {
                AllowChat = J.BoolOr(s, "allowChat", true),
                ChatReplay = J.BoolOr(s, "chatReplay", true),
                SlowModeSeconds = AllowedSlowModes.Contains(slow) ? slow : 0,
                SubscribersOnly = J.Bool(s, "subscribersOnly"),
                AiHold = AllowedAiHolds.Contains(hold) ? hold : "basic",
            };
        }
    }

    public static class StudioLiveChatActions
    {
        public static string Wire(StudioLiveChatAction action) => action switch
        {
            StudioLiveChatAction.Restore => "restore",
            StudioLiveChatAction.Pin => "pin",
            StudioLiveChatAction.Unpin => "unpin",
            StudioLiveChatAction.BlockAuthor => "block_author",
            _ => "remove",
        };
    }

    /// <summary>Studio Live control room endpoints (<c>/api/live-streams</c> and <c>/api/me/creator</c>, E19 19.7).</summary>
    public interface IStudioLiveApi
    {
        Task<StudioLiveQuota?> LiveQuotaAsync(CancellationToken cancellationToken = default);

        Task<StudioLivePage> ListLiveStreamsAsync(string channelId, string? cursor = null, int limit = 30, CancellationToken cancellationToken = default);

        Task<StudioLiveStream> GetLiveStreamAsync(string streamId, string? channelId = null, CancellationToken cancellationToken = default);

        Task<StudioLiveStream> CreateLiveStreamAsync(StudioLiveCreateRequest request, string? channelId = null, CancellationToken cancellationToken = default);

        Task DeleteLiveStreamAsync(string streamId, string? channelId = null, CancellationToken cancellationToken = default);

        Task<StudioLiveIngestView> GetLiveIngestAsync(string streamId, string? channelId = null, CancellationToken cancellationToken = default);

        Task<StudioLiveState> GetLiveStateAsync(string streamId, string? channelId = null, CancellationToken cancellationToken = default);

        Task<StudioLiveIngestView> StartLiveStreamAsync(string streamId, string? channelId = null, CancellationToken cancellationToken = default);

        Task<StudioLiveState> EndLiveStreamAsync(string streamId, string? channelId = null, CancellationToken cancellationToken = default);

        Task<StudioLiveChatPage> GetLiveChatAsync(string streamId, string? afterId = null, string? before = null, int limit = 50, string? channelId = null, CancellationToken cancellationToken = default);

        Task<IReadOnlyList<StudioLiveChatMessage>> GetHeldLiveChatAsync(string streamId, string? channelId = null, CancellationToken cancellationToken = default);

        Task<StudioLiveChatMessage> PostLiveChatAsync(string streamId, string text, string? channelId = null, CancellationToken cancellationToken = default);

        Task ModerateLiveChatAsync(string streamId, string messageId, StudioLiveChatAction action, string? channelId = null, CancellationToken cancellationToken = default);

        Task<StudioLiveChatSettings> UpdateLiveChatSettingsAsync(string streamId, StudioLiveChatSettings settings, string? channelId = null, CancellationToken cancellationToken = default);

        Task<StudioLiveStream> UpdateLiveStreamAsync(string streamId, StudioLiveUpdate update, string? channelId = null, CancellationToken cancellationToken = default);

        Task<StudioLiveStream> SchedulePremiereAsync(string videoId, StudioPremiereRequest request, string? channelId = null, CancellationToken cancellationToken = default);

        Task<StudioLiveStream> SwapPremiereAsync(string streamId, string videoId, string? channelId = null, CancellationToken cancellationToken = default);
    }
}
