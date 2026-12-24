using System.Text;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Upload;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.Videos;

/// <summary>The languages captions files, translations and audio tracks can be in (web's SUPPORTED_LANGUAGES).</summary>
public static class EditLanguages
{
    public static readonly IReadOnlyList<string> Codes = new[] { "ar", "en", "ur", "fr", "id", "tr", "ms", "bn", "de", "es" };

    /// <summary>A language's name in the page's language.</summary>
    public static string NameKey(string code) => "studio.edit.lang." + code;

    public static bool Known(string code) => Codes.Contains(code);

    /// <summary>Each language's own name: a new audio track's default name in the player.</summary>
    public static string NativeName(string code) => code switch
    {
        "ar" => "العربية",
        "en" => "English",
        "ur" => "اردو",
        "fr" => "Français",
        "id" => "Bahasa Indonesia",
        "tr" => "Türkçe",
        "ms" => "Bahasa Melayu",
        "bn" => "বাংলা",
        "de" => "Deutsch",
        "es" => "Español",
        _ => code,
    };

    private static readonly Dictionary<string, string> Iso6392 = new()
    {
        ["ara"] = "ar", ["eng"] = "en", ["urd"] = "ur", ["fra"] = "fr", ["fre"] = "fr", ["ind"] = "id", ["tur"] = "tr",
        ["msa"] = "ms", ["may"] = "ms", ["ben"] = "bn", ["deu"] = "de", ["ger"] = "de", ["spa"] = "es",
    };

    /// <summary>A stream's language tag ("ara", "en-US") as one of the codes, or null.</summary>
    public static string? FromTag(string? tag)
    {
        if (string.IsNullOrEmpty(tag)) return null;
        var t = tag.ToLowerInvariant().Split('-', '_')[0];
        return Known(t) ? t : Iso6392.TryGetValue(t, out var code) ? code : null;
    }
}

/// <summary>The editor's "Schedule Publication" (web ScheduleSection): set, change or cancel the time, or publish now.</summary>
public sealed partial class VideoScheduleViewModel : ObservableObject
{
    private readonly VideoEditContext _ctx;
    private readonly Func<bool> _isPublic;

    [ObservableProperty] private bool _isScheduled;

    /// <summary>"" without a schedule; else scheduled, publishing, published, failed or cancelled.</summary>
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private DateTimeOffset? _at;
    [ObservableProperty] private string _timeZone = Formats.LocalTimeZone();
    [ObservableProperty] private bool _notifyOnPublish = true;
    [ObservableProperty] private bool _busy;
    [ObservableProperty] private EditNote? _note;
    [ObservableProperty] private bool _termsRequired;

    public VideoScheduleViewModel(VideoEditContext context, Func<bool> isPublic)
    {
        _ctx = context;
        _isPublic = isPublic;
    }

    public bool IsPublic => _isPublic();

    /// <summary>Public and not scheduled: a note says how to schedule instead of the form.</summary>
    public bool ShowPublicNote => IsPublic && !IsScheduled;

    public bool Locked => Status == "published";

    public bool CanSubmit => !Locked && !Busy && At != null;

    public bool CanPublishNow => !Locked && ((IsScheduled && Status == "scheduled") || (!IsPublic && !IsScheduled));

    public bool CanCancel => !Locked && IsScheduled && Status == "scheduled";

    public string? StatusKey => Status switch
    {
        "" => null,
        "scheduled" => "studio.edit.schedule.statusScheduled",
        "publishing" => "studio.edit.schedule.statusPublishing",
        "published" => "studio.edit.schedule.statusPublished",
        "failed" => "studio.edit.schedule.statusFailed",
        "cancelled" => "studio.edit.schedule.statusCancelled",
        _ => null,
    };

    /// <summary>A cancelled or published schedule keeps its date on the video; only a pending one counts.</summary>
    internal void Start(VideoEditData data)
    {
        if (data.ScheduledPublishDate is DateTimeOffset at && (data.ScheduledPublishStatus is null or "" or "scheduled" or "publishing"))
        {
            At = at;
            IsScheduled = true;
            Status = data.ScheduledPublishStatus ?? "";
        }
    }

    internal void PublicChanged() => Changed();

    partial void OnIsScheduledChanged(bool value) => Changed();

    partial void OnStatusChanged(string value) => Changed();

    partial void OnAtChanged(DateTimeOffset? value) => Changed();

    partial void OnBusyChanged(bool value) => Changed();

    private void Changed()
    {
        OnPropertyChanged(nameof(IsPublic));
        OnPropertyChanged(nameof(ShowPublicNote));
        OnPropertyChanged(nameof(Locked));
        OnPropertyChanged(nameof(CanSubmit));
        OnPropertyChanged(nameof(CanPublishNow));
        OnPropertyChanged(nameof(CanCancel));
        OnPropertyChanged(nameof(StatusKey));
    }

    public async Task LoadAsync()
    {
        if (IsPublic) return;
        if (await _ctx.Api.ScheduleAsync(_ctx.ChannelId, _ctx.VideoId, _ctx.Closing.Token) is { } schedule)
        {
            At = schedule.At;
            if (schedule.TimeZone.Length > 0) TimeZone = schedule.TimeZone;
            Status = schedule.Status;
            IsScheduled = true;
        }
    }

    public async Task ScheduleAsync()
    {
        TermsRequired = false;
        if (At is not DateTimeOffset at)
        {
            Note = EditNote.Fail("studio.edit.schedule.selectDateAndTime");
            return;
        }

        if (at <= _ctx.Now())
        {
            Note = EditNote.Fail("studio.edit.schedule.mustBeInFuture");
            return;
        }

        Busy = true;
        Note = null;
        try
        {
            var saved = await _ctx.Api.ScheduleVideoAsync(_ctx.ChannelId, _ctx.VideoId, at, TimeZone, NotifyOnPublish, IsScheduled && Status.Length > 0);
            Note = EditNote.Ok("studio.edit.schedule.success");
            Status = saved.Status.Length > 0 ? saved.Status : "scheduled";
            IsScheduled = true;
        }
        catch (Exception ex) when (_ctx.Expired(ex))
        {
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            Fail(ex, "studio.edit.schedule.failed");
        }
        finally
        {
            Busy = false;
        }
    }

    public async Task CancelAsync()
    {
        TermsRequired = false;
        var yes = await _ctx.AskAsync(new ConfirmRequest("studio.edit.schedule.cancelTitle", EditText.Of("studio.edit.schedule.cancelBody"),
            "studio.edit.schedule.cancel", "studio.edit.cancel", true));
        if (!yes) return;
        Busy = true;
        Note = null;
        try
        {
            await _ctx.Api.CancelScheduleAsync(_ctx.ChannelId, _ctx.VideoId);
            Note = EditNote.Ok("studio.edit.schedule.cancelled");
            IsScheduled = false;
            At = null;
            Status = "";
        }
        catch (Exception ex) when (_ctx.Expired(ex))
        {
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            Fail(ex, "studio.edit.schedule.cancelFailed");
        }
        finally
        {
            Busy = false;
        }
    }

    public async Task PublishNowAsync()
    {
        TermsRequired = false;
        Busy = true;
        Note = null;
        try
        {
            await _ctx.Api.PublishNowAsync(_ctx.ChannelId, _ctx.VideoId);
            Note = EditNote.Ok("studio.edit.schedule.published");
            IsScheduled = false;
            Status = "published";
        }
        catch (Exception ex) when (_ctx.Expired(ex))
        {
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            Fail(ex, "studio.edit.schedule.publishFailed");
        }
        finally
        {
            Busy = false;
        }
    }

