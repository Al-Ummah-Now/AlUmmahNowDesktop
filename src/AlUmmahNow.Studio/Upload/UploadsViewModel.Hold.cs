using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.Studio.Upload;

/// <summary>
/// "Pause new uploads" (the same as "stop after the current files"): one control for the whole queue. Uploads that are
/// sending go on to the end; no file that has not started begins: each one is paused in the queue and shows as waiting
/// for "Resume uploads", which hands them back in their order. Files added meanwhile (by hand or from a watched folder),
/// and dub tracks not yet sent, wait too. A file the person resumes or retries on its own row goes, and is not held
/// again. The hold is the account's and is saved, so it is still on after the app is closed and opened again; the
/// uploads that were sending then go on, and what it held still waits.
/// </summary>
public sealed partial class UploadsViewModel
{
    private QueueHold _hold = new(null);

    /// <summary>"Pause new uploads" is on: the control reads "Resume uploads".</summary>
    public bool NewUploadsPaused => _hold.IsOn;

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
        try
        {
            service.Pause(id);
            _hold.Hold(id);
        }
        catch (StudioApiException ex)
        {
            Logger.Warn("a new upload was not held", ex);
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

    private void HoldChanged()
    {
        Interlocked.Exchange(ref _dirty, 1);
        OnPropertyChanged(nameof(NewUploadsPaused));
        OnPropertyChanged(nameof(HeldCount));
        Tick();
    }

    private void SwitchHold(string? accountId)
    {
        _hold = accountId == null ? new QueueHold(null) : new QueueHold(HoldPath(accountId));
        OnPropertyChanged(nameof(NewUploadsPaused));
        OnPropertyChanged(nameof(HeldCount));
    }

#if DEMO_HOOKS
    /// <summary>The review frames' simulated queue, when it is one.</summary>
    internal AlUmmahNow.Studio.Demo.SimulatedUploadService? DemoQueue => _service as AlUmmahNow.Studio.Demo.SimulatedUploadService;
#endif

    private string HoldPath(string accountId) => Path.Combine(_stateDir, "hold-" + Convert.ToHexString(System.Text.Encoding.UTF8.GetBytes(accountId)) + ".json");
}
