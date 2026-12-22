using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Videos;

namespace AlUmmahNow.Studio.Live;

public sealed partial class StudioLiveViewModel
{
    private LiveBroadcaster? broadcaster;
    private LiveException? inputError;
    private StudioLiveStream? deviceStream;
    private bool startingDevice, leaving, asking, existingStream, publishing;
    private int deviceGeneration, lastSecond, peak;
    private bool sceneElsewhere = false, sceneReady = false;
    private BroadcastPhase? scenePhase = null;
    private LiveHealth? sceneHealth = null;
    private IReadOnlyList<StudioLiveChatMessage>? sceneMessages = null;

    public event Action? DeviceChanged;
    public Func<Task<bool>> ConfirmDeviceEnd { get; set; } = () => Task.FromResult(false);
    public bool DeviceOpen { get; private set; }
    public bool HasDevice => broadcaster != null || scenePhase != null;
    public IReadOnlyList<LiveDevice> Cameras { get; private set; } = [];
    public IReadOnlyList<LiveDevice> Microphones { get; private set; } = [];
    public LiveInputs Inputs => broadcaster?.Inputs ?? new();
    public bool Muted => broadcaster?.Muted == true;
    public BroadcastPhase DevicePhase => scenePhase ?? (startingDevice && broadcaster?.Phase is BroadcastPhase.Preview or BroadcastPhase.Idle
        ? BroadcastPhase.Preparing : broadcaster?.Phase ?? BroadcastPhase.Idle);
    public LiveException? DeviceFailure => inputError ?? broadcaster?.Failure;
    public bool RetryEnd => DeviceFailure?.Reason == LiveFailure.EndUnconfirmed;
    public bool DeviceEnded => (publishing || scenePhase != null) && DevicePhase == BroadcastPhase.Ended;
    public bool DeviceProtected => startingDevice || RetryEnd || ((publishing || scenePhase != null) &&
        DevicePhase is BroadcastPhase.Preparing or BroadcastPhase.Live or BroadcastPhase.Reconnecting or BroadcastPhase.Ending);
    public bool CanRequestEnd => DeviceProtected && !startingDevice && !asking && DevicePhase != BroadcastPhase.Ending;
    public bool DeviceOnAir => DeviceProtected && !RetryEnd && DevicePhase is BroadcastPhase.Live or BroadcastPhase.Reconnecting;
    public bool DeviceSetup => !DeviceProtected && !DeviceEnded;
    private string? DeviceRefusal => Quota switch
    {
        { TermsAccepted: false } => "studio.live.error.terms_required",
        { Allowed: false, Reason: "pending_deletion" } => "studio.live.quota.pendingDeletion",
        { Allowed: false } => "studio.device.tier",
        _ => null
    };
    public bool DeviceReady => (deviceStream == null || (SelectedStream?.Id == deviceStream.Id && Phase != StudioGoLivePhase.Ended))
        && DeviceRefusal == null && DevicePhase == BroadcastPhase.Preview && DeviceSetup && ShowsStreamForm &&
        !IsLoading && !IsCreating && !leaving && (deviceStream != null || (!string.IsNullOrWhiteSpace(DraftTitle) && !VideoTitle.IsTooLong(DraftTitle)));
    public bool DeviceCreated => deviceStream != null;
    public bool DevicePrivate => deviceStream?.IsPrivate ?? DraftIsPrivate;
    public bool DeviceAllowsChat => deviceStream?.AllowChat ?? DraftChat.AllowChat;
    public bool DeviceChat => Offers.Chat && deviceStream?.AllowChat == true;
    public bool RecordingReady => scenePhase != null ? sceneReady :
        !string.IsNullOrEmpty(EffectiveVodUrl) && SelectedStream?.Id == deviceStream?.Id;
    public string DeviceTitle => deviceStream?.Title ?? DraftTitle;
    public IReadOnlyList<StudioLiveChatMessage> DeviceMessages => sceneMessages ?? Chat.Messages;
    public byte[]? SceneFrame { get; private set; }
    public string DeviceBadge(Localizer l) => DeviceSetup ? l["studio.device.preview"] :
        DevicePhase == BroadcastPhase.Ending ? l["studio.live.ending"] :
        !DeviceOnAir ? l["studio.live.starting"] : l.Format("studio.device.badge", DeviceTime(l));
    public string DeviceTime(Localizer l) => l.Duration(scenePhase == null ? broadcaster?.Elapsed ?? TimeSpan.Zero :
        TimeSpan.FromSeconds(DeviceEnded ? 2538 : 754));
    public string DeviceViewers(Localizer l) => l.Number(scenePhase != null ? DeviceEnded ? 164 : 128 :
        DeviceEnded ? peak : StreamState?.Viewers ?? 0);
    public string DeviceCount(Localizer l) => l.Number(scenePhase != null ? 87 : Chat.Messages.Count);
    private LiveHealth Health => sceneHealth ?? broadcaster?.Health ?? new();
    public string DeviceConnection(Localizer l) => l["studio.device." + (Health.Reconnecting ? "Reconnecting" : Health.Quality.ToString())];
    public string? DeviceNotice(Localizer l)
    {
        if (DeviceSetup && deviceStream != null && Phase == StudioGoLivePhase.Ended) return l["studio.device.elsewhere"];
        if (DeviceSetup && DeviceRefusal is { } refused) return l[refused];
        if (DeviceFailure is { } failure) return FailureText(l, failure);
        if (DeviceEnded && (sceneElsewhere || broadcaster?.EndedElsewhere == true)) return l["studio.device.elsewhere"];
        if (DeviceProtected && Health.Reconnecting) return l["studio.device.Reconnecting"];
        if (DeviceProtected && Health.Quality != ConnectionQuality.Good) return l["studio.device.weak"];
        return null;
    }