    private void Fail(Exception ex, string key)
    {
        VideoEditContext.Logger.Warn(key, ex);
        if (ex is StudioApiException { Code: "terms_required" })
        {
            TermsRequired = true;
            Note = EditNote.Fail("studio.terms.required");
        }
        else
        {
            Note = EditNote.Fail(key);
        }
    }
}

/// <summary>
/// The editor's captions (web SubtitleUploadSection): a language can have two published tracks, the creator's own file
/// and a machine one (a transcription or translation), each with its origin, made the default or deleted on its own;
/// imports that differ from the creator's own track wait for their decision. Upload one file per language.
/// </summary>
public sealed partial class SubtitlesViewModel : ObservableObject
{
    public const int MaxFileBytes = CaptionText.MaxBytes;

    private readonly VideoEditContext _ctx;

    [ObservableProperty] private IReadOnlyList<SubtitleTrackInfo> _tracks = Array.Empty<SubtitleTrackInfo>();
    [ObservableProperty] private IReadOnlyList<PendingSubtitleInfo> _pending = Array.Empty<PendingSubtitleInfo>();
    [ObservableProperty] private bool _loading = true;

    /// <summary>"default-ar-creator", "delete-en-machine", "use-ar", "keep-ar"… while it runs.</summary>
    [ObservableProperty] private string? _busy;
    [ObservableProperty] private EditNote? _note;

    public SubtitlesViewModel(VideoEditContext context)
    {
        _ctx = context;
        Translate = new CaptionTranslateViewModel(context);
    }

    public CaptionTranslateViewModel Translate { get; }

    public bool CanAdd => !Loading;

    /// <summary>
    /// The languages a new file can be in: those without the creator's own file. A machine track leaves room for one when
    /// the server keeps the two side by side; an older server's upload would replace it, so its language stays taken.
    /// </summary>
    public IReadOnlyList<string> AvailableLanguages => EditLanguages.Codes.Where(c => !Taken(c)).ToList();

    private bool Taken(string language) =>
        Tracks.Any(t => ImportMetadata.LanguageCode(t.Language) == language && (t.Source == SubtitleSource.Creator || !t.KeptBeside));

    /// <summary>The language has the creator's own track and a machine one.</summary>
    public bool HasBoth(string language) => Tracks.Count(t => t.Language == language) > 1;

    /// <summary>The track's origin: "Uploaded", "Auto-translated", "Auto-generated, edited"… (web Studio's badge).</summary>
    public static string OriginKey(SubtitleTrackInfo track) => track.Note switch
    {
        SubtitleNote.AutoTranslated => track.Edited ? "studio.edit.subtitles.origin.autoTranslatedEdited" : "studio.edit.subtitles.origin.autoTranslated",
        SubtitleNote.AutoGenerated => track.Edited ? "studio.edit.subtitles.origin.autoGeneratedEdited" : "studio.edit.subtitles.origin.autoGenerated",
        _ => "studio.edit.subtitles.origin.uploaded",
    };

    /// <summary>Under the creator's own track while the language has both: which one search and downloads use.</summary>
    public EditText? BothHint(SubtitleTrackInfo track) =>
        track.Source == SubtitleSource.Creator && HasBoth(track.Language) ? EditText.Of("studio.edit.subtitles.both", LanguageArg(track.Language)) : null;

    /// <summary>An import's line count ("42 lines"); the page joins it to the date it came in.</summary>
    public static EditText PendingLines(PendingSubtitleInfo pending) => EditText.Plural("studio.edit.subtitles.pending.lines", pending.Cues);

    /// <summary>A key for <see cref="Busy"/> that names one track.</summary>
    public static string TrackId(SubtitleTrackInfo track) => track.Language + "-" + (track.Source == SubtitleSource.Creator ? "creator" : "machine");

    /// <summary>A language's name in the page's language, or its tag when the editor does not know it.</summary>
    private static object LanguageArg(string language) => EditLanguages.Known(language) ? new LabelArg(EditLanguages.NameKey(language)) : language;

    partial void OnTracksChanged(IReadOnlyList<SubtitleTrackInfo> value) => Changed();

    partial void OnLoadingChanged(bool value) => Changed();

    private void Changed()
    {
        OnPropertyChanged(nameof(CanAdd));
        OnPropertyChanged(nameof(AvailableLanguages));
    }

    public async Task LoadAsync()
    {
        try
        {
            Show(await _ctx.Api.SubtitlesAsync(_ctx.ChannelId, _ctx.VideoId, _ctx.Closing.Token));
        }
        finally
        {
            Loading = false;
        }

        await Translate.LoadAsync();
    }

    private void Show(SubtitleList list)
    {
        Pending = list.Pending;
        Tracks = list.Tracks;
    }

    /// <summary>
    /// The API decides what a change does to the other tracks (which one takes the default, their order), so the list is
    /// read again after one. False when that read failed: the caller shows its own result instead.
    /// </summary>
    private async Task<bool> ReloadAsync()
    {
        try
        {
            Show(await _ctx.Api.SubtitlesAsync(_ctx.ChannelId, _ctx.VideoId, _ctx.Closing.Token));
            return true;
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            VideoEditContext.Logger.Warn("captions list did not reload", ex);
            return false;
        }
    }

    public static bool IsCaptionFile(string fileName) =>
        new[] { ".srt", ".vtt", ".sbv" }.Contains(Path.GetExtension(fileName).ToLowerInvariant());

    /// <summary>The upload dialog's Upload; null when done, else what to show in the dialog.</summary>
    public async Task<EditText?> UploadAsync(string? language, bool isDefault, string? fileName, byte[]? bytes)
    {
        language = ImportMetadata.LanguageCode(language);
        if (language is null || Taken(language) || fileName == null || bytes == null) return EditText.Of("studio.edit.subtitles.completeAllFields");
        if (!IsCaptionFile(fileName)) return EditText.Of("studio.edit.subtitles.notCaptionFile");
        try
        {
            bytes = Encoding.UTF8.GetBytes(CaptionText.Decode(bytes));
        }
        catch (FormatException)
        {
            return EditText.Of("studio.edit.subtitles.encodingOrSize");
        }
        Busy = "upload";
        try
        {
            await _ctx.Api.UploadSubtitleAsync(_ctx.ChannelId, _ctx.VideoId, language, isDefault, Path.GetFileName(fileName), bytes);
            Note = EditNote.Ok("studio.edit.subtitles.uploadSuccess");
            Show(await _ctx.Api.SubtitlesAsync(_ctx.ChannelId, _ctx.VideoId));
            return null;
        }
        catch (Exception ex) when (_ctx.Expired(ex))
        {
            return null;
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            VideoEditContext.Logger.Warn("captions upload failed", ex);
            return EditText.Of(ex is StudioApiException { Status: not null } ? "studio.edit.subtitles.uploadFailed" : "studio.edit.subtitles.uploadError");
        }
        finally
        {
            Busy = null;
        }
    }

