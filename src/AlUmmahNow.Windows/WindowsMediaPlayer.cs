using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.App.Media;
using AlUmmahNow.Updates.Views;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using System.Runtime.InteropServices;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;

namespace AlUmmahNow.Windows;

/// <summary>Windows.Media.Playback behind the shared player contract. Events reach the UI thread.</summary>
/// <remarks>
/// Every call into Media Foundation (creating the player, assigning and releasing sources, play, pause, seek, reading
/// the position) runs on a <see cref="SerialLane"/>: on a busy media stack each of them can hold its thread for seconds,
/// and on the UI thread that froze the window. The start itself is <see cref="PlaybackStartup"/>, which waits out a
/// slow open and fails only on a real failure.
/// </remarks>
public sealed class WindowsMediaPlayer : IMediaPlayer, INativePlayback
{
    private readonly DispatcherQueue _ui;
    private readonly DispatcherQueueTimer _timer;
    private readonly System.Collections.Concurrent.ConcurrentQueue<string>? _startupTrace;
    private readonly SerialLane _lane = new();
    private readonly PlaybackStartup _startup;
    private readonly bool _loopPlayback;

    // The lane's: the native player and its source.
    private MediaPlayer? _player;
    private MediaSource? _source;

    // The UI thread's.
    private MediaPlayerElement? _surface;
    private MediaPlayerElement? _attaching;
    private bool _reportedProgress;
    private bool _sampling;
    private double _pendingStart;
    private double _rate = 1;
    private double _position;
    private double _duration;
    private bool _autoPlay;
    private PlayerState _state = PlayerState.Idle;

    public WindowsMediaPlayer(DispatcherQueue ui, bool traceStartup = false, bool loopPlayback = false)
    {
        _ui = ui;
        _loopPlayback = loopPlayback;
        if (traceStartup) _startupTrace = new();
        _startup = new PlaybackStartup(this, _lane, work => _ui.TryEnqueue(() => work()), () => Environment.TickCount64, Trace);
        _startup.Failed += (_, error) =>
        {
            Log.For("player").Error($"Could not open media: 0x{error.HResult:X8}");
            SetState(PlayerState.Failed);
        };
        _timer = ui.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(250);
        _timer.Tick += (_, _) =>
        {
            _startup.Tick();
            Sample();
        };
    }

    public event EventHandler? StateChanged;
    public event EventHandler? PositionChanged;

    /// <summary>The native player, once the lane has made it (CI's home scene checks that no video made one).</summary>
    internal MediaPlayer? CreatedPlayer => Volatile.Read(ref _player);
    public PlayerState State => _state;
    public double Position => _position;
    public double Duration => _duration;
    internal double VideoAspect { get; private set; }
    internal bool HasSurface => _surface is { IsLoaded: true };

    public string StartupTrace => _startupTrace == null ? "" : string.Join(Environment.NewLine, _startupTrace);

    public double Rate
    {
        get => _rate;
        set
        {
            _rate = value;
            Native(() =>
            {
                if (_source?.IsOpen == true && _player is { } player) player.PlaybackSession.PlaybackRate = value;
            }, "set the playback rate");
        }
    }

    public MediaPlayerElement CreateSurface(Action showUnavailable)
    {
        // A WinUI media element stays with its visual tree. Keep the native player across shell rebuilds.
        var surface = new MediaPlayerElement
        {
            AreTransportControlsEnabled = false,
            Stretch = Stretch.Uniform,
            FlowDirection = Microsoft.UI.Xaml.FlowDirection.LeftToRight,
        };
        surface.Loaded += (_, _) =>
        {
            _attaching = surface;
            // The native player is made on the lane; the surface takes it on the UI thread once it is there.
            _lane.Run(() => { EnsurePlayer(); }).ContinueWith(made => _ui.TryEnqueue(() =>
            {
                if (!ReferenceEquals(_attaching, surface) || !surface.IsLoaded) return;
                if (made.Exception?.GetBaseException() is { } failure)
                {
                    SurfaceFailed(failure);
                    showUnavailable();
                    return;
                }

                try
                {
                    DisconnectSurface();
                    surface.SetMediaPlayer(_player);
                    _surface = surface;
                    Trace("Video surface loaded");
                    _startup.SurfaceReady(true);
                }
                catch (COMException error)
                {
                    SurfaceFailed(error);
                    showUnavailable();
                }
            }), TaskScheduler.Default);
        };
        surface.Unloaded += (_, _) =>
        {
            // A dialog moves its content into its own tree, and the old place's Unloaded may come after the new one's
            // Loaded: the surface is on screen then and keeps its player.
            if (surface.IsLoaded) return;
            if (ReferenceEquals(_attaching, surface)) _attaching = null;
            if (!ReferenceEquals(_surface, surface)) return;
            DisconnectSurface();
            _startup.SurfaceReady(false);
        };
        return surface;
    }

