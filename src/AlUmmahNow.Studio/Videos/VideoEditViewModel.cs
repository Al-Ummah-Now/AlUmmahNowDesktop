using System.Text.RegularExpressions;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Collaborations;
using AlUmmahNow.Studio.Tags;
using AlUmmahNow.Studio.Upload;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.Videos;

public enum EditVisibility { Public, Unlisted, Private }

/// <summary>A playlist of the channel and whether this video is in it.</summary>
public sealed record PlaylistTick(StudioPlaylist Playlist, bool Contains);

/// <summary>
/// One video's editor, as web Studio's edit page (components/videoEdit, studio/editor): titles and descriptions in
/// English and Arabic with Translate, the caption title suggestion, thumbnail, tags, category with the AI's
/// suggestion, playlists, visibility (or the premiere that holds it), comments, offline downloads, Short or video,
/// and the sections that act on their own: schedule, captions, audio tracks and the share kit.
/// The page has one Save: it is on while something changed, open chapter edits among it, and stores all of it. Back asks
/// before dropping changes.
/// </summary>
public sealed partial class VideoEditViewModel : ObservableObject, IDisposable
{
    public static readonly TimeSpan SuggestionPoll = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan ProcessingPoll = TimeSpan.FromSeconds(15);

    /// <summary>The largest custom thumbnail (2 MB).</summary>
    public const int MaxThumbnailBytes = 2 * 1024 * 1024;

    private readonly VideoEditContext _ctx;
    private readonly IStudioApi _studio;
    private readonly IStudioBulkApi? _bulk;
    private VideoEditData? _data;
    private string _initialTitleEn = "";
    private string _initialTitleAr = "";
    private string _initialDescriptionEn = "";
    private string _initialDescriptionAr = "";
    private EditVisibility _initialVisibility;
    private string _initialComments = "on";
    private string _initialFormat = "auto";
    private string _initialCategory = "";
    private bool? _channelDefaultDownloads;
    private bool _allowDownloadsDirty;
    private bool _acceptedSuggestion;
    private bool _suggestionStarted;
    private string _selectedThumbnail = "";
    private Dictionary<string, bool> _contains = new();

    [ObservableProperty] private bool _isLoading = true;
    [ObservableProperty] private string? _loadErrorKey;
    [ObservableProperty] private string _titleEn = "";
    [ObservableProperty] private string _titleAr = "";
    [ObservableProperty] private string _descriptionEn = "";
    [ObservableProperty] private string _descriptionAr = "";
    [ObservableProperty] private string _thumbnailUrl = "";
    [ObservableProperty] private EditVisibility _visibility;
    [ObservableProperty] private string _commentSettings = "on";
    [ObservableProperty] private bool _allowDownloads = true;
    [ObservableProperty] private string _format = "auto";

    /// <summary>"" when none.</summary>
    [ObservableProperty] private string _category = "";
    [ObservableProperty] private bool _categoryAiApplied;
    [ObservableProperty] private bool _categoryTouched;
    [ObservableProperty] private CategorySuggestion? _categorySuggestion;

    [ObservableProperty] private bool _hasChanges;
    [ObservableProperty] private bool _isSaving;

    /// <summary>What Save last said (an error, or a success while the page stays).</summary>
    [ObservableProperty] private EditNote? _feedback;

    /// <summary>The server asked for the creator terms first.</summary>
    [ObservableProperty] private bool _termsRequired;

    // Translate
    [ObservableProperty] private string? _translating;
    [ObservableProperty] private IReadOnlyDictionary<string, EditNote> _translateNotes = new Dictionary<string, EditNote>();

    // Caption title suggestion
    [ObservableProperty] private bool? _suggestionReady;
    [ObservableProperty] private TitlePair? _suggestionPair;
    [ObservableProperty] private bool _suggestionHidden;
    [ObservableProperty] private bool _suggestionBusy;
    [ObservableProperty] private EditText? _suggestionNote;

    // Thumbnail
    [ObservableProperty] private string? _customThumbnail;
    [ObservableProperty] private bool _thumbnailUploading;
    [ObservableProperty] private string? _thumbnailErrorKey;

    // Playlists
    [ObservableProperty] private IReadOnlyList<PlaylistTick> _playlists = Array.Empty<PlaylistTick>();
    [ObservableProperty] private bool _playlistsLoaded;
    [ObservableProperty] private string? _playlistBusy;
    [ObservableProperty] private EditNote? _playlistNote;

    // Premiere and processing
    [ObservableProperty] private DateTimeOffset? _premiereAt;
    [ObservableProperty] private string? _processingStatus;
    [ObservableProperty] private string? _processingTranscode;
    [ObservableProperty] private string? _failureReason;
    [ObservableProperty] private string? _failureRecovery;
    [ObservableProperty] private bool _reprocessing;
    [ObservableProperty] private IReadOnlyList<EditText> _processingNotice = Array.Empty<EditText>();

