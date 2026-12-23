namespace AlUmmahNow.Studio.Widgets;

/// <summary>A rectangle in physical pixels of the whole desktop.</summary>
public readonly record struct PixelBox(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;

    public bool Overlaps(PixelBox other, int gap = 0) =>
        X < other.Right + gap && other.X < Right + gap && Y < other.Bottom + gap && other.Y < Bottom + gap;
}

/// <summary>One monitor: its work area (without the taskbar) and scaling (1.5 is 150%).</summary>
public sealed record ScreenArea(string Id, PixelBox Work, double Scale, bool Primary);

/// <summary>
/// Sizes and places of the widgets, without a window. Sizes sit on one grid, so any mix of them lines up: a medium one is two
/// small ones and the gap between them. Chosen for a 2560 × 1440 screen at 100%.
/// </summary>
public static class WidgetPlacer
{
    public const int Unit = 224;
    public const int Gap = 16;
    /// <summary>From the edge of the screen</summary>
    public const int Margin = 24;
    private const int SnapWithin = 14;

    public static (int Width, int Height) SizeOf(WidgetSize size) => size switch
    {
        WidgetSize.Small => (Unit, Unit),
        WidgetSize.Medium => (2 * Unit + Gap, Unit),
        _ => (2 * Unit + Gap, 2 * Unit + Gap),
    };

    public static (int Width, int Height) PixelsOf(WidgetSize size, double scale)
    {
        var (width, height) = SizeOf(size);
        return ((int)Math.Round(width * scale), (int)Math.Round(height * scale));
    }

    /// <summary>Where a saved spot is now. A screen that is gone gives way to the main one, and nothing ends off the screen.</summary>
    public static PixelBox Place(WidgetSpot spot, WidgetSize size, IReadOnlyList<ScreenArea> screens)
    {
        var screen = screens.FirstOrDefault(s => s.Id == spot.Screen) ?? Main(screens);
        var (width, height) = PixelsOf(size, screen.Scale);
        var x = (int)Math.Round(spot.X * screen.Scale);
        var y = (int)Math.Round(spot.Y * screen.Scale);
        return Inside(new PixelBox(
            spot.FromRight ? screen.Work.Right - x - width : screen.Work.X + x,
            spot.FromBottom ? screen.Work.Bottom - y - height : screen.Work.Y + y,
            width, height), screen.Work);
    }

    public static WidgetSpot SpotOf(PixelBox box, IReadOnlyList<ScreenArea> screens)
    {
        var screen = ScreenOf(box, screens);
        var (left, right) = (box.X - screen.Work.X, screen.Work.Right - box.Right);
        var (top, bottom) = (box.Y - screen.Work.Y, screen.Work.Bottom - box.Bottom);
        return new WidgetSpot
        {
            Screen = screen.Id,
            FromRight = right < left,
            FromBottom = bottom < top,
            X = Math.Max(0, Math.Min(left, right)) / screen.Scale,
            Y = Math.Max(0, Math.Min(top, bottom)) / screen.Scale,
        };
    }

    /// <summary>The screen most of the box is on; the nearest when it is on none.</summary>
    public static ScreenArea ScreenOf(PixelBox box, IReadOnlyList<ScreenArea> screens) =>
        screens.OrderByDescending(s => Shared(box, s.Work)).ThenBy(s => Distance(box, s.Work)).First();

    /// <summary>
    /// The first free place: columns from the screen's far side (the desktop's icons start at the other), top to bottom, each
    /// widget under the one before it. On a screen with no such place, one right against its edge or a neighbour will do.
    /// </summary>
    public static PixelBox NextFree(WidgetSize size, ScreenArea screen, IReadOnlyList<PixelBox> taken, bool iconsAtRight = false)
    {
        var (width, height) = PixelsOf(size, screen.Scale);
        int Px(int effective) => (int)Math.Round(effective * screen.Scale);
        var (gap, margin, work) = (Px(Gap), Px(Margin), screen.Work);
        var step = Px(Unit + Gap);
        foreach (var (slack, apart) in new[] { (0, gap - 1), (margin, 0) })
        {
            // Two small ones stand beside each other, as wide as the others: one alone in each row would leave a hole next to it
            var beside = size == WidgetSize.Small ? 2 : 1;
            for (var column = 0; Fits(Across(column)); column += beside)
            {
                for (var y = work.Y + margin; y + height <= work.Bottom + slack; y += step)
                {
                    for (var i = 0; i < beside; i++)
                    {
                        if (!Fits(Across(column + i))) continue;
                        var box = Inside(new PixelBox(Across(column + i), y, width, height), work);
                        if (!taken.Any(t => t.Overlaps(box, apart))) return box;
                    }
                }
            }

            int Across(int column) => iconsAtRight ? work.X + margin + column * step : work.Right - margin - width - column * step;
            bool Fits(int x) => x >= work.X - slack && x + width <= work.Right + slack;
        }
        // A full screen: on top of the others, a little apart, to be dragged where it should go
        var shift = Px(Gap) * (taken.Count + 1);
        return Inside(new PixelBox(work.X + shift, work.Y + shift, width, height), work);
    }

