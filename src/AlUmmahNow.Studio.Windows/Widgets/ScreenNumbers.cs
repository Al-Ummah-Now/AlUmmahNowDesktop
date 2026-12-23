using System.Runtime.InteropServices;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.Studio.Widgets;
using AlUmmahNow.Studio.Widgets.Drawing;
using static AlUmmahNow.Studio.WindowsApp.Widgets.Win32;

namespace AlUmmahNow.Studio.WindowsApp.Widgets;

/// <summary>
/// A large number on each monitor for three seconds, to see which is which. Windows of its own on a thread of its own, so it also
/// works before the first widget; clicks go through them, and nothing loses the keyboard.
/// </summary>
internal static class ScreenNumbers
{
    private const uint Shown = 3_000;
    private static readonly Logger Logger = Log.For("widgets");
    private static readonly object Gate = new();

    /// <summary>The thread that shows them now; a second press ends the first showing</summary>
    private static uint _thread;

    public static void Show(IReadOnlyList<ScreenArea> screens, Localizer l)
    {
        var thread = new Thread(() =>
        {
            try { Run(screens, l); }
#pragma warning disable CA1031
            catch (Exception ex) { Logger.Error("the screens' numbers could not be shown", ex); }
#pragma warning restore CA1031
        }) { IsBackground = true, Name = "screen-numbers" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    private static void Run(IReadOnlyList<ScreenArea> screens, Localizer l)
    {
        const nint perMonitorV2 = -4;
        SetThreadDpiAwarenessContext(perMonitorV2);
        // A thread has a queue once it asks for one, and another press may end this showing at once
        PeekMessageW(out _, 0, 0, 0, 0);
        lock (Gate)
        {
            if (_thread != 0) PostThreadMessageW(_thread, WM_QUIT, 0, 0);
            _thread = GetCurrentThreadId();
        }

        var windows = new List<nint>();
        try
        {
            foreach (var screen in screens)
            {
                var box = ScreenNumberPainter.Place(screen);
                var window = CreateWindowExW(WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST, "Static", WidgetScreenWords.Numbered(screen, l), WS_POPUP, box.X, box.Y, 1, 1, 0, 0, GetModuleHandleW(null), 0);
                if (window == 0) throw new System.ComponentModel.Win32Exception();
                windows.Add(window);
                if (!LayeredPicture.Put(window, box, canvas => ScreenNumberPainter.Paint(canvas, l.Plain(screen.Number), box.Width)))
                    Logger.Warn($"a screen's number was not taken: {Marshal.GetLastWin32Error()}");
                ShowWindow(window, SW_SHOWNA);
            }
            var timer = SetTimer(0, 0, Shown, 0);
            while (GetMessageW(out var message, 0, 0, 0) > 0)
            {
                if (message.Id == WM_TIMER && (nuint)message.W == timer) break;
                DispatchMessageW(ref message);
            }
            KillTimer(0, timer);
        }
        finally
        {
            foreach (var window in windows) DestroyWindow(window);
            lock (Gate) if (_thread == GetCurrentThreadId()) _thread = 0;
        }
    }
}
