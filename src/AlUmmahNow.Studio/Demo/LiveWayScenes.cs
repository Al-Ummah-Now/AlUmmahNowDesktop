#if DEMO_HOOKS
using AlUmmahNow.App.Demo;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Upload;

namespace AlUmmahNow.Studio.Live;

/// <summary>
/// The review scenes of the way to go live, the same on both platforms: a new person's steps in order ("live-way-…"), and
/// each message beside what caused it ("live-say-…"), with the page scrolled as it is when the message appears.
/// </summary>
public sealed partial class StudioLiveViewModel
{
    public static readonly IReadOnlyList<string> WayScenes =
    [
        "live-way-1-start", "live-way-2-encoder", "live-way-3-created", "live-way-4-exported", "live-way-5-waiting", "live-way-6-onair",
        "live-way-back", "live-way-premiere-empty",
        "live-way-file-form", "live-way-file-notvideo", "live-way-file-queued", "live-way-file-uploading", "live-way-file-processing",
        "live-way-file-ready", "live-way-file-failed", "live-way-file-refused",
        "live-say-list", "live-say-title", "live-say-start", "live-say-create", "live-say-row", "live-say-deleted", "live-say-control",
        "live-say-export", "live-say-notprivate", "live-say-service", "live-say-cleared", "live-say-premiere-video", "live-say-premiere",
        "live-say-manage", "live-say-save", "live-say-saved", "live-say-chat", "live-say-device-title", "live-say-device-start", "live-say-device-create",
        "live-say-copied", "live-say-copyrefused",
    ];

    public static bool IsWayScene(string scene) => WayScenes.Contains(scene);

    private string? wayDone;

    public bool WaySceneOk(string scene) => wayDone == scene && !IsLoading && !IsLoadingIngest && scene switch
    {
        "live-way-1-start" => DeviceShown && CanTurnCameraOn,
        "live-way-2-encoder" => !DeviceShown && ShowsStreamForm,
        "live-way-3-created" => !DeviceShown && Phase == StudioGoLivePhase.Ready && Ingest != null && !TakesServerAndKey,
        "live-way-4-exported" => Message(LiveSpot.ObsExport) is { IsError: false, Then.Count: >= 3 },
        "live-way-5-waiting" => Phase == StudioGoLivePhase.Waiting,
        "live-way-6-onair" => Phase == StudioGoLivePhase.Live,
        "live-way-back" => DeviceShown && CanGoBackToStream,
        "live-way-premiere-empty" => ShowsPremiereForm && PremiereCandidates.Count == 0 && !IsFindingVideos,
        "live-way-file-form" => PremiereFile != null && PremiereThumbnail != null && DraftStart != null,
        "live-way-file-uploading" or "live-way-file-processing" or "live-way-file-ready" or "live-way-file-failed" => Files?.Of(SelectedStream?.Id) != null,
        "live-way-file-refused" => WaitingPremieres.Count > 0,
        "live-say-manage" => PremiereNoticeKey != null,
        "live-say-save" or "live-say-saved" => SaveNotice.Key != null,
        "live-say-chat" => Chat.ChatNoticeKey != null,
        "live-say-copied" or "live-say-copyrefused" => TakesServerAndKey,
        _ => messages.Count > 0,
    };