    /// <summary>
    /// Where all the widgets stand. Those with a box already keep it. Saved spots come next: on a smaller or more scaled screen two
    /// of them can meet, and the second then takes the next free place. New ones fill the free places of the main screen.
    /// </summary>
    public static IReadOnlyList<PixelBox> Lay(IReadOnlyList<(WidgetSize Size, WidgetSpot? Spot, PixelBox? Now)> widgets, IReadOnlyList<ScreenArea> screens, bool iconsAtRight = false)
    {
        var boxes = widgets.Select(w => w.Now).ToArray();
        for (var i = 0; i < boxes.Length; i++)
        {
            if (boxes[i] is not null || widgets[i].Spot is not { } spot) continue;
            var box = Place(spot, widgets[i].Size, screens);
            var taken = Taken();
            boxes[i] = taken.Any(t => t.Overlaps(box)) ? NextFree(widgets[i].Size, ScreenOf(box, screens), taken, iconsAtRight) : box;
        }
        for (var i = 0; i < boxes.Length; i++) boxes[i] ??= NextFree(widgets[i].Size, Main(screens), Taken(), iconsAtRight);
        return boxes.Select(b => b!.Value).ToList();

        List<PixelBox> Taken() => boxes.OfType<PixelBox>().ToList();
    }

    /// <summary>
    /// A dragged box, pulled to what it is close to: the margin or the edge of its screen, and the other widgets (in line with
    /// them, or beside them with the usual gap).
    /// </summary>
    public static PixelBox Snap(PixelBox box, ScreenArea screen, IReadOnlyList<PixelBox> others)
    {
        var within = SnapWithin * screen.Scale;
        var gap = (int)Math.Round(Gap * screen.Scale);
        var margin = (int)Math.Round(Margin * screen.Scale);
        var work = screen.Work;
        List<int> xs = [work.X + margin, work.Right - margin - box.Width, work.X, work.Right - box.Width];
        List<int> ys = [work.Y + margin, work.Bottom - margin - box.Height, work.Y, work.Bottom - box.Height];
        foreach (var other in others)
        {
            // Only a neighbour pulls: one at the other end of the screen has nothing to do with this row or column
            if (box.Y < other.Bottom + 2 * gap && other.Y < box.Bottom + 2 * gap) xs.AddRange([other.Right + gap, other.X - gap - box.Width, other.X, other.Right - box.Width]);
            if (box.X < other.Right + 2 * gap && other.X < box.Right + 2 * gap) ys.AddRange([other.Bottom + gap, other.Y - gap - box.Height, other.Y, other.Bottom - box.Height]);
        }
        return box with { X = Nearest(box.X, xs, within), Y = Nearest(box.Y, ys, within) };
    }

    /// <summary>The box moved inside the area, its top left corner first when it does not fit.</summary>
    public static PixelBox Inside(PixelBox box, PixelBox area) => box with
    {
        X = Math.Max(area.X, Math.Min(box.X, area.Right - box.Width)),
        Y = Math.Max(area.Y, Math.Min(box.Y, area.Bottom - box.Height)),
    };

    public static ScreenArea Main(IReadOnlyList<ScreenArea> screens) => screens.FirstOrDefault(s => s.Primary) ?? screens[0];

    private static int Nearest(int value, List<int> targets, double within)
    {
        var best = targets.MinBy(t => Math.Abs(t - value));
        return Math.Abs(best - value) <= within ? best : value;
    }

    private static long Shared(PixelBox a, PixelBox b) =>
        (long)Math.Max(0, Math.Min(a.Right, b.Right) - Math.Max(a.X, b.X)) * Math.Max(0, Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Y, b.Y));

    private static long Distance(PixelBox a, PixelBox b)
    {
        long dx = a.X + a.Width / 2 - (b.X + b.Width / 2), dy = a.Y + a.Height / 2 - (b.Y + b.Height / 2);
        return dx * dx + dy * dy;
    }
}