    /// <summary>Makes this track the video's default captions (the other track of its language stays).</summary>
    public async Task SetDefaultAsync(SubtitleTrackInfo track)
    {
        if (Busy != null) return;
        Busy = "default-" + TrackId(track);
        Note = null;
        try
        {
            await _ctx.Api.SetDefaultSubtitleAsync(_ctx.ChannelId, _ctx.VideoId, track.Language, track.Source);
            if (!await ReloadAsync())
            {
                Tracks = Tracks.Select(t => Copy(t, isDefault: t.Language == track.Language && t.Source == track.Source)).ToList();
            }
        }
        catch (Exception ex) when (_ctx.Expired(ex))
        {
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            VideoEditContext.Logger.Warn("captions default failed", ex);
            Note = EditNote.Fail("studio.edit.subtitles.actionFailed");
        }
        finally
        {
            Busy = null;
        }
    }

    /// <summary>Deletes this track only; while its language has two, the question says the other one stays.</summary>
    public async Task DeleteAsync(SubtitleTrackInfo track)
    {
        if (Busy != null) return;
        var body = HasBoth(track.Language)
            ? EditText.Of("studio.edit.subtitles.deleteOne", LanguageArg(track.Language))
            : EditText.Of("studio.edit.subtitles.confirmDeleteBody");
        var yes = await _ctx.AskAsync(new ConfirmRequest("studio.edit.subtitles.confirmDelete", body, "studio.edit.subtitles.delete", "studio.edit.cancel", true));
        if (!yes) return;
        Busy = "delete-" + TrackId(track);
        Note = null;
        try
        {
            await _ctx.Api.DeleteSubtitleAsync(_ctx.ChannelId, _ctx.VideoId, track.Language, track.Source);
            if (!await ReloadAsync())
            {
                // The language's other track takes the default over (shared-types withoutSubtitleTrack)
                var rest = Tracks.Where(t => !(t.Language == track.Language && t.Source == track.Source)).ToList();
                Tracks = track.IsDefault ? rest.Select(t => t.Language == track.Language ? Copy(t, isDefault: true) : t).ToList() : rest;
            }
        }
        catch (Exception ex) when (_ctx.Expired(ex))
        {
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            VideoEditContext.Logger.Warn("captions delete failed", ex);
            Note = EditNote.Fail("studio.edit.subtitles.actionFailed");
            // 409 subtitle_track_required: the language gained a second track since the list was read
            if (ex is StudioApiException { Status: 409 }) await ReloadAsync();
        }
        finally
        {
            Busy = null;
        }
    }

    /// <summary>
    /// An import waiting for a decision: use it as the creator's track of its language (replacing theirs), or keep the
    /// current one and discard it. Either way one version is deleted, so it asks first.
    /// </summary>
    public async Task DecideAsync(PendingSubtitleInfo pending, bool use)
    {
        if (Busy != null) return;
        var language = LanguageArg(pending.Language);
        var yes = await _ctx.AskAsync(new ConfirmRequest(
            EditText.Of(use ? "studio.edit.subtitles.pending.useTitle" : "studio.edit.subtitles.pending.keepTitle", language),
            EditText.Of(use ? "studio.edit.subtitles.pending.useBody" : "studio.edit.subtitles.pending.keepBody", language),
            use ? "studio.edit.subtitles.pending.use" : "studio.edit.subtitles.pending.keep", "studio.edit.cancel", true));
        if (!yes) return;
        Busy = (use ? "use-" : "keep-") + pending.Language;
        Note = null;
        try
        {
            try
            {
                await _ctx.Api.DecidePendingSubtitleAsync(_ctx.ChannelId, _ctx.VideoId, pending.Language, use);
            }
            catch (StudioApiException ex) when (ex.Status == 404)
            {
                // Decided elsewhere (another window or a team member): the list read again shows that
            }

            if (!await ReloadAsync()) Pending = Pending.Where(p => p.Language != pending.Language).ToList();
        }
        catch (Exception ex) when (_ctx.Expired(ex))
        {
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            VideoEditContext.Logger.Warn("caption import decision failed", ex);
            Note = EditNote.Fail("studio.edit.subtitles.actionFailed");
        }
        finally
        {
            Busy = null;
        }
    }

    private static SubtitleTrackInfo Copy(SubtitleTrackInfo t, bool isDefault) => new()
    {
        Language = t.Language, Label = t.Label, FileSize = t.FileSize, UploadedAt = t.UploadedAt, Status = t.Status, IsDefault = isDefault,
        Source = t.Source, Note = t.Note, Edited = t.Edited, KeptBeside = t.KeptBeside,
    };
}

/// <summary>
/// Machine translation of a caption draft (web CaptionTranslate): the languages, the caption-minutes cost before
/// confirming, each language's running translation with Cancel, and why one failed.
/// </summary>
public sealed partial class CaptionTranslateViewModel : ObservableObject
{
    public static readonly TimeSpan JobsPoll = TimeSpan.FromSeconds(10);

    private readonly VideoEditContext _ctx;

    [ObservableProperty] private IReadOnlyList<CaptionDraftSummary> _sources = Array.Empty<CaptionDraftSummary>();
    [ObservableProperty] private IReadOnlyList<string> _draftLanguages = Array.Empty<string>();
    [ObservableProperty] private IReadOnlyList<CaptionJob> _jobs = Array.Empty<CaptionJob>();
    [ObservableProperty] private CaptionMinutes? _minutes;

    /// <summary>The draft the Translate form is open for.</summary>
    [ObservableProperty] private string? _sourceLanguage;
    [ObservableProperty] private IReadOnlyList<string> _chosen = Array.Empty<string>();
    [ObservableProperty] private bool _busy;
    [ObservableProperty] private EditNote? _note;
    [ObservableProperty] private bool _outOfMinutes;
    private bool _polling;

    public CaptionTranslateViewModel(VideoEditContext context) => _ctx = context;

    public bool On => _ctx.FeatureOn(UserFeatures.CaptionsTranslate) && _ctx.Services.Captions != null;

    public async Task LoadAsync()
    {
        if (!On || _ctx.Services.Captions is not { } captions) return;
        var drafts = await captions.DraftsAsync(_ctx.VideoId, _ctx.ChannelId, _ctx.Closing.Token);
        DraftLanguages = drafts.Drafts.Select(d => d.Language).ToList();
        Sources = drafts.Drafts.Where(d => d.Origin != CaptionOrigin.Translation).ToList();
        Jobs = await captions.JobsAsync(_ctx.VideoId, _ctx.ChannelId, _ctx.Closing.Token);
        Minutes = await captions.MinutesAsync(_ctx.VideoId, _ctx.ChannelId, _ctx.Closing.Token);
        Poll();
    }

    private void Poll()
    {
        if (_polling || !Jobs.Any(j => j.Kind == "translate" && j.IsActive)) return;
        _polling = true;
        _ = PollJobsAsync();
    }

    private async Task PollJobsAsync()
    {
        await _ctx.PollAsync(JobsPoll, () => Jobs.Any(j => j.Kind == "translate" && j.IsActive), ReloadAsync);
        _polling = false;
    }

    private async Task ReloadAsync()
    {
        if (_ctx.Services.Captions is not { } captions) return;
        var drafts = await captions.DraftsAsync(_ctx.VideoId, _ctx.ChannelId, _ctx.Closing.Token);
        DraftLanguages = drafts.Drafts.Select(d => d.Language).ToList();
        Sources = drafts.Drafts.Where(d => d.Origin != CaptionOrigin.Translation).ToList();
        Jobs = await captions.JobsAsync(_ctx.VideoId, _ctx.ChannelId, _ctx.Closing.Token);
    }

