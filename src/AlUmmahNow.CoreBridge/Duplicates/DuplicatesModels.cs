using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.CoreBridge.Duplicates
{
    public enum DuplicateConfidence
    {
        Exact,
        Likely,
        Possible,
    }

    public enum DuplicateSignal
    {
        ContentHash,
        ImportSource,
        UploadFingerprint,
        TitleDuration,
        ThumbnailDuration,
        KeyframeDuration,
        RenditionDuration,
    }

    public enum DuplicateJobKind
    {
        Scan,
        Remove,
        BulkRemove,
        PlaylistRemove,
        Restore,
    }

    public enum DuplicateJobStatus
    {
        Queued,
        Running,
        Retrying,
        Succeeded,
        Failed,
        Cancelled,
    }

    public enum DuplicatePlaylistCollectionType
    {
        Channel,
        Personal,
        WatchLater,
    }

    public static class DuplicateWire
    {
        public static string Wire(DuplicateConfidence c) => c switch
        {
            DuplicateConfidence.Exact => "exact",
            DuplicateConfidence.Likely => "likely",
            _ => "possible",
        };

        public static DuplicateConfidence ParseConfidence(string? value) => value switch
        {
            "exact" => DuplicateConfidence.Exact,
            "likely" => DuplicateConfidence.Likely,
            _ => DuplicateConfidence.Possible,
        };

        public static string Wire(DuplicatePlaylistCollectionType type) => type switch
        {
            DuplicatePlaylistCollectionType.Channel => "channel",
            DuplicatePlaylistCollectionType.WatchLater => "watch_later",
            _ => "personal",
        };

        public static DuplicateSignal? ParseSignal(string? value) => value switch
        {
            "content_hash" => DuplicateSignal.ContentHash,
            "import_source" => DuplicateSignal.ImportSource,
            "upload_fingerprint" => DuplicateSignal.UploadFingerprint,
            "title_duration" => DuplicateSignal.TitleDuration,
            "thumbnail_duration" => DuplicateSignal.ThumbnailDuration,
            "keyframe_duration" => DuplicateSignal.KeyframeDuration,
            "rendition_duration" => DuplicateSignal.RenditionDuration,
            _ => null,
        };

        public static DuplicateJobKind ParseJobKind(string? value) => value switch
        {
            "scan" => DuplicateJobKind.Scan,
            "remove" => DuplicateJobKind.Remove,
            "bulk_remove" => DuplicateJobKind.BulkRemove,
            "playlist_remove" => DuplicateJobKind.PlaylistRemove,
            "restore" => DuplicateJobKind.Restore,
            _ => DuplicateJobKind.Scan,
        };

        public static DuplicateJobStatus ParseJobStatus(string? value) => value switch
        {
            "queued" => DuplicateJobStatus.Queued,
            "running" => DuplicateJobStatus.Running,
            "retrying" => DuplicateJobStatus.Retrying,
            "succeeded" => DuplicateJobStatus.Succeeded,
            "failed" => DuplicateJobStatus.Failed,
            "cancelled" => DuplicateJobStatus.Cancelled,
            _ => DuplicateJobStatus.Queued,
        };

        public static string PickLocalized(string fallback, string? en, string? ar, string language)
        {
            if (string.Equals(language, "ar", StringComparison.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrWhiteSpace(ar)) return ar!;
                return fallback;
            }

            if (!string.IsNullOrWhiteSpace(en)) return en!;
            return fallback;
        }
    }

    public sealed class DuplicateVideoPreview
    {
        public string Id { get; set; } = "";
        public string Title { get; set; } = "";
        public string? TitleEn { get; set; }
        public string? TitleAr { get; set; }
        public string? ThumbnailUrl { get; set; }
        public double? DurationSeconds { get; set; }

        public string TitleFor(string language) => DuplicateWire.PickLocalized(Title, TitleEn, TitleAr, language);

        internal static DuplicateVideoPreview Read(JsonElement e) => new DuplicateVideoPreview
        {
            Id = J.Str(e, "id") ?? "",
            Title = J.Str(e, "title") ?? "",
            TitleEn = J.Str(e, "titleEn"),
            TitleAr = J.Str(e, "titleAr"),
            ThumbnailUrl = J.Str(e, "thumbnailUrl"),
            DurationSeconds = J.NumOrNull(e, "durationSeconds"),
        };
    }

    public sealed class DuplicateChannelRef
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string? NameEn { get; set; }
        public string? NameAr { get; set; }

        public string NameFor(string language) => DuplicateWire.PickLocalized(Name, NameEn, NameAr, language);

        internal static DuplicateChannelRef Read(JsonElement e) => new DuplicateChannelRef
        {
            Id = J.Str(e, "id") ?? "",
            Name = J.Str(e, "name") ?? "",
            NameEn = J.Str(e, "nameEn"),
            NameAr = J.Str(e, "nameAr"),
        };
    }

    public sealed class DuplicatePlaylistRef
    {
        public string Id { get; set; } = "";
        public string Title { get; set; } = "";
        public string? TitleEn { get; set; }
        public string? TitleAr { get; set; }

        public string TitleFor(string language) => DuplicateWire.PickLocalized(Title, TitleEn, TitleAr, language);

        internal static DuplicatePlaylistRef Read(JsonElement e) => new DuplicatePlaylistRef
        {
            Id = J.Str(e, "id") ?? "",
            Title = J.Str(e, "title") ?? "",
            TitleEn = J.Str(e, "titleEn"),
            TitleAr = J.Str(e, "titleAr"),
        };
    }

    public sealed class DuplicateVideoSummary
    {
        public string Id { get; set; } = "";
        public string Title { get; set; } = "";
        public string? TitleEn { get; set; }
        public string? TitleAr { get; set; }
        public string? ThumbnailUrl { get; set; }
        public double? DurationSeconds { get; set; }
        public string ChannelId { get; set; } = "";
        public string ChannelName { get; set; } = "";
        public string? ChannelNameEn { get; set; }
        public string? ChannelNameAr { get; set; }
        public string Format { get; set; } = "video";
        public long? SizeBytes { get; set; }
        public long Views { get; set; }
        public DateTimeOffset UploadedAt { get; set; }
        public DateTimeOffset? PublishedAt { get; set; }
        public string Visibility { get; set; } = "public";
        public bool IsDraft { get; set; }
        public DateTimeOffset? ScheduledPublishAt { get; set; }
        public bool HasChapters { get; set; }
        public bool CanRemove { get; set; }
        public IReadOnlyList<string> CaptionLanguages { get; set; } = Array.Empty<string>();
        public IReadOnlyList<DuplicatePlaylistRef> Playlists { get; set; } = Array.Empty<DuplicatePlaylistRef>();

        public string TitleFor(string language) => DuplicateWire.PickLocalized(Title, TitleEn, TitleAr, language);
        public string ChannelNameFor(string language) => DuplicateWire.PickLocalized(ChannelName, ChannelNameEn, ChannelNameAr, language);

        internal static DuplicateVideoSummary Read(JsonElement e) => new DuplicateVideoSummary
        {
            Id = J.Str(e, "id") ?? "",
            Title = J.Str(e, "title") ?? "",
            TitleEn = J.Str(e, "titleEn"),
            TitleAr = J.Str(e, "titleAr"),
            ThumbnailUrl = J.Str(e, "thumbnailUrl"),
            DurationSeconds = J.NumOrNull(e, "durationSeconds"),
            ChannelId = J.Str(e, "channelId") ?? "",
            ChannelName = J.Str(e, "channelName") ?? "",
            ChannelNameEn = J.Str(e, "channelNameEn"),
            ChannelNameAr = J.Str(e, "channelNameAr"),
            Format = J.Str(e, "format") ?? "video",
            SizeBytes = J.NumOrNull(e, "sizeBytes") is double sb ? (long)sb : (long?)null,
            Views = J.NumOrNull(e, "views") is double v ? (long)v : 0,
            UploadedAt = J.Date(e, "uploadedAt") ?? DateTimeOffset.MinValue,
            PublishedAt = J.Date(e, "publishedAt"),
            Visibility = J.Str(e, "visibility") ?? "public",
            IsDraft = J.Bool(e, "isDraft"),
            ScheduledPublishAt = J.Date(e, "scheduledPublishAt"),
            HasChapters = J.Bool(e, "hasChapters"),
            CanRemove = J.Bool(e, "canRemove"),
            CaptionLanguages = J.Array(e, "captionLanguages")
                .Where(x => x.ValueKind == JsonValueKind.String)
                .Select(x => x.GetString() ?? "")
                .Where(x => x.Length > 0)
                .ToList(),
            Playlists = J.Array(e, "playlists").Select(DuplicatePlaylistRef.Read).ToList(),
        };
    }

    public sealed class DuplicateMatch
    {
        public string LeftId { get; set; } = "";
        public string RightId { get; set; } = "";
        public DuplicateConfidence Confidence { get; set; }
        public IReadOnlyList<DuplicateSignal> Signals { get; set; } = Array.Empty<DuplicateSignal>();

        public bool Connects(string a, string b) =>
            (string.Equals(LeftId, a, StringComparison.Ordinal) && string.Equals(RightId, b, StringComparison.Ordinal))
            || (string.Equals(LeftId, b, StringComparison.Ordinal) && string.Equals(RightId, a, StringComparison.Ordinal));

        internal static DuplicateMatch Read(JsonElement e) => new DuplicateMatch
        {
            LeftId = J.Str(e, "leftId") ?? "",
            RightId = J.Str(e, "rightId") ?? "",
            Confidence = DuplicateWire.ParseConfidence(J.Str(e, "confidence")),
            Signals = ReadSignals(e),
        };

        internal static IReadOnlyList<DuplicateSignal> ReadSignals(JsonElement e) =>
            J.Array(e, "signals")
                .Where(x => x.ValueKind == JsonValueKind.String)
                .Select(x => DuplicateWire.ParseSignal(x.GetString()))
                .Where(s => s.HasValue)
                .Select(s => s!.Value)
                .ToList();
    }

    public class DuplicateGroupSummary
    {
        public string Id { get; set; } = "";
        public string Revision { get; set; } = "";
        public DuplicateConfidence Confidence { get; set; }
        public IReadOnlyList<DuplicateSignal> Signals { get; set; } = Array.Empty<DuplicateSignal>();
        public string SuggestedKeeperId { get; set; } = "";
        public string? PinnedKeeperId { get; set; }
        public DuplicateVideoPreview Keeper { get; set; } = new DuplicateVideoPreview();
        public IReadOnlyList<DuplicateChannelRef> Channels { get; set; } = Array.Empty<DuplicateChannelRef>();
        public int MemberCount { get; set; }
        public bool CrossChannel { get; set; }
        public bool CanRemove { get; set; }

        public string ActiveKeeperId => !string.IsNullOrEmpty(PinnedKeeperId) ? PinnedKeeperId! : SuggestedKeeperId;

        internal static void FillSummary(DuplicateGroupSummary target, JsonElement e)
        {
            target.Id = J.Str(e, "id") ?? "";
            target.Revision = J.Str(e, "revision") ?? "";
            target.Confidence = DuplicateWire.ParseConfidence(J.Str(e, "confidence"));
            target.Signals = DuplicateMatch.ReadSignals(e);
            target.SuggestedKeeperId = J.Str(e, "suggestedKeeperId") ?? "";
            target.PinnedKeeperId = J.Str(e, "pinnedKeeperId");
            target.Keeper = e.TryGetProperty("keeper", out var k) && k.ValueKind == JsonValueKind.Object
                ? DuplicateVideoPreview.Read(k)
                : new DuplicateVideoPreview();
            target.Channels = J.Array(e, "channels").Select(DuplicateChannelRef.Read).ToList();
            target.MemberCount = (int)J.Num(e, "memberCount");
            target.CrossChannel = J.Bool(e, "crossChannel");
            target.CanRemove = J.Bool(e, "canRemove");
        }

        internal static DuplicateGroupSummary Read(JsonElement e)
        {
            var summary = new DuplicateGroupSummary();
            FillSummary(summary, e);
            return summary;
        }
    }

    public sealed class DuplicateGroup : DuplicateGroupSummary
    {
        public IReadOnlyList<DuplicateVideoSummary> Members { get; set; } = Array.Empty<DuplicateVideoSummary>();
        public IReadOnlyList<DuplicateMatch> Matches { get; set; } = Array.Empty<DuplicateMatch>();

        /// <summary>True when there is direct match evidence between <paramref name="memberId"/> and the active keeper.</summary>
        public bool HasDirectMatchToKeeper(string memberId)
        {
            var keeper = ActiveKeeperId;
            if (string.IsNullOrEmpty(keeper) || string.Equals(memberId, keeper, StringComparison.Ordinal)) return false;
            return Matches.Any(m => m.Connects(memberId, keeper));
        }

        internal new static DuplicateGroup Read(JsonElement e)
        {
            var group = new DuplicateGroup();
            FillSummary(group, e);
            group.Members = J.Array(e, "members").Select(DuplicateVideoSummary.Read).ToList();
            group.Matches = J.Array(e, "matches").Select(DuplicateMatch.Read).ToList();
            return group;
        }
    }

    public sealed class DuplicateJobError
    {
        public string Code { get; set; } = "";
        public string Message { get; set; } = "";

        internal static DuplicateJobError Read(JsonElement e) => new DuplicateJobError
        {
            Code = J.Str(e, "code") ?? "",
            Message = J.Str(e, "message") ?? "",
        };
    }

    public sealed class DuplicateJob
    {
        public string Id { get; set; } = "";
        public DuplicateJobKind Kind { get; set; }
        public DuplicateJobStatus Status { get; set; }
        public string? ChannelId { get; set; }
        public string? TargetId { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public DateTimeOffset? StartedAt { get; set; }
        public DateTimeOffset? FinishedAt { get; set; }
        public int Processed { get; set; }
        public int? Total { get; set; }
        public int Attempt { get; set; }
        public DuplicateJobError? Error { get; set; }

        public bool IsActive => Status == DuplicateJobStatus.Queued || Status == DuplicateJobStatus.Running || Status == DuplicateJobStatus.Retrying;
        public bool IsTerminal => Status == DuplicateJobStatus.Succeeded || Status == DuplicateJobStatus.Failed || Status == DuplicateJobStatus.Cancelled;

        internal static DuplicateJob Read(JsonElement e) => new DuplicateJob
        {
            Id = J.Str(e, "id") ?? "",
            Kind = DuplicateWire.ParseJobKind(J.Str(e, "kind")),
            Status = DuplicateWire.ParseJobStatus(J.Str(e, "status")),
            ChannelId = J.Str(e, "channelId"),
            TargetId = J.Str(e, "targetId"),
            CreatedAt = J.Date(e, "createdAt") ?? DateTimeOffset.MinValue,
            StartedAt = J.Date(e, "startedAt"),
            FinishedAt = J.Date(e, "finishedAt"),
            Processed = (int)J.Num(e, "processed"),
            Total = J.NumOrNull(e, "total") is double t ? (int)t : (int?)null,
            Attempt = (int)J.Num(e, "attempt"),
            Error = e.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.Object ? DuplicateJobError.Read(err) : null,
        };
    }

    public sealed class DuplicateGroupsPage
    {
        public IReadOnlyList<DuplicateGroupSummary> Items { get; set; } = Array.Empty<DuplicateGroupSummary>();
        public string? NextCursor { get; set; }
        public DateTimeOffset? LastScannedAt { get; set; }
        public IReadOnlyList<DuplicateJob> ActiveJobs { get; set; } = Array.Empty<DuplicateJob>();
        public bool CanBulkRemove { get; set; }

        internal static DuplicateGroupsPage Read(JsonElement e) => new DuplicateGroupsPage
        {
            Items = J.Array(e, "items").Select(DuplicateGroupSummary.Read).ToList(),
            NextCursor = J.Str(e, "nextCursor"),
            LastScannedAt = J.Date(e, "lastScannedAt"),
            ActiveJobs = J.Array(e, "activeJobs").Select(DuplicateJob.Read).ToList(),
            CanBulkRemove = J.Bool(e, "canBulkRemove"),
        };
    }

    public sealed class DuplicateBulkPreview
    {
        public string? PreviewId { get; set; }
        public int GroupCount { get; set; }
        public int VideoCount { get; set; }
        public DateTimeOffset? ExpiresAt { get; set; }

        public bool HasMatches => !string.IsNullOrEmpty(PreviewId) && GroupCount > 0 && VideoCount > 0;

        internal static DuplicateBulkPreview Read(JsonElement e) => new DuplicateBulkPreview
        {
            PreviewId = J.Str(e, "previewId"),
            GroupCount = (int)J.Num(e, "groupCount"),
            VideoCount = (int)J.Num(e, "videoCount"),
            ExpiresAt = J.Date(e, "expiresAt"),
        };
    }

    public sealed class DuplicateTrashItem
    {
        public DuplicateVideoSummary Video { get; set; } = new DuplicateVideoSummary();
        public string KeeperId { get; set; } = "";
        public string? KeeperTitle { get; set; }
        public string? KeeperTitleEn { get; set; }
        public string? KeeperTitleAr { get; set; }
        public bool KeeperDeleted { get; set; }
        public DateTimeOffset RemovedAt { get; set; }
        public DateTimeOffset RestorableUntil { get; set; }
        public bool CanRestore { get; set; }

        public string? KeeperTitleFor(string language)
        {
            if (string.Equals(language, "ar", StringComparison.OrdinalIgnoreCase))
            {
                if (!string.IsNullOrWhiteSpace(KeeperTitleAr)) return KeeperTitleAr;
                return KeeperTitle;
            }

            if (!string.IsNullOrWhiteSpace(KeeperTitleEn)) return KeeperTitleEn;
            return KeeperTitle;
        }

        internal static DuplicateTrashItem Read(JsonElement e) => new DuplicateTrashItem
        {
            Video = e.TryGetProperty("video", out var v) && v.ValueKind == JsonValueKind.Object ? DuplicateVideoSummary.Read(v) : new DuplicateVideoSummary(),
            KeeperId = J.Str(e, "keeperId") ?? "",
            KeeperTitle = J.Str(e, "keeperTitle"),
            KeeperTitleEn = J.Str(e, "keeperTitleEn"),
            KeeperTitleAr = J.Str(e, "keeperTitleAr"),
            KeeperDeleted = J.Bool(e, "keeperDeleted"),
            RemovedAt = J.Date(e, "removedAt") ?? DateTimeOffset.MinValue,
            RestorableUntil = J.Date(e, "restorableUntil") ?? DateTimeOffset.MinValue,
            CanRestore = J.Bool(e, "canRestore"),
        };
    }

    public sealed class DuplicateTrashPage
    {
        public IReadOnlyList<DuplicateTrashItem> Items { get; set; } = Array.Empty<DuplicateTrashItem>();
        public string? NextCursor { get; set; }
        public IReadOnlyList<DuplicateJob> ActiveJobs { get; set; } = Array.Empty<DuplicateJob>();

        internal static DuplicateTrashPage Read(JsonElement e) => new DuplicateTrashPage
        {
            Items = J.Array(e, "items").Select(DuplicateTrashItem.Read).ToList(),
            NextCursor = J.Str(e, "nextCursor"),
            ActiveJobs = J.Array(e, "activeJobs").Select(DuplicateJob.Read).ToList(),
        };
    }

    public sealed class DuplicatePlaylistEntry
    {
        public string Id { get; set; } = "";
        public int Position { get; set; }
        public DateTimeOffset? AddedAt { get; set; }

        internal static DuplicatePlaylistEntry Read(JsonElement e) => new DuplicatePlaylistEntry
        {
            Id = J.Str(e, "id") ?? "",
            Position = (int)J.Num(e, "position"),
            AddedAt = J.Date(e, "addedAt"),
        };
    }

    public sealed class DuplicatePlaylistGroup
    {
        public string VideoId { get; set; } = "";
        public bool Available { get; set; } = true;
        public DuplicateVideoPreview? Video { get; set; }
        public string SuggestedKeeperEntryId { get; set; } = "";
        public IReadOnlyList<DuplicatePlaylistEntry> Entries { get; set; } = Array.Empty<DuplicatePlaylistEntry>();

        internal static DuplicatePlaylistGroup Read(JsonElement e) => new DuplicatePlaylistGroup
        {
            VideoId = J.Str(e, "videoId") ?? "",
            Available = !e.TryGetProperty("available", out var av) || av.ValueKind != JsonValueKind.False,
            Video = e.TryGetProperty("video", out var v) && v.ValueKind == JsonValueKind.Object ? DuplicateVideoPreview.Read(v) : null,
            SuggestedKeeperEntryId = J.Str(e, "suggestedKeeperEntryId") ?? "",
            Entries = J.Array(e, "entries").Select(DuplicatePlaylistEntry.Read).ToList(),
        };
    }

    public sealed class DuplicatePlaylistEntriesPage
    {
        public IReadOnlyList<DuplicatePlaylistGroup> Items { get; set; } = Array.Empty<DuplicatePlaylistGroup>();
        public string Revision { get; set; } = "";
        public string? NextCursor { get; set; }
        public IReadOnlyList<DuplicateJob> ActiveJobs { get; set; } = Array.Empty<DuplicateJob>();

        internal static DuplicatePlaylistEntriesPage Read(JsonElement e) => new DuplicatePlaylistEntriesPage
        {
            Items = J.Array(e, "items").Select(DuplicatePlaylistGroup.Read).ToList(),
            Revision = J.Str(e, "revision") ?? "",
            NextCursor = J.Str(e, "nextCursor"),
            ActiveJobs = J.Array(e, "activeJobs").Select(DuplicateJob.Read).ToList(),
        };
    }

    public sealed class DuplicatePlaylistRemoveGroup
    {
        public string VideoId { get; set; } = "";
        public string KeeperEntryId { get; set; } = "";
        public IReadOnlyList<string> RemoveEntryIds { get; set; } = Array.Empty<string>();
    }

    /// <summary>An eligible signed-in viewer library collection (Watch later or a personal playlist).</summary>
    public sealed class ViewerLibraryCollection
    {
        public string Id { get; set; } = "";
        public DuplicatePlaylistCollectionType CollectionType { get; set; } = DuplicatePlaylistCollectionType.Personal;
        public string Title { get; set; } = "";
        public string? TitleEn { get; set; }
        public string? TitleAr { get; set; }
        public int VideoCount { get; set; }
        public string? ThumbnailUrl { get; set; }

        public string TitleFor(string language) => DuplicateWire.PickLocalized(Title, TitleEn, TitleAr, language);
    }

    /// <summary>Structured error from the duplicates API (standard ApiErrorBody).</summary>
    public sealed class DuplicateApiException : Exception
    {
        public DuplicateApiException(string message, int? status = null, string? code = null, string? serverMessage = null, string? jobId = null, TimeSpan? retryAfter = null, bool isNetwork = false, Exception? inner = null)
            : base(message, inner)
        {
            Status = status;
            Code = code;
            ServerMessage = serverMessage;
            JobId = jobId;
            RetryAfter = retryAfter;
            IsNetwork = isNetwork;
        }

        public int? Status { get; }
        public string? Code { get; }
        public string? ServerMessage { get; }
        public string? JobId { get; }
        public TimeSpan? RetryAfter { get; }
        public bool IsNetwork { get; }

        public bool IsFeatureOff => string.Equals(Code, "feature_off", StringComparison.Ordinal);
        public bool IsStaleRevision => string.Equals(Code, "stale_revision", StringComparison.Ordinal);
        public bool IsPreviewExpired => string.Equals(Code, "preview_expired", StringComparison.Ordinal);
        public bool IsJobInProgress => string.Equals(Code, "job_in_progress", StringComparison.Ordinal);

        public static DuplicateApiException FromStudioError(StudioApiException ex)
        {
            string? jobId = null;
            string? serverMessage = null;
            var body = ex.Message;
            var start = body.IndexOf('{');
            if (start >= 0)
            {
                try
                {
                    using var doc = JsonDocument.Parse(body.Substring(start));
                    var root = doc.RootElement;
                    if (root.ValueKind == JsonValueKind.Object)
                    {
                        jobId = J.Str(root, "jobId");
                        serverMessage = J.Str(root, "message");
                    }
                }
                catch (JsonException)
                {
                }
            }

            return new DuplicateApiException(ex.Message, ex.Status, ex.Code, serverMessage, jobId, null, ex.IsNetwork, ex);
        }

        public static DuplicateApiException FromRateLimit(RateLimitedException ex) =>
            new DuplicateApiException(ex.Message, 429, ex.Code ?? "rate_limited", null, null, ex.RetryAfter, false, ex);
    }
}
