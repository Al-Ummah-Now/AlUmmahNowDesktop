using System;
using System.Threading;
using System.Threading.Tasks;

namespace AlUmmahNow.App.Media
{
    /// <summary>Runs native media calls one after another on a worker thread, never on the UI thread.</summary>
    /// <remarks>
    /// A busy OS media stack (Media Foundation's first use, a Defender or Storage Service burst) holds a native call
    /// for seconds; on the UI thread that froze the window. Calls keep their order: a release always ends before the
    /// next source is assigned.
    /// </remarks>
    public sealed class SerialLane
    {
        private readonly object _gate = new object();
        private Task _tail = Task.CompletedTask;

        public Task Run(Action work)
        {
            lock (_gate)
            {
                var next = _tail.ContinueWith(_ => work(), CancellationToken.None, TaskContinuationOptions.DenyChildAttach, TaskScheduler.Default);
                // One failed call must not stop the ones after it.
                _tail = next.ContinueWith(_ => { }, CancellationToken.None, TaskContinuationOptions.DenyChildAttach, TaskScheduler.Default);
                return next;
            }
        }
    }

    /// <summary>The native calls of a start, any of which may block. Called on a <see cref="SerialLane"/> only.</summary>
    public interface INativePlayback
    {
        /// <summary>Makes a source for <paramref name="attempt"/> and assigns it. Throws when the source cannot be made.</summary>
        void Assign(PlaybackAttempt attempt);

        /// <summary>Asks the native pipeline to play.</summary>
        void Play();

        /// <summary>Releases the current source, if any.</summary>
        void Release();
    }

    /// <summary>One request to open a media URL; a restart is a second attempt of the same request.</summary>
    public sealed class PlaybackAttempt
    {
        internal PlaybackAttempt(int sequence, Uri uri, double startSeconds, bool autoPlay, bool isRestart)
        {
            Sequence = sequence;
            Uri = uri;
            StartSeconds = startSeconds;
            AutoPlay = autoPlay;
            IsRestart = isRestart;
        }

        public int Sequence { get; }
        public Uri Uri { get; }
        public double StartSeconds { get; }
        public bool AutoPlay { get; }
        public bool IsRestart { get; }

        /// <summary>Started by the native pipeline itself; a resume seeks before it plays.</summary>
        public bool StartsNatively => AutoPlay && StartSeconds <= 0;

        internal PlaybackAttempt Restart() => new PlaybackAttempt(Sequence, Uri, StartSeconds, AutoPlay, isRestart: true);
    }

    /// <summary>
    /// Opens media without blocking the UI thread and without giving up on a start that is only slow.
    /// </summary>
    /// <remarks>
    /// Every member is called on the UI thread; native work goes to the lane and its outcome comes back through
    /// <c>post</c>. A start fails only on a real failure: a source that cannot be made, or an open the native pipeline
    /// reports as failed. A slow start is nudged once (play) after <see cref="NudgeAfterMs"/>, and an open the native
    /// pipeline has not even completed after <see cref="RestartAfterMs"/> is restarted once; after that it waits.
    /// </remarks>
    public sealed class PlaybackStartup
    {
        public const long NudgeAfterMs = 2000;
        public const long RestartAfterMs = 15000;

        private readonly INativePlayback _native;
        private readonly SerialLane _lane;
        private readonly Action<Action> _post;
        private readonly Func<long> _nowMs;
        private readonly Action<string> _trace;
        private int _sequence;
        private bool _surfaceReady;
        private PlaybackAttempt? _pending;
        private PlaybackAttempt? _current;
        private long? _assignedAt; // null until the source is assigned (a clock can read 0)
        private bool _sourceOpened;
        private bool _nudged;
        private bool _restarted;
        private bool _opened;

        public PlaybackStartup(INativePlayback native, SerialLane lane, Action<Action> post, Func<long> nowMs, Action<string>? trace = null)
        {
            _native = native;
            _lane = lane;
            _post = post;
            _nowMs = nowMs;
            _trace = trace ?? (_ => { });
        }

        /// <summary>A real failure of the current request: its sequence and the error.</summary>
        public event Action<int, Exception>? Failed;

