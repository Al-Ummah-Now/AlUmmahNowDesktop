using System.Collections.Concurrent;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Collaborations;
using AlUmmahNow.Studio.Shell;
using AlUmmahNow.Studio.Videos;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.Upload;

/// <summary>
/// What to do once an upload has created its video: things the start of an upload can't set (the engine's initiate sends
/// titles, descriptions, tags, category and visibility). Each part is cleared once it is done, so a retry repeats none.
/// </summary>
public sealed class FinishStep
{
    public string ChannelId { get; set; } = "";
    public string? VideoId { get; set; }
    public string? Title { get; set; }
    public List<DubPart> Dubs { get; set; } = new();
    public string? Language { get; set; }

    /// <summary><c>short</c> or <c>video</c> (PUT <c>format</c>); null leaves it to the server.</summary>
    public string? Format { get; set; }

    /// <summary><c>on</c>, <c>held</c> or <c>off</c> (PUT <c>commentSettings</c>); null leaves the channel's own.</summary>
    public string? CommentSettings { get; set; }

    /// <summary>The thumbnail's bytes, kept in the Studio's own folder until the video has them.</summary>
    public string? ThumbnailFile { get; set; }

    public string? ThumbnailName { get; set; }
    public string? ThumbnailType { get; set; }
    public List<string> PlaylistIds { get; set; } = new();
    public DateTimeOffset? PublishAt { get; set; }

    /// <summary>The channels to invite to collaborate; empty when done or none was picked.</summary>
    public List<CollaboratorPart> Collaborators { get; set; } = new();

    /// <summary>The names of the channels the server would not invite.</summary>
    public List<CollaboratorPart> NotInvited { get; set; } = new();
    public string TimeZone { get; set; } = "UTC";

    /// <summary>The caption files beside the video (<c>name.ar.srt</c> …), sent as its subtitle tracks.</summary>
    public List<CaptionPart> Captions { get; set; } = new();

    /// <summary>The chapter lines beside the video (<c>0:00 Introduction</c>), saved once the server knows its length.</summary>
    public string? Chapters { get; set; }

    /// <summary>Since when the chapters wait for the video to be processed.</summary>
    public DateTimeOffset? WaitingSince { get; set; }

    /// <summary>Nothing is tried again before this (the video is still being processed).</summary>
    public DateTimeOffset? NotBefore { get; set; }

    /// <summary>Transcribe the file on this computer with this speech model once the video exists; null when done or not asked.</summary>
    public string? TranscribeModel { get; set; }

    /// <summary>The language spoken in the file (ar or en).</summary>
    public string? TranscribeLanguage { get; set; }

    /// <summary>The file transcribed: the one uploaded.</summary>
    public string? TranscribeFile { get; set; }

    /// <summary>This transcript's own id: sent again after a lost answer or a restart, it still makes one version.</summary>
    public Guid? TranscriptRequest { get; set; }

    /// <summary>The languages the server is asked to translate the captions into; empty when done or not asked.</summary>
    public List<string> TranslateTo { get; set; } = new();

    /// <summary>The captions' language the translation is made from, once they are on the server.</summary>
    public string? TranslateFrom { get; set; }

    /// <summary>The version the transcript became, translated from even if another one is published meanwhile.</summary>
    public string? TranslateVersion { get; set; }

    /// <summary>This translation's own id, as <see cref="TranscriptRequest"/>.</summary>
    public Guid? TranslateRequest { get; set; }

    /// <summary>Since when the translation waits for its source.</summary>
    public DateTimeOffset? TranslateSince { get; set; }

    public int Attempts { get; set; }
    public string? LastError { get; set; }
}

/// <summary>
/// The Upload page: stage files (one, many or a folder), apply "set for all" values, start them on
/// the active account's resumable queue, show progress and finish each video (language, playlists,
/// schedule) once the server has it. Finish steps are saved, so they also run after a restart.
/// Call <see cref="Tick"/> from a UI timer; it applies queue changes on the UI thread.
/// </summary>
public sealed partial class UploadsViewModel : ObservableObject, IDisposable
{
    public const int MaxFinishAttempts = 5;

