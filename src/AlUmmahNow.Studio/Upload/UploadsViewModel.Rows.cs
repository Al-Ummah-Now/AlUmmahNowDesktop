using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Shell;

namespace AlUmmahNow.Studio.Upload;

/// <summary>What the queue's rows say and what their buttons do, the same on Windows and Linux.</summary>
public sealed partial class UploadsViewModel
{
    /// <summary>The saved bytes each upload went on from after a break, until more are saved.</summary>
    private readonly Dictionary<string, long> _goneOnFrom = new();
    private readonly Dictionary<string, (UploadPhase Phase, long Sent)> _last = new();

    /// <summary>Uploads for which another file was chosen than their own.</summary>
    private readonly HashSet<string> _otherFile = new();
    private bool _isSlowLine;

    public UploadRowText RowText(Localizer l, UploadSnapshot item) => UploadRowText.Of(l, item, new UploadRowContext(
        _now(),
        IsHeld(item.Id) && item.Phase == UploadPhase.Paused,
        _isSlowLine,
        _otherFile.Contains(item.Id),
        _goneOnFrom.ContainsKey(item.Id),
        HasPublishPassed(item.Id),
        _outcomes.TryGetValue(item.Id, out var outcome) ? outcome : null,
        CanEditVideo(item)));

    /// <summary>The person signed in: what waited for it tries again now.</summary>
    public void GoOn() => Act(s => s.GoOn());

    /// <summary>Opens the sign-in; the uploads go on by themselves after it.</summary>
    public Task SignInAsync() => _shell.SignInAsync(SignInMode.Default);

    /// <summary>"Try again" on a stopped upload, or on one whose channel can't take more yet.</summary>
    public void TryAgain(string id)
    {
        if (Items.FirstOrDefault(i => i.Id == id) is { Phase: UploadPhase.Waiting }) GoOn();
        else Retry(id);
    }

    /// <summary>Opens the web page where the Creator Terms are read and agreed to.</summary>
    public Action? OpenTerms { get; set; }

    private bool _readsTerms;

    public void ReadTerms()
    {
        _readsTerms = true;
        OpenTerms?.Invoke();
    }

    /// <summary>Studio's window is in front again. After the Terms were read, the uploads refused for them are tried again.</summary>
    public void CameBack()
    {
        if (!_readsTerms) return;
        _readsTerms = false;
        foreach (var item in Items.Where(i => i is { Phase: UploadPhase.Failed, Stop: UploadStop.Terms }).ToList()) Retry(item.Id);
    }

    /// <summary>"Choose the video" for an upload whose file is gone; the same file goes on from the saved place.</summary>
    public async Task ChooseFileAsync(string id, string filePath)
    {
        if (_service is not { } service) return;
        try
        {
            if (await service.ChooseFileAsync(id, filePath)) _otherFile.Remove(id);
            else _otherFile.Add(id);
        }
        catch (StudioApiException ex)
        {
            Logger.Warn("the chosen file could not be read", ex);
        }

        Interlocked.Exchange(ref _dirty, 1);
    }

    /// <summary>"Remove from list", also for one that waits until the channel can take it.</summary>
    public async Task RemoveFromListAsync(string id)
    {
        if (Items.FirstOrDefault(i => i.Id == id) is { IsActive: true }) await CancelAsync(id);
        Remove(id);
    }

    private void TrackRows(IReadOnlyList<UploadSnapshot> list)
    {
        _isSlowLine = list.Any(i => i.IsSlow && i.IsActive);
        var isUploaded = false;
        foreach (var item in list)
        {
            var sends = IsSending(item.Phase) && item.SentBytes > 0;
            // Not seen before: Studio was closed in between
            var wentOn = !_last.TryGetValue(item.Id, out var last) || (!IsSending(last.Phase) && last.Sent > 0);
            if (sends && wentOn) _goneOnFrom[item.Id] = item.SentBytes;
            if (_goneOnFrom.TryGetValue(item.Id, out var from) && (!sends || from != item.SentBytes)) _goneOnFrom.Remove(item.Id);
            // One that was done when Studio started is no news
            isUploaded |= item.Phase == UploadPhase.Done && last.Phase != UploadPhase.Done && _last.ContainsKey(item.Id);
            // The file goes up again into the same video
            if (item.Phase != UploadPhase.Done) _outcomes.Remove(item.Id);
            _last[item.Id] = (item.Phase, item.SentBytes);
            if (item.Stop != UploadStop.FileGone) _otherFile.Remove(item.Id);
        }

        var ids = list.Select(i => i.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var gone in _last.Keys.Where(id => !ids.Contains(id)).ToList())
        {
            _last.Remove(gone);
            _goneOnFrom.Remove(gone);
            _outcomes.Remove(gone);
            _askedInRound.Remove(gone);
        }

        if (isUploaded) VideosChanged?.Invoke(this, EventArgs.Empty);
    }

    private static bool IsSending(UploadPhase phase) => phase is UploadPhase.Hashing or UploadPhase.Starting or UploadPhase.Uploading;

    private void ForgetRows()
    {
        _last.Clear();
        _goneOnFrom.Clear();
        _otherFile.Clear();
        _outcomes.Clear();
        _askedInRound.Clear();
        _isSlowLine = false;
    }
}