        /// <summary>The current request; native callbacks name it so a late one for an older request is dropped.</summary>
        public int Sequence => _sequence;

        /// <summary>Opening: assigned or waiting for the surface, not yet opened by the native pipeline.</summary>
        public bool IsStarting => (_pending != null || _current != null) && !_opened;

        public PlaybackAttempt? Current => _current ?? _pending;

        public void Open(Uri uri, double startSeconds, bool autoPlay)
        {
            var sequence = ++_sequence;
            Reset();
            Release();
            _pending = new PlaybackAttempt(sequence, uri, startSeconds, autoPlay, isRestart: false);
            TryAssign();
        }

        /// <summary>The video surface is in the window (or left it): sources are assigned only while it is there.</summary>
        public void SurfaceReady(bool ready)
        {
            _surfaceReady = ready;
            if (ready) TryAssign();
        }

        /// <summary>The native source finished opening; an error there is a real failure.</summary>
        public void SourceOpenCompleted(int sequence, Exception? error)
        {
            if (sequence != _sequence || _current == null) return;
            if (error != null)
            {
                Fail(error);
                return;
            }

            _sourceOpened = true;
        }

        /// <summary>The native pipeline opened the media: the start is over.</summary>
        public void MediaOpened(int sequence)
        {
            if (sequence != _sequence) return;
            _opened = true;
        }

        /// <summary>The native pipeline failed the media: a real failure.</summary>
        public void MediaFailed(int sequence, Exception error)
        {
            if (sequence != _sequence || _current == null) return;
            Fail(error);
        }

        public void Stop()
        {
            _sequence++;
            Reset();
            Release();
        }

        /// <summary>The watchdog, on the UI timer: decides only, the native calls it asks for run on the lane.</summary>
        public void Tick()
        {
            if (_current is not { } attempt || _opened || _assignedAt is not { } assignedAt) return;
            var waited = _nowMs() - assignedAt;
            if (!_nudged && waited >= NudgeAfterMs && attempt.StartsNatively)
            {
                _nudged = true;
                _trace($"Playback startup watchdog phase=nudge waitedMs={waited}");
                _lane.Run(_native.Play).ContinueWith(t =>
                {
                    if (t.Exception != null) _post(() => _trace($"Startup play request rejected {t.Exception.GetBaseException().Message}"));
                }, TaskScheduler.Default);
            }

            if (!_restarted && !_sourceOpened && waited >= RestartAfterMs)
            {
                _restarted = true;
                _trace($"Playback startup watchdog phase=restart waitedMs={waited}");
                var next = attempt.Restart();
                _current = next;
                _assignedAt = null;
                _nudged = false;
                Native(() =>
                {
                    _native.Release();
                    _native.Assign(next);
                }, next, () => _assignedAt = _nowMs());
            }
        }

        private void TryAssign()
        {
            if (!_surfaceReady || _pending is not { } attempt) return;
            _pending = null;
            _current = attempt;
            _assignedAt = null;
            Native(() => _native.Assign(attempt), attempt, () => _assignedAt = _nowMs());
        }

        private void Release() => _lane.Run(_native.Release).ContinueWith(t =>
        {
            if (t.Exception != null) _post(() => _trace($"Release failed {t.Exception.GetBaseException().Message}"));
        }, TaskScheduler.Default);

        private void Native(Action work, PlaybackAttempt attempt, Action done)
        {
            _lane.Run(work).ContinueWith(t => _post(() =>
            {
                if (attempt.Sequence != _sequence || !ReferenceEquals(attempt, _current)) return;
                if (t.Exception != null) Fail(t.Exception.GetBaseException());
                else done();
            }), TaskScheduler.Default);
        }

        private void Fail(Exception error)
        {
            var sequence = _sequence;
            _trace($"Playback start failed {error.GetType().Name} 0x{error.HResult:X8}");
            Reset();
            Release();
            Failed?.Invoke(sequence, error);
        }

        private void Reset()
        {
            _pending = null;
            _current = null;
            _assignedAt = null;
            _sourceOpened = false;
            _nudged = false;
            _restarted = false;
            _opened = false;
        }
    }
}