    /// <summary>Running and failed translations, the newest per language (web's visibleJobs), of one source draft.</summary>
    public IReadOnlyList<CaptionJob> VisibleJobs(string sourceLanguage)
    {
        var seen = new HashSet<string>();
        var shown = new List<CaptionJob>();
        foreach (var job in Jobs.Where(j => j.Kind == "translate" && (j.SourceLanguage == null || j.SourceLanguage == sourceLanguage)))
        {
            if (!seen.Add(job.Language)) continue;
            if (job.IsActive || job.Status == CaptionJobStatus.Failed) shown.Add(job);
        }

        return shown;
    }

    /// <summary>"Translating 3/10", "Waiting to start"…</summary>
    public static EditText StepText(CaptionJob job) => job.Status switch
    {
        CaptionJobStatus.Translating => job.ProgressTotal is int total && total > 0
            ? EditText.Of("studio.edit.translateCaptions.step.translating", job.ProgressDone ?? 0, total)
            : EditText.Of("studio.edit.translateCaptions.step.translatingStart"),
        CaptionJobStatus.Transcribing => job.ProgressTotal is int all && all > 0
            ? EditText.Of("studio.edit.translateCaptions.step.transcribing", job.ProgressDone ?? 0, all)
            : EditText.Of("studio.edit.translateCaptions.step.transcribingStart"),
        // Waiting for the site's caption budget reads like any queued job: people are never told about site limits
        CaptionJobStatus.Queued or CaptionJobStatus.WaitingBudget => EditText.Of("studio.edit.translateCaptions.step.queued"),
        CaptionJobStatus.Extracting => EditText.Of("studio.edit.translateCaptions.step.extracting"),
        CaptionJobStatus.Postprocessing => EditText.Of("studio.edit.translateCaptions.step.postprocessing"),
        _ => EditText.Of("studio.edit.translateCaptions.step.queued"),
    };

    public static string FailedKey(CaptionJob job) => "studio.edit.translateCaptions.failed." + (job.Error is
        "audio_unavailable" or "transcription_failed" or "no_speech" or "draft_exists" or "video_gone" or "source_missing" or "source_changed" or "translation_failed"
        ? job.Error : "failed");

    public void Open(string sourceLanguage)
    {
        SourceLanguage = sourceLanguage;
        Chosen = Array.Empty<string>();
        Note = null;
        OutOfMinutes = false;
        Changed();
    }

    public void Close()
    {
        SourceLanguage = null;
        Chosen = Array.Empty<string>();
    }

    /// <summary>The languages offered (the admin's list, else every supported one), without the source.</summary>
    public IReadOnlyList<string> Targets =>
        (Minutes?.TranslationLanguages ?? EditLanguages.Codes).Where(c => c != SourceLanguage && EditLanguages.Known(c)).ToList();

    private ISet<string> Existing => new HashSet<string>(Minutes?.ExistingTranslations ?? Array.Empty<string>());

    public int Max => Minutes?.MaxTranslationLanguages ?? Targets.Count;

    /// <summary>How many more languages this video may take; a language it already has never counts again.</summary>
    public int Room => Math.Max(0, Max - Existing.Count);

    private int NewCount(IEnumerable<string> list) => list.Count(c => !Existing.Contains(c));

    public bool IsFull(string code) => !Existing.Contains(code) && NewCount(Chosen) >= Room;

    public bool IsRunning(string code) => Jobs.Any(j => j.Kind == "translate" && j.IsActive && j.Language == code);

    public bool CanChoose(string code) => Chosen.Contains(code) || (!IsRunning(code) && !IsFull(code));

    public void Toggle(string code, bool on)
    {
        if (on && !Chosen.Contains(code) && !IsFull(code)) Chosen = Chosen.Append(code).ToList();
        else if (!on) Chosen = Chosen.Where(c => c != code).ToList();
        Changed();
    }

    /// <summary>Minutes for the chosen languages: one video length each.</summary>
    public double? Total => Minutes?.MinutesNeeded is double needed ? needed * Math.Max(1, Chosen.Count) : null;

    public bool CanStart => Minutes is { } m && (m.Unlimited || (m.Remaining ?? 0) > 0);

    public bool CanTranslate => !Busy && Chosen.Count > 0 && Minutes?.MinutesNeeded != null && CanStart;

    public EditText? CostText => Minutes?.MinutesNeeded == null ? EditText.Of("studio.edit.translateCaptions.notReady")
        : Chosen.Count > 0 ? Cost(Total ?? 0) : null;

    private EditText Cost(double needed)
    {
        var usage = Minutes!;
        if (usage.Unlimited) return EditText.Of("studio.edit.translateCaptions.costUnlimited", Uses(needed));
        var remaining = usage.Remaining ?? 0;
        return needed > remaining
            ? EditText.Of("studio.edit.translateCaptions.costOver", Uses(needed), Left(remaining), Left(needed - remaining))
            : EditText.Of("studio.edit.translateCaptions.cost", Uses(needed), Left(remaining));
    }

    /// <summary>"11 caption minutes", «١١ دقيقة تفريغ»: the object of the sentence.</summary>
    private static EditText Uses(double minutes) => EditText.Plural("studio.edit.translateCaptions.uses", (long)Math.Ceiling(minutes));

    /// <summary>«دقيقتان», «١١ دقيقة»; in English the number alone, as its noun is already in the sentence.</summary>
    private static EditText Left(double minutes) => EditText.Plural("studio.edit.translateCaptions.minutes", (long)Math.Round(minutes));

    partial void OnChosenChanged(IReadOnlyList<string> value) => Changed();

    partial void OnBusyChanged(bool value) => Changed();

    partial void OnMinutesChanged(CaptionMinutes? value) => Changed();

    partial void OnJobsChanged(IReadOnlyList<CaptionJob> value) => Changed();

    private void Changed()
    {
        OnPropertyChanged(nameof(Targets));
        OnPropertyChanged(nameof(CanTranslate));
        OnPropertyChanged(nameof(CostText));
    }

