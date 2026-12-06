using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Demo;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

/// <summary>Review frames show the demo channel; its numbers must agree with each other and look like a real channel.</summary>
public class DemoDataTests
{
    /// <summary>The owner's shape: more than one page of videos, and every one reachable by following the cursor.</summary>
    [Fact]
    public async Task OwnerChannelHasMoreThanOnePageAndTheCursorReachesEveryVideo()
    {
        var transport = new DemoTransport(language: "en", owner: true);
        var api = new StudioApiClient(transport);
        var first = await api.ListVideosAsync(new StudioVideoQuery { ChannelId = "demo-c1" });
        Assert.Equal(30, first.Items.Count);
        Assert.NotNull(first.Cursor);

        var all = first.Items.ToList();
        for (var cursor = first.Cursor; cursor != null;)
        {
            var page = await api.ListVideosAsync(new StudioVideoQuery { ChannelId = "demo-c1", Cursor = cursor });
            all.AddRange(page.Items);
            cursor = page.Cursor;
        }

        Assert.Equal(DemoOwnerChannel.VideoCount, all.Select(v => v.Id).Distinct().Count());
        Assert.Contains(all, v => !v.IsPublic);
        Assert.Contains(all, v => v.Status == StudioVideoStatus.Processing);
        Assert.Contains(all, v => v.Status == StudioVideoStatus.Failed);

        // A super admin on the Unlimited tier
        var profile = await transport.SendAsync(ApiRequest.Path("GET", ProfileClient.Route));
        Assert.Contains("\"super_admin\"", profile);
        Assert.Contains("\"unlimited\"", profile);
    }

    [Fact]
    public async Task AnalyticsAgreeWithTheVideoLibrary()
    {
        var api = new StudioApiClient(new DemoTransport());
        var videos = await api.ListVideosAsync(new StudioVideoQuery { ChannelId = "demo-c1", Limit = 100 });
        var analytics = await api.ChannelAnalyticsAsync("demo-c1", DateTimeOffset.UtcNow.AddDays(-28), DateTimeOffset.UtcNow);

        Assert.Equal(28, analytics.Daily.Count);
        Assert.InRange(analytics.Totals.Views, 1, videos.Items.Sum(v => v.Views));
        Assert.True(analytics.Totals.Likes > 0);
        Assert.True(analytics.Totals.Comments > 0);
        Assert.True(analytics.Totals.Subscribers > 0);
        // A top video's period views are its share of its lifetime views, so the top five fit inside the Views card.
        Assert.All(analytics.TopVideos, t => Assert.Contains(videos.Items, v => v.Id == t.Id && t.Views == (long)Math.Floor(v.Views * DemoSeries.PeriodShare)));
        Assert.InRange(analytics.TopVideos.Sum(t => t.Views), 1, analytics.Totals.Views);
        // Every video with views went up before the chart's first day.
        var windowStart = new DateTimeOffset(DateTime.UtcNow.Date.AddDays(-27), TimeSpan.Zero);
        Assert.All(videos.Items.Where(v => v.Views > 0), v => Assert.True(v.CreatedAt < windowStart, $"{v.Id} uploaded inside the chart window"));
        Assert.Equal(analytics.TopVideos.Select(t => t.Views).OrderByDescending(v => v), analytics.TopVideos.Select(t => t.Views));
    }

    [Fact]
    public async Task UploadDatesAreNotEvenlySpaced()
    {
        var api = new StudioApiClient(new DemoTransport());
        var videos = await api.ListVideosAsync(new StudioVideoQuery { ChannelId = "demo-c1", Limit = 100 });
        // A real channel does not upload every third day: the gaps between uploads with views differ.
        var days = videos.Items.Where(v => v.Views > 0 && v.CreatedAt != null).Select(v => v.CreatedAt!.Value.UtcDateTime.Date)
            .OrderByDescending(d => d).ToList();
        var gaps = days.Zip(days.Skip(1), (a, b) => (a - b).Days).ToList();
        Assert.True(gaps.Count >= 3);
        Assert.True(gaps.Distinct().Count() > gaps.Count / 2, "upload gaps repeat: " + string.Join(",", gaps));
        Assert.NotEqual(gaps[0], gaps[1]);
        Assert.NotEqual(gaps[1], gaps[2]);
        // The processing video is the only recent one.
        Assert.Contains(videos.Items, v => v.Views == 0 && v.CreatedAt > DateTimeOffset.UtcNow.AddDays(-3));
    }

