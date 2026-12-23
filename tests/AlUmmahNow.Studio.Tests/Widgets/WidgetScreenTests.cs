using AlUmmahNow.App.I18n;
using AlUmmahNow.Studio.Demo;
using AlUmmahNow.Studio.Widgets;
using Xunit;

namespace AlUmmahNow.Studio.Tests.Widgets;

/// <summary>The widgets on a monitor that was chosen: with one, two and three of them, in every arrangement and scaling.</summary>
public sealed class WidgetScreenTests : IDisposable
{
    private const WidgetSize S = WidgetSize.Small, M = WidgetSize.Medium, L = WidgetSize.Large;

    private readonly string _folder = Directory.CreateTempSubdirectory("widget-screens").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    internal static ScreenArea Monitor(string id, int x, int y, int width, int height, double scale = 1, bool main = false, string device = "") =>
        new(id, new PixelBox(x, y, width, height - (int)(48 * scale)), scale, main) { Whole = new PixelBox(x, y, width, height), Device = device, Name = "Name of " + id };

    private static readonly ScreenArea Main = Monitor("main", 0, 0, 2560, 1440, main: true, device: @"\\.\DISPLAY1");
    private static readonly ScreenArea Right = Monitor("right", 2560, 0, 2560, 1440, device: @"\\.\DISPLAY2");

    /// <summary>The second monitor, everywhere it can be and at every scaling; and a third beside them.</summary>
    public static TheoryData<int, int, int, int, double, bool> Others()
    {
        var data = new TheoryData<int, int, int, int, double, bool>();
        foreach (var (x, y, width, height) in new[] { (2560, 0, 2560, 1440), (-1920, 0, 1920, 1080), (300, -1080, 1920, 1080), (-3840, -700, 3840, 2160), (0, 1440, 1920, 1080), (-1440, -400, 1440, 2560) })
            foreach (var scale in new[] { 1, 1.5, 2 })
                foreach (var third in new[] { false, true }) data.Add(x, y, width, height, scale, third);
        return data;
    }

    private static List<ScreenArea> With(ScreenArea other, bool third) => third ? [Main, other, Monitor("far", 6000, -1200, 1080, 1920, 1.25)] : [Main, other];

    private static WidgetEntry At(WidgetKind kind, WidgetSize size, int x, int y, string? channel = null)
    {
        var (width, height) = WidgetPlacer.PixelsOf(size, 1);
        var entry = new WidgetEntry { Id = kind + (channel ?? ""), Kind = kind, Size = size, Spot = WidgetPlacer.SpotOf(new PixelBox(x, y, width, height), [Main, Right]) };
        if (channel is not null) entry.Channels["u1"] = channel;
        return entry;
    }

    private static WidgetBoard Own() => new() { Widgets = [At(WidgetKind.Subscribers, S, 2312, 24), At(WidgetKind.WatchTime, S, 2072, 24), At(WidgetKind.Views, M, 2072, 264)] };

    private static List<PixelBox> Shown(WidgetBoard board, IReadOnlyList<ScreenArea> screens) => board.Boxes(board.Widgets, screens).OfType<PixelBox>().ToList();

    private static void Apart(IReadOnlyList<PixelBox> boxes)
    {
        for (var i = 0; i < boxes.Count; i++) Assert.DoesNotContain(boxes.Skip(i + 1), b => b.Overlaps(boxes[i]));
    }

    private static void AllOn(ScreenArea screen, IReadOnlyList<PixelBox> boxes) => Assert.All(boxes, b => Assert.Equal(b, WidgetPlacer.Inside(b, screen.Work)));

    private static string Places(WidgetBoard board) => string.Join(";", board.Widgets.Select(w => $"{w.Kind} {w.Size} {w.Spot?.Screen} {w.Spot?.FromRight} {w.Spot?.FromBottom} {w.Spot?.X} {w.Spot?.Y}"));

    // ---- Choosing one ----

