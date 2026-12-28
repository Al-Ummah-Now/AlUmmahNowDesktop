using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Videos;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.Captions;

/// <summary>
/// Translates one version into the languages picked, on the Captions page and in the video editor. Each language becomes
/// a new version of its own; the form shows what the run takes before it starts.
/// </summary>
public sealed partial class CaptionTranslateForm : ObservableObject
{
    private static readonly Logger Logger = Log.For("captions");

    private readonly Func<CaptionVersion, IReadOnlyList<string>, Guid, Task<IReadOnlyList<CaptionJob>>> _send;
    private readonly Action _authRequired;

    /// <summary>What a translation can start from. A translation is never translated again: the server refuses it.</summary>
    [ObservableProperty] private IReadOnlyList<CaptionVersion> _sources = Array.Empty<CaptionVersion>();

    [ObservableProperty] private CaptionMinutes? _minutes;

    /// <summary>The version the form is open for; null while it is closed.</summary>
    [ObservableProperty] private string? _sourceId;

    [ObservableProperty] private IReadOnlyList<string> _chosen = Array.Empty<string>();
    [ObservableProperty] private bool _busy;
    [ObservableProperty] private EditNote? _note;

    public CaptionTranslateForm(Func<CaptionVersion, IReadOnlyList<string>, Guid, Task<IReadOnlyList<CaptionJob>>> send, Action authRequired)
    {
        _send = send;
        _authRequired = authRequired;
    }

    /// <summary>The runs a press started.</summary>
    public Func<IReadOnlyList<CaptionJob>, Task> Started { get; set; } = _ => Task.CompletedTask;

    /// <summary>Tests skip the wait before a press is sent again.</summary>
    public Func<TimeSpan, CancellationToken, Task> Pause { get; set; } = Task.Delay;

    public static bool CanBeSource(CaptionVersion version) =>
        version is { State: CaptionVersionState.Ready, CueCount: > 0 } && version.Kind != CaptionKind.Translate;

    /// <summary>The published version of a language, else its newest.</summary>
    public CaptionVersion? DefaultSource(string? language)
    {
        var own = Sources.Where(v => v.Language == language).ToList();
        var from = own.Count > 0 ? own : Sources;
        return from.FirstOrDefault(v => v.Published) ?? from.FirstOrDefault();
    }

    public CaptionVersion? Source => Sources.FirstOrDefault(v => v.Id == SourceId);

    public bool IsOpen => Source != null;

    public void Open(CaptionVersion? source)
    {
        if (source == null) return;
        Chosen = Array.Empty<string>();
        Note = null;
        SourceId = source.Id;
    }

    public void Close()
    {
        SourceId = null;
        Chosen = Array.Empty<string>();
    }

    /// <summary>The languages offered (the admin's list, else every supported one), without the source's.</summary>
    public IReadOnlyList<string> Targets =>
        (Minutes?.TranslationLanguages ?? EditLanguages.Codes).Where(c => c != Source?.Language && EditLanguages.Known(c)).ToList();

    private IReadOnlyList<string> Existing => Minutes?.ExistingTranslations ?? Array.Empty<string>();

    /// <summary>How many more languages this video may take. It counts languages, not versions: one it already has is always free.</summary>
    public int Room => Math.Max(0, (Minutes?.MaxTranslationLanguages ?? int.MaxValue) - Existing.Count);

    public bool IsFull(string code) => !Existing.Contains(code) && Chosen.Count(c => !Existing.Contains(c)) >= Room;

    public bool CanChoose(string code) => Chosen.Contains(code) || !IsFull(code);

    /// <summary>Some language can't be added any more.</summary>
    public bool ShowsFull => Targets.Any(c => !CanChoose(c));

    public void Toggle(string code, bool on)
    {
        if (on && !Chosen.Contains(code) && !IsFull(code)) Chosen = Targets.Where(c => c == code || Chosen.Contains(c)).ToList();
        else if (!on) Chosen = Chosen.Where(c => c != code).ToList();
    }

    /// <summary>Minutes for the chosen languages: one video length each.</summary>
    public double? Total => Minutes?.MinutesNeeded is double needed ? needed * Math.Max(1, Chosen.Count) : null;

    public bool HasMinutes => Minutes is { CanStart: true };

    public bool CanTranslate => !Busy && IsOpen && Chosen.Count > 0 && Total != null && HasMinutes;

    public EditText? CostText => Total is double total ? Cost(Minutes!, total) : EditText.Of("studio.edit.translateCaptions.notReady");

    private static EditText Cost(CaptionMinutes usage, double needed)
    {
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

    // The source, what is offered and the cost follow each other: the pages read them all again.
    partial void OnSourcesChanged(IReadOnlyList<CaptionVersion> value)
    {
        // Deleted somewhere else while the form was open
        if (SourceId != null && Source == null) Close();
        Changed();
    }

    // A language can't be translated into itself
    partial void OnSourceIdChanged(string? value)
    {
        Chosen = Chosen.Where(c => c != Source?.Language).ToList();
        Changed();
    }

    partial void OnMinutesChanged(CaptionMinutes? value) => Changed();

    partial void OnChosenChanged(IReadOnlyList<string> value) => Changed();

    partial void OnBusyChanged(bool value) => Changed();

    private void Changed()
    {
        OnPropertyChanged(nameof(Targets));
        OnPropertyChanged(nameof(CanTranslate));
        OnPropertyChanged(nameof(CostText));
    }

    /// <summary>The form's button.</summary>
    public async Task<bool> StartAsync() => CanTranslate && await TranslateAsync(Source!, Chosen);

    /// <summary>One press: a new version in each language, also while other runs are under way.</summary>
    public async Task<bool> TranslateAsync(CaptionVersion source, IReadOnlyList<string> languages)
    {
        if (Busy) return false;
        Note = null;
        Busy = true;
        IReadOnlyList<CaptionJob> jobs;
        try
        {
            jobs = await CaptionPress.SendAsync(id => _send(source, languages, id), Pause);
        }
        catch (AuthRequiredException)
        {
            _authRequired();
            return false;
        }
        catch (StudioApiException ex) when (ex.IsFeatureOff)
        {
            Close();
            return false;
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            Logger.Warn("caption translation refused", ex);
            Note = Refusal(ex as StudioApiException);
            return false;
        }
        finally
        {
            Busy = false;
        }

        Close();
        Note = EditNote.Ok("studio.edit.translateCaptions.started");
        await Started(jobs);
        return true;
    }

    private static EditNote Refusal(StudioApiException? ex) => ex switch
    {
        { Status: 402 } => EditNote.Fail("studio.edit.translateCaptions.noMinutes"),
        { Code: "language_cap" } => EditNote.Fail("studio.edit.translateCaptions.languageCap"),
        { Code: "language_not_offered" } => EditNote.Fail("studio.edit.translateCaptions.languageNotOffered", new LabelArg(EditLanguages.NameKey(ex.Language ?? ""))),
        { Code: "video_not_ready" } => EditNote.Fail("studio.edit.translateCaptions.notReady"),
        { Code: "source_missing" or "version_not_found" or "version_not_ready" } => EditNote.Fail("studio.captions.failed.source_missing"),
        { Code: "source_is_translation" } => EditNote.Fail("studio.captions.sourceIsTranslation"),
        // Only a server without versions refuses this: nothing was lost, and the message says what to do
        { Code: "draft_exists" } => EditNote.Fail("studio.captions.draftKept"),
        _ => EditNote.Fail("studio.edit.translateCaptions.requestFailed"),
    };
}
