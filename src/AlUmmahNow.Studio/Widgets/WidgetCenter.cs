using AlUmmahNow.App.Services;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Analytics;
using AlUmmahNow.Studio.Shell;

namespace AlUmmahNow.Studio.Widgets;

public sealed record WidgetPlace(WidgetKind Kind, WidgetSize Size, WidgetSpot? Spot);

/// <summary>All that is on the desktop at one moment. The windows are made to match it; it never changes, so any thread may read it.</summary>
/// <param name="ChannelId">The channel chosen for them; null follows Studio</param>
public sealed record WidgetScene(
    IReadOnlyList<WidgetPlace> Places, WidgetSnapshot Snapshot, IReadOnlyList<WidgetChannel> Channels, string? ChannelId, AnalyticsRangePreset Period,
    int Opacity, bool Hidden, bool Locked, bool ClickThrough, bool OnTop)
{
    public bool PassesClicks => Locked && ClickThrough;
}

public enum WidgetSwitch
{
    Hidden,
    Locked,
    ClickThrough,
    OnTop,
}

/// <summary>
/// The desktop widgets without their windows: what was chosen (<see cref="WidgetBoard"/>), how often they update (the app's
/// settings), who is signed in (the app's shell) and the one feed they all read. The Widgets page, Settings and the widgets'
/// own menus change them here; whatever changes one, all show it.
/// </summary>
public sealed class WidgetCenter : IDisposable
{
    private static readonly Logger Logger = Log.For("widgets");
    private static readonly TimeSpan[] Retries =
        [TimeSpan.FromSeconds(15), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(5)];

    private readonly StudioShellViewModel _shell;
    private readonly AnalyticsViewModel _analytics;
    private readonly AppSettings _settings;
    private readonly SettingsStore _store;
    private readonly string? _path;
    private readonly Action<Action> _onUi;
    private readonly string _language;
    private readonly TimeProvider _clock;
    private readonly object _gate = new();
    private WidgetBoard _board;
    private WidgetIdentity _identity = WidgetIdentity.Starting;
    private bool _started;
    private string? _readyUser;
    private bool _active = true;
    private bool _ended;
    private int _retried;
    private ITimer? _retry;

