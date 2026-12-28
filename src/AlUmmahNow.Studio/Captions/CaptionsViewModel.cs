using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Live;
using AlUmmahNow.Studio.Shell;
using AlUmmahNow.Studio.Videos;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.Captions;

/// <summary>
/// Captions for one video (E19 19.4, AUN-940): every version in every language, what makes new ones (server transcription
/// and translation from caption minutes, free transcription on this computer), and the editor of one version.
/// </summary>
public sealed partial class CaptionsViewModel : ObservableObject
{
    /// <summary>Languages a transcript can be made in.</summary>
    public static readonly IReadOnlyList<string> Languages = new[] { "ar", "en" };

    private const int VideoPageLimit = 50;
    private const int MaxVideoPages = 40;
    private static readonly Logger Logger = Log.For("captions");

    private readonly StudioShellViewModel _shell;
    private readonly IStudioApi _api;
    private readonly ICaptionsApi _captions;
    private CancellationTokenSource? _onDevice;
    private int _generation;
    private int _videosGeneration;

    [ObservableProperty] private IReadOnlyList<StudioVideo> _videos = Array.Empty<StudioVideo>();
    [ObservableProperty] private StudioVideo? _video;
    [ObservableProperty] private CaptionVersionList? _list;
    [ObservableProperty] private IReadOnlyList<CaptionJob> _jobs = Array.Empty<CaptionJob>();
    [ObservableProperty] private CaptionMinutes? _minutes;
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private string? _errorKey;
    [ObservableProperty] private string? _noticeKey;
    [ObservableProperty] private string _language = "ar";
    [ObservableProperty] private IReadOnlyList<TranscriptionModel> _models = Array.Empty<TranscriptionModel>();
    [ObservableProperty] private string? _model;
    [ObservableProperty] private OnDeviceStage _stage;
    [ObservableProperty] private double _progress;
    [ObservableProperty] private CueEditorViewModel? _editor;
    [ObservableProperty] private bool _busy;

    /// <summary>The languages whose every version is shown, not only the newest.</summary>
    [ObservableProperty] private IReadOnlyList<string> _expanded = Array.Empty<string>();

    private (string VideoId, string Language, OnDeviceTranscript Transcript)? _unsent;
    private LiveMessage? _refused;
    private bool _polling;

    public CaptionsViewModel(StudioShellViewModel shell, IStudioApi api, ICaptionsApi captions, IOnDeviceTranscriber? transcriber)
    {
        _shell = shell;
        _api = api;
        _captions = captions;
        Transcriber = transcriber;
        Translate = new CaptionTranslateForm(
            (source, languages, id) => captions.TranslateCaptionsAsync(ChannelId ?? "", Video?.Id ?? "", source.Language, source.Id, languages, id), shell.ReportAuthRequired)
        {
            Started = StartedAsync,
            Pause = (delay, ct) => Pause(delay, ct),
        };
        Translate.PropertyChanged += (_, _) => OnPropertyChanged(nameof(Translate));
        _shell.ChannelChanged += (_, _) =>
        {
            ClearChannelState();
            _ = LoadVideosAsync();
        };
    }

    public IOnDeviceTranscriber? Transcriber { get; }

    public CaptionTranslateForm Translate { get; }

    /// <summary>Every version with the state its run is in now, and runs the list does not have yet.</summary>
    public IReadOnlyList<CaptionVersion> Versions => CaptionLanguageGroup.Merge(List?.Versions ?? Array.Empty<CaptionVersion>(), Jobs);

    public IReadOnlyList<CaptionLanguageGroup> Groups => CaptionLanguageGroup.Group(Versions, VideoLanguage);

    /// <summary>The language spoken in the video, listed first.</summary>
    private string? VideoLanguage => Video?.Language;

    /// <summary>Translation is offered (the server says into which languages) and there is something to translate.</summary>
    public bool CanTranslate => Minutes?.TranslationLanguages != null && Translate.Sources.Count > 0;

    /// <summary>Something the server is still doing that will change the list.</summary>
    public bool IsWorking => Versions.Any(v => v.State == CaptionVersionState.InProgress) || List?.Claims.Any(c => c.Status == CaptionClaimStatus.Queued) == true;

    /// <summary>A transcript made here that the server has not taken: it can be sent again without transcribing again.</summary>
    public bool CanSendAgain => _unsent is { } u && u.VideoId == Video?.Id && !IsBusyOnDevice;