    /// <param name="listed">The video as the list shows it, until its stored settings are read.</param>
    public VideoEditViewModel(VideoEditContext context, IStudioApi studio, StudioVideo listed)
    {
        _ctx = context;
        _studio = studio;
        _bulk = studio as IStudioBulkApi;
        Listed = listed;
        TagField = new TagFieldViewModel(context.Api as ITagsApi, () => context.ChannelId, context.Delay);
        TagField.Edited += (_, _) => Edited();
        Schedule = new VideoScheduleViewModel(context, () => Visibility == EditVisibility.Public);
        Subtitles = new SubtitlesViewModel(context);
        Audio = new AudioTracksViewModel(context);
        Chapters = new ChaptersViewModel(context);
        Chapters.Edited += (_, _) => ChaptersEdited();
        ShareKit = new ShareKitViewModel(context);
        if (context.Services.Collaborations is { } collaborations && context.FeatureOn(UserFeatures.Collaborations) && context.Can("video.edit"))
        {
            Collaborators = new CollaboratorsViewModel(collaborations, context.ChannelId, new CreditedItem(context.VideoId), authRequired: context.AuthRequired, delay: context.Delay);
            Collaborators.Edited += (_, _) => CollaboratorsEdited();
        }
    }

    public VideoEditContext Context => _ctx;
    public StudioVideo Listed { get; }
    public string VideoId => _ctx.VideoId;
    public VideoEditData? Data => _data;
    /// <summary>The tags, what is typed of the next one, and what is suggested.</summary>
    public TagFieldViewModel TagField { get; }

    public VideoScheduleViewModel Schedule { get; }
    public SubtitlesViewModel Subtitles { get; }
    public AudioTracksViewModel Audio { get; }
    public ChaptersViewModel Chapters { get; }
    public ShareKitViewModel ShareKit { get; }

    /// <summary>The channels named on the video; null while the feature is off or for a role that cannot edit.</summary>
    public CollaboratorsViewModel? Collaborators { get; }

    /// <summary>The page's confirm dialog.</summary>
    public Func<ConfirmRequest, Task<bool>>? Confirm
    {
        get => _ctx.Confirm;
        set => _ctx.Confirm = value;
    }

    /// <summary>Saved: the page goes back to the list.</summary>
    public event EventHandler<VideoEditData?>? Saved;

    /// <summary>Save stopped at the chapters (one is wrong, or they were not stored): the page shows them.</summary>
    public event EventHandler? ChaptersRefused;

    /// <summary>Save stopped at the channels named on the video: the page shows them.</summary>
    public event EventHandler? CollaboratorsRefused;

    /// <summary>"Upload again" on a video whose file must be sent again.</summary>
    public event EventHandler? UploadAgainRequested;

    public bool InlineTranslateOn => _ctx.FeatureOn(UserFeatures.InlineTranslate);
    public bool OfflineDownloadsOn => _ctx.FeatureOn(UserFeatures.OfflineDownloads);
    public bool AiCategoryOn => _ctx.FeatureOn(UserFeatures.AiCategorySuggest);

    /// <summary>Waiting for its premiere: the premiere opens it, so no visibility and no schedule here.</summary>
    public string? HeldBy => _data?.PremiereStreamId;

    public bool Held => HeldBy != null;

    public async Task LoadAsync()
    {
        IsLoading = true;
        LoadErrorKey = null;
        try
        {
            var data = await _ctx.Api.VideoForEditAsync(_ctx.ChannelId, _ctx.VideoId, _ctx.Closing.Token);
            Apply(data);
        }
        catch (Exception ex) when (_ctx.Expired(ex))
        {
            return;
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            VideoEditContext.Logger.Warn("video editor load failed", ex);
            LoadErrorKey = ex is StudioApiException { Status: 403 } ? "studio.videos.notAllowed" : ex is StudioApiException { Status: null } ? "studio.error.offline" : "studio.edit.loadFailed";
            return;
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            IsLoading = false;
        }

        _ = Background(LoadChannelDefaultAsync);
        _ = Background(LoadCategorySuggestionAsync);
        _ = Background(LoadPlaylistsAsync);
        _ = Background(LoadPremiereAsync);
        _ = Background(Schedule.LoadAsync);
        _ = Background(Subtitles.LoadAsync);
        _ = Background(Audio.LoadAsync);
        _ = Background(Chapters.LoadAsync);
        _ = Background(ShareKit.LoadAsync);
        if (Collaborators != null) _ = Background(Collaborators.LoadAsync);
        StartTitleSuggestion();
        _ = _ctx.PollAsync(ProcessingPoll, () => ProcessingStatus == "processing", RefreshProcessingAsync);
    }

    private async Task Background(Func<Task> load)
    {
        try
        {
            await load();
        }
        catch (Exception ex) when (_ctx.Expired(ex))
        {
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or OperationCanceledException)
        {
            VideoEditContext.Logger.Warn("video editor section not loaded", ex);
        }
    }

    private bool _applying;

