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
        var board = new WidgetBoard { Locked = true, ClickThrough = true, Opacity = 95 };
        board.Widgets.Add(new WidgetEntry
        {
            Kind = WidgetKind.Top, Size = WidgetSize.Large, Period = AnalyticsRangePreset.Days90, Channels = { ["u1"] = "c2" }, Spot = new WidgetSpot { Screen = "A", FromRight = true, X = 24, Y = 48 },
        });
        board.Widgets.Add(new WidgetEntry { Kind = WidgetKind.Top });
        board.Save(File1);
        var back = WidgetBoard.Load(File1);
        Assert.Equal((true, 95), (back.PassesClicks, back.Opacity));
        Assert.Equal(board.Widgets.Select(w => w.Id), back.Widgets.Select(w => w.Id));
        var top = back.Widgets[0];
        Assert.Equal((WidgetKind.Top, WidgetSize.Large, AnalyticsRangePreset.Days90, "c2", "A", true, 24d), (top.Kind, top.Size, top.Period, top.ChannelOf("u1"), top.Spot!.Screen, top.Spot.FromRight, top.Spot.X));
        Assert.Null(top.ChannelOf("u2"));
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
        File.WriteAllText(File1, """{"Opacity":3,"Widgets":[null,{"Id":"a","Kind":"Top","Size":"Small","Period":"AllTime","Channels":null},{"Id":"a","Kind":"Top","Size":"Large","Channels":{"u1":""}},{"Id":"","Kind":"Live","Size":"Large"}]}""");
        var board = WidgetBoard.Load(File1);
        Assert.Equal(WidgetBoard.LeastOpacity, board.Opacity);
        Assert.Equal([(WidgetKind.Top, WidgetSize.Medium), (WidgetKind.Top, WidgetSize.Large), (WidgetKind.Live, WidgetSize.Medium)], board.Widgets.Select(w => (w.Kind, w.Size)));
        Assert.All(board.Widgets, w => Assert.Equal((AnalyticsRangePreset.Days28, 0), (w.Period, w.Channels.Count)));
        Assert.Equal(3, board.Widgets.Select(w => w.Id).Where(id => id.Length > 0).Distinct().Count());
    }

    [Fact]
    public void A_desktop_from_before_keeps_its_widgets_and_each_gets_the_channel_and_the_period_they_all_had()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(File1)!);
        File.WriteAllText(File1, """
            {"Widgets":[{"Kind":"Views","Size":"Large","Spot":{"Screen":"A","FromRight":true,"X":24,"Y":24}},{"Kind":"Live","Size":"Small","Spot":null}],
             "Channels":{"u1":"c2"},"Period":"Days7","Locked":true,"Opacity":90,"Told":true}
            """);
        var board = WidgetBoard.Load(File1);
        Assert.Equal((true, 90, true), (board.Locked, board.Opacity, board.Told));
        Assert.Equal([(WidgetKind.Views, WidgetSize.Large, AnalyticsRangePreset.Days7, "c2"), (WidgetKind.Live, WidgetSize.Small, AnalyticsRangePreset.Days7, "c2")],
            board.Widgets.Select(w => (w.Kind, w.Size, w.Period, w.ChannelOf("u1")!)));
        // An account that chose none goes on following Studio
        Assert.All(board.Widgets, w => Assert.Null(w.ChannelOf("u2")));
        Assert.Equal(2, board.SeenBy("u2").Count);
        Assert.Equal((24d, true), (board.Widgets[0].Spot!.X, board.Widgets[0].Spot!.FromRight));

        // Saved, it is as if it had always been so
        var ids = board.Widgets.Select(w => w.Id).ToList();
        board.Save(File1);
        using var file = System.Text.Json.JsonDocument.Parse(File.ReadAllText(File1));
        Assert.False(file.RootElement.TryGetProperty("Channels", out _) || file.RootElement.TryGetProperty("Period", out _));
        Assert.Equal(ids, WidgetBoard.Load(File1).Widgets.Select(w => w.Id));
    }

    [Fact]
    public void Another_account_sees_no_repeats_of_what_was_placed_for_the_channels_of_the_first()
    {
        WidgetEntry For(WidgetKind kind, string? channel, AnalyticsRangePreset period = AnalyticsRangePreset.Days28) => new() { Kind = kind, Period = period, Channels = channel is null ? [] : new() { ["u1"] = channel } };
        var board = new WidgetBoard { Widgets = [For(WidgetKind.Views, "c1"), For(WidgetKind.Views, "c2"), For(WidgetKind.Views, "c2", AnalyticsRangePreset.Days7), For(WidgetKind.Top, "c1"), For(WidgetKind.Top, null)] };
        Assert.Equal(5, board.SeenBy("u1").Count);
        Assert.Equal(5, board.SeenBy(null).Count);
        // The one that always followed Studio is the one that stays
        Assert.Equal([board.Widgets[0], board.Widgets[2], board.Widgets[4]], board.SeenBy("u2"));
        board.Widgets[1].Channels["u2"] = "c9";
        Assert.Contains(board.Widgets[1], board.SeenBy("u2"));

        // The first account leaves the computer: nothing of it stays
        board.Widgets[1].Channels.Remove("u2");
        var kept = board.SeenBy("u2").ToList();
        Assert.True(board.Forget("u1"));
        Assert.Equal(kept, board.Widgets);
        Assert.All(board.Widgets, w => Assert.Empty(w.Channels));
        Assert.False(board.Forget("u1"));
    }

    // ---- Places ----

    private static readonly ScreenArea Wide = new("A", new PixelBox(0, 0, 2560, 1392), 1, true);
    private static readonly ScreenArea Side = new("B", new PixelBox(2560, 0, 1920, 1032), 1.5, false);

    [Fact]
    public void A_place_at_the_right_edge_stays_there_when_the_screen_changes()
    {
        var box = WidgetPlacer.NextFree(WidgetSize.Medium, Wide, [])!.Value;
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
        var boxes = WidgetPlacer.Lay(all, [Wide]).Select(b => b!.Value).ToList();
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
        var boxes = WidgetPlacer.Lay([(WidgetSize.Medium, null, null), (WidgetSize.Small, null, null), (WidgetSize.Small, null, null), (WidgetSize.Medium, null, null)], [Wide], iconsAtRight).Select(b => b!.Value).ToList();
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

    // ---- Many ----

    private static readonly ScreenArea Hd = new("A", new PixelBox(0, 0, 1920, 1032), 1, true);

    private static void Apart(IReadOnlyList<PixelBox> boxes, ScreenArea screen)
    {
        for (var i = 0; i < boxes.Count; i++)
        {
            Assert.Equal(boxes[i], WidgetPlacer.Inside(boxes[i], screen.Work));
            for (var k = 0; k < i; k++) Assert.False(boxes[i].Overlaps(boxes[k]), $"{i} and {k}: {boxes[i]} {boxes[k]}");
        }
    }

    [Theory]
    [InlineData(1920, 1032, 1)]
    [InlineData(1920, 1032, 1.25)]
    [InlineData(2560, 1392, 1)]
    [InlineData(2560, 1392, 1.5)]
    public void However_many_there_are_none_stands_over_another_and_a_full_screen_takes_no_more(int width, int height, double scale)
    {
        var screen = new ScreenArea("A", new PixelBox(0, 0, width, height), scale, true);
        var sizes = Enumerable.Range(0, 40).Select(i => (WidgetSize)(i * 7 % 3)).ToList();
        var boxes = WidgetPlacer.Lay(sizes.Select(s => (s, (WidgetSpot?)null, (PixelBox?)null)).ToList(), [screen]);
        Assert.Contains(null, boxes);
        var placed = boxes.OfType<PixelBox>().ToList();
        Apart(placed, screen);
        // Most of the screen beside the desktop's icons is used before one has to wait
        Assert.True(placed.Sum(b => (double)b.Width * b.Height) > 0.6 * (width - WidgetPlacer.Icons * scale) * height);
        // When one goes, the first that waited for a place of its size has it
        var waits = boxes.ToList().IndexOf(null);
        var leaves = sizes.Take(waits).ToList().IndexOf(sizes[waits]);
        var next = WidgetPlacer.Lay(sizes.Select((s, i) => (s, (WidgetSpot?)null, i == leaves ? null : boxes[i])).Where((_, i) => i != leaves).ToList(), [screen]);
        Assert.NotNull(next[waits - 1]);
        Apart(next.OfType<PixelBox>().ToList(), screen);
    }

    [Fact]
    public void One_the_main_screen_has_no_room_for_goes_to_the_other()
    {
        var full = new PixelBox(0, 0, Wide.Work.Width, Wide.Work.Height);
        var box = WidgetPlacer.Lay([(WidgetSize.Small, null, full), (WidgetSize.Medium, null, null)], [Wide, Side])[1]!.Value;
        Assert.Equal(box, WidgetPlacer.Inside(box, Side.Work));
    }

    [Fact]
    public void A_set_is_one_group_in_a_column_of_its_own()
    {
        var sizes = WidgetBoard.PartsOf(WidgetSet.Essential).Select(p => p.Size).ToList();
        var first = WidgetPlacer.Together(sizes, Wide, []).Select(b => b!.Value).ToList();
        // Two rows are free under the first group: the second one is not torn apart for them
        var second = WidgetPlacer.Together(sizes, Wide, first).Select(b => b!.Value).ToList();
        foreach (var group in new[] { first, second }) Assert.Equal(WidgetPlacer.SizeOf(WidgetSize.Medium).Width, group.Max(b => b.Right) - group.Min(b => b.X));
        Assert.Equal(first.Min(b => b.X) - WidgetPlacer.Gap, second.Max(b => b.Right));
        Apart([.. first, .. second], Wide);
    }

    [Fact]
    public void A_set_does_not_fill_the_holes_between_others()
    {
        // Two medium ones with a small one between them, which leaves room for another small one beside it
        List<PixelBox> others = [new(2072, 24, 464, 224), new(2312, 264, 224, 224), new(2072, 504, 464, 224)];
        var set = WidgetPlacer.Together(WidgetBoard.PartsOf(WidgetSet.Essential).Select(p => p.Size).ToList(), Wide, others).Select(b => b!.Value).ToList();
        Assert.Equal((1592, 2056), (set.Min(b => b.X), set.Max(b => b.Right)));
        Apart([.. others, .. set], Wide);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_desktops_icons_stay_free_on_the_main_screen(bool iconsAtRight)
    {
        var boxes = WidgetPlacer.Lay(Enumerable.Repeat((WidgetSize.Small, (WidgetSpot?)null, (PixelBox?)null), 60).ToList(), [Hd], iconsAtRight).OfType<PixelBox>().ToList();
        Assert.True(boxes.Count >= 28);
        Assert.All(boxes, b => Assert.True(iconsAtRight ? b.Right <= 1920 - WidgetPlacer.Icons : b.X >= WidgetPlacer.Icons));
        // By hand it goes there
        var over = new PixelBox(0, 0, 224, 224);
        Assert.Equal(over, WidgetPlacer.Lay([(WidgetSize.Small, WidgetPlacer.SpotOf(over, [Hd]), null)], [Hd], iconsAtRight)[0]);
    }

    [Fact]
    public void One_let_go_over_others_moves_to_the_nearest_free_place()
    {
        List<PixelBox> others = [new(100, 100, 464, 224), new(580, 100, 464, 224)];
        Assert.Equal(new PixelBox(110, 340, 464, 224), WidgetPlacer.Clear(new PixelBox(110, 250, 464, 224), Hd, others));
        var free = new PixelBox(1200, 500, 464, 224);
        Assert.Equal(free, WidgetPlacer.Clear(free, Hd, others));
        Assert.Null(WidgetPlacer.Clear(new PixelBox(10, 10, 464, 224), Hd, [new(0, 0, 1920, 1032)]));
    }
}
