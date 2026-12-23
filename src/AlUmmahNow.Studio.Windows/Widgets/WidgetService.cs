using System.Net.NetworkInformation;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Shell;
using AlUmmahNow.Studio.Widgets;
using AlUmmahNow.Studio.Widgets.Drawing;
using Windows.UI.ViewManagement;

namespace AlUmmahNow.Studio.WindowsApp.Widgets;

/// <summary>What the widgets need of the app's window. On the UI thread.</summary>
internal interface IWidgetHost
{
    void ShowWindow();

    /// <summary>A page, for a channel; for Analytics also the period, and one video's own figures when there is one.</summary>
    void OpenPage(string page, string? channel, AnalyticsRangePreset? period = null, string? videoId = null, string? title = null);
    void Quit();
}

/// <summary>
/// The desktop widgets of this app: the shared <see cref="WidgetCenter"/>, their windows and tray icon while there are any,
/// and what a press on them does.
/// </summary>
internal sealed class WidgetService : IWidgetCommands
{
    private readonly IWidgetHost _host;
    private readonly Action<Action> _onUi;
    private readonly Func<DateTimeOffset>? _now;
    private readonly UISettings _windows = new();
    private readonly object _gate = new();
    private DesktopWidgets? _desktop;
    private WidgetOwner? _owner;
    private string? _user;
    private DateTimeOffset? _fresh;
    private bool _ended;

    /// <summary>Another copy of the app has the widgets.</summary>
    private bool _left;

    /// <param name="now">The demo's clock</param>
    public WidgetService(WidgetCenter center, Localizer text, bool dark, IWidgetHost host, Action<Action> onUi, Func<DateTimeOffset>? now = null, TimeZoneInfo? zone = null)
    {
        (Center, Text, Dark, _host, _onUi, _now, Zone) = (center, text, dark, host, onUi, now, zone);
        Center.Changed += (_, _) => Sync();
        Pictures.Changed += (_, _) => _desktop?.Sync();
        _windows.TextScaleFactorChanged += (_, _) => _desktop?.Rescale();
        NetworkChange.NetworkAddressChanged += (_, _) =>
        {
            if (!_ended && Center.Any) Center.Wake();
        };
        Sync();
    }

    public WidgetCenter Center { get; }
    public Localizer Text { get; }
    public WidgetPictures Pictures { get; } = new();
    public bool Dark { get; }
    public DateTimeOffset Now => _now?.Invoke() ?? DateTimeOffset.Now;
    public TimeZoneInfo? Zone { get; }

    /// <summary>The monitors now, before there is any widget too.</summary>
    public static (IReadOnlyList<ScreenArea> Screens, bool IconsAtRight) Room() => (Monitors.Now(new UISettings().TextScaleFactor), DesktopWidgets.IconsAtRight);

    /// <summary>The window may close and leave the app running: there are widgets, and a tray icon to come back by.</summary>
    public bool KeepsRunning => !_ended && _desktop != null && Center.Any;

    private void Sync()
    {
        if (_ended) return;
        lock (_gate)
        {
            var wanted = Center.Read(b => b.Widgets.Count > 0);
            if (!wanted)
            {
                _owner?.Dispose();
                _owner = null;
            }
            else if (_owner == null)
            {
                _owner = WidgetOwner.Take(() => _onUi(_host.ShowWindow), Center.Reload);
                if (_owner == null)
                {
                    _left = true;
                    Center.Activate(false);
                    WidgetOwner.TellBoardChanged();
                }
                else
                {
                    // The other copy ended: what is on the desktop is as it left it
                    if (_left) Center.Reload();
                    _left = false;
                    Center.Activate(true);
                    _desktop ??= new DesktopWidgets(this);
                }
            }
        }

        // The videos' pictures go with the account's figures
        if (Center.User != _user)
        {
            _user = Center.User;
            Pictures.Clear();
        }

        // One that did not arrive is asked for again when there are new figures
        var fresh = Center.Scene.Places.Max(p => p.Snapshot.Top.At > p.Snapshot.Video.At || p.Snapshot.Video.At is null ? p.Snapshot.Top.At : p.Snapshot.Video.At);
        if (_fresh != fresh)
        {
            _fresh = fresh;
            Pictures.ForgetFailed();
        }

        _desktop?.Sync();
    }

    /// <summary>The window was closed and the widgets stay: said once, so nobody thinks the app is gone or cannot be ended.</summary>
    public void WindowClosed()
    {
        if (Center.TellOnce()) _desktop?.Say(Text["studio.widgets.tray.title"], Text["studio.widgets.tray.body"]);
    }

    /// <summary>The app is ending: the windows and the tray icon go first.</summary>
    public void End()
    {
        if (_ended) return;
        _ended = true;
        Center.Dispose();
        lock (_gate)
        {
            _owner?.Dispose();
            _owner = null;
        }

        _desktop?.Dispose();
        Pictures.Dispose();
    }

    /// <summary>The page is the widget's own channel's, whichever is open in Studio.</summary>
    public void Do(WidgetPlace place, WidgetAction action, WidgetClip? clip)
    {
        var kind = place.Kind;
        void Page(string page, AnalyticsRangePreset? period = null, string? video = null, string? title = null) =>
            _onUi(() => _host.OpenPage(page, place.Snapshot.Channel?.Id, period, video, title));
        switch (action)
        {
            case WidgetAction.Refresh:
                Center.Refresh(place.Id);
                break;
            case WidgetAction.OpenVideo when clip?.VideoId is { } id:
                // The newest video's chart has its own days, whatever the period of the others is
                Page(StudioPages.Analytics, kind == WidgetKind.Latest ? AnalyticsRangePreset.Days28 : place.Period, id, clip.Title);
                break;
            case WidgetAction.Open when kind == WidgetKind.Live:
            case WidgetAction.OpenLive:
                Page(StudioPages.Live);
                break;
            case WidgetAction.Open when kind == WidgetKind.Latest && place.Snapshot.Newest.Value?.Video is { } newest:
                Page(StudioPages.Analytics, AnalyticsRangePreset.Days28, newest.Id, newest.TitleFor(Text.Language));
                break;
            case WidgetAction.Open:
                Page(StudioPages.Analytics, place.Period);
                break;
            case WidgetAction.OpenUploads:
                Page(StudioPages.Uploads);
                break;
            case WidgetAction.OpenStudio:
                OpenStudio(widgetsPage: false);
                break;
        }
    }

    /// <summary>From a menu, where nothing else can say that not all of them fit.</summary>
    public void ChooseScreen(string? id)
    {
        Center.ChooseScreen(id);
        if (WidgetScreenWords.Note(Center.Scene, Text) is { } note) _desktop?.Say(Text["studio.widgets.screen.full"], note);
    }

    public void SendTo(IReadOnlyCollection<string> ids, ScreenArea screen)
    {
        if (Center.SendTo(ids, screen.Id) is { Count: > 0 } stayed) _desktop?.Say(Text["studio.widgets.screen.full"], WidgetScreenWords.Full(screen, stayed, Text));
    }

    public void OpenStudio(bool widgetsPage) => _onUi(() =>
    {
        if (widgetsPage) _host.OpenPage(StudioPages.Widgets, null);
        else _host.ShowWindow();
    });

    public void Quit() => _onUi(_host.Quit);
}
