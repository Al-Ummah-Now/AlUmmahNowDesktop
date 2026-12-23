using AlUmmahNow.App.Services;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Analytics;
using AlUmmahNow.Studio.Shell;

namespace AlUmmahNow.Studio.Widgets;

/// <summary>One widget at one moment.</summary>
/// <param name="ChannelId">The channel chosen for it; null follows Studio</param>
/// <param name="Snapshot">What it draws from: its channel's figures, for its period</param>
/// <param name="Waits">There is no free place for it on the desktop, so it is not shown until there is</param>
public sealed record WidgetPlace(string Id, WidgetKind Kind, WidgetSize Size, AnalyticsRangePreset Period, string? ChannelId, WidgetSpot? Spot, WidgetSnapshot Snapshot, bool Waits);

/// <summary>All that is on the desktop at one moment. The windows are made to match it; it never changes, so any thread may read it.</summary>
/// <param name="Channels">Those of the account, with what it may see of each</param>
public sealed record WidgetScene(
    IReadOnlyList<WidgetPlace> Places, IReadOnlyList<WidgetChannel> Channels, int Opacity, bool Hidden, bool Locked, bool ClickThrough, bool OnTop)
{
    public bool PassesClicks => Locked && ClickThrough;

    /// <summary>The monitors, numbered (<see cref="WidgetScreens.Numbered"/>)</summary>
    public IReadOnlyList<ScreenArea> Screens { get; init; } = [];

    /// <summary>The monitor that was chosen (<see cref="WidgetBoard.Screen"/>), and what it is called</summary>
    public string? Screen { get; init; }
    public string? ScreenName { get; init; }

    /// <summary>How many the chosen screen had no room for: they stand on another one, or wait</summary>
    public int Elsewhere { get; init; }
    public int NoRoom { get; init; }

    public bool ScreenAway => WidgetScreens.Away(Screen, Screens);

    /// <summary>With one channel there is nothing to choose, and no widget needs to say whose numbers it has.</summary>
    public bool Several => Channels.Count > 1;

    /// <summary>
    /// The widgets by channel: those that follow Studio first, then each channel in the account's order, then any that is gone (one
    /// group, without a channel).
    /// </summary>
    public IReadOnlyList<WidgetGroupOf> Groups => Places.GroupBy(p => p.ChannelId is { } id && Channels.All(c => c.Id != id) ? "" : p.ChannelId)
        .Select(g => new WidgetGroupOf(g.Key is null, Channels.FirstOrDefault(c => c.Id == g.Key), g.ToList()))
        .OrderBy(g => g.Follows ? -1 : g.Channel is { } c ? Channels.ToList().IndexOf(c) : int.MaxValue).ToList();
}