    /// <summary>Asks the creator to confirm (an i18n key with its arguments); pages show a dialog.</summary>
    public Func<string, object[], Task<bool>> Confirm { get; set; } = (_, _) => Task.FromResult(false);

    /// <summary>Tests skip the waits.</summary>
    public Func<TimeSpan, CancellationToken, Task> Pause { get; set; } = Task.Delay;

    public bool OnDeviceAvailable => Transcriber?.IsAvailable == true;

    public bool IsBusyOnDevice => Stage is OnDeviceStage.Downloading or OnDeviceStage.Transcribing or OnDeviceStage.Sending;

    partial void OnStageChanged(OnDeviceStage value) => OnPropertyChanged(nameof(IsBusyOnDevice));

    partial void OnListChanged(CaptionVersionList? value) => ListChanged();

    partial void OnJobsChanged(IReadOnlyList<CaptionJob> value) => ListChanged();

    partial void OnMinutesChanged(CaptionMinutes? value) => Translate.Minutes = value;

    private void ListChanged() => Translate.Sources = Versions.Where(CaptionTranslateForm.CanBeSource).ToList();

    private string? ChannelId => _shell.ActiveChannel?.Id;

    private void ClearChannelState()
    {
        Interlocked.Increment(ref _videosGeneration);
        Interlocked.Increment(ref _generation);
        Editor = null;
        Videos = Array.Empty<StudioVideo>();
        Video = null;
        List = null;
        Jobs = Array.Empty<CaptionJob>();
        Minutes = null;
        ErrorKey = null;
        NoticeKey = null;
        IsLoading = false;
    }

    /// <summary>Loads all pages of videos for the active channel so the video picker is not capped at 50 videos.</summary>
    private async Task<IReadOnlyList<StudioVideo>?> ListAllChannelVideosAsync(string channelId, int gen)
    {
        var all = new List<StudioVideo>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? cursor = null;
        for (var pageIndex = 0; pageIndex < MaxVideoPages; pageIndex++)
        {
            if (gen != _videosGeneration) return null;
            var page = await _api.ListVideosAsync(new StudioVideoQuery { ChannelId = channelId, Limit = VideoPageLimit, Cursor = cursor });
            if (gen != _videosGeneration) return null;
            foreach (var v in page.Items)
            {
                if (seen.Add(v.Id)) all.Add(v);
            }

            if (string.IsNullOrEmpty(page.Cursor) || page.Items.Count == 0) break;
            cursor = page.Cursor;
        }

        return gen == _videosGeneration ? all : null;
    }

    public async Task LoadVideosAsync()
    {
        var gen = Interlocked.Increment(ref _videosGeneration);
        Editor = null;
        if (ChannelId is not { } channel)
        {
            Videos = Array.Empty<StudioVideo>();
            Video = null;
            return;
        }

        ErrorKey = null;
        try
        {
            var loaded = await ListAllChannelVideosAsync(channel, gen);
            if (loaded == null || gen != _videosGeneration || ChannelId != channel) return;
            Videos = loaded;
            if (Video == null || Videos.All(v => v.Id != Video.Id)) Video = Videos.FirstOrDefault();
            else await LoadAsync();
        }
        catch (AuthRequiredException)
        {
            if (gen == _videosGeneration) _shell.ReportAuthRequired();
        }
        catch (StudioApiException ex)
        {
            Logger.Warn("videos did not load", ex);
            if (gen == _videosGeneration) ErrorKey = "studio.captions.failed";
        }
    }

    partial void OnVideoChanged(StudioVideo? value)
    {
        Editor = null;
        List = null;
        Jobs = Array.Empty<CaptionJob>();
        Expanded = Array.Empty<string>();
        Translate.Close();
        Translate.Note = null;
        NoticeKey = null;
        _ = LoadAsync();
    }