    private void Apply(VideoEditData data)
    {
        _applying = true;
        _data = data;
        _initialTitleEn = Pick(data.TitleLocalized, "en", data.Title);
        _initialTitleAr = Pick(data.TitleLocalized, "ar", "");
        _initialDescriptionEn = Pick(data.DescriptionLocalized, "en", data.Description);
        _initialDescriptionAr = Pick(data.DescriptionLocalized, "ar", "");
        _initialVisibility = data.IsPublic ? EditVisibility.Public : data.IsUnlisted ? EditVisibility.Unlisted : EditVisibility.Private;
        _initialComments = EditMetadata.CommentChoice(data.CommentSettings);
        _initialFormat = EditMetadata.FormatChoice(data.Format);
        _initialCategory = EditMetadata.ParseCategory(data.Category);
        _selectedThumbnail = data.ThumbnailUrl;

        TitleEn = _initialTitleEn;
        TitleAr = _initialTitleAr;
        DescriptionEn = _initialDescriptionEn;
        DescriptionAr = _initialDescriptionAr;
        ThumbnailUrl = data.ThumbnailUrl;
        Visibility = _initialVisibility;
        CommentSettings = _initialComments;
        AllowDownloads = EffectiveInitialAllowDownloads;
        Format = _initialFormat;
        TagField.Set(data.Tags);
        Category = _initialCategory;
        CategoryAiApplied = _initialCategory.Length > 0 && data.CategorySource == "ai";
        CategoryTouched = _initialCategory.Length > 0 && data.CategorySource != "ai";
        ProcessingStatus = data.StudioStatus;
        ProcessingTranscode = data.StudioTranscode;
        FailureReason = data.FailureReason;
        FailureRecovery = data.FailureRecovery;
        Schedule.Start(data);
        Chapters.Duration = (int)Math.Round(data.DurationSeconds);
        OnPropertyChanged(nameof(Data));
        OnPropertyChanged(nameof(Held));
        _applying = false;
        TellTagField();
        Recompute();
    }

    private static string Pick(IReadOnlyDictionary<string, string> localized, string language, string fallback) =>
        localized.TryGetValue(language, out var text) && !string.IsNullOrEmpty(text) ? text : fallback;

    // Change detection

    private bool EffectiveInitialAllowDownloads => _data?.AllowDownloads ?? _channelDefaultDownloads ?? true;

    private bool AllowDownloadsChanged => OfflineDownloadsOn && _allowDownloadsDirty && AllowDownloads != EffectiveInitialAllowDownloads;

    /// <summary>Keeping an AI-set category is a change worth saving: it becomes the creator's.</summary>
    private bool ConfirmsAiCategory => _data?.CategorySource == "ai" && CategoryTouched && Category.Length > 0;

    private void Recompute()
    {
        if (_data == null) return;
        HasChanges = DetailsChanged || Chapters.IsDirty || Collaborators?.HasChanges == true;
    }

    private void CollaboratorsEdited()
    {
        if (!IsSaving) Feedback = null;
        Recompute();
    }

    private void ChaptersEdited()
    {
        // While saving, closing the editor is part of it: Save says how it went
        if (!IsSaving) Feedback = null;
        Recompute();
    }

    private bool DetailsChanged => _data != null
        && (TitleEn != _initialTitleEn || TitleAr != _initialTitleAr
            || DescriptionEn != _initialDescriptionEn || DescriptionAr != _initialDescriptionAr
            || ThumbnailUrl != _data.ThumbnailUrl
            || Visibility != _initialVisibility
            || CommentSettings != _initialComments
            || AllowDownloadsChanged
            || Category != _initialCategory
            || Format != _initialFormat
            || ConfirmsAiCategory
            || TagField.IsChanged);

    /// <summary>"From this video" follows the titles and descriptions as they are written.</summary>
    private void TellTagField()
    {
        if (_applying || _data == null) return;
        TagField.SetVideo(new VideoTagText { VideoId = VideoId, TitleEn = TitleEn, TitleAr = TitleAr, DescriptionEn = DescriptionEn, DescriptionAr = DescriptionAr });
    }

    private void Edited()
    {
        Feedback = null;
        TermsRequired = false;
        Recompute();
    }

    partial void OnTitleEnChanged(string value) => TitlesChanged();

    partial void OnTitleArChanged(string value) => TitlesChanged();

    private void TitlesChanged()
    {
        Edited();
        TellTagField();
        OnPropertyChanged(nameof(TitleIsTooLong));
        OnPropertyChanged(nameof(CanSave));
        OnPropertyChanged(nameof(SuggestionEligible));
        OnPropertyChanged(nameof(ShowSuggestion));
        StartTitleSuggestion();
    }

    partial void OnDescriptionEnChanged(string value) => DescriptionsChanged();

    partial void OnDescriptionArChanged(string value) => DescriptionsChanged();

    private void DescriptionsChanged()
    {
        Edited();
        TellTagField();
    }

    partial void OnThumbnailUrlChanged(string value) => Edited();

    partial void OnVisibilityChanged(EditVisibility value)
    {
        Edited();
        Schedule.PublicChanged();
    }

    partial void OnCommentSettingsChanged(string value) => Recompute();

    partial void OnFormatChanged(string value) => Recompute();

    partial void OnCategoryChanged(string value) => Edited();

    partial void OnCategoryTouchedChanged(bool value) => Recompute();

    /// <summary>The creator ticked or unticked "Allow viewers to save this video".</summary>
    public void SetAllowDownloads(bool allow)
    {
        _allowDownloadsDirty = true;
        AllowDownloads = allow;
        Edited();
    }

