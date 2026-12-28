using System.Collections.Concurrent;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.Upload;

/// <summary>Where a video's transcription on this computer stands (its queue row).</summary>
public enum TranscribeStage { Waiting, Downloading, Transcribing, Sent, Kept, NoSpeech, Failed }

public sealed record TranscribeStatus(TranscribeStage Stage, double Fraction)
{
    public long Percent => (long)Math.Round(Math.Clamp(Fraction, 0, 1) * 100);

    /// <summary>The i18n key of the queue row's line; running stages take <see cref="Percent"/>.</summary>
    public string LabelKey => "studio.upload.transcribe.stage." + Stage.ToString().ToLowerInvariant();
}

/// <summary>
/// The Tools importer's transcription step on the Upload page (wiki TOOLS-ADMIN TA-13): after a video is uploaded, its
/// speech is transcribed on this computer (Core's whisper.cpp) and sent as a new caption version in that language. A file with
/// its own caption files keeps them instead. Then, when chosen, the server machine-translates the captions into the
/// other site language, from the plan's caption minutes. The upload never waits for any of it, and a
/// transcription that fails here is no failure of the upload.
/// </summary>
public sealed partial class UploadsViewModel
{
    /// <summary>The site's languages: a transcript is in one, the translation goes to the other (Tools TranslateStep).</summary>
    public static readonly IReadOnlyList<string> SiteLanguages = new[] { "ar", "en" };

    /// <summary>The Tools importer's default speech model.</summary>
    public const string DefaultSpeechModel = "large-v3-turbo";

    /// <summary>How long a translation waits for its source (the version the server makes from the transcript).</summary>
    public static readonly TimeSpan TranslateWait = TimeSpan.FromHours(24);

    /// <summary>Answers that mean "not yet": the captions or the video are still being made (Tools TranslateStep).</summary>
    private static readonly HashSet<string> TranslateNotYet = new(StringComparer.Ordinal) { "source_missing", "version_not_found", "version_not_ready", "version_in_progress", "video_not_ready", "try_again", "queue_unavailable" };

    private readonly Dictionary<string, Task> _transcribing = new();

    // Workers keep their own row reference. Removing the row detaches both its progress and its retry cache.
    private sealed class TranscriptionRow
    {
        public volatile TranscribeStatus Status = new(TranscribeStage.Waiting, 0);
        public volatile IReadOnlyList<TranscriptSegment>? Segments;
    }

    private readonly ConcurrentDictionary<string, TranscriptionRow> _transcriptionRows = new();
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _wakes = new();
    private readonly SemaphoreSlim _transcribeTurns = new(UploadSpeeds.Transcribe);
    private readonly CancellationTokenSource _transcribeStop = new();
    private int _transcribeChanged;

    /// <summary>Speech to text on this computer; null or unavailable hides the option.</summary>
    public IOnDeviceTranscriber? Transcriber { get; set; }

    /// <summary>Where the transcript goes (it becomes a caption version).</summary>
    public ICaptionsApi? CaptionsApi { get; set; }

    public bool TranscribeAvailable => Transcriber?.IsAvailable == true && CaptionsApi != null;

    /// <summary>Transcribe each video of the batch on this computer once it is uploaded.</summary>
    [ObservableProperty] private bool _transcribeOnDevice;

    /// <summary>The speech model the batch is transcribed with.</summary>
    [ObservableProperty] private string? _transcribeModel;

    /// <summary>The language spoken in the batch's videos: Arabic or English.</summary>
    [ObservableProperty] private string _transcribeLanguage = "ar";

    /// <summary>Have the server translate the captions into the other site language (uses caption minutes).</summary>
    [ObservableProperty] private bool _translateCaptions;

    /// <summary>Changes whenever a video's transcription moves on (its queue row).</summary>
    [ObservableProperty] private int _transcribeVersion;

    /// <summary>The speech models, downloaded ones first.</summary>
    public IReadOnlyList<TranscriptionModel> TranscribeModels()
    {
        if (Transcriber is not { IsAvailable: true } transcriber) return Array.Empty<TranscriptionModel>();
        try
        {
            return transcriber.Models().OrderByDescending(m => m.Installed).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or StudioApiException)
        {
            Logger.Warn("the speech models could not be listed", ex);
            return Array.Empty<TranscriptionModel>();
        }
    }