    /// <summary>Versions, runs and minutes of the selected video; then again with backoff while the server works on one.</summary>
    public async Task LoadAsync()
    {
        if (Video is not { } video)
        {
            Interlocked.Increment(ref _generation);
            IsLoading = false;
            List = null;
            Jobs = Array.Empty<CaptionJob>();
            Minutes = null;
            return;
        }

        var gen = Interlocked.Increment(ref _generation);
        IsLoading = true;
        ErrorKey = null;
        try
        {
            var versions = _captions.VersionsAsync(video.Id, ChannelId);
            var jobs = _captions.JobsAsync(video.Id, ChannelId);
            var minutes = _captions.MinutesAsync(video.Id, ChannelId);
            await Task.WhenAll(versions, jobs, minutes);
            if (gen != _generation) return;
            Show(versions.Result, jobs.Result);
            Minutes = minutes.Result;
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            Logger.Warn("captions did not load", ex);
            if (gen == _generation) ErrorKey = ex is StudioApiException { Status: 403 } ? "studio.captions.notAllowed" : "studio.captions.failed";
        }
        finally
        {
            if (gen == _generation) IsLoading = false;
        }

        if (gen == _generation) _ = PollAsync();
    }

    /// <summary>Nothing is raised for what did not change, so a check in the background never redraws the page.</summary>
    private void Show(CaptionVersionList list, IReadOnlyList<CaptionJob> jobs)
    {
        if (!Jobs.SequenceEqual(jobs)) Jobs = jobs;
        if (List == null || !List.Versions.SequenceEqual(list.Versions) || !List.Claims.SequenceEqual(list.Claims)) List = list;
    }

    /// <summary>The wait before check number <paramref name="attempt"/>: 2 s, 4 s, 8 s … at most 30 s.</summary>
    public static TimeSpan PollDelay(int attempt) => TimeSpan.FromSeconds(Math.Min(30, 2 << Math.Min(attempt, 4)));

    /// <summary>Checks with backoff while the server works, so a finished run shows up on its own.</summary>
    private async Task PollAsync()
    {
        if (_polling) return;
        _polling = true;
        try
        {
            var gen = _generation;
            for (var attempt = 0; IsWorking && Video is { } video; attempt++)
            {
                await Pause(PollDelay(attempt), CancellationToken.None);
                // Loaded again meanwhile (another video, a new run): start over from the short waits
                if (gen != _generation)
                {
                    gen = _generation;
                    attempt = -1;
                    continue;
                }

                try
                {
                    var versions = _captions.VersionsAsync(video.Id, ChannelId);
                    var jobs = _captions.JobsAsync(video.Id, ChannelId);
                    await Task.WhenAll(versions, jobs);
                    if (gen != _generation) continue;
                    Show(versions.Result, jobs.Result);
                }
                catch (AuthRequiredException)
                {
                    _shell.ReportAuthRequired();
                    return;
                }
                catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
                {
                    // Tried again at the next step
                    Logger.Warn("captions were not checked", ex);
                }
            }
        }
        finally
        {
            _polling = false;
        }
    }

    public CaptionJob? JobOf(CaptionVersion version) => CaptionLanguageGroup.JobOf(version, Jobs);

    public bool IsExpanded(string language) => Expanded.Contains(language);

    public void ToggleExpanded(string language) =>
        Expanded = IsExpanded(language) ? Expanded.Where(l => l != language).ToList() : Expanded.Append(language).ToList();

    /// <summary>The new runs are in the list at once, then it is read again.</summary>
    private async Task StartedAsync(IReadOnlyList<CaptionJob> started)
    {
        Jobs = started.Concat(Jobs.Where(j => started.All(s => s.Id != j.Id))).ToList();
        await LoadAsync();
        if (started.Any(j => j.Kind == "translate"))
        {
            Translate.Note = null;
            NoticeKey = "studio.captions.translate.started";
        }
    }

    /// <summary>Runs one action on a version and says why when it is refused.</summary>
    private async Task<bool> RunAsync(string failedKey, Func<StudioVideo, Task> action)
    {
        if (Video is not { } video || Busy) return false;
        ErrorKey = null;
        NoticeKey = null;
        Busy = true;
        try
        {
            await action(video);
            return true;
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            Logger.Warn("a caption action was refused", ex);
            ErrorKey = RefusalKey(ex as StudioApiException, failedKey);
            // Deleted or changed somewhere else: show what is there now
            if (ex is StudioApiException { Status: 404 } or StudioApiException { Code: "draft_conflict" or "version_published" or "version_in_progress" or "version_not_ready" })
            {
                var said = ErrorKey;
                await LoadAsync();
                ErrorKey ??= said;
            }
        }
        finally
        {
            Busy = false;
        }

        return false;
    }

