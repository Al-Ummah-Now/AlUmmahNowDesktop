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
/// One fetch for all the widgets, through the app's own API clients and its one sign-in. Each has its own channel and period;
/// those with the same ones share one request, and what no widget on the desktop shows is not asked for. Each part comes at the
/// pace of Settings → Update widgets (<see cref="WidgetPaces.Every"/>), and less and less often while the server does not answer
/// for it: one channel that fails, or is gone, changes nothing for the others. The requests are spread over time. An account's
/// figures are dropped the moment it signs out or another one comes; nothing is written to disk, and figures and titles never
/// reach the log.
/// </summary>
public sealed class WidgetFeed : IDisposable
{
    public const int TopVideos = 8;

    /// <summary>Days of the newest video's chart.</summary>
    public const int VideoDays = 28;

    /// <summary>No more figures than this are renewed each <see cref="Pulse"/>, the longest overdue first; the rest wait for the next.</summary>
    internal const int Spread = 6;

    /// <summary>Requests on their way at a time: of one channel, so a slow one leaves room for the others, and of all.</summary>
    internal const int AtATimeOfOne = 2, AtATime = 6;

    internal static readonly TimeSpan Pulse = TimeSpan.FromSeconds(5);
    private static readonly Logger Logger = Log.For("widgets");

    /// <summary>A second Refresh this soon after a good answer has nothing new to bring.</summary>
    private static readonly TimeSpan Settled = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan[] Waits =
        [TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(4), TimeSpan.FromMinutes(8), TimeSpan.FromMinutes(15)];

    /// <summary>A scheduled stream is looked at closely from this long before its start.</summary>
    private static readonly TimeSpan AirSoon = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan AirLate = TimeSpan.FromHours(2);

    /// <summary>What one request brings: a part, of a channel, and of a period where it has one.</summary>
    private readonly record struct Key(string Channel, WidgetPart Part, AnalyticsRangePreset? Period)
    {
        public static Key Of(string channel, WidgetPart part, AnalyticsRangePreset period) => new(channel, part, WidgetPaces.HasPeriod(part) ? period : null);
    }

    /// <summary>One request's last good answer, and its schedule. What it had is dropped with it: an answer that comes later finds another one in its place.</summary>
    private sealed class Turn
    {
        public object? Value;
        public DateTimeOffset? At;
        public WidgetProblem Problem;

        public DateTimeOffset Due = DateTimeOffset.MinValue;
        public int Failures;
        public bool Asking;

        /// <summary>When the last good answer came, by the schedule's clock.</summary>
        public DateTimeOffset? Good;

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
    private readonly Dictionary<Key, Turn> _turns = [];
    private readonly Dictionary<string, SemaphoreSlim> _lanes = [];
    private readonly SemaphoreSlim _slots = new(AtATime);

    private WidgetIdentity _identity = WidgetIdentity.Starting;

    /// <summary>The account's channels when they were last read: a moment without a network takes nothing off the desktop.</summary>
    private WidgetIdentity? _known;
    private WidgetAsk _ask = new([], WidgetPaces.Default);
    private WidgetPauses _pauses;

    /// <summary>The server said to wait until then: everything does, also a refresh by hand.</summary>
    private DateTimeOffset _held = DateTimeOffset.MinValue;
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

    public bool Running { get { lock (_gate) return _timer != null; } }

    public WidgetPauses Paused { get { lock (_gate) return _pauses; } }

    /// <summary>The account's sign-in was refused, and it has not signed in again.</summary>
    public bool Refused { get { lock (_gate) return _turns.Values.Any(t => t.Problem == WidgetProblem.SignedOut); } }

    /// <summary>When a part is asked for next; null when it is not asked for.</summary>
    internal DateTimeOffset? DueOf(string channel, WidgetPart part, AnalyticsRangePreset period = AnalyticsRangePreset.Days28)
    {
        lock (_gate) return _turns.GetValueOrDefault(Key.Of(channel, part, period))?.Due;
    }