    /// <summary>How long the app's end waits for details that are being sent.</summary>
    public static readonly TimeSpan DetailsLimit = TimeSpan.FromSeconds(3);

    private static readonly Logger Logger = Log.For("upload");

    private readonly StudioShellViewModel _shell;
    private readonly IStudioApi _api;
    private readonly Func<string, IUploadService> _serviceFor;
    private readonly string _stateDir;
    private readonly Func<DateTimeOffset> _now;
    private readonly HashSet<string> _finishing = new();
    private readonly ConcurrentQueue<Action> _atTick = new();
    // One of each account for as long as Studio runs: what is being sent may outlast a switch to another account and back
    private readonly Dictionary<string, FinishSteps> _stepsOf = new();
    private FinishSteps _steps = new(null);
    private IUploadService? _service;
    private readonly List<Task> _details = new();
    private volatile bool _isStopping;
    private int _dirty = 1;
    private FolderWatch? _watch;

    [ObservableProperty] private UploadDefaults _defaults = new();
    [ObservableProperty] private IReadOnlyList<PlannedUpload> _staged = Array.Empty<PlannedUpload>();
    [ObservableProperty] private IReadOnlyList<UploadSnapshot> _items = Array.Empty<UploadSnapshot>();
    [ObservableProperty] private IReadOnlyList<StudioPlaylist> _playlists = Array.Empty<StudioPlaylist>();
    [ObservableProperty] private string? _errorKey;
    [ObservableProperty] private string? _watchFolder;

    /// <summary>"Pre-encode renditions on this computer" for the next uploads. Off by default.</summary>
    [ObservableProperty] private bool _preEncode;