    internal static string RefusalKey(StudioApiException? ex, string otherwise) => ex switch
    {
        { Status: 402 } or { Code: "upgrade_required" } => "studio.captions.noMinutes",
        { Code: "video_not_ready" } => "studio.captions.notReady",
        { Code: "version_not_found" } => "studio.captions.gone",
        { Code: "draft_conflict" } => "studio.captions.changed",
        { Code: "version_published" } => "studio.captions.deletePublished",
        { Code: "job_finishing" } => "studio.captions.finishing",
        { Code: "version_in_progress" or "version_not_ready" } => "studio.captions.versionNotReady",
        { Code: "draft_empty" } => "studio.captions.empty",
        // Only a server without versions refuses these: nothing was lost, and the message says what to do
        { Code: "draft_exists" } => "studio.captions.draftKept",
        { Code: "claim_pending" } => "studio.captions.pending",
        { Code: "replaces_upload" } => "studio.captions.uploadKept",
        _ => otherwise,
    };

    /// <summary>Server transcription in <see cref="Language"/>, using caption minutes. Always a new version.</summary>
    public Task StartServerJobAsync() => TranscribeAsync(Language);

    private async Task TranscribeAsync(string language)
    {
        CaptionJob? started = null;
        if (await RunAsync("studio.captions.jobFailed", async video =>
                started = await CaptionPress.SendAsync(id => _captions.StartJobAsync(video.Id, language, id, ChannelId), Pause)))
        {
            await StartedAsync(new[] { started! });
            NoticeKey = "studio.captions.jobStarted";
        }
    }

    /// <summary>Whether a failed run can be started again from here: its input is on the server.</summary>
    public bool CanRetry(CaptionVersion version) => version.Kind == CaptionKind.Transcribe || (version.Kind == CaptionKind.Translate && RetrySource(version) != null);

    private CaptionVersion? RetrySource(CaptionVersion version) =>
        Translate.Sources.FirstOrDefault(v => v.Id == version.SourceVersionId) ?? Translate.Sources.FirstOrDefault(v => v.IsDraft && v.Language == version.SourceLanguage);

    /// <summary>Starts a failed run again as a new version; the failed one stays in the list until it is deleted.</summary>
    public async Task RetryAsync(CaptionVersion version)
    {
        if (version.Kind == CaptionKind.Transcribe) await TranscribeAsync(version.Language);
        else if (RetrySource(version) is { } source) await Translate.TranslateAsync(source, new[] { version.Language });
    }

    /// <summary>Its last step writes the version, which cannot be stopped.</summary>
    public static bool CanCancel(CaptionJob job) => job.IsActive && job.Status != CaptionJobStatus.Postprocessing;

    public async Task CancelJobAsync(CaptionJob job)
    {
        if (!CanCancel(job)) return;
        if (!await Confirm(job.Kind == "translate" ? "studio.captions.cancelTranslation" : "studio.captions.cancelTranscription", Array.Empty<object>())) return;
        await RunAsync("studio.captions.cancelFailed", async video =>
        {
            var cancelled = await _captions.CancelJobAsync(video.Id, job.Id, ChannelId);
            Jobs = Jobs.Select(j => j.Id == cancelled.Id ? cancelled : j).ToList();
            await LoadAsync();
            NoticeKey = "studio.captions.jobCancelled";
        });
    }

    public Task PublishAsync(CaptionVersion version) => RunAsync("studio.captions.editor.publishFailed", async video =>
    {
        await _captions.PublishVersionAsync(video.Id, version.Id, version.Revision, ChannelId);
        await LoadAsync();
        NoticeKey = "studio.captions.editor.published";
    });

    public Task UnpublishAsync(CaptionVersion version) => RunAsync("studio.captions.unpublishFailed", async video =>
    {
        await _captions.UnpublishVersionAsync(video.Id, version.Id, ChannelId);
        await LoadAsync();
        NoticeKey = "studio.captions.unpublished";
    });

    /// <summary>The one viewers see is unpublished or replaced first.</summary>
    public static bool CanDelete(CaptionVersion version) => version.State != CaptionVersionState.InProgress && (version.IsDraft || !version.Published);

