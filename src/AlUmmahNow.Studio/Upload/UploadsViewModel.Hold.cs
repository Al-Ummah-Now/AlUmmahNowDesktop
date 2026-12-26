using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Encode;

namespace AlUmmahNow.Studio.Upload;

/// <summary>
/// "Pause new uploads" (the same as "stop after the current files"): one control for everything that feeds uploads.
/// Uploads that are sending go on to the end, and encodes that are running finish; nothing new begins: no file that
/// has not started (each one is paused in the queue and shows as waiting for "Resume uploads", which hands them back in
/// their order), no pre-encode, no job of the Encode page and no file of the YouTube import (<see cref="Pipeline"/>).
/// Files added meanwhile (by hand or from a watched folder), and dub tracks not yet sent, wait too. A file the person
/// resumes or retries on its own row goes, and is not held again.
/// "Pause everything now" stops what runs as well: uploads stop where they are (they go on from there), and encodes
/// stop, to begin again from the start. "Resume uploads" lifts either.
/// The hold is the account's and is saved, so it is still on after the app is closed and opened again; the uploads
/// that were sending then go on (unless everything was paused), and what it held still waits.
/// </summary>
public sealed partial class UploadsViewModel
{
    private QueueHold _hold = new(null);
    private EncodeQueue? _encodes;

    /// <summary>The pause as the other queues that feed uploads follow it (the YouTube import).</summary>
    public PipelineHold Pipeline { get; } = new();

    /// <summary>"Pause new uploads" (or "Pause everything now") is on: the control reads "Resume uploads".</summary>
    public bool NewUploadsPaused => _hold.IsOn;

    /// <summary>"Pause everything now" is on: what was running was stopped too.</summary>
    public bool EverythingPaused => _hold.IsEverything;

    /// <summary>The Encode page's queue: while uploads are paused, none of its jobs begins.</summary>
    public EncodeQueue? Encodes
    {
        get => _encodes;
        set
        {
            if (_encodes != null) _encodes.Changed -= OnEncodesChanged;
            _encodes = value;
            if (value == null) return;
            value.Changed += OnEncodesChanged;
            if (_hold.IsOn) value.Hold();
        }
    }

    /// <summary>Encodes running now: pre-encodes and the Encode page's job.</summary>
    public int RunningEncodeCount => (PreEncoder?.RunningCount ?? 0) + (_encodes?.RunningCount ?? 0);

    /// <summary>
    /// The queue's note while uploads are paused: what waits, and what still runs and will finish (or, with everything
    /// paused, what happened to what was running).
    /// </summary>
    public string HoldNote(Localizer l)
    {
        if (EverythingPaused) return l["studio.upload.allPaused"];
        var note = l["studio.upload.newPaused"];
        var running = new List<string>();
        if (ActiveCount is var uploads and > 0) running.Add(l.Plural("studio.upload.running.uploads", uploads));
        if (RunningEncodeCount is var encodes and > 0) running.Add(l.Plural("studio.upload.running.encodes", encodes));
        return running.Count switch
        {
            0 => note,
            1 => note + " " + l.Format("studio.upload.stillRunning", running[0]),
            _ => note + " " + l.Format("studio.upload.stillRunning", l.Format("studio.upload.running.and", running[0], running[1])),
        };
    }

    /// <summary>This upload waits for "Resume uploads" (it is paused, but not by the person).</summary>
    public bool IsHeld(string id) => _hold.IsHeld(id);

    /// <summary>How many uploads wait for "Resume uploads".</summary>
    public int HeldCount => _hold.Held.Count;

    public void ToggleNewUploads()
    {
        if (NewUploadsPaused) ResumeNewUploads();
        else PauseNewUploads();
    }

    /// <summary>Running uploads finish; every file that has not started waits.</summary>
    public void PauseNewUploads()
    {
        if (_isStopping || _service is not { } service || _hold.IsOn) return;
        _hold.TurnOn();
        try
        {
            HoldWaiting(service, service.List());
        }
        catch (StudioApiException ex)
        {
            Logger.Warn("upload list unavailable", ex);
        }

        _hold.Save();
        Logger.Info($"new uploads paused: {_hold.Held.Count} waiting");
        FollowHold(stopRunning: false);
        HoldChanged();
    }

    /// <summary>
    /// Everything stops now: uploads that are sending are paused where they are (they go on from there), encodes that
    /// run stop (they begin again from the start), and nothing new begins, until "Resume uploads".
    /// </summary>
    public void PauseEverythingNow()
    {
        if (_isStopping || _service is not { } service || _hold.IsEverything) return;
        _hold.TurnOnEverything();
        try
        {
            var active = service.List().Where(i => i.IsActive && !_hold.IsHeld(i.Id)).ToList();
            // What waits for a turn is paused first: an upload that stops frees its place, and the queue would begin the next file in it
            var paused = active.OrderBy(i => i.Phase is UploadPhase.Queued or UploadPhase.Waiting ? 0 : 1).Where(i => TryPause(service, i.Id)).Select(i => i.Id).ToHashSet();
            // Held with what was running first, so "Resume uploads" sends it on first, then the rest in their order
            foreach (var item in active.OrderBy(i => QueueHold.NotStarted(i) ? 1 : 0).Where(i => paused.Contains(i.Id))) _hold.Hold(item.Id);
        }
        catch (StudioApiException ex)
        {
            Logger.Warn("upload list unavailable", ex);
        }

        _hold.Save();
        Logger.Info($"everything paused: {_hold.Held.Count} uploads waiting");
        FollowHold(stopRunning: true);
        HoldChanged();
    }

