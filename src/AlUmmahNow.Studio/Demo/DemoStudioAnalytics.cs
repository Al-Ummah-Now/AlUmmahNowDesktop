#if DEMO_HOOKS
using AlUmmahNow.App.Demo;
using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.Studio.Demo;

/// <summary>Canned web-parity Analytics and Per-Video Analytics for CI screenshots and demo mode (<c>AUN_DEMO=1</c>).</summary>
public sealed class DemoStudioAnalytics : IStudioAnalyticsApi
{
    private readonly HashSet<string> _off;
    private readonly string _language;
    private readonly DateTime _today;
    private readonly IReadOnlyList<TopContentItem> _items;

    public DemoStudioAnalytics(IEnumerable<string>? featuresOff = null, string language = "ar", DateTime? today = null, string? thumbnailFolder = null)
    {
        _off = new HashSet<string>(featuresOff ?? Array.Empty<string>(), StringComparer.Ordinal);
        _language = language;
        _today = (today ?? DemoClock.Today).Date;
        var enTitles = DemoTransport.VideoTitlesIn("en");
        var arTitles = DemoTransport.VideoTitlesIn("ar");
        var views = new long[] { 2798, 0, 858, 481, 6507, 203, 1798, 1319 };
        var avgSecs = new double[] { 412, 0, 295, 360, 520, 210, 385, 305 };
        _items = Enumerable.Range(0, DemoTransport.VideoTitles.Count)
            .Select(i => new TopContentItem
            {
                VideoId = "demo-v" + (i + 1),
                Title = DemoTransport.VideoTitles[i],
                TitleLocalized = new Dictionary<string, string> { ["en"] = enTitles[i], ["ar"] = arTitles[i] },
                ThumbnailUrl = Thumbnail(thumbnailFolder, i, language),
                IsPublic = i is not (2 or 5),
                Views = views[i],
                WatchTimeSeconds = views[i] * avgSecs[i],
                AvgViewDurationSeconds = avgSecs[i],
            })
            .Where(v => v.Views > 0)
            .ToList();
    }

    internal static string? Thumbnail(string? folder, int index, string language)
    {
        if (string.IsNullOrEmpty(folder)) return null;
        var localized = Path.Combine(folder, $"thumb-{index + 1}.{language}.jpg");
        var english = Path.Combine(folder, $"thumb-{index + 1}.jpg");
        var path = language != "en" && File.Exists(localized) ? localized : english;
        return File.Exists(path) ? new Uri(Path.GetFullPath(path)).AbsoluteUri : null;
    }

    public Task<StudioChannelAnalyticsData> GetChannelAnalyticsAsync(string channelId, AnalyticsDateWindow window, CancellationToken cancellationToken = default)
    {
        if (_off.Contains("analytics"))
            throw StudioApiException.FromServer("analytics feature_off", 404, "feature_off");

        var start = window.FromUtc.UtcDateTime.Date;
        var end = window.ToUtc.UtcDateTime.Date;
        var count = Math.Max(1, Math.Min(366, (int)(end - start).TotalDays + 1));
        var isPrevious = end < _today.AddDays(-2);
        var rate = DemoWidgets.RateOf(channelId);
        // Each channel has a change of its own from the period before
        var scale = channelId == "demo-c2" || !isPrevious ? rate : rate * (channelId switch { DemoWidgets.Second => 1.08, DemoWidgets.Third => 0.71, _ => 0.86 });

        var series = DemoSeries.Days(start, count, (long)Math.Round(19029 * scale), (long)Math.Round(859 * scale), (long)Math.Round(139 * scale), (long)Math.Round(46 * scale));
        var daily = series.Select(d => new DailyMetric
        {
            Day = DateTime.SpecifyKind(d.Date, DateTimeKind.Utc),
            Views = d.Views,
            Likes = d.Likes,
            Comments = d.Comments,
            Subscribers = d.Subscribers,
            WatchTimeSeconds = d.WatchSeconds,
        }).ToList();
        // The days of the period before are not this one's again: the same amounts a few days on, so its totals stay
        if (isPrevious && count > 7) daily = daily.Select((d, i) => { var other = daily[(i + 9) % count]; return new DailyMetric { Day = d.Day, Views = other.Views, Likes = other.Likes, Comments = other.Comments, Subscribers = other.Subscribers, WatchTimeSeconds = other.WatchTimeSeconds }; }).ToList();

        if (DemoWidgets.TurnOf(channelId) is > 0 and var turn) daily = daily.Select((d, i) => { var other = daily[(i + turn) % count]; return new DailyMetric { Day = d.Day, Views = other.Views, Likes = other.Likes, Comments = other.Comments, Subscribers = other.Subscribers, WatchTimeSeconds = other.WatchTimeSeconds }; }).ToList();

        var totalViews = daily.Sum(d => d.Views);
        return Task.FromResult(new StudioChannelAnalyticsData
        {
            TotalViews = channelId == "demo-c2" ? 2850 : (long)Math.Round(19029 * rate),
            TotalSubscribers = channelId == "demo-c2" ? 38 : (long)Math.Round(212 * rate * rate),
            TotalVideos = channelId == "demo-c2" ? 3 : 7,
            Daily = daily,
            Traffic = DemoTraffic(totalViews),
            TotalsUpdatedAt = new DateTimeOffset(_today, TimeSpan.Zero).AddHours(12),
        });
    }