    /// <summary>What a widget draws from.</summary>
    /// <param name="channelId">The channel chosen for it; null follows Studio</param>
    public WidgetSnapshot Of(string? channelId, AnalyticsRangePreset period)
    {
        lock (_gate)
        {
            var problem = _identity.State switch
            {
                WidgetSignIn.SignedOut or WidgetSignIn.Expired => WidgetProblem.SignedOut,
                WidgetSignIn.NoChannel => WidgetProblem.NoChannel,
                WidgetSignIn.Unreachable when _known == null => WidgetProblem.Offline,
                _ => WidgetProblem.None,
            };
            var channel = problem == WidgetProblem.None ? Find(channelId) : null;
            if (_known != null && channel == null && problem == WidgetProblem.None) problem = channelId != null ? WidgetProblem.ChannelGone : WidgetProblem.NoChannel;
            var shown = new WidgetSnapshot { Problem = problem, Expired = _identity.State == WidgetSignIn.Expired, Channel = channel, Range = period };
            return channel is null ? shown : shown with
            {
                Refreshing = Enum.GetValues<WidgetPart>().Any(p => _turns.GetValueOrDefault(Key.Of(channel.Id, p, period)) is { Asking: true }),
                Period = Piece<WidgetPeriod>(WidgetPart.Period),
                Before = Piece<WidgetPeriod>(WidgetPart.Before),
                Top = Piece<WidgetTop>(WidgetPart.Top),
                Newest = Piece<WidgetNewest>(WidgetPart.Newest),
                Video = Piece<WidgetVideo>(WidgetPart.Video),
                Streams = Piece<WidgetStreams>(WidgetPart.Streams),
                Air = Piece<StudioLiveState>(WidgetPart.Air),
            };

            WidgetPiece<T> Piece<T>(WidgetPart part) where T : class =>
                _turns.TryGetValue(Key.Of(channel.Id, part, period), out var turn) ? new WidgetPiece<T>((T?)turn.Value, turn.At, turn.Problem) : WidgetPiece<T>.Waiting;
        }
    }

    /// <summary>Who is signed in changed, or may have.</summary>
    public void Use(WidgetIdentity identity)
    {
        lock (_gate)
        {
            // Another account, or none: nothing of the one before stays, not for a moment
            if (identity.UserId != _identity.UserId || identity.State is WidgetSignIn.SignedOut or WidgetSignIn.Expired or WidgetSignIn.NoChannel)
            {
                _turns.Clear();
                (_known, _held) = (null, DateTimeOffset.MinValue);
            }

            _identity = identity;
            if (identity.State == WidgetSignIn.Ready) _known = identity;
            Aim();
        }

        Told();
        if (Running) _ = TickAsync();
    }

    /// <summary>The widgets on the desktop, a channel or a period of theirs, or the pace changed.</summary>
    public void Want(WidgetAsk ask)
    {
        lock (_gate)
        {
            if (ask.Pace == _ask.Pace && ask.Wants.ToHashSet().SetEquals(_ask.Wants)) return;
            var pace = _ask.Pace != ask.Pace;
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
        }

        // A wait after a failure ends here: the network is likely to have come back with the computer
        return WakeAsync();
    }

    /// <summary>The network came back: a wait after a failure ends.</summary>
    public Task WakeAsync()
    {
        lock (_gate)
        {
            foreach (var turn in _turns.Values.Where(t => t.Waits)) turn.Due = DateTimeOffset.MinValue;
        }

        return Running ? TickAsync() : Task.CompletedTask;
    }

    /// <summary>Asked for by a person: now, whatever the schedule says, except what is seconds old.</summary>
    /// <param name="only">The widget it was asked for on; null is all of them</param>
    public Task RefreshAsync(WidgetWant? only = null)
    {
        lock (_gate)
        {
            var now = _clock.GetUtcNow();
            var keys = only is { } one ? KeysOf(one).ToHashSet() : null;
            foreach (var (key, turn) in _turns)
            {
                if (keys?.Contains(key) == false || (turn.Failures == 0 && turn.Good is { } good && now - good < Settled)) continue;
                turn.Due = DateTimeOffset.MinValue;
                turn.Failures = 0;
            }
        }

        return TickAsync(asked: true);
    }

    // ---- What is asked for ----

    private WidgetChannel? Find(string? channelId) => _known?.Channels.FirstOrDefault(c => c.Id == (channelId ?? _known.OpenChannel));

    /// <summary>What a widget needs. Nothing for a channel that is gone, and nothing that the account may not see.</summary>
    private IEnumerable<Key> KeysOf(WidgetWant want) => Find(want.ChannelId) is { } channel && channel.Sees(want.Kind)
        ? WidgetPaces.PartsOf(want.Kind).Select(p => Key.Of(channel.Id, p, want.Period)) : [];