    private void DisconnectSurface()
    {
        var surface = _surface;
        _surface = null;
        if (surface == null) return;
        try { surface.SetMediaPlayer(null); }
        catch (COMException error) { Log.For("player").Warn("Could not detach the video surface", error); }
    }

    public void PresentationFailed(COMException error) => SurfaceFailed(error);

    private void SurfaceFailed(Exception error)
    {
        Trace($"Video surface failed extended=0x{error.HResult:X8}");
        Log.For("player").Error($"Could not show the video: 0x{error.HResult:X8}");
        Stop();
        SetState(PlayerState.Failed);
    }

    public void Open(string url, double startPosition, bool autoPlay)
    {
        var uri = new Uri(url);
        _reportedProgress = false;
        _pendingStart = startPosition;
        _autoPlay = autoPlay;
        _position = startPosition;
        _duration = 0;
        VideoAspect = 0;
        Trace($"Open source={uri.Scheme} startMs={(long)(startPosition * 1000)} autoplay={autoPlay}");
        SetState(PlayerState.Loading);
        _timer.Start();
        _startup.Open(uri, startPosition, autoPlay);
    }

    public void Play()
    {
        _autoPlay = true;
        if (_state == PlayerState.Loading && _pendingStart > 0) return;
        Native(() =>
        {
            if (_player is not { } player) return;
            player.AutoPlay = true;
            if (_source != null) player.Play();
        }, "play");
    }

    public void Pause()
    {
        _autoPlay = false;
        Native(() =>
        {
            if (_player is not { } player) return;
            player.AutoPlay = false;
            if (_source != null) player.Pause();
        }, "pause");
    }

    public void Seek(double position)
    {
        _position = position;
        Native(() =>
        {
            if (_player is { } player) player.PlaybackSession.Position = TimeSpan.FromSeconds(position);
        }, "seek");
    }

    public void Stop()
    {
        Trace("Stop");
        _timer.Stop();
        _startup.Stop();
        SetState(PlayerState.Idle);
    }

    // ---- INativePlayback: on the lane only

    void INativePlayback.Assign(PlaybackAttempt attempt)
    {
        var player = EnsurePlayer();
        if (attempt.Sequence == 1 && !attempt.IsRestart && AlUmmahNow.App.Demo.DemoHooks.SlowOpenMs is > 0 and var hold)
        {
            // CI's slow-start scene: the first open holds the lane as a busy Media Foundation did.
            Trace($"Slow open held {hold}ms");
            Thread.Sleep(hold);
        }
        MediaSource source;
        string kind;
        if (attempt.Uri.IsFile && !attempt.IsRestart)
        {
            var file = StorageFile.GetFileFromPathAsync(attempt.Uri.LocalPath).AsTask().GetAwaiter().GetResult();
            source = MediaSource.CreateFromStorageFile(file);
            kind = "file";
        }
        else
        {
            source = MediaSource.CreateFromUri(attempt.Uri);
            kind = attempt.IsRestart ? (attempt.Uri.IsFile ? "file-uri fallback" : "uri restart") : "uri";
        }

        var sequence = attempt.Sequence;
        source.OpenOperationCompleted += (_, args) =>
        {
            var error = args.Error?.ExtendedError;
            Trace($"Source open completed error={error?.HResult:X8}");
            if (ReferenceEquals(source, Volatile.Read(ref _source)))
                _ui.TryEnqueue(() => _startup.SourceOpenCompleted(sequence, error));
        };
        Volatile.Write(ref _source, source);
        // Start zero-position requests in the native pipeline. Resumes must seek before starting.
        player.AutoPlay = attempt.StartsNatively;
        player.Source = source;
        Trace($"Source assigned kind={kind} nativeAutoplay={player.AutoPlay}");
    }

    void INativePlayback.Play() => _player?.Play();

    void INativePlayback.Release()
    {
        var source = _source;
        Volatile.Write(ref _source, null);
        if (_player is not { } player) return;
        player.AutoPlay = false;
        if (source == null) return;
        player.Source = null;
        source.Dispose();
    }

