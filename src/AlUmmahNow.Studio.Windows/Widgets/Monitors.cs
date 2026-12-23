using System.Runtime.InteropServices;
#if DEMO_HOOKS
using AlUmmahNow.App.Demo;
using AlUmmahNow.Studio.Demo;
#endif
using AlUmmahNow.Studio.Widgets;
using static AlUmmahNow.Studio.WindowsApp.Widgets.Win32;

namespace AlUmmahNow.Studio.WindowsApp.Widgets;

/// <summary>
/// The monitors of this computer. A monitor is known by the path Windows gives the device itself, which stays the same when it is
/// unplugged and comes back and when others come and go; the display's name (<c>\\.\DISPLAY1</c>) does not.
/// </summary>
internal static class Monitors
{
    /// <summary>Numbered (<see cref="WidgetScreens.Numbered"/>). Empty for a moment while Windows changes them.</summary>
    /// <param name="textScale">Windows' "Text size": larger text makes the whole widget larger, up to where the biggest still fits a laptop's screen</param>
    public static IReadOnlyList<ScreenArea> Now(double textScale)
    {
        var text = Math.Clamp(textScale, 1, 1.5);
#if DEMO_HOOKS
        if (DemoHooks.Demo && DemoWidgets.Screens(DemoHooks.WidgetScreens, text) is { } demo) return WidgetScreens.Numbered(demo);
#endif
        return WidgetScreens.Numbered(Read(text));
    }

    /// <summary>In real pixels, whatever the calling thread's own scaling is.</summary>
    private static List<ScreenArea> Read(double text)
    {
        const nint perMonitorV2 = -4;
        var before = SetThreadDpiAwarenessContext(perMonitorV2);
        try
        {
            var names = Names();
            var screens = new List<ScreenArea>();
            EnumDisplayMonitors(0, 0, (nint monitor, nint _, ref Rect _, nint _) =>
            {
                var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
                if (!GetMonitorInfoW(monitor, ref info)) return true;
                var scale = GetDpiForMonitor(monitor, 0, out var dpi, out _) == 0 ? dpi / 96d : 1;
                var (name, builtIn) = names.GetValueOrDefault(info.Device, ("", false));
                screens.Add(new ScreenArea(LastingId(info.Device), Box(info.Work), scale * text, (info.Flags & 1) != 0) { Whole = Box(info.Whole), Device = info.Device, Name = name, BuiltIn = builtIn });
                return true;
            }, 0);
            return screens;
        }
        finally
        {
            if (before != 0) SetThreadDpiAwarenessContext(before);
        }
    }

    private static PixelBox Box(Rect rect) => new(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);

    /// <summary>The path of the monitor at this display; the display's own name where there is none, as over a remote connection.</summary>
    private static string LastingId(string device)
    {
        const uint asPath = 1, active = 1;
        var first = "";
        for (uint i = 0; ; i++)
        {
            var found = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
            if (!EnumDisplayDevicesW(device, i, ref found, asPath)) break;
            if (string.IsNullOrEmpty(found.Id)) continue;
            if ((found.State & active) != 0) return found.Id;
            if (first.Length == 0) first = found.Id;
        }
        return first.Length > 0 ? first : device;
    }

    /// <summary>What the makers call them, by the display's name. Without an answer they only have their numbers.</summary>
    private static Dictionary<string, (string Name, bool BuiltIn)> Names()
    {
        const uint active = 2, builtIn = 0x80000000, displayPortInside = 11, udiInside = 13;
        const int sourceName = 1, targetName = 2, changedMeanwhile = 122;
        var names = new Dictionary<string, (string, bool)>(StringComparer.OrdinalIgnoreCase);
        for (var attempt = 0; attempt < 3; attempt++)
        {
            if (GetDisplayConfigBufferSizes(active, out var pathCount, out var modeCount) != 0) return names;
            var paths = new DisplayPath[pathCount];
            var answer = QueryDisplayConfig(active, ref pathCount, paths, ref modeCount, new DisplayMode[modeCount], 0);
            if (answer == changedMeanwhile) continue;
            if (answer != 0) return names;
            foreach (var path in paths.Take((int)pathCount))
            {
                var source = new DisplaySource { Ask = new DisplayAsk { Type = sourceName, Size = Marshal.SizeOf<DisplaySource>(), Adapter = path.SourceAdapter, Id = path.SourceId } };
                var target = new DisplayTarget { Ask = new DisplayAsk { Type = targetName, Size = Marshal.SizeOf<DisplayTarget>(), Adapter = path.TargetAdapter, Id = path.TargetId } };
                if (DisplayConfigGetDeviceInfo(ref source) != 0 || DisplayConfigGetDeviceInfo(ref target) != 0) continue;
                // Two that show the same picture are one screen: the first of them names it
                names.TryAdd(source.Device, (target.Name?.Trim() ?? "", target.Technology is builtIn or displayPortInside or udiInside));
            }
            return names;
        }
        return names;
    }
}