    /// <summary>Deletes one version after asking; every other one stays.</summary>
    public async Task DeleteAsync(CaptionVersion version, Localizer l)
    {
        if (!CanDelete(version)) return;
        if (!await Confirm(version.IsDraft ? "studio.captions.deleteDraft" : "studio.captions.deleteVersion", new object[] { CaptionWords.TitleWithLanguage(l, version) })) return;
        await RunAsync("studio.captions.deleteFailed", async video =>
        {
            await _captions.DeleteVersionAsync(video.Id, version.Id, ChannelId);
            await LoadAsync();
            NoticeKey = "studio.captions.deleted";
        });
    }

    /// <summary>Saves a version as a file where the creator chooses; a place that refuses it is named, with what to do.</summary>
    /// <param name="pick">Asks where; null when the person closed the question.</param>
    public async Task DownloadAsync(CaptionVersion version, CaptionFormat format, Func<Task<string?>> pick)
    {
        if (await FileSave.PickAsync(pick, Refuse) is not { } path) return;
        await RunAsync("studio.captions.downloadFailed", async video =>
        {
            var bytes = await _captions.DownloadVersionAsync(video.Id, version.Id, format, ChannelId);
            var said = await FileSave.RunAsync(() => Task.FromResult<string?>(path), bytes, _ => new("studio.captions.downloaded", false, []));
            if (said is { IsError: true }) Refuse(said);
            else NoticeKey = said?.Key;
        });
    }

    private void Refuse(LiveMessage message)
    {
        _refused = message;
        NoticeKey = null;
        ErrorKey = message.Key;
    }

    /// <summary>What went wrong, in the app's language; null when nothing did.</summary>
    public string? ErrorText(Localizer l) =>
        ErrorKey is not { } key ? null : _refused is { } refused && refused.Key == key ? refused.Text(l) : l[key];

    public void Copied(bool done)
    {
        ErrorKey = done ? null : "studio.live.copyRefused";
        NoticeKey = done ? "studio.captions.idCopied" : null;
    }

    public void RefreshModels()
    {
        if (!OnDeviceAvailable) return;
        try
        {
            Models = Transcriber!.Models();
            Model ??= Models.FirstOrDefault(m => m.Installed)?.Id ?? Models.FirstOrDefault()?.Id;
        }
        catch (Exception ex)
        {
            Logger.Warn("models unavailable", ex);
            ErrorKey = "studio.captions.device.failed";
        }
    }

    /// <summary>
    /// Free transcription on this computer: downloads the model when needed, transcribes <paramref name="mediaPath"/>
    /// (the video's file on this computer) and sends the segments, which become a new version.
    /// </summary>
    public async Task TranscribeOnDeviceAsync(string mediaPath)
    {
        if (Video is not { } video || !OnDeviceAvailable || Model is not { } model || IsBusyOnDevice) return;
        ErrorKey = null;
        NoticeKey = null;
        _unsent = null;
        _onDevice = new CancellationTokenSource();
        var ct = _onDevice.Token;
        var language = Language;
        try
        {
            if (Models.FirstOrDefault(m => m.Id == model) is { Installed: false })
            {
                Stage = OnDeviceStage.Downloading;
                Progress = 0;
                await Transcriber!.DownloadAsync(model, new SyncProgress(p => Progress = p), ct);
                RefreshModels();
            }

            Stage = OnDeviceStage.Transcribing;
            Progress = 0;
            var segments = await Transcriber!.TranscribeAsync(model, mediaPath, language, new SyncProgress(p => Progress = p), ct);
            if (segments.Count == 0)
            {
                Stage = OnDeviceStage.Failed;
                ErrorKey = "studio.captions.device.noSpeech";
                return;
            }

            _unsent = (video.Id, language, new OnDeviceTranscript(segments, model, Guid.NewGuid()));
            await SendTranscriptAsync(ct);
        }
        catch (OperationCanceledException)
        {
            Stage = OnDeviceStage.Idle;
        }
        catch (AuthRequiredException)
        {
            Stage = OnDeviceStage.Failed;
            _shell.ReportAuthRequired();
        }
        catch (Exception ex)
        {
            Logger.Warn("on-device transcription failed", ex);
            Stage = OnDeviceStage.Failed;
            ErrorKey = "studio.captions.device.failed";
        }
        finally
        {
            _onDevice?.Dispose();
            _onDevice = null;
        }
    }

