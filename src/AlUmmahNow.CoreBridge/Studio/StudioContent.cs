using System;
using System.Collections.Generic;

namespace AlUmmahNow.CoreBridge.Studio
{
    /// <summary>
    /// A video's place in Studio's Videos list, as api-videos derives it (studioStatus), in the order web Studio shows
    /// its statuses. <see cref="NeedsAttention"/> and <see cref="All"/> are not video statuses but lists of their own:
    /// every video with a problem the creator can act on, and every video that is not deleted, whatever its status
    /// (api-videos needs_attention and all; never a video's <c>studioStatus</c>). Recently deleted is a separate list
    /// (<see cref="IStudioApi.ListDeletedAsync"/>).
    /// </summary>
    public enum StudioContentStatus { Published, Scheduled, Drafts, Processing, InReview, NotApproved, Failed, NeedsAttention, All }

    public enum StudioTypeFilter { All, Videos, Shorts }

    /// <summary>Length: short is under <see cref="StudioContent.MediumMinutes"/>, long over <see cref="StudioContent.LongMinutes"/>.</summary>
    public enum StudioDurationFilter { All, Short, Medium, Long }

    public enum StudioSort { Newest, Oldest, Views, Title }

    /// <summary>"Uploaded": within the last 7, 30 or 90 days or the last year (api-videos UPLOADED_WITHIN_DAYS).</summary>
    public enum StudioUploadedFilter { All, Last7Days, Last30Days, Last90Days, LastYear }

    public static class StudioContent
    {
        /// <summary>The duration filter's bounds in minutes, as the API and web Studio use them.</summary>
        public const int MediumMinutes = 4;

        public const int LongMinutes = 20;

        /// <summary>The page size web Studio asks for.</summary>
        public const int PageSize = 30;

        public static readonly IReadOnlyList<StudioContentStatus> Statuses = new[]
        {
            StudioContentStatus.Published, StudioContentStatus.Scheduled, StudioContentStatus.Drafts, StudioContentStatus.Processing,
            StudioContentStatus.InReview, StudioContentStatus.NotApproved, StudioContentStatus.Failed,
        };

        /// <summary>The API's name for <paramref name="status"/> ("in_review"), also the end of its i18n keys.</summary>
        public static string Wire(StudioContentStatus status) => status switch
        {
            StudioContentStatus.Scheduled => "scheduled",
            StudioContentStatus.Drafts => "drafts",
            StudioContentStatus.Processing => "processing",
            StudioContentStatus.InReview => "in_review",
            StudioContentStatus.NotApproved => "not_approved",
            StudioContentStatus.Failed => "failed",
            StudioContentStatus.NeedsAttention => NeedsAttentionWire,
            StudioContentStatus.All => AllWire,
            _ => "published",
        };

        /// <summary>The list (and count) of every video that needs attention: a <c>status</c> value, never a video's own.</summary>
        public const string NeedsAttentionWire = "needs_attention";

        /// <summary>The list (and count) of every video that is not deleted, whatever its status: the owner's default view.</summary>
        public const string AllWire = "all";

        /// <summary>The summary's count of videos with an open duplicate group (any status), from the same server release.</summary>
        public const string DuplicatesWire = "duplicates";

        public static StudioContentStatus? Parse(string? wire)
        {
            foreach (var s in Statuses)
            {
                if (string.Equals(Wire(s), wire, StringComparison.Ordinal)) return s;
            }

            return string.Equals(wire, NeedsAttentionWire, StringComparison.Ordinal) ? StudioContentStatus.NeedsAttention
                : string.Equals(wire, AllWire, StringComparison.Ordinal) ? StudioContentStatus.All
                : (StudioContentStatus?)null;
        }

        /// <summary>A list that is not a video's own status (Needs attention, All).</summary>
        public static bool IsView(StudioContentStatus status) => status == StudioContentStatus.NeedsAttention || status == StudioContentStatus.All;

        /// <summary>The API's <c>uploaded</c> value ("7d"), or null for All (left out, as web leaves it out).</summary>
        public static string? Wire(StudioUploadedFilter uploaded) => uploaded switch
        {
            StudioUploadedFilter.Last7Days => "7d",
            StudioUploadedFilter.Last30Days => "30d",
            StudioUploadedFilter.Last90Days => "90d",
            StudioUploadedFilter.LastYear => "365d",
            _ => null,
        };

        public static string Wire(StudioSort sort) => sort switch
        {
            StudioSort.Oldest => "oldest",
            StudioSort.Views => "views",
            StudioSort.Title => "title",
            _ => "newest",
        };
    }

    /// <summary>One page of GET /api/channels/{id}/content: one status, with web Studio's filters.</summary>
    public sealed class StudioContentQuery
    {
        public string ChannelId { get; set; } = "";
        public StudioContentStatus Status { get; set; }
        public string? Text { get; set; }
        public StudioVisibilityFilter Visibility { get; set; }
        public StudioTypeFilter Type { get; set; }
        public StudioDurationFilter Duration { get; set; }

        /// <summary>A category key (StudioCatalog.Categories), or null for any.</summary>
        public string? Category { get; set; }

        /// <summary>A language code (StudioCatalog.Languages), or null for any.</summary>
        public string? Language { get; set; }

        public StudioSort Sort { get; set; }

        /// <summary>Only videos with a caption title suggestion waiting (web's hasTitleSuggestion).</summary>
        public bool HasTitleSuggestion { get; set; }

        public StudioUploadedFilter Uploaded { get; set; }

        /// <summary>Only videos with an open duplicate group in the channel (web's duplicates=true).</summary>
        public bool HasDuplicates { get; set; }

        /// <summary>The previous page's cursor (an offset), or null for the first page.</summary>
        public string? Cursor { get; set; }

        public int Limit { get; set; } = StudioContent.PageSize;
    }
}