    [Theory]
    [MemberData(nameof(Others))]
    public void They_keep_their_arrangement_on_the_chosen_screen(int x, int y, int width, int height, double scale, bool third)
    {
        var other = Monitor("other", x, y, width, height, scale);
        var screens = With(other, third);
        var board = Own();
        board.ChooseScreen("other", null, screens);

        var boxes = Shown(board, screens);
        Assert.Equal((3, "other", "Name of other"), (boxes.Count, board.Screen, board.ScreenName));
        AllOn(other, boxes);
        Apart(boxes);
        // In the same corner, at the same distances from each other
        Assert.InRange(boxes[0].Right, other.Work.Right - 24 * scale - 1, other.Work.Right - 24 * scale + 1);
        Assert.InRange(boxes[0].X - boxes[1].X, 240 * scale - 1, 240 * scale + 1);
        Assert.InRange(boxes[2].Y - boxes[0].Y, 240 * scale - 1, 240 * scale + 1);
        Assert.Equal(WidgetPlacer.PixelsOf(M, scale), (boxes[2].Width, boxes[2].Height));

        // Back again, they are where they were
        board.ChooseScreen(null, null, screens);
        Assert.Null(board.Screen);
        Assert.Equal([new(2312, 24, 224, 224), new(2072, 24, 224, 224), new(2072, 264, 464, 224)], Shown(board, screens));
    }

    [Fact]
    public void Those_dragged_to_several_screens_come_together_and_none_over_another()
    {
        var board = Own();
        board.Widgets.Add(At(WidgetKind.Live, M, 2560 + 2072, 24));
        board.ChooseScreen("right", null, [Main, Right]);

        var boxes = Shown(board, [Main, Right]);
        AllOn(Right, boxes);
        Apart(boxes);
        // The one that was there did not move; the others are still a group beside it
        Assert.Equal(new PixelBox(4632, 24, 464, 224), boxes[3]);
        Assert.Equal((240, 240), (boxes[0].X - boxes[1].X, boxes[2].Y - boxes[0].Y));
    }

    [Fact]
    public void New_ones_go_to_the_chosen_screen()
    {
        var board = Own();
        board.ChooseScreen("right", null, [Main, Right]);
        board.Widgets.Add(new WidgetEntry { Kind = WidgetKind.Top });
        AllOn(Right, Shown(board, [Main, Right]));
        Apart(Shown(board, [Main, Right]));
    }

    [Fact]
    public void Without_a_choice_new_ones_go_to_the_main_screen()
    {
        var board = new WidgetBoard { Widgets = [new WidgetEntry()] };
        Assert.Equal([new(2072, 24, 464, 224)], Shown(board, [Right, Main]));
    }

    [Fact]
    public void The_widgets_of_another_account_go_along()
    {
        var board = Own();
        var theirs = At(WidgetKind.Views, M, 2072, 504, "c1");
        theirs.Channels.Clear();
        theirs.Channels["u2"] = "c9";
        board.Widgets.Add(theirs);
        // This account sees one like it already, so theirs is not on the desktop now
        Assert.DoesNotContain(theirs, board.SeenBy("u1"));
        board.ChooseScreen("right", "u1", [Main, Right]);
        Assert.Equal("right", theirs.Spot!.Screen);
        AllOn(Right, [WidgetPlacer.Place(theirs.Spot, theirs.Size, [Main, Right])]);
    }

    [Fact]
    public void A_screen_that_is_not_there_cannot_be_chosen()
    {
        var board = Own();
        var before = Places(board);
        board.ChooseScreen("gone", null, [Main, Right]);
        Assert.Equal((null, before), (board.Screen, Places(board)));
    }

    [Fact]
    public void The_main_screen_is_whichever_is_main()
    {
        var board = Own();
        board.ChooseScreen(null, null, [Main, Right]);
        ScreenArea[] swapped = [Main with { Primary = false }, Right with { Primary = true }];
        AllOn(Right, Shown(board, swapped));

        // Chosen by itself, it is that monitor also when another becomes the main one
        board.ChooseScreen("main", null, [Main, Right]);
        AllOn(Main, Shown(board, swapped));
    }

    // ---- Little room ----

