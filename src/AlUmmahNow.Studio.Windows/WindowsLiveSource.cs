using System.Diagnostics;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.Studio.Live;
using Windows.Devices.Enumeration;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.Audio;
using Windows.Media.Render;
using Windows.Graphics.Imaging;
using Windows.Media;
using Windows.Media.MediaProperties;
using Windows.Storage.Streams;

namespace AlUmmahNow.Studio.WindowsApp;

public sealed class WindowsLiveSource : ILiveSource
{
    // MFTranscodeContainerType_FMPEG4 and CODECAPI_AVEncMPVGOPSize.
    private const string FragmentedMp4 = "9ba876f1-419f-4b77-a1e0-35959d9d4004";
    private static readonly Guid Gop = new("95f31b26-95a4-41aa-9303-246a7fc6eef1");
    private const uint KeyFrameEvery = 60;
    private TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private IRandomAccessStream? sink;
    private FragmentStream? fragments;
    private LowLagMediaRecording? recording;
    private long recordingSince;
    private MediaFrameReader? reader;
    private AudioGraph? meter;
    private AudioFrameOutputNode? meterOutput;
    private long lastFrame;
    // The UI takes ownership of each bitmap, including frames queued during shutdown.
    public event Action<SoftwareBitmap>? Preview;
    public event Action<double>? MicrophonePeak;
    public MediaCapture? Capture { get; private set; }
    public Task Completion => completion.Task;

    public async Task<IReadOnlyList<LiveDevice>> DevicesAsync(bool cameras) =>
        (await DeviceInformation.FindAllAsync(cameras ? DeviceClass.VideoCapture : DeviceClass.AudioCapture))
            .Select(d => new LiveDevice(d.Id, d.Name)).ToArray();