    /// <summary>One turn for each thing that some widget shows. What none shows any more, or may not, is dropped with its figures.</summary>
    private void Aim()
    {
        var needed = _ask.Wants.SelectMany(KeysOf).ToHashSet();
        foreach (var gone in _turns.Keys.Where(k => !needed.Contains(k)).ToList()) _turns.Remove(gone);
        foreach (var key in needed) _turns.TryAdd(key, new Turn());
        var channels = needed.Select(k => k.Channel).ToHashSet();
        foreach (var gone in _lanes.Keys.Where(c => !channels.Contains(c)).ToList()) _lanes.Remove(gone);
    }

    /// <summary>Another pace counts from the last good answer, not from now.</summary>
    private void Repace()
    {
        foreach (var (key, turn) in _turns)
        {
            if (turn.Failures > 0) turn.Due = turn.Waits ? turn.Due : DateTimeOffset.MinValue;
            else if (turn.Good is { } good) turn.Due = After(key, turn, good);
        }
    }

    private DateTimeOffset After(Key key, Turn turn, DateTimeOffset good) =>
        WidgetPaces.Every(_ask.Pace, key.Part, (turn.Value as WidgetPeriod)?.Data.TotalVideos ?? 0) is { } every ? good + every + every * 0.1 * _jitter() : DateTimeOffset.MaxValue;

    private (AnalyticsDateWindow Current, AnalyticsDateWindow? Before) Windows(Key key) => AnalyticsDateWindow.ForPreset(key.Period!.Value, _now(), createdAt: null, zone: _zone);

    /// <summary>It can be asked for: the newest video's figures only once it is known which that is, a stream's state only around its time.</summary>
    private bool Ready(Key key) => key.Part switch
    {
        WidgetPart.Video => Value<WidgetNewest>(key.Channel, WidgetPart.Newest)?.Video != null,
        WidgetPart.Air => Watched(key.Channel) != null,
        _ => true,
    };

    private T? Value<T>(string channel, WidgetPart part) where T : class => _turns.GetValueOrDefault(new Key(channel, part, null))?.Value as T;

    /// <summary>The stream worth looking at closely: on air, or about to be.</summary>
    private StudioLiveStream? Watched(string channel)
    {
        if (Value<WidgetStreams>(channel, WidgetPart.Streams) is not { } streams) return null;
        if (streams.OnAir != null) return streams.OnAir;
        return streams.Next is { ScheduledStartTime: { } start } next && start - _now() < AirSoon && _now() - start < AirLate ? next : null;
    }

    internal async Task TickAsync(bool asked = false)
    {
        List<Task> work;
        lock (_gate)
        {
            if (_closed.IsCancellationRequested || _identity.State != WidgetSignIn.Ready || (_pauses != WidgetPauses.None && !asked)) return;
            var now = _clock.GetUtcNow();
            if (now < _held) return;
            // Midnight passed: the period is another one. "Only when I refresh" keeps the days it was asked for
            if (_ask.Pace != WidgetPace.Manual)
                foreach (var (key, turn) in _turns)
                    if (key.Part == WidgetPart.Period && turn.Value is WidgetPeriod shown && shown.Window.DateTo != Windows(key).Current.DateTo)
                        foreach (var part in new[] { turn, _turns.GetValueOrDefault(key with { Part = WidgetPart.Before }) })
                            if (part is { Failures: 0 }) part.Due = DateTimeOffset.MinValue;

            var due = _turns.Where(t => !t.Value.Asking && t.Value.Due <= now && Ready(t.Key)).ToList();
            // A widget with nothing to show does not wait; what it is compared with comes last
            var first = due.Where(t => t.Value is { Value: null, Failures: 0 }).OrderBy(t => t.Key.Part == WidgetPart.Before);
            var again = due.Where(t => t.Value is not { Value: null, Failures: 0 }).OrderBy(t => t.Value.Good ?? DateTimeOffset.MinValue).Take(asked ? int.MaxValue : Spread);
            work = first.Concat(again).Select(t => Start(t.Key, t.Value)).ToList();
        }

        if (work.Count == 0) return;
        Told();
        await Task.WhenAll(work).ConfigureAwait(false);
    }