    [Fact]
    public void Where_not_all_fit_none_is_put_over_another_and_the_sizes_are_kept()
    {
        var small = Monitor("small", 2560, 0, 1366, 768, 1.5);
        var board = new WidgetBoard { Widgets = [At(WidgetKind.Views, L, 2072, 24), At(WidgetKind.Top, L, 1592, 24), At(WidgetKind.Audience, L, 1112, 24), At(WidgetKind.Live, M, 2072, 504)] };
        board.ChooseScreen("small", null, [Main, small]);

        // The main screen has the ones the small one has no room for
        var both = board.Boxes(board.Widgets, [Main, small]);
        Assert.DoesNotContain(null, both);
        Apart(both.OfType<PixelBox>().ToList());
        Assert.Contains(both, b => WidgetPlacer.ScreenOf(b!.Value, [Main, small]).Id == "small");
        Assert.All(board.Widgets, w => Assert.Equal("small", w.Spot!.Screen));

        // With that screen alone, the others wait: none is lost, and none is over another
        var alone = board.Boxes(board.Widgets, [small with { Primary = true }]);
        Assert.Contains(null, alone);
        Apart(alone.OfType<PixelBox>().ToList());
        Assert.Equal([L, L, L, M], board.Widgets.Select(w => w.Size));
        board.ChooseScreen(null, null, [Main, small]);
        AllOn(Main, Shown(board, [Main, small]));
        Assert.Equal(4, Shown(board, [Main, small]).Count);
    }

    // ---- Some of them ----

    [Theory]
    [MemberData(nameof(Others))]
    public void Some_go_together_and_beside_those_that_are_there(int x, int y, int width, int height, double scale, bool third)
    {
        var other = Monitor("other", x, y, width, height, scale);
        var screens = With(other, third);
        var board = Own();
        Assert.Empty(board.SendTo([nameof(WidgetKind.Subscribers)], other, null, screens));
        Assert.Empty(board.SendTo([nameof(WidgetKind.Subscribers), nameof(WidgetKind.Views)], other, null, screens));

        var boxes = Shown(board, screens);
        Apart(boxes);
        AllOn(other, [boxes[0], boxes[2]]);
        Assert.Equal(new PixelBox(2072, 24, 224, 224), boxes[1]);
        Assert.Null(board.Screen);
    }

    [Fact]
    public void Those_without_room_on_the_other_screen_stay_where_they_are()
    {
        var tiny = Monitor("tiny", 2560, 0, 500, 300);
        ScreenArea[] screens = [Main, tiny];
        var board = Own();
        board.Widgets.Add(new WidgetEntry { Id = "new", Kind = WidgetKind.Top });
        // Two small ones fit beside each other there, and nothing else
        Assert.Equal([WidgetKind.Views, WidgetKind.Top], board.SendTo(["Views", "Subscribers", "WatchTime", "new"], tiny, null, screens).Select(w => w.Kind));
        var boxes = Shown(board, screens);
        Apart(boxes);
        AllOn(tiny, boxes.Take(2).ToList());
        Assert.Equal(new PixelBox(2072, 264, 464, 224), boxes[2]);
        AllOn(Main, boxes.Skip(2).ToList());
        var before = Places(board);
        Assert.Single(board.SendTo(["Views"], tiny, null, screens));
        Assert.Equal(before, Places(board));
    }

    // ---- Unplugged, and back ----

    /// <summary>A place is kept from the nearest corner: on a taller main screen those from the lower half must not end at its foot, apart from the others.</summary>
    [Theory]
    [InlineData(1280, 1440, 1.25)]
    [InlineData(1920, 1080, 1)]
    [InlineData(2560, 1440, 1.5)]
    public void Unplugged_they_keep_their_arrangement(int width, int height, double scale)
    {
        var other = Monitor("other", 2560, 0, width, height, scale);
        var board = new WidgetBoard { Widgets = [At(WidgetKind.Views, M, 2072, 24), At(WidgetKind.Subscribers, S, 2312, 264), At(WidgetKind.Live, S, 2072, 264), At(WidgetKind.Channel, M, 2072, 504)] };
        var before = Shown(board, [Main]);
        board.ChooseScreen("other", "u1", [Main, other]);
        Assert.Contains(board.Widgets, w => w.Spot!.FromBottom);
        Assert.Contains(board.Widgets, w => !w.Spot!.FromBottom);

        var path = Path.Combine(_folder, "widgets.json");
        board.Save(path);
        Assert.Equal(before, Shown(WidgetBoard.Load(path), [Main]));

        // Not known in a board from before: they are on the main screen all the same, and apart
        foreach (var widget in board.Widgets) (widget.Spot!.Across, widget.Spot.Down) = (null, null);
        var boxes = Shown(board, [Main]);
        Assert.Equal(before.Count, boxes.Count);
        AllOn(Main, boxes);
        Apart(boxes);
    }

