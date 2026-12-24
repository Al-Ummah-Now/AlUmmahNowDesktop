using System.Runtime.InteropServices;

namespace AlUmmahNow.Updates.Views;

/// <summary>Says something to a screen reader that is nowhere the person is: a message that appeared, an action's answer.</summary>
public static class Announcer
{
    public static void Say(Gtk.Window window, string text, bool important = false)
    {
        // Once the window is there: before it, no screen reader listens
        GLib.Functions.IdleAdd(GLib.Constants.PRIORITY_LOW, () =>
        {
            if (IsHeard(window)) window.Announce(text, important ? Gtk.AccessibleAnnouncementPriority.High : Gtk.AccessibleAnnouncementPriority.Medium);
            return false;
        });
    }

    /// <summary>
    /// Whether the window's accessibility context is AT-SPI's. Without an accessibility bus GTK gives a stand-in, and GTK 4.14
    /// announces into it all the same: the app was gone with a segmentation fault (CI Linux runs its update scenes so).
    /// </summary>
    private static bool IsHeard(Gtk.Window window)
    {
        var context = gtk_accessible_get_at_context(window.Handle.DangerousGetHandle());
        if (context == IntPtr.Zero) return false;
        var isHeard = Marshal.PtrToStringUTF8(g_type_name_from_instance(context)) == "GtkAtSpiContext";
        g_object_unref(context);
        return isHeard;
    }

    [DllImport("libgtk-4.so.1")]
    private static extern IntPtr gtk_accessible_get_at_context(IntPtr accessible);

    [DllImport("libgobject-2.0.so.0")]
    private static extern IntPtr g_type_name_from_instance(IntPtr instance);

    [DllImport("libgobject-2.0.so.0")]
    private static extern void g_object_unref(IntPtr gobject);
}
