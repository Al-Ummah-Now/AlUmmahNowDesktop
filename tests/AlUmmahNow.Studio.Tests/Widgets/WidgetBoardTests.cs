using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Widgets;
using Xunit;

namespace AlUmmahNow.Studio.Tests.Widgets;

public sealed class WidgetBoardTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("widgets").FullName;
    private string File1 => Path.Combine(_folder, "deeper", "widgets.json");

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void What_was_chosen_comes_back()
    {
        var board = new WidgetBoard { Period = AnalyticsRangePreset.Days90, Locked = true, ClickThrough = true, Opacity = 95 };
        board.Channels["u1"] = "c2";
        board.Widgets.Add(new WidgetEntry { Kind = WidgetKind.Top, Size = WidgetSize.Large, Spot = new WidgetSpot { Screen = "A", FromRight = true, X = 24, Y = 48 } });
        board.Save(File1);
        var back = WidgetBoard.Load(File1);
        Assert.Equal((AnalyticsRangePreset.Days90, true, 95, "c2"), (back.Period, back.PassesClicks, back.Opacity, back.Channels["u1"]));
        var top = Assert.Single(back.Widgets);
        Assert.Equal((WidgetKind.Top, WidgetSize.Large, "A", true, 24d), (top.Kind, top.Size, top.Spot!.Screen, top.Spot.FromRight, top.Spot.X));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(File1)!));
    }

    [Theory]
    [InlineData("")]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("""{"Widgets":[{"Kind":"Costs"}]}""")]
    public void A_broken_file_is_an_empty_board(string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(File1)!);
        File.WriteAllText(File1, text);
        Assert.Empty(WidgetBoard.Load(File1).Widgets);
        Assert.Empty(WidgetBoard.Load(Path.Combine(_folder, "none.json")).Widgets);
    }

    [Fact]
    public void Values_out_of_range_are_put_right()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(File1)!);
        File.WriteAllText(File1, """{"Period":"AllTime","Opacity":3,"Channels":null,"Widgets":[null,{"Kind":"Top","Size":"Small"},{"Kind":"Top","Size":"Large"},{"Kind":"Live","Size":"Large"}]}""");
        var board = WidgetBoard.Load(File1);
        Assert.Equal(AnalyticsRangePreset.Days28, board.Period);
        Assert.Equal(WidgetBoard.LeastOpacity, board.Opacity);
        Assert.Empty(board.Channels);
        Assert.Equal([(WidgetKind.Top, WidgetSize.Medium), (WidgetKind.Live, WidgetSize.Medium)], board.Widgets.Select(w => (w.Kind, w.Size)));
    }

    // ---- Places ----

    private static readonly ScreenArea Wide = new("A", new PixelBox(0, 0, 2560, 1392), 1, true);
    private static readonly ScreenArea Side = new("B", new PixelBox(2560, 0, 1920, 1032), 1.5, false);

    [Fact]
    public void A_place_at_the_right_edge_stays_there_when_the_screen_changes()
    {
        var box = WidgetPlacer.NextFree(WidgetSize.Medium, Wide, []);
        Assert.Equal(Wide.Work.Right - WidgetPlacer.Margin, box.Right);
        var spot = WidgetPlacer.SpotOf(box, [Wide]);
        var smaller = Wide with { Work = new PixelBox(0, 0, 1920, 1032), Scale = 1.25 };
        var moved = WidgetPlacer.Place(spot, WidgetSize.Medium, [smaller]);
        Assert.Equal(1920 - (int)(WidgetPlacer.Margin * 1.25), moved.Right);
        Assert.Equal(WidgetPlacer.PixelsOf(WidgetSize.Medium, 1.25), (moved.Width, moved.Height));
    }

    [Fact]
    public void All_the_widgets_at_their_largest_find_places_that_do_not_overlap()
    {
        var all = Enum.GetValues<WidgetKind>().Select(k => (WidgetBoard.SizesOf(k)[^1], (WidgetSpot?)null, (PixelBox?)null)).ToList();
        var boxes = WidgetPlacer.Lay(all, [Wide]);
        for (var i = 0; i < boxes.Count; i++)
        {
            Assert.Equal(boxes[i], WidgetPlacer.Inside(boxes[i], Wide.Work));
            for (var k = 0; k < i; k++) Assert.False(boxes[i].Overlaps(boxes[k]), $"{i} and {k}");
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Small_ones_stand_side_by_side_and_leave_no_hole(bool iconsAtRight)
    {
        var boxes = WidgetPlacer.Lay([(WidgetSize.Medium, null, null), (WidgetSize.Small, null, null), (WidgetSize.Small, null, null), (WidgetSize.Medium, null, null)], [Wide], iconsAtRight);
        Assert.Equal(boxes[1].Y, boxes[2].Y);
        Assert.Equal(boxes[0].X, Math.Min(boxes[1].X, boxes[2].X));
        Assert.Equal(boxes[0].Right, Math.Max(boxes[1].Right, boxes[2].Right));
        Assert.Equal((boxes[0].X, boxes[1].Bottom + WidgetPlacer.Gap), (boxes[3].X, boxes[3].Y));
    }

    [Fact]
    public void A_widget_whose_screen_is_gone_comes_to_the_main_one()
    {
        var spot = WidgetPlacer.SpotOf(new PixelBox(3000, 100, 696, 336), [Wide, Side]);
        Assert.Equal("B", spot.Screen);
        var box = WidgetPlacer.Place(spot, WidgetSize.Medium, [Wide]);
        Assert.Equal(box, WidgetPlacer.Inside(box, Wide.Work));
    }
}