    [Theory]
    [MemberData(nameof(Others))]
    public void Unplugged_they_are_on_the_main_screen_and_back_in_their_own_places_with_it(int x, int y, int width, int height, double scale, bool third)
    {
        var other = Monitor("other", x, y, width, height, scale);
        var screens = With(other, third);
        var without = screens.Where(s => s.Id != "other").ToList();
        var board = Own();
        board.ChooseScreen("other", null, screens);
        // One stands on the main screen by hand, where the guests would like to be
        board.Widgets.Add(At(WidgetKind.Top, M, 2072, 24));
        var (saved, before) = (Places(board), Shown(board, screens));

        var guests = Shown(board, without);
        Assert.Equal(4, guests.Count);
        AllOn(Main, guests);
        Apart(guests);
        Assert.Equal(new PixelBox(2072, 24, 464, 224), guests[3]);
        Assert.Equal(("other", saved), (board.Screen, Places(board)));

        // It comes back in another place of the list, connected elsewhere
        var back = screens.AsEnumerable().Reverse().Select((s, i) => s with { Device = @"\\.\DISPLAY" + (7 + i) }).ToList();
        Assert.False(board.Adopt(back));
        Assert.Equal(before, Shown(board, back));
    }

    [Fact]
    public void Another_resolution_or_scaling_and_back_leaves_all_as_it_was()
    {
        var board = Own();
        board.ChooseScreen("right", null, [Main, Right]);
        var before = Shown(board, [Main, Right]);
        foreach (var changed in new[] { Right with { Scale = 2 }, Monitor("right", 2560, 0, 1280, 720), Monitor("right", 2560, 0, 1440, 2560, 1.5) })
        {
            var boxes = Shown(board, [Main, changed]);
            Assert.Equal(3, boxes.Count);
            Apart(boxes);
        }

        Assert.Equal(before, Shown(board, [Main, Right]));
    }

    // ---- What is saved ----

