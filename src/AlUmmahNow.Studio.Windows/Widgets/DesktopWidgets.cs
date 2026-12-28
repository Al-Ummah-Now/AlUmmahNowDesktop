using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.Studio.Widgets;
using AlUmmahNow.Studio.Widgets.Drawing;
using SkiaSharp;
using static AlUmmahNow.Studio.WindowsApp.Widgets.Win32;

namespace AlUmmahNow.Studio.WindowsApp.Widgets;

/// <summary>What a person does on a widget or in a menu, and what Windows tells of. The desktop reports it; <see cref="WidgetService"/> does it. On the widgets' thread.</summary>
internal interface IWidgetCommands
{
    WidgetCenter Center { get; }
    Localizer Text { get; }
    WidgetPictures Pictures { get; }

    /// <summary>The app's theme</summary>
    bool Dark { get; }

    DateTimeOffset Now { get; }
    TimeZoneInfo? Zone { get; }

    void Do(WidgetPlace place, WidgetAction action, WidgetClip? clip);
    void ChooseScreen(string? id);
    void SendTo(IReadOnlyCollection<string> ids, ScreenArea screen);
    void OpenStudio(bool widgetsPage);
    void Quit();
}

/// <summary>
/// The widgets as windows on the Windows desktop, and the tray icon. WinUI's windows are opaque, so these are the system's own:
/// layered windows whose every pixel has its own transparency. They have a thread and a message loop of their own, so a busy
/// app never holds them up.
/// <para>
/// On the desktop they are the lowest windows: whatever moves them up in the order is refused (<c>WM_WINDOWPOSCHANGING</c>).
/// "Show desktop" (Win+D) lifts the desktop itself above every window; while it is there the widgets are lifted over it, and go
/// back down when another window comes to the front.
/// </para>
/// </summary>
internal sealed class DesktopWidgets : IDisposable
{
    private const uint SyncMessage = WM_APP + 1, TrayMessage = WM_APP + 2, QuitMessage = WM_APP + 3, BalloonMessage = WM_APP + 4, ScaleMessage = WM_APP + 5;
    private const uint TrayId = 1;
    private const nuint DesktopTimer = 1, MinuteTimer = 2, DisplayTimer = 3;

    /// <summary>The windows' classes, which CI finds them by.</summary>
    private static readonly string PieceClass = AppBrand.WindowsStudioFolder + "Widget", HubClass = AppBrand.WindowsStudioFolder + "Widgets";

    private static readonly Logger Logger = Log.For("widgets");

    private readonly IWidgetCommands _commands;
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _ready = new();
    private readonly ConcurrentQueue<(string Title, string Text)> _balloons = new();
    private readonly Dictionary<nint, Piece> _windows = [];
    // Held for as long as the system may call them
    private readonly WindowProc _pieceProc, _hubProc;
    private readonly WinEventProc _foregroundProc;

    private nint _hub;
    private nint _hook;
    private nint _power;
    private nint _icon;
    private uint _taskbarCreated;
    private bool _trayShown;
    private string _tip = "";
    private bool _raised, _stoodOnTop;
    private int _desktopLooks;
    private IReadOnlyList<ScreenArea> _screens = [];
    private WidgetScene _scene;
    private bool _dark, _contrast;

    public DesktopWidgets(IWidgetCommands commands)
    {
        _commands = commands;
        _scene = commands.Center.Scene;
        _pieceProc = PieceMessage;
        _hubProc = HubMessage;
        _foregroundProc = (_, _, _, _, _, _, _) => LookAtDesktop();
        _thread = new Thread(Run) { IsBackground = true, Name = "desktop-widgets" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        _ready.Wait(TimeSpan.FromSeconds(10));
    }

    /// <summary>The scene changed. Any thread.</summary>
    public void Sync() => Post(SyncMessage);

    /// <summary>Windows' text size changed. Any thread.</summary>
    public void Rescale() => Post(ScaleMessage);

    /// <summary>A short note from the tray icon. Any thread.</summary>
    public void Say(string title, string text)
    {
        _balloons.Enqueue((title, text));
        Post(BalloonMessage);
    }

    /// <summary>Takes the windows and the icon away, and waits for that: an icon left behind stays until the pointer passes over it.</summary>
    public void Dispose()
    {
        Post(QuitMessage);
        if (Thread.CurrentThread != _thread) _thread.Join(TimeSpan.FromSeconds(3));
    }

    private void Post(uint message)
    {
        if (_hub != 0) PostMessageW(_hub, message, 0, 0);
    }

    // ---- The thread ----

    private void Run()
    {
        try
        {
            const nint perMonitorV2 = -4;
            SetThreadDpiAwarenessContext(perMonitorV2);
            var instance = GetModuleHandleW(null);
            Register(PieceClass, _pieceProc, instance, doubleClicks: true);
            Register(HubClass, _hubProc, instance, doubleClicks: false);
            // Never shown. A message-only window would miss what the system tells every top-level one: displays, power, the taskbar's return
            _hub = CreateWindowExW(WS_EX_TOOLWINDOW, HubClass, "", WS_POPUP, 0, 0, 0, 0, 0, 0, instance, 0);
            if (_hub == 0) throw new System.ComponentModel.Win32Exception();
            _taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
            const int thisSession = 0;
            WTSRegisterSessionNotification(_hub, thisSession);
            var display = DisplayState;
            _power = RegisterPowerSettingNotification(_hub, ref display, 0);
            SetTimer(_hub, MinuteTimer, 30_000, 0);
            const uint outOfContext = 0;
            _hook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, 0, _foregroundProc, 0, 0, outOfContext);
        }
        catch (Exception ex)
        {
            Logger.Error("the desktop could not be prepared", ex);
            _hub = 0;
            _ready.Set();
            return;
        }
        _ready.Set();
        Guarded("the first scene", Match);
        while (GetMessageW(out var message, 0, 0, 0) > 0)
        {
            TranslateMessage(ref message);
            DispatchMessageW(ref message);
        }
        _hub = 0;
    }

