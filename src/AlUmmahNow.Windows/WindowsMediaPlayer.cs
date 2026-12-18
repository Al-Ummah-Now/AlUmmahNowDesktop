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
public sealed class WindowsMediaPlayer : IMediaPlayer
{
    private readonly DispatcherQueue _ui;
    private readonly DispatcherQueueTimer _timer;
    private readonly System.Collections.Concurrent.ConcurrentQueue<string>? _startupTrace;
    private int _openSequence;
    private bool _reportedProgress;
    private double _pendingStart;
    private double _rate = 1;
    private bool _autoPlay;
    private Uri? _startupUri;
    private long _startupDeadline;
    private bool _retriedStartup;
    private bool _nudgedStartup;
    private Action? _pendingSource;
    private MediaPlayerElement? _surface;
    private readonly Lazy<MediaPlayer> _player;
    private MediaSource? _source;
    private PlayerState _state = PlayerState.Idle;

    public WindowsMediaPlayer(DispatcherQueue ui, bool traceStartup = false, bool loopPlayback = false)
    {
        _ui = ui;
        if (traceStartup) _startupTrace = new();
        _player = new Lazy<MediaPlayer>(() => CreatePlayer(loopPlayback));
        _timer = ui.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(250);
        _timer.Tick += (_, _) =>
        {
            CheckStartup();
            if (!_reportedProgress && Position > 0)
            {
                _reportedProgress = true;
                Trace("Playback position advanced");
            }
            PositionChanged?.Invoke(this, EventArgs.Empty);
        };
    }