    /// <summary>Under the lock.</summary>
    private Task Start(Key key, Turn turn)
    {
        turn.Asking = true;
        if (!_lanes.TryGetValue(key.Channel, out var lane)) _lanes[key.Channel] = lane = new SemaphoreSlim(AtATimeOfOne);
        return RunAsync(key, turn, lane);
    }

    private async Task RunAsync(Key key, Turn turn, SemaphoreSlim lane)
    {
        // Never on the caller's thread, which may be the window's and holds the lock
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        try
        {
            await lane.WaitAsync(_closed.Token).ConfigureAwait(false);
            try
            {
                await _slots.WaitAsync(_closed.Token).ConfigureAwait(false);
                try
                {
                    await AskAsync(key, turn).ConfigureAwait(false);
                }
                finally
                {
                    _slots.Release();
                }
            }
            finally
            {
                lane.Release();
            }
        }
        catch (OperationCanceledException) when (_closed.IsCancellationRequested)
        {
            return;
        }

        // What this answer led to, when nothing is shown of it yet: the newest video's figures, the state of the stream on air
        Task? next = null;
        lock (_gate)
        {
            var then = key.Part switch { WidgetPart.Newest => WidgetPart.Video, WidgetPart.Streams => WidgetPart.Air, _ => (WidgetPart?)null };
            if (then is { } part && turn.Problem == WidgetProblem.None && key with { Part = part } is var led && _turns.TryGetValue(led, out var waiting) && waiting is { Asking: false, Value: null } && waiting.Due <= _clock.GetUtcNow() && Ready(led))
                next = Start(led, waiting);
        }

        if (next != null) await next.ConfigureAwait(false);
    }

    // ---- One request ----

    private async Task AskAsync(Key key, Turn turn)
    {
        Func<CancellationToken, Task<object>>? ask;
        StudioLiveStream? watched = null;
        lock (_gate)
        {
            // It waited for its turn: the widget may be gone by now, or the server have asked for quiet
            ask = Holds(key, turn) && _clock.GetUtcNow() >= _held ? Request(key, out watched) : null;
            if (ask is null)
            {
                turn.Asking = false;
                return;
            }
        }

        object? value = null;
        var problem = WidgetProblem.None;
        TimeSpan? asked = null;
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
                : ex.Status == 404 && key.Part is WidgetPart.Period or WidgetPart.Before ? WidgetProblem.ChannelGone
                : WidgetProblem.Failed;
        }
#pragma warning disable CA1031 // Whatever it was, the widgets keep their figures and ask again later.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Logger.Warn($"{key.Part} could not be read: {ex.GetType().Name}");
            problem = ex is HttpRequestException or OperationCanceledException ? WidgetProblem.Offline : WidgetProblem.Failed;
        }

        if (problem != WidgetProblem.None) Logger.Info($"{key.Part}: {problem}");
        lock (_gate)
        {
            turn.Asking = false;
            var now = _clock.GetUtcNow();
            if (asked is { } least)
            {
                if (least > TimeSpan.FromHours(1)) least = TimeSpan.FromHours(1);
                asked = least;
                if (now + least > _held) _held = now + least;
            }

            if (!Holds(key, turn)) return;
            if (problem == WidgetProblem.None)
            {
                (turn.Value, turn.At, turn.Problem) = (value, _now(), WidgetProblem.None);
                (turn.Failures, turn.Good) = (0, now);
                turn.Due = After(key, turn, now);
                Follow(key, turn, watched);
            }
            else
            {
                // What the account may not see any more does not stay on the desktop
                var keep = problem is WidgetProblem.Offline or WidgetProblem.Failed;
                if (!keep) (turn.Value, turn.At) = (null, null);
                turn.Problem = problem;
                var wait = keep ? Waits[Math.Min(turn.Failures, Waits.Length - 1)] : Waits[^1];
                if (asked > wait) wait = asked.Value;
                turn.Failures++;
                // "Only when I refresh": with figures to show, the person asks again, not the clock
                turn.Due = _ask.Pace == WidgetPace.Manual && keep && turn.Value != null ? DateTimeOffset.MaxValue : now + wait + wait * 0.1 * _jitter();
            }
        }

