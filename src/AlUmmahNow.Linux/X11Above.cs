using System.Runtime.InteropServices;

namespace AlUmmahNow.Linux;

/// <summary>GTK4 has no keep-above API. Ask an X11 window manager via EWMH after mapping.
/// Never call the X11 backend for a Wayland surface, even when XWayland sets DISPLAY.</summary>
internal static class X11Above
{
    public static void Request(Gtk.Window window)
    {
        var surface = window.GetSurface();
        if (surface == null) return;
        var handle = surface.Handle.DangerousGetHandle();
        var type = g_type_from_name("GdkX11Surface");
        if (type == 0 || g_type_check_instance_is_a(handle, type) == 0) return;
        var display = gdk_x11_display_get_xdisplay(window.GetDisplay().Handle.DangerousGetHandle());
        var root = XDefaultRootWindow(display);
        // XClientMessageEvent within an XEvent (24 native longs). The first three fields
        // are int type, unsigned long serial and Bool send_event, each aligned to a word.
        var message = new nint[24];
        message[0] = 33; // ClientMessage
        message[3] = display;
        message[4] = gdk_x11_surface_get_xid(handle);
        message[5] = XInternAtom(display, "_NET_WM_STATE", 0);
        message[6] = 32;
        message[7] = 1; // _NET_WM_STATE_ADD
        message[8] = XInternAtom(display, "_NET_WM_STATE_ABOVE", 0);
        message[10] = 1; // request from an application
        XSendEvent(display, root, 0, (1 << 20) | (1 << 19), message);
    }

    [DllImport("libgobject-2.0.so.0")] private static extern nuint g_type_from_name(string name);
    [DllImport("libgobject-2.0.so.0")] private static extern int g_type_check_instance_is_a(nint instance, nuint type);
    [DllImport("libgtk-4.so.1")] private static extern nint gdk_x11_display_get_xdisplay(nint display);
    [DllImport("libgtk-4.so.1")] private static extern nint gdk_x11_surface_get_xid(nint surface);
    [DllImport("libX11.so.6")] private static extern nint XDefaultRootWindow(nint display);
    [DllImport("libX11.so.6")] private static extern nint XInternAtom(nint display, string name, int onlyIfExists);
    [DllImport("libX11.so.6")] private static extern int XSendEvent(nint display, nint target, int propagate, nint mask, nint[] message);
}