    public static MediaEncodingProfile Profile(int bitrate)
    {
        var profile = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.HD720p);
        profile.Container.Subtype = FragmentedMp4;
        // Change the MP4 profile's own video settings: CreateH264() describes a raw H.264 stream,
        // which the MP4 recorder refuses (MF_E_TOPO_CODEC_NOT_FOUND).
        profile.Video.Width = 1280;
        profile.Video.Height = 720;
        profile.Video.FrameRate.Numerator = 30;
        profile.Video.FrameRate.Denominator = 1;
        profile.Video.PixelAspectRatio.Numerator = profile.Video.PixelAspectRatio.Denominator = 1;
        profile.Video.ProfileId = H264ProfileIds.Main;
        profile.Video.Bitrate = (uint)bitrate;
        profile.Video.Properties[Gop] = KeyFrameEvery;
        profile.Audio = AudioEncodingProperties.CreateAac(48000, 2, 128000);
        return profile;
    }

    public async Task StartAsync(LiveInputs inputs, bool muted, int bitrate, Action<LiveFragment>? output)
    {
        completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var capture = Capture = new MediaCapture();
        capture.Failed += Failed;
        var settings = new MediaCaptureInitializationSettings { StreamingCaptureMode = StreamingCaptureMode.AudioAndVideo };
        if (inputs.Camera != null) settings.VideoDeviceId = inputs.Camera;
        if (inputs.Microphone != null) settings.AudioDeviceId = inputs.Microphone;
        settings.MemoryPreference = MediaCaptureMemoryPreference.Cpu;
        try
        {
            await capture.InitializeAsync(settings);
            Check(capture);
            if (Preview != null) await StartPreviewAsync(capture);
            if (capture == Capture && output == null && MicrophonePeak != null && inputs.Microphone != null)
                await StartMeterAsync(capture, inputs.Microphone);
        }
        catch (Exception ex) when (ex is not (LiveException or OperationCanceledException)) { throw CaptureError((uint)ex.HResult); }
        Check(capture);
        if (output == null) return;
        fragments = new FragmentStream(output, cutAtKeyFrames: true);
        sink = fragments.AsRandomAccessStream();
        var record = await capture.PrepareLowLagRecordToStreamAsync(Profile(bitrate), sink);
        Check(capture);
        recording = record;
        // The profile asks for it too: some cameras' own encoders refuse this call
        try { capture.SetEncoderProperty(MediaStreamType.VideoRecord, Gop, KeyFrameEvery); }
        catch (Exception ex) { Log.For("live").Warn($"Key frame spacing refused: {ex.HResult:X8}"); }
        recordingSince = Stopwatch.GetTimestamp();
        Mute(muted);
        await record.StartAsync();
    }

    /// <summary>The page left while the camera was still starting: whoever stopped it has let go of this one already.</summary>
    private void Check(MediaCapture capture)
    {
        if (capture == Capture) return;
        try { capture.Dispose(); }
        catch (Exception ex) { Log.For("live").Warn($"Camera close failed: {ex.HResult:X8}"); }
        throw new OperationCanceledException();
    }

    private static LiveException CaptureError(uint code) => new(code switch
    {
        0x80070005 => LiveFailure.AccessDenied,
        0xC00D3704 or 0x80070020 or 0x800700AA or 0x8889000A => LiveFailure.DeviceBusy,
        _ => LiveFailure.Capture
    });

    private async Task StartPreviewAsync(MediaCapture capture)
    {
        var color = capture.FrameSources.Values.Where(s => s.Info.SourceKind == MediaFrameSourceKind.Color)
            .OrderByDescending(s => s.Info.MediaStreamType == MediaStreamType.VideoPreview).FirstOrDefault()
            ?? throw new LiveException(LiveFailure.NoCamera);
        var frames = await capture.CreateFrameReaderAsync(color, MediaEncodingSubtypes.Bgra8);
        if (capture != Capture) { frames.Dispose(); return; }
        reader = frames;
        frames.AcquisitionMode = MediaFrameReaderAcquisitionMode.Realtime;
        frames.FrameArrived += Frame;
        var status = await frames.StartAsync();
        if (capture != Capture) return;
        if (status != MediaFrameReaderStartStatus.Success)
            throw new LiveException(status == MediaFrameReaderStartStatus.DeviceNotAvailable ? LiveFailure.DeviceBusy : LiveFailure.Capture);
    }

    private void Frame(MediaFrameReader sender, MediaFrameArrivedEventArgs args)
    {
        if (sender != reader || Environment.TickCount64 - lastFrame < 80) return;
        lastFrame = Environment.TickCount64;
        using var frame = sender.TryAcquireLatestFrame();
        using var bitmap = frame?.VideoMediaFrame?.SoftwareBitmap;
        if (bitmap != null && Preview is { } show)
            show(SoftwareBitmap.Convert(bitmap, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied));
    }

    private async Task StartMeterAsync(MediaCapture capture, string id)
    {
        var result = await AudioGraph.CreateAsync(new AudioGraphSettings(AudioRenderCategory.Media));
        var graph = result.Graph ?? throw new LiveException(LiveFailure.Capture);
        if (capture != Capture) { graph.Dispose(); return; }
        meter = graph;
        var device = await DeviceInformation.CreateFromIdAsync(id);
        if (capture != Capture) return;
        var input = await graph.CreateDeviceInputNodeAsync(MediaCategory.Media, graph.EncodingProperties, device);
        if (capture != Capture) return; // The graph was closed with everything on it
        if (input.DeviceInputNode == null) throw new LiveException(input.Status == AudioDeviceNodeCreationStatus.AccessDenied
            ? LiveFailure.AccessDenied : LiveFailure.DeviceBusy);
        meterOutput = graph.CreateFrameOutputNode();
        input.DeviceInputNode.AddOutgoingConnection(meterOutput);
        graph.QuantumStarted += Measure;
        graph.Start();
    }

    private void Measure(AudioGraph graph, object args)
    {
        if (graph != meter || meterOutput == null) return;
        using var frame = meterOutput.GetFrame();
        MicrophonePeak?.Invoke(Math.Min(Peak(frame), 1));
    }

    internal static float Peak(AudioFrame frame)
    {
        using var buffer = frame.LockBuffer(AudioBufferAccessMode.Read);
        var copy = global::Windows.Storage.Streams.Buffer.CreateCopyFromMemoryBuffer(buffer);
        // The copy holds the sound but says it is empty
        copy.Length = buffer.Length;
        using var data = DataReader.FromBuffer(copy);
        data.ByteOrder = ByteOrder.LittleEndian;
        float peak = 0;
        while (data.UnconsumedBufferLength >= sizeof(float)) peak = Math.Max(peak, Math.Abs(data.ReadSingle()));
        return peak;
    }

    // In our own stream: Windows' switch belongs to the microphone and to every app that uses it, and some drivers ignore it
    public void Mute(bool muted)
    {
        if (fragments != null)
            fragments.SilentUntil = muted ? double.PositiveInfinity : Stopwatch.GetElapsedTime(recordingSince).TotalSeconds;
    }

    private void Failed(MediaCapture capture, MediaCaptureFailedEventArgs args)
    {
        if (capture == Capture) completion.TrySetException(CaptureError(args.Code));
    }

    /// <summary>
    /// Lets go of everything at once, then closes each part on its own: one that hangs or fails keeps neither the camera
    /// nor the others open. Works while a start is still on its way.
    /// </summary>
    public async Task StopAsync()
    {
        if (Capture is not { } capture) return;
        Capture = null;
        capture.Failed -= Failed;
        var (sound, frames, record, cut, stream) = (meter, reader, recording, fragments, sink);
        (meter, meterOutput, reader, recording, fragments, sink) = (null, null, null, null, null, null);
        if (sound != null)
        {
            sound.QuantumStarted -= Measure;
            await PartAsync("meter", () => { sound.Stop(); sound.Dispose(); return Task.CompletedTask; });
        }

        if (record != null)
        {
            await PartAsync("recording", async () => { await record.StopAsync(); await record.FinishAsync(); });
            await PartAsync("last piece", () => { cut?.Complete(); return Task.CompletedTask; });
        }

        if (frames != null)
        {
            frames.FrameArrived -= Frame;
            await PartAsync("preview", async () => { await frames.StopAsync(); frames.Dispose(); });
        }

        await PartAsync("camera", () => { capture.Dispose(); return Task.CompletedTask; });
        stream?.Dispose();
        cut?.Dispose();
    }

    /// <summary>One part's close, away from the page's thread and with a limit.</summary>
    private static async Task PartAsync(string part, Func<Task> close)
    {
        try { await Task.Run(close).WaitAsync(TimeSpan.FromSeconds(3)); }
        catch (Exception ex) { Log.For("live").Warn($"Closing the {part} failed: {ex.GetType().Name} {ex.HResult:X8}"); }
    }
}
