using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AlUmmahNow.CoreBridge.Studio
{
    /// <summary>Video counts per Studio status (<c>GET /api/channels/:id/content/summary</c>).</summary>
    public sealed class DashboardContentCounts
    {
        public int Published { get; set; }
        public int Scheduled { get; set; }
        public int Drafts { get; set; }
        public int Processing { get; set; }
        public int InReview { get; set; }
        public int NotApproved { get; set; }
        public int Failed { get; set; }

        public int Total => Published + Scheduled + Drafts + Processing + InReview + NotApproved + Failed;

        public int AttentionCount => Failed + Processing;

        public bool IsEmpty => Total == 0;

        public static DashboardContentCounts Read(JsonElement e)
        {
            var counts = e.ValueKind == JsonValueKind.Object && e.TryGetProperty("counts", out var c) && c.ValueKind == JsonValueKind.Object ? c : e;
            return new DashboardContentCounts
            {
                Published = (int)J.Long(counts, "published"),
                Scheduled = (int)J.Long(counts, "scheduled"),
                Drafts = (int)J.Long(counts, "drafts"),
                Processing = (int)J.Long(counts, "processing"),
                InReview = (int)J.Long(counts, "in_review"),
                NotApproved = (int)J.Long(counts, "not_approved"),
                Failed = (int)J.Long(counts, "failed"),
            };
        }
    }

    /// <summary>A video row shown on Studio → Dashboard (<c>GET /api/channels/:id/content</c>).</summary>
    public sealed class DashboardVideo
    {
        public string Id { get; set; } = "";
        public string Title { get; set; } = "";
        public IReadOnlyDictionary<string, string> TitleLocalized { get; set; } = new Dictionary<string, string>();
        public string? ThumbnailUrl { get; set; }

        /// <summary>Wire status: <c>published</c>, <c>scheduled</c>, <c>drafts</c>, <c>processing</c>, <c>in_review</c>, <c>not_approved</c>, <c>failed</c>.</summary>
        public string StudioStatus { get; set; } = "published";

        public long Views { get; set; }
        public long LikesCount { get; set; }
        public long CommentsCount { get; set; }
        public DateTimeOffset? DateCreated { get; set; }
        public DateTimeOffset? ScheduledPublishDate { get; set; }
        public bool IsDraft { get; set; }
        public bool IsPublic { get; set; }

        public string TitleFor(string language) => LocalizedTitle.Pick(Title, TitleLocalized, language);

        public static DashboardVideo Read(JsonElement v) => new DashboardVideo
        {
            Id = J.Str(v, "id") ?? "",
            Title = J.Str(v, "title") ?? "",
            TitleLocalized = ReadLocalized(v, "titleLocalized"),
            ThumbnailUrl = J.Str(v, "thumbnailUrl"),
            StudioStatus = J.Str(v, "studioStatus") ?? "published",
            Views = J.Long(v, "views"),
            LikesCount = J.Long(v, "likesCount"),
            CommentsCount = J.Long(v, "commentsCount"),
            DateCreated = ParseTime(v, "dateCreated"),
            ScheduledPublishDate = ParseTime(v, "scheduledPublishDate"),
            IsDraft = J.Bool(v, "isDraft"),
            IsPublic = J.Bool(v, "isPublic"),
        };

        internal static DateTimeOffset? ParseTime(JsonElement e, string name)
        {
            var raw = J.Str(e, name);
            return DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed) ? parsed : (DateTimeOffset?)null;
        }

        internal static Dictionary<string, string> ReadLocalized(JsonElement e, string name)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var o) && o.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in o.EnumerateObject())
                {
                    if (p.Value.ValueKind == JsonValueKind.String) map[p.Name] = p.Value.GetString() ?? "";
                }
            }

            return map;
        }
    }

    /// <summary>A comment preview shown on Studio → Dashboard (held for review or recent).</summary>
    public sealed class DashboardComment
    {
        public string Id { get; set; } = "";
        public string Kind { get; set; } = "video";
        public string TargetId { get; set; } = "";
        public string TargetTitle { get; set; } = "";
        public IReadOnlyDictionary<string, string> TargetTitleLocalized { get; set; } = new Dictionary<string, string>();
        public string TargetUrlPath { get; set; } = "";
        public string Text { get; set; } = "";
        public string AuthorName { get; set; } = "";
        public IReadOnlyDictionary<string, string> AuthorNameLocalized { get; set; } = new Dictionary<string, string>();
        public DateTimeOffset? CreatedAt { get; set; }

        public string TargetTitleFor(string language) => LocalizedTitle.Pick(TargetTitle, TargetTitleLocalized, language);

        public string AuthorFor(string language) => LocalizedTitle.Pick(AuthorName, AuthorNameLocalized, language);

        public static DashboardComment Read(JsonElement e)
        {
            var author = e.ValueKind == JsonValueKind.Object && e.TryGetProperty("author", out var a) && a.ValueKind == JsonValueKind.Object ? a : default;
            return new DashboardComment
            {
                Id = J.Str(e, "id") ?? "",
                Kind = J.Str(e, "kind") ?? "video",
                TargetId = J.Str(e, "targetId") ?? "",
                TargetTitle = J.Str(e, "targetTitle") ?? "",
                TargetTitleLocalized = DashboardVideo.ReadLocalized(e, "targetTitleLocalized"),
                TargetUrlPath = J.Str(e, "targetUrlPath") ?? "",
                Text = J.Str(e, "text") ?? "",
                AuthorName = J.Str(author, "displayName") ?? J.Str(e, "authorName") ?? "",
                AuthorNameLocalized = DashboardVideo.ReadLocalized(author, "displayNameLocalized"),
                CreatedAt = DashboardVideo.ParseTime(e, "createdAt"),
            };
        }
    }

    /// <summary>Comments held for review (<c>GET /api/channels/:id/comments?tab=held&amp;limit=3</c>).</summary>
    public sealed class DashboardHeldComments
    {
        public DashboardHeldComments(IReadOnlyList<DashboardComment> items, int total)
        {
            Items = items;
            Total = total;
        }

        public IReadOnlyList<DashboardComment> Items { get; }
        public int Total { get; }

        public static DashboardHeldComments Read(JsonElement root)
        {
            var items = J.Array(root, "items").Select(DashboardComment.Read).Where(c => c.Id.Length > 0).ToList();
            return new DashboardHeldComments(items, (int)J.Long(root, "total"));
        }
    }

    /// <summary>Recent comments card data (<c>GET /api/channels/:id/comments/summary</c>).</summary>
    public sealed class DashboardCommentSummary
    {
        public int Inbox { get; set; }
        public int Held { get; set; }
        public int Removed { get; set; }
        public IReadOnlyList<DashboardComment> Recent { get; set; } = Array.Empty<DashboardComment>();
        public bool Indexing { get; set; }

        public static DashboardCommentSummary Read(JsonElement root) => new DashboardCommentSummary
        {
            Inbox = (int)J.Long(root, "inbox"),
            Held = (int)J.Long(root, "held"),
            Removed = (int)J.Long(root, "removed"),
            Recent = J.Array(root, "recent").Select(DashboardComment.Read).Where(c => c.Id.Length > 0).ToList(),
            Indexing = J.Bool(root, "indexing"),
        };
    }

    /// <summary>Channel totals for one analytics window (<c>GET /api/analytics/channels/:id</c>).</summary>
    public sealed class DashboardChannelOverview
    {
        public long TotalViews { get; set; }
        public long TotalSubscribers { get; set; }
        public long RangeViews { get; set; }

        public static DashboardChannelOverview Read(JsonElement root)
        {
            var d = J.Data(root);
            var rangeViews = J.Array(d, "recentMetrics").Sum(m => J.Long(m, "views"));
            return new DashboardChannelOverview
            {
                TotalViews = J.Long(d, "totalViews"),
                TotalSubscribers = J.Long(d, "totalSubscribers"),
                RangeViews = rangeViews,
            };
        }
    }

    /// <summary>A calendar-day window (<c>dateFrom</c>, <c>dateTo</c>, <c>tz</c>) sent on analytics queries.</summary>
    public sealed class StudioDateWindow
    {
        public StudioDateWindow(string dateFrom, string dateTo, string timeZone)
        {
            DateFrom = dateFrom;
            DateTo = dateTo;
            TimeZone = timeZone;
        }

        public string DateFrom { get; }
        public string DateTo { get; }
        public string TimeZone { get; }

        /// <summary>Computes the current and previous N-day calendar windows in <paramref name="zone"/> (default local).</summary>
        public static (StudioDateWindow Current, StudioDateWindow Previous) LastDays(int days, DateTimeOffset now, TimeZoneInfo? zone = null)
        {
            var tz = zone ?? TimeZoneInfo.Local;
            var localDate = TimeZoneInfo.ConvertTime(now, tz).Date;
            var start = localDate.AddDays(-(days - 1));
            var prevEnd = start.AddDays(-1);
            var prevStart = start.AddDays(-days);
            var tzName = IanaId(tz);
            return (
                new StudioDateWindow(Day(start), Day(localDate), tzName),
                new StudioDateWindow(Day(prevStart), Day(prevEnd), tzName)
            );
        }

        public static string Day(DateTime date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        public static string IanaId(TimeZoneInfo zone)
        {
            if (zone == null) return "UTC";
            if (zone.Id.IndexOf('/') >= 0 || string.Equals(zone.Id, "UTC", StringComparison.OrdinalIgnoreCase)) return zone.Id;
            return "UTC";
        }
    }

    /// <summary>API routes used by Studio → Dashboard (web <c>StudioDashboard.tsx</c> and <c>RecentComments.tsx</c>).</summary>
    public interface IStudioDashboardApi
    {
        Task<DashboardContentCounts> GetContentCountsAsync(string channelId, CancellationToken cancellationToken = default);

        Task<IReadOnlyList<DashboardVideo>> ListContentAsync(string channelId, string status, int limit, string? sort = null, CancellationToken cancellationToken = default);

        Task<DashboardHeldComments> ListHeldCommentsAsync(string channelId, int limit, CancellationToken cancellationToken = default);

        Task<DashboardCommentSummary> GetCommentSummaryAsync(string channelId, CancellationToken cancellationToken = default);

        Task<DashboardChannelOverview> GetChannelOverviewAsync(string channelId, string dateFrom, string dateTo, string timeZone, CancellationToken cancellationToken = default);

        Task<double> GetVideoWatchTimeAsync(string channelId, string videoId, string dateFrom, string dateTo, string timeZone, CancellationToken cancellationToken = default);
    }

    /// <summary>Live HTTP client for Studio → Dashboard over <see cref="StudioHttpClient"/>.</summary>
    public sealed class StudioDashboardClient : IStudioDashboardApi
    {
        private readonly StudioHttpClient _http;

        public StudioDashboardClient(StudioHttpClient http) => _http = http;

        private static string Seg(string v) => StudioHttpClient.Segment(v);

        public async Task<DashboardContentCounts> GetContentCountsAsync(string channelId, CancellationToken cancellationToken = default)
        {
            using var doc = await _http.SendJsonAsync(HttpMethod.Get, "/api/channels/" + Seg(channelId) + "/content/summary", channelId, null, null, cancellationToken).ConfigureAwait(false);
            return DashboardContentCounts.Read(J.Result(doc.RootElement));
        }

        public async Task<IReadOnlyList<DashboardVideo>> ListContentAsync(string channelId, string status, int limit, string? sort = null, CancellationToken cancellationToken = default)
        {
            var query = new Dictionary<string, string>
            {
                ["status"] = status,
                ["limit"] = limit.ToString(CultureInfo.InvariantCulture),
            };
            if (!string.IsNullOrEmpty(sort)) query["sort"] = sort!;
            using var doc = await _http.SendJsonAsync(HttpMethod.Get, "/api/channels/" + Seg(channelId) + "/content", channelId, null, query, cancellationToken).ConfigureAwait(false);
            return J.Array(J.Result(doc.RootElement), "items").Select(DashboardVideo.Read).Where(v => v.Id.Length > 0).ToList();
        }

        public async Task<DashboardHeldComments> ListHeldCommentsAsync(string channelId, int limit, CancellationToken cancellationToken = default)
        {
            var query = new Dictionary<string, string>
            {
                ["tab"] = "held",
                ["limit"] = limit.ToString(CultureInfo.InvariantCulture),
            };
            using var doc = await _http.SendJsonAsync(HttpMethod.Get, "/api/channels/" + Seg(channelId) + "/comments", channelId, null, query, cancellationToken).ConfigureAwait(false);
            var root = doc.RootElement;
            var payload = root.TryGetProperty("result", out var r) && r.ValueKind == JsonValueKind.Object ? r : root;
            return DashboardHeldComments.Read(payload);
        }

        public async Task<DashboardCommentSummary> GetCommentSummaryAsync(string channelId, CancellationToken cancellationToken = default)
        {
            using var doc = await _http.SendJsonAsync(HttpMethod.Get, "/api/channels/" + Seg(channelId) + "/comments/summary", channelId, null, null, cancellationToken).ConfigureAwait(false);
            var root = doc.RootElement;
            var payload = root.TryGetProperty("result", out var r) && r.ValueKind == JsonValueKind.Object ? r : root;
            return DashboardCommentSummary.Read(payload);
        }

        public async Task<DashboardChannelOverview> GetChannelOverviewAsync(string channelId, string dateFrom, string dateTo, string timeZone, CancellationToken cancellationToken = default)
        {
            var query = new Dictionary<string, string>
            {
                ["dateFrom"] = dateFrom,
                ["dateTo"] = dateTo,
                ["tz"] = string.IsNullOrEmpty(timeZone) ? "UTC" : timeZone,
            };
            using var doc = await _http.SendJsonAsync(HttpMethod.Get, "/api/analytics/channels/" + Seg(channelId), channelId, null, query, cancellationToken).ConfigureAwait(false);
            return DashboardChannelOverview.Read(doc.RootElement);
        }

        public async Task<double> GetVideoWatchTimeAsync(string channelId, string videoId, string dateFrom, string dateTo, string timeZone, CancellationToken cancellationToken = default)
        {
            var query = new Dictionary<string, string>
            {
                ["dateFrom"] = dateFrom,
                ["dateTo"] = dateTo,
                ["tz"] = string.IsNullOrEmpty(timeZone) ? "UTC" : timeZone,
            };
            using var doc = await _http.SendJsonAsync(HttpMethod.Get, "/api/analytics/videos/" + Seg(videoId), channelId, null, query, cancellationToken).ConfigureAwait(false);
            var d = J.Data(doc.RootElement);
            var payload = d.TryGetProperty("result", out var res) && res.ValueKind == JsonValueKind.Object ? res : d;
            return J.Num(payload, "watchTime");
        }
    }
}