    /// <summary>The body Save sends, as web Studio's updateVideo.</summary>
    public VideoEditUpdate BuildUpdate() => new()
    {
        ExpectedPlaceholderTitle = _acceptedSuggestion && _data != null ? EditMetadata.PlaceholderSnapshot(_data.Title, _data.TitleLocalized) : null,
        TitleEn = TitleEn,
        TitleAr = TitleAr,
        DescriptionEn = DescriptionEn,
        DescriptionAr = DescriptionAr,
        ThumbnailUrl = _data != null && ThumbnailUrl != _data.ThumbnailUrl ? ThumbnailUrl : null,
        Visibility = Held ? null : Visibility switch
        {
            EditVisibility.Public => "public",
            EditVisibility.Unlisted => "unlisted",
            _ => "private",
        },
        Tags = TagField.IsChanged ? TagField.Tags : null,
        Category = Category.Length > 0 ? Category : null,
        CommentSettings = CommentSettings,
        AllowDownloads = AllowDownloadsChanged ? AllowDownloads : null,
        Format = Format,
    };

    public bool CanSave => !IsSaving && HasChanges && _data != null && !TitleIsTooLong;

    /// <summary>A title is over the cap: its field says so, and nothing is saved until it is shorter.</summary>
    public bool TitleIsTooLong => VideoTitle.IsTooLong(TitleEn) || VideoTitle.IsTooLong(TitleAr);

    partial void OnHasChangesChanged(bool value) => OnPropertyChanged(nameof(CanSave));

    partial void OnIsSavingChanged(bool value) => OnPropertyChanged(nameof(CanSave));

    /// <summary>
    /// Stores the open chapter edits, the channels named on it, then the details. True when the page is done; with only
    /// chapters changed it stays, and says they are saved.
    /// </summary>
    public async Task<bool> SaveAsync()
    {
        if (_data == null || IsSaving) return false;
        Feedback = null;
        TermsRequired = false;
        // First what is still in the tag box: only then is it known whether the video's details changed
        if (!TagField.CommitForSave())
        {
            Feedback = EditNote.Fail(TagField.ProblemKey!);
            return false;
        }

        var chapters = Chapters.IsDirty;
        var details = DetailsChanged;
        var onlyChapters = chapters && !details && Collaborators?.HasChanges != true;
        if (details && TitleEn.Trim().Length == 0 && TitleAr.Trim().Length == 0)
        {
            Feedback = EditNote.Fail("studio.edit.required");
            return false;
        }

        if (TitleIsTooLong)
        {
            Feedback = EditNote.Fail(VideoTitleText.TooLongKey);
            return false;
        }

        IsSaving = true;
        try
        {
            if (chapters && !await Chapters.SaveManualAsync())
            {
                if (Chapters.Problem is { } problem) Feedback = EditNote.Fail(problem);
                ChaptersRefused?.Invoke(this, EventArgs.Empty);
                return false;
            }

            if (onlyChapters)
            {
                Feedback = EditNote.Ok("studio.edit.chapters.saved");
                return false;
            }

            if (Collaborators is { HasChanges: true } channels && !await channels.SaveAsync())
            {
                // Not all are invited, and their rows say which
                if (channels.ErrorKey is { } problem) Feedback = EditNote.Fail(problem);
                CollaboratorsRefused?.Invoke(this, EventArgs.Empty);
                return false;
            }

            VideoEditData? saved = null;
            if (details)
            {
                saved = await _ctx.Api.SaveVideoAsync(_ctx.ChannelId, _ctx.VideoId, BuildUpdate());
                _acceptedSuggestion = false;
                _allowDownloadsDirty = false;
            }

            HasChanges = false;
            Saved?.Invoke(this, saved);
            return true;
        }
        catch (Exception ex) when (_ctx.Expired(ex))
        {
            return false;
        }
        catch (StudioApiException ex) when (ex.Status != null)
        {
            VideoEditContext.Logger.Warn("video save refused", ex);
            if (ex.Code == "terms_required")
            {
                TermsRequired = true;
                Feedback = EditNote.Fail("studio.terms.required");
            }
            else
            {
                Feedback = EditNote.Fail(ex.Code switch
                {
                    VideoTitle.TooLongCode => VideoTitleText.TooLongKey,
                    "title_changed" => "studio.edit.suggestion.changed",
                    "thumbnail_shape" => "studio.edit.thumbnail.wrongShape",
                    "thumbnail_unreadable" or "thumbnail_host" => "studio.edit.thumbnail.unreadable",
                    _ => "studio.edit.updateFailed",
                });
            }

            return false;
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            VideoEditContext.Logger.Warn("video save failed", ex);
            Feedback = EditNote.Fail("studio.edit.genericError");
            return false;
        }
        finally
        {
            IsSaving = false;
        }
    }

    /// <summary>Back: true when there is nothing to lose, or the creator chose to discard the changes.</summary>
    public async Task<bool> CanLeaveAsync()
    {
        if (!HasChanges) return true;
        return await _ctx.AskAsync(new ConfirmRequest("studio.edit.discard", EditText.Of("studio.edit.discardBody"), "studio.edit.discard", "studio.edit.stay", true));
    }

    // Translate

    public static string NoteKey(string field, string language) => field + "-" + language;

    public string TextOf(string field, string language) => (field, language) switch
    {
        ("title", "en") => TitleEn,
        ("title", _) => TitleAr,
        (_, "en") => DescriptionEn,
        _ => DescriptionAr,
    };