    public async Task StartAsync(bool replace = false)
    {
        if (SourceLanguage is not { } source || _ctx.Services.Captions == null || Chosen.Count == 0 || Total is not double total) return;
        Note = null;
        var existing = Chosen.Where(DraftLanguages.Contains).ToList();
        if (!replace && existing.Count > 0)
        {
            var names = new LabelList(existing.Select(EditLanguages.NameKey).ToList());
            var yes = await _ctx.AskAsync(new ConfirmRequest(EditText.Of("studio.edit.translateCaptions.replaceTitle", names),
                EditText.Of("studio.edit.translateCaptions.pair", EditText.Of("studio.edit.translateCaptions.replaceBody", names), Cost(total)),
                "studio.edit.translateCaptions.replace", "studio.edit.translateCaptions.cancel", true));
            if (!yes) return;
            replace = true;
        }
        else if (!replace)
        {
            var yes = await _ctx.AskAsync(new ConfirmRequest("studio.edit.translateCaptions.title",
                EditText.Of("studio.edit.translateCaptions.pair", Cost(total), new LabelArg("studio.edit.translateCaptions.quranNote")),
                "studio.edit.translateCaptions.confirm", "studio.edit.translateCaptions.cancel", false));
            if (!yes) return;
        }

        Busy = true;
        try
        {
            await _ctx.Api.TranslateCaptionsAsync(_ctx.ChannelId, _ctx.VideoId, source, Chosen, replace);
        }
        catch (Exception ex) when (_ctx.Expired(ex))
        {
            return;
        }
        catch (StudioApiException ex) when (ex.IsFeatureOff)
        {
            Close();
            return;
        }
        catch (StudioApiException ex) when (ex.Status == 402)
        {
            OutOfMinutes = true;
            Note = EditNote.Fail("studio.edit.translateCaptions.noMinutes");
            return;
        }
        catch (StudioApiException ex) when (ex.Code == "draft_exists" && !replace)
        {
            Busy = false;
            var language = new LabelArg(EditLanguages.NameKey(ex.Language ?? ""));
            var yes = await _ctx.AskAsync(new ConfirmRequest(EditText.Of("studio.edit.translateCaptions.replaceTitle", language), EditText.Of("studio.edit.translateCaptions.replaceBody", language),
                "studio.edit.translateCaptions.replace", "studio.edit.translateCaptions.cancel", true));
            if (yes) await StartAsync(true);
            return;
        }
        catch (StudioApiException ex)
        {
            VideoEditContext.Logger.Warn("caption translation refused", ex);
            Note = ex.Code switch
            {
                "language_cap" => EditNote.Fail("studio.edit.translateCaptions.languageCap", ex.Max ?? Max),
                "language_not_offered" => EditNote.Fail("studio.edit.translateCaptions.languageNotOffered", new LabelArg(EditLanguages.NameKey(ex.Language ?? ""))),
                "video_not_ready" => EditNote.Fail("studio.edit.translateCaptions.notReady"),
                _ => EditNote.Fail("studio.edit.translateCaptions.requestFailed"),
            };
            return;
        }
        catch (RateLimitedException)
        {
            Note = EditNote.Fail("studio.edit.translateCaptions.requestFailed");
            return;
        }
        finally
        {
            Busy = false;
        }

        Note = EditNote.Ok("studio.edit.translateCaptions.started");
        Chosen = Array.Empty<string>();
        await ReloadAsync();
        Minutes = await _ctx.Services.Captions.MinutesAsync(_ctx.VideoId, _ctx.ChannelId);
        Poll();
    }

    public async Task CancelJobAsync(CaptionJob job)
    {
        if (_ctx.Services.Captions is not { } captions || Busy) return;
        var yes = await _ctx.AskAsync(new ConfirmRequest("studio.edit.translateCaptions.cancelTitle", EditText.Of("studio.edit.translateCaptions.cancelBody"),
            "studio.edit.translateCaptions.cancelConfirm", "studio.edit.translateCaptions.keep", true));
        if (!yes) return;
        Busy = true;
        try
        {
            await captions.CancelJobAsync(_ctx.VideoId, job.Id, _ctx.ChannelId);
            Note = EditNote.Ok("studio.edit.translateCaptions.jobCancelled");
        }
        catch (Exception ex) when (_ctx.Expired(ex))
        {
            return;
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            Note = EditNote.Fail(ex is StudioApiException { Code: "job_finishing" } ? "studio.edit.translateCaptions.finishing" : "studio.edit.translateCaptions.cancelFailed");
        }
        finally
        {
            Busy = false;
        }

        await ReloadAsync();
    }
}

/// <summary>
/// The editor's audio tracks (web AudioTracksPanel): the plan's limit, each track's state, the default, rename,
/// delete, try again, and a track added from a stream found in the video's own file.
/// </summary>
public sealed partial class AudioTracksViewModel : ObservableObject
{
    public const int MaxLabel = 60;
    public static readonly TimeSpan Refresh = TimeSpan.FromSeconds(8);
    public static readonly IReadOnlyList<string> ExtraKinds = new[] { "dub", "commentary", "description" };

    private readonly VideoEditContext _ctx;
    private bool _polling;

    [ObservableProperty] private AudioTracksView? _view;
    [ObservableProperty] private bool _failed;
    [ObservableProperty] private string? _busy;
    [ObservableProperty] private EditNote? _note;
    [ObservableProperty] private bool _looking;

    public AudioTracksViewModel(VideoEditContext context) => _ctx = context;

    public bool On => _ctx.FeatureOn(UserFeatures.AudioTracks);

    /// <summary>Off for the channel: no panel unless tracks are already there to manage.</summary>
    public bool Visible => Failed || (View is { } v && (On || v.Tracks.Count > 0));

    public EditText? Usage => View is { } v && On && (v.Unlimited || v.Allowed > 0)
        ? v.Unlimited ? EditText.Of("studio.edit.audio.usedUnlimited", v.Used) : EditText.Of("studio.edit.audio.used", v.Used, EditText.Plural("studio.edit.audio.allowedTracks", v.Allowed))
        : null;

    /// <summary>Why Add is off because of the plan; null when another track fits.</summary>
    public EditText? LimitText => View is { } v && !v.Unlimited && v.Allowed > 0 && v.Used >= v.Allowed
        ? EditText.Of("studio.edit.audio.limitReached", v.Allowed)
        : null;

    public bool CanAdd => View is { Ready: true } && LimitText == null && Busy == null;

    public EditText? WhyNot => On && View is { } v && (!v.Ready || LimitText != null) ? (!v.Ready ? EditText.Of("studio.edit.audio.notReady") : LimitText) : null;

    public bool Updating => View?.PackageStatus == "building";

    public bool Empty => View is { Tracks.Count: 0 } && On && CanAdd;

    partial void OnViewChanged(AudioTracksView? value) => Changed();

    partial void OnFailedChanged(bool value) => Changed();

    partial void OnBusyChanged(string? value) => Changed();

    private void Changed()
    {
        OnPropertyChanged(nameof(Visible));
        OnPropertyChanged(nameof(Usage));
        OnPropertyChanged(nameof(LimitText));
        OnPropertyChanged(nameof(CanAdd));
        OnPropertyChanged(nameof(WhyNot));
        OnPropertyChanged(nameof(Updating));
        OnPropertyChanged(nameof(Empty));
    }

    public async Task LoadAsync()
    {
        try
        {
            View = await _ctx.Api.AudioTracksAsync(_ctx.VideoId, _ctx.Closing.Token);
            Failed = false;
        }
        catch (StudioApiException ex) when (ex.Status is 403 or 404)
        {
            View = null;
            return;
        }
        catch (StudioApiException ex)
        {
            VideoEditContext.Logger.Warn("audio tracks not loaded", ex);
            Failed = View == null;
            return;
        }

        if (!_polling && Waiting)
        {
            _polling = true;
            _ = PollAsync();
        }
    }

    private bool Waiting => View is { } v && (v.PackageStatus == "building" || v.Tracks.Any(t => t.State is "processing" or "checking"));

    private async Task PollAsync()
    {
        await _ctx.PollAsync(Refresh, () => Waiting, async () => View = await _ctx.Api.AudioTracksAsync(_ctx.VideoId, _ctx.Closing.Token));
        _polling = false;
    }

    /// <summary>
    /// The row's name: the language in the page's language when the editor knows it, as caption rows do, so an Arabic
    /// line never carries "English"; otherwise the creator's own name for the track.
    /// </summary>
    public static string RowName(AudioTrackInfo track, Func<string, string> languageName) =>
        EditLanguages.Known(track.Language) ? languageName(track.Language)
        : track.Label.Length > 0 ? track.Label : track.Language;

