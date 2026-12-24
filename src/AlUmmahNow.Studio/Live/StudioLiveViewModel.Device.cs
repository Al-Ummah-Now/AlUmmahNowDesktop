using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Videos;

namespace AlUmmahNow.Studio.Live;

public sealed partial class StudioLiveViewModel
{
    private LiveBroadcaster? broadcaster;
    private LiveException? inputError;
    private StudioLiveStream? deviceStream;
    private bool startingDevice, asking, existingStream, publishing, opening;
    // The page's choice of where the stream comes from, and whether the person made it
    private bool deviceChosen, personChose;
    private bool? hasInputs;
    private bool checkingInputs;
    private int deviceGeneration, lastSecond, peak;
    private bool sceneElsewhere = false, sceneReady = false;
    private BroadcastPhase? scenePhase;
    private LiveHealth? sceneHealth = null;
    private IReadOnlyList<StudioLiveChatMessage>? sceneMessages = null;

    public event Action? DeviceChanged;
    public Func<Task<bool>> ConfirmDeviceEnd { get; set; } = () => Task.FromResult(false);
    /// <summary>This device's page holds something of its own: a camera, a stream or its end.</summary>
    public bool DeviceOpen { get; private set; }

    /// <summary>"This device" is the chosen way to go live, and its form is shown. Otherwise the encoder's is.</summary>
    public bool DeviceShown => DeviceOpen || (deviceChosen && HasDevice && ShowsStreamForm);

    /// <summary>The choice between this device and an encoder. A stream that is on air is ended first.</summary>
    public bool ShowsSourceChoice => HasDevice && (DeviceOpen ? DeviceSetup : ShowsStreamForm);

    /// <summary>What to create can change until the stream starts.</summary>
    public bool CanChangeKind => !DeviceOpen || DeviceSetup;

    /// <summary>The channel's streams are listed under both ways to go live, but not beside a stream of this device.</summary>
    public bool ShowsStreams => !DeviceShown || (DeviceSetup && !DeviceCreated);

    /// <summary>The camera and microphone are off, and nothing is wrong: the person turns them on.</summary>
    public bool CameraOff => DeviceSetup && DevicePhase == BroadcastPhase.Idle && DeviceFailure == null;
    public bool CameraStarting => CameraOff && opening;
    public bool CanTurnCameraOn => CameraOff && !opening && DeviceRefusal == null;

    /// <summary>A picture from the camera belongs on the page now. One that arrives after the person left does not.</summary>
    public bool ShowsPicture => DeviceOpen && !DeviceEnded && broadcaster?.Capturing == true;

    /// <summary>The form is for a stream that was planned before: there is a way back to it.</summary>
    public bool CanGoBackToStream => DeviceOpen && existingStream && DeviceSetup;

    /// <summary>What the chosen way to go live means, in one line.</summary>
    public string SourceHelpKey => DeviceShown ? "studio.device.thisHelp" : "studio.device.encoderHelp";
    public bool HasDevice => broadcaster != null || scenePhase != null;
    public IReadOnlyList<LiveDevice> Cameras { get; private set; } = [];
    public IReadOnlyList<LiveDevice> Microphones { get; private set; } = [];
    public LiveInputs Inputs => broadcaster?.Inputs ?? new();
    public bool Muted => broadcaster?.Muted == true || sceneMicrophone == "studio.device.muted";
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
        !IsLoading && !IsCreating && (deviceStream != null || (!string.IsNullOrWhiteSpace(DraftTitle) && !VideoTitle.IsTooLong(DraftTitle)));
    /// <summary>Why "Go live" cannot be pressed yet, when it is the person's turn to do something.</summary>
    public string? DeviceNeedsKey => !DeviceSetup || DeviceReady || DeviceRefusal != null || DeviceFailure != null ? null :
        CanTurnCameraOn ? "studio.device.needsCamera" :
        !DeviceCreated && string.IsNullOrWhiteSpace(DraftTitle) ? "studio.live.titleRequired" : null;