    [Fact]
    public async Task ViewerVideosHaveTheirOwnLengths()
    {
        var studio = await new StudioApiClient(new DemoTransport()).ListVideosAsync(new StudioVideoQuery { ChannelId = "demo-c1", Limit = 100 });
        var studioLengths = studio.Items.Where(v => v.DurationSeconds is > 0).Select(v => (long)Math.Round(v.DurationSeconds!.Value)).ToHashSet();
        Assert.NotEmpty(studioLengths);
        var viewer = await new AlUmmahNow.App.Demo.DemoCatalogClient().ListVideosAsync(new AlUmmahNow.CoreBridge.VideoQuery { Limit = 100 });
        Assert.Equal(28, viewer.Items.Count);
        // A viewer video with exactly a Studio video's length reads as Studio's catalogue copied.
        Assert.All(viewer.Items, v => Assert.DoesNotContain((long)Math.Round((double)(v.DurationSeconds ?? -1)), studioLengths));
        // And the viewer's own lengths are all different from each other.
        Assert.Equal(viewer.Items.Count, viewer.Items.Select(v => v.DurationSeconds).Distinct().Count());
    }

    [Fact]
    public async Task APinnedTodayDrivesTheSeriesAndTheUploadDates()
    {
        // CI pins the demo's today (AUN_DEMO_TODAY), so frames shot either side of midnight UTC show the same dates.
        var today = new DateTime(2026, 11, 21, 0, 0, 0, DateTimeKind.Utc);
        var api = new StudioApiClient(new DemoTransport(today: today));
        var videos = await api.ListVideosAsync(new StudioVideoQuery { ChannelId = "demo-c1", Limit = 100 });
        var analytics = await api.ChannelAnalyticsAsync("demo-c1", new DateTimeOffset(today.AddDays(-28)), new DateTimeOffset(today));

        Assert.Equal(today.AddDays(-27), analytics.Daily[0].Date.Date);
        Assert.Equal(today, analytics.Daily[^1].Date.Date);
        var processing = Assert.Single(videos.Items, v => v.Views == 0);
        Assert.Equal(new DateTime(2026, 11, 20), processing.CreatedAt!.Value.UtcDateTime.Date);
        Assert.Equal(new DateTime(2026, 10, 21), videos.Items.Where(v => v.Views > 0).Max(v => v.CreatedAt!.Value.UtcDateTime.Date));
        Assert.Equal(new DateTime(2026, 9, 21), videos.Items.Min(v => v.CreatedAt!.Value.UtcDateTime.Date));

        // Another day moves every date with it.
        var later = await new StudioApiClient(new DemoTransport(today: today.AddDays(5))).ListVideosAsync(new StudioVideoQuery { ChannelId = "demo-c1", Limit = 100 });
        Assert.Equal(videos.Items.Select(v => v.CreatedAt!.Value.AddDays(5)), later.Items.Select(v => v.CreatedAt!.Value));
    }

    [Theory]
    [InlineData("en", "Test of the new camera")]
    [InlineData("ar", "تجربة الكاميرا الجديدة")]
    public async Task DeletedVideosAreInTheDemoOnlyWhenAsked(string language, string queued)
    {
        var today = new DateTime(2026, 11, 21, 0, 0, 0, DateTimeKind.Utc);
        Assert.Empty(await new StudioApiClient(new DemoTransport(language: language, today: today)).ListDeletedAsync("demo-c1"));
        var transport = new DemoTransport(language: language, today: today, withDeleted: true);
        var api = new StudioApiClient(transport);
        var deleted = await api.ListDeletedAsync("demo-c1");
        Assert.Equal(new[] { true, true, false }, deleted.Select(d => d.CanRestore));
        Assert.Equal(queued, deleted[^1].Title);
        Assert.Equal(new DateTime(2026, 11, 17), deleted[0].DeletedAt.UtcDateTime.Date);
        Assert.Equal(new DateTime(2026, 12, 17), deleted[0].PurgeAfter!.Value.UtcDateTime.Date);
        // They are not among the channel's videos, and do not change its numbers
        var videos = await api.ListVideosAsync(new StudioVideoQuery { ChannelId = "demo-c1", Limit = 100 });
        Assert.DoesNotContain(videos.Items, v => deleted.Any(d => d.Id == v.Id || d.Title == v.Title));
        Assert.Equal(8, videos.Items.Count);
    }