    public UploadsViewModel(StudioShellViewModel shell, IStudioApi api, Func<string, IUploadService> serviceFor, string stateDir, Func<DateTimeOffset>? now = null)
    {
        _shell = shell;
        _api = api;
        _serviceFor = serviceFor;
        _stateDir = stateDir;
        _now = now ?? (() => DateTimeOffset.Now);
        TagField = NewTagField();
        _shell.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(StudioShellViewModel.ActiveAccount)) SwitchAccount();
            // Signed in again: uploads that waited for it go on
            if (e.PropertyName == nameof(StudioShellViewModel.State) && _shell.State == ShellState.Ready) GoOn();
            if (e.PropertyName == nameof(StudioShellViewModel.ActiveChannel)) RefillTemplateText();
            if (e.PropertyName == nameof(StudioShellViewModel.Features))
            {
                OnPropertyChanged(nameof(BulkScheduleOn));
                FollowCollaborators();
                ApplyDefaults();
            }
        };
        _shell.ChannelChanged += (_, _) =>
        {
            ResetForm();
            FollowCollaborators();
            _ = LoadPlaylistsAsync();
            // Uploaded before is per channel
            RecheckStaged();
        };
        SwitchAccount();
    }

    /// <summary>
    /// "Publish every … hours" across a batch is bulk scheduling (<c>bulkSchedule</c>). Off: the field is hidden and
    /// every scheduled file publishes at the chosen time.
    /// </summary>
    /// <summary>The page's clock: the real local time, or the demo's pinned day (AUN_DEMO_TODAY).</summary>
    public DateTimeOffset Now => _now();

    public bool BulkScheduleOn => _shell.Features.IsOn(UserFeatures.BulkSchedule);

    public bool CanStart => Staged.Any(CanQueue) && _service != null && _shell.ActiveChannel != null && !ScheduleIsTooSoon && !IsChecking
        && Staged.Where(p => !p.IsAlreadyUploaded).All(p => p.PrimaryTitle.Length > 0 && !p.TitleIsTooLong);

    /// <summary>The first video's time has no room for the upload: nothing starts until another is chosen.</summary>
    public bool ScheduleIsTooSoon => Defaults.Visibility == UploadVisibility.Scheduled && Defaults.ScheduleStart is { } at && SchedulePick.IsSoon(at, _now());
    /// <summary>Set when this build can pre-encode (Core packaging present); the option is hidden otherwise.</summary>
    public PreEncodeCoordinator? PreEncoder
    {
        get => _preEncoder;
        set
        {
            _preEncoder = value;
            if (value == null) return;
            value.MaxRunning = Speeds.Encode;
            value.Held = _hold.IsOn;
            value.Changed += (_, _) => Interlocked.Exchange(ref _dirty, 1);
        }
    }

    private PreEncodeCoordinator? _preEncoder;

    public bool PreEncodeAvailable => PreEncoder != null;

    /// <summary>Count of uploads still moving (for the window title and the quit warning).</summary>
    public int ActiveCount => Items.Count(i => i.IsActive);

    /// <summary>An upload is moving or waits for its turn, as the queue says now, or a finished one's details are being sent.</summary>
    public bool IsWorking
    {
        get
        {
            // Stopped, it works no more
            if (_isStopping) return false;
            lock (_finishing)
            {
                if (_details.Count > 0) return true;
            }

            try
            {
                return _service?.List().Any(i => i.IsActive && !i.Rests) == true;
            }
            catch (StudioApiException ex)
            {
                Logger.Warn("upload list unavailable", ex);
                return ActiveCount > 0;
            }
        }
    }

    public void AddFiles(IEnumerable<string> paths)
    {
        var staged = Staged.Select(s => s.FilePath).ToHashSet(StringComparer.Ordinal);
        var candidates = staged.Concat(paths.Where(UploadPlanner.IsVideo)).Distinct(StringComparer.Ordinal).ToList();
        ScanSidecars(candidates);
        var videos = candidates.Where(_sidecars.ContainsKey).ToList();
        CheckSoon(videos.Where(path => !staged.Contains(path)).ToList());
        Replan(videos);
    }

    public void AddFolder(string folder, bool recursive) => AddFiles(UploadPlanner.VideosIn(folder, recursive));

    public void RemoveStaged(string path)
    {
        _edits.Remove(path);
        _thumbnailProblems.Remove(path);
        ForgetFound(path);
        Replan(Staged.Select(s => s.FilePath).Where(p => p != path).ToList());
    }

    public void ClearStaged()
    {
        _edits.Clear();
        _thumbnailProblems.Clear();
        ForgetAllFound();
        Replan(new List<string>());
    }

    /// <summary>Re-applies the defaults after the user changed them.</summary>
    public void ApplyDefaults() => Replan(Staged.Select(s => s.FilePath).ToList());

    /// <summary>Lets the user change one staged title after the pattern filled it.</summary>
    public void RenameStaged(string path, string title)
    {
        if (string.IsNullOrWhiteSpace(title)) return;
        EditStaged(path, StagedField.TitleEn, title);
    }

    /// <summary>Queues every staged file on the active channel. Returns how many were queued.</summary>
    public int Start()
    {
        if (!TagField.Commit())
        {
            ErrorKey = TagField.ProblemKey;
            return 0;
        }

        // Files uploaded before stay out, unless the person asked for them again
        if (!ScheduleIsTooSoon && !IsChecking && !Staged.Any(p => !p.IsAlreadyUploaded && p.TitleIsTooLong))
        {
            var queued = Queue(Staged.Where(CanQueue).ToList(), clearStaged: true, collaborators: Collaborators?.Drafts);
            // The next files are a new form: what was dismissed may be suggested again
            if (queued > 0)
            {
                TagField.Reset(Defaults.Tags);
                NewCollaborators();
            }

            return queued;
        }

        // The time has come while the page was open, or a title is over the cap
        OnPropertyChanged(nameof(CanStart));
        return 0;
    }

    private int Queue(IReadOnlyList<PlannedUpload> plans, bool clearStaged, Action<string>? queuedAs = null, IReadOnlyList<CollaboratorDraft>? collaborators = null)
    {
        var service = _service;
        var channel = _shell.ActiveChannel;
        if (_isStopping || service == null || channel == null || plans.Count == 0) return 0;
        ErrorKey = null;
        var queued = 0;
        foreach (var plan in plans)
        {
            try
            {
                if (plan.IsAlreadyUploaded && plan.Check?.VideoId is { } existing)
                {
                    QueueDubs(plan, "existing:" + existing, channel.Id, existing);
                    queued++;
                    continue;
                }
                var spec = SpecFor(plan, channel.Id);
                // Its earlier upload never finished: the file goes on in that same video, as the server's claim would
                if (plan.Check is { State: FileCheckState.Unfinished, VideoId: { } unfinished })
                {
                    spec.ReuploadVideoId = unfinished;
                    // Found by the fingerprint, which has the name: that upload was of a file of this name
                    spec.ReuploadFileName = Path.GetFileName(plan.FilePath);
                }

                var id = service.Enqueue(spec);
                queuedAs?.Invoke(id);
                HoldIfOn(service, id);
                QueueDubs(plan, id, channel.Id, null);
                if (PreEncode && PreEncoder != null) PreEncoder.Want(id, plan.FilePath, channel.Id);
                if (WithCollaborators(FinishFor(plan, channel.Id, id), channel.Id, collaborators) is { } step) _steps.Add(id, step);
                if (_shell.ActiveAccount is { } account) RememberQueued(plan, id, channel.Id, account.UserId);
                queued++;
            }
            catch (StudioApiException ex)
            {
                Logger.Warn("a file was not queued", ex);
                ErrorKey = "studio.upload.notQueued";
            }
        }

        _steps.Save();
        Logger.Info($"queued {queued} of {plans.Count} files");
        if (clearStaged)
        {
            _edits.Clear();
            _thumbnailProblems.Clear();
            ForgetAllFound();
            Staged = Array.Empty<PlannedUpload>();
            OnPropertyChanged(nameof(CanStart));
        }

        Interlocked.Exchange(ref _dirty, 1);
        if (clearStaged) Tick();
        return queued;
    }

    public void Pause(string id) => Act(s => s.Pause(id));
    public void Resume(string id)
    {
        LetGo(id);
        Act(s => s.Resume(id));
    }

    public void Retry(string id)
    {
        LetGo(id);
        Act(s => s.Retry(id));
    }

    /// <summary>The UI confirms first: the partial upload is discarded on the server.</summary>
    public async Task CancelAsync(string id)
    {
        if (_service is { } s) await s.CancelAsync(id);
        ForgetHeld(id);
        Interlocked.Exchange(ref _dirty, 1);
    }

    public void Remove(string id) => Remove(id, null);

    private void Remove(string id, UploadSnapshot? snapshot)
    {
        var item = snapshot ?? Items.FirstOrDefault(row => row.Id == id);
        if (item is { Phase: UploadPhase.Done } && DubsFor(id).Any(part => !part.IsFinished)) return;
        if (_steps.Remove(DubPrefix + id)) _steps.Save();
        if (id.StartsWith("existing:", StringComparison.Ordinal) || (item?.FilePath == "" && item.VideoId != null))
        {
            Interlocked.Exchange(ref _dirty, 1);
            return;
        }
        Act(s =>
        {
            var row = snapshot ?? s.List().FirstOrDefault(i => i.Id == id);
            s.Remove(id);
            ForgetHeld(id);
            lock (_transcribing)
            {
                if (_steps.Remove(id)) _steps.Save();
                _transcriptionRows.TryRemove(id, out _);
                _wokenEarly.TryRemove(id, out _);
            }
            if (row is { Phase: UploadPhase.Done, VideoId: { } videoId }) _uploaded.Done(id, videoId, _now());
            _uploaded.Drop(id);
        });
    }

    /// <summary>Removes every finished upload from the list.</summary>
    public void ClearFinished()
    {
        foreach (var done in Items.Where(i => i.Phase == UploadPhase.Done && _steps.Get(i.Id) == null).ToList()) Remove(done.Id, done);
    }

    /// <summary>Queues new video files that appear in the folder with the current defaults.</summary>
    public void Watch(string? folder)
    {
        WatchFolder = string.IsNullOrEmpty(folder) ? null : folder;
        _watch = WatchFolder == null ? null : new FolderWatch(WatchFolder);
    }

    public FinishStep? FinishStepFor(string id) => _steps.Get(id);

    public async Task LoadPlaylistsAsync()
    {
        var channel = _shell.ActiveChannel;
        if (channel == null)
        {
            Playlists = Array.Empty<StudioPlaylist>();
            return;
        }

        try
        {
            var list = await _api.ListPlaylistsAsync(channel.Id);
            if (_shell.ActiveChannel?.Id == channel.Id) Playlists = list;
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
        }
        catch (StudioApiException ex)
        {
            Logger.Warn("playlists did not load", ex);
        }
    }

    public async Task<StudioPlaylist?> CreatePlaylistAsync(string englishTitle, string arabicTitle, bool isPublic)
    {
        var channel = _shell.ActiveChannel;
        if (channel == null || (string.IsNullOrWhiteSpace(englishTitle) && string.IsNullOrWhiteSpace(arabicTitle))) return null;
        try
        {
            var p = await _api.CreatePlaylistAsync(channel.Id, new Dictionary<string, string> { ["en"] = englishTitle, ["ar"] = arabicTitle }, isPublic);
            Playlists = Playlists.Append(p).ToList();
            return p;
        }
        catch (StudioApiException ex) when (ex.HidesFeature)
        {
            Logger.Info("playlist not created: feature off: " + ex.Message);
            _ = _shell.RefreshFeaturesAsync(force: true);
            return null;
        }
        catch (StudioApiException ex)
        {
            Logger.Warn("playlist not created", ex);
            ErrorKey = "studio.upload.playlistFailed";
            return null;
        }
    }

    /// <summary>Applies queue changes, scans the watched folder and finishes completed uploads.</summary>
    public void Tick()
    {
        if (_isStopping) return;
        // What came of the details that were sent, on the UI thread
        while (_atTick.TryDequeue(out var came)) came();
        TranscribeTick();
        TickDubs();
        ScanWatchFolder();
        if (Interlocked.Exchange(ref _dirty, 0) == 0 || _service == null) return;
        IReadOnlyList<UploadSnapshot> list;
        try
        {
            list = _service.List();
        }
        catch (StudioApiException ex)
        {
            Logger.Warn("upload list unavailable", ex);
            return;
        }

        list = ApplyHold(_service, list);
        TrackRows(list);

        Items = WithDubRows(list);
        HasListed = true;
        OnPropertyChanged(nameof(ActiveCount));
        PreEncoder?.Observe(list);
        RecordDone(list);
        foreach (var done in list.Where(i => i.Phase == UploadPhase.Done && i.VideoId != null && _steps.Get(i.Id) != null))
        {
            bool start;
            lock (_finishing) start = _finishing.Add(done.Id);
            if (start) Send(done.Id, done.VideoId!);
        }
    }

    /// <summary>The details of finished uploads that are being sent now.</summary>
    public Task WhenDetailsSentAsync()
    {
        lock (_finishing) return Task.WhenAll(_details);
    }

    /// <summary>
    /// The app ends: nothing new begins, the details that are being sent are waited for (<see cref="DetailsLimit"/>), what is
    /// left of them is saved, the queue is stopped until its store is free, and pre-encodes are cancelled and cleaned up.
    /// </summary>
    /// <exception cref="TimeoutException">Details were still being sent: they are sent again at the next start.</exception>
    public async Task StopAsync(CancellationToken cancellationToken = default, TimeSpan? detailsLimit = null)
    {
        _isStopping = true;
        // A transcription stops; its step is kept and it starts again at the next start
        _transcribeStop.Cancel();
        _dubAccount.Cancel();
        var preEncodeStopped = PreEncoder?.StopAsync(cancellationToken) ?? Task.CompletedTask;
        // The files just queued are fingerprinted (moments), so the record knows them at the next start
        var details = Task.WhenAll(WhenDetailsSentAsync(), WhenFingerprintedAsync());
        var areSent = await Task.WhenAny(details, Task.Delay(detailsLimit ?? DetailsLimit, cancellationToken)).ConfigureAwait(false) == details;
        foreach (var steps in _stepsOf.Values.ToList()) steps.Close();
        if (_service is { } service) await service.StopAsync(cancellationToken).ConfigureAwait(false);
        _service = null;
        await preEncodeStopped.ConfigureAwait(false);
        if (!areSent) throw new TimeoutException("the details of an upload were still being sent");
    }

    public void Dispose()
    {
        _isStopping = true;
        _transcribeStop.Cancel();
        _dubAccount.Cancel();
        try
        {
            PreEncoder?.StopAsync().GetAwaiter().GetResult();
        }
        finally
        {
            _service?.Dispose();
            _service = null;
        }
    }

    /// <summary>
    /// Off the UI thread, all of it: the app's end waits for it, with a message loop that may be blocked or gone.
    /// </summary>
    private void Send(string uploadId, string videoId)
    {
        // Of the account it began with, also when another one is chosen meanwhile
        var steps = _steps;
        if (steps.Get(uploadId) is not { } step) return;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_finishing) _details.Add(done.Task);
        _ = Task.Run(async () =>
        {
            try
            {
                await FinishAsync(steps, step, uploadId, videoId).ConfigureAwait(false);
            }
            finally
            {
                // Out of the list before who waits for it goes on
                lock (_finishing) _details.Remove(done.Task);
                done.SetResult();
            }
        });
    }

    private async Task FinishAsync(FinishSteps steps, FinishStep step, string uploadId, string videoId)
    {
        try
        {
            if (step.Language != null || step.Format != null || step.CommentSettings != null)
            {
                await _api.UpdateVideoAsync(step.ChannelId, videoId, new VideoChanges { Language = step.Language, Format = step.Format, CommentSettings = step.CommentSettings }).ConfigureAwait(false);
                step.Language = step.Format = step.CommentSettings = null;
                steps.Save();
            }

            if (step.ThumbnailFile != null) await SendThumbnailAsync(steps, step, videoId).ConfigureAwait(false);
            foreach (var playlist in step.PlaylistIds.ToList())
            {
                await _api.AddToPlaylistAsync(step.ChannelId, playlist, new[] { videoId }).ConfigureAwait(false);
                step.PlaylistIds.Remove(playlist);
                steps.Save();
            }

            if (step.Captions.Count > 0) await SendCaptionsAsync(steps, step, videoId).ConfigureAwait(false);
            // Whatever comes of the invitations, the rest is sent
            var notInvited = await InviteAsync(steps, step, videoId).ConfigureAwait(false);
            if (step.PublishAt is { } at)
            {
                await _api.ScheduleAsync(step.ChannelId, videoId, at, step.TimeZone).ConfigureAwait(false);
                step.PublishAt = null;
                steps.Save();
            }

            // Saved once the server knows the video's length; until then the step waits, and nothing else is repeated
            if (step.Chapters != null && !await SendChaptersAsync(steps, step, videoId).ConfigureAwait(false)) return;
            // Transcribed here in the background; then the server translates the captions
            if (!TranscriptionDone(steps, step, uploadId, videoId)) return;
            if (!await SendTranslationAsync(steps, step, videoId).ConfigureAwait(false)) return;
            if (notInvited != null) throw notInvited;
            if (step.NotInvited.Count > 0) _notInvited[uploadId] = step.NotInvited;
            steps.Remove(uploadId);
            Logger.Info("finished an upload's details");
        }
        catch (AuthRequiredException)
        {
            _atTick.Enqueue(_shell.ReportAuthRequired);
        }
        catch (StudioApiException ex) when (ex.HidesFeature)
        {
            // Scheduling or another detail is off for this person (404 feature_off / 402): drop it quietly, no retry.
            Logger.Info("an upload detail is off: " + ex.Message);
            steps.Remove(uploadId);
            _atTick.Enqueue(() => _ = _shell.RefreshFeaturesAsync(force: true));
        }
        catch (StudioApiException ex)
        {
            var attempts = steps.Failed(step, ex.Message);
            Logger.Warn($"finishing an upload failed (attempt {attempts})", ex);
            // Invitations have their own line in the upload's row
            if (attempts >= MaxFinishAttempts && !IsOnlyInvitations(step)) _atTick.Enqueue(() => ErrorKey = "studio.upload.finishFailed");
        }
        finally
        {
            steps.Save();
            if (steps.Get(uploadId) is { } left && left.Attempts < MaxFinishAttempts)
            {
                // Try again on a later tick: after a pause, or once the video may be processed.
                var now = _now();
                var pause = left.NotBefore is { } until && until > now ? until - now : TimeSpan.FromSeconds(Math.Min(60, 5 * left.Attempts));
                _ = PauseFor(uploadId, pause).ContinueWith(_ =>
                {
                    lock (_finishing) _finishing.Remove(uploadId);
                    Interlocked.Exchange(ref _dirty, 1);
                }, TaskScheduler.Default);
            }

            Interlocked.Exchange(ref _dirty, 1);
        }
    }

    private void Replan(List<string> files)
    {
        // Set for all, then each file's own metadata and sidecars, then what the person typed on its row
        var plans = UploadPlanner.Plan(files, Defaults, _now(), SidecarsWithChoices(files), Playlists, BulkScheduleOn);
        foreach (var plan in plans)
        {
            ApplyFound(plan);
            if (_edits.TryGetValue(plan.FilePath, out var edit)) edit.ApplyTo(plan);
        }

        Staged = plans;
        OnPropertyChanged(nameof(CanStart));
        OnPropertyChanged(nameof(ToUploadCount));
        OnPropertyChanged(nameof(AlreadyUploadedCount));
        OnPropertyChanged(nameof(IsChecking));
        TellTagField();
        AskCategorySoon();
    }

    internal Task WatchCheck { get; private set; } = Task.CompletedTask;

    private void ScanWatchFolder()
    {
        if (_watch is not { } watch || _service == null || _shell.ActiveChannel is not { } channel || _shell.ActiveAccount is not { } account) return;
        var found = watch.Scan().Select(f => f.Path).ToList();
        if (found.Count == 0) return;
        var ledger = _uploaded;
        if (!ledger.HasAny(channel.Id))
        {
            // Nothing was uploaded to this channel from here: queued now, as before
            QueueWatched(found, SidecarScanner.Scan(found), found.ToDictionary(p => p, _ => new FileCheck(FileCheckState.New), StringComparer.Ordinal));
            return;
        }

        // Off the UI thread: each file's sidecars and fingerprint are read, then what was not uploaded before is queued
        var api = UploadCheck;
        var generation = _checkGeneration;
        WatchCheck = Task.Run(async () =>
        {
            var sidecars = SidecarScanner.Scan(found);
            var checks = new Dictionary<string, FileCheck>(StringComparer.Ordinal);
            foreach (var path in found) checks[path] = await CheckFileAsync(path, channel.Id, account.UserId, ledger, api).ConfigureAwait(false);
            _atTick.Enqueue(() =>
            {
                if (watch != _watch || generation != _checkGeneration || ledger != _uploaded || _shell.ActiveChannel?.Id != channel.Id) return;
                foreach (var path in found) checks[path] = checks[path].Apply(ledger, channel.Id, account.UserId);
                QueueWatched(found, sidecars, checks);
            });
            Interlocked.Exchange(ref _dirty, 1);
        });
    }

    private void QueueWatched(IReadOnlyList<string> found, IReadOnlyDictionary<string, VideoSidecars> sidecars, IReadOnlyDictionary<string, FileCheck> checks)
    {
        var plans = UploadPlanner.Plan(found.Where(sidecars.ContainsKey).ToList(), Defaults, _now(), sidecars, Playlists, BulkScheduleOn, movePast: true);
        foreach (var plan in plans)
        {
            plan.Check = checks[plan.FilePath];
            var thumb = SidecarThumbnail(plan.Sidecars?.ThumbnailPath);
            if (thumb.Item1 != null) plan.Thumbnail = thumb.Item1;
        }

        var left = plans.Where(CanQueue).ToList();
        if (left.Count < plans.Count) Logger.Info($"a watched folder's {plans.Count - left.Count} files were uploaded before: not again");
        // A title over the cap (from the file's metadata) needs a person: the file is staged, where its row says so
        var tooLong = left.Where(p => !p.IsAlreadyUploaded && p.TitleIsTooLong).Select(p => p.FilePath).ToList();
        Queue(left.Where(p => !tooLong.Contains(p.FilePath)).ToList(), clearStaged: false);
        if (tooLong.Count == 0) return;
        AddFiles(tooLong);
        ErrorKey = VideoTitleText.TooLongKey;
    }

    private void Act(Action<IUploadService> action)
    {
        if (_service == null) return;
        try
        {
            action(_service);
        }
        catch (StudioApiException ex)
        {
            Logger.Warn("upload action failed", ex);
        }

        Interlocked.Exchange(ref _dirty, 1);
    }

    private void SwitchAccount()
    {
        if (_isStopping) return;
        var account = _shell.ActiveAccount;
        if (_service?.AccountId == account?.UserId) return;
        _dubAccount.Cancel();
        _dubAccount.Dispose();
        _dubAccount = new CancellationTokenSource();
        _service?.Dispose();
        _service = null;
        _steps = new FinishSteps(null);
        SwitchHold(null);
        _uploaded = new UploadedFiles(null);
        ForgetRows();
        Items = Array.Empty<UploadSnapshot>();
        HasListed = false;
        // Upload defaults are the account's own
        ResetForm();
        _templatesGeneration++;
        _templatesAsked = false;
        Templates = Array.Empty<UploadTemplate>();
        TemplateId = null;
        _templateText = null;
        TemplateInputs = Array.Empty<TemplateVariable>();
        _ = LoadTemplatesAsync();
        if (account == null) return;
        try
        {
            _service = _serviceFor(account.UserId);
            _service.Changed += (_, _) => Interlocked.Exchange(ref _dirty, 1);
            ApplyUploadSpeed();
            SwitchHold(account.UserId);
            if (!_stepsOf.TryGetValue(account.UserId, out var steps)) steps = _stepsOf[account.UserId] = new FinishSteps(StepsPath(account.UserId));
            _steps = steps;
            _uploaded = UploadedFor(account.UserId);
        }
        catch (StudioApiException ex)
        {
            Logger.Error("the upload queue could not open", ex);
            ErrorKey = "studio.upload.queueUnavailable";
        }

        // Uploaded before is per account
        RecheckStaged();
        Interlocked.Exchange(ref _dirty, 1);
        OnPropertyChanged(nameof(CanStart));
    }

    private string StepsPath(string accountId) => Path.Combine(_stateDir, "finish-" + Convert.ToHexString(System.Text.Encoding.UTF8.GetBytes(accountId)) + ".json");
}