        Told();
        if (problem == WidgetProblem.SignedOut) AuthRequired?.Invoke(this, EventArgs.Empty);
    }

    private bool Holds(Key key, Turn turn) => ReferenceEquals(_turns.GetValueOrDefault(key), turn);

    /// <summary>What one answer says of another: another newest video or stream has none of the figures of the one before.</summary>
    private void Follow(Key key, Turn turn, StudioLiveStream? watched)
    {
        void Anew(WidgetPart part)
        {
            var other = key with { Part = part };
            if (_turns.ContainsKey(other)) _turns[other] = new Turn();
        }

        switch (turn.Value)
        {
            case WidgetNewest newest when Value<WidgetVideo>(key.Channel, WidgetPart.Video) is { } had && had.VideoId != newest.Video?.Id:
                Anew(WidgetPart.Video);
                break;
            case WidgetStreams when Value<StudioLiveState>(key.Channel, WidgetPart.Air) is { } had && had.StreamId != Watched(key.Channel)?.Id:
                Anew(WidgetPart.Air);
                break;
            // It began or ended: the list is read again, once, to say what comes now
            case StudioLiveState state when state.Status != watched?.Status && _turns.GetValueOrDefault(key with { Part = WidgetPart.Streams }) is { Failures: 0 } streams:
                streams.Due = DateTimeOffset.MinValue;
                break;
        }
    }

    /// <summary>Under the lock; the request itself is sent outside it. Null when there is nothing to ask for any more.</summary>
    private Func<CancellationToken, Task<object>>? Request(Key key, out StudioLiveStream? watched)
    {
        var channel = key.Channel;
        watched = null;
        switch (key.Part)
        {
            case WidgetPart.Period or WidgetPart.Before:
                var (current, before) = Windows(key);
                if ((key.Part == WidgetPart.Period ? current : before) is not { } days) return null;
                return async ct => new WidgetPeriod(days, await _analytics.GetChannelAnalyticsAsync(channel, days, ct).ConfigureAwait(false));
            case WidgetPart.Top:
                var window = Windows(key).Current;
                return async ct => new WidgetTop((await _analytics.GetTopContentAsync(channel, window, TopContentSort.Views, null, TopVideos, ct).ConfigureAwait(false)).Items);
            case WidgetPart.Newest:
                // The desktop may be seen by others: a private video is not named on it
                return async ct => new WidgetNewest((await _content.ListContentAsync(channel, "published", 5, "newest", ct).ConfigureAwait(false)).FirstOrDefault(v => v.IsPublic));
            case WidgetPart.Video:
                if (Value<WidgetNewest>(channel, WidgetPart.Newest)?.Video is not { } video) return null;
                var chart = VideoWindow(video);
                return async ct => new WidgetVideo(video.Id, await _analytics.GetVideoAnalyticsAsync(channel, video.Id, chart, ct).ConfigureAwait(false));
            case WidgetPart.Streams:
                return async ct =>
                {
                    var page = await _live.ListLiveStreamsAsync(channel, null, 30, ct).ConfigureAwait(false);
                    var now = _now();
                    return new WidgetStreams(
                        page.Items.FirstOrDefault(s => s.Status == StudioLiveStatus.Live),
                        // One that should have begun long ago is not "next"
                        page.Items.Where(s => s is { Status: StudioLiveStatus.Scheduled, ScheduledStartTime: { } at } && now - at < AirLate).OrderBy(s => s.ScheduledStartTime).FirstOrDefault());
                };
            default:
                if (Watched(channel) is not { } stream) return null;
                watched = stream;
                return async ct =>
                {
                    var state = await _live.GetLiveStateAsync(stream.Id, channel, ct).ConfigureAwait(false);
                    // Named by the stream it was asked of: what tells one stream's state from another's
                    state.StreamId = stream.Id;
                    return state;
                };
        }
    }

    private AnalyticsDateWindow VideoWindow(DashboardVideo video)
    {
        var zone = _zone ?? TimeZoneInfo.Local;
        var today = TimeZoneInfo.ConvertTime(_now(), zone).Date;
        var from = today.AddDays(-(VideoDays - 1));
        if (video.DateCreated is { } made && TimeZoneInfo.ConvertTime(made, zone).Date is var day && day > from) from = day > today ? today : day;
        return new AnalyticsDateWindow(AnalyticsDateWindow.Day(from), AnalyticsDateWindow.Day(today), AnalyticsDateWindow.IanaId(zone));
    }

    private void Told() => Changed?.Invoke(this, EventArgs.Empty);

    public void Dispose()
    {
        Run(false);
        _closed.Cancel();
    }
}
