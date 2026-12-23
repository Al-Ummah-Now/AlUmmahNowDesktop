using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.Studio.Widgets;

/// <summary>Why nothing is asked for a while: nobody is looking.</summary>
[Flags]
public enum WidgetPauses
{
    None = 0,
    Locked = 1,
    ScreenOff = 2,
    Asleep = 4,
}

/// <summary>
/// One fetch for all the widgets, through the app's own API clients and its one sign-in. Only the parts that a widget on the
/// desktop shows are asked for, each at the pace of Settings → Update widgets (<see cref="WidgetPaces.Every"/>), and less and
/// less often while the server does not answer. An account's figures are dropped the moment it signs out or another one comes;
/// nothing is written to disk, and figures and titles never reach the log.
/// </summary>
public sealed class WidgetFeed : IDisposable
{
    public const int TopVideos = 8;

    /// <summary>Days of the newest video's chart.</summary>
    public const int VideoDays = 28;

    private static readonly Logger Logger = Log.For("widgets");
    private static readonly TimeSpan Pulse = TimeSpan.FromSeconds(5);

    /// <summary>A second Refresh this soon after a good answer has nothing new to bring.</summary>
    private static readonly TimeSpan Settled = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan[] Waits =
        [TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(4), TimeSpan.FromMinutes(8), TimeSpan.FromMinutes(15)];

    /// <summary>A scheduled stream is looked at closely from this long before its start.</summary>
    private static readonly TimeSpan AirSoon = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan AirLate = TimeSpan.FromHours(2);

    /// <summary>One part's schedule.</summary>
    private sealed class Turn
    {
        public DateTimeOffset Due = DateTimeOffset.MinValue;
        public int Failures;

        /// <summary>One more each time what it had was dropped: an answer asked for before that is dropped too.</summary>
        public int Generation;

        /// <summary>When the last good answer came, by the schedule's clock.</summary>
        public DateTimeOffset? Good;

        /// <summary>The server said to wait until then: a refresh by hand waits too.</summary>
        public DateTimeOffset Held = DateTimeOffset.MinValue;

        /// <summary>It waits after a failure, and is not left to the person ("Only when I refresh").</summary>
        public bool Waits => Failures > 0 && Due != DateTimeOffset.MaxValue;
    }

    private readonly IStudioAnalyticsApi _analytics;
    private readonly IStudioDashboardApi _content;
    private readonly IStudioLiveApi _live;
    private readonly Func<DateTimeOffset> _now;
    private readonly TimeZoneInfo? _zone;
    private readonly TimeProvider _clock;
    private readonly Func<double> _jitter;
    private readonly object _gate = new();
    private readonly CancellationTokenSource _closed = new();
    private readonly Dictionary<WidgetPart, Turn> _turns = Enum.GetValues<WidgetPart>().ToDictionary(p => p, _ => new Turn());

    private WidgetIdentity _identity = WidgetIdentity.Starting;
    private WidgetAsk _ask = new(Array.Empty<WidgetKind>(), null, AnalyticsRangePreset.Days28, WidgetPaces.Default);
    private WidgetSnapshot _current = new();
    private WidgetPauses _pauses;
    private bool _busy;
    private ITimer? _timer;

    /// <param name="now">The app's clock, for the days asked for and the times shown; the demo pins it</param>
    /// <param name="clock">For the schedule</param>
    /// <param name="jitter">0 to 1; keeps many computers from asking in the same second</param>
    public WidgetFeed(IStudioAnalyticsApi analytics, IStudioDashboardApi content, IStudioLiveApi live, Func<DateTimeOffset>? now = null, TimeZoneInfo? zone = null,
        TimeProvider? clock = null, Func<double>? jitter = null)
    {
        _analytics = analytics;
        _content = content;
        _live = live;
        _clock = clock ?? TimeProvider.System;
        _now = now ?? _clock.GetUtcNow;
        _zone = zone;
        _jitter = jitter ?? Random.Shared.NextDouble;
    }

    /// <summary>Raised on any thread.</summary>
    public event EventHandler? Changed;

    /// <summary>The server refused the sign-in. On any thread; the app's shell asks the person to sign in again.</summary>
    public event EventHandler? AuthRequired;

    public WidgetSnapshot Current { get { lock (_gate) return _current; } }

    public bool Running { get { lock (_gate) return _timer != null; } }

