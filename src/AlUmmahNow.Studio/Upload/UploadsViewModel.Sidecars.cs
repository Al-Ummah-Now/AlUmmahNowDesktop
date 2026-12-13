using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.Upload;

/// <summary>A caption file of a staged video to send once the video exists.</summary>
public sealed class CaptionPart
{
    public string Language { get; set; } = "";
    public string Path { get; set; } = "";
}

/// <summary>
/// The Tools importer's bulk features on the Upload page: sidecars named after each file (captions, chapters, a
/// thumbnail, metadata.csv and per-video JSON) scanned as files are added, the caption languages a person chooses for files
/// the scan could not place, and files this account uploaded before, shown as such and not uploaded again.
/// </summary>
public sealed partial class UploadsViewModel
{
    /// <summary>How long the server is asked whether a file's earlier video still exists.</summary>
    public static readonly TimeSpan CheckLimit = TimeSpan.FromSeconds(15);

    private readonly Dictionary<string, VideoSidecars> _sidecars = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<(string Path, string? Language)>> _captionChoices = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FileCheck> _checks = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (UploadThumbnail? Thumbnail, string? Problem)> _sidecarThumbnails = new(StringComparer.Ordinal);
    private readonly Dictionary<string, UploadedFiles> _uploadedOf = new();
    private UploadedFiles _uploaded = new(null);
    private int _checkGeneration;

    /// <summary>
    /// Asks the server whether a file's earlier video is still there (<c>GET /api/videos/upload/resume/{id}</c>: finished,
    /// unfinished or gone). Without it, a file found in the record is taken as uploaded.
    /// </summary>
    public IImportUploadApi? UploadCheck { get; set; }

    /// <summary>How many files are fingerprinted at once (Settings → Upload speed).</summary>
    public int HashParallel => Speeds.Hash;

    private readonly Queue<TaskCompletionSource> _waitingChecks = new();
    private int _runningChecks;

    internal int WaitingChecks
    {
        get { lock (_waitingChecks) return _waitingChecks.Count; }
    }

    private Task EnterCheckAsync()
    {
        lock (_waitingChecks)
        {
            var turn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _waitingChecks.Enqueue(turn);
            StartWaitingChecks();
            return turn.Task;
        }
    }

    // Called under the queue lock. When the limit drops, existing checks finish first.
    private void StartWaitingChecks()
    {
        while (_runningChecks < HashParallel && _waitingChecks.TryDequeue(out var turn))
        {
            _runningChecks++;
            turn.SetResult();
        }
    }

    private void LeaveCheck()
    {
        lock (_waitingChecks)
        {
            _runningChecks--;
            StartWaitingChecks();
        }
    }

    private UploadSpeeds _speeds = UploadSpeeds.Default;

    /// <summary>
    /// How many files are fingerprinted, pre-encoded and uploaded at once (Settings → Upload speed). A change reaches the
    /// running queue: uploads under way go on, and new ones start as the new number allows.
    /// </summary>
    public UploadSpeeds Speeds
    {
        get => _speeds;
        set
        {
            lock (_waitingChecks)
            {
                _speeds = value.Clamped();
                StartWaitingChecks();
            }
            if (PreEncoder != null) PreEncoder.MaxRunning = _speeds.Encode;
            ApplyUploadSpeed();
            OnPropertyChanged();
            // Pre-encodes that waited for a turn may start now
            Interlocked.Exchange(ref _dirty, 1);
        }
    }

    private void ApplyUploadSpeed()
    {
        if (_service is not IUploadParallelism queue) return;
        try
        {
            queue.SetMaxParallel(_speeds.Upload);
        }
        catch (StudioApiException ex)
        {
            Logger.Warn("the number of uploads at once was not changed", ex);
        }
    }

    /// <summary>Changes whenever a staged file's sidecars, caption choices or check change.</summary>
    [ObservableProperty] private int _sidecarsVersion;

    /// <summary>Staged files that are uploaded when Upload is pressed (not the ones uploaded before).</summary>
    public int ToUploadCount => Staged.Count(p => !p.IsAlreadyUploaded);

    /// <summary>Staged files uploaded before, left out.</summary>
    public int AlreadyUploadedCount => Staged.Count(p => p.IsAlreadyUploaded);

    /// <summary>Some staged file is still being checked against the earlier uploads.</summary>
    public bool IsChecking => Staged.Any(p => p.Check is { State: FileCheckState.Checking });

