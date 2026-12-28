using System.Runtime.InteropServices;
using AlUmmahNow.App.Media;
using AlUmmahNow.CoreBridge.Logging;

namespace AlUmmahNow.Studio.Linux;

/// <summary>
/// Plays an invitation's video into a <see cref="Gtk.Picture"/>. The viewer app's sink (gtk4paintablesink) is not on every
/// system Studio runs on, so the frames come through an appsink of the base plugins, fitted into one size with black
/// around them. All members run on the GTK main thread.
/// </summary>
public sealed class GstPreviewPlayer : IMediaPlayer
{
    private const long NanosPerSecond = 1_000_000_000L;
    private const int Width = 960, Height = 540;

    private readonly Gtk.Picture _picture;
    private readonly Gst.Element? _playbin;
    private readonly nint _frames;
    private bool _open;
    private bool _wantPlaying;
    private bool _ticking;

    public GstPreviewPlayer(Gtk.Picture picture)
    {
        _picture = picture;
        try
        {
            _playbin = Gst.ElementFactory.Make("playbin3", null) ?? Gst.ElementFactory.Make("playbin", null);
            if (_playbin?.GetBus() is not { } bus) return;
            var sink = Gst.Functions.ParseBinFromDescription(
                $"videoconvert ! videoscale add-borders=true ! video/x-raw,format=RGBA,width={Width},height={Height},pixel-aspect-ratio=1/1 ! appsink name=frames drop=true max-buffers=1", true);
            _frames = gst_bin_get_by_name(sink.Handle.DangerousGetHandle(), "frames");
            _playbin.SetProperty("video-sink", new GObject.Value(sink));
            bus.AddWatch(0, (_, message) => OnMessage(message));
        }
        catch (Exception ex) when (ex is GLib.GException or InvalidOperationException)
        {
            Log.For("player").Error("the preview player did not start", ex);
            _playbin = null;
        }
    }

    public event EventHandler? StateChanged;
    public event EventHandler? PositionChanged;

    public PlayerState State { get; private set; }
    public double Position { get; private set; }
    public double Duration { get; private set; }

    /// <summary>A preview plays at the usual speed only.</summary>
    public double Rate { get => 1; set { } }

    /// <summary>A frame of the video is on screen.</summary>
    public bool HasFrame { get; private set; }

    public void Open(string url, double startPosition, bool autoPlay)
    {
        if (_playbin == null || _frames == 0)
        {
            Become(PlayerState.Failed);
            return;
        }

        _playbin.SetState(Gst.State.Ready);
        _playbin.SetProperty("uri", new GObject.Value(url));
        (_open, _wantPlaying, Position, HasFrame) = (true, autoPlay, startPosition, false);
        Become(PlayerState.Loading);
        _playbin.SetState(autoPlay ? Gst.State.Playing : Gst.State.Paused);
        if (_ticking) return;
        _ticking = true;
        GLib.Functions.TimeoutAdd(0, 33, () => _ticking = Tick());
    }

    public void Play() => Run(true);

    public void Pause() => Run(false);

    private void Run(bool playing)
    {
        _wantPlaying = playing;
        if (_open) _playbin?.SetState(playing ? Gst.State.Playing : Gst.State.Paused);
    }

    public void Seek(double position)
    {
        Position = position;
        if (!_open || _playbin == null) return;
        if (State == PlayerState.Ended) Become(PlayerState.Loading);
        _playbin.SeekSimple(Gst.Format.Time, Gst.SeekFlags.Flush | Gst.SeekFlags.KeyUnit, (long)(position * NanosPerSecond));
    }

    public void Stop()
    {
        _open = false;
        _wantPlaying = false;
        _playbin?.SetState(Gst.State.Null);
        Become(PlayerState.Idle);
    }

    private bool OnMessage(Gst.Message message)
    {
        if (!_open) return true;
        if (message.Type == Gst.MessageType.Eos)
        {
            _wantPlaying = false;
            Become(PlayerState.Ended);
        }
        else if (message.Type == Gst.MessageType.Error)
        {
            Log.For("player").Error("an invitation's video did not play");
            _open = false;
            _playbin?.SetState(Gst.State.Null);
            Become(PlayerState.Failed);
        }

        return true;
    }

    private bool Tick()
    {
        if (!_open || _playbin == null) return false;
        Show();
        if (_playbin.QueryPosition(Gst.Format.Time, out var value) && value >= 0) Position = value / (double)NanosPerSecond;
        if (_playbin.QueryDuration(Gst.Format.Time, out value) && value > 0) Duration = value / (double)NanosPerSecond;
        PositionChanged?.Invoke(this, EventArgs.Empty);
        _playbin.GetState(out var current, out var pending, 0);
        if (pending != Gst.State.VoidPending || State == PlayerState.Ended) return true;
        if (current == Gst.State.Playing) Become(PlayerState.Playing);
        else if (current == Gst.State.Paused && !_wantPlaying) Become(PlayerState.Paused);
        return true;
    }

    /// <summary>The newest frame there is: while paused, the one it stopped or was moved to.</summary>
    private void Show()
    {
        var sample = gst_app_sink_try_pull_sample(_frames, 0);
        if (sample == 0) sample = _wantPlaying ? 0 : gst_app_sink_try_pull_preroll(_frames, 0);
        if (sample == 0) return;
        try
        {
            var buffer = gst_sample_get_buffer(sample);
            var data = new byte[Width * Height * 4];
            if (buffer == 0 || gst_buffer_extract(buffer, 0, data, (nuint)data.Length) != (nuint)data.Length) return;
            _picture.SetPaintable(Gdk.MemoryTexture.New(Width, Height, Gdk.MemoryFormat.R8g8b8a8, GLib.Bytes.New(data), Width * 4));
            HasFrame = true;
        }
        finally
        {
            gst_sample_unref(sample);
        }
    }

    private void Become(PlayerState state)
    {
        if (State == state) return;
        State = state;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    [DllImport("libgstapp-1.0.so.0")] private static extern nint gst_app_sink_try_pull_sample(nint sink, ulong timeout);
    [DllImport("libgstapp-1.0.so.0")] private static extern nint gst_app_sink_try_pull_preroll(nint sink, ulong timeout);
    [DllImport("libgstreamer-1.0.so.0")] private static extern nint gst_bin_get_by_name(nint bin, string name);
    [DllImport("libgstreamer-1.0.so.0")] private static extern nint gst_sample_get_buffer(nint sample);
    [DllImport("libgstreamer-1.0.so.0")] private static extern void gst_sample_unref(nint sample);
    [DllImport("libgstreamer-1.0.so.0")] private static extern nuint gst_buffer_extract(nint buffer, nuint offset, byte[] dest, nuint size);
}