    public WidgetPauses Paused { get { lock (_gate) return _pauses; } }

    /// <summary>When a part is asked for next.</summary>
    internal DateTimeOffset DueOf(WidgetPart part) { lock (_gate) return _turns[part].Due; }

    /// <summary>Who is signed in changed, or may have.</summary>
    public void Use(WidgetIdentity identity)
    {
        lock (_gate)
        {
            // Another account, or none: nothing of the one before stays, not for a moment
            if (identity.UserId != _identity.UserId || identity.State is WidgetSignIn.SignedOut or WidgetSignIn.Expired or WidgetSignIn.NoChannel) Drop(Enum.GetValues<WidgetPart>());
            if (identity.UserId != _identity.UserId) _current = _current with { Channel = null };
            _identity = identity;
            Aim();
        }

        Told();
        if (Running) _ = TickAsync();
    }

    /// <summary>The widgets on the desktop, their channel, their period or the pace changed.</summary>
    public void Want(WidgetAsk ask)
    {
        lock (_gate)
        {
            if (ask with { Kinds = _ask.Kinds } == _ask && ask.Kinds.ToHashSet().SetEquals(_ask.Kinds)) return;
            var pace = _ask.Pace != ask.Pace;
            if (_ask.Period != ask.Period) Drop(WidgetPart.Period, WidgetPart.Before, WidgetPart.Top);
            _ask = ask;
            Aim();
            if (pace) Repace();
        }

        Told();
        if (Running) _ = TickAsync();
    }

    /// <summary>With no widget on show nothing is asked.</summary>
    public void Run(bool on)
    {
        lock (_gate)
        {
            if (on == (_timer != null) || _closed.IsCancellationRequested) return;
            if (on)
            {
                _timer = _clock.CreateTimer(_ => _ = TickAsync(), null, TimeSpan.Zero, Pulse);
            }
            else
            {
                _timer!.Dispose();
                _timer = null;
            }
        }
    }

    /// <summary>The computer was locked, its screen went off or it sleeps; or the end of that, after which what is due is asked for at once.</summary>
    public Task PauseAsync(WidgetPauses why, bool on)
    {
        lock (_gate)
        {
            var before = _pauses;
            _pauses = on ? _pauses | why : _pauses & ~why;
            if (before == _pauses || _pauses != WidgetPauses.None) return Task.CompletedTask;
            // A wait after a failure ends here: the network is likely to have come back with the computer
            foreach (var turn in _turns.Values.Where(t => t.Waits)) turn.Due = turn.Held;
        }

        return Running ? TickAsync() : Task.CompletedTask;
    }

    /// <summary>The network came back: a wait after a failure ends.</summary>
    public Task WakeAsync()
    {
        lock (_gate)
        {
            foreach (var turn in _turns.Values.Where(t => t.Waits)) turn.Due = turn.Held;
        }

        return Running ? TickAsync() : Task.CompletedTask;
    }

    /// <summary>Asked for by a person: now, whatever the schedule says, except what is seconds old.</summary>
    public Task RefreshAsync()
    {
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            foreach (var turn in _turns.Values)
            {
                if (turn.Failures == 0 && turn.Good is { } good && now - good < Settled) continue;
                turn.Due = turn.Held;
                turn.Failures = 0;
            }
        }

