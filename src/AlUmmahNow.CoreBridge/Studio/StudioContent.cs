using System;
using System.Collections.Generic;

namespace AlUmmahNow.CoreBridge.Studio
{
    /// <summary>
    /// A video's place in Studio's Videos list, as api-videos derives it (studioStatus), in the order web Studio shows
    /// its status pills. Recently deleted is a separate list (<see cref="IStudioApi.ListDeletedAsync"/>).
    /// </summary>
    public enum StudioContentStatus { Published, Scheduled, Drafts, Processing, InReview, NotApproved, Failed }

    public enum StudioTypeFilter { All, Videos, Shorts }

    /// <summary>Length: short is under <see cref="StudioContent.MediumMinutes"/>, long over <see cref="StudioContent.LongMinutes"/>.</summary>
    public enum StudioDurationFilter { All, Short, Medium, Long }

    public enum StudioSort { Newest, Oldest, Views, Title }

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
            _ => "published",
        };

        public static StudioContentStatus? Parse(string? wire)
        {
            foreach (var s in Statuses)
            {
                if (string.Equals(Wire(s), wire, StringComparison.Ordinal)) return s;
            }

            return null;
        }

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

        /// <summary>The previous page's cursor (an offset), or null for the first page.</summary>
        public string? Cursor { get; set; }

        public int Limit { get; set; } = StudioContent.PageSize;
    }
}