    private static void Register(string name, WindowProc proc, nint instance, bool doubleClicks)
    {
        const uint dblClks = 0x8;
        var c = new WindowClass { Size = Marshal.SizeOf<WindowClass>(), Name = name, Proc = Marshal.GetFunctionPointerForDelegate(proc), Instance = instance, Style = doubleClicks ? dblClks : 0 };
        if (RegisterClassExW(ref c) == 0 && Marshal.GetLastWin32Error() is var error and not 1410) throw new System.ComponentModel.Win32Exception(error);
    }

    /// <summary>An exception must not leave through the system's code that called us: it would end the app.</summary>
    private static void Guarded(string what, Action act)
    {
        try { act(); }
        
#pragma warning disable CA1031
        catch (Exception ex) { Logger.Error(what + " failed", ex); }
#pragma warning restore CA1031
    }

    private nint HubMessage(nint window, uint message, nint w, nint l)
    {
        switch (message)
        {
            case SyncMessage:
                Guarded("a new scene", Match);
                return 0;
            case BalloonMessage:
                Guarded("a note", Balloons);
                return 0;
            case TrayMessage:
                Guarded("the tray", () => Tray((uint)(l & 0xFFFF)));
                return 0;
            case WM_DISPLAYCHANGE or WM_SETTINGCHANGE or WM_SYSCOLORCHANGE or ScaleMessage:
                // Resolution, scaling, text size, a monitor or the taskbar changed: each goes back to its own corner
                Guarded("new displays", () =>
                {
                    LookAtScreens(again: message == WM_DISPLAYCHANGE);
                    // Windows itself moves windows off a monitor that goes, and does so after it told of it
                    if (message == WM_DISPLAYCHANGE) SetTimer(_hub, DisplayTimer, 1_500, 0);
                });
                // High contrast came or went
                Guarded("the colours", () => { if (Colours() != (_dark, _contrast)) Match(); });
                break;
            case WM_POWERBROADCAST:
                Guarded("the power", () => Power((int)w, l));
                break;
            case WM_WTSSESSION_CHANGE:
                // Locked, or another person's turn at the computer: nobody sees them
                if (w is 7 or 2 or 4) Pause(WidgetPauses.Locked, true);
                else if (w is 8 or 1 or 3) Pause(WidgetPauses.Locked, false);
                return 0;
            case WM_TIMER when (nuint)w == MinuteTimer:
                // "in 5 minutes", "on air 12:04": words that change without news
                Guarded("the time", () =>
                {
                    // Not every dock and driver tells when a monitor comes back
                    LookAtScreens(again: false);
                    if (_commands.Center.Feed.Paused != WidgetPauses.None) return;
                    foreach (var piece in _windows.Values.Where(p => !p.Dragging)) Draw(piece, onlyNew: true);
                });
                return 0;
            case WM_TIMER when (nuint)w == DisplayTimer:
                Guarded("settled displays", () =>
                {
                    KillTimer(_hub, DisplayTimer);
                    LookAtScreens(again: true);
                });
                return 0;
            case WM_TIMER when (nuint)w == DesktopTimer:
                Guarded("the desktop", LookAgain);
                return 0;
            case QuitMessage:
                Guarded("leaving", Leave);
                PostQuitMessage(0);
                return 0;
            default:
                if (message == _taskbarCreated && _taskbarCreated != 0)
                {
                    _trayShown = false;
                    Guarded("the tray", () => TrayIcon(_scene.Places.Count > 0));
                }
                break;
        }
        return DefWindowProcW(window, message, w, l);
    }

    private void Power(int what, nint l)
    {
        const int suspend = 0x4, resumeSuspend = 0x7, resume = 0x12, setting = 0x8013;
        switch (what)
        {
            case suspend:
                Pause(WidgetPauses.Asleep, true);
                break;
            case resume or resumeSuspend:
                Pause(WidgetPauses.Asleep, false);
                LookAtScreens(again: false);
                break;
            case setting when Marshal.PtrToStructure<PowerSetting>(l) is var state && state.Setting == DisplayState:
                Pause(WidgetPauses.ScreenOff, state.Data == 0);
                break;
        }
    }

