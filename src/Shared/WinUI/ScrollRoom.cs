using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace AlUmmahNow.Updates.Views;

/// <summary>
/// Room for a scroll bar beside what scrolls: a ScrollViewer draws its bar on top of the content, at the end side (the left in
/// Arabic). In a dialog the bar goes into the dialog's own padding: the content keeps its place and its width between the title
/// and the buttons, whether it scrolls or not.
/// </summary>
internal static class ScrollRoom
{
    /// <summary>From a dialog's content to its edge (ContentDialogPadding): the bar at its widest is 12.</summary>
    private const double InDialog = 24;

    /// <summary>The bar, and the outline of what has the keyboard.</summary>
    private const double Beside = 16;

    /// <summary>Outlines are drawn around a control, and a ScrollViewer cuts at its own edge.</summary>
    private const double Outline = 4;

    /// <summary>The scrolling area of a dialog.</summary>
    public static ScrollViewer Dialog(FrameworkElement content, double maxHeight = double.PositiveInfinity) => new()
    {
        Content = DialogPart(content),
        MaxHeight = maxHeight,
        Margin = new Thickness(-Outline, -Outline, -InDialog, -Outline),
        IsTabStop = false,
        HorizontalScrollMode = ScrollMode.Disabled,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
    };

    /// <summary>What <see cref="Dialog"/> shows in turn.</summary>
    public static FrameworkElement DialogPart(FrameworkElement content)
    {
        content.Margin = new Thickness(Outline, Outline, InDialog, Outline);
        return content;
    }

    /// <summary>A dialog whose content is not in a scrolling area yet: in a short window it scrolls, and the title and buttons stay.</summary>
    public static void Put(ContentDialog dialog)
    {
        if (dialog.Content is not FrameworkElement content || content is ScrollViewer) return;
        dialog.Content = null;
        dialog.Content = Dialog(content);
    }

    /// <summary>A list with a bar of its own, on a page or in a card: as wide as what is around it until there is a bar.</summary>
    public static ScrollViewer List(ScrollViewer area)
    {
        if (area.Content is not FrameworkElement content) return area;
        var own = content.Margin.Right;
        void Fit()
        {
            var room = area.ScrollableHeight > 0.5 ? Beside : own;
            if (content.Margin.Right != room) content.Margin = new Thickness(content.Margin.Left, content.Margin.Top, room, content.Margin.Bottom);
        }

        area.RegisterPropertyChangedCallback(ScrollViewer.ScrollableHeightProperty, (_, _) => Fit());
        area.Loaded += (_, _) => Fit();
        return area;
    }

    /// <summary>The same for a ListView, whose scrolling area is in its template.</summary>
    public static ListView List(ListView list)
    {
        ScrollViewer? area = null;
        void Fit()
        {
            var room = area?.ScrollableHeight > 0.5 ? Beside : 0;
            if (list.Padding.Right != room) list.Padding = new Thickness(0, 0, room, 0);
        }

        list.Loaded += (_, _) =>
        {
            var now = AreaIn(list);
            if (now != null && now != area)
            {
                area = now;
                area.RegisterPropertyChangedCallback(ScrollViewer.ScrollableHeightProperty, (_, _) => Fit());
            }

            Fit();
        };
        return list;
    }

    private static ScrollViewer? AreaIn(DependencyObject root)
    {
        if (root is ScrollViewer area) return area;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (AreaIn(VisualTreeHelper.GetChild(root, i)) is { } found) return found;
        return null;
    }

    /// <summary>A row that scrolls sideways, with room under it only while there is a bar.</summary>
    public static ScrollViewer Sideways(ScrollViewer row)
    {
        void Fit()
        {
            if (row.Content is not FrameworkElement content) return;
            var under = row.ScrollableWidth > 0.5 ? Beside : 0;
            if (content.Margin.Bottom != under) content.Margin = new Thickness(content.Margin.Left, content.Margin.Top, content.Margin.Right, under);
        }

        row.RegisterPropertyChangedCallback(ScrollViewer.ScrollableWidthProperty, (_, _) => Fit());
        row.Loaded += (_, _) => Fit();
        return row;
    }

#if DEMO_HOOKS
    /// <summary>What lies under a scroll bar on screen, on the page and in an open dialog (CI's scenarios ask).</summary>
    public static string Covered(FrameworkElement page)
    {
        var found = new List<string>();
        var roots = new List<DependencyObject> { page };
        if (page.XamlRoot is { } root) roots.AddRange(VisualTreeHelper.GetOpenPopupsForXamlRoot(root).Select(p => p.Child).OfType<UIElement>());
        foreach (var area in roots.SelectMany(Below).OfType<ScrollViewer>().Where(a => a.ActualHeight > 0 && Up<TextBox>(a) == null && Up<ComboBox>(a) == null && Up<ComboBoxItem>(a) == null))
        {
            foreach (var bar in Below(area).OfType<ScrollBar>().Where(b => Up<ScrollViewer>(b) == area && b.Visibility == Visibility.Visible && b.ActualWidth > 0 && b.ActualHeight > 0))
            {
                if (bar.Orientation == Orientation.Vertical ? area.ScrollableHeight <= 0.5 : area.ScrollableWidth <= 0.5) continue;
                if (area.Content is not DependencyObject content) continue;
                var taken = At(bar);
                foreach (var part in Below(content).OfType<FrameworkElement>().Where(e => e is TextBlock { Text.Length: > 0 } or TextBox or ButtonBase or ToggleSwitch or ComboBox && e.ActualWidth > 0 && Up<ScrollBar>(e) == null))
                {
                    var at = At(part);
                    at.Intersect(At(area));
                    if (at.IsEmpty) continue;
                    at.Intersect(taken);
                    if (!at.IsEmpty && at.Width > 0.5 && at.Height > 0.5) found.Add((part as TextBlock)?.Text ?? part.GetType().Name + " " + part.Name);
                }
            }
        }

        return string.Join("; ", found.Distinct().Take(8));
    }

    private static global::Windows.Foundation.Rect At(FrameworkElement e) => e.TransformToVisual(null).TransformBounds(new global::Windows.Foundation.Rect(0, 0, e.ActualWidth, e.ActualHeight));

    private static T? Up<T>(DependencyObject element)
        where T : DependencyObject
    {
        for (var up = VisualTreeHelper.GetParent(element); up != null; up = VisualTreeHelper.GetParent(up))
            if (up is T wanted) return wanted;
        return null;
    }

    /// <summary>Only what is shown.</summary>
    private static IEnumerable<DependencyObject> Below(DependencyObject root)
    {
        if (root is UIElement { Visibility: Visibility.Collapsed }) yield break;
        yield return root;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var e in Below(VisualTreeHelper.GetChild(root, i))) yield return e;
    }
#endif
}
