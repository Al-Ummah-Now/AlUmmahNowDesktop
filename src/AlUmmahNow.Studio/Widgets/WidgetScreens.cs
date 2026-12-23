namespace AlUmmahNow.Studio.Widgets;

/// <summary>
/// The monitors as a person sees and chooses them: which is which, how they stand beside each other, and what goes where when
/// the widgets are sent to one. No windows, so all of it is tested on every system.
/// </summary>
public static class WidgetScreens
{
    /// <summary>
    /// The monitor of a saved id; null when it is not connected, and for the empty id, which is the main one whichever that is.
    /// Boards from before had Windows' display name (<c>\\.\DISPLAY1</c>), which is given out anew when monitors come and go:
    /// it is still understood, after the lasting ids.
    /// </summary>
    public static ScreenArea? Find(string? id, IReadOnlyList<ScreenArea> screens) => string.IsNullOrEmpty(id) ? null
        : screens.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase)) ?? screens.FirstOrDefault(s => string.Equals(s.Device, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Where the widgets go now: the chosen monitor, or the main one when none was chosen or it is not connected.</summary>
    public static ScreenArea Chosen(string? id, IReadOnlyList<ScreenArea> screens) => Find(id, screens) ?? WidgetPlacer.Main(screens);

    /// <summary>One was chosen and is not connected: what stands elsewhere meanwhile is not saved.</summary>
    public static bool Away(string? id, IReadOnlyList<ScreenArea> screens) => !string.IsNullOrEmpty(id) && Find(id, screens) is null;

    /// <summary>
    /// Numbered from left to right, and from the top where one is above the other. Windows Settings has numbers of its own, but no
    /// program can ask for them, and the ones in the display names are often others; so these can be shown on the screens.
    /// </summary>
    public static IReadOnlyList<ScreenArea> Numbered(IEnumerable<ScreenArea> screens) =>
        screens.OrderBy(s => s.Whole.X).ThenBy(s => s.Whole.Y).ThenBy(s => s.Id, StringComparer.Ordinal).Select((s, i) => s with { Number = i + 1 }).ToList();

    /// <summary>The monitors in their real arrangement, as large as this much room lets them be, in the middle of it.</summary>
    public static IReadOnlyList<(ScreenArea Screen, double X, double Y, double Width, double Height)> Picture(IReadOnlyList<ScreenArea> screens, double width, double height)
    {
        if (screens.Count == 0) return [];
        var (left, top) = (screens.Min(s => s.Whole.X), screens.Min(s => s.Whole.Y));
        var (across, down) = ((double)screens.Max(s => s.Whole.Right) - left, (double)screens.Max(s => s.Whole.Bottom) - top);
        var scale = Math.Min(width / across, height / down);
        var (x, y) = ((width - across * scale) / 2, (height - down * scale) / 2);
        return screens.Select(s => (s, x + (s.Whole.X - left) * scale, y + (s.Whole.Y - top) * scale, s.Whole.Width * scale, s.Whole.Height * scale)).ToList();
    }

    /// <summary>
    /// Places on another monitor for widgets that stand somewhere now. Those of one monitor go as one block, with their distances
    /// to each other, in the same corner as before; where the block does not fit, each goes to its own corner and then to the
    /// nearest free place. Those that are there already stay. None is put over another.
    /// </summary>
    /// <param name="widgets">Each with its place now, in real pixels</param>
    /// <param name="taken">Others that stay on that monitor</param>
    /// <param name="followsMain">Saved as "the main screen, whichever it is" (<see cref="WidgetPlacer.SpotOf"/>)</param>
    /// <returns>Their places, and whether there is room; one without room keeps the place it would like</returns>
    public static IReadOnlyList<(WidgetSpot Spot, bool Fits)> Move(
        IReadOnlyList<(WidgetSize Size, PixelBox Box)> widgets, IReadOnlyList<ScreenArea> screens, ScreenArea to, IReadOnlyList<PixelBox> taken, bool iconsAtRight = false, bool followsMain = false)
    {
        var boxes = new PixelBox?[widgets.Count];
        var wishes = new PixelBox[widgets.Count];
        var placed = taken.ToList();
        var groups = widgets.Select((w, i) => (w.Size, w.Box, Index: i, From: WidgetPlacer.ScreenOf(w.Box, screens))).GroupBy(w => w.From.Id)
            .OrderByDescending(g => g.Key == to.Id).ThenByDescending(g => g.Count()).Select(g => g.ToList()).ToList();
        foreach (var group in groups)
        {
            var from = group[0].From;
            if (from.Id != to.Id && Block(group.Select(w => (w.Size, w.Box)).ToList(), from, to, placed, iconsAtRight) is { } block)
            {
                foreach (var (widget, box) in group.Zip(block)) (boxes[widget.Index], wishes[widget.Index]) = (box, box);
                placed.AddRange(block);
                continue;
            }

            foreach (var widget in group)
            {
                var wish = wishes[widget.Index] = from.Id == to.Id ? widget.Box : WidgetPlacer.Place(OnScreen(WidgetPlacer.SpotOf(widget.Box, [from]), to), widget.Size, [to]);
                if (wish.Width > to.Work.Width || wish.Height > to.Work.Height || WidgetPlacer.Clear(wish, to, placed) is not { } box) continue;
                boxes[widget.Index] = box;
                placed.Add(box);
            }
        }

        return boxes.Select((box, i) => (WidgetPlacer.SpotOf(box ?? wishes[i], [to], followsMain), box is not null)).ToList();
    }

    private static WidgetSpot OnScreen(WidgetSpot spot, ScreenArea screen) => new() { Screen = screen.Id, FromRight = spot.FromRight, FromBottom = spot.FromBottom, X = spot.X, Y = spot.Y };

    /// <summary>
    /// Widgets whose monitor is not connected, as they stood to each other there, on the main screen for now. Null when they do not
    /// fit like that, or when it is not known how large that monitor was.
    /// </summary>
    internal static IReadOnlyList<PixelBox>? Together(IReadOnlyList<(WidgetSize Size, WidgetSpot Spot)> group, ScreenArea to, IReadOnlyList<PixelBox> placed, bool iconsAtRight)
    {
        if (group[^1].Spot is not { Across: > 0 and var across, Down: > 0 and var down }) return null;
        var gone = new ScreenArea(group[0].Spot.Screen, new PixelBox(0, 0, across, down), 1, false);
        return Block(group.Select(w => (w.Size, WidgetPlacer.Place(w.Spot, w.Size, [gone]))).ToList(), gone, to, placed, iconsAtRight);
    }

    /// <summary>All of them as they stand to each other; null when they do not fit there like that.</summary>
    private static List<PixelBox>? Block(IReadOnlyList<(WidgetSize Size, PixelBox Box)> group, ScreenArea from, ScreenArea to, IReadOnlyList<PixelBox> placed, bool iconsAtRight)
    {
        var (left, top) = (group.Min(w => w.Box.X), group.Min(w => w.Box.Y));
        var was = new PixelBox(left, top, group.Max(w => w.Box.Right) - left, group.Max(w => w.Box.Bottom) - top);
        int There(int pixels) => (int)Math.Round(pixels / from.Scale * to.Scale);
        // In the corner it is nearest to. One as high or as wide as the screen is at both ends: it belongs to the top, and to the side the widgets begin at
        var (toLeft, toRight, toTop, toBottom) = (was.X - from.Work.X, from.Work.Right - was.Right, was.Y - from.Work.Y, from.Work.Bottom - was.Bottom);
        var margin = (int)Math.Ceiling(WidgetPlacer.Margin * from.Scale);
        var fromRight = Math.Max(toLeft, toRight) <= margin ? !iconsAtRight : toRight < toLeft;
        var fromBottom = Math.Max(toTop, toBottom) > margin && toBottom < toTop;
        var (width, height, x, y) = (There(was.Width), There(was.Height), There(Math.Max(0, fromRight ? toRight : toLeft)), There(Math.Max(0, fromBottom ? toBottom : toTop)));
        // The column of the desktop's icons stays free where there is room beside it
        var free = WidgetPlacer.BesideIcons(to, iconsAtRight);
        var work = width <= free.Width ? free : to.Work;
        if (width > work.Width || height > work.Height) return null;
        var area = to with { Work = work };
        var wish = WidgetPlacer.Inside(new PixelBox(fromRight ? to.Work.Right - x - width : to.Work.X + x, fromBottom ? to.Work.Bottom - y - height : to.Work.Y + y, width, height), work);
        if (WidgetPlacer.Clear(wish, area, placed) is not { } block) return null;
        var boxes = group.Select(w =>
        {
            var (w1, h1) = WidgetPlacer.PixelsOf(w.Size, to.Scale);
            return WidgetPlacer.Inside(new PixelBox(block.X + There(w.Box.X - left), block.Y + There(w.Box.Y - top), w1, h1), work);
        }).ToList();
        // They may have stood over each other before, by hand
        return boxes.Select((b, i) => (b, i)).Any(one => boxes.Skip(one.i + 1).Concat(placed).Any(other => other.Overlaps(one.b))) ? null : boxes;
    }
}
