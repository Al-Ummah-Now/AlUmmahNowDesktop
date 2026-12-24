#if DEMO_HOOKS
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.Studio.Live;

public sealed partial class StudioLiveViewModel
{
    public static bool IsDeviceScene(string scene) => scene is "live-device-setup" or "live-device-onair"
        or "live-device-weak" or "live-device-end" or "live-device-ended" or "live-device-reconnecting"
        or "live-device-retry" or "live-device-access" or "live-device-obs" or "live-device-poor"
        or "live-device-missing" or "live-device-busy" or "live-device-camera" or "live-device-mic"
        or "live-device-refused" or "live-device-elsewhere" or "live-device-ready"
        or "live-device-silent" or "live-device-muted" or "live-device-nolevel" or "live-device-camera-lost" or "live-device-mic-busy";

    public void ShowDeviceScene(string scene, Localizer l)
    {
        if (broadcaster != null || !IsDeviceScene(scene)) return;
        using var frame = typeof(StudioLiveViewModel).Assembly.GetManifestResourceStream("studio/live-room.png")!;
        using var data = new MemoryStream();
        frame.CopyTo(data);
        SceneFrame = data.ToArray();
        Cameras = [new("camera", l["studio.device.builtinCamera"])];
        Microphones = [new("mic", l["studio.device.builtinMic"])];
        scenePhase = scene switch
        {
            "live-device-setup" or "live-device-silent" or "live-device-nolevel" => BroadcastPhase.Preview,
            "live-device-ended" or "live-device-elsewhere" or "live-device-ready" => BroadcastPhase.Ended,
            "live-device-reconnecting" => BroadcastPhase.Reconnecting,
            "live-device-access" or "live-device-retry" or "live-device-obs" or "live-device-missing"
                or "live-device-busy" or "live-device-camera" or "live-device-mic" or "live-device-refused"
                or "live-device-camera-lost" or "live-device-mic-busy" => BroadcastPhase.Failed,
            _ => BroadcastPhase.Live
        };
        inputError = scene switch
        {
            "live-device-camera" => new(LiveFailure.NoCamera),
            "live-device-mic" => new(LiveFailure.NoMicrophone),
            "live-device-busy" => new(LiveFailure.DeviceBusy),
            "live-device-camera-lost" => new(LiveFailure.Capture, part: LivePart.Camera),
            "live-device-mic-busy" => new(LiveFailure.DeviceBusy, part: LivePart.Microphone),
            "live-device-missing" => new(LiveFailure.MissingElement, "isofmp4mux"),
            "live-device-refused" => new(LiveFailure.Rejected),
            "live-device-access" => new(LiveFailure.AccessDenied),
            "live-device-retry" => new(LiveFailure.EndUnconfirmed),
            "live-device-obs" => new(LiveFailure.UnsupportedProtocol),
            _ => null
        };
        sceneHealth = new(true, scene == "live-device-reconnecting", scene == "live-device-weak" ? 1500000 : 2500000, Waiting: scene == "live-device-poor" ? 12 : 0);
        sceneMicrophone = scene switch
        {
            "live-device-silent" => "studio.device.silent",
            "live-device-muted" => "studio.device.muted",
            "live-device-nolevel" => "studio.device.levelUnavailable",
            _ => null
        };
        sceneElsewhere = scene == "live-device-elsewhere";
        sceneReady = scene == "live-device-ready";
        DraftTitle = l["studio.device.example"];
        if (scenePhase is BroadcastPhase.Live or BroadcastPhase.Reconnecting or BroadcastPhase.Ended || RetryEnd)
            deviceStream = new() { Title = DraftTitle, AllowChat = true };
        sceneMessages = Enumerable.Range(1, 3).Select(i => new StudioLiveChatMessage
        {
            AuthorName = l["studio.device.author" + i], Text = l["studio.device.message" + i]
        }).ToArray();
        DeviceOpen = true;
        DeviceChanged?.Invoke();
        if (scene == "live-device-end") _ = ConfirmDeviceEnd();
    }
}
#endif
