using System;
using System.Collections.Generic;
using System.Linq;

namespace AlUmmahNow.CoreBridge.PlaylistSuggest
{
    /// <summary>A numbered series («الدرس ١ … ١٢») or a group of videos sharing a topic or tag (wiki AUN-PLAYLIST-SUGGEST D2, D5).</summary>
    public enum PlaylistSuggestionKind { Series, Topic, Unknown }

    /// <summary>The list's filter: open suggestions, or the ones set aside with Not now (D10).</summary>
    public enum PlaylistSuggestionStatus { Open, Dismissed }

    public enum PlaylistSuggestVisibility { Public, Unlisted, Private, Unknown }

    public enum SuggestedVideoReason { NextInSeries, MissingInSeries, Related, Unknown }

    public enum PlaylistSuggestJobStatus { Queued, Running, Retrying, Succeeded, Failed, Cancelled, Unknown }

    /// <summary>A video's id, titles, thumbnail and length (VideoPreview).</summary>
    public class PlaylistSuggestVideoPreview
    {
        public string Id { get; set; } = "";
        public string Title { get; set; } = "";
        public string? TitleEn { get; set; }
        public string? TitleAr { get; set; }
        public string? ThumbnailUrl { get; set; }
        public double? DurationSeconds { get; set; }

        /// <summary>The creator's title in <paramref name="language"/> when they wrote one, else the stored title.</summary>
        public string TitleFor(string language) => PlaylistSuggestText.Pick(Title, TitleEn, TitleAr, language);
    }

    public sealed class PlaylistSuggestMemberPlaylist
    {
        public string Id { get; set; } = "";
        public string Title { get; set; } = "";
    }

    /// <summary>One video of a suggestion, with its series number and badges (D9).</summary>
    public sealed class PlaylistSuggestionMember : PlaylistSuggestVideoPreview
    {
        public long? Number { get; set; }
        public bool IsShort { get; set; }
        public PlaylistSuggestVisibility Visibility { get; set; } = PlaylistSuggestVisibility.Public;
        public bool IsDraft { get; set; }
        public DateTimeOffset? ScheduledPublishAt { get; set; }
        public IReadOnlyList<PlaylistSuggestMemberPlaylist> Playlists { get; set; } = Array.Empty<PlaylistSuggestMemberPlaylist>();
    }

    public sealed class PlaylistSuggestionNumbers
    {
        public long First { get; set; }
        public long Last { get; set; }
    }

    /// <summary>A card in the list (SuggestionSummary).</summary>
    public class PlaylistSuggestionSummary
    {
        public string Id { get; set; } = "";
        public string Revision { get; set; } = "";
        public PlaylistSuggestionKind Kind { get; set; }
        public string Title { get; set; } = "";
        public string? TitleEn { get; set; }
        public string? TitleAr { get; set; }
        public int MemberCount { get; set; }
        public PlaylistSuggestionNumbers? Numbers { get; set; }
        public IReadOnlyList<PlaylistSuggestVideoPreview> Previews { get; set; } = Array.Empty<PlaylistSuggestVideoPreview>();
        public bool Dismissed { get; set; }

        public string TitleFor(string language) => PlaylistSuggestText.Pick(Title, TitleEn, TitleAr, language);

        /// <summary>The other language's title, for its own isolated line under the card's title; null when there is none or it is the same.</summary>
        public string? OtherTitleFor(string language)
        {
            var other = language == "ar" ? TitleEn : TitleAr;
            if (string.IsNullOrWhiteSpace(other)) return null;
            return string.Equals(other!.Trim(), TitleFor(language).Trim(), StringComparison.Ordinal) ? null : other;
        }
    }

    /// <summary>A suggestion opened for review: its ordered members (at most 1,000) and how many more there are.</summary>
    public sealed class PlaylistSuggestion : PlaylistSuggestionSummary
    {
        public IReadOnlyList<PlaylistSuggestionMember> Members { get; set; } = Array.Empty<PlaylistSuggestionMember>();
        public int MoreCount { get; set; }
    }

    public sealed class PlaylistSuggestJobError
    {
        public string Code { get; set; } = "";
        public string Message { get; set; } = "";
    }

    /// <summary>A Find suggestions scan (SuggestJob).</summary>
    public sealed class PlaylistSuggestJob
    {
        public string Id { get; set; } = "";
        public PlaylistSuggestJobStatus Status { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public DateTimeOffset? FinishedAt { get; set; }
        public int Processed { get; set; }
        public PlaylistSuggestJobError? Error { get; set; }

        public bool IsActive => Status is PlaylistSuggestJobStatus.Queued or PlaylistSuggestJobStatus.Running or PlaylistSuggestJobStatus.Retrying;
        public bool IsFailed => Status is PlaylistSuggestJobStatus.Failed or PlaylistSuggestJobStatus.Cancelled;
    }

    public sealed class PlaylistSuggestionsPage
    {
        public IReadOnlyList<PlaylistSuggestionSummary> Items { get; set; } = Array.Empty<PlaylistSuggestionSummary>();
        public string? NextCursor { get; set; }
        public DateTimeOffset? LastScannedAt { get; set; }
        public PlaylistSuggestJob? ActiveJob { get; set; }
    }

    /// <summary>A row of the picker's Suggested list (D14).</summary>
    public sealed class SuggestedVideo
    {
        public PlaylistSuggestionMember Video { get; set; } = new PlaylistSuggestionMember();
        public SuggestedVideoReason Reason { get; set; }
        public long? Number { get; set; }
    }

    /// <summary>An error from a playlist-suggestions route, with the API's code (<c>feature_off</c>, <c>stale_revision</c>, …).</summary>
    public sealed class PlaylistSuggestApiException : Exception
    {
        public PlaylistSuggestApiException(string message, int? status = null, string? code = null, bool isNetwork = false, Exception? inner = null)
            : base(message, inner)
        {
            Status = status;
            Code = code;
            IsNetwork = isNetwork;
        }

        public int? Status { get; }
        public string? Code { get; }
        public bool IsNetwork { get; }

        public bool IsFeatureOff => string.Equals(Code, "feature_off", StringComparison.Ordinal);
        public bool IsStaleRevision => string.Equals(Code, "stale_revision", StringComparison.Ordinal);
    }

    public static class PlaylistSuggestText
    {
        /// <summary>The title in the page's language when the creator wrote one, else the stored one (D16: user text keeps its language).</summary>
        public static string Pick(string title, string? titleEn, string? titleAr, string language)
        {
            var localized = language == "ar" ? titleAr : titleEn;
            return string.IsNullOrWhiteSpace(localized) ? title : localized!;
        }

        /// <summary>The draft names (D12): English prefilled from the English title, or the stored title when the suggestion has no Arabic one.</summary>
        public static (string En, string Ar) DraftNames(PlaylistSuggestionSummary s)
        {
            var en = s.TitleEn ?? (string.IsNullOrWhiteSpace(s.TitleAr) ? s.Title : "");
            return (en ?? "", s.TitleAr ?? "");
        }

        /// <summary>The seed the picker's Suggested row sends: the newest <see cref="SeedMax"/> picked ids.</summary>
        public static IReadOnlyList<string> Seed(IEnumerable<string> picked)
        {
            var all = picked.ToList();
            return all.Skip(Math.Max(0, all.Count - SeedMax)).ToList();
        }

        public const int SeedMax = 50;
        public const int SuggestedVideosLimit = 12;
        public const int PageSize = 25;
        public const int BannerLimit = 50;
    }
}
