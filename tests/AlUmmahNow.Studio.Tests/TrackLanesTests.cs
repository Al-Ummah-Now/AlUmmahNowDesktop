using AlUmmahNow.Studio.Timeline;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

public sealed class TrackLanesTests
{
    [Fact]
    public void VideoThenAudioUnderTheRulerAtTheFirstPicturesHeight()
    {
        var lanes = TrackLanes.Layout();
        Assert.Equal(new[] { LaneKind.Video, LaneKind.Audio }, lanes.Select(l => l.Kind));
        Assert.True(lanes[0].Top >= TimelineRuler.Height);
        Assert.All(lanes, l => Assert.Equal(54, l.Height));
        Assert.Equal(TrackLanes.Gap, lanes[1].Top - lanes[0].Bottom);
    }

    [Fact]
    public void TheTimelineEndsJustUnderItsLastLane()
    {
        var lanes = TrackLanes.Layout();
        var height = TrackLanes.Height(lanes);
        Assert.InRange(height - lanes[^1].Bottom, 0, 8);
    }

    [Fact]
    public void ABlocksNameAndLengthFitInside()
    {
        // Two lines of 13 and 11 px text.
        Assert.True(TrackLanes.NameTop + 18 <= TrackLanes.LengthTop);
        Assert.True(TrackLanes.LengthTop + 15 <= TrackLanes.ClipHeight);
    }

    [Theory]
    [InlineData(10, null)]
    [InlineData(51, LaneKind.Video)]
    [InlineData(100, LaneKind.Video)]
    [InlineData(118, LaneKind.Audio)]
    [InlineData(150, LaneKind.Audio)]
    [InlineData(400, null)]
    public void APointerFindsItsLane(double y, LaneKind? kind) =>
        Assert.Equal(kind, TrackLanes.At(TrackLanes.Layout(), y)?.Kind);
}
