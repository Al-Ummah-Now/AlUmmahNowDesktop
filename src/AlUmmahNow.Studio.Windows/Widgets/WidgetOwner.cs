using AlUmmahNow.CoreBridge;

namespace AlUmmahNow.Studio.WindowsApp.Widgets;

/// <summary>
/// One running Studio has the widgets. While it does, starting the app again brings its window up instead of a second copy,
/// which would put them on the desktop twice and use the account's session from two processes. Without widgets nothing
/// changes: Studio can be open more than once, as before.
/// </summary>
internal sealed class WidgetOwner : IDisposable
{
    private readonly EventWaitHandle _open;
    private readonly EventWaitHandle _board;
    private readonly EventWaitHandle _end = new(false, EventResetMode.ManualReset);

    private WidgetOwner(EventWaitHandle open, Action opened, Action boardChanged)
    {
        _open = open;
        _board = new EventWaitHandle(false, EventResetMode.AutoReset, NameOf("Board"));
        new Thread(() =>
        {
            WaitHandle[] all = [_end, _open, _board];
            for (int which; (which = WaitHandle.WaitAny(all)) != 0;) (which == 1 ? opened : boardChanged)();
            foreach (var handle in all) handle.Dispose();
        })
        { IsBackground = true, Name = "widget-owner" }.Start();
    }

    private static string NameOf(string what) => $@"Local\{AppBrand.WindowsStudioFolder}.Widgets.{what}";

    /// <summary>Null: another copy of the app has them.</summary>
    /// <param name="opened">The app was started again. On a thread of its own, as the other</param>
    /// <param name="boardChanged">Another copy changed what is on the desktop</param>
    public static WidgetOwner? Take(Action opened, Action boardChanged)
    {
        var open = new EventWaitHandle(false, EventResetMode.AutoReset, NameOf("Open"), out var isNew);
        if (isNew) return new WidgetOwner(open, opened, boardChanged);
        open.Dispose();
        return null;
    }

    public static bool IsTaken
    {
        get
        {
            if (!EventWaitHandle.TryOpenExisting(NameOf("Open"), out var there)) return false;
            there.Dispose();
            return true;
        }
    }

    /// <summary>Has the copy that shows the widgets come forward. False: there is none.</summary>
    public static bool OpenOther()
    {
        // Windows lets only the program in front hand that place on
        const int anyone = -1;
        Win32.AllowSetForegroundWindow(anyone);
        return Signal("Open");
    }

    public static bool TellBoardChanged() => Signal("Board");

    private static bool Signal(string what)
    {
        try
        {
            if (!EventWaitHandle.TryOpenExisting(NameOf(what), out var there)) return false;
            using (there) return there.Set();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    public void Dispose() => _end.Set();
}
