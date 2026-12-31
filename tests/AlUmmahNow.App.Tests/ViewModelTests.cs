using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Media;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.CoreBridge;
using Xunit;

namespace AlUmmahNow.App.Tests;

public class HomeViewModelTests
{
    [Fact]
    public void Card_stats_isolate_views_and_keep_duration_in_its_own_badge()
    {
        var v = FakeCatalog.Ready("a");
        v.ChannelName = new LocalizedText("Noor Channel");
        v.Views = 12_820;
        v.DurationSeconds = 240;
        var card = new VideoCardViewModel(v, new Localizer("ar"));
        Assert.Equal("Noor Channel", card.Channel);
        Assert.Equal("\u2068١٢٫٨ ألف مشاهدة\u2069", card.Stats);
        Assert.Equal("\u2068٤:٠٠\u2069", card.Duration);
        var english = new VideoCardViewModel(new Video { Views = 2_000, DurationSeconds = 240 }, new Localizer("en"));
        Assert.Equal("\u20682K views\u2069", english.Stats);
        Assert.Equal("\u20684:00\u2069", english.Duration);
    }

    [Fact]
    public async Task Hides_empty_rails_and_unplayable_videos()
    {
        var c = new FakeCatalog();
        c.Videos.Add(FakeCatalog.Ready("a", "fiqh"));
        c.Videos.Add(new Video { Id = "up", IsPublic = true, UploadStatus = "uploading", PlayUrl = "u" });
        var vm = new HomeViewModel(c, new Localizer("en"), new Navigator());
        await vm.LoadAsync();
        Assert.Equal(LoadState.Content, vm.State);
        Assert.Equal(new[] { "Latest", "Most watched", "Fiqh" }, vm.Rails.Select(r => r.Title));
        Assert.DoesNotContain(vm.Rails.SelectMany(r => r.Items), i => i.Id == "up");
        Assert.Equal("a", vm.Featured!.Id);
    }

    [Fact]
    public async Task One_failed_rail_is_hidden_but_all_failed_is_error()
    {
        var c = new FakeCatalog();
        c.Videos.Add(FakeCatalog.Ready("a"));
        c.FailWhen = q => q.Sort == VideoSort.Views;
        var vm = new HomeViewModel(c, new Localizer("en"), new Navigator());
        await vm.LoadAsync();
        Assert.Equal(LoadState.Content, vm.State);
        Assert.DoesNotContain(vm.Rails, r => r.TitleKey == "home.rail.popular");

        c.FailWhen = _ => true;
        await vm.LoadAsync();
        Assert.Equal(LoadState.Error, vm.State);
    }

    private sealed class Ranked(Func<IReadOnlyList<DiscoveryHomeRail>> rails) : IDiscoveryHomeClient
    {
        public Task<IReadOnlyList<DiscoveryHomeRail>> HomeRailsAsync(string language, CancellationToken ct) => Task.FromResult(rails());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Without_ranked_rows_Home_has_the_latest_and_most_watched_and_no_categories(bool fails)
    {
        var c = new FakeCatalog();
        foreach (var category in new[] { "quran_recitation", "quran_tafsir", "hadith_studies", "fiqh", "islamic_history", "islamic_nasheed", "ramadan" })
            c.Videos.Add(FakeCatalog.Ready(category, category));
        var asked = new List<string?>();
        c.FailWhen = q =>
        {
            asked.Add(q.Category);
            return false;
        };
        var vm = new HomeViewModel(c, new Localizer("en"), new Navigator(),
            new Ranked(() => fails ? throw new CatalogException("503") : Array.Empty<DiscoveryHomeRail>()));
        await vm.LoadAsync();
        Assert.Equal(LoadState.Content, vm.State);
        Assert.Equal(new[] { "Latest", "Most watched" }, vm.Rails.Select(r => r.Title));
        Assert.All(vm.Rails, r => Assert.Equal(7, r.Items.Count));
        Assert.NotNull(vm.Featured);
        Assert.All(asked, Assert.Null);
    }

    private sealed class PagedCatalog : ICatalogClient
    {
        public int Calls;
        public Task<VideoPage> ListVideosAsync(VideoQuery q, CancellationToken ct = default)
        {
            if (q.Category != null || q.Sort != VideoSort.Date) return Task.FromResult(new VideoPage(Array.Empty<Video>(), null));
            Calls++;
            return Task.FromResult(q.Cursor == null
                ? new VideoPage(new[] { new Video { Id = "pending", IsPublic = true, UploadStatus = "uploading" } }, "next")
                : new VideoPage(new[] { FakeCatalog.Ready("second-page") }, null));
        }