    private MediaPlayer EnsurePlayer()
    {
        if (_player is { } made) return made;
        var player = new MediaPlayer { AutoPlay = false, IsLoopingEnabled = _loopPlayback };
        player.CommandManager.IsEnabled = false;
        player.MediaOpened += (_, _) =>
        {
            Trace("MediaOpened callback");
            WithCurrentSource(OnOpened);
        };
        player.PlaybackSession.NaturalDurationChanged += (_, _) => Trace("NaturalDurationChanged");
        player.MediaFailed += (_, e) =>
        {
            var error = new COMException($"{e.Error}: {e.ErrorMessage}", e.ExtendedErrorCode?.HResult ?? unchecked((int)0x80004005));
            WithCurrentSource(sequence =>
            {
                Trace($"MediaFailed {e.Error} extended=0x{e.ExtendedErrorCode?.HResult:X8}");
                Log.For("player").Error("playback error: " + e.Error + " " + e.ErrorMessage);
                _startup.MediaFailed(sequence, error);
            });
        };
        player.MediaEnded += (_, _) => WithCurrentSource(_ => SetState(PlayerState.Ended));
        player.PlaybackSession.PlaybackStateChanged += (session, _) =>
        {
            var native = session.PlaybackState;
            WithCurrentSource(_ => SyncState(native));
        };
        Volatile.Write(ref _player, player);
        Trace("Native player created");
        return player;
    }

    // ---- Back on the UI thread

    /// <summary>Runs <paramref name="action"/> on the UI thread if the source that raised the event is still the current one.</summary>
    private void WithCurrentSource(Action<int> action)
    {
        var source = Volatile.Read(ref _source);
        if (source == null) return;
        _ui.TryEnqueue(() =>
        {
            if (ReferenceEquals(source, Volatile.Read(ref _source))) action(_startup.Sequence);
        });
    }

    private void OnOpened(int sequence)
    {
        _startup.MediaOpened(sequence);
        Trace("MediaOpened on UI");
        var rate = _rate;
        var resume = _pendingStart;
        var play = _autoPlay;
        _pendingStart = 0;
        Native(() =>
        {
            if (_player is not { } player) return;
            if (player.PlaybackSession.PlaybackRate != rate) player.PlaybackSession.PlaybackRate = rate;
            if (resume <= 0) return;
            player.PlaybackSession.Position = TimeSpan.FromSeconds(resume);
            if (!play) return;
            player.Play();
            Trace("Autoplay requested after resume seek");
        }, "start after open");
        if (!_autoPlay) SetState(PlayerState.Paused);
    }

    private void SyncState(MediaPlaybackState native)
    {
        Trace("PlaybackStateChanged on UI");
        switch (native)
        {
            case MediaPlaybackState.Playing: SetState(PlayerState.Playing); break;
            case MediaPlaybackState.Paused when _state != PlayerState.Ended && _state != PlayerState.Loading: SetState(PlayerState.Paused); break;
        }
    }

    /// <summary>Reads the position on the lane; the UI shows the last value it read.</summary>
    private void Sample()
    {
        if (_sampling || CreatedPlayer == null) return;
        _sampling = true;
        var read = (Position: 0d, Duration: 0d, Aspect: 0d);
        _lane.Run(() =>
        {
            var session = _player!.PlaybackSession;
            var height = session.NaturalVideoHeight;
            read = (session.Position.TotalSeconds, session.NaturalDuration.TotalSeconds,
                height == 0 ? 0 : (double)session.NaturalVideoWidth / height);
        }).ContinueWith(t => _ui.TryEnqueue(() =>
        {
            _sampling = false;
            if (t.Exception != null || _state == PlayerState.Idle) return;
            _position = read.Position;
            _duration = read.Duration;
            VideoAspect = read.Aspect;
            if (!_reportedProgress && _position > 0)
            {
                _reportedProgress = true;
                Trace("Playback position advanced");
            }
            PositionChanged?.Invoke(this, EventArgs.Empty);
        }), TaskScheduler.Default);
    }

    /// <summary>Work for the system media controls: on the player's lane, after what the player was asked before it.</summary>
    internal void OnLane(Action work, string what) => Native(work, what);

    private void Native(Action work, string what) => _lane.Run(work).ContinueWith(t =>
    {
        if (t.Exception?.GetBaseException() is { } error) Log.For("player").Warn($"Could not {what}", error);
    }, TaskScheduler.Default);