    /// <summary>When the monitors are others now, the new scene that follows puts each widget at its place.</summary>
    /// <param name="again">Puts and draws them again also when nothing changed: Windows may have moved their windows</param>
    private void LookAtScreens(bool again)
    {
        if (_commands.Center.LookAtScreens() || !again) return;
        foreach (var piece in _windows.Values) piece.Drawn = null;
        Match();
    }

    private void Pause(WidgetPauses why, bool on) => Ui.Observe(_commands.Center.Feed.PauseAsync(why, on), "pause widgets");

    private void Leave()
    {
        WTSUnRegisterSessionNotification(_hub);
        if (_power != 0) UnregisterPowerSettingNotification(_power);
        if (_hook != 0) UnhookWinEvent(_hook);
        foreach (var piece in _windows.Values.ToList()) Close(piece);
        TrayIcon(false);
        if (_icon != 0) DestroyIcon(_icon);
        DestroyWindow(_hub);
    }

    // ---- The scene ----

    /// <summary>One widget's window.</summary>
    private sealed class Piece(WidgetPlace place)
    {
        /// <summary>What it is, and what it shows</summary>
        public WidgetPlace Place = place;
        public nint Window;
        public WidgetSize Size;
        public WidgetSpot? Spot;
        /// <summary>The panel, without the room for its shadow</summary>
        public PixelBox Box;
        public double Scale = 1;
        public WidgetFace? Face;

        /// <summary>What its picture was made of</summary>
        public object? Drawn;
        /// <summary>The size it had, when it was given another</summary>
        public WidgetSize? Was;
        public bool Hover, Tracking, Pressed, Dragging;
        /// <summary>The place under the pointer: its number in <see cref="WidgetPainter.Targets"/>, or -1</summary>
        public int Hot = -1;
        public WidgetTarget? Down;
        /// <summary>Where the pointer took hold: on the screen, and of the panel</summary>
        public Point Grip;
        public (double X, double Y) Hold;
    }

    private void Match()
    {
        var before = _scene;
        _scene = _commands.Center.Scene;
        // Other screens, or another one chosen: all find their places anew
        var anew = !_scene.Screens.SequenceEqual(_screens) || _scene.Screen != before.Screen;
        _screens = _scene.Screens;
        if (anew) foreach (var piece in _windows.Values) piece.Drawn = null;
        (_dark, _contrast) = Colours();
        var wanted = _scene.Hidden ? [] : _scene.Places;
        var closing = _windows.Values.Where(p => wanted.All(w => w.Id != p.Place.Id)).ToList();
        foreach (var gone in closing) Close(gone);
        var open = _windows.Values.ToDictionary(p => p.Place.Id);
        var pieces = new List<Piece>();
        var moved = new HashSet<Piece>();
        foreach (var want in wanted)
        {
            var piece = open.GetValueOrDefault(want.Id) ?? new Piece(want);
            // A new spot is a new object, and none is a wish for the first free place
            if (!piece.Dragging && (anew || piece.Face is null || piece.Size != want.Size || !ReferenceEquals(piece.Spot, want.Spot))) moved.Add(piece);
            piece.Was = piece.Face is not null && piece.Size != want.Size ? piece.Size : null;
            (piece.Place, piece.Size) = (want, want.Size);
            if (!piece.Dragging) piece.Spot = want.Spot;
            pieces.Add(piece);
        }
        // Room may have come for those that found none on their own screen
        if (moved.Count > 0 || closing.Count > 0) moved.UnionWith(pieces.Where(p => !p.Dragging && Elsewhere(p)));
        Arrange(pieces, moved);
        foreach (var piece in _windows.Values)
        {
            var style = GetWindowLongW(piece.Window, GWL_EXSTYLE);
            var passing = _scene.PassesClicks ? style | WS_EX_TRANSPARENT : style & ~WS_EX_TRANSPARENT;
            if (passing != style) SetWindowLongW(piece.Window, GWL_EXSTYLE, passing);
            if (_scene.PassesClicks) (piece.Hover, piece.Hot) = (false, -1);
            // News of one channel is no reason to draw the others again
            if (!Equals(piece.Drawn, Look(piece))) Draw(piece);
            if (IsWindowVisible(piece.Window)) continue;
            ShowWindow(piece.Window, SW_SHOWNA);
            Stand(piece);
        }
        if (_stoodOnTop != _scene.OnTop)
        {
            _stoodOnTop = _scene.OnTop;
            foreach (var piece in _windows.Values) Stand(piece);
        }
        TrayIcon(_scene.Places.Count > 0);
        LookAtDesktop();
    }

    /// <summary>All that a widget's picture depends on, apart from the minutes that pass and the pointer.</summary>
    private object Look(Piece piece)
    {
        var shown = piece.Place.Snapshot.For(piece.Place.Kind);
        // Only its Refresh button shows this, while the pointer is over it
        if (!piece.Hover) shown = shown with { Refreshing = false };
        return (shown, piece.Size, piece.Box, piece.Scale, _scene.Several, _scene.Opacity, _scene.PassesClicks, _dark, _contrast, _commands.Pictures.Version);
    }