    internal static string DeviceApiError(string? code) => code switch
    {
        "live_not_in_tier" or "upgrade_required" or "feature_off" => "studio.device.tier",
        "title_too_long" => VideoTitleText.TooLongKey,
        "terms_required" or "transfer_in_progress" => "studio.live.error." + code,
        _ => "studio.device.Api"
    };

    internal static string FailureText(Localizer l, LiveException error)
    {
        if (error.Reason == LiveFailure.Api) return VideoTitleText.Show(l, DeviceApiError(error.Code));
        if (error.Reason != LiveFailure.MissingElement) return l["studio.device." + error.Reason];
        var package = error.Element switch
        {
            "isofmp4mux" => "gst-plugin-fmp4",
            "pipewiresrc" => "gstreamer1.0-pipewire",
            "pulsesrc" => "gstreamer1.0-pulseaudio",
            "x264enc" => "gstreamer1.0-plugins-ugly",
            "avenc_aac" => "gstreamer1.0-libav",
            "h264parse" => "gstreamer1.0-plugins-bad",
            "jpegenc" or "v4l2src" or "aacparse" => "gstreamer1.0-plugins-good",
            "tee" or "queue" or "capsfilter" => "libgstreamer1.0-0",
            _ => "gstreamer1.0-plugins-base"
        };
        return l.Format("studio.device.MissingElement", Localizer.IsolateLtr(package), Localizer.IsolateLtr(error.Element ?? ""));
    }

    public void AttachDevice(ILiveSource source, string checkpoint)
    {
        if (_api is not IDeviceLiveApi api) return;
        AttachDevice(new LiveBroadcaster(source, api, checkpoint));
    }

    internal void AttachDevice(LiveBroadcaster engine)
    {
        broadcaster = engine;
        broadcaster.PropertyChanged += (_, _) => DeviceChanged?.Invoke();
        _shell.BeforeIdentityChange = LeaveDeviceAsync;
    }

    private void DeviceTick()
    {
        if (!DeviceOpen || !DeviceProtected || broadcaster == null) return;
        peak = Math.Max(peak, StreamState?.Viewers ?? 0);
        var second = (int)broadcaster.Elapsed.TotalSeconds;
        if (second == lastSecond) return;
        lastSecond = second;
        DeviceChanged?.Invoke();
    }

    public Task PreviewSelectedAsync()
    {
        if (!CanGoLive || DeviceOpen || !Offers.Streams || broadcaster == null) return Task.CompletedTask;
        DraftIsPremiere = false;
        existingStream = true;
        deviceStream = SelectedStream;
        ClearCopiedSecret();
        IsKeyRevealed = false;
        Ingest = null;
        return PreviewDeviceAsync();
    }