    /// <summary>
    /// The language a person chose for a caption file the scan could not place (Arabic, English, or null: leave it out).
    /// A language the video already has, or another of its files took first, leaves the file out.
    /// </summary>
    public void ChooseCaptionLanguage(string videoPath, string captionPath, string? language)
    {
        if (!_sidecars.TryGetValue(videoPath, out var found) || !found.UnknownCaptions.Contains(captionPath)) return;
        if (!_captionChoices.TryGetValue(videoPath, out var list)) _captionChoices[videoPath] = list = new();
        var at = list.FindIndex(c => c.Path == captionPath);
        if (at >= 0) list.RemoveAt(at);
        if (language != null && CaptionChoices.Languages.Contains(language)) list.Add((captionPath, language));
        SidecarsChanged();
    }

    /// <summary>The language chosen for a caption file, or null (left out).</summary>
    public string? CaptionLanguageOf(string videoPath, string captionPath) =>
        _captionChoices.TryGetValue(videoPath, out var list) ? list.FirstOrDefault(c => c.Path == captionPath).Language : null;

    /// <summary>The caption files of a staged video that still have no language (each with the choice made for it).</summary>
    public IReadOnlyList<string> UnknownCaptionsOf(string videoPath) =>
        _sidecars.TryGetValue(videoPath, out var found) ? found.UnknownCaptions : Array.Empty<string>();

    /// <summary>A chosen language that the video took from another file first: the file stays out.</summary>
    public bool CaptionChoiceIsTaken(string videoPath, string captionPath)
    {
        if (!_sidecars.TryGetValue(videoPath, out var found) || CaptionLanguageOf(videoPath, captionPath) is not { } language) return false;
        return !CaptionChoices.IsFree(found, _captionChoices[videoPath], captionPath, language);
    }

    /// <summary>A file uploaded before is uploaded again all the same (<paramref name="again"/>), or left out again.</summary>
    public void UploadAnyway(string path, bool again = true)
    {
        if (!_checks.TryGetValue(path, out var check) || check.State != FileCheckState.Uploaded) return;
        _checks[path] = check with { UploadAnyway = again };
        SidecarsChanged();
    }

    private void SidecarsChanged()
    {
        Replan(Staged.Select(s => s.FilePath).ToList());
        SidecarsVersion++;
    }

    /// <summary>The sidecars of files just added (their folders are read once).</summary>
    private void ScanSidecars(IReadOnlyList<string> added)
    {
        if (added.Count == 0) return;
        IReadOnlyDictionary<string, VideoSidecars> found;
        try
        {
            found = SidecarScanner.Scan(added);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Logger.Warn("sidecars could not be read", ex);
            return;
        }

        foreach (var path in added.Where(path => !found.ContainsKey(path))) ForgetFound(path);

        foreach (var (path, sidecars) in found)
        {
            _sidecars[path] = sidecars;
            _sidecarThumbnails[path] = SidecarThumbnail(sidecars.ThumbnailPath);
        }
    }

    /// <summary>A thumbnail beside the file, by the form's rules (JPEG, PNG or WebP, 2 MB, 320×180); its problem otherwise.</summary>
    private static (UploadThumbnail?, string?) SidecarThumbnail(string? path)
    {
        if (path == null) return (null, null);
        try
        {
            if (new FileInfo(path).Length > ThumbnailRules.MaxBytes) return (null, "studio.upload.thumbnail.tooLarge");
            var bytes = File.ReadAllBytes(path);
            if (ThumbnailRules.Problem(bytes, null, out var type) is { } problem) return (null, problem);
            return (new UploadThumbnail { Kind = ThumbnailKind.Custom, FileName = Path.GetFileName(path), ContentType = type, Bytes = bytes }, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Logger.Warn("a thumbnail beside a file could not be read", ex);
            return (null, "studio.upload.thumbnail.invalidType");
        }
    }

    /// <summary>The sidecars of every staged file with the caption languages chosen.</summary>
    private Dictionary<string, VideoSidecars> SidecarsWithChoices(IEnumerable<string> files)
    {
        var map = new Dictionary<string, VideoSidecars>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            if (!_sidecars.TryGetValue(file, out var found)) continue;
            map[file] = _captionChoices.TryGetValue(file, out var chosen) ? SidecarScanner.WithChoices(found, chosen) : found;
        }

        return map;
    }