    [Fact]
    public void The_choice_is_there_after_a_restart()
    {
        var path = Path.Combine(_folder, "widgets.json");
        var board = Own();
        board.ChooseScreen("right", null, [Main, Right]);
        board.Save(path);
        var read = WidgetBoard.Load(path);
        Assert.Equal(("right", "Name of right", Places(board)), (read.Screen, read.ScreenName, Places(read)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("""
                "Screen":7,"ScreenName":["x",{"y":1}],
                """)]
    [InlineData("""
                "Screen":null,"ScreenName":"",
                """)]
    public void A_board_from_before_opens_with_each_widget_on_its_own_screen(string more)
    {
        var path = Path.Combine(_folder, "widgets.json");
        File.WriteAllText(path, "{" + more + """
            "Widgets":[{"Id":"a","Kind":"Top","Size":"Medium","Spot":{"Screen":"\\\\.\\DISPLAY1","FromRight":true,"X":24,"Y":24}},{"Id":"b","Kind":"Views","Size":"Small","Spot":{"Screen":"\\\\.\\DISPLAY2","FromRight":true,"X":24,"Y":24}}]}
            """);
        var board = WidgetBoard.Load(path);
        PixelBox[] places = [new(2072, 24, 464, 224), new(4872, 24, 224, 224)];
        Assert.Null(board.Screen);
        Assert.Equal(places, Shown(board, [Main, Right]));

        // The second monitor is away at the first start: its widget is not taken for another's
        Assert.True(board.Adopt([Main]));
        Assert.Equal(["", @"\\.\DISPLAY2"], board.Widgets.Select(w => w.Spot!.Screen));
        Assert.True(board.Adopt([Main, Right]));
        Assert.Equal(["", "right"], board.Widgets.Select(w => w.Spot!.Screen));
        Assert.False(board.Adopt([Main, Right]));
        // Windows has given the names the other way round
        Assert.Equal(places, Shown(board, [Main with { Device = Right.Device }, Right with { Device = Main.Device }]));
    }

    // ---- The picture, the numbers and the words ----

    [Fact]
    public void They_are_numbered_from_left_to_right_and_from_the_top()
    {
        ScreenArea[] screens = [Main, Right, Monitor("above", 0, -1080, 1920, 1080), Monitor("left", -1080, 200, 1080, 1920)];
        Assert.Equal([("left", 1), ("above", 2), ("main", 3), ("right", 4)], WidgetScreens.Numbered(screens).Select(s => (s.Id, s.Number)));
        Assert.Equal(WidgetScreens.Numbered(screens), WidgetScreens.Numbered(screens.Reverse()));
    }

    [Theory]
    [MemberData(nameof(Others))]
    public void The_picture_has_the_real_arrangement(int x, int y, int width, int height, double scale, bool third)
    {
        var screens = With(Monitor("other", x, y, width, height, scale), third);
        var picture = WidgetScreens.Picture(screens, 360, 150);
        Assert.All(picture, p => Assert.True(p.X >= -0.01 && p.Y >= -0.01 && p.X + p.Width <= 360.01 && p.Y + p.Height <= 150.01));
        var one = picture[0].Width / screens[0].Whole.Width;
        Assert.All(picture, p =>
        {
            Assert.Equal(p.Screen.Whole.Width * one, p.Width, 6);
            Assert.Equal(p.Screen.Whole.Height * one, p.Height, 6);
        });
        Assert.Equal(x * one, picture[1].X - picture[0].X, 6);
        Assert.Equal(y * one, picture[1].Y - picture[0].Y, 6);
        Assert.Empty(WidgetScreens.Picture([], 360, 150));
    }

    [Theory]
    [InlineData("en", "Screen 2, Desk 27, Main", "Desk 27, 2560 × 1440, Main", "Screen 1, Built-in screen", "Built-in screen, 1536 × 960")]
    [InlineData("ar", "الشاشة ٢، Desk 27، الرئيسية", "Desk 27، ٢٥٦٠ × ١٤٤٠، الرئيسية", "الشاشة ١، الشاشة المدمجة", "الشاشة المدمجة، ١٥٣٦ × ٩٦٠")]
    public void Each_is_called_by_its_number_its_name_and_its_size(string language, params string[] words)
    {
        var l = new Localizer(language);
        var screens = WidgetScreens.Numbered(DemoWidgets.Screens("two")!);
        string[] said = [WidgetScreenWords.Named(screens[1], l), WidgetScreenWords.About(screens[1], l), WidgetScreenWords.Named(screens[0], l), WidgetScreenWords.About(screens[0], l)];
        Assert.Equal(words, said);
        // A monitor that tells no name has only its number
        Assert.DoesNotContain(language == "ar" ? "، ،" : ", ,", WidgetScreenWords.Named(screens[1] with { Name = "", Primary = false }, l));
    }

    [Fact]
    public void The_demo_has_other_monitors_from_a_file_that_may_change()
    {
        Assert.Null(DemoWidgets.Screens(null));
        Assert.Equal(3, DemoWidgets.Screens("three")!.Count);
        var file = Path.Combine(_folder, "screens.txt");
        Assert.Empty(DemoWidgets.Screens(file)!);
        File.WriteAllLines(file, ["a|Desk|0|0|1280|1440|1|1", "b|Side|1280|0|1280|1440|1.25|0"]);
        var two = DemoWidgets.Screens(file, 1.5)!;
        Assert.Equal([("a", 1.5, true, 1392), ("b", 1.875, false, 1380)], two.Select(s => (s.Id, s.Scale, s.Primary, s.Work.Height)));
        File.WriteAllText(file, "a|Desk|0|0|x|1440|1|1");
        Assert.Empty(DemoWidgets.Screens(file)!);
    }
}
