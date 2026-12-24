using System.Runtime.InteropServices;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.Studio.Encode;
using AlUmmahNow.Studio.Live;

namespace AlUmmahNow.Studio.Linux;

public sealed class GstLiveSource : ILiveSource
{
    private Gst.Element? pipeline;
    private CancellationTokenSource? stop;
    public Task Completion { get; private set; } = Task.CompletedTask;
    public event Action<byte[]>? PreviewJpeg;
    private double peak;
    /// <summary>The level is part of the same pipeline here: there is one whenever the microphone runs.</summary>
    public double? TakePeak() => Interlocked.Exchange(ref peak, 0);

    public Task<IReadOnlyList<LiveDevice>> DevicesAsync(bool cameras) => Task.Run<IReadOnlyList<LiveDevice>>(() =>
    {
        var devices = new List<LiveDevice>();
        if (!cameras && Gst.ElementFactory.Find("pulsesrc") == null)
            throw new LiveException(LiveFailure.MissingElement, "pulsesrc");
        if (cameras && Gst.ElementFactory.Find("v4l2src") == null && Gst.ElementFactory.Find("pipewiresrc") == null)
            throw new LiveException(LiveFailure.MissingElement, "v4l2src");
        var monitor = gst_device_monitor_new();
        try
        {
            gst_device_monitor_add_filter(monitor, cameras ? "Video/Source" : "Audio/Source", 0);
            if (!gst_device_monitor_start(monitor)) return devices;
            var list = gst_device_monitor_get_devices(monitor);
            for (var node = list; node != 0; node = Marshal.ReadIntPtr(node, IntPtr.Size))
            {
                var device = Marshal.ReadIntPtr(node);
                var name = gst_device_get_display_name(device);
                var props = gst_device_get_properties(device);
                if (props != 0)
                {
                    string? Get(string key) => Marshal.PtrToStringUTF8(gst_structure_get_string(props, key));
                    // Pulse device.path can be an ALSA path. pulsesrc expects the Pulse source name.
                    var path = cameras ? Get("v4l2.device.path") ?? Get("node.name") ?? Get("device.path")
                        : Get("node.name") ?? PulseName(device);
                    if (path != null && devices.All(d => d.Id != path))
                        devices.Add(new(path, Marshal.PtrToStringUTF8(name) ?? path, gst_structure_get_boolean(props, "is-default", out var usual) && usual));
                    gst_structure_free(props);
                }
                g_free(name);
                gst_object_unref(device);
            }
            g_list_free(list);
            return devices;
        }
        finally
        {
            gst_device_monitor_stop(monitor);
            gst_object_unref(monitor);
        }
    });

    private static string? PulseName(nint device)
    {
        var element = gst_device_create_element(device, 0);
        if (element == 0) return null;
        try
        {
            if (g_object_class_find_property(Marshal.ReadIntPtr(element), "device") == 0) return null;
            g_object_get(element, "device", out var name, 0);
            try { return Marshal.PtrToStringUTF8(name); }
            finally { g_free(name); }
        }
        finally { gst_object_unref(element); }
    }

    public Task StartAsync(LiveInputs inputs, bool muted, int bitrate, Action<LiveFragment>? output)
    {
        var video = inputs.Camera is { } camera && !camera.StartsWith("/dev/video", StringComparison.Ordinal)
            ? "pipewiresrc target-object=" + Quote(camera)
            : "v4l2src" + (inputs.Camera == null ? "" : " device=" + Quote(inputs.Camera));
        var audio = "pulsesrc" + (inputs.Microphone == null ? "" : " device=" + Quote(inputs.Microphone));
        return StartPipelineAsync(video, audio, muted, bitrate, output);
    }