    /// <summary>
    /// Sends the transcript made here. It carries its own id, so sending it again after a failure never makes two versions;
    /// it is kept until the server has it.
    /// </summary>
    private async Task SendTranscriptAsync(CancellationToken ct)
    {
        if (_unsent is not { } unsent) return;
        Stage = OnDeviceStage.Sending;
        try
        {
            await CaptionPress.SendAsync(_ => _captions.SubmitTranscriptAsync(unsent.VideoId, unsent.Language, unsent.Transcript, ChannelId, ct), Pause, unsent.Transcript.RequestId);
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            Logger.Warn("on-device transcript was refused", ex);
            if (ex is StudioApiException { Code: "invalid_transcript" }) _unsent = null;
            Stage = OnDeviceStage.Failed;
            ErrorKey = _unsent == null ? "studio.captions.device.invalid" : RefusalKey(ex as StudioApiException, "studio.captions.device.sendFailed");
            return;
        }

        _unsent = null;
        Stage = OnDeviceStage.Done;
        if (Video?.Id == unsent.VideoId) await LoadAsync();
        NoticeKey = "studio.captions.device.sent";
    }

    public async Task SendAgainAsync()
    {
        if (!CanSendAgain) return;
        ErrorKey = null;
        try
        {
            await SendTranscriptAsync(CancellationToken.None);
        }
        catch (AuthRequiredException)
        {
            Stage = OnDeviceStage.Failed;
            _shell.ReportAuthRequired();
        }
    }

    public void CancelOnDevice() => _onDevice?.Cancel();

    public void DeleteModel(string id)
    {
        if (IsBusyOnDevice) return;
        try
        {
            Transcriber?.DeleteModel(id);
            RefreshModels();
        }
        catch (Exception ex)
        {
            Logger.Warn("model not deleted", ex);
        }
    }

    /// <summary>Asks to confirm, then deletes a downloaded on-device model to free disk space.</summary>
    public async Task DeleteModelAsync(string id)
    {
        if (!OnDeviceAvailable || IsBusyOnDevice) return;
        if (Models.FirstOrDefault(m => m.Id == id) is not { Installed: true }) return;
        if (!await Confirm("studio.captions.device.removeConfirm", new object[] { id })) return;
        if (IsBusyOnDevice) return;
        ErrorKey = null;
        try
        {
            Transcriber!.DeleteModel(id);
            RefreshModels();
            NoticeKey = "studio.captions.device.removed";
        }
        catch (Exception ex)
        {
            Logger.Warn("model not deleted", ex);
            ErrorKey = "studio.captions.device.removeFailed";
        }
    }

    public async Task OpenAsync(CaptionVersion version)
    {
        if (Video is not { } video) return;
        ErrorKey = null;
        try
        {
            var text = await _captions.VersionAsync(video.Id, version.Id, ChannelId);
            Editor = new CueEditorViewModel(_captions, video.Id, ChannelId, text) { Confirm = Confirm };
            Editor.Closed += (_, _) =>
            {
                Editor = null;
                _ = LoadAsync();
            };
            _ = Editor.LoadPassagesAsync();
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
        }
        catch (StudioApiException ex)
        {
            Logger.Warn("caption version did not open", ex);
            ErrorKey = RefusalKey(ex, "studio.captions.failed");
        }
    }

    /// <summary>
    /// The name of a caption's language. The server makes captions in the languages a video can be edited in; a confirmation
    /// about any other says "another language", and a row names its code too (<see cref="LanguageName"/>).
    /// </summary>
    public static string LanguageKey(string language) =>
        EditLanguages.Known(BaseOf(language)) ? EditLanguages.NameKey(BaseOf(language)) : "studio.captions.lang.other";

    public static string LanguageName(Localizer l, string language) =>
        EditLanguages.Known(BaseOf(language)) ? l[LanguageKey(language)] : l.Format("studio.captions.lang.unknown", Localizer.IsolateLtr(language));

    /// <summary>"ar" of "ar-EG".</summary>
    private static string BaseOf(string language) => language.Split('-', '_')[0].ToLowerInvariant();

    private sealed class SyncProgress : IProgress<double>
    {
        private readonly Action<double> _report;

        public SyncProgress(Action<double> report) => _report = report;

        public void Report(double value) => _report(Math.Max(0, Math.Min(1, value)));
    }
}

public enum OnDeviceStage { Idle, Downloading, Transcribing, Sending, Done, Failed }