    public Task<TopContentPage> GetTopContentAsync(string channelId, AnalyticsDateWindow window, TopContentSort sort = TopContentSort.Views, string? cursor = null, int limit = 20, CancellationToken cancellationToken = default)
    {
        if (_off.Contains("analytics"))
            throw StudioApiException.FromServer("analytics feature_off", 404, "feature_off");

        IEnumerable<TopContentItem> source = channelId == "demo-c2" ? Array.Empty<TopContentItem>()
            : DemoWidgets.VideosOf(channelId) is { } own ? _items.Where(v => own.Any(i => v.VideoId == "demo-v" + (i + 1))) : _items;
        var ranked = sort switch
        {
            TopContentSort.WatchTime => source.OrderByDescending(v => v.WatchTimeSeconds).ThenByDescending(v => v.Views).ToList(),
            TopContentSort.AvgViewDuration => source.OrderByDescending(v => v.AvgViewDurationSeconds).ThenByDescending(v => v.Views).ToList(),
            _ => source.OrderByDescending(v => v.Views).ThenByDescending(v => v.WatchTimeSeconds).ToList(),
        };

        var offset = int.TryParse(cursor, out var parsed) && parsed >= 0 ? parsed : 0;
        var page = ranked.Skip(offset).Take(Math.Max(1, limit)).ToList();
        var next = offset + page.Count < ranked.Count ? (offset + page.Count).ToString(System.Globalization.CultureInfo.InvariantCulture) : null;
        return Task.FromResult(new TopContentPage(page, next));
    }

    public Task<StudioVideoAnalyticsData> GetVideoAnalyticsAsync(string channelId, string videoId, AnalyticsDateWindow window, CancellationToken cancellationToken = default)
    {
        if (_off.Contains("analytics"))
            throw StudioApiException.FromServer("analytics feature_off", 404, "feature_off");

        var item = _items.FirstOrDefault(v => v.VideoId == videoId) ?? _items[0];
        var start = window.FromUtc.UtcDateTime.Date;
        var end = window.ToUtc.UtcDateTime.Date;
        var count = Math.Max(1, Math.Min(366, (int)(end - start).TotalDays + 1));
        var series = DemoSeries.Days(start, count, item.Views, Math.Max(10, item.Views / 22), Math.Max(2, item.Views / 110), 6);
        var daily = series.Select(d => new DailyMetric
        {
            Day = DateTime.SpecifyKind(d.Date, DateTimeKind.Utc),
            Views = d.Views,
            Likes = d.Likes,
            Comments = d.Comments,
            Subscribers = d.Subscribers,
            WatchTimeSeconds = d.WatchSeconds,
        }).ToList();

        var rangeViews = daily.Sum(d => d.Views);
        var watchTime = daily.Sum(d => d.WatchTimeSeconds);
        return Task.FromResult(new StudioVideoAnalyticsData
        {
            VideoId = item.VideoId,
            Title = item.TitleFor(_language),
            Views = (long)Math.Round(item.Views / DemoSeries.PeriodShare),
            Likes = Math.Max(12, item.Views / 18),
            Comments = Math.Max(3, item.Views / 95),
            RangeViews = rangeViews,
            RangeLikes = daily.Sum(d => d.Likes),
            RangeComments = daily.Sum(d => d.Comments),
            WatchTimeSeconds = watchTime,
            AvgViewDurationSeconds = rangeViews > 0 ? Math.Round(watchTime / rangeViews) : item.AvgViewDurationSeconds,
            Daily = daily,
            Traffic = DemoTraffic(rangeViews),
            TotalsUpdatedAt = new DateTimeOffset(_today, TimeSpan.Zero).AddHours(12),
        });
    }