    /// <summary>The app's own theme; in high contrast the one nearer to Windows' colours, and nothing shines through.</summary>
    private (bool Dark, bool Contrast) Colours() => ContrastNow() is { On: true } contrast ? (contrast.Dark, true) : (_commands.Dark, false);

    private void Open(Piece piece)
    {
        piece.Window = CreateWindowExW(WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE, PieceClass, "", WS_POPUP, 0, 0, 1, 1, 0, 0, GetModuleHandleW(null), 0);
        if (piece.Window == 0) throw new System.ComponentModel.Win32Exception();
        _windows[piece.Window] = piece;
    }

    private void Close(Piece piece)
    {
        _windows.Remove(piece.Window);
        DestroyWindow(piece.Window);
        (piece.Window, piece.Face, piece.Drawn) = (0, null, null);
    }

    /// <summary>The screen it belongs to, while that is connected: its own, or for one without a place yet the chosen one.</summary>
    private ScreenArea? Home(Piece piece)
    {
        var id = piece.Spot is { } spot ? spot.Screen : _scene.Screen;
        return WidgetScreens.Away(id, _screens) ? null : WidgetScreens.Chosen(id, _screens);
    }

    /// <summary>Its own screen is connected, and had no room for it.</summary>
    private bool Elsewhere(Piece piece) => piece is { Window: not 0, Spot: not null } && Home(piece) is { } home && WidgetPlacer.ScreenOf(piece.Box, _screens) != home;

    /// <summary>
    /// Puts these at their saved places, or at free ones (<see cref="WidgetPlacer.Lay"/>). A new or resized one's place is saved;
    /// one that only gave way on a changed or a full screen is not, so it goes back when it can. Nor is any while its screen is
    /// not connected. One without room has no window.
    /// </summary>
    private void Arrange(IReadOnlyList<Piece> pieces, IReadOnlySet<Piece> moved)
    {
        if (_screens.Count == 0) return;
        if (moved.Count > 0)
        {
            var boxes = WidgetPlacer.Lay(pieces.Select(p => (p.Size, p.Spot, moved.Contains(p) ? (PixelBox?)null : p.Box)).ToList(), _screens, IconsAtRight, WidgetScreens.Chosen(_scene.Screen, _screens));
            foreach (var (piece, place) in pieces.Zip(boxes))
            {
                if (place is null && piece.Was is { } was)
                {
                    // No room for a larger one: it stays as it was, rather than leave
                    piece.Size = was;
                    _commands.Center.Resize(piece.Place.Id, was);
                    Say(_commands.Text["studio.widgets.full.title"], _commands.Text["studio.widgets.full.body"]);
                    continue;
                }
                if (place is not { } box)
                {
                    if (piece.Window != 0) Close(piece);
                    continue;
                }
                var screen = WidgetPlacer.ScreenOf(box, _screens);
                (piece.Box, piece.Scale) = (box, screen.Scale);
                if (piece.Window == 0) Open(piece);
                if (!moved.Contains(piece) || Home(piece) is not { } home) continue;
                if (piece.Spot is { } spot && (screen != home || piece.Was is null || box == WidgetPlacer.Place(spot, piece.Size, _screens))) continue;
                piece.Spot = WidgetPlacer.SpotOf(box, _screens, followsMain: _scene.Screen is null);
                _commands.Center.Move(piece.Place.Id, piece.Spot, byHand: false);
            }
        }
        _commands.Center.Wait(pieces.Where(p => p.Window == 0).Select(p => p.Place.Id).ToHashSet());
    }

    /// <summary>A right to left Windows keeps its icons on the right.</summary>
    internal static bool IconsAtRight => System.Globalization.CultureInfo.InstalledUICulture.TextInfo.IsRightToLeft;

    /// <summary>Its place in the order of windows.</summary>
    private void Stand(Piece piece)
    {
        var after = _scene.OnTop || _raised ? HWND_TOPMOST : HWND_NOTOPMOST;
        const uint still = SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER;
        SetWindowPos(piece.Window, after, 0, 0, 0, 0, still);
        if (after == HWND_NOTOPMOST) SetWindowPos(piece.Window, HWND_BOTTOM, 0, 0, 0, 0, still);
    }

    // ---- Drawing ----

    private void Draw(Piece piece, bool onlyNew = false)
    {
        piece.Drawn = Look(piece);
        var face = WidgetFaces.Of(piece.Place.Kind, piece.Size, piece.Place.Snapshot, _commands.Text, _commands.Now, _commands.Zone, _scene.Several);
        if (onlyNew && face.Spoken == piece.Face?.Spoken) return;
        // The window's name is all of the widget in words: what a screen reader says of it
        if (face.Spoken != piece.Face?.Spoken) SetWindowTextW(piece.Window, face.Spoken);
        piece.Face = face;
        // The places may be others now
        if (piece.Hover) piece.Hot = Target(piece);
        Paint(piece);
    }