    public async Task RunWaySceneAsync(string scene, Localizer l, Action<string> onAir)
    {
        for (var i = 0; i < 100 && (IsLoading || Streams.Count == 0); i++) await Task.Delay(100);
        if (scene.StartsWith("live-way-file-", StringComparison.Ordinal))
        {
            await RunFileSceneAsync(scene, l.Language);
            wayDone = scene;
            OnPropertyChanged(nameof(Message));
            return;
        }

        var way = scene.StartsWith("live-way-", StringComparison.Ordinal);
        if (way || scene.StartsWith("live-say-device", StringComparison.Ordinal))
        {
            // A computer with a camera, which stays off
            scenePhase = BroadcastPhase.Idle;
            deviceChosen = true;
            DeviceChanged?.Invoke();
        }

        var title = l["studio.device.example"];
        if (way && scene != "live-way-1-start" && scene != "live-way-premiere-empty")
        {
            DraftTitle = title;
            await ChooseSourceAsync(false);
            if (scene != "live-way-2-encoder") await CreateStreamAsync();
            if (scene is "live-way-4-exported" or "live-way-5-waiting" or "live-way-6-onair")
            {
                var obs = Path.Combine(Path.GetTempPath(), "aun-scene-obs-" + Guid.NewGuid().ToString("N"));
                DetectObsProfilesDir = () => obs;
                await ExportToObsAsync();
                if (Directory.Exists(obs)) Directory.Delete(obs, true);
            }

            if (scene is "live-way-5-waiting" or "live-way-6-onair") await GoLiveAsync();
            if (scene == "live-way-6-onair")
            {
                onAir(SelectedStream!.Id);
                await RefreshHealthAsync();
            }

            if (scene == "live-way-back") OpenSelectedOnDevice();
        }

        var folder = OperatingSystem.IsWindows() ? @"D:\OBS" : "/media/usb/OBS";
        switch (scene)
        {
            case "live-way-premiere-empty":
                FindVideos = (_, _) => Task.FromResult<IReadOnlyList<StudioVideo>>([]);
                DraftIsPremiere = true;
                await FindPremiereVideosAsync("");
                break;
            case "live-say-list":
                Streams = [];
                Tell(LiveSpot.List, "studio.live.loadFailed");
                break;
            case "live-say-title":
                await CreateStreamAsync();
                break;
            case "live-say-start":
                DraftTitle = title;
                DraftStart = Now.AddDays(-1);
                await CreateStreamAsync();
                break;
            case "live-say-create":
                DraftTitle = title;
                Tell(LiveSpot.Create, "studio.live.error.live_provider_error");
                break;
            case "live-say-row":
                Tell(LiveSpot.Row, new("studio.live.error.live_provider_error", true, [], Streams[^1].Id, Streams.Count - 1));
                break;
            case "live-say-deleted":
                Confirm = (_, _) => Task.FromResult(true);
                await DeleteStreamAsync(Streams[^1]);
                break;
            case "live-say-control":
                Tell(LiveSpot.Control, "studio.live.error.live_concurrent_limit");
                break;
            case "live-say-export":
                Tell(LiveSpot.ObsExport, WriteProblem(new IOException(), folder));
                break;
            case "live-say-notprivate":
                Tell(LiveSpot.ObsExport, ExportedMessage(new("Al Ummah Now - " + title, folder, false), inObs: false, Ingest!.Protocol));
                break;
            case "live-say-service":
                Tell(LiveSpot.ObsService, WriteProblem(new IOException(), folder));
                break;
            case "live-say-cleared":
                Tell(LiveSpot.StreamKey, "studio.live.copyCleared", error: false);
                break;
            case "live-say-premiere-video":
                DraftIsPremiere = true;
                await FindPremiereVideosAsync("");
                DraftStart = SchedulePick.TomorrowMorning(Now);
                await SchedulePremiereAsync();
                break;
            case "live-say-premiere":
                DraftIsPremiere = true;
                await FindPremiereVideosAsync("");
                if (PremiereCandidates.FirstOrDefault() is { } video) ChoosePremiereVideo(video, l.Language);
                DraftStart = SchedulePick.TomorrowMorning(Now);
                Tell(LiveSpot.Premiere, "studio.live.error.generic");
                break;
            case "live-say-manage":
                if (Streams.FirstOrDefault(s => s.Kind == StudioLiveKind.Premiere) is { } premiere) await SelectStreamAsync(premiere);
                PremiereNoticeIsError = true;
                PremiereNoticeKey = "studio.live.error.generic";
                break;
            case "live-say-save" or "live-say-saved":
                SetSettingsNotice(scene == "live-say-saved" ? "studio.live.saved" : "studio.live.error.generic", scene == "live-say-save");
                break;
            case "live-say-chat":
                if (Chat.Messages.LastOrDefault(Chat.CanRemove) is { } message) await Chat.RemoveMessageAsync(message);
                break;
            case "live-say-device-title":
                Tell(LiveSpot.Title, "studio.live.titleRequired");
                break;
            case "live-say-device-start":
                DraftTitle = title;
                DraftStart = Now.AddDays(-1);
                Tell(LiveSpot.Start, "studio.live.timeTooSoon");
                break;
            case "live-say-device-create":
                DraftTitle = title;
                Tell(LiveSpot.Create, "studio.live.error.live_concurrent_limit");
                break;
        }

        wayDone = scene;
        OnPropertyChanged(nameof(Message));
    }

    /// <summary>A premiere of a file of this computer: the form, then each state of its upload, held still.</summary>
    private async Task RunFileSceneAsync(string scene, string language)
    {
        DraftIsPremiere = true;
        await FindPremiereVideosAsync("");
        if (scene == "live-way-file-notvideo")
        {
            await ChoosePremiereFileAsync("notes.txt", language);
            return;
        }

        var files = (DemoHooks.EditorFiles ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries);
        var path = language == "ar" ? files[^1] : files[0];
        var start = SchedulePick.TomorrowMorning(Now).AddHours(10);
        if (scene is "live-way-file-form" or "live-way-file-queued" or "live-way-file-refused")
        {
            await ChoosePremiereFileAsync(path, language);
            DraftStart = start;
            if (scene == "live-way-file-form")
            {
                // The picture waits for every thumbnail choice
                await Task.WhenAll(ThumbnailRules.FramePositions.Select(PremiereFrameAsync));
                return;
            }
        }

        var stage = scene switch
        {
            "live-way-file-queued" => PremiereFileStage.Waiting,
            "live-way-file-uploading" => PremiereFileStage.Uploading,
            "live-way-file-processing" => PremiereFileStage.Processing,
            "live-way-file-ready" => PremiereFileStage.Ready,
            "live-way-file-failed" => PremiereFileStage.UploadFailed,
            _ => PremiereFileStage.NotScheduled,
        };
        var entry = new PremiereUpload
        {
            UploadId = "scene",
            ChannelId = _shell.ActiveChannel!.Id,
            Title = Path.GetFileNameWithoutExtension(path),
            Start = start,
            Stage = stage,
            Fraction = .42,
            ErrorKey = stage == PremiereFileStage.NotScheduled ? "studio.live.file.refused" : null,
            IsHeld = true,
        };
        if (scene is "live-way-file-queued" or "live-way-file-refused")
        {
            ClearPlanDrafts();
            Tell(LiveSpot.Premiere, "studio.live.file.queued", error: false);
            _queued = entry;
        }
        else
        {
            var stream = await _api.SchedulePremiereAsync("scene", new StudioPremiereRequest { Title = entry.Title, ScheduledStartTime = start }, entry.ChannelId);
            entry.StreamId = stream.Id;
            Streams = new[] { stream }.Concat(Streams.Where(s => s.Id != stream.Id)).ToList();
        }

        Files!.Show(entry);
        if (entry.StreamId != null) await SelectStreamAsync(Streams[0]);
    }
}
#endif