    public Task<RetentionCurve> GetVideoRetentionAsync(string channelId, string videoId, AnalyticsDateWindow window, CancellationToken cancellationToken = default)
    {
        if (_off.Contains("analytics"))
            throw StudioApiException.FromServer("analytics feature_off", 404, "feature_off");

        var points = Enumerable.Range(0, RetentionCurve.Buckets)
            .Select(b => new RetentionPoint(b, Math.Round(Math.Max(0.22, 1.0 - (b * 0.032) - (b > 0 ? 0.06 : 0)), 3)))
            .ToList();
        return Task.FromResult(new RetentionCurve(248, points));
    }

    public async Task<SharedVideoAnalytics> GetSharedVideoAnalyticsAsync(string channelId, string collaborationId, AnalyticsDateWindow window, CancellationToken cancellationToken = default)
    {
        var stats = await GetVideoAnalyticsAsync(channelId, "", window, cancellationToken);
        var all = stats.Traffic;
        stats.Traffic = new TrafficData { TotalViews = all.TotalViews, Sources = all.Sources, Surfaces = all.Surfaces, Devices = all.Devices, Countries = all.Countries };
        return new SharedVideoAnalytics(stats, await GetVideoRetentionAsync(channelId, "", window, cancellationToken), 912);
    }

    private static TrafficData DemoTraffic(long totalViews)
    {
        if (totalViews <= 0) return TrafficData.Empty;
        long Part(double share) => Math.Max(1, (long)Math.Round(totalViews * share));
        return new TrafficData
        {
            TotalViews = totalViews,
            Sources = new Dictionary<string, long>
            {
                ["home"] = Part(0.34),
                ["search"] = Part(0.22),
                ["subscriptions"] = Part(0.18),
                ["channel"] = Part(0.10),
                ["external"] = Part(0.08),
                ["direct"] = Part(0.05),
                ["unknown"] = Part(0.03),
            },
            ExternalHosts = new[]
            {
                new TrafficExternalHost("alummahnow.org", Part(0.04)),
                new TrafficExternalHost("t.me", Part(0.025)),
                new TrafficExternalHost("x.com", Part(0.015)),
            },
            Surfaces = new Dictionary<string, long>
            {
                ["web"] = Part(0.45),
                ["android"] = Part(0.26),
                ["ios"] = Part(0.19),
                ["windows"] = Part(0.06),
                ["linux"] = Part(0.04),
            },
            Devices = new Dictionary<string, long>
            {
                ["phone"] = Part(0.62),
                ["desktop"] = Part(0.27),
                ["tablet"] = Part(0.07),
                ["tv"] = Part(0.04),
            },
            Countries = new Dictionary<string, long>
            {
                ["EG"] = Part(0.24),
                ["SA"] = Part(0.20),
                ["US"] = Part(0.16),
                ["GB"] = Part(0.11),
                ["AE"] = Part(0.09),
                ["JO"] = Part(0.07),
                ["TR"] = Part(0.05),
                ["MY"] = Part(0.04),
                ["other"] = Part(0.04),
            },
            Campaigns = new Dictionary<string, long>
            {
                ["newsletter"] = Part(0.05),
                ["telegram"] = Part(0.03),
            },
        };
    }
}
#endif