    private void SetText(string field, string language, string text)
    {
        switch (field, language)
        {
            case ("title", "en"): TitleEn = text; break;
            case ("title", _): TitleAr = text; break;
            case (_, "en"): DescriptionEn = text; break;
            default: DescriptionAr = text; break;
        }
    }

    /// <summary>The field's label: "Title (English)" …, the name the replace question uses.</summary>
    public static string LabelKey(string field, string language) =>
        "studio.edit." + field + (language == "en" ? "English" : "Arabic");

    /// <summary>Translate into <paramref name="to"/> from the other language's text, asking before replacing text already there.</summary>
    public async Task TranslateAsync(string field, string to)
    {
        if (Translating != null) return;
        var from = to == "en" ? "ar" : "en";
        var text = TextOf(field, from);
        if (text.Trim().Length == 0) return;
        var key = NoteKey(field, to);
        SetNote(key, null);
        Translating = key;
        string result;
        try
        {
            result = await _ctx.Api.TranslateAsync(_ctx.VideoId, text, from, to, field);
        }
        catch (Exception ex) when (_ctx.Expired(ex))
        {
            return;
        }
        catch (StudioApiException ex) when (ex.IsFeatureOff || ex.Code == "feature_off")
        {
            // Switched off meanwhile: the button goes away with the next features read, nothing to say
            return;
        }
        catch (StudioApiException ex)
        {
            SetNote(key, ex.Code switch
            {
                "fair_use_limit" => FairUse(ex.ResetsAt),
                "budget_spent" => EditNote.Fail("studio.edit.translate.budget"),
                _ => EditNote.Fail("studio.edit.translate.failed"),
            });
            return;
        }
        catch (RateLimitedException ex)
        {
            SetNote(key, ex.Code == "budget_spent" ? EditNote.Fail("studio.edit.translate.budget") : FairUse(ex.ResetsAt));
            return;
        }
        finally
        {
            Translating = null;
        }

        var current = TextOf(field, to).Trim();
        if (current.Length > 0 && current != result.Trim())
        {
            var yes = await _ctx.AskAsync(new ConfirmRequest("studio.edit.translate.replaceTitle",
                EditText.Of("studio.edit.translate.replaceBody", new LabelArg(LabelKey(field, to))), "studio.edit.translate.replace", "studio.edit.translate.keep", false));
            if (!yes) return;
        }

        SetText(field, to, result);
        SetNote(key, QuranQuote().IsMatch(text)
            ? new EditNote(EditText.Of("studio.edit.translate.hintQuran"))
            : EditNote.Ok("studio.edit.translate.hint"));
    }

    private static EditNote FairUse(DateTimeOffset? resetsAt) =>
        EditNote.Fail("studio.edit.translate.fairUse", resetsAt is DateTimeOffset at ? new ClockTime(at) : "");

    private void SetNote(string key, EditNote? note)
    {
        var notes = TranslateNotes.ToDictionary(kv => kv.Key, kv => kv.Value);
        if (note == null) notes.Remove(key);
        else notes[key] = note;
        TranslateNotes = notes;
    }

    [GeneratedRegex(@"\{[^{}]*\S\s+\S[^{}]*\}")]
    private static partial Regex QuranQuote();

    // Caption title suggestion

    /// <summary>Only a video whose every title is a placeholder gets a suggestion.</summary>
    public bool SuggestionEligible => EditMetadata.HasOnlyPlaceholderTitles(TitleEn, new[] { TitleAr });

    public bool ShowSuggestion => SuggestionEligible && !SuggestionHidden && _data != null;

    partial void OnSuggestionHiddenChanged(bool value) => OnPropertyChanged(nameof(ShowSuggestion));

    private void StartTitleSuggestion()
    {
        if (_applying || _suggestionStarted || _data == null || !SuggestionEligible) return;
        _suggestionStarted = true;
        _ = PollSuggestionAsync();
    }

