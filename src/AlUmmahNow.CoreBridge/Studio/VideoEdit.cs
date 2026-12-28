using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AlUmmahNow.CoreBridge.Studio
{
    /// <summary>
    /// The Studio video editor's routes (web Studio's edit page): the stored settings, saving them, the Translate
    /// button, the caption title suggestion, the AI category, the thumbnail, the schedule, captions files and
    /// translations, audio tracks, chapters, the share kit and taking a video out of a playlist.
    /// </summary>
    public interface IVideoEditApi
    {
        /// <summary><c>GET /api/videos/:id?for=edit</c>: the stored settings and the current thumbnail.</summary>
        Task<VideoEditData> VideoForEditAsync(string channelId, string videoId, CancellationToken cancellationToken = default);

        /// <summary><c>PUT /api/videos/:id</c>; the saved video (null when the answer had none).</summary>
        Task<VideoEditData?> SaveVideoAsync(string channelId, string videoId, VideoEditUpdate update, CancellationToken cancellationToken = default);

        /// <summary>The channel's <c>defaultAllowDownloads</c> (a video without its own setting follows it); null when unknown.</summary>
        Task<bool?> ChannelDefaultAllowDownloadsAsync(string channelId, CancellationToken cancellationToken = default);

        /// <summary>
        /// <c>POST /api/translate</c>: one machine translation for the Translate button. <see cref="StudioApiException.Code"/>
        /// <c>fair_use_limit</c> (with <see cref="StudioApiException.ResetsAt"/>), <c>budget_spent</c>, <c>feature_off</c>.
        /// </summary>
        Task<string> TranslateAsync(string videoId, string text, string from, string to, string field, CancellationToken cancellationToken = default);

        Task<CaptionTitleState> CaptionTitleAsync(string videoId, CancellationToken cancellationToken = default);

        Task<TitlePair> SuggestCaptionTitleAsync(string videoId, CancellationToken cancellationToken = default);

        Task DismissCaptionTitleAsync(string videoId, CancellationToken cancellationToken = default);

        /// <summary>The stored AI category suggestion of a video; null when there is none.</summary>
        Task<CategorySuggestion?> CategorySuggestionAsync(string channelId, string videoId, CancellationToken cancellationToken = default);

        /// <summary>Multipart <c>thumbnail</c>; the new thumbnail's address.</summary>
        Task<string> UploadThumbnailAsync(string channelId, string videoId, string fileName, string contentType, byte[] bytes, CancellationToken cancellationToken = default);

        /// <summary>The pending schedule, or null when the video has none.</summary>
        Task<VideoScheduleInfo?> ScheduleAsync(string channelId, string videoId, CancellationToken cancellationToken = default);

        /// <summary>POST a new schedule, or PATCH (<paramref name="change"/>) the one the video has (the API has no PUT).</summary>
        Task<VideoScheduleInfo> ScheduleVideoAsync(string channelId, string videoId, DateTimeOffset at, string timeZone, bool notifyOnPublish, bool change, CancellationToken cancellationToken = default);

        Task CancelScheduleAsync(string channelId, string videoId, CancellationToken cancellationToken = default);

        Task PublishNowAsync(string channelId, string videoId, CancellationToken cancellationToken = default);

        /// <summary>
        /// The published tracks (a language can have the creator's own and a machine one) and, for people who can edit the
        /// video, the imports waiting for a decision.
        /// </summary>
        Task<SubtitleList> SubtitlesAsync(string channelId, string videoId, CancellationToken cancellationToken = default);

        Task<SubtitleTrackInfo?> UploadSubtitleAsync(string channelId, string videoId, string language, bool isDefault, string fileName, byte[] bytes, CancellationToken cancellationToken = default);

        /// <summary>
        /// Deletes one track of a language: <paramref name="track"/> says which while the language has two (409
        /// <c>subtitle_track_required</c> without it). Servers from before two tracks ignore it and delete the language's only one.
        /// </summary>
        Task DeleteSubtitleAsync(string channelId, string videoId, string language, SubtitleSource? track, CancellationToken cancellationToken = default);

        Task SetDefaultSubtitleAsync(string channelId, string videoId, string language, SubtitleSource? track, CancellationToken cancellationToken = default);

        /// <summary>
        /// An import waiting for a decision: <paramref name="use"/> makes it the creator's track of the language, else it is
        /// discarded and the current track stays. 404 <c>pending_subtitle_not_found</c> when it was decided elsewhere.
        /// </summary>
        Task DecidePendingSubtitleAsync(string channelId, string videoId, string language, bool use, CancellationToken cancellationToken = default);

        /// <summary>
        /// Machine-translates one version (<c>POST …/captions/translations</c>) into a new version per language; without
        /// <paramref name="sourceVersionId"/> the published one, else the newest. The same <paramref name="requestId"/> sent
        /// again answers with the runs it started. 409 <c>source_is_translation</c>,
        /// <c>language_cap</c> (<see cref="StudioApiException.Max"/>), <c>language_not_offered</c>
        /// (<see cref="StudioApiException.Language"/>), <c>video_not_ready</c>; 402 out of minutes.
        /// </summary>
        Task<IReadOnlyList<CaptionJob>> TranslateCaptionsAsync(string channelId, string videoId, string sourceLanguage, string? sourceVersionId, IReadOnlyList<string> languages, Guid requestId, CancellationToken cancellationToken = default);

        Task<AudioTracksView> AudioTracksAsync(string videoId, CancellationToken cancellationToken = default);

        /// <summary>Adds a track found in the video's own file. 409 <c>duplicate_track</c>, 402 the plan's limit, 403 <c>terms_required</c>.</summary>
        Task<AudioTrackInfo?> AddAudioTrackFromStreamAsync(string videoId, AudioTrackDraft draft, CancellationToken cancellationToken = default);

        /// <summary>Renames a track; <paramref name="kind"/> null keeps it (the original's).</summary>
        Task<AudioTrackInfo?> UpdateAudioTrackAsync(string videoId, string trackId, string language, string label, string? kind, CancellationToken cancellationToken = default);

        Task SetDefaultAudioTrackAsync(string videoId, string trackId, CancellationToken cancellationToken = default);

        Task DeleteAudioTrackAsync(string videoId, string trackId, CancellationToken cancellationToken = default);

        Task RetryAudioTrackAsync(string videoId, string trackId, CancellationToken cancellationToken = default);

        /// <summary>Asks the server to look for audio streams in the video's file; the list comes with the next read.</summary>
        Task DetectAudioStreamsAsync(string videoId, CancellationToken cancellationToken = default);

        Task<IReadOnlyList<VideoChapter>> ChaptersAsync(string channelId, string videoId, CancellationToken cancellationToken = default);

        /// <summary><paramref name="source"/>: <c>manual</c> or <c>imported</c>.</summary>
        Task SaveChaptersAsync(string channelId, string videoId, IReadOnlyList<VideoChapter> chapters, string source, CancellationToken cancellationToken = default);

        Task<ShareKitInfo> ShareKitAsync(string channelId, string videoId, CancellationToken cancellationToken = default);

        Task RemoveFromPlaylistAsync(string channelId, string playlistId, string videoId, CancellationToken cancellationToken = default);
    }

    /// <summary>A video as the editor reads it (<c>?for=edit</c>).</summary>
    public sealed class VideoEditData
    {
        public string Id { get; set; } = "";
        public string ChannelId { get; set; } = "";
        public string Title { get; set; } = "";
        public string Description { get; set; } = "";
        public IReadOnlyDictionary<string, string> TitleLocalized { get; set; } = new Dictionary<string, string>();
        public IReadOnlyDictionary<string, string> DescriptionLocalized { get; set; } = new Dictionary<string, string>();
        public string ThumbnailUrl { get; set; } = "";
        public IReadOnlyList<string> ThumbnailChoices { get; set; } = Array.Empty<string>();

        /// <summary>1-based, as the API sends it.</summary>
        public int? SelectedThumbnailChoice { get; set; }

        public string? UploadStatus { get; set; }

        /// <summary>False only when the API says so (<c>isPublic !== false</c>).</summary>
        public bool IsPublic { get; set; } = true;

        public bool IsUnlisted { get; set; }
        public string? CommentSettings { get; set; }

        /// <summary>The video's own setting; null follows the channel's default.</summary>
        public bool? AllowDownloads { get; set; }

        /// <summary><c>short</c>, <c>video</c> or null (decided automatically).</summary>
        public string? Format { get; set; }

        /// <summary>As stored: an array, or a comma-separated string split here.</summary>
        public IReadOnlyList<string> Tags { get; set; } = Array.Empty<string>();

        public string? Category { get; set; }

        /// <summary><c>ai</c> when the AI set the category and nobody confirmed it.</summary>
        public string? CategorySource { get; set; }

        /// <summary>The live stream whose premiere this video waits for (its visibility belongs to it).</summary>
        public string? PremiereStreamId { get; set; }

        public double DurationSeconds { get; set; }
        public string? StudioStatus { get; set; }

        /// <summary><c>queued</c> while waiting for processing.</summary>
        public string? StudioTranscode { get; set; }

        public string? FailureReason { get; set; }
        public string? FailureRecovery { get; set; }
        public DateTimeOffset? ScheduledPublishDate { get; set; }
        public string? ScheduledPublishStatus { get; set; }
        public bool IsLive { get; set; }
        public string? Language { get; set; }

        /// <summary>Made for kids: viewers see the names of its channels without links or Subscribe.</summary>
        public bool MadeForKids { get; set; }
    }

    /// <summary>What Save sends (web's updateVideo body). Visibility is left out for a video waiting for its premiere.</summary>
    public sealed class VideoEditUpdate
    {
        /// <summary>Only after a caption title suggestion was accepted: the placeholder titles it replaces.</summary>
        public string? ExpectedPlaceholderTitle { get; set; }

        public string TitleEn { get; set; } = "";
        public string TitleAr { get; set; } = "";
        public string DescriptionEn { get; set; } = "";
        public string DescriptionAr { get; set; } = "";

        /// <summary>Only when it changed.</summary>
        public string? ThumbnailUrl { get; set; }

        /// <summary><c>public</c>, <c>unlisted</c> or <c>private</c>; null sends none (held for a premiere).</summary>
        public string? Visibility { get; set; }

        /// <summary>Only when they changed.</summary>
        public IReadOnlyList<string>? Tags { get; set; }

        /// <summary>Null clears the category.</summary>
        public string? Category { get; set; }

        public string CommentSettings { get; set; } = "on";

        /// <summary>Only when the creator changed it.</summary>
        public bool? AllowDownloads { get; set; }

        /// <summary><c>short</c>, <c>video</c> or <c>auto</c> (clears the choice).</summary>
        public string Format { get; set; } = "auto";

        public string ToJson() => CaptionJson.Write(w =>
        {
            w.WriteStartObject();
            if (ExpectedPlaceholderTitle != null) w.WriteString("expectedPlaceholderTitle", ExpectedPlaceholderTitle);
            w.WriteStartObject("titleLocalized");
            w.WriteString("en", TitleEn);
            w.WriteString("ar", TitleAr);
            w.WriteEndObject();
            w.WriteStartObject("descriptionLocalized");
            w.WriteString("en", DescriptionEn);
            w.WriteString("ar", DescriptionAr);
            w.WriteEndObject();
            if (ThumbnailUrl != null) w.WriteString("thumbnailUrl", ThumbnailUrl);
            if (Visibility != null)
            {
                w.WriteBoolean("isPublic", Visibility == "public");
                w.WriteBoolean("isUnlisted", Visibility == "unlisted");
                w.WriteString("visibility", Visibility);
            }

            if (Tags != null)
            {
                w.WriteStartArray("tags");
                foreach (var tag in TagRules.Clean(Tags)) w.WriteStringValue(tag);
                w.WriteEndArray();
            }

            if (Category == null) w.WriteNull("category");
            else w.WriteString("category", Category);
            w.WriteString("commentSettings", CommentSettings);
            if (AllowDownloads is bool allow) w.WriteBoolean("allowDownloads", allow);
            w.WriteString("format", Format);
            w.WriteEndObject();
        });
    }

    /// <summary>An English and Arabic title.</summary>
    public sealed class TitlePair
    {
        public TitlePair(string? en, string? ar)
        {
            En = en;
            Ar = ar;
        }

        public string? En { get; }
        public string? Ar { get; }

        public bool IsEmpty => string.IsNullOrWhiteSpace(En) && string.IsNullOrWhiteSpace(Ar);
    }

    /// <summary>The caption title suggestion of a video (<c>GET …/captions/title-suggestion</c>).</summary>
    public sealed class CaptionTitleState
    {
        /// <summary>The captions are ready, so a title can be suggested.</summary>
        public bool Ready { get; set; }

        public TitlePair? Suggestion { get; set; }
        public bool Dismissed { get; set; }
    }

    public sealed class CategoryScore
    {
        public CategoryScore(string category, double confidence)
        {
            Category = category;
            Confidence = confidence;
        }

        public string Category { get; }
        public double Confidence { get; }
    }

    /// <summary>The AI's category for a video.</summary>
    public sealed class CategorySuggestion
    {
        /// <summary><c>pending</c>, <c>done</c>, <c>failed</c>, <c>budget</c>, <c>disabled</c> or <c>empty</c>.</summary>
        public string Status { get; set; } = "";

        /// <summary>The category it is sure enough to choose.</summary>
        public string? Preselect { get; set; }

        public bool LowConfidence { get; set; }

        /// <summary>0 to 1.</summary>
        public double? Confidence { get; set; }

        public IReadOnlyList<CategoryScore> Options { get; set; } = Array.Empty<CategoryScore>();
    }

    /// <summary>A pending schedule.</summary>
    public sealed class VideoScheduleInfo
    {
        public DateTimeOffset At { get; set; }
        public string TimeZone { get; set; } = "";

        /// <summary><c>scheduled</c>, <c>publishing</c>, <c>published</c>, <c>failed</c> or <c>cancelled</c>.</summary>
        public string Status { get; set; } = "scheduled";
    }

    public enum SubtitleStatus { Active, Processing, Failed }

    /// <summary>Who a track is from: a language has at most one of each (the API's <c>track</c>: <c>creator</c>, <c>machine</c>).</summary>
    public enum SubtitleSource { Creator, Machine }

    /// <summary>How a machine track was made; <see cref="None"/> for the creator's own.</summary>
    public enum SubtitleNote { None, AutoTranslated, AutoGenerated }

    /// <summary>A published captions track: the creator's own file of a language, or a machine one.</summary>
    public sealed class SubtitleTrackInfo
    {
        public string Language { get; set; } = "";
        public string Label { get; set; } = "";
        public bool IsDefault { get; set; }
        public long FileSize { get; set; }
        public DateTimeOffset? UploadedAt { get; set; }
        public SubtitleStatus Status { get; set; }

        /// <summary>A track with no recorded origin is an upload, unless it is marked auto-generated or a machine translation.</summary>
        public SubtitleSource Source { get; set; }

        public SubtitleNote Note { get; set; }

        /// <summary>A machine track the creator corrected before publishing it.</summary>
        public bool Edited { get; set; }

        /// <summary>
        /// The server keeps this machine track beside the creator's own in its language (it names how it was made, in
        /// <c>labelLocalized</c>). Servers from before that keep one track a language: an upload there replaces a machine one.
        /// </summary>
        public bool KeptBeside { get; set; }
    }

    /// <summary>An imported file that differs from the creator's own track of its language, waiting for their decision.</summary>
    public sealed class PendingSubtitleInfo
    {
        public string Language { get; set; } = "";

        /// <summary><c>vtt</c>, <c>srt</c> or <c>sbv</c>.</summary>
        public string Format { get; set; } = "";

        public long FileSize { get; set; }
        public int Cues { get; set; }
        public DateTimeOffset? AddedAt { get; set; }
    }

    public sealed class SubtitleList
    {
        public IReadOnlyList<SubtitleTrackInfo> Tracks { get; set; } = Array.Empty<SubtitleTrackInfo>();
        public IReadOnlyList<PendingSubtitleInfo> Pending { get; set; } = Array.Empty<PendingSubtitleInfo>();
    }

    /// <summary>One audio track of a video.</summary>
    public sealed class AudioTrackInfo
    {
        public string Id { get; set; } = "";
        public string Language { get; set; } = "";
        public string Label { get; set; } = "";

        /// <summary><c>original</c>, <c>dub</c>, <c>commentary</c> or <c>description</c>.</summary>
        public string Kind { get; set; } = "dub";

        public bool IsDefault { get; set; }

        /// <summary><c>uploading</c>, <c>processing</c>, <c>checking</c>, <c>in_review</c>, <c>rejected</c>, <c>ready</c> or <c>failed</c>.</summary>
        public string State { get; set; } = "";

        /// <summary><c>original</c>, <c>upload</c> or <c>source_stream</c>. The original is never deleted.</summary>
        public string Source { get; set; } = "";

        public long? Bytes { get; set; }
        public string? FileName { get; set; }
        public long? UploadedBytes { get; set; }
        public string? ReasonCode { get; set; }
        public string? Error { get; set; }
    }

    /// <summary>An audio stream found in the video's own file.</summary>
    public sealed class DetectedAudioStream
    {
        public int Index { get; set; }
        public string? Language { get; set; }
        public string? Title { get; set; }
        public int? Channels { get; set; }
    }

    /// <summary>The Audio tracks panel's view.</summary>
    public sealed class AudioTracksView
    {
        public IReadOnlyList<AudioTrackInfo> Tracks { get; set; } = Array.Empty<AudioTrackInfo>();

        /// <summary><c>building</c> while the player's tracks are being updated.</summary>
        public string? PackageStatus { get; set; }

        public int Allowed { get; set; }
        public int Used { get; set; }
        public bool Unlimited { get; set; }

        /// <summary>Null until the file was looked at.</summary>
        public IReadOnlyList<DetectedAudioStream>? Detected { get; set; }

        public bool Detecting { get; set; }

        /// <summary>The video finished processing, so tracks can be added.</summary>
        public bool Ready { get; set; }
    }

    /// <summary>A new audio track taken from a stream of the video's file.</summary>
    public sealed class AudioTrackDraft
    {
        public string Language { get; set; } = "";
        public string Label { get; set; } = "";
        public string Kind { get; set; } = "dub";
        public bool IsDefault { get; set; }

        /// <summary>Sent only while the video has no original row yet.</summary>
        public string? OriginalLanguage { get; set; }

        public int StreamIndex { get; set; }
    }

    /// <summary>One chapter, in whole seconds.</summary>
    public sealed class VideoChapter
    {
        public string Id { get; set; } = "";
        public int StartTime { get; set; }
        public int EndTime { get; set; }
        public string Title { get; set; } = "";
        public IReadOnlyDictionary<string, string>? TitleLocalized { get; set; }

        public VideoChapter Copy() => new VideoChapter { Id = Id, StartTime = StartTime, EndTime = EndTime, Title = Title, TitleLocalized = TitleLocalized };
    }

    /// <summary>The share kit of a video: post text and link per language, and the thumbnail.</summary>
    public sealed class ShareKitInfo
    {
        public bool Available { get; set; }
        public string? Reason { get; set; }

        /// <summary><c>video</c> or <c>short</c>.</summary>
        public string? Kind { get; set; }

        public IReadOnlyDictionary<string, string> Captions { get; set; } = new Dictionary<string, string>();
        public IReadOnlyDictionary<string, string> Links { get; set; } = new Dictionary<string, string>();
        public string? ThumbnailUrl { get; set; }
        public string? ThumbnailDownloadPath { get; set; }
    }

    /// <summary>The editor's JSON readers and bodies.</summary>
    internal static class VideoEditJson
    {
        public static VideoEditData Video(JsonElement root)
        {
            var v = VideoElement(root);
            var data = new VideoEditData
            {
                Id = J.Str(v, "id") ?? "",
                ChannelId = J.Str(v, "channelId") ?? "",
                Title = J.Str(v, "title") ?? "",
                Description = J.Str(v, "description") ?? "",
                TitleLocalized = Localized(v, "titleLocalized"),
                DescriptionLocalized = Localized(v, "descriptionLocalized"),
                ThumbnailUrl = J.Str(v, "thumbnailUrl") ?? "",
                ThumbnailChoices = J.Array(v, "thumbnailChoices").Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToList(),
                SelectedThumbnailChoice = J.NumOrNull(v, "selectedThumbnailChoice") is double n ? (int?)(int)n : null,
                UploadStatus = J.Str(v, "uploadStatus"),
                IsPublic = !(v.ValueKind == JsonValueKind.Object && v.TryGetProperty("isPublic", out var p) && p.ValueKind == JsonValueKind.False),
                IsUnlisted = J.Bool(v, "isUnlisted"),
                CommentSettings = J.Str(v, "commentSettings"),
                AllowDownloads = v.ValueKind == JsonValueKind.Object && v.TryGetProperty("allowDownloads", out var a) && (a.ValueKind == JsonValueKind.True || a.ValueKind == JsonValueKind.False) ? (bool?)(a.ValueKind == JsonValueKind.True) : null,
                Format = J.Str(v, "format"),
                Tags = Tags(v),
                Category = J.Str(v, "category"),
                CategorySource = J.Str(v, "categorySource"),
                PremiereStreamId = v.ValueKind == JsonValueKind.Object && v.TryGetProperty("premiereHold", out var hold) ? J.Str(hold, "streamId") : null,
                DurationSeconds = J.Num(v, "duration"),
                StudioStatus = J.Str(v, "studioStatus"),
                StudioTranscode = J.Str(v, "studioTranscode"),
                ScheduledPublishDate = J.Date(v, "scheduledPublishDate"),
                ScheduledPublishStatus = J.Str(v, "scheduledPublishStatus"),
                IsLive = J.Bool(v, "isLive"),
                Language = J.Str(v, "language"),
                MadeForKids = J.Bool(v, "madeForKids"),
            };
            if (v.ValueKind == JsonValueKind.Object && v.TryGetProperty("processingFailure", out var failure) && failure.ValueKind == JsonValueKind.Object)
            {
                data.FailureReason = J.Str(failure, "reason");
                data.FailureRecovery = J.Str(failure, "recovery");
            }

            return data;
        }

        /// <summary><c>{result: {video}}</c>, <c>{result}</c>, <c>{data}</c> or the video itself.</summary>
        public static JsonElement VideoElement(JsonElement root)
        {
            var payload = J.Result(root);
            return payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("video", out var v) && v.ValueKind == JsonValueKind.Object ? v : payload;
        }

        public static Dictionary<string, string> Localized(JsonElement e, string name)
        {
            var map = new Dictionary<string, string>();
            if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(name, out var o) || o.ValueKind != JsonValueKind.Object) return map;
            foreach (var p in o.EnumerateObject())
            {
                if (p.Value.ValueKind == JsonValueKind.String) map[p.Name] = p.Value.GetString() ?? "";
            }

            return map;
        }

        /// <summary>An array of strings, or one comma-separated string (older videos).</summary>
        public static List<string> Tags(JsonElement v)
        {
            if (v.ValueKind != JsonValueKind.Object || !v.TryGetProperty("tags", out var t)) return new List<string>();
            if (t.ValueKind == JsonValueKind.Array) return t.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString() ?? "").ToList();
            if (t.ValueKind == JsonValueKind.String) return (t.GetString() ?? "").Split(',').ToList();
            return new List<string>();
        }

        public static CaptionTitleState TitleState(JsonElement data) => new CaptionTitleState
        {
            Ready = J.Bool(data, "ready"),
            Suggestion = data.ValueKind == JsonValueKind.Object && data.TryGetProperty("suggestion", out var s) && s.ValueKind == JsonValueKind.Object ? Pair(s) : null,
            Dismissed = J.Bool(data, "dismissed"),
        };

        public static TitlePair Pair(JsonElement s) => new TitlePair(J.Str(s, "en"), J.Str(s, "ar"));

        public static CategorySuggestion? Category(JsonElement root)
        {
            var r = J.Result(root);
            if (r.ValueKind != JsonValueKind.Object) return null;
            return new CategorySuggestion
            {
                Status = J.Str(r, "status") ?? "",
                Preselect = J.Str(r, "preselect"),
                LowConfidence = J.Bool(r, "lowConfidence"),
                Confidence = J.NumOrNull(r, "confidence"),
                Options = J.Array(r, "options").Select(o => new CategoryScore(J.Str(o, "category") ?? "", J.Num(o, "confidence"))).Where(o => o.Category.Length > 0).ToList(),
            };
        }

        public static VideoScheduleInfo? Schedule(JsonElement root)
        {
            var r = J.Result(root);
            if (r.ValueKind != JsonValueKind.Object) return null;
            // Unscheduled videos answer 200 too, with isScheduled false and no date
            if (r.TryGetProperty("isScheduled", out var s) && s.ValueKind == JsonValueKind.False) return null;
            if (J.Date(r, "scheduledPublishDate") is not DateTimeOffset at) return null;
            return new VideoScheduleInfo { At = at, TimeZone = J.Str(r, "timezone") ?? "", Status = J.Str(r, "status") ?? "scheduled" };
        }

        public static SubtitleTrackInfo Subtitle(JsonElement t)
        {
            // shared-types subtitleTrackSource and subtitleTrackNote
            var origin = J.Str(t, "origin");
            var translated = J.Bool(t, "machineTranslation");
            var source = origin is { Length: > 0 } ? (origin == "upload" ? SubtitleSource.Creator : SubtitleSource.Machine)
                : J.Bool(t, "isAutoGenerated") || translated ? SubtitleSource.Machine : SubtitleSource.Creator;
            return new SubtitleTrackInfo
            {
                Language = J.Str(t, "language") ?? "",
                Label = J.Str(t, "label") ?? "",
                IsDefault = J.Bool(t, "isDefault"),
                FileSize = J.Long(t, "fileSize"),
                UploadedAt = J.Date(t, "uploadDate") ?? J.Date(t, "uploadedAt"),
                Status = J.Str(t, "status") switch
                {
                    "processing" => SubtitleStatus.Processing,
                    "failed" or "error" => SubtitleStatus.Failed,
                    _ => SubtitleStatus.Active,
                },
                Source = source,
                Note = source == SubtitleSource.Creator ? SubtitleNote.None : translated ? SubtitleNote.AutoTranslated : SubtitleNote.AutoGenerated,
                Edited = origin == "machine_edited",
                KeptBeside = source == SubtitleSource.Machine && t.ValueKind == JsonValueKind.Object && t.TryGetProperty("labelLocalized", out var named) && named.ValueKind == JsonValueKind.Object,
            };
        }

        public static SubtitleList Subtitles(JsonElement root)
        {
            var data = J.Data(root);
            return new SubtitleList
            {
                Tracks = J.Array(data, "tracks").Select(Subtitle).Where(t => t.Language.Length > 0).ToList(),
                Pending = J.Array(data, "pending").Select(p => new PendingSubtitleInfo
                {
                    Language = J.Str(p, "language") ?? "",
                    Format = J.Str(p, "format") ?? "",
                    FileSize = J.Long(p, "fileSize"),
                    Cues = (int)J.Num(p, "cues"),
                    AddedAt = J.Date(p, "addedAt"),
                }).Where(p => p.Language.Length > 0).ToList(),
            };
        }

        /// <summary>The API's <c>track</c> query value.</summary>
        public static string Track(SubtitleSource source) => source == SubtitleSource.Creator ? "creator" : "machine";

        public static AudioTracksView Audio(JsonElement root)
        {
            var d = J.Data(root);
            var limit = d.ValueKind == JsonValueKind.Object && d.TryGetProperty("limit", out var l) ? l : default;
            var package = d.ValueKind == JsonValueKind.Object && d.TryGetProperty("package", out var p) ? p : default;
            IReadOnlyList<DetectedAudioStream>? detected = null;
            if (d.ValueKind == JsonValueKind.Object && d.TryGetProperty("detected", out var det) && det.ValueKind == JsonValueKind.Array)
            {
                detected = det.EnumerateArray().Select(s => new DetectedAudioStream
                {
                    Index = (int)J.Num(s, "index"),
                    Language = J.Str(s, "language"),
                    Title = J.Str(s, "title"),
                    Channels = J.NumOrNull(s, "channels") is double c ? (int?)(int)c : null,
                }).ToList();
            }

            return new AudioTracksView
            {
                Tracks = J.Array(d, "tracks").Select(AudioTrack).ToList(),
                PackageStatus = package.ValueKind == JsonValueKind.Object ? J.Str(package, "status") : null,
                Allowed = limit.ValueKind == JsonValueKind.Object ? (int)J.Num(limit, "allowed") : 0,
                Used = limit.ValueKind == JsonValueKind.Object ? (int)J.Num(limit, "used") : 0,
                Unlimited = limit.ValueKind == JsonValueKind.Object && J.Bool(limit, "unlimited"),
                Detected = detected,
                Detecting = J.Bool(d, "detecting"),
                Ready = J.Bool(d, "ready"),
            };
        }

        public static AudioTrackInfo AudioTrack(JsonElement t) => new AudioTrackInfo
        {
            Id = J.Str(t, "id") ?? "",
            Language = J.Str(t, "language") ?? "",
            Label = J.Str(t, "label") ?? "",
            Kind = J.Str(t, "kind") ?? "dub",
            IsDefault = J.Bool(t, "isDefault"),
            State = J.Str(t, "state") ?? "",
            Source = J.Str(t, "source") ?? "",
            Bytes = J.LongOrNull(t, "bytes"),
            FileName = J.Str(t, "fileName"),
            UploadedBytes = J.LongOrNull(t, "uploadedBytes"),
            ReasonCode = J.Str(t, "reasonCode"),
            Error = J.Str(t, "error"),
        };

        public static AudioTrackInfo? OneAudioTrack(JsonElement root)
        {
            var d = J.Data(root);
            return d.ValueKind == JsonValueKind.Object && d.TryGetProperty("track", out var t) && t.ValueKind == JsonValueKind.Object ? AudioTrack(t) : null;
        }

        public static string AddAudioBody(AudioTrackDraft draft) => CaptionJson.Write(w =>
        {
            w.WriteStartObject();
            w.WriteString("language", draft.Language);
            w.WriteString("label", draft.Label);
            w.WriteString("kind", draft.Kind);
            w.WriteBoolean("isDefault", draft.IsDefault);
            if (draft.OriginalLanguage != null) w.WriteString("originalLanguage", draft.OriginalLanguage);
            w.WriteStartObject("source");
            w.WriteString("type", "source_stream");
            w.WriteNumber("streamIndex", draft.StreamIndex);
            w.WriteEndObject();
            w.WriteEndObject();
        });

        public static List<VideoChapter> Chapters(JsonElement root)
        {
            // { chapters: { chapters: [...] } } or { result: { chapters: [...] } }
            foreach (var holder in new[] { root, J.Result(root) })
            {
                if (holder.ValueKind != JsonValueKind.Object || !holder.TryGetProperty("chapters", out var c)) continue;
                var list = c.ValueKind == JsonValueKind.Array ? c : c.ValueKind == JsonValueKind.Object && c.TryGetProperty("chapters", out var inner) && inner.ValueKind == JsonValueKind.Array ? inner : default;
                if (list.ValueKind != JsonValueKind.Array) continue;
                return list.EnumerateArray().Select(ch => new VideoChapter
                {
                    Id = J.Str(ch, "id") ?? Guid.NewGuid().ToString(),
                    StartTime = (int)Math.Round(J.Num(ch, "startTime")),
                    EndTime = (int)Math.Round(J.Num(ch, "endTime")),
                    Title = J.Str(ch, "title") ?? "",
                    TitleLocalized = ch.TryGetProperty("titleLocalized", out _) ? Localized(ch, "titleLocalized") : null,
                }).ToList();
            }

            return new List<VideoChapter>();
        }

        public static string ChaptersBody(IReadOnlyList<VideoChapter> chapters, string source) => CaptionJson.Write(w =>
        {
            w.WriteStartObject();
            w.WriteStartArray("chapters");
            foreach (var c in chapters)
            {
                w.WriteStartObject();
                w.WriteString("id", c.Id);
                w.WriteNumber("startTime", c.StartTime);
                w.WriteNumber("endTime", c.EndTime);
                w.WriteString("title", c.Title);
                if (c.TitleLocalized != null && c.TitleLocalized.Count > 0)
                {
                    w.WriteStartObject("titleLocalized");
                    foreach (var kv in c.TitleLocalized) w.WriteString(kv.Key, kv.Value);
                    w.WriteEndObject();
                }

                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteString("source", source);
            w.WriteEndObject();
        });

        public static ShareKitInfo ShareKit(JsonElement root)
        {
            var thumb = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("thumbnail", out var t) && t.ValueKind == JsonValueKind.Object ? t : default;
            return new ShareKitInfo
            {
                Available = J.Bool(root, "available"),
                Reason = J.Str(root, "reason"),
                Kind = J.Str(root, "kind"),
                Captions = Localized(root, "captions"),
                Links = Localized(root, "links"),
                ThumbnailUrl = thumb.ValueKind == JsonValueKind.Object ? J.Str(thumb, "url") : null,
                ThumbnailDownloadPath = thumb.ValueKind == JsonValueKind.Object ? J.Str(thumb, "downloadPath") : null,
            };
        }

        public static bool? ChannelDefaultDownloads(JsonElement root)
        {
            var r = J.Result(root);
            var channel = r.ValueKind == JsonValueKind.Object && r.TryGetProperty("channel", out var c) && c.ValueKind == JsonValueKind.Object ? c : r;
            if (channel.ValueKind != JsonValueKind.Object) return null;
            return !(channel.TryGetProperty("defaultAllowDownloads", out var d) && d.ValueKind == JsonValueKind.False);
        }
    }
}