    private MediaPlayer CreatePlayer(bool loopPlayback)
    {
        var player = new MediaPlayer { AutoPlay = false, IsLoopingEnabled = loopPlayback };
        player.CommandManager.IsEnabled = false;
        player.MediaOpened += (_, _) =>
        {
            Trace("MediaOpened callback");
            WithCurrentSource(OnOpened);
        };
        player.PlaybackSession.NaturalDurationChanged += (_, _) => Trace("NaturalDurationChanged");
        player.MediaFailed += (_, e) => WithCurrentSource(() =>
        {
            Trace($"MediaFailed {e.Error} extended=0x{e.ExtendedErrorCode?.HResult:X8}");
            _startupDeadline = 0;
            Log.For("player").Error("playback error: " + e.Error + " " + e.ErrorMessage);
            SetState(PlayerState.Failed);
        });
        player.MediaEnded += (_, _) => WithCurrentSource(() => SetState(PlayerState.Ended));
        player.PlaybackSession.PlaybackStateChanged += (_, _) => WithCurrentSource(SyncState);
        return player;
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
            try
            {
                DisconnectSurface();
                surface.SetMediaPlayer(Player);
                _surface = surface;
                Trace("Video surface loaded");
                ScheduleSource();
            }
            catch (COMException error)
            {
                PresentationFailed(error);
                showUnavailable();
            }
        };
        surface.Unloaded += (_, _) =>
        {
            if (ReferenceEquals(_surface, surface)) DisconnectSurface();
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

    public void PresentationFailed(COMException error)
    {
        Stop();
        FailOpen(error);
    }

    public event EventHandler? StateChanged;
    public event EventHandler? PositionChanged;

    internal MediaPlayer Player => _player.Value;
    internal MediaPlayer? CreatedPlayer => _player.IsValueCreated ? Player : null;
    public PlayerState State => _state;
    public double Position => CreatedPlayer?.PlaybackSession.Position.TotalSeconds ?? 0;
    public double Duration => CreatedPlayer?.PlaybackSession.NaturalDuration.TotalSeconds ?? 0;

    public string StartupTrace => _startupTrace == null ? "" : string.Join(Environment.NewLine, _startupTrace);

    public double Rate
    {
        get => _rate;
        set
        {
            _rate = value;
            if (_source?.IsOpen == true) Player.PlaybackSession.PlaybackRate = value;
        }
    }

    public void Open(string url, double startPosition, bool autoPlay)
    {
        var uri = new Uri(url);
        var sequence = ++_openSequence;
        ReleaseSource();
        _reportedProgress = false;
        _pendingStart = startPosition;
        _autoPlay = autoPlay;
        _startupUri = uri;
        _retriedStartup = false;
        Trace($"Open source={uri.Scheme} startMs={(long)(startPosition * 1000)} autoplay={autoPlay}");
        SetState(PlayerState.Loading);
        _timer.Start();

        if (uri.IsFile)
            CrashLog.Observe(OpenFileAsync(uri.LocalPath, sequence), "open viewer media file");
        else
            QueueSource(() => MediaSource.CreateFromUri(uri), "uri");
    }

    private async Task OpenFileAsync(string path, int sequence)
    {
        StorageFile file;
        try
        {
            file = await StorageFile.GetFileFromPathAsync(path).AsTask().ConfigureAwait(false);
        }
        catch (Exception error)
        {
            _ui.TryEnqueue(() =>
            {
                if (sequence == _openSequence) FailOpen(error);
            });
            return;
        }

        _ui.TryEnqueue(() =>
        {
            if (sequence == _openSequence)
                QueueSource(() => MediaSource.CreateFromStorageFile(file), "file");
        });
    }

    private void QueueSource(Func<MediaSource> create, string kind)
    {
        _pendingSource = () => OpenSource(create, kind);
        ScheduleSource();
    }

    private void ScheduleSource()
    {
        if (_pendingSource == null) return;
        // Rendering can move the surface to another parent. Leave WinUI's Loaded/layout work ahead of the source swap.
        _ui.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (_surface?.IsLoaded != true || _pendingSource is not { } open) return;
            _pendingSource = null;
            open();
        });
    }

    private void OpenSource(Func<MediaSource> create, string kind)
    {
        try
        {
            _nudgedStartup = false;
            var source = _source = create();
            source.OpenOperationCompleted += (_, args) =>
            {
                var error = args.Error?.ExtendedError;
                Trace($"Source open completed error={error?.HResult:X8}");
                if (error == null && _startupUri?.IsFile == false)
                {
                    _ui.TryEnqueue(() =>
                    {
                        if (ReferenceEquals(source, _source) && _state == PlayerState.Loading)
                            _startupDeadline = Environment.TickCount64 + 2000;
                    });
                }
            };
            // Start zero-position requests in the native pipeline. Resumes must seek before starting.
            Player.AutoPlay = _autoPlay && _pendingStart <= 0;
            Player.Source = source;
            if (_startupUri?.IsFile == true) _startupDeadline = Environment.TickCount64 + 2000;
            Trace($"Source assigned kind={kind} surfaceLoaded={_surface?.IsLoaded} nativeAutoplay={Player.AutoPlay}");
        }
        catch (Exception error)
        {
            FailOpen(error);
        }
    }

    private void CheckStartup()
    {
        if (_state != PlayerState.Loading || _startupDeadline == 0 ||
            Environment.TickCount64 < _startupDeadline || _startupUri is not { } uri) return;

        if (_surface?.IsLoaded != true) return;

        // Nudge transport first: cold Media Foundation initialization can take longer than two seconds.
        // Replacing the source immediately would interrupt a healthy first open.
        if (!_nudgedStartup)
        {
            _nudgedStartup = true;
            _startupDeadline = Environment.TickCount64 + 2000;
            ReportStartupWatchdog("opening");
            if (_autoPlay && _pendingStart <= 0)
            {
                try { Player.Play(); }
                catch (System.Runtime.InteropServices.COMException error)
                {
                    Trace($"Startup play request rejected extended=0x{error.HResult:X8}");
                }
            }
            return;
        }

        if (_retriedStartup)
        {
            FailOpen(new TimeoutException("Windows did not open the media."));
            return;
        }

        _retriedStartup = true;
        ReportStartupWatchdog("restart");
        ReleaseSource();
        QueueSource(() => MediaSource.CreateFromUri(uri), uri.IsFile ? "file-uri fallback" : "uri restart");
    }

    private void ReportStartupWatchdog(string phase)
    {
        var detail = $"phase={phase} scheme={_startupUri?.Scheme} state={Player.PlaybackSession.PlaybackState}";
        Trace($"Playback startup watchdog {detail}");
        Log.For("player").Warn($"Playback startup watchdog {detail}");
        CrashLog.Write("media-startup-watchdog", detail);
    }

    private void FailOpen(Exception error)
    {
        Trace($"Source assignment failed extended=0x{error.HResult:X8}");
        Log.For("player").Error($"Could not open media: 0x{error.HResult:X8}");
        ReleaseSource();
        SetState(PlayerState.Failed);
    }

    private void WithCurrentSource(Action action)
    {
        var source = _source;
        if (source == null) return;
        _ui.TryEnqueue(() =>
        {
            if (ReferenceEquals(source, _source)) action();
        });
    }

    public void Play()
    {
        _autoPlay = true;
        if (_state == PlayerState.Loading && _pendingStart > 0) return;
        if (CreatedPlayer is not { } player) return;
        player.AutoPlay = true;
        if (_source != null) player.Play();
    }

    public void Pause()
    {
        _autoPlay = false;
        if (CreatedPlayer is not { } player) return;
        player.AutoPlay = false;
        if (_source != null) player.Pause();
    }

    public void Seek(double position)
    {
        if (CreatedPlayer is { } player) player.PlaybackSession.Position = TimeSpan.FromSeconds(position);
    }

    public void Stop()
    {
        Trace("Stop");
        _openSequence++;
        _timer.Stop();
        ReleaseSource();
        SetState(PlayerState.Idle);
    }

    private void ReleaseSource()
    {
        _startupDeadline = 0;
        _pendingSource = null;
        var source = _source;
        _source = null;
        if (CreatedPlayer is not { } player) return;
        player.AutoPlay = false;
        if (source == null) return;
        Player.Source = null;
        source.Dispose();
    }

    private void OnOpened()
    {
        if (_source?.IsOpen != true) return;
        _startupDeadline = 0;
        Trace("MediaOpened on UI");
        if (Player.PlaybackSession.PlaybackRate != _rate) Player.PlaybackSession.PlaybackRate = _rate;
        if (_pendingStart > 0)
        {
            Seek(_pendingStart);
            if (_autoPlay)
            {
                Player.Play();
                Trace("Autoplay requested after resume seek");
            }
        }
        _pendingStart = 0;
        if (!_autoPlay) SetState(PlayerState.Paused);
    }

    private void SyncState()
    {
        Trace("PlaybackStateChanged on UI");
        switch (Player.PlaybackSession.PlaybackState)
        {
            case MediaPlaybackState.Playing: SetState(PlayerState.Playing); break;
            case MediaPlaybackState.Paused when _state != PlayerState.Ended && _state != PlayerState.Loading: SetState(PlayerState.Paused); break;
        }
    }

    private void Trace(string action)
    {
        if (_startupTrace == null || _startupTrace.Count >= 120) return;
        var session = CreatedPlayer?.PlaybackSession;
        _startupTrace.Enqueue($"media [{Environment.TickCount64}] open={_openSequence} {action} " +
            $"state={session?.PlaybackState} durationMs={(long)(session?.NaturalDuration.TotalMilliseconds ?? 0)} positionMs={(long)(session?.Position.TotalMilliseconds ?? 0)}");
    }

    private void SetState(PlayerState state)
    {
        if (_state == state) return;
        _state = state;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }
}

/// <summary>System Media Transport Controls: media keys and the Windows volume flyout.</summary>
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
        _metadata = (title, artist, artworkUrl);
        if (_player.CreatedPlayer is { } player) ApplyMetadata(GetControls(player));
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

    public void SetPlayback(PlayerState state, double position, double rate)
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

    public void Clear()
    {
        _metadata = null;
        if (_smtc == null) return;
        _smtc.DisplayUpdater.ClearAll();
        _smtc.DisplayUpdater.Update();
        _smtc.PlaybackStatus = global::Windows.Media.MediaPlaybackStatus.Closed;
    }
}
