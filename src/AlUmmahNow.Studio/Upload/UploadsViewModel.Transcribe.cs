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
/// speech is transcribed on this computer (Core's whisper.cpp) and sent as the language's caption draft. A file with
/// its own caption files keeps them instead. Then, when chosen, the server machine-translates the captions into the
/// other site language as drafts, from the plan's caption minutes. The upload never waits for any of it, and a
/// transcription that fails here is no failure of the upload.
/// </summary>
public sealed partial class UploadsViewModel
{
    /// <summary>The site's languages: a transcript is in one, the translation goes to the other (Tools TranslateStep).</summary>
    public static readonly IReadOnlyList<string> SiteLanguages = new[] { "ar", "en" };

    /// <summary>The Tools importer's default speech model.</summary>
    public const string DefaultSpeechModel = "large-v3-turbo";

    /// <summary>How long a translation waits for its source (the draft the server makes from the transcript).</summary>
    public static readonly TimeSpan TranslateWait = TimeSpan.FromHours(24);

    /// <summary>Answers that mean "not yet": the draft or the video is still being made (Tools TranslateStep).</summary>
    private static readonly HashSet<string> TranslateNotYet = new(StringComparer.Ordinal) { "source_missing", "video_not_ready", "try_again", "queue_unavailable" };

    private readonly ConcurrentDictionary<string, Task> _transcribing = new();
    private readonly ConcurrentDictionary<string, TranscribeStatus> _transcribeStatus = new();

    // A transcript made in this run and not yet taken by the server: sent again, not transcribed again
    private readonly ConcurrentDictionary<string, IReadOnlyList<TranscriptSegment>> _transcripts = new();
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _wakes = new();
    private readonly SemaphoreSlim _transcribeTurns = new(UploadSpeeds.Transcribe);
    private readonly CancellationTokenSource _transcribeStop = new();
    private int _transcribeChanged;

    /// <summary>Speech to text on this computer; null or unavailable hides the option.</summary>
    public IOnDeviceTranscriber? Transcriber { get; set; }

    /// <summary>Where the transcript goes (it becomes the language's caption draft).</summary>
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

