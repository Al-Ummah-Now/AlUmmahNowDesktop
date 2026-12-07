using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace AlUmmahNow.CoreBridge.Studio
{
    /// <summary>
    /// Web Studio's bulk actions and row actions on videos: the bulk edit and its 24-hour undo (PATCH /api/videos/bulk,
    /// POST /api/videos/bulk/undo), bulk scheduling, replacing titles with caption suggestions, publish now, the
    /// schedule, processing again and the pre-publication review.
    /// </summary>
    public interface IStudioBulkApi
    {
        /// <summary>
        /// One batch (up to <see cref="StudioApiClient.BulkEditBatch"/>) of a bulk edit. Every batch of one edit carries the
        /// same <paramref name="operationId"/>, so a retried batch never applies twice and one undo covers the run.
        /// <paramref name="titles"/> holds each video's new title per language ("en", "ar").
        /// </summary>
        Task<IReadOnlyList<BulkEditOutcome>> BulkEditAsync(string channelId, IReadOnlyList<string> videoIds, string operationId, BulkEditChanges changes,
            IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? titles, CancellationToken cancellationToken = default);

        /// <summary>Puts back what the edit <paramref name="operationId"/> changed (within 24 hours).</summary>
        Task<IReadOnlyList<BulkEditOutcome>> UndoBulkEditAsync(string channelId, string operationId, IReadOnlyList<string> videoIds, CancellationToken cancellationToken = default);

        /// <summary>The first video at <paramref name="startAt"/>, then one every <paramref name="intervalMinutes"/>.</summary>
        Task<BulkSummary> BulkScheduleAsync(string channelId, IReadOnlyList<string> videoIds, DateTimeOffset startAt, int intervalMinutes, string timeZone, CancellationToken cancellationToken = default);

        /// <summary>Caption title suggestions for up to <see cref="StudioApiClient.CaptionTitlePreviewBatch"/> videos.</summary>
        Task<IReadOnlyList<CaptionTitlePreview>> PreviewCaptionTitlesAsync(string channelId, IReadOnlyList<string> videoIds, CancellationToken cancellationToken = default);

        Task<CaptionTitleJob> ApplyCaptionTitlesAsync(string channelId, string operationId, IReadOnlyList<CaptionTitleChoice> items, CancellationToken cancellationToken = default);

        Task<CaptionTitleJob> CaptionTitleJobAsync(string channelId, string jobId, CancellationToken cancellationToken = default);

        Task<CaptionTitleJob> RetryCaptionTitlesAsync(string channelId, string jobId, string operationId, CancellationToken cancellationToken = default);

        /// <summary>Puts one video's previous title back. Throws with code <c>title_changed</c> when it changed since.</summary>
        Task UndoCaptionTitleAsync(string channelId, string jobId, string videoId, CancellationToken cancellationToken = default);

        Task PublishNowAsync(string channelId, string videoId, CancellationToken cancellationToken = default);

        Task CancelScheduleAsync(string channelId, string videoId, CancellationToken cancellationToken = default);

        /// <summary>Moves a scheduled video to a new time (PATCH /api/videos/{id}/schedule).</summary>
        Task RescheduleAsync(string channelId, string videoId, DateTimeOffset at, string timeZone, CancellationToken cancellationToken = default);

        /// <summary>One video processed again from its stored original, or (no <paramref name="videoId"/>) one page of every failed video.</summary>
        Task<ReprocessPage> ReprocessAsync(string channelId, string? videoId, string? cursor, CancellationToken cancellationToken = default);

        /// <summary>Not approved: the one appeal, read by a different reviewer.</summary>
        Task AppealReviewAsync(string channelId, string videoId, string message, CancellationToken cancellationToken = default);

        /// <summary>Not approved: checked again after editing.</summary>
        Task ResubmitReviewAsync(string channelId, string videoId, CancellationToken cancellationToken = default);
    }

    /// <summary>"append", "prepend" or "replace" one language's description.</summary>
    public sealed class DescriptionEdit
    {
        public DescriptionEdit(string mode, string text)
        {
            Mode = mode;
            Text = text;
        }

        public string Mode { get; }
        public string Text { get; }
    }

    /// <summary>What a bulk edit changes on every video; null (or empty) leaves a field as it is.</summary>
    public sealed class BulkEditChanges
    {
        /// <summary>"public", "unlisted" or "private".</summary>
        public string? Visibility { get; set; }

        /// <summary>A category slug; "" removes it.</summary>
        public string? Category { get; set; }

        public IReadOnlyList<string>? AddTags { get; set; }
        public IReadOnlyList<string>? RemoveTags { get; set; }

        /// <summary>The whole tag list (never with add or remove).</summary>
        public IReadOnlyList<string>? ReplaceTags { get; set; }

        public string? Language { get; set; }

        /// <summary>"on", "held" or "off".</summary>
        public string? CommentSettings { get; set; }

        /// <summary>Per language ("en", "ar").</summary>
        public IReadOnlyDictionary<string, DescriptionEdit>? Description { get; set; }

        public IReadOnlyList<string>? AddPlaylists { get; set; }
        public IReadOnlyList<string>? RemovePlaylists { get; set; }

        public bool IsEmpty => Visibility == null && Category == null && AddTags == null && RemoveTags == null && ReplaceTags == null
            && Language == null && CommentSettings == null && Description == null && AddPlaylists == null && RemovePlaylists == null;
    }

    /// <summary>One video's result in a bulk edit or its undo.</summary>
    public sealed class BulkEditOutcome
    {
        public BulkEditOutcome(string videoId, bool success, string? code = null, bool changed = false, bool replayed = false)
        {
            VideoId = videoId;
            Success = success;
            Code = code;
            Changed = changed;
            Replayed = replayed;
        }

        public string VideoId { get; }
        public bool Success { get; }

        /// <summary>The server's reason: not_found, forbidden, scheduled, too_many_tags, title_empty, changed_since, terms_required, …</summary>
        public string? Code { get; }

        public bool Changed { get; }

        /// <summary>Already applied by an earlier request with this operation id.</summary>
        public bool Replayed { get; }
    }

    public sealed class BulkSummary
    {
        public BulkSummary(int total, int succeeded, int failed)
        {
            Total = total;
            Succeeded = succeeded;
            Failed = failed;
        }

        public int Total { get; }
        public int Succeeded { get; }
        public int Failed { get; }
    }

    public enum CaptionTitlePreviewStatus { Ready, NoSuggestion, Unavailable, Failed }

    /// <summary>A video's current and suggested titles ("en", "ar"), as the server last reviewed them.</summary>
    public sealed class CaptionTitlePreview
    {
        public string VideoId { get; set; } = "";
        public CaptionTitlePreviewStatus Status { get; set; }
        public IReadOnlyDictionary<string, string> Current { get; set; } = new Dictionary<string, string>();
        public IReadOnlyDictionary<string, string> Suggestion { get; set; } = new Dictionary<string, string>();

        /// <summary>The creator chose its title by hand: replacing it is opt-in.</summary>
        public bool HandSet { get; set; }

        /// <summary>The review digest the apply sends back, so a title that changed since is not overwritten.</summary>
        public string? Review { get; set; }
    }

    /// <summary>One video in a confirmed replacement: reviewed (with its digest) or sent to be skipped.</summary>
    public sealed class CaptionTitleChoice
    {
        public CaptionTitleChoice(string videoId, string? review = null, bool overwrite = false)
        {
            VideoId = videoId;
            Review = review;
            Overwrite = overwrite;
        }

        public string VideoId { get; }
        public string? Review { get; }
        public bool Overwrite { get; }
    }

    public sealed class CaptionTitleJobItem
    {
        public CaptionTitleJobItem(string videoId, string status)
        {
            VideoId = videoId;
            Status = status;
        }

        public string VideoId { get; }

        /// <summary>"replaced", "no_suggestion", "changed", "unavailable" or "failed".</summary>
        public string Status { get; }
    }

    public sealed class CaptionTitleJob
    {
        public string Id { get; set; } = "";

        /// <summary>"queued", "running", "retrying", "failed", "succeeded" or "cancelled".</summary>
        public string Status { get; set; } = "queued";

        public int Total { get; set; }
        public IReadOnlyList<CaptionTitleJobItem> Items { get; set; } = Array.Empty<CaptionTitleJobItem>();

        public bool IsRunning => Status == "queued" || Status == "running" || Status == "retrying";
    }

    public sealed class ReprocessPage
    {
        public ReprocessPage(IReadOnlyList<KeyValuePair<string, string>> results, string? cursor)
        {
            Results = results;
            Cursor = cursor;
        }

        /// <summary>Video id and outcome: queued, cooldown, team_review, upload_again, skipped or unavailable.</summary>
        public IReadOnlyList<KeyValuePair<string, string>> Results { get; }

        public string? Cursor { get; }
    }
}
