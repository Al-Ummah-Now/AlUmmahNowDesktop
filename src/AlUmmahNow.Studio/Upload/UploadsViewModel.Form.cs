using System.Collections.Concurrent;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Tags;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.Upload;

/// <summary>A staged file's own text field (web batch row: titles and descriptions in English and Arabic).</summary>
public enum StagedField { TitleEn, TitleAr, DescriptionEn, DescriptionAr }

/// <summary>What the person typed or chose on one staged file: kept when "Set for all" changes (web set-values "touched").</summary>
internal sealed class StagedEdit
{
    public string? TitleEn { get; set; }
    public string? TitleAr { get; set; }
    public string? DescriptionEn { get; set; }
    public string? DescriptionAr { get; set; }
    public UploadThumbnail? Thumbnail { get; set; }

    /// <summary>The person picked or cleared the thumbnail: it wins over one found beside the file.</summary>
    public bool ThumbnailTouched { get; set; }

    public void ApplyTo(PlannedUpload plan)
    {
        // An English text typed here is the video's own again, over the file's Arabic one
        if (TitleEn != null) (plan.Title, plan.ArabicTitleFirst) = (TitleEn, false);
        if (TitleAr != null) plan.TitleAr = TitleAr;
        if (DescriptionEn != null) (plan.Description, plan.ArabicDescriptionFirst) = (DescriptionEn, false);
        if (DescriptionAr != null) plan.DescriptionAr = DescriptionAr;
        if (ThumbnailTouched) plan.Thumbnail = Thumbnail;
    }
}

/// <summary>
/// The upload form's parity with web Studio (§15): each file's titles and descriptions in both languages and its thumbnail,
/// the upload defaults (templates), the AI's category, and how the values reach the video.
/// </summary>
public sealed partial class UploadsViewModel
{
    /// <summary>Web useCategorySuggestion: asked 1.2 s after the text settles, read again every 2.5 s, for a minute at most.</summary>
    public static readonly TimeSpan SuggestAfter = TimeSpan.FromMilliseconds(1200);

    public static readonly TimeSpan SuggestPoll = TimeSpan.FromMilliseconds(2500);
    public const int SuggestMaxPolls = 24;

    private readonly Dictionary<string, StagedEdit> _edits = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<(string Path, int Position), Task<byte[]?>> _frames = new();
    private string _draftKey = CategoryFormText.NewDraftKey();
    private CancellationTokenSource? _suggesting;
    private string? _suggestedText;
    private bool _templatesAsked;
    private int _templatesGeneration;

    // What the chosen template put in the form, and what was typed for its inputs: a channel that arrives or changes later
    // refills the text the person has not changed since
    private (string TitleEn, string TitleAr, string DescriptionEn, string DescriptionAr)? _templateText;
    private IReadOnlyDictionary<string, string> _templateTyped = new Dictionary<string, string>();

    /// <summary>Sends a staged file's thumbnail to its video (the Studio's video editor route).</summary>
    public IVideoEditApi? Thumbnails { get; set; }

    /// <summary>Reads frames of the staged files (GStreamer on Linux, Media Foundation on Windows).</summary>
    public IFrameGrabber? Frames { get; set; }

    /// <summary>The account's upload defaults (Settings → Upload defaults).</summary>
    public IStudioChannelSettingsApi? TemplatesApi { get; set; }

    /// <summary>The form's AI category.</summary>
    public IUploadFormApi? FormApi { get; set; }

    /// <summary>The waits of the AI category (tests make them instant).</summary>
    public Func<TimeSpan, CancellationToken, Task> Delay { get; set; } = Task.Delay;

    [ObservableProperty] private IReadOnlyList<UploadTemplate> _templates = Array.Empty<UploadTemplate>();

    /// <summary>The account's templates could not load: the form is filled by hand (asked again on the next visit).</summary>
    [ObservableProperty] private bool _templatesFailed;

    /// <summary>The chosen template; null is "None" (filled in by hand).</summary>
    [ObservableProperty] private string? _templateId;

    /// <summary>The input variables the chosen template waits for ({{episode}} …); empty when none.</summary>
    [ObservableProperty] private IReadOnlyList<TemplateVariable> _templateInputs = Array.Empty<TemplateVariable>();

