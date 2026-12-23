using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Analytics;
using AlUmmahNow.Studio.Widgets;
using Xunit;

namespace AlUmmahNow.Studio.Tests.Widgets;

public class WidgetFacesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

    private static string Bare(string text) => string.Concat(text.Where(c => c is not (>= '\u2066' and <= '\u2069')));

    private static WidgetFace Face(WidgetKind kind, WidgetSize size, WidgetSnapshot snapshot, string language = "en") => WidgetFaces.Of(kind, size, snapshot, new Localizer(language), Now, TimeZoneInfo.Utc);

    /// <summary>A number on the desktop is the number on the Analytics page: the same sums, the same formatters.</summary>
    [Theory]
    [InlineData("en")]
    [InlineData("ar")]
    public async Task The_numbers_are_the_analytics_pages(string language)
    {
        var l = new Localizer(language);
        var snapshot = await WidgetFrames.Demo(language);
        var sum = AnalyticsPeriodTotals.Sum(snapshot.Period.Value!.Data.Daily);
        var before = AnalyticsPeriodTotals.Sum(snapshot.Before.Value!.Data.Daily);
        var views = Face(WidgetKind.Views, WidgetSize.Medium, snapshot, language);
        Assert.Equal(Bare(l.Stat(sum.Views)), views.Headline!.Number + views.Headline.After);
        Assert.Equal(l.Percent(AnalyticsViewModel.ChangePercent(sum.Views, before.Views)!.Value / 100.0), views.Aside!.Figure);
        Assert.Equal((WidgetSign.Up, WidgetTone.Good), (views.Aside.Sign, views.Aside.Tone));

        var watch = Face(WidgetKind.WatchTime, WidgetSize.Medium, snapshot, language);
        Assert.Equal(Bare(l.WatchTime(sum.WatchTimeSeconds)), watch.Headline!.Number + watch.Headline.After);

        var stats = Face(WidgetKind.Channel, WidgetSize.Large, snapshot, language).Stats;
        Assert.Equal(
            [l.Stat(snapshot.Period.Value.Data.TotalSubscribers), l.Stat(sum.Subscribers), l.WatchTime(sum.WatchTimeSeconds), l.Duration(sum.AvgViewDurationSeconds), l.Stat(sum.Likes), l.Stat(sum.Comments)],
            stats.Select(s => s.Value));
        // The chart is the page's series, day by day
        Assert.Equal(snapshot.Period.Value.Data.Daily.Select(d => (double)d.Views), views.Chart!.Values);
    }

    [Fact]
    public async Task Arabic_has_its_own_digits_and_no_latin_ones_anywhere()
    {
        var snapshot = await WidgetFrames.Demo("ar");
        foreach (var kind in Enum.GetValues<WidgetKind>())
            foreach (var size in WidgetBoard.SizesOf(kind))
            {
                var face = Face(kind, size, snapshot, "ar");
                Assert.True(face.RightToLeft);
                Assert.DoesNotContain(face.Spoken, c => c is >= '0' and <= '9' or ',' or '٬');
            }
    }

    [Fact]
    public async Task The_scale_ends_at_the_busiest_day_of_both_periods()
    {
        var l = new Localizer("en");
        var snapshot = await WidgetFrames.Demo("en", channel: Demo.DemoWidgets.Second);
        var (days, before) = (snapshot.Period.Value!.Data.Daily.Max(d => d.Views), snapshot.Before.Value!.Data.Daily.Max(d => d.Views));
        Assert.True(before > days);
        Assert.Equal(l.Compact(before), Face(WidgetKind.Views, WidgetSize.Large, snapshot).Chart!.Top);
        Assert.Equal(l.Compact(days), Face(WidgetKind.Views, WidgetSize.Large, snapshot).Stats[0].Value);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("ar")]
    public async Task With_several_channels_each_widget_says_whose_it_is_and_with_one_it_does_not(string language)
    {
        var l = new Localizer(language);
        var snapshot = await WidgetFrames.Demo(language, channel: Demo.DemoWidgets.Second);
        var name = snapshot.Channel!.Name;
        foreach (var kind in Enum.GetValues<WidgetKind>())
            foreach (var size in WidgetBoard.SizesOf(kind))
            {
                var alone = WidgetFaces.Of(kind, size, snapshot, l, Now, TimeZoneInfo.Utc);
                var beside = WidgetFaces.Of(kind, size, snapshot, l, Now, TimeZoneInfo.Utc, several: true);
                Assert.Null(alone.Owner);
                Assert.NotNull(beside.Owner);
                Assert.Contains(name, beside.Spoken);
                Assert.Contains(name, beside.Label + beside.Owner.Line);
                Assert.Equal(alone.Headline, beside.Headline);
            }
    }

    [Fact]
    public void A_list_tells_two_of_a_kind_apart()
    {
        var l = new Localizer("en");
        WidgetPlace Place(string id, WidgetKind kind, WidgetSize size, AnalyticsRangePreset period) => new(id, kind, size, period, "c1", null, new WidgetSnapshot(), false);
        var (week, month, live) = (Place("1", WidgetKind.Views, WidgetSize.Small, AnalyticsRangePreset.Days7), Place("2", WidgetKind.Views, WidgetSize.Medium, AnalyticsRangePreset.Days28), Place("3", WidgetKind.Live, WidgetSize.Small, AnalyticsRangePreset.Days28));
        WidgetPlace[] all = [week, month, live];
        Assert.Equal("Live now", Bare(WidgetFaces.TitleOf(live, all, l)));
        Assert.Contains("Last 7 days", WidgetFaces.TitleOf(week, all, l));
        Assert.Contains("Last 28 days", WidgetFaces.TitleOf(month, all, l));
    }

    [Fact]
    public async Task Everything_a_widget_shows_is_said_to_a_screen_reader()
    {
        var snapshot = await WidgetFrames.Demo("en");
        var said = Bare(Face(WidgetKind.Channel, WidgetSize.Medium, snapshot).Spoken);
        foreach (var part in new[] { "Noor Channel", "Last 28 days", "15.6 K views", "up 16% from previous period", "Subscribers: 212 up 46", "Watch time:", "Average view:", "Updated 12:00 PM" })
            Assert.Contains(part, said);
        Assert.Contains("Reflections on Surah Al-Kahf, part one", Bare(Face(WidgetKind.Top, WidgetSize.Medium, snapshot).Spoken));
        Assert.Contains("148 watching now", Bare(Face(WidgetKind.Live, WidgetSize.Medium, snapshot).Spoken).Replace(",", ""));
    }

    [Fact]
    public async Task A_private_video_is_not_named_or_pictured_on_the_desktop()
    {
        var snapshot = await WidgetFrames.Demo("en");
        var hidden = snapshot.Top.Value!.Items.First(v => !v.IsPublic);
        var clip = Assert.Single(Face(WidgetKind.Top, WidgetSize.Large, snapshot).Clips, c => c.Hidden);
        Assert.Equal((hidden.VideoId, "Private video", null), (clip.VideoId, clip.Title, clip.Picture));
        Assert.DoesNotContain(hidden.TitleFor("en"), Face(WidgetKind.Top, WidgetSize.Large, snapshot).Spoken);
    }

    [Fact]
    public async Task A_private_stream_is_not_named_either()
    {
        var snapshot = await WidgetFrames.Demo("en");
        snapshot.Streams.Value!.OnAir!.IsPrivate = true;
        Assert.Equal("Private stream", Face(WidgetKind.Live, WidgetSize.Medium, snapshot).Line);
    }

    [Fact]
    public async Task Old_figures_stay_with_the_time_they_are_from()
    {
        var snapshot = await WidgetFrames.Demo("en");
        var face = Face(WidgetKind.Views, WidgetSize.Medium, snapshot with { Period = snapshot.Period with { Problem = WidgetProblem.Offline, At = Now.AddHours(-3) } });
        Assert.Equal((WidgetSign.Offline, "Updated 9:00 AM"), (face.Stamp!.Sign, Bare(face.Stamp.Long)));
        Assert.NotNull(face.Headline);
        face = Face(WidgetKind.Views, WidgetSize.Medium, snapshot with { Period = snapshot.Period with { Problem = WidgetProblem.Failed, At = Now.AddDays(-1) } });
        Assert.Equal("Updated Dec 22, 12:00 PM", Bare(face.Stamp!.Long));
    }

    [Fact]
    public async Task The_time_is_the_servers_own_when_that_is_older()
    {
        var snapshot = await WidgetFrames.Demo("en");
        snapshot.Period.Value!.Data.TotalsUpdatedAt = Now.AddMinutes(-50);
        Assert.Equal("Updated 11:10 AM", Bare(Face(WidgetKind.Views, WidgetSize.Medium, snapshot).Stamp!.Long));
    }

    [Theory]
    [InlineData(WidgetProblem.SignedOut, WidgetAction.OpenStudio)]
    [InlineData(WidgetProblem.NoChannel, WidgetAction.OpenStudio)]
    [InlineData(WidgetProblem.ChannelGone, WidgetAction.Menu)]
    [InlineData(WidgetProblem.Offline, WidgetAction.Refresh)]
    public void What_is_the_matter_with_all_is_said_with_what_to_do(WidgetProblem problem, WidgetAction action)
    {
        foreach (var kind in Enum.GetValues<WidgetKind>())
        {
            var face = Face(kind, WidgetSize.Medium, new WidgetSnapshot { Problem = problem });
            Assert.Equal(action, face.Message!.Action);
            Assert.Null(face.Stamp);
        }
    }

    [Fact]
    public void Without_a_period_before_nothing_is_compared()
    {
        var window = new AnalyticsDateWindow("2026-12-22", "2026-12-23", "UTC");
        var data = new StudioChannelAnalyticsData { TotalVideos = 1, TotalViews = 5, Daily = [new() { Day = new DateTime(2026, 12, 22), Views = 2 }, new() { Day = new DateTime(2026, 12, 23), Views = 3 }] };
        var snapshot = new WidgetSnapshot { Channel = WidgetRig.One, Period = new(new WidgetPeriod(window, data), Now, WidgetProblem.None) };
        Assert.Null(Face(WidgetKind.Views, WidgetSize.Medium, snapshot).Aside);
        // Figures of other days are not the period before
        Assert.Null((snapshot with { Before = new(new WidgetPeriod(new AnalyticsDateWindow("2026-12-10", "2026-12-11", "UTC"), data), Now, WidgetProblem.None) }).Compared);
        Assert.NotNull((snapshot with { Before = new(new WidgetPeriod(new AnalyticsDateWindow("2026-12-20", "2026-12-21", "UTC"), data), Now, WidgetProblem.None) }).Compared);
    }

    [Fact]
    public async Task Without_a_viewer_count_none_is_shown()
    {
        var snapshot = await WidgetFrames.Demo("en");
        snapshot.Air.Value!.Viewers = null;
        var face = Face(WidgetKind.Live, WidgetSize.Medium, snapshot);
        Assert.DoesNotContain("watching", face.Spoken);
        Assert.Equal("42", face.Headline!.Number);
    }

    [Theory]
    [InlineData("en", 3000, "2 days")]
    [InlineData("en", 90, "1 hr 30 min")]
    [InlineData("en", 0, "any moment")]
    [InlineData("ar", 3000, "بعد يومين")]
    public void The_next_stream_says_how_far_off_it_is(string language, int minutes, string expected)
    {
        var snapshot = new WidgetSnapshot { Channel = WidgetRig.One, Streams = new(new WidgetStreams(null, new StudioLiveStream { Id = "s", Title = "Next", ScheduledStartTime = Now.AddMinutes(minutes) }), Now, WidgetProblem.None) };
        Assert.Contains(expected, Face(WidgetKind.Live, WidgetSize.Medium, snapshot, language).Aside!.Caption.Replace('\u00A0', ' '));
    }

    [Fact]
    public void Nothing_says_lessons_limits_or_plans()
    {
        foreach (var (language, words) in new[] { ("en", new[] { "lesson", "lecture", "course", "library", "limit", "tier", "plan", "quota", "cost" }), ("ar", ["درس", "دروس", "محاضر", "مكتبة", "فيديو", "الحد الأقصى", "خطة", "تكلفة"]) })
            foreach (var (key, text) in new Localizer(language).Bundle(language).Where(p => p.Key.StartsWith("studio.widgets.", StringComparison.Ordinal)))
                foreach (var word in words) Assert.False(text.Contains(word, StringComparison.OrdinalIgnoreCase), $"{key}: {text}");
    }
}