    /// <summary>What went wrong came from "Go live", not from the camera: it is said beside that button.</summary>
    public bool FailedAtStart => DeviceSetup && DeviceCreated && inputError == null && broadcaster?.Failure != null;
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
        if (error is { Part: { } part, Reason: LiveFailure.Capture or LiveFailure.DeviceBusy or LiveFailure.AccessDenied })
            return l["studio.device." + error.Reason + "." + part];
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
        SettleSource();
    }

    /// <summary>
    /// The way to go live until the person chooses one: this device when the account and the computer can, and the
    /// encoder when they cannot or when the open stream is already coming from one.
    /// </summary>
    private void SettleSource()
    {
        if (personChose || DeviceOpen) return;
        var device = HasDevice && DeviceRefusal == null && hasInputs != false && Phase is not (StudioGoLivePhase.Waiting or StudioGoLivePhase.Live);
        if (device == deviceChosen) return;
        deviceChosen = device;
        DeviceChanged?.Invoke();
    }

    /// <summary>Whether this computer has a camera and a microphone. Reading the list turns nothing on.</summary>
    private async Task CheckInputsAsync()
    {
        if (broadcaster is not { } engine || checkingInputs || personChose || !IsTabSelected) return;
        checkingInputs = true;
        try
        {
            hasInputs = (await engine.DevicesAsync(true)).Count > 0 && (await engine.DevicesAsync(false)).Count > 0;
        }
        catch (Exception ex)
        {
            Logger.Info("this computer cannot list its cameras: " + ((ex as LiveException)?.Reason.ToString() ?? ex.GetType().Name));
            hasInputs = false;
        }
        finally { checkingInputs = false; }
        SettleSource();
    }

    /// <summary>
    /// The person chooses this device or an encoder. The page changes at once and what was typed stays. The camera stays
    /// off until it is asked for.
    /// </summary>
    public async Task ChooseSourceAsync(bool device)
    {
        if (device != DeviceShown && HasDevice)
        {
            var back = !device && deviceStream != null;
            if (!device && !await LeaveDeviceAsync()) return;
            personChose = true;
            deviceChosen = device;
            if (back) StreamOpened?.Invoke();
            Forget(FormSpots);
            IsKeyRevealed = false;
        }
        // Also when nothing changed: a pressed button shows the page's choice again
        DeviceChanged?.Invoke();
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

    /// <summary>The form of this device for the stream that is open, planned before. The camera stays off.</summary>
    public void OpenSelectedOnDevice()
    {
        if (!CanGoLive || DeviceOpen || !Offers.Streams || !HasDevice) return;
        DraftIsPremiere = false;
        existingStream = DeviceOpen = true;
        personChose = deviceChosen = true;
        deviceStream = SelectedStream;
        ClearCopiedSecret();
        IsKeyRevealed = false;
        Ingest = null;
        DeviceChanged?.Invoke();
    }

    /// <summary>Turns the camera and microphone on, only for the person to see.</summary>
    public async Task PreviewDeviceAsync()
    {
        if (broadcaster == null || opening || DeviceProtected || !ShowsStreamForm || !IsTabSelected) return;
        var generation = ++deviceGeneration;
        publishing = false;
        DeviceOpen = true;
        personChose = deviceChosen = true;
        Forget(LiveSpot.Create);
        inputError = null;
        opening = DeviceRefusal == null;
        DeviceChanged?.Invoke();
        if (!opening) return;
        try
        {
            broadcaster.Release();
            var cameras = await broadcaster.DevicesAsync(true);
            if (generation != deviceGeneration) return;
            if (cameras.Count == 0) throw new LiveException(LiveFailure.NoCamera);
            var mics = await broadcaster.DevicesAsync(false);
            if (generation != deviceGeneration) return;
            if (mics.Count == 0) throw new LiveException(LiveFailure.NoMicrophone);
            Cameras = cameras;
            Microphones = mics;
            await broadcaster.PreviewAsync(new(Usual(cameras, RememberedInputs().Camera), Usual(mics, RememberedInputs().Microphone)));
            if (generation != deviceGeneration) return;
        }
        catch (Exception ex)
        {
            if (generation != deviceGeneration) return;
            inputError = ex as LiveException ?? new(ex is UnauthorizedAccessException ? LiveFailure.AccessDenied : LiveFailure.Capture);
        }
        opening = false;
        DeviceChanged?.Invoke();
    }

    public void SelectInput(bool camera, int index)
    {
        var choices = camera ? Cameras : Microphones;
        if (index < 0 || index >= choices.Count || broadcaster == null) return;
        var id = choices[index].Id;
        var chosen = camera ? Inputs with { Camera = id } : Inputs with { Microphone = id };
        broadcaster.Select(chosen);
        RememberInputs(chosen);
    }

    /// <summary>What the person chose last time, else the system's own choice. One that is not connected now is passed over.</summary>
    private static string Usual(IReadOnlyList<LiveDevice> devices, string? last) =>
        (devices.FirstOrDefault(d => d.Id == last) ?? devices.FirstOrDefault(d => d.IsDefault) ?? devices[0]).Id;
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
                if (scope != CurrentScopeKey || FormSpots.Any(messages.ContainsKey) || SelectedStream == previous || SelectedStream == null) return;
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

    /// <summary>
    /// Leaves this device's page, for another page, another account or the app's end. A stream on air asks first and is
    /// ended. A camera is not waited for: it closes behind the page.
    /// </summary>
    public async Task<bool> LeaveDeviceAsync()
    {
        if (DeviceOpen && DeviceProtected && !await EndDeviceAsync()) return false;
        CloseDevice();
        return true;
    }

    private void CloseDevice()
    {
        if (!DeviceOpen) return;
        var fallback = deviceStream != null && !DeviceEnded && SelectedStream?.Id == deviceStream.Id;
        if (deviceStream != null && !existingStream)
        {
            DraftTitle = DraftDescription = "";
            DraftIsPrivate = false;
            ClearPlanDrafts();
        }
        Forget(FormSpots);
        deviceGeneration++;
        DeviceOpen = opening = publishing = existingStream = false;
        deviceStream = null;
        inputError = null;
        scenePhase = scenePhase == null ? null : BroadcastPhase.Idle;
        broadcaster?.Release();
        // Its stream is still there for an encoder: show it, and its settings
        if (fallback)
        {
            deviceChosen = false;
            if (IsTabSelected) _ = SelectStreamCoreAsync(SelectedStream, _loadGeneration);
        }
        DeviceChanged?.Invoke();
    }
}