    private static string Quote(string value) => "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    internal Task StartPipelineAsync(string video, string audio, bool muted, int bitrate, Action<LiveFragment>? output)
    {
        var plugin = Path.Combine(AppContext.BaseDirectory, "libgstfmp4.so");
        if (File.Exists(plugin) && Gst.ElementFactory.Find("isofmp4mux") == null)
        {
            var handle = gst_plugin_load_file(plugin, 0);
            if (handle != 0) gst_object_unref(handle);
        }
        void Require(params string[] names)
        {
            foreach (var name in names)
                if (Gst.ElementFactory.Find(name) == null) throw new LiveException(LiveFailure.MissingElement, name);
        }
        Require(video.Split(' ')[0], audio.Split(' ')[0], "jpegenc", "appsink", "volume", "videorate",
            "videoconvert", "videoscale", "audioconvert", "audioresample", "tee", "queue", "capsfilter");
        var graph = $"{video} ! videoconvert ! videoscale ! videorate ! video/x-raw,width=1280,height=720,framerate=30/1,pixel-aspect-ratio=1/1 ! tee name=v " +
            "v. ! queue leaky=downstream max-size-buffers=2 ! videorate ! video/x-raw,framerate=10/1 ! jpegenc ! appsink sync=false name=preview drop=true max-buffers=1 " +
            $"{audio} ! audioconvert ! audioresample ! audio/x-raw,format=S16LE,channels=2,rate=48000 ! volume name=mic mute={(muted ? "true" : "false")} ! tee name=a " +
            "a. ! queue leaky=downstream ! appsink sync=false name=meter drop=true max-buffers=1 ";
        if (output != null)
        {
            // cmafmux accepts just one track. Its multi-track sibling in gst-plugin-fmp4
            // writes the single combined audio/video rendition required by the edge.
            Require("isofmp4mux", "h264parse", "aacparse", "avenc_aac");
            var encoder = GstPipeline.H264Encoders.FirstOrDefault(e => Gst.ElementFactory.Find(e.Name) != null)?.Name
                ?? throw new LiveException(LiveFailure.MissingElement, "x264enc");
            var options = encoder switch
            {
                "x264enc" => "key-int-max=60 tune=zerolatency speed-preset=veryfast cabac=true option-string=scenecut=0",
                "nvh264enc" => "gop-size=60",
                "vah264enc" => "key-int-max=60",
                _ => "keyframe-period=60"
            };
            graph += $"v. ! queue ! videoconvert ! video/x-raw,format={(encoder == "x264enc" ? "I420" : "NV12")} ! {encoder} bitrate={bitrate / 1000} {options} " +
                "! video/x-h264,profile=main,level=(string)3.1 ! h264parse ! video/x-h264,stream-format=avc,alignment=au ! queue ! mux. " +
                "a. ! queue ! audioconvert ! avenc_aac bitrate=128000 ! aacparse ! audio/mpeg,stream-format=raw ! queue ! mux. " +
                "isofmp4mux name=mux fragment-duration=2000000000 ! appsink name=media sync=false max-buffers=256";
        }
        pipeline = Gst.Functions.ParseLaunch(graph) ?? throw new LiveException(LiveFailure.Capture);
        stop = new();
        var token = stop.Token;
        var active = pipeline;
        Completion = Task.Run(() => Pump(active, output, token));
        return Task.CompletedTask;
    }

    public void Mute(bool muted)
    {
        if (pipeline == null) return;
        using var mic = new ElementRef(pipeline, "mic");
        gst_util_set_object_arg(mic.Handle, "mute", muted ? "true" : "false");
    }

    private sealed class ElementRef(Gst.Element parent, string name) : IDisposable
    {
        public nint Handle { get; } = gst_bin_get_by_name(parent.Handle.DangerousGetHandle(), name);
        public void Dispose()
        {
            if (Handle != 0) gst_object_unref(Handle);
        }
    }

    private void Pump(Gst.Element active, Action<LiveFragment>? output, CancellationToken ct)
    {
        var bus = active.GetBus()!;
        using var preview = new ElementRef(active, "preview");
        using var meter = new ElementRef(active, "meter");
        using var media = new ElementRef(active, "media");
        using var stream = output == null ? null : new FragmentStream(output);
        if (active.SetState(Gst.State.Playing) == Gst.StateChangeReturn.Failure) throw CaptureError(bus.PopFiltered(Gst.MessageType.Error));
        var drain = new System.Diagnostics.Stopwatch();
        while (true)
        {
            if (ct.IsCancellationRequested && !drain.IsRunning)
            {
                if (stream == null) break;
                drain.Start();
                gst_element_send_event(active.Handle.DangerousGetHandle(), gst_event_new_eos());
            }
            var message = bus.PopFiltered(Gst.MessageType.Error | Gst.MessageType.Eos);
            if (message != null && !drain.IsRunning) throw CaptureError(message);
            if (Pull(preview.Handle) is { } frame) PreviewJpeg?.Invoke(frame);
            if (Pull(meter.Handle) is { } pcm)
            {
                int loudest = 0;
                foreach (var sample in MemoryMarshal.Cast<byte, short>(pcm)) loudest = Math.Max(loudest, Math.Abs((int)sample));
                if (loudest / 32768d > peak) Interlocked.Exchange(ref peak, loudest / 32768d); // The loudest until the page asks
            }
            while (media.Handle != 0 && Pull(media.Handle) is { } bytes) stream!.Write(bytes);
            if (message != null || drain.Elapsed.TotalSeconds >= 2) break;
            Thread.Sleep(10);
        }
        stream?.Complete();
    }