    /// <param name="path">The board's file; null keeps it in memory only (a demo)</param>
    /// <param name="onUi">Runs on the shell's own thread</param>
    public WidgetCenter(StudioShellViewModel shell, AnalyticsViewModel analytics, WidgetFeed feed, AppSettings settings, SettingsStore store, string? path, string language, Action<Action> onUi, TimeProvider? clock = null)
    {
        (_shell, _analytics, Feed, _settings, _store, _path, _language, _onUi) = (shell, analytics, feed, settings, store, path, language, onUi);
        _clock = clock ?? TimeProvider.System;
        _board = path == null ? new WidgetBoard() : WidgetBoard.Load(path);
        Feed.Changed += (_, _) => Tell();
        // The account may have changed since the request was sent
        Feed.AuthRequired += (_, _) => _onUi(() =>
        {
            if (_shell.State == ShellState.Ready && Refused(Feed.Current)) _shell.ReportAuthRequired();
        });
        _shell.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(StudioShellViewModel.State)) Settle();
            if (e.PropertyName is nameof(StudioShellViewModel.State) or nameof(StudioShellViewModel.ActiveAccount) or nameof(StudioShellViewModel.AccountList)
                or nameof(StudioShellViewModel.Channels) or nameof(StudioShellViewModel.ActiveChannel) or nameof(StudioShellViewModel.Features)) Look();
        };
        _analytics.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AnalyticsViewModel.IsHidden)) Look();
        };
        Aim();
    }

    public WidgetFeed Feed { get; }

    /// <summary>The board, the pace, the account or the figures changed. On any thread.</summary>
    public event EventHandler? Changed;

    /// <summary>There are widgets on this app's desktop, shown or put away.</summary>
    public bool Any { get { lock (_gate) return _active && _board.Widgets.Count > 0; } }

    /// <summary>The account whose figures these are; null when nobody is signed in.</summary>
    public string? User { get { lock (_gate) return _identity.UserId; } }

    /// <summary>True the first time on this computer, for what is worth saying once.</summary>
    public bool TellOnce()
    {
        lock (_gate)
        {
            if (_board.Told) return false;
            _board.Told = true;
        }

        Save();
        return true;
    }

    public T Read<T>(Func<WidgetBoard, T> read)
    {
        lock (_gate) return read(_board);
    }

    /// <summary>Review frames of what goes wrong (DemoWidgets): the demo's own figures never do.</summary>
    public Func<WidgetSnapshot, WidgetSnapshot>? Stage { get; init; }

    public WidgetScene Scene
    {
        get
        {
            lock (_gate)
            {
                return new WidgetScene(_board.Widgets.OrderBy(w => w.Kind).Select(w => new WidgetPlace(w.Kind, w.Size, w.Spot)).ToList(), Stage?.Invoke(Feed.Current) ?? Feed.Current,
                    _identity.Channels, Chosen(), _board.Period, _board.Opacity, _board.Hidden, _board.Locked, _board.ClickThrough, _board.OnTop);
            }
        }
    }

    private string? Chosen() => _identity.UserId is { } user && _board.Channels.TryGetValue(user, out var channel) ? channel : null;

    // ---- Who is signed in ----

    /// <summary>The app has read its saved accounts: from now on "no account" is somebody signed out, not somebody not known yet.</summary>
    public void ShellStarted()
    {
        _started = true;
        Settle();
        Look();
    }

    /// <summary>The shell's channels are the active account's only once it said so: during a switch they are the last one's.</summary>
    private void Settle()
    {
        if (_shell.State is ShellState.Ready or ShellState.NoChannel) _readyUser = _shell.ActiveAccount?.UserId;
    }

    private void Look()
    {
        if (_ended) return;
        var identity = Identity();
        var forgotten = false;
        lock (_gate)
        {
            _identity = identity;
            // An account that left this computer leaves nothing here
            if (_started)
                foreach (var user in _board.Channels.Keys.Where(u => _shell.AccountList.All(a => a.UserId != u)).ToList()) forgotten |= _board.Channels.Remove(user);
        }

        if (forgotten) Save();
        if (identity.State != WidgetSignIn.Unreachable && identity.State != WidgetSignIn.Starting) _retried = 0;
        // Then the channel that this account chose: a new account is always "starting" at first, and nothing is asked for yet
        Feed.Use(identity);
        Aim();
        Rescue();
    }

    private WidgetIdentity Identity()
    {
        if (!_started) return WidgetIdentity.Starting;
        if (_shell.ActiveAccount is not { } account) return new WidgetIdentity(WidgetSignIn.SignedOut, null, [], null);
        WidgetIdentity As(WidgetSignIn state) => new(state, account.UserId, [], null);
        if (account.NeedsReauth || _shell.State == ShellState.NeedsReauth) return As(WidgetSignIn.Expired);
        switch (_shell.State)
        {
            case ShellState.Error:
                return As(WidgetSignIn.Unreachable);
            case ShellState.NoChannel when _readyUser == account.UserId:
                return As(WidgetSignIn.NoChannel);
            case ShellState.Ready when _readyUser == account.UserId:
                // Not read yet: the server decides, and the answer that follows settles it
                var live = ReferenceEquals(_shell.Features, UserFeatures.None) || _shell.Features.IsOn(UserFeatures.Live) || _shell.Features.IsOn(UserFeatures.LivePremieres);
                var channels = _shell.Channels.Select(c => new WidgetChannel(c.Id, NameOf(c), !_analytics.IsHidden && c.Can("analytics.view"), live && (c.Can("live.manage") || c.Can("live.moderate")))).ToList();
                return new WidgetIdentity(WidgetSignIn.Ready, account.UserId, channels, _shell.ActiveChannel?.Id);
            default:
                // Trying again after it could not be reached says so until it is
                return As(_identity.State == WidgetSignIn.Unreachable && _identity.UserId == account.UserId ? WidgetSignIn.Unreachable : WidgetSignIn.Starting);
        }
    }

    private string NameOf(StudioChannel channel) => channel.NameLocalized.TryGetValue(_language, out var name) && !string.IsNullOrWhiteSpace(name) ? name : channel.Name;

    /// <summary>
    /// The channels could not be read, and nobody may be at the window to press "Try again": a computer that just started often
    /// has no network yet. The shell is asked to read them again, less and less often.
    /// </summary>
    private void Rescue()
    {
        lock (_gate)
        {
            if (_identity.State != WidgetSignIn.Unreachable || !On || _ended)
            {
                _retry?.Dispose();
                _retry = null;
                return;
            }

            if (_retry != null) return;
            _retry = _clock.CreateTimer(_ => _onUi(Retry), null, Retries[Math.Min(_retried++, Retries.Length - 1)], Timeout.InfiniteTimeSpan);
        }
    }

    private void Retry()
    {
        lock (_gate)
        {
            _retry?.Dispose();
            _retry = null;
        }

        if (!_ended && _shell.State == ShellState.Error) _ = _shell.RetryAsync();
        else Rescue();
    }

    // ---- The board ----

    private bool On => _active && _board.Widgets.Count > 0 && !_board.Hidden;

    private void Change(Action<WidgetBoard> change)
    {
        lock (_gate) change(_board);
        Save();
        Aim();
        Rescue();
    }

    private void Save()
    {
        if (_path is null) return;
        lock (_gate)
        {
            try
            {
                _board.Save(_path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Logger.Warn("the widgets' places could not be saved", ex);
            }
        }
    }

    /// <summary>Another copy of the app changed the file.</summary>
    public void Reload()
    {
        if (_path is null) return;
        lock (_gate) _board = WidgetBoard.Load(_path);
        Aim();
        Rescue();
    }

    /// <summary>Whether the widgets are this app's to show: a second copy of it leaves them to the first.</summary>
    public void Activate(bool active)
    {
        lock (_gate)
        {
            if (_active == active) return;
            _active = active;
        }

        Aim();
        Rescue();
    }

    private void Aim()
    {
        WidgetAsk ask;
        bool on;
        lock (_gate)
        {
            ask = new WidgetAsk(_board.Widgets.Select(w => w.Kind).ToList(), Chosen(), _board.Period, Pace);
            on = On && !_ended;
        }

        Feed.Want(ask);
        Feed.Run(on);
        Tell();
    }

    public void Add(WidgetKind kind, WidgetSize size = WidgetSize.Medium) => Change(b =>
    {
        if (b.Find(kind) is null) b.Widgets.Add(new WidgetEntry { Kind = kind, Size = WidgetBoard.SizesOf(kind).Contains(size) ? size : WidgetSize.Medium });
        // Adding one is asking to see it
        b.Hidden = false;
    });

    public void Remove(WidgetKind kind) => Change(b => b.Widgets.RemoveAll(w => w.Kind == kind));

    public void Resize(WidgetKind kind, WidgetSize size) => Change(b =>
    {
        if (b.Find(kind) is { } w && WidgetBoard.SizesOf(kind).Contains(size)) w.Size = size;
    });

    public void Move(WidgetKind kind, WidgetSpot spot) => Change(b =>
    {
        if (b.Find(kind) is { } w) w.Spot = spot;
    });

    public void SetOpacity(int percent) => Change(b => b.Opacity = Math.Clamp(percent, WidgetBoard.LeastOpacity, 100));

    /// <summary>Every widget goes back to the first free place, in order.</summary>
    public void PlaceAgain() => Change(b => b.Widgets.ForEach(w => w.Spot = null));

    /// <param name="channel">Null: the one open in Studio</param>
    public void ChooseChannel(string? channel) => Change(b =>
    {
        if (_identity.UserId is not { } user) return;
        if (channel is null) b.Channels.Remove(user);
        else b.Channels[user] = channel;
    });

    public void ChoosePeriod(AnalyticsRangePreset period) => Change(b =>
    {
        if (WidgetBoard.Periods.Contains(period)) b.Period = period;
    });

    public void Set(WidgetSwitch which, bool on) => Change(b =>
    {
        switch (which)
        {
            case WidgetSwitch.Hidden: b.Hidden = on; break;
            case WidgetSwitch.Locked: b.Locked = on; break;
            case WidgetSwitch.ClickThrough: b.ClickThrough = on; break;
            case WidgetSwitch.OnTop: b.OnTop = on; break;
        }
    });

    /// <summary>Settings → Update widgets: kept in the app's settings, so an update of the app keeps it.</summary>
    public WidgetPace Pace
    {
        get => WidgetPaces.Parse(_settings.WidgetPace);
        set
        {
            if (Pace == value) return;
            _settings.WidgetPace = value.ToString();
            _store.Save(_settings);
            Aim();
        }
    }

    // ---- What the desktop asks for ----

    /// <summary>By a person: now, whatever the pace.</summary>
    public void Refresh()
    {
        _onUi(Retry);
        _ = Feed.RefreshAsync();
    }

    /// <summary>The network or the computer came back.</summary>
    public void Wake()
    {
        _onUi(() =>
        {
            _retried = 0;
            Retry();
        });
        _ = Feed.WakeAsync();
    }

    private static bool Refused(WidgetSnapshot now) =>
        now.Period.Problem == WidgetProblem.SignedOut || now.Before.Problem == WidgetProblem.SignedOut || now.Top.Problem == WidgetProblem.SignedOut || now.Newest.Problem == WidgetProblem.SignedOut
        || now.Video.Problem == WidgetProblem.SignedOut || now.Streams.Problem == WidgetProblem.SignedOut || now.Air.Problem == WidgetProblem.SignedOut;

    private void Tell()
    {
        if (!_ended) Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_ended) return;
            _ended = true;
            _retry?.Dispose();
        }

        Feed.Dispose();
    }
}
