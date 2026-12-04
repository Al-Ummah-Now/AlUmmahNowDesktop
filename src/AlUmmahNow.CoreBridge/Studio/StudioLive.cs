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
        public const int MaxTitleChars = 120;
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
        };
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

        internal string ToJson() => CaptionJson.Write(w =>
        {
            w.WriteStartObject();
            w.WriteString("title", (Title ?? "").Trim());
            var desc = (Description ?? "").Trim();
            if (desc.Length > 0) w.WriteString("description", desc);
            w.WriteBoolean("isPrivate", IsPrivate);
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
    }
}
