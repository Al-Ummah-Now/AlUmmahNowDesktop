using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace AlUmmahNow.Studio.WindowsApp;

/// <summary>
/// The Videos filter bar's line (docs/studio/VIDEO-FILTERS.md §1): its children in order on the start side, the search
/// taking the room left (between <see cref="SearchMin"/> and <see cref="SearchMax"/>), and <see cref="End"/> on the end
/// side. Only when the chips do not fit beside a search at its least do the ones that do not fit go on to the next row.
/// The page's right-to-left direction mirrors it.
/// </summary>
internal sealed partial class FilterBarPanel : Panel
{
    public const double Spacing = 8;
    public const double SearchMin = 96;
    public const double SearchMax = 256;

    public FrameworkElement? Search { get; set; }
    public FrameworkElement? End { get; set; }

    /// <summary>CI: every control is on the first row.</summary>
    public bool OneLine { get; private set; } = true;

    private IEnumerable<UIElement> Line => Children.Where(c => c != End && c.Visibility == Visibility.Visible);

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var child in Children) child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return Place(availableSize.Width, arrange: false);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Place(finalSize.Width, arrange: true);
        return finalSize;
    }

    private Size Place(double room, bool arrange)
    {
        if (double.IsInfinity(room)) room = 4000;
        var end = End is { Visibility: Visibility.Visible } e ? e.DesiredSize.Width : 0;
        var fixedWidth = Line.Where(c => c != Search).Sum(c => c.DesiredSize.Width);
        var count = Line.Count() + (end > 0 ? 1 : 0);
        var gaps = Math.Max(0, count - 1) * Spacing;
        var search = Math.Clamp(room - fixedWidth - end - gaps, SearchMin, SearchMax);
        if (Search != null && Search.Visibility == Visibility.Visible) Search.Measure(new Size(search, double.PositiveInfinity));

        // The first row ends before the sort; later rows have the whole width
        var firstRoom = room - (end > 0 ? end + Spacing : 0);
        double x = 0, y = 0, rowHeight = 0, endHeight = End?.DesiredSize.Height ?? 0;
        var row = 0;
        foreach (var child in Line)
        {
            var width = child == Search ? search : child.DesiredSize.Width;
            var limit = row == 0 ? firstRoom : room;
            if (x > 0 && x + width > limit + 0.5)
            {
                y += Math.Max(rowHeight, row == 0 ? endHeight : 0) + Spacing;
                x = 0;
                rowHeight = 0;
                row++;
            }

            if (arrange) child.Arrange(new Rect(x, y, width, child.DesiredSize.Height));
            x += width + Spacing;
            rowHeight = Math.Max(rowHeight, child.DesiredSize.Height);
        }

        if (End is { Visibility: Visibility.Visible } last && arrange) last.Arrange(new Rect(room - end, 0, end, last.DesiredSize.Height));
        OneLine = row == 0;
        return new Size(room, y + Math.Max(rowHeight, row == 0 ? endHeight : 0));
    }
}