    private static LiveException CaptureError(Gst.Message? message)
    {
        if (message?.Type != Gst.MessageType.Error) return new(LiveFailure.Capture);
        gst_message_parse_error(message.Handle.DangerousGetHandle(), out var error, out var debug);
        var part = Part(Marshal.PtrToStringUTF8(debug));
        g_free(debug);
        if (error == 0) return new(LiveFailure.Capture, part: part);
        try
        {
            var resource = (uint)Marshal.ReadInt32(error) == gst_resource_error_quark();
            var code = Marshal.ReadInt32(error, 4);
            // Not GStreamer's own words: they can name the device
            Log.For("live").Warn($"Capture failed: {(resource ? "resource" : "other")} error {code}, {part?.ToString() ?? "either device"}");
            return new(!resource ? LiveFailure.Capture : code switch
            {
                4 => LiveFailure.DeviceBusy, // GST_RESOURCE_ERROR_BUSY
                15 => LiveFailure.AccessDenied, // GST_RESOURCE_ERROR_NOT_AUTHORIZED
                _ => LiveFailure.Capture
            }, part: part);
        }
        finally { g_error_free(error); }
    }

    /// <summary>The element that failed is named in GStreamer's own details.</summary>
    private static LivePart? Part(string? details) =>
        details == null ? null
        : details.Contains("pulsesrc", StringComparison.OrdinalIgnoreCase) ? LivePart.Microphone
        : details.Contains("v4l2src", StringComparison.OrdinalIgnoreCase) || details.Contains("pipewiresrc", StringComparison.OrdinalIgnoreCase) ? LivePart.Camera
        : null;

    private static byte[]? Pull(nint sink)
    {
        var sample = gst_app_sink_try_pull_sample(sink, 0);
        if (sample == 0) return null;
        try
        {
            var buffer = gst_sample_get_buffer(sample);
            var bytes = new byte[gst_buffer_get_size(buffer)];
            gst_buffer_extract(buffer, 0, bytes, (nuint)bytes.Length);
            return bytes;
        }
        finally { gst_sample_unref(sample); }
    }

    public async Task StopAsync()
    {
        stop?.Cancel();
        var (closing, token) = (pipeline, stop);
        (pipeline, stop) = (null, null);
        await Completion.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        // A driver that hangs here must not hold the page
        if (closing != null) await Task.Run(() => closing.SetState(Gst.State.Null));
        token?.Dispose();
    }

    // Gir.Core does not include GstApp. Keep ownership of each pulled sample until its bytes are copied.
    private const string GstLib = "libgstreamer-1.0.so.0";
    [DllImport("libgstapp-1.0.so.0")] private static extern nint gst_app_sink_try_pull_sample(nint sink, ulong timeout);
    [DllImport(GstLib)] private static extern nint gst_bin_get_by_name(nint bin, string name);
    [DllImport(GstLib)] private static extern nint gst_event_new_eos();
    [DllImport(GstLib)] private static extern bool gst_element_send_event(nint element, nint evt);
    [DllImport(GstLib)] private static extern nint gst_sample_get_buffer(nint sample);
    [DllImport(GstLib)] private static extern void gst_sample_unref(nint sample);
    [DllImport(GstLib)] private static extern nuint gst_buffer_get_size(nint buffer);
    [DllImport(GstLib)] private static extern nuint gst_buffer_extract(nint buffer, nuint offset, byte[] dest, nuint size);
    [DllImport(GstLib)] private static extern void gst_util_set_object_arg(nint obj, string name, string value);
    [DllImport(GstLib)] private static extern nint gst_plugin_load_file(string path, nint error);
    [DllImport(GstLib)] private static extern nint gst_device_create_element(nint device, nint name);
    [DllImport("libgobject-2.0.so.0")] private static extern nint g_object_class_find_property(nint klass, string name);
    [DllImport("libgobject-2.0.so.0")] private static extern void g_object_get(nint obj, string property, out nint value, nint end);
    [DllImport(GstLib)] private static extern uint gst_resource_error_quark();
    [DllImport(GstLib)] private static extern void gst_message_parse_error(nint message, out nint error, out nint debug);
    [DllImport(GstLib)] private static extern bool gst_structure_get_boolean(nint props, string field, out bool value);
    [DllImport("libglib-2.0.so.0")] private static extern void g_error_free(nint error);
    [DllImport(GstLib)] private static extern nint gst_device_monitor_new();
    [DllImport(GstLib)] private static extern uint gst_device_monitor_add_filter(nint monitor, string classes, nint caps);
    [DllImport(GstLib)] private static extern bool gst_device_monitor_start(nint monitor);
    [DllImport(GstLib)] private static extern void gst_device_monitor_stop(nint monitor);
    [DllImport(GstLib)] private static extern nint gst_device_monitor_get_devices(nint monitor);
    [DllImport(GstLib)] private static extern nint gst_device_get_display_name(nint device);
    [DllImport(GstLib)] private static extern nint gst_device_get_properties(nint device);
    [DllImport(GstLib)] private static extern nint gst_structure_get_string(nint props, string field);
    [DllImport(GstLib)] private static extern void gst_structure_free(nint props);
    [DllImport(GstLib)] private static extern void gst_object_unref(nint obj);
    [DllImport("libglib-2.0.so.0")] private static extern void g_free(nint ptr);
    [DllImport("libglib-2.0.so.0")] private static extern void g_list_free(nint ptr);
}