    private void Paint(Piece piece)
    {
        if (piece.Face is not { } face) return;
        var scale = (float)piece.Scale;
        var halo = (int)Math.Round(WidgetPainter.Halo * scale);
        var look = new WidgetLook(_dark, _contrast ? 1 : _scene.Opacity / 100f, piece.Hover && !piece.Dragging, piece.Hot, piece.Place.Snapshot.Refreshing);
        var box = new PixelBox(piece.Box.X - halo, piece.Box.Y - halo, piece.Box.Width + 2 * halo, piece.Box.Height + 2 * halo);
        if (!LayeredPicture.Put(piece.Window, box, canvas => WidgetPainter.Paint(canvas, face, look, scale, _commands.Pictures.Get)))
            Logger.Warn($"a picture of {box.Width} x {box.Height} was not taken: {Marshal.GetLastWin32Error()}");
    }

    // ---- A widget's own messages ----

    private nint PieceMessage(nint window, uint message, nint w, nint l)
    {
        if (!_windows.TryGetValue(window, out var piece)) return DefWindowProcW(window, message, w, l);
        switch (message)
        {
            case WM_WINDOWPOSCHANGING:
                if (!_scene.OnTop && !_raised)
                {
                    var pos = Marshal.PtrToStructure<WindowPos>(l);
                    if ((pos.Flags & SWP_NOZORDER) == 0 && pos.After != HWND_NOTOPMOST)
                    {
                        pos.After = HWND_BOTTOM;
                        Marshal.StructureToPtr(pos, l, false);
                    }
                }
                return 0;
            case WM_MOUSEACTIVATE:
                const nint noActivate = 3;
                return noActivate;
            case WM_SETCURSOR:
                const nint hand = 32649, arrow = 32512;
                SetCursor(LoadCursorW(0, piece.Hot >= 0 || Opens(piece) ? hand : arrow));
                return 1;
            case WM_MOUSEMOVE:
                Guarded("the pointer", () => Pointer(piece));
                return 0;
            case WM_MOUSELEAVE:
                Guarded("the pointer", () =>
                {
                    (piece.Tracking, piece.Hover, piece.Hot) = (false, false, -1);
                    Paint(piece);
                });
                return 0;
            case WM_LBUTTONDOWN:
                Guarded("a press", () =>
                {
                    piece.Grip = MessagePoint();
                    piece.Hold = ((piece.Grip.X - piece.Box.X) / (double)piece.Box.Width, (piece.Grip.Y - piece.Box.Y) / (double)piece.Box.Height);
                    (piece.Pressed, piece.Down) = (true, At(piece, Target(piece)));
                    SetCapture(window);
                });
                return 0;
            case WM_LBUTTONUP:
                Guarded("a press", () => Release(piece));
                return 0;
            case WM_CAPTURECHANGED:
                (piece.Pressed, piece.Dragging) = (false, false);
                return 0;
            case WM_LBUTTONDBLCLK:
                // The first of the two opened the page already
                return 0;
            case WM_RBUTTONUP or WM_CONTEXTMENU:
                Guarded("the menu", () => PieceMenu(piece));
                return 0;
        }
        return DefWindowProcW(window, message, w, l);
    }

    /// <summary>Where the pointer was for the message being handled: on a busy computer it is further on by now.</summary>
    private static Point MessagePoint()
    {
        var at = GetMessagePos();
        return new Point { X = (short)(at & 0xFFFF), Y = (short)(at >> 16) };
    }

    private static WidgetTarget? At(Piece piece, int index) =>
        piece.Face is { } face && WidgetPainter.Targets(face, piece.Hover) is var targets && index >= 0 && index < targets.Count ? targets[index] : null;

    /// <summary>A press anywhere else on it opens its page. Not in place of figures: what to do then is on its button.</summary>
    private static bool Opens(Piece piece) => piece.Face is { Message: null, Loading: false };

    /// <summary>The pointer is still on the panel.</summary>
    private static bool Under(Piece piece) =>
        GetCursorPos(out var at) && at.X >= piece.Box.X && at.X < piece.Box.Right && at.Y >= piece.Box.Y && at.Y < piece.Box.Bottom;

    private static int Target(Piece piece)
    {
        if (piece.Face is not { } face || !GetCursorPos(out var at)) return -1;
        var (x, y) = ((float)((at.X - piece.Box.X) / piece.Scale), (float)((at.Y - piece.Box.Y) / piece.Scale));
        var targets = WidgetPainter.Targets(face, piece.Hover);
        for (var i = 0; i < targets.Count; i++) if (targets[i].Area.Contains(x, y)) return i;
        return -1;
    }

    private void Pointer(Piece piece)
    {
        if (!piece.Tracking)
        {
            const uint leave = 2;
            var track = new TrackMouse { Size = Marshal.SizeOf<TrackMouse>(), Flags = leave, Window = piece.Window };
            piece.Tracking = TrackMouseEvent(ref track);
        }
        if (piece.Pressed && !_scene.Locked && GetCursorPos(out var at))
        {
            if (!piece.Dragging && Math.Abs(at.X - piece.Grip.X) + Math.Abs(at.Y - piece.Grip.Y) > 5 * piece.Scale) piece.Dragging = true;
            if (piece.Dragging)
            {
                Drag(piece, at);
                return;
            }
        }
        if (piece.Hover && Target(piece) == piece.Hot) return;
        // Its buttons come with the pointer, and are places too
        piece.Hover = true;
        piece.Hot = Target(piece);
        Paint(piece);
    }

