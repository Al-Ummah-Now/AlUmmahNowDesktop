using AlUmmahNow.App.Demo;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.App.Media;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.ViewModels;
using Xunit;

namespace AlUmmahNow.App.Tests;

public class PictureInPictureTests
{
    [Fact]
    public void ClosingSkipsOlderPlayersWithoutStartingThem()
    {
        var navigator = new Navigator();
        navigator.Push(new Route.LiveList());
        navigator.Push(new Route.Live("stream"));
        navigator.Push(new Route.Watch("video"));
        var changes = 0;
        navigator.Changed += (_, _) => changes++;
        navigator.ClosePlayback();
        Assert.IsType<Route.LiveList>(navigator.Current);
        Assert.Equal(1, changes);
        navigator.Back();
        navigator.Replace(new Route.Watch("direct"));
        navigator.ClosePlayback();
        Assert.IsType<Route.Home>(navigator.Current);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MovingAndReturningKeepsTheSameSession(bool live)
    {
        var player = new FakePlayer();
        var watch = new WatchViewModel(new FakeCatalog(), player, new FakeSession(), new Localizer("ar"));
        watch.LoadStream("https://example.org/video", "Title", "Channel", null, live);
        if (!live) watch.SelectSpeed(1.5);
        player.Tick(37);
        watch.TogglePictureInPicture();
        Assert.True(watch.Pip.Active);
        watch.TogglePlay();
        Assert.True(watch.Pip.Active);
        watch.TogglePictureInPicture();
        Assert.False(watch.Pip.Active);
        Assert.Equal(PlayerState.Paused, player.State);
        Assert.Equal(37, player.Position);
        Assert.Equal(live ? 1 : 1.5, player.Rate);
        Assert.Single(player.Opened);
        watch.TogglePictureInPicture();
        watch.Dispose();
        Assert.False(watch.Pip.Active);
        Assert.True(player.Stopped);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CloseStopsOnlyCompactPlaybackAndPlayReopensTheSameVideo(bool live)
    {
        var player = new FakePlayer();
        var session = new FakeSession();
        using var watch = new WatchViewModel(new FakeCatalog(), player, session, new Localizer("en"));
        watch.LoadStream("https://example.org/video", "Title", "Channel", null, live);
        player.Tick(12);
        Assert.False(watch.ClosePictureInPicture());
        Assert.True(watch.IsPlaying);
        watch.TogglePictureInPicture();
        Assert.True(watch.ClosePictureInPicture());
        Assert.True(player.Stopped);
        Assert.False(watch.Pip.Active);
        Assert.False(watch.IsPlaying);
        Assert.Equal(0, watch.Position);
        Assert.Equal("Title", watch.Title);
        Assert.Equal(PlayerState.Idle, session.LastState);
        Assert.False(watch.ClosePictureInPicture());
        watch.SkipForward();
        Assert.Equal(live ? 0 : 10, watch.Position);
        watch.SkipBack();
        Assert.Equal(0, watch.Position);
        watch.Seek(5);
        if (live) session.Raise(MediaCommand.Play);
        else watch.TogglePlay();
        Assert.True(watch.IsPlaying);
        Assert.Equal(2, player.Opened.Count);
        Assert.Equal(("https://example.org/video", live ? 0d : 5d, true), player.Opened[1]);
    }

    [Theory]
    [InlineData("pip", true)]
    [InlineData("pip-return", false)]
    public async Task ReviewRequiresProgressWithTheSelectedCaption(string scene, bool compact)
    {
        var catalog = new FakeCatalog();
        catalog.Videos.Add(FakeCatalog.Ready("v"));
        var track = new SubtitleTrack("ar", "العربية", "https://example.org/ar", true);
        catalog.Tracks.Add(track);
        catalog.Texts[track.Url] = "WEBVTT\n\n00:00.000 --> 00:05.000\nمرحبا\n";
        var player = new FakePlayer();
        using var watch = new WatchViewModel(catalog, player, new FakeSession(), new Localizer("ar"));
        await watch.LoadAsync("v");
        await watch.SelectSubtitleAsync(track);
        var review = new PictureInPictureScene(scene);
        player.Tick(0.5);
        review.Sample(watch);
        Assert.False(review.Ready);
        Assert.True(watch.Pip.Active);
        Assert.Equal("مرحبا", watch.Caption);
        player.Tick(2);
        review.Sample(watch);
        Assert.Equal(compact, review.Ready);
        player.Tick(4);
        review.Sample(watch);
        Assert.True(review.Ready);
        Assert.Equal(compact, watch.Pip.Active);
        Assert.Same(track, watch.Subtitle);
        Assert.Equal("مرحبا", watch.Caption);
        Assert.Single(player.Opened);
    }

    [Theory]
    [InlineData(PlayerState.Idle)]
    [InlineData(PlayerState.Ended)]
    [InlineData(PlayerState.Failed)]
    public void TerminalStateReturnsOnceAndPreventsReentry(PlayerState state)
    {
        var pip = new PictureInPicture();
        var changes = 0;
        pip.Changed += () => changes++;
        pip.Toggle(PlayerState.Loading);
        pip.PlaybackChanged(PlayerState.Playing);
        pip.PlaybackChanged(state);
        pip.Toggle(state);
        pip.Return();
        Assert.False(pip.Active);
        Assert.Equal(2, changes);
    }

    [Theory]
    [InlineData(0, false, 384, 216)]
    [InlineData(0, true, 216, 384)]
    [InlineData(0.5625, false, 216, 384)]
    [InlineData(1.5, true, 384, 256)]
    [InlineData(1, false, 384, 384)]
    [InlineData(0.1, false, 180, 384)]
    public void UsesDecodedAspectBeforeFallback(double ratio, bool shorts, int width, int height) =>
        Assert.Equal((width, height), PictureInPicture.Size(ratio, shorts));
}
