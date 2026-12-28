namespace AlUmmahNow.Updates.Views;

/// <summary>
/// Room for a scroll bar beside what scrolls: GTK draws an overlay bar on top of the content, at the end side (the left in
/// Arabic), and widens it under the pointer. Pages have the room in their margins (<c>Ui.Page</c>).
/// </summary>
public static class ScrollRoom
{
    /// <summary>The bar at its widest, with the pointer over it (libadwaita's 8 px between margins of 6).</summary>
    private const int Bar = 20;

    /// <summary>What scrolls in a dialog: the same room on both sides, so it stays in the middle whether it scrolls or not.</summary>
    public static T Dialog<T>(T content)
        where T : Gtk.Widget
    {
        content.SetMarginStart(Bar);
        content.SetMarginEnd(Bar);
        return content;
    }

    /// <summary>A list with a bar of its own, on a page or in a card: as wide as what is around it until there is a bar.</summary>
    public static void List(Gtk.ScrolledWindow area, Gtk.Widget content)
    {
        var own = content.GetMarginEnd();
        area.SetChild(content);
        WhileThereIsABar(area.GetVadjustment(), bar =>
        {
            var room = bar ? Bar : own;
            if (content.GetMarginEnd() != room) content.SetMarginEnd(room);
        });
    }

    /// <summary>A row that scrolls sideways, with room under it only while there is a bar.</summary>
    public static void Sideways(Gtk.ScrolledWindow row, Gtk.Widget content)
    {
        WhileThereIsABar(row.GetHadjustment(), bar =>
        {
            var under = bar ? Bar : 0;
            if (content.GetMarginBottom() != under) content.SetMarginBottom(under);
        });
    }

    /// <summary>The range changes while GTK lays out, and a margin set there can be lost: it is set right after.</summary>
    private static void WhileThereIsABar(Gtk.Adjustment? range, Action<bool> fit)
    {
        if (range == null) return;
        var waiting = false;
        range.OnChanged += (_, _) =>
        {
            if (waiting) return;
            waiting = true;
            GLib.Functions.IdleAdd(0, () =>
            {
                waiting = false;
                fit(range.GetUpper() - range.GetPageSize() > 1);
                return false;
            });
        };
    }

#if DEMO_HOOKS
    /// <summary>What lies under the widest scroll bar of what is on screen (CI's scenes ask), but for the app's own menu.</summary>
    public static string Covered(Gtk.Widget root, Gtk.Widget menu)
    {
        var found = new SortedSet<string>(StringComparer.Ordinal);
        void Areas(Gtk.Widget widget)
        {
            if (!widget.GetMapped() || widget == menu) return;
            if (widget is Gtk.ScrolledWindow area && area.GetChild() is { } content && area.GetVscrollbar() is { } bar && bar.GetVisible()
                && area.GetVadjustment() is { } down && down.GetUpper() - down.GetPageSize() > 1)
            {
                bar.AddCssClass("hovering");
                bar.Measure(Gtk.Orientation.Horizontal, -1, out _, out var wide, out _, out _);
                bar.RemoveCssClass("hovering");
                var (from, to) = area.GetDirection() == Gtk.TextDirection.Rtl ? (0, wide) : (area.GetWidth() - wide, area.GetWidth());
                Parts(content, area, from, to);
            }

            for (var child = widget.GetFirstChild(); child != null; child = child.GetNextSibling()) Areas(child);
        }

        void Parts(Gtk.Widget widget, Gtk.ScrolledWindow area, int from, int to)
        {
            // An open menu lies over the page and its bar
            if (!widget.GetMapped() || widget is Gtk.Popover) return;
            if (widget is Gtk.Label or Gtk.Button or Gtk.Entry or Gtk.Switch or Gtk.CheckButton or Gtk.DropDown
                && (widget as Gtk.Label)?.GetText() != "" && widget.ComputeBounds(area, out var at) && at.GetWidth() > 0
                && at.GetX() < to - 0.5 && at.GetX() + at.GetWidth() > from + 0.5
                && at.GetY() < area.GetHeight() && at.GetY() + at.GetHeight() > 0)
                found.Add((widget as Gtk.Label)?.GetText() ?? widget.GetType().Name);
            for (var child = widget.GetFirstChild(); child != null; child = child.GetNextSibling()) Parts(child, area, from, to);
        }

        Areas(root);
        return string.Join("; ", found.Take(8));
    }
#endif
}