        public Task<Video> GetVideoAsync(string id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<SubtitleTrack>> GetSubtitleTracksAsync(string id, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<string> GetTextAsync(string url, CancellationToken ct = default) => throw new NotSupportedException();
    }

    [Fact]
    public async Task Short_page_follows_cursor()
    {
        var c = new PagedCatalog();
        var vm = new HomeViewModel(c, new Localizer("en"), new Navigator());
        await vm.LoadAsync();
        Assert.Equal(2, c.Calls);
        Assert.Equal("second-page", vm.Featured!.Id);
    }

    [Fact]
    public async Task No_content_is_empty_state()
    {
        var vm = new HomeViewModel(new FakeCatalog(), new Localizer("en"), new Navigator());
        await vm.LoadAsync();
        Assert.Equal(LoadState.Empty, vm.State);
    }

    [Fact]
    public async Task Open_navigates_to_watch()
    {
        var c = new FakeCatalog();
        c.Videos.Add(FakeCatalog.Ready("a"));
        var nav = new Navigator();
        var vm = new HomeViewModel(c, new Localizer("en"), nav);
        await vm.LoadAsync();
        vm.Open(vm.Featured!);
        Assert.Equal("a", Assert.IsType<Route.Watch>(nav.Current).VideoId);
        Assert.True(nav.Back());
        Assert.False(nav.Back());
    }
}

public class WatchViewModelTests
{
    private const string Master = "#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=800000,RESOLUTION=640x360\n360p/v.m3u8\n";
    private const string PlayUrl = "https://cdn/v/playlist.m3u8";

    private static (WatchViewModel Vm, FakePlayer Player, FakeSession Session, FakeCatalog Catalog) Make(string language = "ar")
    {
        var c = new FakeCatalog();
        var v = FakeCatalog.Ready("v", title: "Fallback");
        v.Title = new LocalizedText("Fallback", new Dictionary<string, string> { ["ar"] = "عنوان" });
        v.Chapters = new[] { new Chapter(0, 15, new LocalizedText("c1")), new Chapter(15, 30, new LocalizedText("c2")) };
        c.Videos.Add(v);
        c.Texts[PlayUrl] = Master;
        c.Tracks.Add(new SubtitleTrack("en", "English", "https://s/en", true));
        c.Tracks.Add(new SubtitleTrack("ar", "العربية", "https://s/ar", false));
        c.Texts["https://s/en"] = "WEBVTT\n\n00:00.000 --> 00:05.000\nHello\n";
        c.Texts["https://s/ar"] = "WEBVTT\n\n00:00.000 --> 00:05.000\nمرحبا\n";
        var p = new FakePlayer();
        var s = new FakeSession();
        return (new WatchViewModel(c, p, s, new Localizer(language)), p, s, c);
    }

    [Fact]
    public async Task Load_opens_auto_and_lists_qualities()
    {
        var (vm, p, s, _) = Make();
        await vm.LoadAsync("v");
        Assert.Equal(LoadState.Content, vm.State);
        Assert.Equal(new[] { "تلقائي", "٣٦٠ بكسل" }, vm.Qualities.Select(q => q.Label));
        Assert.Equal((PlayUrl, 0d, true), Assert.Single(p.Opened));
        Assert.Equal("عنوان", s.Title);
    }

    [Fact]
    public async Task Quality_change_keeps_position_and_paused_state()
    {
        var (vm, p, _, _) = Make();
        await vm.LoadAsync("v");
        p.Tick(42);
        p.Pause();
        vm.SelectQuality(vm.Qualities[1]);
        Assert.Equal(("https://cdn/v/360p/v.m3u8", 42d, false), p.Opened[^1]);
    }

    [Fact]
    public async Task No_caption_shows_over_a_video_that_is_still_starting()
    {
        var (vm, p, _, _) = Make("en");
        await vm.LoadAsync("v");
        p.Set(PlayerState.Loading);
        p.Tick(1);
        Assert.True(vm.IsStarting);
        Assert.Equal("", vm.Caption);

        p.Set(PlayerState.Playing);
        Assert.Equal("Hello", vm.Caption);

        // A video that fails never shows the caption it stopped on
        p.Set(PlayerState.Failed);
        Assert.Equal("", vm.Caption);
    }

    [Theory]
    [InlineData("ar", "مرحبا")]
    [InlineData("en", "Hello")]
    public async Task Subtitles_prefer_ui_language(string language, string expected)
    {
        var (vm, p, _, _) = Make(language);
        await vm.LoadAsync("v");
        p.Tick(1);
        Assert.Equal(expected, vm.Caption);
        p.Tick(6);
        Assert.Equal("", vm.Caption);
    }

