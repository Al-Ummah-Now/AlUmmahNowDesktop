namespace AlUmmahNow.Updates.Views;

/// <summary>
/// The Linux apps' own symbolic icons (<c>icons/aun-…-symbolic.svg</c>, copied from Adwaita 46; see
/// <c>src/Shared/Gtk/Icons/README.md</c>). The apps name only these, so no icon depends on the system's theme: Adwaita 50
/// has no <c>emblem-…</c> icons, and GTK drew its "image missing" page in place of likes and the shared emblem.
/// </summary>
public static class Icons
{
    /// <summary>Adds the app's icons to GTK's icon search path for the display (once, at startup).</summary>
    public static void Register(Gdk.Display display) =>
        Gtk.IconTheme.GetForDisplay(display).AddSearchPath(Path.Combine(AppContext.BaseDirectory, "icons"));

    /// <summary>
    /// The icon names on screen under <paramref name="root"/> that GTK cannot find, so draws its "image missing" page
    /// for (CI's scenes fail on any).
    /// </summary>
    public static string Missing(Gtk.Widget root)
    {
        var theme = Gtk.IconTheme.GetForDisplay(root.GetDisplay());
        var missing = new SortedSet<string>(StringComparer.Ordinal);
        void Walk(Gtk.Widget widget)
        {
            if (!widget.GetMapped()) return;
            if (widget is Gtk.Image image && image.GetStorageType() == Gtk.ImageType.IconName && image.GetIconName() is { Length: > 0 } name
                && !theme.HasIcon(name))
                missing.Add(name);
            for (var child = widget.GetFirstChild(); child != null; child = child.GetNextSibling()) Walk(child);
        }

        Walk(root);
        return string.Join(",", missing);
    }
}
