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
/// <param name="Id">Stays the same when the monitor is unplugged and comes back, and when others come and go</param>
public sealed record ScreenArea(string Id, PixelBox Work, double Scale, bool Primary)
{
    /// <summary>All of it, with the taskbar</summary>
    public PixelBox Whole { get; init; } = Work;
    /// <summary>What Windows calls the place it is connected at now (<c>\\.\DISPLAY1</c>)</summary>
    public string Device { get; init; } = "";
    /// <summary>Its maker's name for it; empty when it tells none</summary>
    public string Name { get; init; } = "";
    /// <summary>The screen of the laptop itself</summary>
    public bool BuiltIn { get; init; }
    /// <summary>From 1 (<see cref="WidgetScreens.Numbered"/>)</summary>
    public int Number { get; init; }
}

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
    /// <summary>The desktop's first column of icons, on the main screen: a widget comes over it only by hand</summary>
    public const int Icons = 80;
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
        var screen = WidgetScreens.Chosen(spot.Screen, screens);
        var (width, height) = PixelsOf(size, screen.Scale);
        var x = (int)Math.Round(spot.X * screen.Scale);
        var y = (int)Math.Round(spot.Y * screen.Scale);
        return Inside(new PixelBox(
            spot.FromRight ? screen.Work.Right - x - width : screen.Work.X + x,
            spot.FromBottom ? screen.Work.Bottom - y - height : screen.Work.Y + y,
            width, height), screen.Work);
    }

    /// <param name="followsMain">On the main screen it is saved as the main one's, whichever that is later</param>
    public static WidgetSpot SpotOf(PixelBox box, IReadOnlyList<ScreenArea> screens, bool followsMain = false)
    {
        var screen = ScreenOf(box, screens);
        var (left, right) = (box.X - screen.Work.X, screen.Work.Right - box.Right);
        var (top, bottom) = (box.Y - screen.Work.Y, screen.Work.Bottom - box.Bottom);
        return On(screen, followsMain, right < left, bottom < top, Math.Max(0, Math.Min(left, right)) / screen.Scale, Math.Max(0, Math.Min(top, bottom)) / screen.Scale);
    }

    internal static WidgetSpot On(ScreenArea screen, bool followsMain, bool fromRight, bool fromBottom, double x, double y)
    {
        var main = followsMain && screen.Primary;
        return new WidgetSpot
        {
            Screen = main ? "" : screen.Id, FromRight = fromRight, FromBottom = fromBottom, X = x, Y = y,
            Across = main ? null : (int)Math.Round(screen.Work.Width / screen.Scale), Down = main ? null : (int)Math.Round(screen.Work.Height / screen.Scale),
        };
    }

    /// <summary>The screen most of the box is on; the nearest when it is on none.</summary>
    public static ScreenArea ScreenOf(PixelBox box, IReadOnlyList<ScreenArea> screens) =>
        screens.OrderByDescending(s => Shared(box, s.Work)).ThenBy(s => Distance(box, s.Work)).First();

    /// <summary>The work area without the column of the desktop's icons, which are on the main screen.</summary>
    public static PixelBox BesideIcons(ScreenArea screen, bool iconsAtRight = false)
    {
        if (!screen.Primary) return screen.Work;
        var icons = (int)Math.Round(Icons * screen.Scale);
        return screen.Work with { X = screen.Work.X + (iconsAtRight ? 0 : icons), Width = screen.Work.Width - icons };
    }

    /// <summary>
    /// The first free place: columns from the screen's far side (the desktop's icons start at the other), top to bottom, each
    /// widget under the one before it. On a screen with no such place, one right against its edge or a neighbour will do, and
    /// then any gap between those that were put by hand. Null when the screen is full: widgets are never put over each other.
    /// </summary>
    /// <param name="from">The first column, a medium widget wide, to look in</param>
    public static PixelBox? NextFree(WidgetSize size, ScreenArea screen, IReadOnlyList<PixelBox> taken, bool iconsAtRight = false, int from = 0)
    {
        var (width, height) = PixelsOf(size, screen.Scale);
        int Px(int effective) => (int)Math.Round(effective * screen.Scale);
        screen = screen with { Work = BesideIcons(screen, iconsAtRight) };
        var (gap, margin, work) = (Px(Gap), Px(Margin), screen.Work);
        if (width > work.Width || height > work.Height) return null;
        var step = Px(Unit + Gap);
        foreach (var (slack, apart) in new[] { (0, gap - 1), (margin, 0) })
        {
            // Two small ones stand beside each other, as wide as the others: one alone in each row would leave a hole next to it
            var small = size == WidgetSize.Small;
            for (var column = small ? 2 * from : from; Fits(Across(small ? column : 2 * column)); column += small ? 2 : 1)
            {
                for (var y = work.Y + margin; y + height <= work.Bottom + slack; y += step)
                {
                    for (var i = 0; i < (small ? 2 : 1); i++)
                    {
                        var x = Across(small ? column + i : 2 * column);
                        if (!Fits(x)) continue;
                        var box = Inside(new PixelBox(x, y, width, height), work);
                        if (!taken.Any(t => t.Overlaps(box, apart))) return box;
                    }
                }
            }

            int Across(int column) => iconsAtRight ? work.X + margin + column * step : work.Right - margin - width - column * step;
            bool Fits(int x) => x >= work.X - slack && x + width <= work.Right + slack;
        }

        return from > 0 ? null : Gaps(width, height, screen, taken).OrderBy(b => Tight(b, screen, taken)).ThenBy(b => iconsAtRight ? b.X : -b.X).ThenBy(b => b.Y).Select(b => (PixelBox?)b).FirstOrDefault();
    }

    /// <summary>The free place nearest to where a widget is: it, when it is over no other. Null when the screen is full.</summary>
    public static PixelBox? Clear(PixelBox box, ScreenArea screen, IReadOnlyList<PixelBox> taken) => !taken.Any(t => t.Overlaps(box)) ? box
        : Gaps(box.Width, box.Height, screen, taken, box).OrderBy(b => Tight(b, screen, taken)).ThenBy(b => Distance(b, box)).Select(b => (PixelBox?)b).FirstOrDefault();

    /// <summary>Right against a neighbour, without the usual gap: only where there is nothing better.</summary>
    private static bool Tight(PixelBox box, ScreenArea screen, IReadOnlyList<PixelBox> taken) => taken.Any(t => t.Overlaps(box, (int)Math.Round(Gap * screen.Scale) - 1));

    /// <summary>The free places beside the others and along the screen's margins.</summary>
    private static IEnumerable<PixelBox> Gaps(int width, int height, ScreenArea screen, IReadOnlyList<PixelBox> taken, PixelBox? near = null)
    {
        var (gap, margin, work) = ((int)Math.Round(Gap * screen.Scale), (int)Math.Round(Margin * screen.Scale), screen.Work);
        SortedSet<int> xs = [work.X + margin, work.Right - margin - width, work.X, work.Right - width], ys = [work.Y + margin, work.Bottom - margin - height, work.Y, work.Bottom - height];
        if (near is { } at)
        {
            xs.Add(at.X);
            ys.Add(at.Y);
        }

        foreach (var other in taken)
        {
            foreach (var x in new[] { other.Right + gap, other.X - gap - width, other.X, other.Right, other.X - width }) xs.Add(x);
            foreach (var y in new[] { other.Bottom + gap, other.Y - gap - height, other.Y, other.Bottom, other.Y - height }) ys.Add(y);
        }

        return from x in xs
            where x >= work.X && x + width <= work.Right
            from y in ys
            where y >= work.Y && y + height <= work.Bottom
            let box = new PixelBox(x, y, width, height)
            where !taken.Any(t => t.Overlaps(box))
            select box;
    }

    /// <summary>
    /// Places for a set, one group in as few columns as it takes, each under the one before: from the first column where no
    /// others stand between them and it spreads least. One that finds none is null.
    /// </summary>
    public static IReadOnlyList<PixelBox?> Together(IReadOnlyList<WidgetSize> sizes, ScreenArea screen, IReadOnlyList<PixelBox> taken, bool iconsAtRight = false)
    {
        IReadOnlyList<PixelBox?>? best = null;
        var least = (Missing: int.MaxValue, Between: int.MaxValue, Columns: int.MaxValue);
        var columns = Math.Max(1, (int)(screen.Work.Width / (screen.Scale * 2 * (Unit + Gap))) + 1);
        for (var from = 0; from < columns; from++)
        {
            var all = new List<PixelBox>(taken);
            var boxes = new List<PixelBox?>();
            foreach (var size in sizes)
            {
                var box = NextFree(size, screen, all, iconsAtRight, from);
                boxes.Add(box);
                if (box is { } found) all.Add(found);
            }

            var set = boxes.OfType<PixelBox>().ToList();
            if (set.Count == 0) continue;
            var (left, top) = (set.Min(b => b.X), set.Min(b => b.Y));
            var group = new PixelBox(left, top, set.Max(b => b.Right) - left, set.Max(b => b.Bottom) - top);
            var score = (sizes.Count - set.Count, taken.Count(t => t.Overlaps(group)), (int)Math.Ceiling(group.Width / (screen.Scale * 2 * (Unit + Gap))));
            if (score.CompareTo(least) < 0) (best, least) = (boxes, score);
        }

        return best ?? sizes.Select(_ => (PixelBox?)null).ToList();
    }

    /// <summary>
    /// Where all the widgets stand. Those with a box already keep it. Saved spots come next, first those whose own screen is there,
    /// so one that is a guest on the main screen never takes the place of another. The guests keep their arrangement where it fits.
    /// On a smaller or more scaled screen two can meet, and the second then takes the nearest free place. New ones fill the free places of the chosen screen. Where a
    /// screen is full the others are tried. Null for one there is no room for anywhere: it waits until there is.
    /// </summary>
    /// <param name="chosen">The screen for new ones; the main one when null</param>
    public static IReadOnlyList<PixelBox?> Lay(IReadOnlyList<(WidgetSize Size, WidgetSpot? Spot, PixelBox? Now)> widgets, IReadOnlyList<ScreenArea> screens, bool iconsAtRight = false, ScreenArea? chosen = null)
    {
        var boxes = widgets.Select(w => w.Now).ToArray();
        var first = chosen ?? Main(screens);
        var spots = Enumerable.Range(0, boxes.Length).Where(i => boxes[i] is null && widgets[i].Spot is not null).ToLookup(i => WidgetScreens.Away(widgets[i].Spot!.Screen, screens));
        Settle(spots[false].ToList());
        foreach (var guests in spots[true].GroupBy(i => widgets[i].Spot!.Screen, StringComparer.OrdinalIgnoreCase).Select(g => g.ToList()))
        {
            if (WidgetScreens.Together(guests.Select(i => (widgets[i].Size, widgets[i].Spot!)).ToList(), Main(screens), Taken(), iconsAtRight) is { } together)
                foreach (var (i, box) in guests.Zip(together)) boxes[i] = box;
            else Settle(guests);
        }

        for (var i = 0; i < boxes.Length; i++) boxes[i] ??= widgets[i].Spot is null ? Free(i, first) : null;
        return boxes;

        // Those that can stay where they were come before those that must give way
        void Settle(IReadOnlyList<int> some)
        {
            foreach (var i in some)
                if (Place(widgets[i].Spot!, widgets[i].Size, screens) is var box && !Taken().Any(t => t.Overlaps(box))) boxes[i] = box;
            foreach (var i in some.Where(i => boxes[i] is null))
            {
                var own = WidgetScreens.Chosen(widgets[i].Spot!.Screen, screens);
                boxes[i] = Clear(Place(widgets[i].Spot!, widgets[i].Size, screens), own, Taken()) ?? Free(i, own);
            }
        }

        List<PixelBox> Taken() => boxes.OfType<PixelBox>().ToList();
        PixelBox? Free(int i, ScreenArea own) => InTurn(screens, own, first).Select(s => NextFree(widgets[i].Size, s, Taken(), iconsAtRight)).FirstOrDefault(b => b is not null);
    }

    /// <summary>The screens in the order they are tried: these, then the main one, then the others.</summary>
    public static IEnumerable<ScreenArea> InTurn(IReadOnlyList<ScreenArea> screens, params ScreenArea[] before) => before.Append(Main(screens)).Concat(screens).DistinctBy(s => s.Id);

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