    /// <summary>Changes whenever the defaults change outside the form (a template, the AI's category): the form shows them again.</summary>
    [ObservableProperty] private int _defaultsVersion;

    /// <summary>Changes whenever a staged file's thumbnail or its problem changes.</summary>
    [ObservableProperty] private int _thumbnailsVersion;

    [ObservableProperty] private CategorySuggestion? _categorySuggestion;
    [ObservableProperty] private bool _categorySuggesting;

    /// <summary>The category is the AI's choice, not confirmed by a person yet.</summary>
    [ObservableProperty] private bool _categoryAiApplied;

    /// <summary>A person picked the category (by hand or from a template): the AI never changes it again.</summary>
    [ObservableProperty] private bool _categoryTouched;

    private readonly Dictionary<string, string> _thumbnailProblems = new(StringComparer.Ordinal);

    /// <summary>features.aiCategorySuggest: no AI hint when off.</summary>
    public bool AiCategoryOn => _shell.Features.IsOn(UserFeatures.AiCategorySuggest);

    /// <summary>A <c>studio.upload.thumbnail.*</c> key: why the image picked for this file was not taken.</summary>
    public string? ThumbnailProblemOf(string path) => _thumbnailProblems.GetValueOrDefault(path);

    public PlannedUpload? StagedFile(string path) => Staged.FirstOrDefault(s => s.FilePath == path);

    /// <summary>One staged file's own text; kept when "Set for all" changes.</summary>
    public void EditStaged(string path, StagedField field, string value)
    {
        var plan = StagedFile(path);
        if (plan == null) return;
        if (!_edits.TryGetValue(path, out var edit)) _edits[path] = edit = new StagedEdit();
        var text = field is StagedField.TitleEn or StagedField.TitleAr ? value.Trim() : value;
        switch (field)
        {
            case StagedField.TitleEn: edit.TitleEn = text; break;
            case StagedField.TitleAr: edit.TitleAr = text; break;
            case StagedField.DescriptionEn: edit.DescriptionEn = text; break;
            default: edit.DescriptionAr = text; break;
        }

        edit.ApplyTo(plan);
        // The same list: the rows are not drawn again, so the field being typed in keeps its focus
        OnPropertyChanged(nameof(Staged));
        OnPropertyChanged(nameof(CanStart));
        TellTagField();
        if (ReferenceEquals(plan, Staged.FirstOrDefault())) AskCategorySoon();
    }

    /// <summary>The frame at <paramref name="position"/> percent of a staged file (read once per run); null when it can't be read.</summary>
    public Task<byte[]?> FrameOf(string path, int position) =>
        Frames is not { } frames
            ? Task.FromResult<byte[]?>(null)
            : _frames.GetOrAdd((path, position), key => ReadFrame(frames, key.Path, key.Position));

    /// <summary>
    /// The staged file's middle frame, which gives an own image the shape it must have; null when it can't be read, or not
    /// soon. Windows can hold its first read of a video for a minute, and a picked image must not wait for that: the server
    /// checks the shape too.
    /// </summary>
    public async Task<byte[]?> MiddleFrameOf(string path)
    {
        var reading = FrameOf(path, 50);
        return await Task.WhenAny(reading, Task.Delay(MiddleFrameWait)) == reading ? await reading : null;
    }