    /// <summary>
    /// The creator's own name for a track in a known language, when it says more than the language (a commentary's
    /// name): shown on a line of its own, so its script never mixes into the row's line. Null for the default name.
    /// </summary>
    public static string? OwnName(AudioTrackInfo track, Func<string, string> languageName)
    {
        if (!EditLanguages.Known(track.Language)) return null;
        var label = track.Label.Trim();
        return label.Length == 0 || label == EditLanguages.NativeName(track.Language) || label == languageName(track.Language) ? null : label;
    }

    /// <summary>The status chip: "Ready", "Uploading 40%"…</summary>
    public static EditText StateText(AudioTrackInfo track) => track.State == "uploading"
        ? EditText.Of("studio.edit.audio.uploading", Percent(track))
        : EditText.Of("studio.edit.audio.states." + (track.State is "processing" or "checking" or "in_review" or "rejected" or "ready" or "failed" ? track.State : "processing"));

    private static int Percent(AudioTrackInfo track) =>
        track.Bytes is long total && total > 0 ? (int)Math.Clamp(Math.Floor((track.UploadedBytes ?? 0) * 100.0 / total), 0, 100) : 0;

    /// <summary>The line under a failed or rejected track.</summary>
    public static EditText? Detail(AudioTrackInfo track) => track.State switch
    {
        "failed" => EditText.Of("studio.edit.audio.failedReasons." + (track.Error is "processing_failed" or "unreadable_file" ? track.Error : "other")),
        "rejected" => EditText.Of("studio.edit.audio.rejected", EditText.Of("studio.edit.audio.reasons." + (ReviewReasons.Contains(track.ReasonCode ?? "") ? track.ReasonCode : "other"))),
        _ => null,
    };

    private static readonly string[] ReviewReasons =
    {
        "sexual", "child_safety", "graphic_violence", "self_harm", "hate", "violent_extremism", "harassment", "spam_scam", "impersonation",
        "privacy", "copyright", "misleading_metadata", "religious_misattribution", "other",
    };

    /// <summary>Streams of the video's file that can become tracks (the first is the original audio).</summary>
    public IReadOnlyList<DetectedAudioStream> Streams => View?.Detected?.Where(s => s.Index > 0).ToList() ?? (IReadOnlyList<DetectedAudioStream>)Array.Empty<DetectedAudioStream>();

    /// <summary>The stream, its language, title and channels, joined with the page separator.</summary>
    public static EditText StreamText(DetectedAudioStream s, Func<string, string> languageName, string separator)
    {
        var parts = new List<string>();
        if (EditLanguages.FromTag(s.Language) is { } code) parts.Add(languageName(code));
        else if (!string.IsNullOrEmpty(s.Language)) parts.Add(s.Language);
        if (!string.IsNullOrEmpty(s.Title)) parts.Add(s.Title);
        if (s.Channels is int ch) parts.Add(ch + "ch");
        return EditText.Of("studio.edit.audio.stream", s.Index + 1, parts.Count > 0 ? string.Join(separator, parts) : "—");
    }

    /// <summary>The first language without a dub yet: a new track's first choice.</summary>
    public string FirstFreeLanguage => EditLanguages.Codes.FirstOrDefault(c => View?.Tracks.Any(t => t.Language == c && t.Kind == "dub") != true) ?? "en";

    public bool HasOriginalRow => View?.Tracks.Any(t => t.Source == "original") == true;

    public async Task LookAsync()
    {
        Looking = true;
        Note = null;
        try
        {
            await _ctx.Api.DetectAudioStreamsAsync(_ctx.VideoId);
            await LoadAsync();
        }
        catch (Exception ex) when (_ctx.Expired(ex))
        {
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            Note = EditNote.Fail("studio.edit.audio.lookFailed");
        }
        finally
        {
            Looking = false;
        }
    }

    /// <summary>The add dialog's "Add track"; null when added, else what the dialog says.</summary>
    public async Task<EditText?> AddAsync(AudioTrackDraft draft)
    {
        var label = draft.Label.Trim();
        if (label.Length == 0 || label.Length > MaxLabel) return EditText.Of("studio.edit.audio.saveFailed");
        draft.Label = label;
        if (HasOriginalRow) draft.OriginalLanguage = null;
        try
        {
            await _ctx.Api.AddAudioTrackFromStreamAsync(_ctx.VideoId, draft);
        }
        catch (Exception ex) when (_ctx.Expired(ex))
        {
            return null;
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            return SaveError(ex);
        }

        Note = EditNote.Ok("studio.edit.audio.added");
        await LoadAsync();
        return null;
    }

    private EditText SaveError(Exception ex)
    {
        VideoEditContext.Logger.Warn("audio track not saved", ex);
        return ex switch
        {
            StudioApiException { Code: "terms_required" } => EditText.Of("studio.terms.required"),
            StudioApiException { Status: 402 } => LimitText ?? EditText.Of("studio.edit.audio.saveFailed"),
            StudioApiException { Code: "duplicate_track" } => EditText.Of("studio.edit.audio.duplicate"),
            _ => EditText.Of("studio.edit.audio.saveFailed"),
        };
    }

    /// <summary>The edit dialog's Save: language, name and (not for the original) type.</summary>
    public async Task<EditText?> SaveAsync(AudioTrackInfo track, string language, string label, string kind)
    {
        var name = label.Trim();
        if (name.Length == 0 || name.Length > MaxLabel) return EditText.Of("studio.edit.audio.saveFailed");
        try
        {
            await _ctx.Api.UpdateAudioTrackAsync(_ctx.VideoId, track.Id, language, name, track.Source == "original" ? null : kind);
        }
        catch (Exception ex) when (_ctx.Expired(ex))
        {
            return null;
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            return SaveError(ex);
        }

        Note = EditNote.Ok("studio.edit.audio.saved");
        await LoadAsync();
        return null;
    }

    public Task MakeDefaultAsync(AudioTrackInfo track) =>
        track.State != "ready" || track.IsDefault ? Task.CompletedTask
            : Act("default-" + track.Id, () => _ctx.Api.SetDefaultAudioTrackAsync(_ctx.VideoId, track.Id), "studio.edit.audio.saveFailed", null);

    public Task RetryAsync(AudioTrackInfo track) =>
        Act("retry-" + track.Id, () => _ctx.Api.RetryAudioTrackAsync(_ctx.VideoId, track.Id), "studio.edit.audio.retryFailed", null);

    public async Task DeleteAsync(AudioTrackInfo track)
    {
        if (track.Source == "original" || Busy != null) return;
        var yes = await _ctx.AskAsync(new ConfirmRequest("studio.edit.audio.deleteTitle", EditText.Of("studio.edit.audio.deleteBody", track.Label),
            "studio.edit.audio.delete", "studio.edit.audio.cancel", true));
        if (!yes) return;
        await Act("delete-" + track.Id, () => _ctx.Api.DeleteAudioTrackAsync(_ctx.VideoId, track.Id), "studio.edit.audio.deleteFailed", "studio.edit.audio.deleted");
    }

    private async Task Act(string busy, Func<Task> call, string failed, string? done)
    {
        if (Busy != null) return;
        Busy = busy;
        Note = null;
        try
        {
            await call();
            if (done != null) Note = EditNote.Ok(done);
            await LoadAsync();
        }
        catch (Exception ex) when (_ctx.Expired(ex))
        {
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            VideoEditContext.Logger.Warn(failed, ex);
            Note = EditNote.Fail(failed);
        }
        finally
        {
            Busy = null;
        }
    }
}