        return TickAsync(asked: true);
    }

    // ---- What is asked for ----

    /// <summary>Which channel the figures are of, from who is signed in and what was chosen; a change drops the ones before.</summary>
    private void Aim()
    {
        var problem = _identity.State switch
        {
            WidgetSignIn.SignedOut or WidgetSignIn.Expired => WidgetProblem.SignedOut,
            WidgetSignIn.NoChannel => WidgetProblem.NoChannel,
            WidgetSignIn.Unreachable when _current.Channel == null => WidgetProblem.Offline,
            _ => WidgetProblem.None,
        };
        var channel = _current.Channel;
        if (_identity.State == WidgetSignIn.Ready)
        {
            channel = _identity.Channels.FirstOrDefault(c => c.Id == (_ask.ChannelId ?? _identity.OpenChannel));
            if (channel == null) problem = _ask.ChannelId != null ? WidgetProblem.ChannelGone : WidgetProblem.NoChannel;
        }
        else if (problem != WidgetProblem.None || _identity.UserId == null) channel = null;

        if (channel?.Id != _current.Channel?.Id) Drop(Enum.GetValues<WidgetPart>());
        // What the account may not see any more does not stay on the desktop
        if (channel is { SeesAnalytics: false }) Drop(WidgetPart.Period, WidgetPart.Before, WidgetPart.Top, WidgetPart.Newest, WidgetPart.Video);
        if (channel is { SeesLive: false }) Drop(WidgetPart.Streams, WidgetPart.Air);
        _current = _current with { Problem = problem, Expired = _identity.State == WidgetSignIn.Expired, Channel = channel, Range = _ask.Period };
    }

    private void Drop(params WidgetPart[] parts)
    {
        foreach (var part in parts)
        {
            var turn = _turns[part];
            turn.Generation++;
            (turn.Due, turn.Failures, turn.Good) = (DateTimeOffset.MinValue, 0, null);
            _current = part switch
            {
                WidgetPart.Period => _current with { Period = WidgetPiece<WidgetPeriod>.Waiting },
                WidgetPart.Before => _current with { Before = WidgetPiece<WidgetPeriod>.Waiting },
                WidgetPart.Top => _current with { Top = WidgetPiece<WidgetTop>.Waiting },
                WidgetPart.Newest => _current with { Newest = WidgetPiece<WidgetNewest>.Waiting },
                WidgetPart.Video => _current with { Video = WidgetPiece<WidgetVideo>.Waiting },
                WidgetPart.Streams => _current with { Streams = WidgetPiece<WidgetStreams>.Waiting },
                _ => _current with { Air = WidgetPiece<StudioLiveState>.Waiting },
            };
        }
    }

    /// <summary>Another pace counts from the last good answer, not from now.</summary>
    private void Repace()
    {
        foreach (var (part, turn) in _turns)
        {
            if (turn.Failures > 0) turn.Due = turn.Waits ? turn.Due : turn.Held;
            else if (turn.Good is { } good) turn.Due = After(part, good);
        }
    }

    private DateTimeOffset After(WidgetPart part, DateTimeOffset good) =>
        WidgetPaces.Every(_ask.Pace, part, _current.Period.Value?.Data.TotalVideos ?? 0) is { } every ? good + every + every * 0.1 * _jitter() : DateTimeOffset.MaxValue;

    private bool Asks(WidgetPart part)
    {
        if (_current.Channel is not { } channel || _current.Problem != WidgetProblem.None) return false;
        if (!(part is WidgetPart.Streams or WidgetPart.Air ? channel.SeesLive : channel.SeesAnalytics)) return false;
        return _ask.Kinds.Any(k => WidgetPaces.PartsOf(k).Contains(part));
    }

    private (AnalyticsDateWindow Current, AnalyticsDateWindow? Before) Windows() => AnalyticsDateWindow.ForPreset(_ask.Period, _now(), createdAt: null, zone: _zone);

    internal async Task TickAsync(bool asked = false)
    {
        string channel;
        AnalyticsRangePreset period;
        List<Task> work;
        lock (_gate)
        {
            if (_busy || _closed.IsCancellationRequested || _identity.State != WidgetSignIn.Ready || _current.Channel is not { } aimed) return;
            if (_pauses != WidgetPauses.None && !asked) return;
            var now = _clock.GetUtcNow();
            var (window, before) = Windows();
            // Midnight passed: the period is another one. "Only when I refresh" keeps the days it was asked for
            if (_ask.Pace != WidgetPace.Manual && _current.Period.Value is { } shown && shown.Window.DateTo != window.DateTo)
                foreach (var part in new[] { WidgetPart.Period, WidgetPart.Before }) if (_turns[part].Failures == 0) _turns[part].Due = DateTimeOffset.MinValue;
            bool Due(WidgetPart part) => Asks(part) && _turns[part].Due <= now;

            (channel, period) = (aimed.Id, _ask.Period);
            work = new List<Task>();
            if (Due(WidgetPart.Period))
                work.Add(AskAsync(WidgetPart.Period, async ct => new WidgetPeriod(window, await _analytics.GetChannelAnalyticsAsync(channel, window, ct).ConfigureAwait(false)), s => s.Period, (s, p) => s with { Period = p }));
            if (before != null && Due(WidgetPart.Before))
                work.Add(AskAsync(WidgetPart.Before, async ct => new WidgetPeriod(before, await _analytics.GetChannelAnalyticsAsync(channel, before, ct).ConfigureAwait(false)), s => s.Before, (s, p) => s with { Before = p }));
            if (Due(WidgetPart.Top))
                work.Add(AskAsync(WidgetPart.Top, async ct => new WidgetTop((await _analytics.GetTopContentAsync(channel, window, TopContentSort.Views, null, TopVideos, ct).ConfigureAwait(false)).Items), s => s.Top, (s, p) => s with { Top = p }));
            if (Due(WidgetPart.Newest) || (Due(WidgetPart.Video) && _current.Newest.Value?.Video != null)) work.Add(LatestAsync(channel, Due(WidgetPart.Newest), Due(WidgetPart.Video)));
            if (Due(WidgetPart.Streams) || (Due(WidgetPart.Air) && Watched() != null)) work.Add(OnAirAsync(channel, Due(WidgetPart.Streams), Due(WidgetPart.Air)));
            if (work.Count == 0) return;
            _busy = true;
        }

        try
        {
            Set(s => s with { Refreshing = true });
            await Task.WhenAll(work).ConfigureAwait(false);
        }
        finally
        {
            bool again;
            lock (_gate)
            {
                _busy = false;
                // Another account, channel or period came meanwhile, and could not ask while this one was
                again = _current.Channel?.Id != channel || _ask.Period != period;
            }

            Set(s => s with { Refreshing = false });
            if (again) await TickAsync(asked).ConfigureAwait(false);
        }
    }

    private async Task LatestAsync(string channel, bool newest, bool video)
    {
        if (newest)
        {
            await AskAsync(WidgetPart.Newest, async ct =>
            {
                // The desktop may be seen by others: a private video is not named on it
                var page = await _content.ListContentAsync(channel, "published", 5, "newest", ct).ConfigureAwait(false);
                return new WidgetNewest(page.FirstOrDefault(v => v.IsPublic));
            }, s => s.Newest, (s, p) => s with { Newest = p }).ConfigureAwait(false);
        }

        DashboardVideo? found;
        lock (_gate)
        {
            if (_current.Channel?.Id != channel || _current.Newest.Value?.Video is not { } known) return;
            found = known;
            if (_current.Video.Value is { } had && had.VideoId != known.Id)
            {
                Drop(WidgetPart.Video);
                video = true;
            }

            if (!video) return;
        }

        var zone = _zone ?? TimeZoneInfo.Local;
        var today = TimeZoneInfo.ConvertTime(_now(), zone).Date;
        var from = today.AddDays(-(VideoDays - 1));
        if (found.DateCreated is { } made && TimeZoneInfo.ConvertTime(made, zone).Date is var day && day > from) from = day > today ? today : day;
        var window = new AnalyticsDateWindow(AnalyticsDateWindow.Day(from), AnalyticsDateWindow.Day(today), AnalyticsDateWindow.IanaId(zone));
        await AskAsync(WidgetPart.Video, async ct => new WidgetVideo(found.Id, await _analytics.GetVideoAnalyticsAsync(channel, found.Id, window, ct).ConfigureAwait(false)),
            s => s.Video, (s, p) => s with { Video = p }).ConfigureAwait(false);
    }

    /// <summary>The stream worth looking at closely: on air, or about to be.</summary>
    private StudioLiveStream? Watched()
    {
        if (_current.Streams.Value is not { } streams) return null;
        if (streams.OnAir != null) return streams.OnAir;
        return streams.Next is { ScheduledStartTime: { } start } next && start - _now() < AirSoon && _now() - start < AirLate ? next : null;
    }

    private async Task OnAirAsync(string channel, bool streams, bool air)
    {
        if (streams)
        {
            await AskAsync(WidgetPart.Streams, async ct =>
            {
                var page = await _live.ListLiveStreamsAsync(channel, null, 30, ct).ConfigureAwait(false);
                var now = _now();
                return new WidgetStreams(
                    page.Items.FirstOrDefault(s => s.Status == StudioLiveStatus.Live),
                    // One that should have begun long ago is not "next"
                    page.Items.Where(s => s is { Status: StudioLiveStatus.Scheduled, ScheduledStartTime: { } at } && now - at < AirLate).OrderBy(s => s.ScheduledStartTime).FirstOrDefault());
            }, s => s.Streams, (s, p) => s with { Streams = p }).ConfigureAwait(false);
        }

        StudioLiveStream? watched;
        lock (_gate)
        {
            if (_current.Channel?.Id != channel) return;
            watched = Watched();
            if (watched == null || (_current.Air.Value is { } had && had.StreamId != watched.Id))
            {
                Drop(WidgetPart.Air);
                air = true;
            }

            if (watched == null || !air) return;
        }

        await AskAsync(WidgetPart.Air, async ct =>
        {
            var state = await _live.GetLiveStateAsync(watched.Id, channel, ct).ConfigureAwait(false);
            // Named by the stream it was asked of: what tells one stream's state from another's
            state.StreamId = watched.Id;
            return state;
        }, s => s.Air, (s, p) => s with { Air = p }).ConfigureAwait(false);
        lock (_gate)
        {
            // It began or ended: the list is read again, once, to say what comes now
            if (_current.Air.Value is { } state && state.StreamId == watched.Id && state.Status != watched.Status && _turns[WidgetPart.Streams].Failures == 0) _turns[WidgetPart.Streams].Due = DateTimeOffset.MinValue;
        }
    }

    // ---- One request ----

    private async Task AskAsync<T>(WidgetPart part, Func<CancellationToken, Task<T>> ask, Func<WidgetSnapshot, WidgetPiece<T>> read, Func<WidgetSnapshot, WidgetPiece<T>, WidgetSnapshot> put) where T : class
    {
        int generation;
        lock (_gate) generation = _turns[part].Generation;
        T? value = null;
        var problem = WidgetProblem.None;
        TimeSpan? asked = null;
        // Never on the caller's thread, which may be the window's or hold the lock
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        try
        {
            value = await ask(_closed.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_closed.IsCancellationRequested)
        {
            return;
        }
        catch (AuthRequiredException)
        {
            problem = WidgetProblem.SignedOut;
        }
        catch (RateLimitedException ex)
        {
            (problem, asked) = (WidgetProblem.Failed, ex.RetryAfter);
        }
        catch (StudioApiException ex)
        {
            problem = ex.IsNetwork ? WidgetProblem.Offline
                : ex.HidesFeature || ex.Status == 403 ? WidgetProblem.NoAccess
                : ex.Status == 404 && part is WidgetPart.Period or WidgetPart.Before ? WidgetProblem.ChannelGone
                : WidgetProblem.Failed;
        }
#pragma warning disable CA1031 // Whatever it was, the widgets keep their figures and ask again later.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Logger.Warn($"{part} could not be read: {ex.GetType().Name}");
            problem = ex is HttpRequestException or OperationCanceledException ? WidgetProblem.Offline : WidgetProblem.Failed;
        }

        if (problem != WidgetProblem.None) Logger.Info($"{part}: {problem}");
        lock (_gate)
        {
            var turn = _turns[part];
            if (generation != turn.Generation) return;
            var now = _clock.GetUtcNow();
            var had = read(_current);
            if (problem == WidgetProblem.None)
            {
                _current = put(_current, new WidgetPiece<T>(value, _now(), WidgetProblem.None));
                (turn.Failures, turn.Good) = (0, now);
                turn.Due = After(part, now);
            }
            else
            {
                // What the account may not see any more does not stay on the desktop
                var keep = problem is WidgetProblem.Offline or WidgetProblem.Failed;
                _current = put(_current, new WidgetPiece<T>(keep ? had.Value : null, keep ? had.At : null, problem));
                var wait = keep ? Waits[Math.Min(turn.Failures, Waits.Length - 1)] : Waits[^1];
                if (asked is { } least)
                {
                    if (least > TimeSpan.FromHours(1)) least = TimeSpan.FromHours(1);
                    if (least > wait) wait = least;
                    turn.Held = now + least;
                }

                turn.Failures++;
                // "Only when I refresh": with figures to show, the person asks again, not the clock
                turn.Due = _ask.Pace == WidgetPace.Manual && keep && had.Value != null ? DateTimeOffset.MaxValue : now + wait + wait * 0.1 * _jitter();
            }
        }

        Told();
        if (problem == WidgetProblem.SignedOut) AuthRequired?.Invoke(this, EventArgs.Empty);
    }

    private void Set(Func<WidgetSnapshot, WidgetSnapshot> change)
    {
        lock (_gate)
        {
            var next = change(_current);
            if (next == _current) return;
            _current = next;
        }

        Told();
    }

    private void Told() => Changed?.Invoke(this, EventArgs.Empty);

    public void Dispose()
    {
        Run(false);
        _closed.Cancel();
    }
}