    public TranscribeStatus? TranscribeStatusOf(string uploadId) => _transcribeStatus.TryGetValue(uploadId, out var s) ? s : null;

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
        var source = step.TranscribeLanguage ?? SiteLanguages.FirstOrDefault(own.Contains);
        if (source == null) return;
        step.TranslateTo = SiteLanguages.Where(l => l != source && !own.Contains(l)).ToList();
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
        _transcribing.GetOrAdd(uploadId, id =>
        {
            SetTranscribe(id, new TranscribeStatus(TranscribeStage.Waiting, 0));
            return Task.Run(() => TranscribeAsync(steps, step, id, videoId, _transcribeStop.Token));
        });
        return false;
    }

    private async Task TranscribeAsync(FinishSteps steps, FinishStep step, string uploadId, string videoId, CancellationToken ct)
    {
        var giveUp = false;
        var later = false;
        try
        {
            await _transcribeTurns.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                giveUp = await TranscribeNowAsync(step, uploadId, videoId, ct).ConfigureAwait(false);
            }
            finally
            {
                _transcribeTurns.Release();
            }
        }
        catch (OperationCanceledException)
        {
            // The app ends: the step is kept and the transcription starts again at the next start
            _transcribeStatus.TryRemove(uploadId, out _);
            return;
        }
        catch (AuthRequiredException)
        {
            _atTick.Enqueue(_shell.ReportAuthRequired);
            SetTranscribe(uploadId, new TranscribeStatus(TranscribeStage.Waiting, 0));
            later = true;
        }
        catch (Exception ex) when (ex is RateLimitedException or StudioApiException { IsTransient: true } or StudioApiException { Status: 0 or 408 })
        {
            // The server can't take it now: tried again with the step
            Logger.Warn("a transcript could not be sent yet", ex);
            SetTranscribe(uploadId, new TranscribeStatus(TranscribeStage.Waiting, 0));
            later = true;
        }
        catch (Exception ex)
        {
            // Not the upload's failure: the video stays, without a transcript
            Logger.Warn("transcription on this computer failed", ex);
            SetTranscribe(uploadId, new TranscribeStatus(TranscribeStage.Failed, 0));
            _atTick.Enqueue(() => ErrorKey = "studio.upload.transcribe.failed");
            giveUp = true;
        }
        finally
        {
            _transcribing.TryRemove(uploadId, out _);
        }

        if (giveUp)
        {
            _transcripts.TryRemove(uploadId, out _);
            step.TranscribeModel = null;
            if (step.TranslateFrom == null) step.TranslateTo.Clear();
        }

        // Tried again at the step's next poll; otherwise the step goes on now
        if (later) return;
        step.NotBefore = null;
        steps.Save();
        Wake(uploadId);
    }

    /// <summary>True when there is no transcript to send (no speech was heard); exceptions say why it isn't sent.</summary>
    private async Task<bool> TranscribeNowAsync(FinishStep step, string uploadId, string videoId, CancellationToken ct)
    {
        var transcriber = Transcriber!;
        var model = step.TranscribeModel!;
        var language = step.TranscribeLanguage ?? "ar";
        var file = step.TranscribeFile ?? "";
        if (_transcripts.TryGetValue(uploadId, out var made)) return await SendTranscriptAsync(step, uploadId, videoId, language, model, made, ct).ConfigureAwait(false);
        if (!File.Exists(file)) throw new FileNotFoundException("the uploaded file is gone from this computer", file);
        if (transcriber.Models().FirstOrDefault(m => m.Id == model) is { Installed: false })
        {
            SetTranscribe(uploadId, new TranscribeStatus(TranscribeStage.Downloading, 0));
            await transcriber.DownloadAsync(model, new Progress(p => SetTranscribe(uploadId, new TranscribeStatus(TranscribeStage.Downloading, p))), ct).ConfigureAwait(false);
        }

        SetTranscribe(uploadId, new TranscribeStatus(TranscribeStage.Transcribing, 0));
        var segments = await transcriber.TranscribeAsync(model, file, language, new Progress(p => SetTranscribe(uploadId, new TranscribeStatus(TranscribeStage.Transcribing, p))), ct).ConfigureAwait(false);
        if (segments.Count == 0)
        {
            Logger.Info("no speech was heard: no transcript");
            SetTranscribe(uploadId, new TranscribeStatus(TranscribeStage.NoSpeech, 1));
            return true;
        }

        _transcripts[uploadId] = segments;
        return await SendTranscriptAsync(step, uploadId, videoId, language, model, segments, ct).ConfigureAwait(false);
    }

    private async Task<bool> SendTranscriptAsync(FinishStep step, string uploadId, string videoId, string language, string model, IReadOnlyList<TranscriptSegment> segments, CancellationToken ct)
    {
        var stage = TranscribeStage.Sent;
        try
        {
            await CaptionsApi!.SubmitTranscriptAsync(videoId, language, new OnDeviceTranscript(segments, model), step.ChannelId, ct).ConfigureAwait(false);
        }
        catch (StudioApiException ex) when (ex.Code is "draft_exists" or "claim_pending")
        {
            // The video already has a draft in this language: it is kept, and translated from
            Logger.Info("a caption draft was there already: kept");
            stage = TranscribeStage.Kept;
        }

        step.TranscribeModel = null;
        if (step.TranslateTo.Count > 0)
        {
            step.TranslateFrom = language;
            step.TranslateSince = null;
        }

        _transcripts.TryRemove(uploadId, out _);
        SetTranscribe(uploadId, new TranscribeStatus(stage, 1));
        return false;
    }

    /// <summary>
    /// Asks the server to translate the video's captions (machine-translated drafts, from the plan's caption minutes).
    /// False while the source isn't there yet (the draft is still being made): the step waits and asks again.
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

        try
        {
            await api.TranslateCaptionsAsync(step.ChannelId, videoId, source, step.TranslateTo, false).ConfigureAwait(false);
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
        step.TranslateFrom = null;
        step.TranslateSince = step.NotBefore = null;
        steps.Save();
        return true;
    }

    private void SetTranscribe(string uploadId, TranscribeStatus status)
    {
        _transcribeStatus[uploadId] = status;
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
    internal Task WhenTranscribedAsync() => Task.WhenAll(_transcribing.Values.ToList());

    private sealed class Progress : IProgress<double>
    {
        private readonly Action<double> _report;

        public Progress(Action<double> report) => _report = report;

        public void Report(double value) => _report(value);
    }
}
