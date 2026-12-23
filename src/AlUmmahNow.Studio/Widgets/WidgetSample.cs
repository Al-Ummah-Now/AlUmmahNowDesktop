using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.Studio.Widgets;

/// <summary>
/// Made-up figures for the gallery on the Widgets page, which says they are: what a widget looks like before it is on the
/// desktop. The channel is "Your channel", the videos are numbered and the figures are plainly round.
/// </summary>
public static class WidgetSample
{
    public static WidgetSnapshot Snapshot(Localizer l, AnalyticsRangePreset period, DateTimeOffset now, TimeZoneInfo? zone = null)
    {
        var (window, before) = AnalyticsDateWindow.ForPreset(period, now, createdAt: null, zone: zone);
        var days = AnalyticsDateWindow.DaysFor(period);
        const string channel = "sample";
        string Video(int number) => l.Format("studio.widgets.sample.video", number);
        return new WidgetSnapshot
        {
            Channel = new WidgetChannel(channel, l["studio.widgets.sample.channel"], true, true),
            Range = period,
            Period = At(new WidgetPeriod(window, Data(window, days, 1, 0))),
            Before = At(new WidgetPeriod(before!, Data(before!, days, 0.8, 2.4))),
            Top = At(new WidgetTop(Enumerable.Range(1, 6).Select(i => new TopContentItem { VideoId = "sample-" + i, Title = Video(i), Views = 6000 - i * 800, AvgViewDurationSeconds = 360 - i * 30 }).ToList())),
            Newest = At(new WidgetNewest(new DashboardVideo { Id = "sample-1", Title = Video(1), IsPublic = true, DateCreated = now.AddDays(-5) })),
            Video = At(new WidgetVideo("sample-1", new StudioVideoAnalyticsData
            {
                VideoId = "sample-1", Views = 5000, Likes = 300, Comments = 40, WatchTimeSeconds = 500 * 3600, AvgViewDurationSeconds = 360,
                Daily = Data(window, 6, 0.25, 3).Daily,
            })),
            Streams = At(new WidgetStreams(new StudioLiveStream { Id = "sample-live", Title = l["studio.widgets.sample.stream"], Status = StudioLiveStatus.Live, ActualStartTime = now.AddMinutes(-40) }, null)),
            Air = At(new StudioLiveState { StreamId = "sample-live", Status = StudioLiveStatus.Live, Viewers = 100, StartedAt = now.AddMinutes(-40) }),
        };

        WidgetPiece<T> At<T>(T value) where T : class => new(value, now, WidgetProblem.None);
    }

    private static StudioChannelAnalyticsData Data(AnalyticsDateWindow window, int days, double scale, double turn)
    {
        var first = window.ToUtc.UtcDateTime.Date.AddDays(1 - days);
        var daily = Enumerable.Range(0, days).Select(i =>
        {
            var wave = 1 + 0.25 * Math.Sin(i * 0.9 + turn) + 0.12 * Math.Sin(i * 2.3 + turn) + 0.4 * i / Math.Max(1, days - 1);
            var views = (long)Math.Round(400 * scale * (i == days - 1 ? 0.5 : 1) * wave);
            return new DailyMetric { Day = DateTime.SpecifyKind(first.AddDays(i), DateTimeKind.Utc), Views = views, Likes = views / 20, Comments = views / 100, Subscribers = views / 80, WatchTimeSeconds = views * 300 };
        }).ToList();
        return new StudioChannelAnalyticsData
        {
            TotalViews = 100_000, TotalSubscribers = 1000, TotalVideos = 20, Daily = daily,
            Traffic = new TrafficData
            {
                TotalViews = 10_000,
                Sources = new Dictionary<string, long> { ["home"] = 4000, ["search"] = 2500, ["external"] = 2000, ["channel"] = 1000, ["playlist"] = 500 },
                Countries = new Dictionary<string, long> { ["EG"] = 4000, ["SA"] = 3000, ["ID"] = 2000, ["other"] = 1000 },
                Devices = new Dictionary<string, long> { ["phone"] = 7000, ["desktop"] = 2000, ["tv"] = 1000 },
            },
        };
    }
}