    private async Task PollSuggestionAsync()
    {
        while (!_ctx.Closing.IsCancellationRequested)
        {
            try
            {
                var state = await _ctx.Api.CaptionTitleAsync(_ctx.VideoId, _ctx.Closing.Token);
                SuggestionReady = state.Ready;
                SuggestionPair = state.Suggestion;
                if (state.Dismissed) SuggestionHidden = true;
                if (state.Ready || state.Dismissed) return;
            }
            catch (Exception ex) when (_ctx.Expired(ex))
            {
                return;
            }
            catch (StudioApiException ex) when (ex.Status is >= 400 and < 500)
            {
                SuggestionHidden = true;
                return;
            }
            catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
            {
                VideoEditContext.Logger.Info("title suggestion status: " + ex.Message);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            try
            {
                await _ctx.Delay(SuggestionPoll, _ctx.Closing.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    public async Task SuggestTitleAsync()
    {
        if (SuggestionBusy) return;
        SuggestionBusy = true;
        SuggestionNote = null;
        try
        {
            SuggestionPair = await _ctx.Api.SuggestCaptionTitleAsync(_ctx.VideoId);
        }
        catch (Exception ex) when (_ctx.Expired(ex))
        {
        }
        catch (StudioApiException ex) when (ex.Code == "title_suggestion_dismissed")
        {
            SuggestionHidden = true;
        }
        catch (StudioApiException ex)
        {
            SuggestionNote = EditText.Of(SuggestionErrorKey(ex.Code));
        }
        catch (RateLimitedException)
        {
            SuggestionNote = EditText.Of("studio.edit.suggestion.limit");
        }
        finally
        {
            SuggestionBusy = false;
        }
    }

    /// <summary>Web's captionTitleErrorText.</summary>
    public static string SuggestionErrorKey(string? code) => code switch
    {
        "title_changed" => "studio.edit.suggestion.changed",
        "budget_spent" => "studio.edit.suggestion.budget",
        "translation_paused" or "feature_off" => "studio.edit.suggestion.paused",
        "daily_limit" => "studio.edit.suggestion.limit",
        _ => "studio.edit.suggestion.failed",
    };

    public async Task DismissSuggestionAsync()
    {
        if (SuggestionBusy) return;
        SuggestionBusy = true;
        SuggestionNote = null;
        try
        {
            await _ctx.Api.DismissCaptionTitleAsync(_ctx.VideoId);
            SuggestionHidden = true;
            SuggestionPair = null;
        }
        catch (Exception ex) when (_ctx.Expired(ex))
        {
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            SuggestionNote = EditText.Of(ex is StudioApiException { Code: "title_changed" } ? "studio.edit.suggestion.changed" : "studio.edit.suggestion.dismissFailed");
        }
        finally
        {
            SuggestionBusy = false;
        }
    }

    /// <summary>Accept: the suggested titles go into the fields (saved with Save).</summary>
    public void AcceptSuggestion()
    {
        if (!SuggestionEligible || SuggestionPair is not { IsEmpty: false } pair || SuggestionBusy) return;
        _acceptedSuggestion = true;
        if (!string.IsNullOrWhiteSpace(pair.Ar)) TitleAr = pair.Ar!.Trim();
        if (!string.IsNullOrWhiteSpace(pair.En)) TitleEn = pair.En!.Trim();
        Feedback = null;
    }

    // Category

    /// <summary>The categories offered: the catalog's, and the stored one when an admin made it.</summary>
    public IReadOnlyList<string> CategoryChoices =>
        _initialCategory.Length > 0 && !StudioCatalog.Categories.Contains(_initialCategory)
            ? StudioCatalog.Categories.Append(_initialCategory).ToList()
            : StudioCatalog.Categories;

    public void PickCategory(string category)
    {
        CategoryAiApplied = false;
        CategoryTouched = true;
        Category = category;
    }

    /// <summary>"Keep it": the AI's category becomes the creator's.</summary>
    public void KeepCategory() => PickCategory(Category);

    private async Task LoadCategorySuggestionAsync()
    {
        if (!AiCategoryOn) return;
        ApplySuggestion(await _ctx.Api.CategorySuggestionAsync(_ctx.ChannelId, _ctx.VideoId, _ctx.Closing.Token));
    }

    /// <summary>Web's applySuggestion: a sure answer preselects, unless a person chose.</summary>
    public void ApplySuggestion(CategorySuggestion? suggestion)
    {
        CategorySuggestion = suggestion;
        if (suggestion is not { Status: "done" } || CategoryTouched) return;
        if (Category.Length > 0 && !CategoryAiApplied) return;
        if (suggestion.Preselect is { } pick && StudioCatalog.Categories.Contains(pick))
        {
            Category = pick;
            CategoryAiApplied = true;
        }
        else if (CategoryAiApplied)
        {
            Category = "";
            CategoryAiApplied = false;
        }
    }

    partial void OnCategorySuggestionChanged(CategorySuggestion? value) => CategoryViewChanged();

    partial void OnCategoryAiAppliedChanged(bool value) => CategoryViewChanged();

    private void CategoryViewChanged()
    {
        OnPropertyChanged(nameof(CategoryOptions));
        OnPropertyChanged(nameof(CategoryConfidence));
        OnPropertyChanged(nameof(CategorySuggesting));
    }

    /// <summary>Known categories the AI weighed, best first, up to 3; offered when it was not sure and nothing is chosen.</summary>
    public IReadOnlyList<CategoryScore> CategoryOptions =>
        AiCategoryOn && !CategoryAiApplied && Category.Length == 0 && CategorySuggestion is { Status: "done", LowConfidence: true } s
            ? s.Options.Where(o => StudioCatalog.Categories.Contains(o.Category)).Take(3).ToList()
            : Array.Empty<CategoryScore>();

    /// <summary>The AI's confidence in the category it chose, as a whole percent.</summary>
    public int? CategoryConfidence =>
        CategoryAiApplied && CategorySuggestion is { Confidence: double c } s && s.Preselect == Category ? (int)Math.Round(c * 100) : null;

    public bool CategorySuggesting => AiCategoryOn && Category.Length == 0 && CategorySuggestion is { Status: "pending" };

    // Offline downloads

    private async Task LoadChannelDefaultAsync()
    {
        if (!OfflineDownloadsOn || _data?.AllowDownloads != null) return;
        _channelDefaultDownloads = await _ctx.Api.ChannelDefaultAllowDownloadsAsync(_ctx.ChannelId, _ctx.Closing.Token);
        if (!_allowDownloadsDirty) AllowDownloads = EffectiveInitialAllowDownloads;
        Recompute();
    }

    // Thumbnail

    public IReadOnlyList<string> ThumbnailChoices => _data?.ThumbnailChoices ?? Array.Empty<string>();

    /// <summary>No choices yet because the video is still processing.</summary>
    public bool ThumbnailChoicesPending => _data?.UploadStatus is "processing" or "uploading";

    public bool IsChoiceSelected(string url, int index) =>
        EditMetadata.UnsignedFrameUrl(_selectedThumbnail) == EditMetadata.UnsignedFrameUrl(url)
        || (_data != null && _selectedThumbnail == _data.ThumbnailUrl && _data.SelectedThumbnailChoice == index + 1);

    /// <summary>A generated frame: saved without its delivery token.</summary>
    public void SelectThumbnail(string url)
    {
        _selectedThumbnail = url;
        ThumbnailUrl = EditMetadata.UnsignedFrameUrl(url);
        OnPropertyChanged(nameof(ThumbnailChoices));
    }

    /// <summary>What is chosen: "Auto-generated thumbnail 2", "Custom Thumbnail" or "Current".</summary>
    public EditText ThumbnailSelection
    {
        get
        {
            var choices = ThumbnailChoices;
            for (var i = 0; i < choices.Count; i++)
            {
                if (IsChoiceSelected(choices[i], i)) return EditText.Of("studio.edit.thumbnail.choiceNumber", i + 1);
            }

            return EditText.Of(CustomThumbnail != null && _selectedThumbnail == CustomThumbnail ? "studio.edit.thumbnail.custom" : "studio.edit.thumbnail.current");
        }
    }

    /// <summary>JPEG, PNG or WebP by its first bytes.</summary>
    public static string? ImageType(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF) return "image/jpeg";
        if (bytes.Length >= 8 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47) return "image/png";
        if (bytes.Length >= 12 && bytes[0] == 'R' && bytes[1] == 'I' && bytes[2] == 'F' && bytes[3] == 'F' && bytes[8] == 'W' && bytes[9] == 'E' && bytes[10] == 'B' && bytes[11] == 'P') return "image/webp";
        return null;
    }

    public async Task UploadThumbnailAsync(string fileName, byte[] bytes)
    {
        if (ThumbnailUploading) return;
        if (ImageType(bytes) is not { } type)
        {
            ThumbnailErrorKey = "studio.edit.thumbnail.invalidType";
            return;
        }

        if (bytes.Length > MaxThumbnailBytes)
        {
            ThumbnailErrorKey = "studio.edit.thumbnail.tooLarge";
            return;
        }

        ThumbnailErrorKey = null;
        ThumbnailUploading = true;
        try
        {
            var url = await _ctx.Api.UploadThumbnailAsync(_ctx.ChannelId, _ctx.VideoId, Path.GetFileName(fileName), type, bytes);
            CustomThumbnail = url;
            _selectedThumbnail = url;
            ThumbnailUrl = url;
            OnPropertyChanged(nameof(ThumbnailChoices));
        }
        catch (Exception ex) when (_ctx.Expired(ex))
        {
        }
        catch (StudioApiException ex)
        {
            VideoEditContext.Logger.Warn("thumbnail upload refused", ex);
            ThumbnailErrorKey = ex.Code == "thumbnail_shape" ? "studio.edit.thumbnail.wrongShape"
                : ex.Status is 400 or 415 ? "studio.edit.thumbnail.invalidType"
                : ex.Status == 413 ? "studio.edit.thumbnail.tooLarge"
                : "studio.edit.thumbnail.uploadFailed";
        }
        catch (RateLimitedException)
        {
            ThumbnailErrorKey = "studio.edit.thumbnail.uploadFailed";
        }
        finally
        {
            ThumbnailUploading = false;
        }
    }

    // Playlists

    private async Task LoadPlaylistsAsync()
    {
        var list = await _studio.ListPlaylistsAsync(_ctx.ChannelId, _ctx.Closing.Token);
        _contains = list.ToDictionary(p => p.Id, p => p.VideoIds.Contains(_ctx.VideoId));
        ShowPlaylists(list);
        PlaylistsLoaded = true;
    }

    private void ShowPlaylists(IEnumerable<StudioPlaylist> list) =>
        Playlists = list.Select(p => new PlaylistTick(p, _contains.TryGetValue(p.Id, out var c) && c)).ToList();

    public async Task TogglePlaylistAsync(string playlistId)
    {
        if (PlaylistBusy != null || Playlists.FirstOrDefault(p => p.Playlist.Id == playlistId) is not { } tick) return;
        PlaylistBusy = playlistId;
        PlaylistNote = null;
        var title = tick.Playlist.TitleFor(_ctx.Language());
        try
        {
            if (tick.Contains) await _ctx.Api.RemoveFromPlaylistAsync(_ctx.ChannelId, playlistId, _ctx.VideoId);
            else await _studio.AddToPlaylistAsync(_ctx.ChannelId, playlistId, new[] { _ctx.VideoId });
            _contains[playlistId] = !tick.Contains;
            ShowPlaylists(Playlists.Select(p => p.Playlist));
            PlaylistNote = EditNote.Ok(tick.Contains ? "studio.edit.playlists.removedFrom" : "studio.edit.playlists.addedTo", title);
        }
        catch (Exception ex) when (_ctx.Expired(ex))
        {
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            VideoEditContext.Logger.Warn("playlist toggle failed", ex);
            PlaylistNote = EditNote.Fail("studio.edit.playlists.saveFailed");
        }
        finally
        {
            PlaylistBusy = null;
        }
    }

    /// <summary>"Create and add": a new private playlist with this video in it.</summary>
    public async Task<bool> CreatePlaylistAsync(string title)
    {
        var name = Regex.Replace(title ?? "", @"\s+", " ").Trim();
        if (name.Length == 0)
        {
            PlaylistNote = EditNote.Fail("studio.edit.playlists.nameRequired");
            return false;
        }

        if (PlaylistBusy != null) return false;
        PlaylistBusy = "";
        PlaylistNote = null;
        try
        {
            var created = await _studio.CreatePlaylistAsync(_ctx.ChannelId, name, false);
            await _studio.AddToPlaylistAsync(_ctx.ChannelId, created.Id, new[] { _ctx.VideoId });
            _contains[created.Id] = true;
            ShowPlaylists(new[] { created }.Concat(Playlists.Select(p => p.Playlist).Where(p => p.Id != created.Id)));
            PlaylistNote = EditNote.Ok("studio.edit.playlists.addedTo", created.TitleFor(_ctx.Language()));
            return true;
        }
        catch (Exception ex) when (_ctx.Expired(ex))
        {
            return false;
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            VideoEditContext.Logger.Warn("playlist create failed", ex);
            PlaylistNote = EditNote.Fail("studio.edit.playlists.createFailed");
            return false;
        }
        finally
        {
            PlaylistBusy = null;
        }
    }

    // Premiere

    private async Task LoadPremiereAsync()
    {
        if (HeldBy is not { } stream || _ctx.Services.Live is not { } live) return;
        PremiereAt = (await live.GetLiveStreamAsync(stream, _ctx.ChannelId, _ctx.Closing.Token)).ScheduledStartTime;
    }

    // Processing

    public bool ShowProcessing => ProcessingStatus == "processing";

    public string ProcessingKey => ProcessingTranscode == "queued" ? "studio.videos.reprocess.queued" : "studio.videos.reprocess.processing";

    public bool ShowFailed => ProcessingStatus == "failed" && !string.IsNullOrEmpty(FailureReason);

    public string FailureKey => "studio.videos.reprocess.reasons." + FailureReason;

    public bool CanProcessAgain => _ctx.Can("video.upload") && FailureRecovery == "process_again" && _bulk != null;

    public bool CanUploadAgain => _ctx.Can("video.upload") && FailureRecovery == "upload_again" && _ctx.FeatureOn(UserFeatures.Upload);

    partial void OnProcessingStatusChanged(string? value) => ProcessingViewChanged();

    partial void OnProcessingTranscodeChanged(string? value) => ProcessingViewChanged();

    partial void OnFailureReasonChanged(string? value) => ProcessingViewChanged();

    partial void OnFailureRecoveryChanged(string? value) => ProcessingViewChanged();

    private void ProcessingViewChanged()
    {
        OnPropertyChanged(nameof(ShowProcessing));
        OnPropertyChanged(nameof(ProcessingKey));
        OnPropertyChanged(nameof(ShowFailed));
        OnPropertyChanged(nameof(CanProcessAgain));
        OnPropertyChanged(nameof(CanUploadAgain));
    }

    public void UploadAgain() => UploadAgainRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>"Process again": queued shows the processing note; anything else says why not.</summary>
    public async Task ProcessAgainAsync()
    {
        if (_bulk == null || Reprocessing) return;
        Reprocessing = true;
        ProcessingNotice = Array.Empty<EditText>();
        try
        {
            var page = await _bulk.ReprocessAsync(_ctx.ChannelId, _ctx.VideoId, null);
            var outcomes = page.Results.Select(r => r.Value).ToList();
            if (outcomes.Contains("queued"))
            {
                ProcessingStatus = "processing";
                ProcessingTranscode = "queued";
                _ = _ctx.PollAsync(ProcessingPoll, () => ProcessingStatus == "processing", RefreshProcessingAsync);
            }
            else
            {
                ProcessingNotice = VideosViewModel.ReprocessNotice(outcomes, false).Select(p => EditText.Of(p.Key, p.Args)).ToList();
            }
        }
        catch (Exception ex) when (_ctx.Expired(ex))
        {
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            VideoEditContext.Logger.Warn("reprocess failed", ex);
            ProcessingNotice = new[] { EditText.Of(ex is StudioApiException { Status: 403 } ? "studio.videos.reprocess.forbidden" : "studio.videos.reprocess.unavailable") };
        }
        finally
        {
            Reprocessing = false;
        }
    }

    private async Task RefreshProcessingAsync()
    {
        var fresh = await _ctx.Api.VideoForEditAsync(_ctx.ChannelId, _ctx.VideoId, _ctx.Closing.Token);
        ProcessingStatus = fresh.StudioStatus;
        ProcessingTranscode = fresh.StudioTranscode;
        FailureReason = fresh.FailureReason;
        FailureRecovery = fresh.FailureRecovery;
    }

    public void Dispose()
    {
        TagField.Dispose();
        // Not disposed: a refresh still on its way reads the token and stops
        _ctx.Closing.Cancel();
    }
}
