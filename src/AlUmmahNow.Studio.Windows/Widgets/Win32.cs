using System.Runtime.InteropServices;

namespace AlUmmahNow.Studio.WindowsApp.Widgets;

/// <summary>The Windows calls the desktop widgets and their tray icon are made of. Only <see cref="DesktopWidgets"/>, <see cref="ScreenNumbers"/> and <see cref="Monitors"/> use them.</summary>
internal static class Win32
{
    public delegate nint WindowProc(nint window, uint message, nint w, nint l);
    public delegate void WinEventProc(nint hook, uint e, nint window, int obj, int child, uint thread, uint time);
    public delegate bool MonitorProc(nint monitor, nint dc, ref Rect rect, nint data);

    [StructLayout(LayoutKind.Sequential)]
    public struct Point { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    public struct Size { public int Width, Height; }

    [StructLayout(LayoutKind.Sequential)]
    public struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct WindowClass
    {
        public int Size;
        public uint Style;
        public nint Proc;
        public int ClassExtra, WindowExtra;
        public nint Instance, Icon, Cursor, Background;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Menu;
        [MarshalAs(UnmanagedType.LPWStr)] public string Name;
        public nint SmallIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Message
    {
        public nint Window;
        public uint Id;
        public nint W, L;
        public uint Time;
        public Point At;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct WindowPos
    {
        public nint Window, After;
        public int X, Y, Width, Height;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct MonitorInfo
    {
        public int Size;
        public Rect Whole, Work;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct BitmapInfo
    {
        public int Size, Width, Height;
        public short Planes, Bits;
        public int Compression, ImageSize, XPerMetre, YPerMetre, Used, Important, Colours;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct Blend { public byte Operation, Flags, Alpha, Format; }

    [StructLayout(LayoutKind.Sequential)]
    public struct TrackMouse
    {
        public int Size;
        public uint Flags;
        public nint Window;
        public uint Hover;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct TrayIcon
    {
        public int Size;
        public nint Window;
        public uint Id, Flags, Callback;
        public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public uint Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
        public uint InfoFlags;
        public Guid Guid;
        public nint BalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct DisplayDevice
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Text;
        public uint State;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct AdapterId { public uint Low; public int High; }

    /// <summary>From a picture (a source) to a monitor (a target). Only what is read has a name.</summary>
    [StructLayout(LayoutKind.Sequential, Size = 72)]
    public struct DisplayPath
    {
        public AdapterId SourceAdapter;
        public uint SourceId, SourceMode, SourceStatus;
        public AdapterId TargetAdapter;
        public uint TargetId;
    }

    /// <summary>Asked for because the call has to be given room for them; none is read.</summary>
    [StructLayout(LayoutKind.Sequential, Size = 64)]
    public struct DisplayMode { public uint Type; }

    [StructLayout(LayoutKind.Sequential)]
    public struct DisplayAsk
    {
        public int Type, Size;
        public AdapterId Adapter;
        public uint Id;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct DisplaySource
    {
        public DisplayAsk Ask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct DisplayTarget
    {
        public DisplayAsk Ask;
        public uint Flags, Technology;
        public ushort Maker, Product;
        public uint Connector;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Path;
    }

    public const uint WS_POPUP = 0x80000000;
    public const int WS_EX_TOPMOST = 0x8, WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_LAYERED = 0x80000, WS_EX_NOACTIVATE = 0x08000000;
    public const int GWL_EXSTYLE = -20;
    public const uint GW_HWNDPREV = 3;
    public static readonly nint HWND_BOTTOM = 1, HWND_TOPMOST = -1, HWND_NOTOPMOST = -2;
    public const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10, SWP_NOOWNERZORDER = 0x200;
    public const int SW_SHOWNA = 8;
    public const uint WM_NULL = 0, WM_QUIT = 0x12, WM_SETTINGCHANGE = 0x1A, WM_SETCURSOR = 0x20, WM_MOUSEACTIVATE = 0x21, WM_WINDOWPOSCHANGING = 0x46,
        WM_CONTEXTMENU = 0x7B, WM_DISPLAYCHANGE = 0x7E, WM_TIMER = 0x113, WM_MOUSEMOVE = 0x200, WM_LBUTTONDOWN = 0x201, WM_LBUTTONUP = 0x202,
        WM_LBUTTONDBLCLK = 0x203, WM_RBUTTONUP = 0x205, WM_CAPTURECHANGED = 0x215, WM_POWERBROADCAST = 0x218, WM_MOUSELEAVE = 0x2A3,
        WM_SYSCOLORCHANGE = 0x15, WM_WTSSESSION_CHANGE = 0x2B1, WM_APP = 0x8000;
    public const uint MF_SEPARATOR = 0x800, MF_CHECKED = 0x8, MF_GRAYED = 0x1, MF_POPUP = 0x10;
    public const uint TPM_RETURNCMD = 0x100, TPM_NONOTIFY = 0x80, TPM_RIGHTBUTTON = 0x2, TPM_LAYOUTRTL = 0x8000;
    public const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2, NIM_SETVERSION = 4;
    public const uint NIF_MESSAGE = 1, NIF_ICON = 2, NIF_TIP = 4, NIF_INFO = 0x10, NIF_SHOWTIP = 0x80;
    public const uint EVENT_SYSTEM_FOREGROUND = 3;

    /// <summary>GUID_CONSOLE_DISPLAY_STATE: 0 off, 1 on, 2 dimmed</summary>
    public static readonly Guid DisplayState = new("6fe69556-704a-47a0-8f24-c28d936fda47");

    [StructLayout(LayoutKind.Sequential)]
    public struct PowerSetting
    {
        public Guid Setting;
        public int Length;
        public int Data;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct HighContrast
    {
        public int Size, Flags;
        public nint Scheme;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern ushort RegisterClassExW(ref WindowClass c);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern nint CreateWindowExW(int exStyle, string className, string name, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint data);
    [DllImport("user32.dll")] public static extern bool DestroyWindow(nint window);
    [DllImport("user32.dll")] public static extern nint DefWindowProcW(nint window, uint message, nint w, nint l);
    [DllImport("user32.dll")] public static extern int GetMessageW(out Message message, nint window, uint min, uint max);
    [DllImport("user32.dll")] public static extern bool PeekMessageW(out Message message, nint window, uint min, uint max, uint remove);
    [DllImport("user32.dll")] public static extern bool PostThreadMessageW(uint thread, uint message, nint w, nint l);
    [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] public static extern bool TranslateMessage(ref Message message);
    [DllImport("user32.dll")] public static extern nint DispatchMessageW(ref Message message);
    [DllImport("user32.dll")] public static extern bool PostMessageW(nint window, uint message, nint w, nint l);
    [DllImport("user32.dll")] public static extern void PostQuitMessage(int code);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern uint RegisterWindowMessageW(string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool SetWindowTextW(nint window, string text);
    [DllImport("user32.dll")] public static extern bool ShowWindow(nint window, int command);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] public static extern int GetWindowLongW(nint window, int index);
    [DllImport("user32.dll")] public static extern int SetWindowLongW(nint window, int index, int value);
    [DllImport("user32.dll")] public static extern nint GetWindow(nint window, uint command);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] public static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassNameW(nint window, [Out] char[] name, int length);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] public static extern uint GetMessagePos();
    [DllImport("user32.dll")] public static extern nint LoadCursorW(nint instance, nint name);
    [DllImport("user32.dll")] public static extern nint SetCursor(nint cursor);
    [DllImport("user32.dll")] public static extern nint SetCapture(nint window);
    [DllImport("user32.dll")] public static extern bool ReleaseCapture();
    [DllImport("user32.dll")] public static extern short GetKeyState(int key);
    [DllImport("user32.dll")] public static extern bool TrackMouseEvent(ref TrackMouse track);
    [DllImport("user32.dll")] public static extern nuint SetTimer(nint window, nuint id, uint ms, nint proc);
    [DllImport("user32.dll")] public static extern bool KillTimer(nint window, nuint id);
    [DllImport("user32.dll")] public static extern nint SetWinEventHook(uint min, uint max, nint module, WinEventProc proc, uint process, uint thread, uint flags);
    [DllImport("user32.dll")] public static extern bool UnhookWinEvent(nint hook);
    [DllImport("user32.dll")] public static extern bool EnumDisplayMonitors(nint dc, nint clip, MonitorProc proc, nint data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool EnumDisplayDevicesW(string? device, uint index, ref DisplayDevice found, uint flags);
    [DllImport("user32.dll")] public static extern int GetDisplayConfigBufferSizes(uint which, out uint paths, out uint modes);
    [DllImport("user32.dll")] public static extern int QueryDisplayConfig(uint which, ref uint pathCount, [Out] DisplayPath[] paths, ref uint modeCount, [Out] DisplayMode[] modes, nint topology);
    [DllImport("user32.dll")] public static extern int DisplayConfigGetDeviceInfo(ref DisplaySource asked);
    [DllImport("user32.dll")] public static extern int DisplayConfigGetDeviceInfo(ref DisplayTarget asked);
    [DllImport("shcore.dll")] public static extern int GetDpiForMonitor(nint monitor, int type, out uint x, out uint y);
    // Known by their numbers only: a menu follows Windows' light or dark once its program says it may (1: allowed)
    [DllImport("uxtheme.dll", EntryPoint = "#135")] public static extern int SetPreferredAppMode(int mode);
    [DllImport("uxtheme.dll", EntryPoint = "#136")] public static extern void FlushMenuThemes();
    [DllImport("user32.dll")] public static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("user32.dll")] public static extern nint CreatePopupMenu();
    [DllImport("user32.dll")] public static extern bool DestroyMenu(nint menu);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool AppendMenuW(nint menu, uint flags, nint id, string? text);
    [DllImport("user32.dll")] public static extern bool SetMenuDefaultItem(nint menu, uint item, uint byPosition);
    [DllImport("user32.dll")] public static extern int TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint window, nint parameters);
    [DllImport("user32.dll")] public static extern bool DestroyIcon(nint icon);
    [DllImport("user32.dll")] public static extern nint LoadIconW(nint instance, nint name);
    [DllImport("user32.dll")] public static extern nint GetDC(nint window);
    [DllImport("user32.dll")] public static extern int ReleaseDC(nint window, nint dc);
    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool UpdateLayeredWindow(nint window, nint screen, ref Point to, ref Size size, nint source, ref Point from, uint key, ref Blend blend, uint flags);

    [DllImport("gdi32.dll")] public static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] public static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] public static extern nint CreateDIBSection(nint dc, ref BitmapInfo info, uint usage, out nint bits, nint section, uint offset);
    [DllImport("gdi32.dll")] public static extern nint SelectObject(nint dc, nint item);
    [DllImport("gdi32.dll")] public static extern bool DeleteObject(nint item);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] public static extern bool Shell_NotifyIconW(uint message, ref TrayIcon icon);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] public static extern uint ExtractIconExW(string file, int index, out nint large, out nint small, uint count);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern nint GetModuleHandleW(string? name);

    [DllImport("wtsapi32.dll")] public static extern bool WTSRegisterSessionNotification(nint window, int which);
    [DllImport("wtsapi32.dll")] public static extern bool WTSUnRegisterSessionNotification(nint window);
    [DllImport("user32.dll")] public static extern nint RegisterPowerSettingNotification(nint window, ref Guid setting, int flags);
    [DllImport("user32.dll")] public static extern bool UnregisterPowerSettingNotification(nint registration);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool SystemParametersInfoW(uint action, int size, ref HighContrast value, uint flags);
    [DllImport("user32.dll")] public static extern uint GetSysColor(int index);
    [DllImport("user32.dll")] public static extern bool AllowSetForegroundWindow(int process);

    /// <summary>Whether Windows' high contrast is on, and whether its windows are dark.</summary>
    public static (bool On, bool Dark) ContrastNow()
    {
        const uint get = 0x42;
        const int window = 5;
        var value = new HighContrast { Size = Marshal.SizeOf<HighContrast>() };
        var on = SystemParametersInfoW(get, value.Size, ref value, 0) && (value.Flags & 1) != 0;
        var colour = GetSysColor(window);
        return (on, (colour & 255) * 0.3 + (colour >> 8 & 255) * 0.59 + (colour >> 16 & 255) * 0.11 < 128);
    }

    public static string ClassOf(nint window)
    {
        var name = new char[64];
        return new string(name, 0, GetClassNameW(window, name, name.Length));
    }
}