    /// <summary>The planner's values with what was found and checked for each file, under what the person typed.</summary>
    private void ApplyFound(PlannedUpload plan)
    {
        if (_sidecarThumbnails.TryGetValue(plan.FilePath, out var thumb))
        {
            if (thumb.Thumbnail != null) plan.Thumbnail = thumb.Thumbnail;
            else if (thumb.Problem != null && plan.Sidecars?.ThumbnailPath != null)
                plan.Issues.Add(new MetadataIssue(MetadataIssueKind.ThumbnailRefused, thumb.Problem));
        }

        if (_checks.TryGetValue(plan.FilePath, out var check)) plan.Check = check;
    }

    private void ForgetFound(string path)
    {
        _sidecars.Remove(path);
        _captionChoices.Remove(path);
        _checks.Remove(path);
        _sidecarThumbnails.Remove(path);
    }

    private void ForgetAllFound()
    {
        _sidecars.Clear();
        _captionChoices.Clear();
        _checks.Clear();
        _sidecarThumbnails.Clear();
    }

    // Files uploaded before

    /// <summary>Checks the files against this account's earlier uploads to the active channel; the answers come with a tick.</summary>
    private void CheckSoon(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0 || _shell.ActiveChannel is not { } channel || _shell.ActiveAccount is not { } account) return;
        var ledger = _uploaded;
        if (!ledger.HasAny(channel.Id))
        {
            // Nothing was uploaded to this channel from here: every file is new, at once, and is fingerprinted once queued
            foreach (var path in paths) _checks[path] = new FileCheck(FileCheckState.New);
            return;
        }