public enum ChapterMode { None, Manual, Upload }

/// <summary>
/// The editor's chapters (web ChapterEditor and ChapterUpload): write them by hand, or import a .txt or .srt file;
/// each saves on its own.
/// </summary>
public sealed partial class ChaptersViewModel : ObservableObject
{
    private readonly VideoEditContext _ctx;
    private List<VideoChapter> _initialDraft = new();

    [ObservableProperty] private IReadOnlyList<VideoChapter> _chapters = Array.Empty<VideoChapter>();
    [ObservableProperty] private ChapterMode _mode;
    [ObservableProperty] private EditNote? _note;

    /// <summary>The hand editor's rows; titles change in place, so only adding, removing, moving and times raise this.</summary>
    [ObservableProperty] private IReadOnlyList<VideoChapter> _draft = Array.Empty<VideoChapter>();
    [ObservableProperty] private IReadOnlyDictionary<string, string> _errors = new Dictionary<string, string>();
    [ObservableProperty] private string? _globalError;
    [ObservableProperty] private bool _saving;

    // Import
    [ObservableProperty] private string? _fileName;
    [ObservableProperty] private IReadOnlyList<VideoChapter> _parsed = Array.Empty<VideoChapter>();
    [ObservableProperty] private IReadOnlyList<ChapterError> _parseErrors = Array.Empty<ChapterError>();

    public ChaptersViewModel(VideoEditContext context) => _ctx = context;

    /// <summary>The video's length in seconds.</summary>
    public int Duration { get; set; }

    /// <summary>
    /// The hand editor's chapters, a title or a typed time changed. Not a property change: a page redraws the section on
    /// those, and a redraw while typing would lose the field.
    /// </summary>
    public event EventHandler? Edited;

    /// <summary>Open chapter edits the page's Save has to store, a typed time that was refused among them.</summary>
    public bool IsDirty => Mode == ChapterMode.Manual && (DraftChanged || Draft.Any(IsTimeRefused));

    /// <summary>A typed time that is not the chapter's: saving must not drop it silently.</summary>
    private bool IsTimeRefused(VideoChapter c) =>
        Times.TryGetValue(c.Id, out var typed) && typed != ChapterText.Clock(c.StartTime) && ChapterText.ParseTimestamp(typed) != c.StartTime;

    partial void OnDraftChanged(IReadOnlyList<VideoChapter> value) => Edited?.Invoke(this, EventArgs.Empty);

    partial void OnModeChanged(ChapterMode value) => Edited?.Invoke(this, EventArgs.Empty);

    /// <summary>The text in each row's time field.</summary>
    public Dictionary<string, string> Times { get; } = new();

    public async Task LoadAsync()
    {
        var loaded = await _ctx.Api.ChaptersAsync(_ctx.ChannelId, _ctx.VideoId, _ctx.Closing.Token);
        if (loaded.Count > 0) Chapters = loaded;
    }

    public void OpenManual()
    {
        var rows = Chapters.Count > 0 ? Chapters.Select(c => c.Copy()).ToList()
            : new List<VideoChapter> { new() { Id = Guid.NewGuid().ToString(), StartTime = 0, EndTime = Duration, Title = "" } };
        // Opening the editor changes nothing yet, also with the first empty row
        _initialDraft = rows.Select(c => c.Copy()).ToList();
        Times.Clear();
        foreach (var row in rows) Times[row.Id] = ChapterText.Clock(row.StartTime);
        Errors = new Dictionary<string, string>();
        GlobalError = null;
        Note = null;
        Draft = rows;
        Mode = ChapterMode.Manual;
    }

    public void OpenUpload()
    {
        FileName = null;
        Parsed = Array.Empty<VideoChapter>();
        ParseErrors = Array.Empty<ChapterError>();
        Note = null;
        Mode = ChapterMode.Upload;
    }

    public void Close() => Mode = ChapterMode.None;

    /// <summary>The hand editor changed something (web's hasChanges).</summary>
    public bool DraftChanged => Draft.Count != _initialDraft.Count
        || Draft.Where((c, i) => c.StartTime != _initialDraft[i].StartTime || c.EndTime != _initialDraft[i].EndTime || c.Title != _initialDraft[i].Title).Any();

    /// <summary>Splits the last chapter in half; refused when either half would be under 10 seconds.</summary>
    public void Add()
    {
        var rows = Draft.ToList();
        var last = rows.LastOrDefault();
        var start = last != null ? last.StartTime + (Duration - last.StartTime) / 2 : 0;
        if (last != null && (start - last.StartTime < ChapterText.MinSeconds || Duration - start < ChapterText.MinSeconds))
        {
            GlobalError = "studio.edit.chapters.maxReached";
            return;
        }

        var row = new VideoChapter { Id = Guid.NewGuid().ToString(), StartTime = start, EndTime = Duration, Title = "" };
        if (last != null) last.EndTime = start;
        rows.Add(row);
        Times[row.Id] = ChapterText.Clock(start);
        Errors = new Dictionary<string, string>();
        GlobalError = null;
        Draft = rows;
    }

    public void Remove(string id)
    {
        if (Draft.Count == 1)
        {
            GlobalError = "studio.edit.chapters.firstAtZero";
            return;
        }

        var rows = Draft.Where(c => c.Id != id).ToList();
        ChapterText.Ends(rows, Duration);
        Times.Remove(id);
        Errors = new Dictionary<string, string>();
        GlobalError = null;
        Draft = rows;
    }