    public async Task PreviewDeviceAsync()
    {
        if (broadcaster == null || DeviceProtected || leaving || !ShowsStreamForm || !IsTabSelected) return;
        var generation = ++deviceGeneration;
        publishing = false;
        DeviceOpen = true;
        ErrorKey = null;
        inputError = null;
        DeviceChanged?.Invoke();
        if (DeviceRefusal != null) return;
        try
        {
            await broadcaster.CloseAsync();
            var cameras = await broadcaster.DevicesAsync(true);
            if (generation != deviceGeneration) return;
            if (cameras.Count == 0) throw new LiveException(LiveFailure.NoCamera);
            var mics = await broadcaster.DevicesAsync(false);
            if (generation != deviceGeneration) return;
            if (mics.Count == 0) throw new LiveException(LiveFailure.NoMicrophone);
            Cameras = cameras;
            Microphones = mics;
            await broadcaster.PreviewAsync(new(cameras[0].Id, mics[0].Id));
        }
        catch (Exception ex)
        {
            if (generation != deviceGeneration) return;
            inputError = ex as LiveException ?? new(ex is UnauthorizedAccessException ? LiveFailure.AccessDenied : LiveFailure.Capture);
        }
        DeviceChanged?.Invoke();
    }

    public void SelectInput(bool camera, int index)
    {
        var choices = camera ? Cameras : Microphones;
        if (index < 0 || index >= choices.Count || broadcaster == null) return;
        var id = choices[index].Id;
        broadcaster.Select(camera ? Inputs with { Camera = id } : Inputs with { Microphone = id });
    }
    public void SwitchCamera() => SelectInput(true, (Cameras.ToList().FindIndex(d => d.Id == Inputs.Camera) + 1) % Math.Max(1, Cameras.Count));
    public void ToggleMute() => broadcaster?.Mute(!Muted);

    public async Task StartDeviceAsync()
    {
        if (!DeviceOpen || !DeviceReady || broadcaster == null || ActiveChannel is not { } channel) return;
        startingDevice = true;
        DeviceChanged?.Invoke();
        try
        {
            if (deviceStream == null)
            {
                var scope = CurrentScopeKey;
                var previous = SelectedStream;
                await CreateStreamAsync(true);
                if (scope != CurrentScopeKey || ErrorKey != null || SelectedStream == previous || SelectedStream == null) return;
                deviceStream = SelectedStream;
            }
            if (deviceStream.Id != SelectedStream?.Id || broadcaster.Phase != BroadcastPhase.Preview) return;
            publishing = true;
            peak = 0;
            await broadcaster.GoLiveAsync(deviceStream.Id, channel.Id);
            _nextHealthPollAt = _now();
        }
        finally
        {
            startingDevice = false;
            DeviceChanged?.Invoke();
        }
    }

    public async Task<bool> EndDeviceAsync()
    {
        if (!CanRequestEnd) return false;
        asking = true;
        DeviceChanged?.Invoke();
        try
        {
            if (!RetryEnd && !await ConfirmDeviceEnd()) return false;
            if (broadcaster == null) return false;
            await broadcaster.CloseAsync();
            if (deviceStream != null && broadcaster.FinalState is { } state)
            {
                CancelInFlightHealthPoll();
                ApplyStreamState(deviceStream.Id, state);
                ScheduleNextHealthPoll(state.PollAfterMs);
            }
            return DeviceEnded;
        }
        finally
        {
            asking = false;
            DeviceChanged?.Invoke();
        }
    }

    public void WatchRecording()
    {
        if (deviceStream != null && RecordingReady) OpenWatch(deviceStream);
    }

    public async Task<bool> LeaveDeviceAsync()
    {
        if (!DeviceOpen) return true;
        if (leaving) return false;
        leaving = true;
        try
        {
            if (DeviceProtected && !await EndDeviceAsync()) return false;
            deviceGeneration++;
            if (broadcaster != null) await broadcaster.CloseAsync();
            DeviceOpen = false;
            var fallback = deviceStream != null && !DeviceEnded && SelectedStream?.Id == deviceStream.Id;
            if (deviceStream != null && !existingStream)
            {
                DraftTitle = DraftDescription = "";
                DraftIsPrivate = false;
                ClearPlanDrafts();
            }
            publishing = existingStream = false;
            deviceStream = null;
            inputError = null;
            DeviceChanged?.Invoke();
            if (fallback && IsTabSelected) await SelectStreamAsync(SelectedStream);
            return true;
        }
        finally { leaving = false; }
    }
}
