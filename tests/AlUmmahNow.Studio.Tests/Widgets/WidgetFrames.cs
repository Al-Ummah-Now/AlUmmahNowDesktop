using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Demo;
using AlUmmahNow.Studio.Widgets;
using AlUmmahNow.Studio.Widgets.Drawing;
using SkiaSharp;
using Xunit;

namespace AlUmmahNow.Studio.Tests.Widgets;

/// <summary>
/// Every widget, size and state, drawn from the demo server's figures. With <c>AUN_WIDGET_FRAMES=folder</c> the pictures are
/// written there for review, over a dark and a light wallpaper that are drawn here too; without it they are only looked at.
/// </summary>
public sealed class WidgetFrames : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
    private readonly string? _folder = Environment.GetEnvironmentVariable("AUN_WIDGET_FRAMES");
    private readonly WidgetPictures _pictures = new();
    private readonly SKImage _night = WidgetWallpaper.Draw(2560, 1440, dark: true), _day = WidgetWallpaper.Draw(2560, 1440, dark: false);

    public void Dispose()
    {
        _pictures.Dispose();
        _night.Dispose();
        _day.Dispose();
    }

    public static async Task<WidgetSnapshot> Demo(string language, bool onAir = true, AnalyticsRangePreset period = AnalyticsRangePreset.Days28, string channel = "demo-c1", bool empty = false)
    {
        var live = new DemoStudioServices(language);
        if (onAir) live.SimulateEncoderOnAir(since: Now.AddMinutes(-42));
        using var feed = new WidgetFeed(new DemoStudioAnalytics(language: language, today: Now.Date, thumbnailFolder: Thumbs), new DemoStudioDashboard(language, empty, Now, Thumbs), live, () => Now, TimeZoneInfo.Utc);
        feed.Want(new WidgetAsk(Enum.GetValues<WidgetKind>(), channel, period, WidgetPaces.Default));
        feed.Use(new WidgetIdentity(WidgetSignIn.Ready, "demo", [new("demo-c1", language == "ar" ? "قناة النور" : "Noor Channel", true, true), new("demo-c2", "Masjid Media Team", true, true)], "demo-c1"));
        await feed.TickAsync();
        return feed.Current;
    }

    private static string Thumbs
    {
        get
        {
            var folder = AppContext.BaseDirectory;
            while (!File.Exists(Path.Combine(folder, "AlUmmahNow.sln"))) folder = Path.GetDirectoryName(folder)!;
            return Path.Combine(folder, "tests", "fixtures", "studio-thumbs");
        }
    }

    [Theory]
    [InlineData("en")]
    [InlineData("ar")]
    public async Task Every_widget_in_every_size_draws_its_figures(string language)
    {
        var l = new Localizer(language);
        var snapshot = await Demo(language);
        foreach (var uri in snapshot.Top.Value!.Items.Select(i => i.ThumbnailUrl).Append(snapshot.Newest.Value!.Video!.ThumbnailUrl).OfType<string>()) await Loaded(new Uri(uri));
        foreach (var dark in new[] { true, false })
        {
            var look = new WidgetLook(dark, WidgetBoard.DefaultOpacity / 100f);
            foreach (var kind in Enum.GetValues<WidgetKind>())
                foreach (var size in WidgetBoard.SizesOf(kind))
                {
                    var face = WidgetFaces.Of(kind, size, snapshot, l, Now, TimeZoneInfo.Utc);
                    Assert.False(face.Loading);
                    Assert.Null(face.Message);
                    Write([(face, look)], 1, dark, $"{(int)kind + 1}-{kind}-{size}-{language}-{(dark ? "dark" : "light")}");
                }

            // Any wallpaper may be behind either theme
            Write(Enum.GetValues<WidgetKind>().Select(k => (WidgetFaces.Of(k, WidgetSize.Medium, snapshot, l, Now, TimeZoneInfo.Utc), look)).ToList(), 2, !dark, $"other-wallpaper-{language}-{(dark ? "dark" : "light")}");
            foreach (var scale in new[] { 1.25f, 1.5f, 1.75f, 2f })
                Write([(WidgetFaces.Of(WidgetKind.Channel, WidgetSize.Medium, snapshot, l, Now, TimeZoneInfo.Utc), look), (WidgetFaces.Of(WidgetKind.Views, WidgetSize.Medium, snapshot, l, Now, TimeZoneInfo.Utc), look), (WidgetFaces.Of(WidgetKind.Top, WidgetSize.Medium, snapshot, l, Now, TimeZoneInfo.Utc), look)], 1, dark, $"scaling-{scale * 100:0}-{language}-{(dark ? "dark" : "light")}", scale);
        }

        async Task Loaded(Uri uri)
        {
            for (var i = 0; i < 200 && _pictures.Get(uri) is null; i++) await Task.Delay(20);
            Assert.NotNull(_pictures.Get(uri));
        }
    }

    [Theory]
    [InlineData("en")]
    [InlineData("ar")]
    public async Task Every_state_says_what_is_the_matter(string language)
    {
        var l = new Localizer(language);
        var ok = await Demo(language);
        var next = ok with { Air = WidgetPiece<StudioLiveState>.Waiting, Streams = ok.Streams with { Value = new WidgetStreams(null, new StudioLiveStream { Id = "next", Title = ok.Streams.Value!.OnAir!.Title, Status = StudioLiveStatus.Scheduled, ScheduledStartTime = Now.AddDays(2).AddHours(6) }) } };
        var bare = new WidgetSnapshot { Channel = ok.Channel };
        var old = ok with { Period = ok.Period with { Problem = WidgetProblem.Offline, At = Now.AddHours(-3) } };
        var older = ok with { Period = ok.Period with { Problem = WidgetProblem.Failed, At = Now.AddDays(-2) } };
        var newChannel = bare with
        {
            Period = new WidgetPiece<WidgetPeriod>(new WidgetPeriod(ok.Period.Value!.Window, new StudioChannelAnalyticsData { Daily = ok.Period.Value.Data.Daily.Select(d => new DailyMetric { Day = d.Day }).ToList() }), Now, WidgetProblem.None),
            Top = new WidgetPiece<WidgetTop>(new WidgetTop([]), Now, WidgetProblem.None),
            Streams = new WidgetPiece<WidgetStreams>(new WidgetStreams(null, null), Now, WidgetProblem.None),
        };
        var quiet = newChannel with { Period = newChannel.Period with { Value = newChannel.Period.Value! with { Data = new StudioChannelAnalyticsData { TotalVideos = 2, Daily = newChannel.Period.Value.Data.Daily } } } };
        (string Name, WidgetKind Kind, WidgetSnapshot Snapshot)[] states =
        [
            ("loading", WidgetKind.Views, bare),
            ("signed out", WidgetKind.Channel, new WidgetSnapshot { Problem = WidgetProblem.SignedOut }),
            ("expired", WidgetKind.Subscribers, new WidgetSnapshot { Problem = WidgetProblem.SignedOut, Expired = true }),
            ("offline", WidgetKind.Views, bare with { Period = bare.Period with { Problem = WidgetProblem.Offline } }),
            ("old", WidgetKind.Views, old),
            ("older", WidgetKind.Subscribers, older),
            ("no videos", WidgetKind.Views, newChannel),
            ("no views", WidgetKind.WatchTime, quiet),
            ("no access", WidgetKind.WatchTime, ok with { Channel = ok.Channel! with { SeesAnalytics = false } }),
            ("gone", WidgetKind.Channel, new WidgetSnapshot { Problem = WidgetProblem.ChannelGone }),
            ("next stream", WidgetKind.Live, next),
            ("no stream", WidgetKind.Live, newChannel),
            ("failed", WidgetKind.Subscribers, bare with { Period = bare.Period with { Problem = WidgetProblem.Failed } }),
            ("no channel", WidgetKind.Channel, new WidgetSnapshot { Problem = WidgetProblem.NoChannel }),
        ];
        foreach (var dark in new[] { true, false })
        {
            var look = new WidgetLook(dark, WidgetBoard.DefaultOpacity / 100f);
            var name = $"{language}-{(dark ? "dark" : "light")}";
            var medium = states.Select(s => (WidgetFaces.Of(s.Kind, WidgetSize.Medium, s.Snapshot, l, Now, TimeZoneInfo.Utc), look)).ToList();
            medium.Add((WidgetFaces.Of(WidgetKind.Top, WidgetSize.Medium, newChannel, l, Now, TimeZoneInfo.Utc), look));
            medium.Add((WidgetFaces.Of(WidgetKind.Audience, WidgetSize.Medium, quiet, l, Now, TimeZoneInfo.Utc), look));
            medium.Add((WidgetFaces.Of(WidgetKind.Latest, WidgetSize.Medium, bare, l, Now, TimeZoneInfo.Utc), look));
            medium.Add((WidgetFaces.Of(WidgetKind.Views, WidgetSize.Medium, ok, l, Now, TimeZoneInfo.Utc), look with { Tools = true, Hot = 1 }));
            Write(medium, 3, dark, "states-medium-" + name);
            Write(states.Where(s => WidgetBoard.SizesOf(s.Kind).Contains(WidgetSize.Small)).Select(s => (WidgetFaces.Of(s.Kind, WidgetSize.Small, s.Snapshot, l, Now, TimeZoneInfo.Utc), look))
                .Append((WidgetFaces.Of(WidgetKind.Subscribers, WidgetSize.Small, ok, l, Now, TimeZoneInfo.Utc), look with { Tools = true, Hot = 0 })).ToList(), 5, dark, "states-small-" + name);
            Write(new[] { AnalyticsRangePreset.Days7, AnalyticsRangePreset.Days90 }.SelectMany(p => new[] { WidgetKind.Channel, WidgetKind.Views }.Select(k => (WidgetFaces.Of(k, WidgetSize.Large, Demo(language, period: p).Result, l, Now, TimeZoneInfo.Utc), look))).ToList(), 2, dark, "periods-" + name);
            Write([
                (WidgetFaces.Of(WidgetKind.Channel, WidgetSize.Large, bare, l, Now, TimeZoneInfo.Utc), look), (WidgetFaces.Of(WidgetKind.Top, WidgetSize.Large, bare, l, Now, TimeZoneInfo.Utc), look),
                (WidgetFaces.Of(WidgetKind.Audience, WidgetSize.Large, bare, l, Now, TimeZoneInfo.Utc), look), (WidgetFaces.Of(WidgetKind.Latest, WidgetSize.Large, bare, l, Now, TimeZoneInfo.Utc), look),
                (WidgetFaces.Of(WidgetKind.Views, WidgetSize.Large, newChannel, l, Now, TimeZoneInfo.Utc), look), (WidgetFaces.Of(WidgetKind.Audience, WidgetSize.Large, new WidgetSnapshot { Problem = WidgetProblem.SignedOut }, l, Now, TimeZoneInfo.Utc), look),
            ], 3, dark, "states-large-" + name);
            var sample = WidgetSample.Snapshot(l, AnalyticsRangePreset.Days28, Now, TimeZoneInfo.Utc);
            Write(Enum.GetValues<WidgetKind>().Select(k => (WidgetFaces.Of(k, WidgetSize.Medium, sample, l, Now, TimeZoneInfo.Utc), look)).ToList(), 2, dark, "gallery-" + name);
        }

        Assert.All(states, s => Assert.NotEqual("", WidgetFaces.Of(s.Kind, WidgetSize.Medium, s.Snapshot, l, Now, TimeZoneInfo.Utc).Spoken));
    }

    /// <summary>What CI puts behind the widgets on a real desktop (scripts/studio-widgets-desktop.ps1).</summary>
    [Fact]
    public void The_wallpapers_are_whole_pictures()
    {
        Assert.Equal((2560, 1440), (_night.Width, _night.Height));
        Save(_night, "wallpaper-dark");
        Save(_day, "wallpaper-light");
    }

    /// <summary>Widgets on a piece of wallpaper, in rows, at real pixel size.</summary>
    private void Write(IReadOnlyList<(WidgetFace Face, WidgetLook Look)> widgets, int columns, bool night, string name, float scale = 1)
    {
        var (width, height) = WidgetPlacer.SizeOf(widgets[0].Face.Size);
        const int gap = WidgetPlacer.Gap, margin = WidgetPlacer.Margin + 8;
        columns = Math.Min(columns, widgets.Count);
        var rows = (widgets.Count + columns - 1) / columns;
        using var surface = SKSurface.Create(new SKImageInfo((int)((2 * margin + columns * (width + gap) - gap) * scale), (int)((2 * margin + rows * (height + gap) - gap) * scale), SKColorType.Bgra8888, SKAlphaType.Premul));
        var info = surface.Canvas.DeviceClipBounds;
        var wall = night ? _night : _day;
        surface.Canvas.DrawImage(wall, SKRect.Create(wall.Width - Math.Min(wall.Width, info.Width), 0, Math.Min(wall.Width, info.Width), Math.Min(wall.Height, info.Height)), info, new SKSamplingOptions(SKFilterMode.Linear));
        for (var i = 0; i < widgets.Count; i++)
        {
            using var picture = WidgetPainter.Render(widgets[i].Face, widgets[i].Look, scale, _pictures.Get);
            surface.Canvas.DrawImage(picture, (margin - WidgetPainter.Halo + i % columns * (width + gap)) * scale, (margin - WidgetPainter.Halo + i / columns * (height + gap)) * scale);
        }

        using var image = surface.Snapshot();
        Save(image, name);
    }

    private void Save(SKImage image, string name)
    {
        if (_folder is null) return;
        Directory.CreateDirectory(_folder);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        using var file = File.Create(Path.Combine(_folder, name.ToLowerInvariant() + ".png"));
        data.SaveTo(file);
    }
}