    /// <summary>A downloaded model first; else the Tools importer's default; else the first there is.</summary>
    public string? DefaultTranscribeModel()
    {
        var models = TranscribeModels();
        return models.FirstOrDefault(m => m.Installed)?.Id ?? models.FirstOrDefault(m => m.Id == DefaultSpeechModel)?.Id ?? models.FirstOrDefault()?.Id;
    }

    public TranscribeStatus? TranscribeStatusOf(string uploadId) => _transcriptionRows.GetValueOrDefault(uploadId)?.Status;

    internal bool HasCachedTranscript(string uploadId) => _transcriptionRows.GetValueOrDefault(uploadId)?.Segments != null;

    partial void OnTranscribeOnDeviceChanged(bool value)
    {
        if (value && TranscribeModel == null) TranscribeModel = DefaultTranscribeModel();
    }

    /// <summary>The batch's transcription and translation for one file, on its finish step.</summary>
    private void AddTranscribeParts(FinishStep step, PlannedUpload plan)
    {
        var own = step.Captions.Select(c => c.Language).ToHashSet(StringComparer.Ordinal);
        // A file with its own captions keeps them instead of a transcript (Tools TranscribeStep)
        if (TranscribeOnDevice && TranscribeAvailable && TranscribeModel is { } model && own.Count == 0)
        {
            step.TranscribeModel = model;
            step.TranscribeLanguage = SiteLanguages.Contains(TranscribeLanguage) ? TranscribeLanguage : "ar";
            step.TranscribeFile = plan.FilePath;
        }

        if (!TranslateCaptions) return;
        var source = step.TranscribeLanguage ?? ImportMetadata.TranslationSource(own, SiteLanguages);
        if (source == null) return;
        var present = own.Select(ImportMetadata.BaseLanguage).ToHashSet();
        step.TranslateTo = SiteLanguages.Where(l => l != ImportMetadata.BaseLanguage(source) && !present.Contains(l)).ToList();
        // From the file's own captions: they are the source once sent; from a transcript: once it is sent
        if (step.TranscribeModel == null && step.TranslateTo.Count > 0) step.TranslateFrom = source;
    }

    private static bool HasTranscribeParts(FinishStep step) => step.TranscribeModel != null || step.TranslateTo.Count > 0;

    /// <summary>
    /// The transcription of a finished upload: started in the background (one at a time) if it isn't running. False while
    /// it runs: the step waits, and is woken when it ends.
    /// </summary>
    private bool TranscriptionDone(FinishSteps steps, FinishStep step, string uploadId, string videoId)
    {
        if (step.TranscribeModel == null) return true;
        if (Transcriber is not { IsAvailable: true } || CaptionsApi == null)
        {
            // This build or start of the app has no transcription: the upload is done without it
            Logger.Info("transcription left out: not available here");
            step.TranscribeModel = null;
            step.TranslateTo.Clear();
            steps.Save();
            return true;
        }

        step.NotBefore = _now() + ProcessingPoll;
        steps.Save();
        if (_transcribeStop.IsCancellationRequested) return false;
        lock (_transcribing)
        {
            if (steps.Get(uploadId) != step || _transcribing.ContainsKey(uploadId)) return false;
            var row = _transcriptionRows.GetOrAdd(uploadId, _ => new TranscriptionRow());
            SetTranscribe(row, new TranscribeStatus(TranscribeStage.Waiting, 0));
            _transcribing[uploadId] = Task.Run(async () =>
            {
                try
                {
                    await TranscribeAsync(steps, step, row, uploadId, videoId, _transcribeStop.Token).ConfigureAwait(false);
                }
                finally
                {
                    lock (_transcribing) _transcribing.Remove(uploadId);
                }
            });
        }
        return false;
    }

    private async Task TranscribeAsync(FinishSteps steps, FinishStep step, TranscriptionRow row, string uploadId, string videoId, CancellationToken ct)
    {
        var giveUp = false;
        var later = false;
        try
        {
            await _transcribeTurns.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                giveUp = await TranscribeNowAsync(steps, step, row, videoId, ct).ConfigureAwait(false);
            }
            finally
            {
                _transcribeTurns.Release();
            }
        }
        catch (OperationCanceledException)
        {
            // The app ends: the step is kept and the transcription starts again at the next start
            _transcriptionRows.TryRemove(new KeyValuePair<string, TranscriptionRow>(uploadId, row));
            return;
        }
        catch (AuthRequiredException)
        {
            _atTick.Enqueue(_shell.ReportAuthRequired);
            SetTranscribe(row, new TranscribeStatus(TranscribeStage.Waiting, 0));
            later = true;
        }
        catch (Exception ex) when (ex is RateLimitedException or StudioApiException { IsTransient: true } or StudioApiException { Status: 0 or 408 })
        {
            // The server can't take it now: tried again with the step
            Logger.Warn("a transcript could not be sent yet", ex);
            SetTranscribe(row, new TranscribeStatus(TranscribeStage.Waiting, 0));
            later = true;
        }
        catch (Exception ex)
        {
            // Not the upload's failure: the video stays, without a transcript
            Logger.Warn("transcription on this computer failed", ex);
            SetTranscribe(row, new TranscribeStatus(TranscribeStage.Failed, 0));
            _atTick.Enqueue(() => ErrorKey = "studio.upload.transcribe.failed");
            giveUp = true;
        }