    /// <summary>The files that waited start again, in their order, as many at once as the queue allows.</summary>
    public void ResumeNewUploads()
    {
        if (_isStopping || !_hold.IsOn) return;
        var held = _hold.TurnOff();
        _hold.Save();
        if (_service is { } service)
        {
            foreach (var id in held)
            {
                try
                {
                    service.Resume(id);
                }
                catch (StudioApiException ex)
                {
                    Logger.Warn("a waiting upload did not resume", ex);
                }
            }
        }

        Logger.Info($"uploads resumed: {held.Count}");
        FollowHold(stopRunning: false);
        HoldChanged();
    }

    /// <summary>Pauses, in the queue, what has not started and is neither held nor let go.</summary>
    private bool HoldWaiting(IUploadService service, IReadOnlyList<UploadSnapshot> list)
    {
        var any = false;
        foreach (var item in list.Where(i => QueueHold.NotStarted(i) && !_hold.IsHeld(i.Id) && !_hold.IsLetGo(i.Id)))
        {
            HoldNow(service, item.Id);
            any = true;
        }

        return any;
    }

    private void HoldNow(IUploadService service, string id)
    {
        if (TryPause(service, id)) _hold.Hold(id);
    }

    private static bool TryPause(IUploadService service, string id)
    {
        try
        {
            service.Pause(id);
            return true;
        }
        catch (StudioApiException ex)
        {
            Logger.Warn("an upload was not held", ex);
            return false;
        }
    }

    /// <summary>A file just queued while the hold is on: paused at once, before the queue can begin it.</summary>
    private void HoldIfOn(IUploadService service, string id)
    {
        if (_hold.IsOn) HoldNow(service, id);
    }

    /// <summary>At each tick that read the queue: what came in meanwhile waits too, and what is gone is forgotten.</summary>
    private IReadOnlyList<UploadSnapshot> ApplyHold(IUploadService service, IReadOnlyList<UploadSnapshot> list)
    {
        if (!_hold.IsOn && _hold.Held.Count == 0) return list;
        var changed = _hold.Prune(list);
        if (_hold.IsOn && HoldWaiting(service, list))
        {
            changed = true;
            try
            {
                list = service.List();
            }
            catch (StudioApiException ex)
            {
                Logger.Warn("upload list unavailable", ex);
            }
        }

        if (changed)
        {
            _hold.Save();
            OnPropertyChanged(nameof(HeldCount));
        }

        return list;
    }

    /// <summary>The person resumed or retried one upload on its row: it goes now.</summary>
    private void LetGo(string id)
    {
        if (!_hold.IsOn && !_hold.IsHeld(id)) return;
        _hold.LetGo(id);
        _hold.Save();
        OnPropertyChanged(nameof(HeldCount));
    }

    private void ForgetHeld(string id)
    {
        if (_hold.Forget(id))
        {
            _hold.Save();
            OnPropertyChanged(nameof(HeldCount));
        }
    }

    /// <summary>The pre-encodes, the Encode page and the YouTube import follow the hold.</summary>
    private void FollowHold(bool stopRunning)
    {
        if (_preEncoder is { } pre)
        {
            if (stopRunning) pre.PauseNow();
            else pre.Held = _hold.IsOn;
        }

        if (_encodes is { } encodes)
        {
            if (_hold.IsOn) encodes.Hold(stopRunning);
            else encodes.Release();
        }

        Pipeline.Set(!_hold.IsOn ? HoldLevel.Off : _hold.IsEverything ? HoldLevel.Everything : HoldLevel.NewWork, stopRunning);
    }

    private void OnEncodesChanged(object? sender, EventArgs e) => Interlocked.Exchange(ref _dirty, 1);

    private void HoldChanged()
    {
        Interlocked.Exchange(ref _dirty, 1);
        OnPropertyChanged(nameof(NewUploadsPaused));
        OnPropertyChanged(nameof(EverythingPaused));
        OnPropertyChanged(nameof(HeldCount));
        Tick();
    }

    private void SwitchHold(string? accountId)
    {
        _hold = accountId == null ? new QueueHold(null) : new QueueHold(HoldPath(accountId));
        FollowHold(stopRunning: false);
        OnPropertyChanged(nameof(NewUploadsPaused));
        OnPropertyChanged(nameof(EverythingPaused));
        OnPropertyChanged(nameof(HeldCount));
    }

#if DEMO_HOOKS
    /// <summary>The review frames' simulated queue, when it is one.</summary>
    internal AlUmmahNow.Studio.Demo.SimulatedUploadService? DemoQueue => _service as AlUmmahNow.Studio.Demo.SimulatedUploadService;
#endif

    private string HoldPath(string accountId) => Path.Combine(_stateDir, "hold-" + Convert.ToHexString(System.Text.Encoding.UTF8.GetBytes(accountId)) + ".json");
}