/// <summary>The widgets of one channel.</summary>
/// <param name="Follows">They show the channel open in Studio</param>
/// <param name="Channel">Null for those that follow, and for a channel that is gone</param>
public sealed record WidgetGroupOf(bool Follows, WidgetChannel? Channel, IReadOnlyList<WidgetPlace> Places);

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
    private IReadOnlySet<string> _waiting = new HashSet<string>();
    private IReadOnlyList<ScreenArea> _screens = [];
    private bool _iconsAtRight;
    /// <summary>Those that were given a place on another screen, because the chosen one was full then</summary>
    private readonly HashSet<string> _beside = [];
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
            if (_shell.State == ShellState.Ready && Feed.Refused) _shell.ReportAuthRequired();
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

    /// <summary>The monitors now, where the widgets get their places; and whether the desktop's icons are at the right of them.</summary>
    public Func<(IReadOnlyList<ScreenArea> Screens, bool IconsAtRight)>? Room { get; init; }

    public WidgetScene Scene
    {
        get
        {
            bool unread;
            lock (_gate) unread = _screens.Count == 0;
            if (unread) ReadScreens();
            lock (_gate)
            {
                var user = _identity.UserId;
                var shown = new Dictionary<(string, AnalyticsRangePreset), WidgetSnapshot>();
                WidgetSnapshot Of(string? channel, AnalyticsRangePreset period)
                {
                    if (shown.TryGetValue((channel ?? "", period), out var known)) return known;
                    var now = Feed.Of(channel, period);
                    return shown[(channel ?? "", period)] = Stage?.Invoke(now) ?? now;
                }

                var seen = _board.SeenBy(user);
                var (elsewhere, noRoom) = Overflow(seen);
                return new WidgetScene(
                    seen.Select(w => new WidgetPlace(w.Id, w.Kind, w.Size, w.Period, w.ChannelOf(user), w.Spot, Of(w.ChannelOf(user), w.Period), _waiting.Contains(w.Id))).ToList(),
                    _identity.Channels, _board.Opacity, _board.Hidden, _board.Locked, _board.ClickThrough, _board.OnTop)
                {
                    Screens = _screens, Screen = _board.Screen, ScreenName = _board.ScreenName, Elsewhere = elsewhere, NoRoom = noRoom,
                };
            }
        }
    }

    /// <summary>Under the lock. With one screen the page has nothing to say about it.</summary>
    private (int Elsewhere, int NoRoom) Overflow(IReadOnlyList<WidgetEntry> seen)
    {
        if (_screens.Count < 2 || WidgetScreens.Away(_board.Screen, _screens)) return (0, 0);
        var target = WidgetScreens.Chosen(_board.Screen, _screens);
        var boxes = _board.Boxes(seen, _screens, _iconsAtRight);
        var elsewhere = seen.Zip(boxes).Count(p =>
        {
            if (p.Second is not { } box || WidgetScreens.Away(p.First.Spot?.Screen, _screens)) return false;
            var home = p.First.Spot is { } spot && !_beside.Contains(p.First.Id) ? WidgetScreens.Chosen(spot.Screen, _screens) : target;
            return WidgetPlacer.ScreenOf(box, _screens) != home;
        });
        return (elsewhere, boxes.Count(b => b is null));
    }

    // ---- The screens ----

    /// <summary>
    /// The resolution, the scaling or the monitors may have changed. What was chosen and saved stays, so all go back when the
    /// screen does. True when anything changed. On any thread.
    /// </summary>
    public bool LookAtScreens()
    {
        if (!ReadScreens()) return false;
        Tell();
        return true;
    }

    private bool ReadScreens()
    {
        var (screens, iconsAtRight) = Room?.Invoke() ?? ([], false);
        bool adopted;
        lock (_gate)
        {
            // None for a moment, while Windows changes them
            if (screens.Count == 0 || (screens.SequenceEqual(_screens) && iconsAtRight == _iconsAtRight)) return false;
            (_screens, _iconsAtRight) = (screens, iconsAtRight);
            adopted = _board.Adopt(screens) && _active;
        }

        if (adopted) Save();
        return true;
    }

    /// <summary>All the widgets go to this screen, and new ones after them.</summary>
    /// <param name="id">Null for the main one, whichever it is</param>
    public void ChooseScreen(string? id)
    {
        ReadScreens();
        Change(b =>
        {
            if (_screens.Count == 0) return;
            b.ChooseScreen(id, _identity.UserId, _screens, _iconsAtRight);
            _beside.Clear();
        });
    }

    /// <summary>These widgets go to a screen, beside those that are there. The choice for the others stays.</summary>
    /// <returns>The kinds of those without room there, which stay where they are</returns>
    public IReadOnlyList<WidgetKind> SendTo(IReadOnlyCollection<string> ids, string screen)
    {
        ReadScreens();
        IReadOnlyList<WidgetKind> stayed = [];
        Change(b =>
        {
            if (WidgetScreens.Find(screen, _screens) is not { } to) return;
            var full = b.SendTo(ids, to, _identity.UserId, _screens, _iconsAtRight);
            _beside.ExceptWith(ids.Except(full.Select(w => w.Id)));
            stayed = full.Select(w => w.Kind).ToList();
        });
        return stayed;
    }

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
                foreach (var user in _board.Widgets.SelectMany(w => w.Channels.Keys).Distinct().Where(u => _shell.AccountList.All(a => a.UserId != u)).ToList()) forgotten |= _board.Forget(user);
        }

        if (forgotten) Save();
        if (identity.State != WidgetSignIn.Unreachable && identity.State != WidgetSignIn.Starting) _retried = 0;
        // Then the channels that this account chose: a new account is always "starting" at first, and nothing is asked for yet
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
                var channels = _shell.Channels.Select(c => new WidgetChannel(c.Id, NameOf(c), !_analytics.IsHidden && c.Can("analytics.view"), live && (c.Can("live.manage") || c.Can("live.moderate")),
                    Uri.TryCreate(c.AvatarUrl, UriKind.Absolute, out var logo) && (logo.Scheme == Uri.UriSchemeHttps || logo.IsFile) ? logo : null)).ToList();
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
        lock (_gate)
        {
            _board = WidgetBoard.Load(_path);
            _board.Adopt(_screens);
            _beside.Clear();
        }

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
            var user = _identity.UserId;
            ask = new WidgetAsk(_board.SeenBy(user).Select(w => new WidgetWant(w.Kind, w.ChannelOf(user), w.Period)).Distinct().ToList(), Pace);
            on = On && !_ended;
        }

        Feed.Want(ask);
        Feed.Run(on);
        Tell();
    }

    /// <param name="channel">Null: the one open in Studio</param>
    public void Add(WidgetKind kind, WidgetSize size = WidgetSize.Medium, string? channel = null) => Change(b =>
    {
        b.Widgets.Add(New(kind, WidgetBoard.SizesOf(kind).Contains(size) ? size : WidgetSize.Medium, channel));
        // Adding one is asking to see it
        b.Hidden = false;
    });

    /// <summary>
    /// The widgets of a set that a channel has none of yet, laid out together. What is on the desktop stays as it is: its place,
    /// its size and its period. On a screen with little room left some come smaller. While the chosen screen is not connected they
    /// get no places yet: they are on the main one for now, and find theirs when it is back.
    /// </summary>
    /// <param name="channel">Null: the one open in Studio</param>
    public void Add(WidgetSet set, string? channel = null)
    {
        ReadScreens();
        Change(b =>
        {
            var parts = Missing(b, set, channel);
            var added = parts.Select(p => New(p.Kind, p.Size, channel)).ToList();
            if (_screens.Count > 0) Place(b, added, b.Boxes(b.SeenBy(_identity.UserId), _screens, _iconsAtRight).OfType<PixelBox>().ToList(), smaller: true);
            b.Widgets.AddRange(added);
            b.Hidden = false;
        });
    }

    /// <summary>What a set would add for a channel; empty when all of it is on the desktop.</summary>
    public IReadOnlyList<WidgetKind> Missing(WidgetSet set, string? channel)
    {
        lock (_gate) return Missing(_board, set, channel).Select(p => p.Kind).ToList();
    }

    /// <summary>Without what the account may not see of the channel.</summary>
    private List<(WidgetKind Kind, WidgetSize Size)> Missing(WidgetBoard board, WidgetSet set, string? channel)
    {
        var user = _identity.UserId;
        var there = board.SeenBy(user).Where(w => w.ChannelOf(user) == channel).Select(w => w.Kind).ToHashSet();
        var sees = channel is null ? null : _identity.Channels.FirstOrDefault(c => c.Id == channel);
        return WidgetBoard.PartsOf(set).Where(p => !there.Contains(p.Kind) && sees?.Sees(p.Kind) != false).ToList();
    }

    /// <summary>Under the lock.</summary>
    private WidgetEntry New(WidgetKind kind, WidgetSize size, string? channel)
    {
        var entry = new WidgetEntry { Kind = kind, Size = size };
        if (channel is not null && _identity.UserId is { } user) entry.Channels[user] = channel;
        return entry;
    }

    /// <summary>
    /// Under the lock. Gives a group its places, on the chosen screen or on the first other one that has room for all of it. One
    /// that finds none keeps none.
    /// </summary>
    private void Place(WidgetBoard board, IReadOnlyList<WidgetEntry> group, List<PixelBox> taken, bool smaller)
    {
        if (group.Count == 0 || _screens.Count == 0 || WidgetScreens.Away(board.Screen, _screens)) return;
        var target = WidgetScreens.Chosen(board.Screen, _screens);
        var sizes = group.Select(w => w.Size).ToList();
        IReadOnlyList<WidgetSize> small = group.Select(w => WidgetBoard.SizesOf(w.Kind)[0]).ToList();
        var tries = (from size in smaller && !small.SequenceEqual(sizes) ? new[] { sizes, small } : [sizes]
            from screen in WidgetPlacer.InTurn(_screens, target)
            select (Sizes: size, Screen: screen, Boxes: WidgetPlacer.Together(size, screen, taken, _iconsAtRight))).ToList();
        // The first with a place for each, else the one with the most
        var best = tries.MinBy(t => t.Boxes.Count(b => b is null));
        for (var i = 0; i < group.Count; i++)
        {
            group[i].Size = best.Sizes[i];
            group[i].Spot = null;
            if (best.Boxes[i] is not { } box) continue;
            group[i].Spot = WidgetPlacer.SpotOf(box, _screens, followsMain: board.Screen is null);
            taken.Add(box);
            if (best.Screen != target) _beside.Add(group[i].Id);
        }
    }

    public void Remove(string id) => Change(b => b.Widgets.RemoveAll(w => w.Id == id));

    /// <summary>All of these at once.</summary>
    public void Remove(IReadOnlyCollection<string> ids) => Change(b => b.Widgets.RemoveAll(w => ids.Contains(w.Id)));

    public void Resize(string id, WidgetSize size) => Change(b =>
    {
        if (b.Find(id) is { } w && WidgetBoard.SizesOf(w.Kind).Contains(size)) w.Size = size;
    });

    /// <param name="byHand">By a person; else it is a new one that got its first place</param>
    public void Move(string id, WidgetSpot spot, bool byHand = true) => Change(b =>
    {
        if (b.Find(id) is not { } w) return;
        // The chosen screen had no room for it
        if (!byHand && w.Spot is null && _screens.Count > 0 && WidgetScreens.Chosen(spot.Screen, _screens) != WidgetScreens.Chosen(b.Screen, _screens)) _beside.Add(id);
        else if (byHand) _beside.Remove(id);
        w.Spot = spot;
    });

    /// <param name="channel">Null: the one open in Studio</param>
    public void ChooseChannel(string id, string? channel) => Change(b =>
    {
        if (_identity.UserId is not { } user || b.Find(id) is not { } w) return;
        if (channel is null) w.Channels.Remove(user);
        else w.Channels[user] = channel;
    });

    public void ChoosePeriod(string id, AnalyticsRangePreset period) => Change(b =>
    {
        if (WidgetBoard.Periods.Contains(period) && b.Find(id) is { } w) w.Period = period;
    });

    /// <summary>The desktop had no free place for these. They are kept, and shown when there is one.</summary>
    public void Wait(IReadOnlySet<string> ids)
    {
        lock (_gate)
        {
            if (_waiting.SetEquals(ids)) return;
            _waiting = ids;
        }

        Tell();
    }

    public void SetOpacity(int percent) => Change(b => b.Opacity = Math.Clamp(percent, WidgetBoard.LeastOpacity, 100));

    /// <summary>Every widget goes back to the first free places, each channel's together.</summary>
    public void PlaceAgain()
    {
        ReadScreens();
        var groups = Scene.Groups.Select(g => g.Places.OrderBy(p => p.Kind).Select(p => p.Id).ToList()).ToList();
        Change(b =>
        {
            var taken = new List<PixelBox>();
            _beside.Clear();
            foreach (var group in groups)
            {
                var widgets = group.Select(b.Find).OfType<WidgetEntry>().ToList();
                foreach (var w in widgets) w.Spot = null;
                Place(b, widgets, taken, smaller: false);
            }
        });
    }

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
    /// <param name="id">The widget it was asked for on; null is all of them</param>
    public void Refresh(string? id = null)
    {
        WidgetWant? only;
        lock (_gate) only = id is not null && _board.Find(id) is { } w ? new WidgetWant(w.Kind, w.ChannelOf(_identity.UserId), w.Period) : null;
        _onUi(Retry);
        _ = Feed.RefreshAsync(only);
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