    internal TimeSpan MiddleFrameWait { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>How long a read keeps the others waiting: one that is stuck must not stop every later frame.</summary>
    internal TimeSpan FrameTurn { get; set; } = TimeSpan.FromSeconds(15);

    // Two decoders at a time: five frames of every staged file would otherwise decode at once
    private static readonly SemaphoreSlim FrameTurns = new(2);

    private async Task<byte[]?> ReadFrame(IFrameGrabber frames, string path, int position)
    {
        await FrameTurns.WaitAsync().ConfigureAwait(false);
        // Never on the UI thread: a system media call can hold its caller
        var reading = Task.Run(() => frames.FrameAsync(path, position / 100.0, ThumbnailRules.FrameWidth));
        _ = LeaveFrameTurn(reading, FrameTurn);
        try
        {
            return await reading.ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or NotSupportedException)
        {
            Logger.Warn("a frame of a staged file could not be read", ex);
            return null;
        }
    }

    /// <summary>The next read starts when this one ends or has had its time; a late frame is still shown when it comes.</summary>
    private static async Task LeaveFrameTurn(Task reading, TimeSpan limit)
    {
        if (await Task.WhenAny(reading, Task.Delay(limit)).ConfigureAwait(false) != reading) Logger.Warn("a frame of a staged file is slow to read");
        FrameTurns.Release();
    }

    private readonly Dictionary<string, int> _thumbnailAsks = new(StringComparer.Ordinal);

    /// <summary>A frame can come long after it was asked for; only the last thing asked for counts.</summary>
    private int AskThumbnail(string path) => _thumbnailAsks[path] = _thumbnailAsks.GetValueOrDefault(path) + 1;

    /// <summary>The file's thumbnail is its frame at <paramref name="position"/> percent.</summary>
    public async Task PickFrameAsync(string path, int position)
    {
        var ask = AskThumbnail(path);
        var bytes = await FrameOf(path, position);
        if (ask != _thumbnailAsks[path]) return;
        if (bytes == null)
        {
            SetThumbnail(path, null, "studio.upload.thumbnail.frameFailed");
            return;
        }

        SetThumbnail(path, new UploadThumbnail
        {
            Kind = ThumbnailKind.Frame,
            Position = position,
            FileName = $"frame-{position}.jpg",
            ContentType = "image/jpeg",
            Bytes = bytes,
        }, null);
    }

    /// <summary>
    /// The file's thumbnail is an image of the uploader's: JPEG, PNG or WebP, at most 2 MB, at least 320×180, in the video's
    /// shape (from its middle frame, when it can be read).
    /// </summary>
    public async Task PickImageAsync(string path, string fileName, byte[] bytes)
    {
        var ask = AskThumbnail(path);
        var middle = await MiddleFrameOf(path);
        if (ask != _thumbnailAsks[path]) return;
        var video = middle == null ? null : ThumbnailRules.ImageSize(middle);
        if (ThumbnailRules.Problem(bytes, video, out var type) is { } problem)
        {
            SetThumbnail(path, StagedFile(path)?.Thumbnail, problem);
            return;
        }

        SetThumbnail(path, new UploadThumbnail { Kind = ThumbnailKind.Custom, FileName = Path.GetFileName(fileName), ContentType = type, Bytes = bytes }, null);
    }

    /// <summary>An image file picked for a staged file: one over 2 MB is refused before it is read.</summary>
    public async Task PickImageFileAsync(string path, string imagePath)
    {
        byte[] bytes;
        try
        {
            if (new FileInfo(imagePath).Length > ThumbnailRules.MaxBytes)
            {
                SetThumbnail(path, StagedFile(path)?.Thumbnail, "studio.upload.thumbnail.tooLarge");
                return;
            }

            bytes = await File.ReadAllBytesAsync(imagePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Logger.Warn("a picked thumbnail could not be read", ex);
            SetThumbnail(path, StagedFile(path)?.Thumbnail, "studio.upload.thumbnail.invalidType");
            return;
        }

        await PickImageAsync(path, imagePath, bytes);
    }

    /// <summary>Back to the thumbnail the server makes.</summary>
    public void ClearThumbnail(string path)
    {
        AskThumbnail(path);
        SetThumbnail(path, null, null);
    }

    private void SetThumbnail(string path, UploadThumbnail? thumbnail, string? problem)
    {
        if (StagedFile(path) is not { } plan) return;
        if (!_edits.TryGetValue(path, out var edit)) _edits[path] = edit = new StagedEdit();
        edit.Thumbnail = thumbnail;
        edit.ThumbnailTouched = true;
        plan.Thumbnail = thumbnail;
        if (problem == null) _thumbnailProblems.Remove(path);
        else _thumbnailProblems[path] = problem;
        ThumbnailsVersion++;
    }

    // Initiate and finish

    /// <summary>
    /// The engine's initiate for one file: the title the server keeps (<see cref="PlannedUpload.PrimaryTitle"/>) with both languages, the
    /// description likewise, and the visibility. A scheduled video and a draft start private.
    /// </summary>
    public static UploadSpec SpecFor(PlannedUpload plan, string channelId)
    {
        var titleEn = plan.Title.Trim();
        var titleAr = plan.TitleAr.Trim();
        var descriptionEn = plan.Description.Trim();
        var descriptionAr = plan.DescriptionAr.Trim();
        var scheduled = plan.PublishAt != null;
        var draft = plan.Visibility == UploadVisibility.Draft && !scheduled;
        return new UploadSpec
        {
            FilePath = plan.FilePath,
            Title = plan.PrimaryTitle,
            Description = plan.PrimaryDescription is { Length: > 0 } description ? description : null,
            TitleLocalized = Pair(titleEn, titleAr),
            DescriptionLocalized = Pair(descriptionEn, descriptionAr),
            ChannelId = channelId,
            // Scheduled videos stay private until the scheduler publishes them.
            IsPublic = plan.Visibility == UploadVisibility.Public && !scheduled,
            Visibility = scheduled || draft ? "private" : UploadWire.Visibility(plan.Visibility),
            IsDraft = draft,
            Tags = plan.Tags,
            Category = plan.Category,
            Priority = 0,
        };
    }

    private static Dictionary<string, string> Pair(string en, string ar)
    {
        var pair = new Dictionary<string, string>();
        if (en.Length > 0) pair["en"] = en;
        if (ar.Length > 0) pair["ar"] = ar;
        return pair;
    }

    /// <summary>What is left for once the video exists (null: nothing); the thumbnail's bytes are kept until then.</summary>
    private FinishStep? FinishFor(PlannedUpload plan, string channelId, string uploadId)
    {
        var step = new FinishStep
        {
            ChannelId = channelId,
            Language = plan.Language,
            Format = plan.Format == UploadFormat.Auto ? null : UploadWire.Format(plan.Format),
            CommentSettings = plan.Comments is { } c ? UploadWire.Comments(c) : null,
            PlaylistIds = plan.PlaylistIds.ToList(),
            PublishAt = plan.PublishAt,
            TimeZone = plan.TimeZone,
        };
        if (plan.Thumbnail is { } thumbnail && KeepThumbnail(uploadId, thumbnail) is { } file)
        {
            step.ThumbnailFile = file;
            step.ThumbnailName = thumbnail.FileName;
            step.ThumbnailType = thumbnail.ContentType;
        }

        AddSidecarParts(step, plan);
        AddTranscribeParts(step, plan);
        return HasTranscribeParts(step) || step.Language != null || step.Format != null || step.CommentSettings != null || step.ThumbnailFile != null || step.PlaylistIds.Count > 0 || step.PublishAt != null
            || step.Captions.Count > 0 || step.Chapters != null
            ? step
            : null;
    }

    /// <summary>The largest caption file the server takes as a subtitle track.</summary>
    public const int MaxCaptionBytes = CaptionText.MaxBytes;

    /// <summary>How long chapters wait for the video to be processed before they are given up.</summary>
    public static readonly TimeSpan ChaptersWait = TimeSpan.FromHours(12);

    /// <summary>How often a video that is still being processed is asked about again.</summary>
    public static readonly TimeSpan ProcessingPoll = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Sends the caption files beside the video as its subtitle tracks. A file that is gone, too large or refused (its type,
    /// size, cues or language) is left out and said so; anything else is tried again with the rest.
    /// </summary>
    private async Task SendCaptionsAsync(FinishSteps steps, FinishStep step, string videoId)
    {
        foreach (var caption in step.Captions.ToList())
        {
            byte[]? bytes = null;
            var leftOut = false;
            try
            {
                bytes = await Task.Run(() => System.Text.Encoding.UTF8.GetBytes(CaptionText.Read(caption.Path))).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException)
            {
                Logger.Warn("a caption file beside a video could not be read", ex);
            }

            if (bytes == null)
            {
                _atTick.Enqueue(() => ErrorKey = "studio.upload.sidecar.captionLeftOut");
                leftOut = true;
            }
            else if (Thumbnails is { } api)
            {
                try
                {
                    await api.UploadSubtitleAsync(step.ChannelId, videoId, caption.Language, false, Path.GetFileName(caption.Path), bytes).ConfigureAwait(false);
                }
                catch (StudioApiException ex) when (ex.Status is 400 or 409 or 413 or 415 or 422)
                {
                    Logger.Warn("a caption file was refused", ex);
                    _atTick.Enqueue(() => ErrorKey = "studio.upload.sidecar.captionLeftOut");
                    leftOut = true;
                }
            }

            // The translation was to be made from it: there is nothing to translate from
            if (leftOut && step.TranslateFrom == caption.Language)
            {
                step.TranslateFrom = null;
                step.TranslateTo.Clear();
            }

            step.Captions.Remove(caption);
            steps.Save();
        }
    }

    /// <summary>
    /// Saves the chapters beside the video once the server knows its length (it checks them against it). False while the
    /// video is still being processed: the step waits and asks again. Chapters the server would refuse are left out.
    /// </summary>
    private async Task<bool> SendChaptersAsync(FinishSteps steps, FinishStep step, string videoId)
    {
        if (Thumbnails is not { } api || step.Chapters is not { } text)
        {
            step.Chapters = null;
            return true;
        }

        var video = await api.VideoForEditAsync(step.ChannelId, videoId).ConfigureAwait(false);
        var duration = (int)Math.Floor(video.DurationSeconds);
        if (duration <= 0)
        {
            var now = _now();
            step.WaitingSince ??= now;
            if (now - step.WaitingSince.Value < ChaptersWait)
            {
                step.NotBefore = now + ProcessingPoll;
                steps.Save();
                return false;
            }

            Logger.Warn("chapters given up: the video was not processed in time");
            _atTick.Enqueue(() => ErrorKey = "studio.upload.sidecar.chaptersLeftOut");
            step.Chapters = null;
            steps.Save();
            return true;
        }

        var (chapters, errors) = Videos.ChapterText.Parse(text, duration);
        if (errors.Count > 0 || chapters.Count == 0)
        {
            Logger.Warn($"chapters left out: {errors.Count} problems");
            _atTick.Enqueue(() => ErrorKey = "studio.upload.sidecar.chaptersLeftOut");
        }
        else
        {
            try
            {
                await api.SaveChaptersAsync(step.ChannelId, videoId, chapters, "imported").ConfigureAwait(false);
            }
            catch (StudioApiException ex) when (ex.Status is 400 or 422)
            {
                Logger.Warn("chapters were refused", ex);
                _atTick.Enqueue(() => ErrorKey = "studio.upload.sidecar.chaptersLeftOut");
            }
        }

        step.Chapters = null;
        step.WaitingSince = step.NotBefore = null;
        steps.Save();
        return true;
    }

    private string? KeepThumbnail(string uploadId, UploadThumbnail thumbnail)
    {
        try
        {
            var dir = Path.Combine(_stateDir, "thumbnails");
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, uploadId + (thumbnail.ContentType switch { "image/png" => ".png", "image/webp" => ".webp", _ => ".jpg" }));
            File.WriteAllBytes(file, thumbnail.Bytes);
            return file;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Logger.Warn("a thumbnail was not kept for its upload", ex);
            ErrorKey = "studio.upload.thumbnailFailed";
            return null;
        }
    }

    /// <summary>
    /// Sends the kept thumbnail. The server refusing the image (its type, size or shape) drops it and says so; anything else
    /// is tried again with the rest.
    /// </summary>
    private async Task SendThumbnailAsync(FinishSteps steps, FinishStep step, string videoId)
    {
        var file = step.ThumbnailFile!;
        byte[]? bytes = null;
        try
        {
            bytes = await File.ReadAllBytesAsync(file).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Logger.Warn("a kept thumbnail is gone", ex);
        }

        if (bytes != null && Thumbnails is { } api)
        {
            try
            {
                await api.UploadThumbnailAsync(step.ChannelId, videoId, step.ThumbnailName ?? Path.GetFileName(file), step.ThumbnailType ?? "image/jpeg", bytes).ConfigureAwait(false);
            }
            catch (StudioApiException ex) when (ex.Status is 400 or 413 or 415 or 422)
            {
                Logger.Warn("the thumbnail was refused", ex);
                _atTick.Enqueue(() => ErrorKey = "studio.upload.thumbnailFailed");
            }
        }

        step.ThumbnailFile = step.ThumbnailName = step.ThumbnailType = null;
        steps.Save();
        try
        {
            File.Delete(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Logger.Warn("a sent thumbnail was not removed", ex);
        }
    }

    // Upload defaults (templates)

    /// <summary>Loads the account's templates once; the default one fills the form (web TemplateSelector).</summary>
    public async Task LoadTemplatesAsync()
    {
        if (_templatesAsked || TemplatesApi is not { } api) return;
        _templatesAsked = true;
        var generation = _templatesGeneration;
        try
        {
            var list = await api.TemplatesAsync();
            if (generation != _templatesGeneration) return;
            TemplatesFailed = false;
            Templates = list.Templates;
            if (list.DefaultId is { } id && TemplateId == null && list.Templates.Any(t => t.Id == id)) SelectTemplate(id);
        }
        catch (AuthRequiredException)
        {
            if (generation != _templatesGeneration) return;
            _templatesAsked = false;
            _shell.ReportAuthRequired();
        }
        catch (StudioApiException ex)
        {
            if (generation != _templatesGeneration) return;
            _templatesAsked = false;
            TemplatesFailed = true;
            Logger.Warn("upload defaults did not load", ex);
        }
    }

    /// <summary>
    /// Chooses a template: one with input variables waits for them (<see cref="TemplateInputs"/>, then
    /// <see cref="ApplyTemplate"/>); "None" (null) empties the form as the web does.
    /// </summary>
    public void SelectTemplate(string? id)
    {
        TemplateId = id;
        _templateText = null;
        if (id == null || Templates.FirstOrDefault(t => t.Id == id) is not { } template)
        {
            TemplateId = null;
            TemplateInputs = Array.Empty<TemplateVariable>();
            Defaults.TitlePattern = TitlePatterns.Default;
            Defaults.TitlePatternAr = "";
            Defaults.Description = "";
            Defaults.DescriptionAr = "";
            Defaults.Tags = new List<string>();
            TagField.Set(Defaults.Tags);
            Defaults.Category = null;
            Defaults.Visibility = UploadVisibility.Public;
            Defaults.Language = "en";
            CategoryTouched = false;
            CategoryAiApplied = false;
            DefaultsChanged();
            return;
        }

        TemplateInputs = UploadTemplateFill.InputsOf(template);
        if (TemplateInputs.Count == 0) ApplyTemplate(new Dictionary<string, string>());
    }

    /// <summary>Fills the form from the chosen template, with what was typed for its input variables.</summary>
    public void ApplyTemplate(IReadOnlyDictionary<string, string> inputs)
    {
        if (Templates.FirstOrDefault(t => t.Id == TemplateId) is not { } template) return;
        var values = FillTemplate(template, inputs);
        TemplateInputs = Array.Empty<TemplateVariable>();
        var d = Defaults;
        if (values.TitleEn.Trim().Length > 0) d.TitlePattern = values.TitleEn;
        if (values.TitleAr.Trim().Length > 0) d.TitlePatternAr = values.TitleAr;
        if (values.DescriptionEn.Length > 0) d.Description = values.DescriptionEn;
        if (values.DescriptionAr.Length > 0) d.DescriptionAr = values.DescriptionAr;
        if (values.Tags.Count > 0) d.Tags = values.Tags.ToList();
        if (values.Visibility is { } visibility) d.Visibility = visibility;
        if (values.Language is { } language && StudioCatalog.Languages.Contains(language)) d.Language = language;
        // A template's category is the uploader's choice
        if (values.Category is { } category && StudioCatalog.Categories.Contains(category))
        {
            d.Category = category;
            CategoryTouched = true;
            CategoryAiApplied = false;
        }

        _templateTyped = new Dictionary<string, string>(inputs);
        _templateText = (d.TitlePattern, d.TitlePatternAr, d.Description, d.DescriptionAr);
        DefaultsChanged();
    }

    /// <summary>
    /// The channel arrived after the template filled the form (it loads after the account), or another channel became
    /// active: its name goes into the template's text, except where the person has changed that text since.
    /// </summary>
    private void RefillTemplateText()
    {
        if (_templateText is not { } was || TemplateInputs.Count > 0 || Templates.FirstOrDefault(t => t.Id == TemplateId) is not { } template) return;
        var values = FillTemplate(template, _templateTyped);
        var d = Defaults;
        var changed = false;

        string Refill(string now, string before, string filled, bool usable)
        {
            if (now != before || !usable || now == filled) return now;
            changed = true;
            return filled;
        }

        d.TitlePattern = Refill(d.TitlePattern, was.TitleEn, values.TitleEn, values.TitleEn.Trim().Length > 0);
        d.TitlePatternAr = Refill(d.TitlePatternAr, was.TitleAr, values.TitleAr, values.TitleAr.Trim().Length > 0);
        d.Description = Refill(d.Description, was.DescriptionEn, values.DescriptionEn, values.DescriptionEn.Length > 0);
        d.DescriptionAr = Refill(d.DescriptionAr, was.DescriptionAr, values.DescriptionAr, values.DescriptionAr.Length > 0);
        _templateText = (d.TitlePattern, d.TitlePatternAr, d.Description, d.DescriptionAr);
        if (changed) DefaultsChanged();
    }

    private TemplateValues FillTemplate(UploadTemplate template, IReadOnlyDictionary<string, string> inputs)
    {
        var channel = _shell.ActiveChannel;
        return UploadTemplateFill.Apply(template, new TemplateContext
        {
            // A channel saved without a name is still known by its handle
            ChannelName = channel?.Name.Trim() is { Length: > 0 } name ? name : channel?.Handle?.Trim() is { Length: > 0 } handle ? "@" + handle.TrimStart('@') : "",
            ChannelNameLocalized = channel?.NameLocalized ?? new Dictionary<string, string>(),
            UploaderName = _shell.ActiveAccount?.DisplayName ?? _shell.ActiveAccount?.Email ?? "",
            Inputs = inputs,
        }, _now().LocalDateTime);
    }

    private void DefaultsChanged()
    {
        if (!TagField.Tags.SequenceEqual(Defaults.Tags)) TagField.Set(Defaults.Tags);
        DefaultsVersion++;
        ApplyDefaults();
        OnPropertyChanged(nameof(ScheduleIsTooSoon));
    }

    // Tags

    /// <summary>The tags set for all the files, with what is suggested.</summary>
    public TagFieldViewModel TagField { get; }

    /// <summary>The server's tag suggestions; without them the field has none.</summary>
    public ITagsApi? TagsApi
    {
        get => TagField.Api;
        set => TagField.Api = value;
    }

    private TagFieldViewModel NewTagField()
    {
        var field = new TagFieldViewModel(null, () => _shell.ActiveChannel?.Id);
        field.Edited += (_, _) =>
        {
            if (ErrorKey is "studio.tags.tooLong" or "studio.tags.tooMany") ErrorKey = null;
            if (field.Tags.SequenceEqual(Defaults.Tags)) return;
            Defaults.Tags = field.Tags.ToList();
            ApplyDefaults();
        };
        return field;
    }

    /// <summary>One file's own words give "From this video"; tags for several files come from no one of them.</summary>
    private void TellTagField() => TagField.SetVideo(Staged.Count != 1 ? null : new VideoTagText
    {
        TitleEn = Staged[0].Title,
        TitleAr = Staged[0].TitleAr,
        DescriptionEn = Staged[0].Description ?? "",
        DescriptionAr = Staged[0].DescriptionAr ?? "",
    });

    // The AI's category

    /// <summary>A person chose the category (null clears it): the AI's suggestion never changes it again.</summary>
    public void PickCategory(string? category)
    {
        Defaults.Category = string.IsNullOrEmpty(category) ? null : category;
        CategoryTouched = true;
        CategoryAiApplied = false;
        ApplyDefaults();
    }

    /// <summary>
    /// What the AI reads: the first staged file's titles (the batch's subject) with the descriptions and tags set for all.
    /// </summary>
    public CategoryFormText CategoryText()
    {
        var first = Staged.FirstOrDefault();
        return new CategoryFormText
        {
            TitleEn = first?.Title ?? "",
            TitleAr = first?.TitleAr ?? "",
            DescriptionEn = first?.Description ?? Defaults.Description,
            DescriptionAr = first?.DescriptionAr ?? Defaults.DescriptionAr,
            Tags = Defaults.Tags,
        };
    }

    /// <summary>Asks for the AI's category once the text settles; never blocks the upload.</summary>
    private void AskCategorySoon()
    {
        if (FormApi is not { } api || !AiCategoryOn || CategoryTouched || Staged.Count == 0 || _shell.ActiveChannel is not { } channel) return;
        var text = CategoryText();
        if (text.IsEmpty || text.Key == _suggestedText) return;
        _suggestedText = text.Key;
        _suggesting?.Cancel();
        var cancel = _suggesting = new CancellationTokenSource();
        _ = SuggestAsync(api, channel.Id, text, cancel.Token);
    }

    private async Task SuggestAsync(IUploadFormApi api, string channelId, CategoryFormText text, CancellationToken cancel)
    {
        try
        {
            await Delay(SuggestAfter, cancel);
            CategorySuggesting = true;
            var answer = await api.SuggestCategoryAsync(channelId, _draftKey, text, cancel);
            for (var polls = 0; answer is { Status: "pending" } && polls < SuggestMaxPolls; polls++)
            {
                await Delay(SuggestPoll, cancel);
                answer = await api.DraftCategoryAsync(channelId, _draftKey, cancel);
            }

            if (cancel.IsCancellationRequested) return;
            CategorySuggesting = false;
            if (answer is { Status: not "pending" }) ApplySuggestion(answer);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is StudioApiException or AuthRequiredException or RateLimitedException)
        {
            // No answer just means "pick by hand"
            Logger.Info("no category suggestion: " + ex.Message);
            if (!cancel.IsCancellationRequested) CategorySuggesting = false;
        }
    }

    /// <summary>
    /// Web applySuggestion: only an empty or AI-filled category follows the AI. A confident suggestion is preselected; a
    /// low-confidence one clears a stale AI preselection (its options are offered instead).
    /// </summary>
    public void ApplySuggestion(CategorySuggestion suggestion)
    {
        CategorySuggestion = suggestion;
        if (suggestion.Status != "done" || CategoryTouched) return;
        if (Defaults.Category != null && !CategoryAiApplied) return;
        if (suggestion.Preselect is { } preselect && StudioCatalog.Categories.Contains(preselect))
        {
            Defaults.Category = preselect;
            CategoryAiApplied = true;
        }
        else if (CategoryAiApplied)
        {
            Defaults.Category = null;
            CategoryAiApplied = false;
        }
        else
        {
            return;
        }

        DefaultsVersion++;
        ApplyDefaults();
    }

    /// <summary>The AI's other choices worth offering: known categories, best first, up to three (web suggestionOptions).</summary>
    public IReadOnlyList<CategoryScore> SuggestionOptions =>
        CategorySuggestion is { Status: "done" } s ? s.Options.Where(o => StudioCatalog.Categories.Contains(o.Category)).Take(3).ToList() : Array.Empty<CategoryScore>();

    /// <summary>The AI's confidence in the category it chose, in percent; null when the category is not the AI's.</summary>
    public int? SuggestionPercent =>
        CategoryAiApplied && CategorySuggestion is { Confidence: double c } s && s.Preselect == Defaults.Category ? (int)Math.Round(c * 100) : null;

    partial void OnCategorySuggestionChanged(CategorySuggestion? value)
    {
        OnPropertyChanged(nameof(SuggestionOptions));
        OnPropertyChanged(nameof(SuggestionPercent));
    }

    partial void OnCategoryAiAppliedChanged(bool value) => OnPropertyChanged(nameof(SuggestionPercent));

    /// <summary>A new channel or account: a new form key, and the AI is asked again.</summary>
    private void ResetForm()
    {
        _suggesting?.Cancel();
        TagField.ChannelChanged();
        _draftKey = CategoryFormText.NewDraftKey();
        _suggestedText = null;
        CategorySuggestion = null;
        CategorySuggesting = false;
        if (CategoryAiApplied)
        {
            Defaults.Category = null;
            CategoryAiApplied = false;
            DefaultsVersion++;
        }
    }
}
