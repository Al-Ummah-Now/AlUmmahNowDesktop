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
    /// <summary>Date range presets matching web Studio (<c>RANGE_PRESETS</c>).</summary>
    public enum AnalyticsRangePreset
    {
        Days7,
        Days28,
        Days90,
        Days365,
        AllTime,
    }

    /// <summary>Sort keys for Top content (<c>GET /api/channels/:id/analytics/top-content</c>).</summary>
    public enum TopContentSort
    {
        Views,
        WatchTime,
        AvgViewDuration,
    }

    /// <summary>Calendar-day range sent on analytics requests (<c>dateFrom</c>, <c>dateTo</c>, <c>tz</c>).</summary>
    public sealed class AnalyticsDateWindow
    {
        public AnalyticsDateWindow(string dateFrom, string dateTo, string timeZone)
        {
            DateFrom = dateFrom;
            DateTo = dateTo;
            TimeZone = timeZone;
        }

        public string DateFrom { get; }
        public string DateTo { get; }
        public string TimeZone { get; }

        public DateTimeOffset FromUtc =>
            DateTime.TryParseExact(DateFrom, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var d)
                ? new DateTimeOffset(DateTime.SpecifyKind(d, DateTimeKind.Utc))
                : DateTimeOffset.UtcNow;

        public DateTimeOffset ToUtc =>
            DateTime.TryParseExact(DateTo, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var d)
                ? new DateTimeOffset(DateTime.SpecifyKind(d, DateTimeKind.Utc))
                : DateTimeOffset.UtcNow;

        /// <summary>Computes the current and previous comparison windows in <paramref name="zone"/>, matching web <c>rangeDates</c>.</summary>
        public static (AnalyticsDateWindow Current, AnalyticsDateWindow? Previous) ForPreset(
            AnalyticsRangePreset preset,
            DateTimeOffset now,
            DateTimeOffset? createdAt = null,
            TimeZoneInfo? zone = null)
        {
            var tz = zone ?? TimeZoneInfo.Local;
            var today = TimeZoneInfo.ConvertTime(now, tz).Date;
            var tzId = IanaId(tz);

            if (preset == AnalyticsRangePreset.AllTime)
            {
                var fromDate = createdAt.HasValue
                    ? TimeZoneInfo.ConvertTime(createdAt.Value, tz).Date
                    : today.AddDays(-364);
                if (fromDate > today) fromDate = today;
                return (new AnalyticsDateWindow(Day(fromDate), Day(today), tzId), null);
            }

            var days = DaysFor(preset);
            var start = today.AddDays(-(days - 1));
            var prevStart = start.AddDays(-days);
            var prevEnd = start.AddDays(-1);
            return (
                new AnalyticsDateWindow(Day(start), Day(today), tzId),
                new AnalyticsDateWindow(Day(prevStart), Day(prevEnd), tzId)
            );
        }

        public static int DaysFor(AnalyticsRangePreset preset) => preset switch
        {
            AnalyticsRangePreset.Days7 => 7,
            AnalyticsRangePreset.Days28 => 28,
            AnalyticsRangePreset.Days90 => 90,
            AnalyticsRangePreset.Days365 => 365,
            _ => 365,
        };

        public static string Day(DateTime date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        public static string IanaId(TimeZoneInfo? zone)
        {
            if (zone == null) return "UTC";
            if (zone.Id.IndexOf('/') >= 0 || string.Equals(zone.Id, "UTC", StringComparison.OrdinalIgnoreCase)) return zone.Id;
            return "UTC";
        }
    }

    public sealed class TrafficExternalHost
    {
        public TrafficExternalHost(string host, long views)
        {
            Host = host;
            Views = views;
        }

        public string Host { get; }
        public long Views { get; }
    }

    public sealed class TrafficBreakdownRow
    {
        public TrafficBreakdownRow(string key, long views, double share)
        {
            Key = key;
            Views = views;
            Share = share;
        }

        public string Key { get; }
        public long Views { get; }
        public double Share { get; }
    }

    /// <summary>Traffic sources and viewer origins (<c>traffic</c> on channel and video analytics).</summary>
    public sealed class TrafficData
    {
        public const string OtherOrigin = "other";

        public static readonly TrafficData Empty = new TrafficData();

        public long TotalViews { get; set; }
        public IReadOnlyDictionary<string, long> Sources { get; set; } = new Dictionary<string, long>();
        public IReadOnlyList<TrafficExternalHost> ExternalHosts { get; set; } = Array.Empty<TrafficExternalHost>();
        public IReadOnlyDictionary<string, long> Surfaces { get; set; } = new Dictionary<string, long>();
        public IReadOnlyDictionary<string, long> Devices { get; set; } = new Dictionary<string, long>();
        public IReadOnlyDictionary<string, long> Countries { get; set; } = new Dictionary<string, long>();
        public IReadOnlyDictionary<string, long> Campaigns { get; set; } = new Dictionary<string, long>();

        /// <summary>Sources ranked by views descending, with "unknown" ("Not shared") always last.</summary>
        public IReadOnlyList<TrafficBreakdownRow> TrafficRows()
        {
            if (TotalViews <= 0 || Sources.Count == 0) return Array.Empty<TrafficBreakdownRow>();
            return Sources
                .Where(kv => kv.Value > 0)
                .OrderBy(kv => string.Equals(kv.Key, "unknown", StringComparison.Ordinal) ? 1 : 0)
                .ThenByDescending(kv => kv.Value)
                .ThenBy(kv => kv.Key, StringComparer.Ordinal)
                .Select(kv => new TrafficBreakdownRow(kv.Key, kv.Value, Math.Round((kv.Value / (double)TotalViews) * 1000.0) / 1000.0))
                .ToList();
        }

        /// <summary>Origin breakdown ranked by views descending, folding items beyond <paramref name="limit"/> into "other" last.</summary>
        public IReadOnlyList<TrafficBreakdownRow> OriginRows(IReadOnlyDictionary<string, long>? counts, int? limit = null)
        {
            if (counts == null || counts.Count == 0 || TotalViews <= 0) return Array.Empty<TrafficBreakdownRow>();
            var named = counts
                .Where(kv => !string.Equals(kv.Key, OtherOrigin, StringComparison.Ordinal) && kv.Value > 0)
                .OrderByDescending(kv => kv.Value)
                .ThenBy(kv => kv.Key, StringComparer.Ordinal)
                .ToList();
            var kept = limit.HasValue ? named.Take(limit.Value).ToList() : named;
            long rest = (limit.HasValue ? named.Skip(limit.Value).Sum(kv => kv.Value) : 0)
                + (counts.TryGetValue(OtherOrigin, out var other) && other > 0 ? other : 0);

            var rows = kept.Select(kv => new TrafficBreakdownRow(kv.Key, kv.Value, Math.Round((kv.Value / (double)TotalViews) * 1000.0) / 1000.0)).ToList();
            if (rest > 0)
                rows.Add(new TrafficBreakdownRow(OtherOrigin, rest, Math.Round((rest / (double)TotalViews) * 1000.0) / 1000.0));
            return rows;
        }

        public static TrafficData Read(JsonElement parent)
        {
            if (parent.ValueKind != JsonValueKind.Object || !parent.TryGetProperty("traffic", out var t) || t.ValueKind != JsonValueKind.Object)
                return Empty;

            return new TrafficData
            {
                TotalViews = J.Long(t, "totalViews"),
                Sources = ReadMap(t, "sources"),
                ExternalHosts = J.Array(t, "externalHosts")
                    .Select(h => new TrafficExternalHost(J.Str(h, "host") ?? "", J.Long(h, "views")))
                    .Where(h => h.Host.Length > 0 && h.Views > 0)
                    .ToList(),
                Surfaces = ReadMap(t, "surfaces"),
                Devices = ReadMap(t, "devices"),
                Countries = ReadMap(t, "countries"),
                Campaigns = ReadMap(t, "campaigns"),
            };
        }

        private static Dictionary<string, long> ReadMap(JsonElement parent, string name)
        {
            var map = new Dictionary<string, long>(StringComparer.Ordinal);
            if (parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var o) && o.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in o.EnumerateObject())
                {
                    if (p.Value.ValueKind == JsonValueKind.Number) map[p.Name] = (long)Math.Round(p.Value.GetDouble());
                }
            }

            return map;
        }
    }

    /// <summary>Full channel analytics payload (<c>GET /api/analytics/channels/:id</c>).</summary>
    public sealed class StudioChannelAnalyticsData
    {
        public long TotalViews { get; set; }
        public long TotalSubscribers { get; set; }

        /// <summary>The channel's videos, whatever their visibility.</summary>
        public long TotalVideos { get; set; }
        public IReadOnlyList<DailyMetric> Daily { get; set; } = Array.Empty<DailyMetric>();
        public TrafficData Traffic { get; set; } = TrafficData.Empty;
        public DateTimeOffset? TotalsUpdatedAt { get; set; }

        public static StudioChannelAnalyticsData Read(JsonElement root)
        {
            var d = J.Data(root);
            var payload = d.TryGetProperty("result", out var res) && res.ValueKind == JsonValueKind.Object ? res : d;
            var daily = J.Array(payload, "recentMetrics")
                .Select(DailyMetric.Read)
                .Where(m => m != null)
                .Select(m => m!)
                .OrderBy(m => m.Day)
                .ToList();
            return new StudioChannelAnalyticsData
            {
                TotalViews = J.Long(payload, "totalViews"),
                TotalSubscribers = J.Long(payload, "totalSubscribers"),
                TotalVideos = J.Long(payload, "totalVideos"),
                Daily = daily,
                Traffic = TrafficData.Read(payload),
                TotalsUpdatedAt = ParseTimestamp(payload, "totalsUpdatedAt"),
            };
        }

        internal static DateTimeOffset? ParseTimestamp(JsonElement e, string name)
        {
            var raw = J.Str(e, name);
            return DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dt) ? dt : (DateTimeOffset?)null;
        }
    }

    /// <summary>One row of <c>GET /api/channels/:id/analytics/top-content</c>.</summary>
    public sealed class TopContentItem
    {
        public string VideoId { get; set; } = "";
        public string Title { get; set; } = "";
        public IReadOnlyDictionary<string, string> TitleLocalized { get; set; } = new Dictionary<string, string>();
        public string? ThumbnailUrl { get; set; }
        public bool IsPublic { get; set; } = true;
        public long Views { get; set; }
        public double WatchTimeSeconds { get; set; }
        public double AvgViewDurationSeconds { get; set; }

        public string TitleFor(string language) => LocalizedTitle.Pick(Title, TitleLocalized, language);

        public static TopContentItem Read(JsonElement e)
        {
            var localized = new Dictionary<string, string>(StringComparer.Ordinal);
            if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty("titleLocalized", out var tl) && tl.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in tl.EnumerateObject())
                {
                    if (p.Value.ValueKind == JsonValueKind.String) localized[p.Name] = p.Value.GetString() ?? "";
                }
            }

            return new TopContentItem
            {
                VideoId = J.Str(e, "videoId") ?? "",
                Title = J.Str(e, "title") ?? "",
                TitleLocalized = localized,
                ThumbnailUrl = J.Str(e, "thumbnailUrl"),
                IsPublic = !e.TryGetProperty("isPublic", out var pub) || pub.ValueKind != JsonValueKind.False,
                Views = J.Long(e, "views"),
                WatchTimeSeconds = J.Num(e, "watchTime"),
                AvgViewDurationSeconds = J.Num(e, "avgViewDuration"),
            };
        }
    }

    public sealed class TopContentPage
    {
        public TopContentPage(IReadOnlyList<TopContentItem> items, string? cursor)
        {
            Items = items;
            Cursor = cursor;
        }

        public IReadOnlyList<TopContentItem> Items { get; }
        public string? Cursor { get; }

        public static TopContentPage Read(JsonElement root)
        {
            var payload = J.Result(root);
            var items = J.Array(payload, "items").Select(TopContentItem.Read).Where(x => x.VideoId.Length > 0).ToList();
            return new TopContentPage(items, J.Str(payload, "cursor"));
        }
    }

    /// <summary>Full per-video analytics payload (<c>GET /api/analytics/videos/:id</c>).</summary>
    public sealed class StudioVideoAnalyticsData
    {
        public string VideoId { get; set; } = "";
        public string Title { get; set; } = "";
        public long Views { get; set; }
        public long Likes { get; set; }
        public long Comments { get; set; }
        public double WatchTimeSeconds { get; set; }
        public double AvgViewDurationSeconds { get; set; }
        public long? RangeViews { get; set; }
        public long? RangeLikes { get; set; }
        public long? RangeComments { get; set; }
        public IReadOnlyList<DailyMetric> Daily { get; set; } = Array.Empty<DailyMetric>();
        public TrafficData Traffic { get; set; } = TrafficData.Empty;
        public DateTimeOffset? TotalsUpdatedAt { get; set; }

        public long PeriodViews => RangeViews ?? Views;
        public long PeriodLikes => RangeLikes ?? Likes;
        public long PeriodComments => RangeComments ?? Comments;

        public static StudioVideoAnalyticsData Read(JsonElement root, string fallbackVideoId = "")
        {
            var d = J.Data(root);
            var payload = d.TryGetProperty("result", out var res) && res.ValueKind == JsonValueKind.Object ? res : d;
            return new StudioVideoAnalyticsData
            {
                VideoId = J.Str(payload, "videoId") ?? fallbackVideoId,
                Title = J.Str(payload, "title") ?? "",
                Views = J.Long(payload, "views"),
                Likes = J.Long(payload, "likes"),
                Comments = J.Long(payload, "comments"),
                WatchTimeSeconds = J.Num(payload, "watchTime"),
                AvgViewDurationSeconds = J.Num(payload, "avgViewDuration"),
                RangeViews = J.NumOrNull(payload, "rangeViews") is double rv ? (long)Math.Round(rv) : (long?)null,
                RangeLikes = J.NumOrNull(payload, "rangeLikes") is double rl ? (long)Math.Round(rl) : (long?)null,
                RangeComments = J.NumOrNull(payload, "rangeComments") is double rc ? (long)Math.Round(rc) : (long?)null,
                Daily = J.Array(payload, "recentMetrics").Select(DailyMetric.Read).Where(m => m != null).Select(m => m!).OrderBy(m => m.Day).ToList(),
                Traffic = TrafficData.Read(payload),
                TotalsUpdatedAt = StudioChannelAnalyticsData.ParseTimestamp(payload, "totalsUpdatedAt"),
            };
        }
    }

    /// <summary>
    /// The numbers of a video another channel shares with a channel credited on it, retention and length in the same answer.
    /// The sites that linked to it and its campaigns are never in it.
    /// </summary>
    public sealed record SharedVideoAnalytics(StudioVideoAnalyticsData Stats, RetentionCurve? Retention, double? Duration)
    {
        public static SharedVideoAnalytics Read(JsonElement root)
        {
            var data = J.Data(root);
            var retention = data.ValueKind == JsonValueKind.Object && data.TryGetProperty("retention", out var r) && r.ValueKind == JsonValueKind.Object ? RetentionCurve.Read(r) : null;
            return new SharedVideoAnalytics(StudioVideoAnalyticsData.Read(root), retention, J.NumOrNull(data, "duration"));
        }
    }

    /// <summary>Web-parity analytics routes for Studio → Analytics and Per-Video Analytics.</summary>
    public interface IStudioAnalyticsApi
    {
        Task<StudioChannelAnalyticsData> GetChannelAnalyticsAsync(string channelId, AnalyticsDateWindow window, CancellationToken cancellationToken = default);

        Task<TopContentPage> GetTopContentAsync(string channelId, AnalyticsDateWindow window, TopContentSort sort = TopContentSort.Views, string? cursor = null, int limit = 20, CancellationToken cancellationToken = default);

        Task<StudioVideoAnalyticsData> GetVideoAnalyticsAsync(string channelId, string videoId, AnalyticsDateWindow window, CancellationToken cancellationToken = default);

        Task<RetentionCurve> GetVideoRetentionAsync(string channelId, string videoId, AnalyticsDateWindow window, CancellationToken cancellationToken = default);

        /// <summary>A joined video's numbers, while its channel shares them.</summary>
        Task<SharedVideoAnalytics> GetSharedVideoAnalyticsAsync(string channelId, string collaborationId, AnalyticsDateWindow window, CancellationToken cancellationToken = default);
    }

    /// <summary>Live HTTP client for Studio → Analytics over <see cref="StudioHttpClient"/>.</summary>
    public sealed class StudioAnalyticsClient : IStudioAnalyticsApi
    {
        private readonly StudioHttpClient _http;

        public StudioAnalyticsClient(StudioHttpClient http) => _http = http;

        private static string Seg(string v) => StudioHttpClient.Segment(v);

        private static Dictionary<string, string> WindowQuery(AnalyticsDateWindow window) => new Dictionary<string, string>
        {
            ["dateFrom"] = window.DateFrom,
            ["dateTo"] = window.DateTo,
            ["tz"] = string.IsNullOrEmpty(window.TimeZone) ? "UTC" : window.TimeZone,
        };

        public static string Wire(TopContentSort sort) => sort switch
        {
            TopContentSort.WatchTime => "watchTime",
            TopContentSort.AvgViewDuration => "avgViewDuration",
            _ => "views",
        };

        public async Task<StudioChannelAnalyticsData> GetChannelAnalyticsAsync(string channelId, AnalyticsDateWindow window, CancellationToken cancellationToken = default)
        {
            using var doc = await _http.SendJsonAsync(HttpMethod.Get, "/api/analytics/channels/" + Seg(channelId), channelId, null, WindowQuery(window), cancellationToken).ConfigureAwait(false);
            return StudioChannelAnalyticsData.Read(doc.RootElement);
        }

        public async Task<TopContentPage> GetTopContentAsync(string channelId, AnalyticsDateWindow window, TopContentSort sort = TopContentSort.Views, string? cursor = null, int limit = 20, CancellationToken cancellationToken = default)
        {
            var q = WindowQuery(window);
            q["sort"] = Wire(sort);
            q["limit"] = limit.ToString(CultureInfo.InvariantCulture);
            if (!string.IsNullOrEmpty(cursor)) q["cursor"] = cursor!;
            using var doc = await _http.SendJsonAsync(HttpMethod.Get, "/api/channels/" + Seg(channelId) + "/analytics/top-content", channelId, null, q, cancellationToken).ConfigureAwait(false);
            return TopContentPage.Read(doc.RootElement);
        }

        public async Task<StudioVideoAnalyticsData> GetVideoAnalyticsAsync(string channelId, string videoId, AnalyticsDateWindow window, CancellationToken cancellationToken = default)
        {
            using var doc = await _http.SendJsonAsync(HttpMethod.Get, "/api/analytics/videos/" + Seg(videoId), channelId, null, WindowQuery(window), cancellationToken).ConfigureAwait(false);
            return StudioVideoAnalyticsData.Read(doc.RootElement, videoId);
        }

        public async Task<RetentionCurve> GetVideoRetentionAsync(string channelId, string videoId, AnalyticsDateWindow window, CancellationToken cancellationToken = default)
        {
            using var doc = await _http.SendJsonAsync(HttpMethod.Get, "/api/analytics/videos/" + Seg(videoId) + "/retention", channelId, null, WindowQuery(window), cancellationToken).ConfigureAwait(false);
            return RetentionCurve.Read(J.Data(doc.RootElement));
        }

        public async Task<SharedVideoAnalytics> GetSharedVideoAnalyticsAsync(string channelId, string collaborationId, AnalyticsDateWindow window, CancellationToken cancellationToken = default)
        {
            using var doc = await _http.SendJsonAsync(HttpMethod.Get, "/api/collaborations/" + Seg(collaborationId) + "/analytics", channelId, null, WindowQuery(window), cancellationToken).ConfigureAwait(false);
            return SharedVideoAnalytics.Read(doc.RootElement);
        }
    }
}
