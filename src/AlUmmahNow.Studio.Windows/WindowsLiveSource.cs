using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.Studio.Live;
using Windows.Devices.Enumeration;
using Windows.Media.Capture;
using Windows.Media.MediaProperties;
using Windows.Storage.Streams;

namespace AlUmmahNow.Studio.WindowsApp;

public sealed class WindowsLiveSource : ILiveSource
{
    // MFTranscodeContainerType_FMPEG4 and CODECAPI_AVEncMPVGOPSize.
    private const string FragmentedMp4 = "9ba876f1-419f-4b77-a1e0-35959d9d4004";
    private static readonly Guid Gop = new("95f31b26-95a4-41aa-9303-246a7fc6eef1");
    private TaskCompletionSource completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private IRandomAccessStream? sink;
    private FragmentStream? fragments;
    private LowLagMediaRecording? recording;
    private bool? mutedBefore;
    public MediaCapture? Capture { get; private set; }
    public Task Completion => completion.Task;

    public async Task<IReadOnlyList<LiveDevice>> DevicesAsync(bool cameras) =>
        (await DeviceInformation.FindAllAsync(cameras ? DeviceClass.VideoCapture : DeviceClass.AudioCapture))
            .Select(d => new LiveDevice(d.Id, d.Name)).ToArray();

    public static MediaEncodingProfile Profile(int bitrate)
    {
        var profile = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.HD720p);
        profile.Container.Subtype = FragmentedMp4;
        profile.Video = VideoEncodingProperties.CreateH264();
        profile.Video.Width = 1280;
        profile.Video.Height = 720;
        profile.Video.FrameRate.Numerator = 30;
        profile.Video.FrameRate.Denominator = 1;
        profile.Video.PixelAspectRatio.Numerator = profile.Video.PixelAspectRatio.Denominator = 1;
        profile.Video.ProfileId = H264ProfileIds.Main;
        profile.Video.Bitrate = (uint)bitrate;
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
        await capture.InitializeAsync(settings);
        mutedBefore = capture.AudioDeviceController.Muted;
        Mute(muted);
        if (output == null) return;
        fragments = new FragmentStream(output, untilKeyFrame: true);
        sink = fragments.AsRandomAccessStream();
        recording = await capture.PrepareLowLagRecordToStreamAsync(Profile(bitrate), sink);
        capture.SetEncoderProperty(MediaStreamType.VideoRecord, Gop, 60u);
        await recording.StartAsync();
    }

    public void Mute(bool muted)
    {
        if (Capture != null) Capture.AudioDeviceController.Muted = muted;
    }

    private void Failed(MediaCapture capture, MediaCaptureFailedEventArgs args)
    {
        if (capture == Capture) completion.TrySetException(new LiveException(LiveFailure.Capture));
    }

    public async Task StopAsync()
    {
        if (Capture is not { } capture) return;
        Capture = null;
        capture.Failed -= Failed;
        try
        {
            if (recording != null)
            {
                await recording.StopAsync();
                await recording.FinishAsync();
            }
            fragments?.Complete();
        }
        finally
        {
            recording = null;
            // Windows mutes the microphone for every app: leave it as it was
            if (mutedBefore is { } before)
                try { capture.AudioDeviceController.Muted = before; }
                catch (Exception ex) { Log.For("live").Warn($"Microphone state not restored: {ex.HResult}"); }
            mutedBefore = null;
            capture.Dispose();
            sink?.Dispose();
            fragments?.Dispose();
            fragments = null;
            sink = null;
        }
    }
}