        if (giveUp)
        {
            row.Segments = null;
            step.TranscribeModel = null;
            if (step.TranslateFrom == null) step.TranslateTo.Clear();
        }

        // Tried again at the step's next poll; otherwise the step goes on now
        if (later) return;
        step.NotBefore = null;
        steps.Save();
        lock (_transcribing)
        {
            if (steps.Get(uploadId) == step) Wake(uploadId);
        }
    }

    /// <summary>True when there is no transcript to send (no speech was heard); exceptions say why it isn't sent.</summary>
    private async Task<bool> TranscribeNowAsync(FinishSteps steps, FinishStep step, TranscriptionRow row, string videoId, CancellationToken ct)
    {
        var transcriber = Transcriber!;
        var model = step.TranscribeModel!;
        var language = step.TranscribeLanguage ?? "ar";
        var file = step.TranscribeFile ?? "";
        if (row.Segments is { } made) return await SendTranscriptAsync(steps, step, row, videoId, language, model, made, ct).ConfigureAwait(false);
        if (!File.Exists(file)) throw new FileNotFoundException("the uploaded file is gone from this computer", file);
        if (transcriber.Models().FirstOrDefault(m => m.Id == model) is { Installed: false })
        {
            SetTranscribe(row, new TranscribeStatus(TranscribeStage.Downloading, 0));
            await transcriber.DownloadAsync(model, new Progress(p => SetTranscribe(row, new TranscribeStatus(TranscribeStage.Downloading, p))), ct).ConfigureAwait(false);
        }

        SetTranscribe(row, new TranscribeStatus(TranscribeStage.Transcribing, 0));
        var segments = await transcriber.TranscribeAsync(model, file, language, new Progress(p => SetTranscribe(row, new TranscribeStatus(TranscribeStage.Transcribing, p))), ct).ConfigureAwait(false);
        if (segments.Count == 0)
        {
            Logger.Info("no speech was heard: no transcript");
            SetTranscribe(row, new TranscribeStatus(TranscribeStage.NoSpeech, 1));
            return true;
        }

        row.Segments = segments;
        return await SendTranscriptAsync(steps, step, row, videoId, language, model, segments, ct).ConfigureAwait(false);
    }

    private async Task<bool> SendTranscriptAsync(FinishSteps steps, FinishStep step, TranscriptionRow row, string videoId, string language, string model, IReadOnlyList<TranscriptSegment> segments, CancellationToken ct)
    {
        var stage = TranscribeStage.Sent;
        if (step.TranscriptRequest == null)
        {
            step.TranscriptRequest = Guid.NewGuid();
            steps.Save();
        }

        string? version = null;
        try
        {
            var receipt = await CaptionsApi!.SubmitTranscriptAsync(videoId, language, new OnDeviceTranscript(segments, model, step.TranscriptRequest.Value), step.ChannelId, ct).ConfigureAwait(false);
            version = receipt.VersionId;
        }
        catch (StudioApiException ex) when (ex.Code is "draft_exists" or "claim_pending")
        {
            // Only a server without versions: its one draft in this language is kept, and translated from
            Logger.Info("a caption draft was there already: kept");
            stage = TranscribeStage.Kept;
        }

        step.TranscribeModel = null;
        if (step.TranslateTo.Count > 0)
        {
            step.TranslateFrom = language;
            step.TranslateVersion = version;
            step.TranslateSince = null;
        }

        row.Segments = null;
        SetTranscribe(row, new TranscribeStatus(stage, 1));
        return false;
    }

    /// <summary>
    /// Asks the server to translate the video's captions (a new version in each language, from the plan's caption minutes).
    /// False while the source isn't there yet (the version is still being made): the step waits and asks again.
    /// </summary>
    private async Task<bool> SendTranslationAsync(FinishSteps steps, FinishStep step, string videoId)
    {
        if (step.TranslateTo.Count == 0) return true;
        if (step.TranslateFrom is not { } source || Thumbnails is not { } api)
        {
            step.TranslateTo.Clear();
            steps.Save();
            return true;
        }

        if (step.TranslateRequest == null)
        {
            step.TranslateRequest = Guid.NewGuid();
            steps.Save();
        }

        try
        {
            await api.TranslateCaptionsAsync(step.ChannelId, videoId, source, step.TranslateVersion, step.TranslateTo, step.TranslateRequest.Value).ConfigureAwait(false);
            Logger.Info("caption translation requested");
        }
        catch (StudioApiException ex) when (ex.Status == 402)
        {
            // Out of caption minutes for this plan: said, and the video stays as it is
            _atTick.Enqueue(() => ErrorKey = "studio.upload.translate.noMinutes");
        }
        catch (StudioApiException ex) when (ex.Code == "draft_exists")
        {
            Logger.Info("a translation draft was there already: kept");
        }
        catch (StudioApiException ex) when (ex.Code != null && TranslateNotYet.Contains(ex.Code))
        {
            var now = _now();
            step.TranslateSince ??= now;
            if (now - step.TranslateSince.Value < TranslateWait)
            {
                step.NotBefore = now + ProcessingPoll;
                steps.Save();
                return false;
            }

            Logger.Warn("caption translation given up: its source never came", ex);
            _atTick.Enqueue(() => ErrorKey = "studio.upload.translate.failed");
        }
        catch (StudioApiException ex) when (ex.Status is 400 or 403 or 409 or 422)
        {
            Logger.Warn("caption translation refused", ex);
            var key = ex.Code switch
            {
                "language_cap" or "language_not_offered" => "studio.upload.translate.notOffered",
                _ => "studio.upload.translate.failed",
            };
            _atTick.Enqueue(() => ErrorKey = key);
        }

        step.TranslateTo.Clear();
        step.TranslateFrom = step.TranslateVersion = null;
        step.TranslateRequest = null;
        step.TranslateSince = step.NotBefore = null;
        steps.Save();
        return true;
    }

    private void SetTranscribe(TranscriptionRow row, TranscribeStatus status)
    {
        row.Status = status;
        Interlocked.Exchange(ref _transcribeChanged, 1);
        Interlocked.Exchange(ref _dirty, 1);
    }

    /// <summary>Raises <see cref="TranscribeVersion"/> on the UI thread when a transcription moved on.</summary>
    private void TranscribeTick()
    {
        if (Interlocked.Exchange(ref _transcribeChanged, 0) == 1) TranscribeVersion++;
    }

    /// <summary>A step waiting for its transcription is tried again now, not at its next poll.</summary>
    private void Wake(string uploadId)
    {
        if (_wakes.TryRemove(uploadId, out var wake)) wake.Cancel();
        // Its pause is not set yet (the transcription ended first): it is not taken
        else _wokenEarly[uploadId] = true;
    }

    private readonly ConcurrentDictionary<string, bool> _wokenEarly = new();

    internal Func<TimeSpan, CancellationToken, Task> FinishPause { get; set; } = Task.Delay;

    /// <summary>The pause before a step is tried again; <see cref="Wake"/> ends it early.</summary>
    private Task PauseFor(string uploadId, TimeSpan pause)
    {
        if (_wokenEarly.TryRemove(uploadId, out _)) return Task.CompletedTask;
        var wake = new CancellationTokenSource();
        _wakes[uploadId] = wake;
        // Woken between the check and now
        if (_wokenEarly.TryRemove(uploadId, out _)) wake.Cancel();
        return FinishPause(pause, wake.Token).ContinueWith(_ =>
        {
            _wakes.TryRemove(new KeyValuePair<string, CancellationTokenSource>(uploadId, wake));
            wake.Dispose();
        }, TaskScheduler.Default);
    }

    /// <summary>The transcriptions running now (tests, and the app's end).</summary>
    internal Task WhenTranscribedAsync()
    {
        lock (_transcribing) return Task.WhenAll(_transcribing.Values);
    }

    private sealed class Progress : IProgress<double>
    {
        private readonly Action<double> _report;

        public Progress(Action<double> report) => _report = report;

        public void Report(double value) => _report(value);
    }
}