    private void Trace(string action)
    {
        if (_startupTrace == null || _startupTrace.Count >= 120) return;
        _startupTrace.Enqueue($"media [{Environment.TickCount64}] open={_startup?.Sequence} {action} position={(long)(_position * 1000)}");
    }

    private void SetState(PlayerState state)
    {
        if (_state == state) return;
        _state = state;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }
}


/// <summary>System Media Transport Controls: media keys and the Windows volume flyout.</summary>
/// <summary>
/// The system media transport controls (keyboard media keys, the lock screen and the volume flyout). Like the
/// player itself, every call into them is made on the player's lane, never on the UI thread: on a busy media stack
/// they block as the player does. Only the lane touches <see cref="_smtc"/> and <see cref="_metadata"/>.
/// </summary>
public sealed class SmtcSession : IMediaSession
{
    private global::Windows.Media.SystemMediaTransportControls? _smtc;
    private readonly WindowsMediaPlayer _player;
    private readonly DispatcherQueue _ui;

    public SmtcSession(WindowsMediaPlayer player, DispatcherQueue ui)
    {
        _player = player;
        _ui = ui;
    }

    private global::Windows.Media.SystemMediaTransportControls GetControls(MediaPlayer player)
    {
        if (_smtc is { } current) return current;
        _smtc = player.SystemMediaTransportControls;
        _smtc.IsEnabled = true;
        _smtc.IsPlayEnabled = _smtc.IsPauseEnabled = _smtc.IsNextEnabled = _smtc.IsPreviousEnabled = true;
        _smtc.ButtonPressed += (_, e) =>
        {
            MediaCommand? command = e.Button switch
            {
                global::Windows.Media.SystemMediaTransportControlsButton.Play => MediaCommand.Play,
                global::Windows.Media.SystemMediaTransportControlsButton.Pause => MediaCommand.Pause,
                global::Windows.Media.SystemMediaTransportControlsButton.Next => MediaCommand.Next,
                global::Windows.Media.SystemMediaTransportControlsButton.Previous => MediaCommand.Previous,
                _ => null,
            };
            if (command is { } c) _ui.TryEnqueue(() => Command?.Invoke(this, c));
        };
        return _smtc;
    }

    public event EventHandler<MediaCommand>? Command;

    public void SetMetadata(string title, string artist, string? artworkUrl, double duration)
    {
        // Metadata arrives before Open and before the first surface loads.
        _player.OnLane(() =>
        {
            _metadata = (title, artist, artworkUrl);
            if (_player.CreatedPlayer is { } player) ApplyMetadata(GetControls(player));
        }, "show the video in the system media controls");
    }

    private (string Title, string Artist, string? Artwork)? _metadata;

    private void ApplyMetadata(global::Windows.Media.SystemMediaTransportControls controls)
    {
        if (_metadata is not { } data) return;
        var (title, artist, artworkUrl) = data;
        var updater = controls.DisplayUpdater;
        updater.ClearAll();
        updater.Type = global::Windows.Media.MediaPlaybackType.Video;
        updater.VideoProperties.Title = title;
        updater.VideoProperties.Subtitle = artist;
        if (!string.IsNullOrEmpty(artworkUrl))
        {
            updater.Thumbnail = global::Windows.Storage.Streams.RandomAccessStreamReference.CreateFromUri(new Uri(artworkUrl));
        }

        updater.Update();
    }

    public void SetPlayback(PlayerState state, double position, double rate) =>
        _player.OnLane(() => ApplyPlayback(state), "tell the system media controls the playback state");

    private void ApplyPlayback(PlayerState state)
    {
        if (_player.CreatedPlayer is not { } player) return;
        var isNew = _smtc == null;
        var controls = GetControls(player);
        if (isNew) ApplyMetadata(controls);
        controls.PlaybackStatus = state switch
        {
            PlayerState.Playing => global::Windows.Media.MediaPlaybackStatus.Playing,
            PlayerState.Paused => global::Windows.Media.MediaPlaybackStatus.Paused,
            PlayerState.Loading => global::Windows.Media.MediaPlaybackStatus.Changing,
            _ => global::Windows.Media.MediaPlaybackStatus.Stopped,
        };
    }

    public void Clear() => _player.OnLane(ClearControls, "clear the system media controls");

    private void ClearControls()
    {
        _metadata = null;
        if (_smtc == null) return;
        _smtc.DisplayUpdater.ClearAll();
        _smtc.DisplayUpdater.Update();
        _smtc.PlaybackStatus = global::Windows.Media.MediaPlaybackStatus.Closed;
    }
}