    public void SetTitle(string id, string title)
    {
        if (Draft.FirstOrDefault(c => c.Id == id) is not { } row) return;
        row.Title = title.Length > ChapterText.MaxTitle ? title.Substring(0, ChapterText.MaxTitle) : title;
        Edited?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>A time as it is being typed: the page's Save is on at once, and <see cref="SetTime"/> applies it.</summary>
    public void TypeTime(string id, string text)
    {
        if (Times.TryGetValue(id, out var typed) && typed == text) return;
        Times[id] = text;
        Edited?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>A typed time: kept as typed, applied when it is valid (web's updateChapterTimestamp).</summary>
    public void SetTime(string id, string text)
    {
        Times[id] = text;
        var index = Draft.ToList().FindIndex(c => c.Id == id);
        if (index < 0) return;
        string? error = null;
        var seconds = ChapterText.ParseTimestamp(text);
        if (seconds is not int s || s < 0 || s > Duration) error = "studio.edit.chapters.invalidFormat";
        else if (index == 0 && s != 0) error = "studio.edit.chapters.firstAtZero";
        var rows = Draft.Select(c => c.Copy()).ToList();
        if (error == null)
        {
            rows[index].StartTime = seconds!.Value;
            ChapterText.Ends(rows, Duration);
            rows = rows.OrderBy(c => c.StartTime).ToList();
            if (rows.Any(c => c.EndTime - c.StartTime < ChapterText.MinSeconds)) error = "studio.edit.chapters.tooClose";
        }

        var errors = Errors.ToDictionary(kv => kv.Key, kv => kv.Value);
        if (error != null)
        {
            errors[id] = error;
            Errors = errors;
            Edited?.Invoke(this, EventArgs.Empty);
            return;
        }

        errors.Remove(id);
        Errors = errors;
        Draft = rows;
    }

    /// <summary>Times still only typed (Save pressed from the field itself) are applied, and a refused one says why.</summary>
    private void ApplyTypedTimes()
    {
        foreach (var id in Draft.Where(IsTimeRefused).Select(c => c.Id).ToList()) SetTime(id, Times[id]);
    }

    /// <summary>Chapters are a timeline: moving one swaps the titles of the two slots.</summary>
    public void Move(int index, bool up)
    {
        var other = up ? index - 1 : index + 1;
        if (index < 0 || index >= Draft.Count || other < 0 || other >= Draft.Count) return;
        var rows = Draft.Select(c => c.Copy()).ToList();
        (rows[index].Title, rows[other].Title) = (rows[other].Title, rows[index].Title);
        (rows[index].TitleLocalized, rows[other].TitleLocalized) = (rows[other].TitleLocalized, rows[index].TitleLocalized);
        Draft = rows;
    }

    /// <summary>What is wrong with the chapters, as one line for the page's Save.</summary>
    public string? Problem => GlobalError ?? Draft.Select(c => Errors.TryGetValue(c.Id, out var e) ? e : null).FirstOrDefault(e => e != null);

    /// <summary>The first at 0:00, every title written, every chapter at least 10 seconds.</summary>
    public bool Validate()
    {
        var errors = new Dictionary<string, string>();
        GlobalError = Draft.Count > 0 && Draft[0].StartTime != 0 ? "studio.edit.chapters.firstAtZero" : null;
        foreach (var c in Draft)
        {
            if (c.Title.Trim().Length == 0) errors[c.Id] = "studio.edit.chapters.titleRequired";
            if (c.EndTime - c.StartTime < ChapterText.MinSeconds) errors[c.Id] = "studio.edit.chapters.tooClose";
            if (IsTimeRefused(c)) errors[c.Id] = Errors.TryGetValue(c.Id, out var why) ? why : "studio.edit.chapters.invalidFormat";
        }

        Errors = errors;
        return errors.Count == 0 && GlobalError == null;
    }

    /// <summary>
    /// Stores the edited chapters and closes the editor; false keeps it open with what is wrong. The page's one Save calls it
    /// (the editor has no Save of its own).
    /// </summary>
    public async Task<bool> SaveManualAsync()
    {
        if (Saving) return false;
        ApplyTypedTimes();
        if (!Validate()) return false;
        Saving = true;
        try
        {
            var rows = Draft.Select(c => c.Copy()).ToList();
            await _ctx.Api.SaveChaptersAsync(_ctx.ChannelId, _ctx.VideoId, rows, "manual");
            Chapters = rows;
            Note = null;
            Mode = ChapterMode.None;
            return true;
        }
        catch (Exception ex) when (_ctx.Expired(ex))
        {
            return false;
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            VideoEditContext.Logger.Warn("chapters not saved", ex);
            GlobalError = "studio.edit.genericError";
            return false;
        }
        finally
        {
            Saving = false;
        }
    }

    /// <summary>A picked chapters file: at most 100 KB, .txt or .srt, then read.</summary>
    public void LoadFile(string fileName, byte[] bytes)
    {
        Parsed = Array.Empty<VideoChapter>();
        if (bytes.Length > ChapterText.MaxFileBytes)
        {
            FileName = null;
            ParseErrors = new[] { new ChapterError(0, ChapterProblem.Format, "studio.edit.chapters.fileTooLarge") };
            return;
        }

        if (!ChapterText.IsChapterFile(fileName))
        {
            FileName = null;
            ParseErrors = new[] { new ChapterError(0, ChapterProblem.Format, "studio.edit.chapters.fileType") };
            return;
        }

        FileName = Path.GetFileName(fileName);
        string text;
        try
        {
            text = new UTF8Encoding(false, true).GetString(bytes).TrimStart('﻿');
        }
        catch (DecoderFallbackException)
        {
            ParseErrors = new[] { new ChapterError(0, ChapterProblem.Format, "studio.edit.chapters.fileReadFailed") };
            return;
        }

        var (chapters, errors) = ChapterText.Parse(text, Duration);
        Parsed = chapters;
        ParseErrors = errors;
    }

    public void RemoveFile()
    {
        FileName = null;
        Parsed = Array.Empty<VideoChapter>();
        ParseErrors = Array.Empty<ChapterError>();
    }

    /// <summary>One file problem's text: "Line 3: Invalid chapter format".</summary>
    public static EditText ErrorText(ChapterError e)
    {
        var message = e.Detail.StartsWith("studio.", StringComparison.Ordinal) ? EditText.Of(e.Detail) : e.Problem switch
        {
            ChapterProblem.PastEnd => EditText.Of("studio.edit.chapters.pastEnd", e.Detail),
            ChapterProblem.FirstNotZero => EditText.Of("studio.edit.chapters.firstAtZero"),
            ChapterProblem.TooShort => EditText.Of("studio.edit.chapters.tooClose"),
            _ => EditText.Of("studio.edit.chapters.invalidFormat"),
        };
        return e.Line > 0 ? EditText.Of("studio.edit.chapters.errorLine", e.Line, message) : message;
    }

    public bool CanImport => Parsed.Count > 0 && ParseErrors.Count == 0 && !Saving;

    partial void OnParsedChanged(IReadOnlyList<VideoChapter> value) => OnPropertyChanged(nameof(CanImport));

    partial void OnParseErrorsChanged(IReadOnlyList<ChapterError> value) => OnPropertyChanged(nameof(CanImport));

    public async Task ImportAsync()
    {
        if (!CanImport) return;
        Saving = true;
        try
        {
            var rows = Parsed.ToList();
            await _ctx.Api.SaveChaptersAsync(_ctx.ChannelId, _ctx.VideoId, rows, "imported");
            Chapters = rows;
            Note = new EditNote(EditText.Plural("studio.edit.chapters.detected", rows.Count));
            Mode = ChapterMode.None;
        }
        catch (Exception ex) when (_ctx.Expired(ex))
        {
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            VideoEditContext.Logger.Warn("chapters not imported", ex);
            Note = EditNote.Fail("studio.edit.genericError");
        }
        finally
        {
            Saving = false;
        }
    }
}

/// <summary>The editor's share kit (web ShareKit): the post text and link in English and Arabic, and the thumbnail.</summary>
public sealed partial class ShareKitViewModel : ObservableObject
{
    private readonly VideoEditContext _ctx;

    [ObservableProperty] private ShareKitInfo? _kit;
    [ObservableProperty] private bool _failed;

    public ShareKitViewModel(VideoEditContext context) => _ctx = context;

    public async Task LoadAsync()
    {
        try
        {
            Kit = await _ctx.Api.ShareKitAsync(_ctx.ChannelId, _ctx.VideoId, _ctx.Closing.Token);
            Failed = false;
        }
        catch (StudioApiException ex) when (ex.IsFeatureOff || ex.Status == 404)
        {
            Kit = null;
        }
        catch (StudioApiException ex)
        {
            VideoEditContext.Logger.Warn("share kit not loaded", ex);
            Failed = Kit == null;
        }
    }

    public string Caption(string language) => Kit?.Captions.TryGetValue(language, out var text) == true ? text : "";

    public string Link(string language) => Kit?.Links.TryGetValue(language, out var link) == true ? link : "";
}