    private void Drag(Piece piece, Point at)
    {
        // The screen under the pointer decides the size: on one with another scaling the widget is redrawn for it
        var screen = WidgetPlacer.ScreenOf(new PixelBox(at.X, at.Y, 1, 1), _screens);
        var (width, height) = WidgetPlacer.PixelsOf(piece.Size, screen.Scale);
        var box = new PixelBox((int)(at.X - piece.Hold.X * width), (int)(at.Y - piece.Hold.Y * height), width, height);
        const int control = 0x11;
        if (GetKeyState(control) >= 0) box = WidgetPlacer.Snap(box, screen, _windows.Values.Where(p => p != piece).Select(p => p.Box).ToList());
        box = WidgetPlacer.Inside(box, screen.Work);
        if (box == piece.Box) return;
        var redraw = screen.Scale != piece.Scale || piece.Hover;
        (piece.Box, piece.Scale, piece.Hover, piece.Hot) = (box, screen.Scale, false, -1);
        if (redraw)
        {
            Paint(piece);
            return;
        }
        var halo = (int)Math.Round(WidgetPainter.Halo * piece.Scale);
        SetWindowPos(piece.Window, 0, box.X - halo, box.Y - halo, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
    }

    private void Release(Piece piece)
    {
        var (pressed, dragged, down) = (piece.Pressed, piece.Dragging, piece.Down);
        (piece.Pressed, piece.Dragging, piece.Down) = (false, false, null);
        ReleaseCapture();
        if (dragged)
        {
            // Where the button came up, which may be further than the last move that was seen
            Drag(piece, MessagePoint());
            Drop(piece);
            return;
        }
        if (!pressed || At(piece, Target(piece)) != down) return;
        if (down is not { } target)
        {
            if (Opens(piece) && Under(piece)) _commands.Do(piece.Place, WidgetAction.Open, null);
            return;
        }

        if (target.Action == WidgetAction.Menu) PieceMenu(piece);
        else _commands.Do(piece.Place, target.Action, target.Clip);
    }

    /// <summary>Where it was let go; beside the others, not over them.</summary>
    private void Drop(Piece piece)
    {
        var others = _windows.Values.Where(p => p != piece).Select(p => p.Box).ToList();
        // On a full screen it goes back to where it came from
        var box = WidgetPlacer.Clear(piece.Box, WidgetPlacer.ScreenOf(piece.Box, _screens), others) ?? (piece.Spot is { } from ? WidgetPlacer.Place(from, piece.Size, _screens) : piece.Box);
        (piece.Box, piece.Scale) = (box, WidgetPlacer.ScreenOf(box, _screens).Scale);
        piece.Spot = WidgetPlacer.SpotOf(box, _screens, followsMain: _scene.Screen is null);
        Draw(piece);
        _commands.Center.Move(piece.Place.Id, piece.Spot);
    }

    // ---- Menus ----

    /// <summary>The system's own menus: they work with the keyboard and with screen readers, and follow the app's reading direction.</summary>
    private void PieceMenu(Piece piece)
    {
        var menu = new Menu();
        PieceItems(menu, piece.Place, main: true);
        menu.Line();
        Switches(menu);
        menu.Line();
        menu.Item(T("settings"), () => _commands.OpenStudio(widgetsPage: true));
        Show(menu, piece.Window);
    }

    private void PieceItems(Menu menu, WidgetPlace place, bool main)
    {
        var center = _commands.Center;
        menu.Item(T(place.Kind == WidgetKind.Live ? "openLive" : "openAnalytics"), () => _commands.Do(place, WidgetAction.Open, null), main: main);
        menu.Item(T("refresh"), () => center.Refresh(place.Id));
        menu.Line();
        foreach (var one in WidgetBoard.SizesOf(place.Kind)) menu.Item(WidgetFaces.NameOf(one, _commands.Text), () => center.Resize(place.Id, one), one == place.Size);
        menu.Line();
        // With one channel there is nothing to choose, unless the one chosen before is gone
        if (_scene.Several || place.ChannelId is not null)
        {
            var channels = menu.Sub(T("channel"));
            channels.Item(T("channel.follow"), () => center.ChooseChannel(place.Id, null), place.ChannelId is null);
            if (_scene.Channels.Count > 0) channels.Line();
            foreach (var one in _scene.Channels) channels.Item(one.Name, () => center.ChooseChannel(place.Id, one.Id), one.Id == place.ChannelId, one.Sees(place.Kind));
        }

        if (WidgetBoard.HasPeriod(place.Kind))
        {
            var periods = menu.Sub(T("period"));
            foreach (var one in WidgetBoard.Periods) periods.Item(WidgetFaces.NameOf(one, _commands.Text), () => center.ChoosePeriod(place.Id, one), one == place.Period);
        }

        if (_screens.Count > 1)
        {
            SendItems(menu.Sub(T("toScreen")), [place.Id]);
            // On the widget itself; in the tray's menu the channel has this line
            if (main && _scene.Several && _scene.Groups.First(g => g.Places.Any(p => p.Id == place.Id)).Places is { Count: > 1 } group) SendItems(menu.Sub(T("channelToScreen")), group.Select(p => p.Id).ToList());
        }

        menu.Line();
        menu.Item(T("remove"), () => center.Remove(place.Id));
    }

    /// <summary>Each screen, with a tick at the one that all of these are on.</summary>
    private void SendItems(Menu menu, IReadOnlyCollection<string> ids)
    {
        var on = _windows.Values.Where(p => ids.Contains(p.Place.Id)).Select(p => WidgetPlacer.ScreenOf(p.Box, _screens)).Distinct().ToList();
        foreach (var screen in _screens) menu.Item(WidgetScreenWords.Named(screen, _commands.Text), () => _commands.SendTo(ids, screen), on.Count == 1 && screen == on[0]);
    }

    /// <summary>The choice of the page: the main screen, whichever it is, and each by itself.</summary>
    private void ScreenItems(Menu menu)
    {
        menu.Item(_commands.Text["studio.widgets.screen.main"], () => _commands.ChooseScreen(null), _scene.Screen is null);
        menu.Line();
        var chosen = WidgetScreens.Find(_scene.Screen, _screens);
        foreach (var screen in _screens) menu.Item(WidgetScreenWords.Named(screen, _commands.Text), () => _commands.ChooseScreen(screen.Id), screen == chosen);
    }

    /// <summary>The widgets that are on the desktop, each with its own menu; under their channel when there are several.</summary>
    private void Places(Menu menu)
    {
        foreach (var group in _scene.Groups)
        {
            var under = !_scene.Several ? menu : menu.Sub(group.Follows ? T("channel.follow") : group.Channel?.Name ?? _commands.Text["studio.widgets.gone.title"]);
            foreach (var place in group.Places.OrderBy(p => p.Kind)) PieceItems(under.Sub(WidgetFaces.TitleOf(place, group.Places, _commands.Text)), place, main: false);
            if (!_scene.Several || _screens.Count < 2 || group.Places.Count < 2) continue;
            under.Line();
            SendItems(under.Sub(T("channelToScreen")), group.Places.Select(p => p.Id).ToList());
        }
    }

    private void Switches(Menu menu)
    {
        var center = _commands.Center;
        menu.Item(T("lock"), () => center.Set(WidgetSwitch.Locked, !_scene.Locked), _scene.Locked);
        menu.Item(T("clickThrough"), () => center.Set(WidgetSwitch.ClickThrough, !_scene.ClickThrough), _scene.ClickThrough, _scene.Locked);
        menu.Item(T("onTop"), () => center.Set(WidgetSwitch.OnTop, !_scene.OnTop), _scene.OnTop);
    }

    private void TrayMenu()
    {
        var center = _commands.Center;
        var menu = new Menu();
        menu.Item(_commands.Text["studio.widgets.openStudio"], () => _commands.OpenStudio(widgetsPage: false), main: true);
        menu.Line();
        Places(menu);
        menu.Item(T("add"), () => _commands.OpenStudio(widgetsPage: true));
        if (_screens.Count > 1) ScreenItems(menu.Sub(T("allToScreen")));
        menu.Line();
        menu.Item(T("refreshAll"), () => center.Refresh());
        menu.Item(T(_scene.Hidden ? "showAll" : "hideAll"), () => center.Set(WidgetSwitch.Hidden, !_scene.Hidden));
        menu.Line();
        Switches(menu);
        menu.Line();
        menu.Item(T("settings"), () => _commands.OpenStudio(widgetsPage: true));
        menu.Item(T("quit"), _commands.Quit);
        Show(menu, _hub);
    }

    private string T(string key) => _commands.Text["studio.widgets.menu." + key];

    private void Show(Menu menu, nint owner)
    {
        GetCursorPos(out var at);
        MenuTheme();
        var before = GetForegroundWindow();
        // Without the foreground the menu would stay open when the person clicks elsewhere
        SetForegroundWindow(_hub);
        var flags = TPM_RETURNCMD | TPM_NONOTIFY | TPM_RIGHTBUTTON | (_commands.Text.IsRtl ? TPM_LAYOUTRTL : 0);
        var chosen = TrackPopupMenuEx(menu.Handle, flags, at.X, at.Y, _hub, 0);
        PostMessageW(owner, WM_NULL, 0, 0);
        var act = menu.Chosen(chosen);
        menu.Destroy();
        // The window that was being typed in gets the keyboard back
        if (before != 0 && GetForegroundWindow() == _hub) SetForegroundWindow(before);
        act?.Invoke();
    }

    /// <summary>Light or dark as Windows is now. An older Windows without it keeps its light menus.</summary>
    private static void MenuTheme()
    {
        // The first Windows that has it by this number
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362)) return;
        try
        {
            const int follow = 1;
            _ = SetPreferredAppMode(follow);
            FlushMenuThemes();
        }
        catch (EntryPointNotFoundException)
        {
            // Not documented, so a later Windows may do without: the menus are then light
        }
    }

    private sealed class Menu(List<Action>? acts = null)
    {
        private readonly List<Action> _acts = acts ?? [];
        public nint Handle { get; } = CreatePopupMenu();

        public void Item(string text, Action act, bool ticked = false, bool enabled = true, bool main = false)
        {
            _acts.Add(act);
            AppendMenuW(Handle, (ticked ? MF_CHECKED : 0) | (enabled ? 0 : MF_GRAYED), _acts.Count, text.Replace("&", "&&"));
            if (main) SetMenuDefaultItem(Handle, (uint)_acts.Count, 0);
        }

        public void Line() => AppendMenuW(Handle, MF_SEPARATOR, 0, null);

        public Menu Sub(string text)
        {
            var sub = new Menu(_acts);
            AppendMenuW(Handle, MF_POPUP, sub.Handle, text.Replace("&", "&&"));
            return sub;
        }

        public Action? Chosen(int id) => id > 0 && id <= _acts.Count ? _acts[id - 1] : null;

        /// <summary>The menus under it go with it.</summary>
        public void Destroy() => DestroyMenu(Handle);
    }

    // ---- The tray icon ----

    private void TrayIcon(bool show)
    {
        var icon = Tip();
        if (show && _trayShown && icon.Tip != _tip) Shell_NotifyIconW(NIM_MODIFY, ref icon);
        _tip = icon.Tip;
        if (show == _trayShown) return;
        if (!show)
        {
            Shell_NotifyIconW(NIM_DELETE, ref icon);
            _trayShown = false;
            return;
        }
        if (_icon == 0 && Environment.ProcessPath is { } program)
        {
            ExtractIconExW(program, 0, out var large, out _icon, 1);
            if (large != 0) DestroyIcon(large);
        }
        const nint systemIcon = 32512;
        icon.Icon = _icon != 0 ? _icon : LoadIconW(0, systemIcon);
        _trayShown = Shell_NotifyIconW(NIM_ADD, ref icon);
        icon.Version = 4;
        if (_trayShown) Shell_NotifyIconW(NIM_SETVERSION, ref icon);
        else Logger.Warn("there is no tray to put the icon in");
    }

    private TrayIcon Tip() => new()
    {
        Size = Marshal.SizeOf<TrayIcon>(), Window = _hub, Id = TrayId, Flags = NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP, Callback = TrayMessage,
        Icon = _icon, Tip = _commands.Text["studio.name"], Info = "", InfoTitle = "",
    };

    private void Tray(uint e)
    {
        const uint select = 0x400, keySelect = 0x401;
        switch (e)
        {
            // Enter and Space send the first and the second; the pointer sends the first
            case select or keySelect:
                _commands.OpenStudio(widgetsPage: false);
                break;
            case WM_CONTEXTMENU:
                TrayMenu();
                break;
        }
    }

    private void Balloons()
    {
        while (_balloons.TryDequeue(out var note))
        {
            if (!_trayShown) continue;
            var icon = Tip();
            icon.Flags |= NIF_INFO;
            (icon.InfoTitle, icon.Info) = (note.Title, note.Text);
            const uint withIcon = 0x4;
            icon.InfoFlags = withIcon;
            Shell_NotifyIconW(NIM_MODIFY, ref icon);
        }
    }

    // ---- Show desktop ----

    /// <summary>Another window came to the front. The order is settled a moment later, so it is looked at a few times: a slow PC can take seconds to lift the desktop.</summary>
    private void LookAtDesktop()
    {
        if (_scene.OnTop || _windows.Count == 0) return;
        _desktopLooks = 0;
        LookAgain();
    }

    private void LookAgain()
    {
        int[] waits = [60, 200, 500, 1000, 2000, 4000];
        if (_desktopLooks < waits.Length) SetTimer(_hub, DesktopTimer, (uint)waits[_desktopLooks++], 0);
        else KillTimer(_hub, DesktopTimer);
        var front = GetForegroundWindow();
        if (IsDesktop(front))
        {
            // The desktop is also "in front" after a click on the wallpaper, with the other windows still over it: only one that covers a widget counts
            if (_raised || !_windows.Values.Any(p => CoveredByDesktop(p.Window))) return;
            _raised = true;
        }
        else
        {
            // The taskbar and Start are topmost windows: using them leaves the desktop on show
            if (!_raised || front == 0 || front == _hub || (GetWindowLongW(front, GWL_EXSTYLE) & WS_EX_TOPMOST) != 0) return;
            _raised = false;
        }
        foreach (var piece in _windows.Values) Stand(piece);
    }

    private static bool CoveredByDesktop(nint window)
    {
        for (var above = GetWindow(window, GW_HWNDPREV); above != 0; above = GetWindow(above, GW_HWNDPREV))
            if (IsDesktop(above) && IsWindowVisible(above)) return true;
        return false;
    }

    private static bool IsDesktop(nint window) => window != 0 && ClassOf(window) is "WorkerW" or "Progman";
}