        var generation = _checkGeneration;
        var api = UploadCheck;
        foreach (var path in paths)
        {
            var checking = _checks[path] = new FileCheck(FileCheckState.Checking);
            _ = Task.Run(async () =>
            {
                var check = await CheckFileAsync(path, channel.Id, account.UserId, ledger, api).ConfigureAwait(false);
                _atTick.Enqueue(() =>
                {
                    if (generation != _checkGeneration || ledger != _uploaded || !ReferenceEquals(_checks.GetValueOrDefault(path), checking)) return;
                    _checks[path] = check.Apply(ledger, channel.Id, account.UserId);
                    SidecarsChanged();
                });
                Interlocked.Exchange(ref _dirty, 1);
            });
        }
    }

    private async Task<FileCheck> CheckFileAsync(string path, string channelId, string userId, UploadedFiles ledger, IImportUploadApi? api)
    {
        await EnterCheckAsync().ConfigureAwait(false);
        try
        {
            return await CheckAsync(path, channelId, userId, ledger, api, Fingerprint).ConfigureAwait(false);
        }
        finally
        {
            LeaveCheck();
        }
    }

    /// <summary>
    /// One file: its fingerprint, then the record of this account's uploads, then the server for the video it became.
    /// Finished: uploaded. Not finished: the upload goes on in that video. Gone: the file is new again.
    /// </summary>
    internal static async Task<FileCheck> CheckAsync(string path, string channelId, string userId, UploadedFiles ledger, IImportUploadApi? api, Func<string, FileFingerprint>? fingerprint = null)
    {
        FileFingerprint print;
        try
        {
            print = (fingerprint ?? FileFingerprint.Compute)(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Logger.Warn("a staged file could not be fingerprinted", ex);
            return new FileCheck(FileCheckState.Unknown);
        }

        var key = print.ClaimKey(channelId, userId);
        if (ledger.Find(key) is not { } earlier) return new FileCheck(FileCheckState.New, print);
        if (api == null) return new FileCheck(FileCheckState.Uploaded, print, earlier.VideoId);
        try
        {
            using var limit = new CancellationTokenSource(CheckLimit);
            var answer = await api.ResumeAsync(channelId, earlier.VideoId, limit.Token).ConfigureAwait(false);
            switch (answer.Kind)
            {
                case "completed":
                    return new FileCheck(FileCheckState.Uploaded, print, earlier.VideoId);
                case "grant":
                    return new FileCheck(FileCheckState.Unfinished, print, earlier.VideoId);
                default:
                    return new FileCheck(FileCheckState.New, print) { GoneVideoId = earlier.VideoId };
            }
        }
        catch (Exception ex) when (ex is StudioApiException or AuthRequiredException or RateLimitedException or OperationCanceledException or HttpRequestException)
        {
            Logger.Info("whether a file was uploaded before could not be checked: " + ex.Message);
            // The record says so: it is not sent twice while the server can't be asked
            return new FileCheck(FileCheckState.Uploaded, print, earlier.VideoId);
        }
    }

    /// <summary>A new channel or account: every staged file is checked again against its uploads.</summary>
    private void RecheckStaged()
    {
        _checkGeneration++;
        _checks.Clear();
        var paths = Staged.Select(s => s.FilePath).ToList();
        CheckSoon(paths);
        if (paths.Count > 0) SidecarsChanged();
    }

    internal Func<string, FileFingerprint> Fingerprint { get; set; } = FileFingerprint.Compute;

    /// <summary>Notes the queued file, so it is known as uploaded once its upload is done.</summary>
    private void RememberQueued(PlannedUpload plan, string uploadId, string channelId, string userId)
    {
        var ledger = _uploaded;
        if (plan.Check?.Fingerprint is { } print)
        {
            ledger.Pending(uploadId, print.ClaimKey(channelId, userId), channelId, print.Name);
            return;
        }

        // Not fingerprinted yet (the channel had no uploads from here): off the UI thread, before the upload can end
        var path = plan.FilePath;
        ledger.AwaitFingerprint(uploadId);
        var task = Task.Run(async () =>
        {
            await EnterCheckAsync().ConfigureAwait(false);
            try
            {
                var computed = Fingerprint(path);
                ledger.FinishFingerprint(uploadId, new UploadedFiles.PendingFile
                {
                    Key = computed.ClaimKey(channelId, userId), ChannelId = channelId, FileName = computed.Name
                });
                // A tick sees it, also when the upload was done first
                Interlocked.Exchange(ref _dirty, 1);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ledger.FinishFingerprint(uploadId, null);
                Logger.Warn("a queued file could not be fingerprinted", ex);
            }
            finally
            {
                LeaveCheck();
            }
        });
        lock (_fingerprinting)
        {
            _fingerprinting.RemoveAll(t => t.IsCompleted);
            _fingerprinting.Add(task);
        }
    }

    private readonly List<Task> _fingerprinting = new();

    /// <summary>The queued files still being fingerprinted (tests).</summary>
    internal Task WhenFingerprintedAsync()
    {
        lock (_fingerprinting) return Task.WhenAll(_fingerprinting);
    }

    private UploadedFiles UploadedFor(string accountId)
    {
        if (!_uploadedOf.TryGetValue(accountId, out var files))
            files = _uploadedOf[accountId] = new UploadedFiles(Path.Combine(_stateDir, "uploaded-" + Convert.ToHexString(System.Text.Encoding.UTF8.GetBytes(accountId)) + ".json"));
        return files;
    }

    /// <summary>The uploads that are done are the record's from now on; the ones that went away are dropped from it.</summary>
    private void RecordDone(IReadOnlyList<UploadSnapshot> list)
    {
        foreach (var item in list)
        {
            if (item.Phase == UploadPhase.Done && item.VideoId != null) _uploaded.Done(item.Id, item.VideoId, _now());
            else if (item.Phase == UploadPhase.Cancelled) _uploaded.Drop(item.Id);
            // Discard an outstanding read. An already registered fingerprint still belongs to this retryable upload.
            else if (item.Phase == UploadPhase.Failed) _uploaded.FinishFingerprint(item.Id, null);
        }
    }

#if DEMO_HOOKS
    /// <summary>
    /// Demo scene <c>upload-already</c>: the file is in this account's record as uploaded to the active channel (in memory
    /// only, so no later scene sees it).
    /// </summary>
    public void DemoUploadedBefore(string path, string videoId)
    {
        if (_shell.ActiveChannel is not { } channel || _shell.ActiveAccount is not { } account) return;
        _uploaded = new UploadedFiles(null);
        var print = FileFingerprint.Compute(path);
        _uploaded.Pending("demo", print.ClaimKey(channel.Id, account.UserId), channel.Id, print.Name);
        _uploaded.Done("demo", videoId, _now());
    }
#endif

    /// <summary>The captions and chapters beside a file, for once its video exists.</summary>
    private static void AddSidecarParts(FinishStep step, PlannedUpload plan)
    {
        if (plan.Sidecars is not { } sidecars) return;
        step.Captions = sidecars.Captions.Select(c => new CaptionPart { Language = c.Language, Path = c.Path }).ToList();
        step.Chapters = string.IsNullOrWhiteSpace(sidecars.FileChapters) ? sidecars.InfoChapters : sidecars.FileChapters;
    }
}