    [Theory]
    [InlineData("2026-11-21", 2026, 11, 21)]
    [InlineData(" 2027-01-05 ", 2027, 1, 5)]
    public void DemoTodayReadsTheDay(string value, int y, int m, int d) =>
        Assert.Equal(new DateTime(y, m, d, 0, 0, 0, DateTimeKind.Utc), AlUmmahNow.App.Demo.DemoClock.Parse(value));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("21/11/2026")]
    [InlineData("tomorrow")]
    public void WithoutAValidDayTheDemoKeepsTheRealClock(string? value) => Assert.Null(AlUmmahNow.App.Demo.DemoClock.Parse(value));

    [Fact]
    public void TheDailySeriesIsNotARepeatingRamp()
    {
        var days = DemoSeries.Days(new DateTime(2026, 10, 25, 0, 0, 0, DateTimeKind.Utc), 28, 5960, 208, 36, 46);
        var weeks = Enumerable.Range(0, 4).Select(w => days.Skip(w * 7).Take(7).Select(d => d.Views).ToArray()).ToList();
        // No two weeks repeat, and a week is not a steady climb.
        Assert.Equal(4, weeks.Select(w => string.Join(",", w)).Distinct().Count());
        Assert.All(weeks, w => Assert.False(w.Zip(w.Skip(1), (a, b) => b > a).All(up => up)));
        // Fridays are above the week's average (the weekly rhythm).
        Assert.True(days.Where(d => d.Date.DayOfWeek == DayOfWeek.Friday).Average(d => d.Views) > days.Average(d => d.Views));
        Assert.Equal((long)Math.Round(5960 * DemoSeries.PeriodShare), days.Sum(d => d.Views));
        Assert.Equal(46, days.Sum(d => d.Subscribers));
    }

    [Fact]
    public void SplitAddsUpExactly()
    {
        Assert.Equal(new long[] { 3, 3, 4 }, DemoSeries.Split(10, new[] { 1.0, 1.0, 1.2 }));
        Assert.Equal(101, DemoSeries.Split(101, new[] { 0.3, 2.0, 1.7, 0.01 }).Sum());
    }

    [Theory]
    [InlineData("en", "thumb-1.jpg")]
    [InlineData("ar", "thumb-1.ar.jpg")]
    public async Task ThumbnailsAreTitleCardsInTheUiLanguage(string language, string file)
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            File.WriteAllBytes(Path.Combine(dir.FullName, "thumb-1.jpg"), new byte[] { 1 });
            File.WriteAllBytes(Path.Combine(dir.FullName, "thumb-1.ar.jpg"), new byte[] { 1 });
            var page = await new StudioApiClient(new DemoTransport(null, dir.FullName, language)).ListVideosAsync(new StudioVideoQuery { ChannelId = "demo-c1" });
            Assert.EndsWith("/" + file, page.Items.First(v => v.Id == "demo-v1").ThumbnailUrl);
            Assert.Null(page.Items.First(v => v.Id == "demo-v2").ThumbnailUrl);
            // Initials, unless a scene asks for pictures
            Assert.Null(new DemoTransport(null, dir.FullName, language).Avatar);
            var withAvatars = new DemoTransport(null, dir.FullName, language, withAvatars: true);
            Assert.EndsWith("/" + file, withAvatars.Avatar);
            var channels = await new StudioApiClient(withAvatars).ListMyChannelsAsync();
            Assert.All(channels, c => Assert.Equal(withAvatars.Avatar, c.AvatarUrl));
            Assert.Equal(channels.Single(c => c.IsMain).Name, new DemoAccounts(language).Active?.DisplayName);
            Assert.All(new DemoAccounts(language, withAvatars.Avatar).Accounts, a => Assert.Equal(withAvatars.Avatar, a.AvatarUrl));
            Assert.All(new DemoAccounts(language).Accounts, a => Assert.Null(a.AvatarUrl));
        }
        finally
        {
            dir.Delete(true);
        }
    }
}