    [Theory]
    [InlineData("en", "ar", "\u200fالمصدر: مؤسسة القرآن", "المصدر: مؤسسة القرآن، يُفتح في المتصفح")]
    [InlineData("ar", "en", "Source: Quran Foundation", "Source: Quran Foundation, opens in browser")]
    public async Task Caption_credit_follows_the_active_cue_and_opens_without_changing_playback(
        string uiLanguage, string trackLanguage, string creditLine, string accessibleName)
    {
        var (vm, player, _, catalog) = Make(uiLanguage);
        var track = catalog.Tracks.Single(t => t.Language == trackLanguage);
        catalog.Texts[track.Url] = $"WEBVTT\n\n00:01.000 --> 00:05.000\nVerse\n{creditLine}\n\n00:05.000 --> 00:08.000\nOther";
        var browser = new CaptionBrowser();

        await vm.LoadAsync("v");
        await vm.SelectSubtitleAsync(track);
        Assert.Null(vm.CaptionCredit);
        vm.OpenCaptionCredit(browser);
        Assert.Empty(browser.Opened);

        player.Tick(2);
        Assert.Equal("Verse", vm.Caption);
        Assert.Equal($"Verse\n{creditLine}", vm.PlainCaption);
        Assert.Equal(trackLanguage, vm.CaptionCredit?.Language);
        Assert.Equal(accessibleName, vm.CaptionCreditAccessibleName);
        vm.OpenCaptionCredit(browser);
        Assert.Equal(new Uri("https://quran.foundation/"), Assert.Single(browser.Opened));
        Assert.Equal(PlayerState.Playing, player.State);
        Assert.Equal(2, player.Position);

        player.Tick(5);
        Assert.Equal("Other", vm.Caption);
        Assert.Null(vm.CaptionCredit);
        player.Tick(2);
        Assert.NotNull(vm.CaptionCredit);
        await vm.SelectSubtitleAsync(null);
        Assert.Null(vm.CaptionCredit);
        Assert.Empty(vm.PlainCaption);
    }

    private sealed class CaptionBrowser : IBrowserLauncher
    {
        public List<Uri> Opened { get; } = new();
        public void Open(Uri uri) => Opened.Add(uri);
    }

    [Fact]
    public async Task Subtitles_off_clears_caption()
    {
        var (vm, p, _, _) = Make();
        await vm.LoadAsync("v");
        p.Tick(1);
        await vm.SelectSubtitleAsync(null);
        p.Tick(2);
        Assert.Equal("", vm.Caption);
    }

    [Fact]
    public async Task Chapter_tracks_position()
    {
        var (vm, p, _, _) = Make();
        await vm.LoadAsync("v");
        p.Tick(20);
        Assert.Equal("c2", vm.CurrentChapter!.Title.Fallback);
    }

    [Fact]
    public async Task Seek_clamps_and_skip_moves_ten_seconds()
    {
        var (vm, p, _, _) = Make();
        await vm.LoadAsync("v");
        p.Tick(5);
        vm.SkipBack();
        Assert.Equal(0, p.Position);
        vm.Seek(500);
        Assert.Equal(100, p.Position);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("ar")]
    public async Task The_right_arrow_seeks_forward_in_every_language(string language)
    {
        var (vm, p, _, _) = Make(language);
        await vm.LoadAsync("v");
        p.Tick(30);
        vm.SkipByArrow(right: true);
        Assert.Equal(40, p.Position);
        vm.SkipByArrow(right: false);
        vm.SkipByArrow(right: false);
        Assert.Equal(20, p.Position);
    }

    /// <summary>Every app's player keys go through the one rule: no shell turns them around for a language.</summary>
    [Fact]
    public void No_shell_skips_by_language()
    {
        var root = AppContext.BaseDirectory;
        while (!Directory.Exists(Path.Combine(root, "src"))) root = Path.GetDirectoryName(root)!;
        var lines = new[] { "AlUmmahNow.Linux", "AlUmmahNow.Windows", "AlUmmahNow.Tizen" }
            .SelectMany(app => Directory.EnumerateFiles(Path.Combine(root, "src", app), "*.cs", SearchOption.TopDirectoryOnly))
            .SelectMany(File.ReadAllLines).ToList();
        Assert.True(lines.Count(l => l.Contains("SkipByArrow", StringComparison.Ordinal)) >= 7);
        Assert.DoesNotContain(lines, l => l.Contains("IsRtl", StringComparison.Ordinal) && l.Contains("Skip", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Speed_is_applied()
    {
        var (vm, p, _, _) = Make();
        await vm.LoadAsync("v");
        vm.SelectSpeed(1.5);
        Assert.Equal(1.5, p.Rate);
    }

    [Theory]
    [InlineData(MediaCommand.Pause, PlayerState.Paused)]
    [InlineData(MediaCommand.Toggle, PlayerState.Paused)]
    public async Task Media_keys_control_player(MediaCommand command, PlayerState expected)
    {
        var (vm, p, s, _) = Make();
        await vm.LoadAsync("v");
        s.Raise(command);
        Assert.Equal(expected, p.State);
        Assert.Equal(expected, s.LastState);
        vm.Dispose();
        Assert.True(p.Stopped);
        Assert.True(s.Cleared);
    }

    [Fact]
    public async Task Missing_video_is_error_and_failed_player_flags()
    {
        var (vm, p, _, _) = Make();
        await vm.LoadAsync("nope");
        Assert.Equal(LoadState.Error, vm.State);
        await vm.LoadAsync("v");
        p.Set(PlayerState.Failed);
        Assert.True(vm.PlaybackFailed);
    }

    [Fact]
    public async Task Master_fetch_failure_still_plays_auto()
    {
        var (vm, p, _, c) = Make();
        c.Texts.Remove(PlayUrl);
        await vm.LoadAsync("v");
        Assert.Single(vm.Qualities);
        Assert.Single(p.Opened);
    }
}
