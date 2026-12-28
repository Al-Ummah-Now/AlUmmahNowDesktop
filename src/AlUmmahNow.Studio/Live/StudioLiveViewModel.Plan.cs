using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Tags;
using AlUmmahNow.Studio.Videos;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.Live;

/// <summary>What is on for the channel's live page (web lib/studio/nav liveOffers).</summary>
public sealed record LiveOffers(bool Streams, bool Premieres, bool Chat, bool Events, bool Schedule)
{
    public static LiveOffers Of(UserFeatures f) => new(
        f.IsOn(UserFeatures.Live),
        f.IsOn(UserFeatures.LivePremieres),
        f.IsOn(UserFeatures.LiveChat),
        f.IsOn(UserFeatures.LiveEvents),
        // A start time brings reminders and the upcoming list
        f.IsOn(UserFeatures.LiveReminders) || f.IsOn(UserFeatures.LiveEvents));
}

/// <summary>The rules of planning a stream or a premiere, as on the web (StartFields, PremiereVideoPicker).</summary>
public static class LivePlan
{
    /// <summary>A start that has passed (or is now) can't be planned.</summary>
    public static bool IsPast(DateTimeOffset at, DateTimeOffset now) => at <= now;

    /// <summary>
    /// The videos that can become a premiere: the channel's own, ready, long-form, not open to anyone yet and not
    /// scheduled to publish. The server checks again.
    /// </summary>
    public static bool CanPremiere(StudioVideo v) =>
        !v.IsPublic && v.Status == StudioVideoStatus.Ready && v.DurationSeconds is > 0 && !v.IsShort && v.ScheduledFor == null;

    /// <summary>The stream's public page on the web.</summary>
    public static Uri WatchUri(string webOrigin, string language, string streamId) =>
        new(webOrigin.TrimEnd('/') + "/" + (language == "ar" ? "ar" : "en") + "/live/" + Uri.EscapeDataString(streamId));

    public static string EventKey(string type) => "studio.live.event." + type;
}

/// <summary>
/// Planning on the Live page (wiki E17, web LiveTab, PremiereForm, PremiereManage and LiveSettings): what to create
/// (a live stream or a premiere), its start, its event tag and its chat; a premiere's video; and, for the stream that is
/// open, its settings and a premiere's start, swap, end and cancel.
/// </summary>
public sealed partial class StudioLiveViewModel
{
    private int _planGeneration;

    [ObservableProperty] private bool _draftIsPremiere;
    [ObservableProperty] private DateTimeOffset? _draftStart;
    [ObservableProperty] private string? _draftEventType;
    [ObservableProperty] private StudioLiveChatSettings _draftChat = new();
    [ObservableProperty] private StudioVideo? _premiereVideo;
    [ObservableProperty] private string _premiereTitle = "";
    [ObservableProperty] private string _premiereQuery = "";
    [ObservableProperty] private IReadOnlyList<StudioVideo> _premiereCandidates = Array.Empty<StudioVideo>();
    [ObservableProperty] private bool _isFindingVideos;
    [ObservableProperty] private bool _isSchedulingPremiere;
    [ObservableProperty] private DateTimeOffset? _settingsStart;
    [ObservableProperty] private string? _settingsEventType;
    [ObservableProperty] private bool _isSavingSettings;
    [ObservableProperty] private string? _settingsNoticeKey;
    [ObservableProperty] private bool _settingsNoticeIsError;
    [ObservableProperty] private bool _isChangingPremiere;
    [ObservableProperty] private bool _isSwapping;
    [ObservableProperty] private string? _premiereNoticeKey;
    [ObservableProperty] private bool _premiereNoticeIsError;

    /// <summary>The channel's private videos that match a search (the app reads them from the videos API).</summary>
    public Func<string, string?, Task<IReadOnlyList<StudioVideo>>> FindVideos { get; set; } =
        (_, _) => Task.FromResult<IReadOnlyList<StudioVideo>>(Array.Empty<StudioVideo>());

    /// <summary>Opens the stream's public page on the web.</summary>
    public Action<StudioLiveStream>? OpenWatchPage { get; set; }

    /// <summary>Opens a video in Studio's Videos page.</summary>
    public Action<string>? OpenVideo { get; set; }

    public DateTimeOffset Now => _now();

    public LiveOffers Offers => LiveOffers.Of(_shell.Features);

    /// <summary>Both kinds are on: the page asks which to create.</summary>
    public bool ShowsKindChoice => CanManage && Offers.Streams && Offers.Premieres;

    public bool ShowsStreamForm => CanManage && Offers.Streams && !(Offers.Premieres && DraftIsPremiere);

    public bool ShowsPremiereForm => CanManage && Offers.Premieres && (DraftIsPremiere || !Offers.Streams);

    public bool SelectedIsPremiere => SelectedStream is { Kind: StudioLiveKind.Premiere };

    /// <summary>Its time can be changed until it starts (web LiveSettings).</summary>
    public bool SettingsTimed => SelectedStream is { Status: StudioLiveStatus.Scheduled } s && (s.Kind == StudioLiveKind.Premiere || Offers.Schedule);

    /// <summary>The stream that is open has settings to change here (its chat is set in the control room).</summary>
    public bool ShowsSettings => CanManage && SelectedStream is { Status: not StudioLiveStatus.Cancelled } && (SettingsTimed || Offers.Events);

    public string? PremiereStatus(Localizer l) => SelectedStream is not { Kind: StudioLiveKind.Premiere } s ? null : s.Status switch
    {
        StudioLiveStatus.Scheduled => l.Format("studio.live.premiereWaiting", s.ScheduledStartTime is { } at ? l.DateTime(at) : ""),
        StudioLiveStatus.Live => l["studio.live.premiereLive"],
        StudioLiveStatus.Ended => l["studio.live.premiereOver"],
        _ => l["studio.live.premiereCancelled"],
    };

    public string? RemindedLine(Localizer l) =>
        SelectedStream is { Kind: StudioLiveKind.Premiere, Status: StudioLiveStatus.Scheduled, ReminderCount: > 0 } s ? l.Plural("studio.live.reminded", s.ReminderCount) : null;

    /// <summary>The second line of a stream's row: its start when planned, else when it was made.</summary>
    public static string? RowWhen(Localizer l, StudioLiveStream s) =>
        s.Status == StudioLiveStatus.Scheduled && s.ScheduledStartTime is { } at
            ? (s.Kind == StudioLiveKind.Premiere ? l.Format("studio.live.premiereOn", l.DateTime(at)) : l.DateTime(at))
            : s.DateCreated is { } made ? l.Format("studio.live.created", l.Date(made)) : null;

    partial void OnDraftIsPremiereChanged(bool value)
    {
        // A premiere needs no camera
        if (value && !DeviceProtected) CloseDevice();
        Forget(FormSpots);
        NotifyPlan();
    }

    partial void OnPremiereVideoChanged(StudioVideo? value) => NotifyPlan();

    private void NotifyPlan()
    {
        OnPropertyChanged(nameof(ShowsKindChoice));
        OnPropertyChanged(nameof(ShowsStreamForm));
        OnPropertyChanged(nameof(ShowsPremiereForm));
    }

    /// <summary>Called when the open stream changes: its settings start from what it has.</summary>
    private void ResetSettings(StudioLiveStream? stream)
    {
        SettingsStart = stream?.ScheduledStartTime;
        SettingsEventType = stream?.EventType;
        SettingsNoticeKey = null;
        PremiereNoticeKey = null;
        Forget(LiveSpot.SettingsStart);
        IsSwapping = false;
        OnPropertyChanged(nameof(SelectedIsPremiere));
        OnPropertyChanged(nameof(SettingsTimed));
        OnPropertyChanged(nameof(ShowsSettings));
    }

    public void SetDraftChat(Action<StudioLiveChatSettings> change)
    {
        var next = DraftChat.Clone();
        change(next);
        DraftChat = next;
    }

    private (DateTimeOffset? Start, string? Error) ReadDraftStart(bool required)
    {
        if (DraftStart is not { } at) return (null, required ? "studio.live.timeRequired" : null);
        return LivePlan.IsPast(at, _now()) ? (null, "studio.live.timeTooSoon") : (at, null);
    }

    /// <summary>The event tag and the chat as the API takes them: only what is on for the channel.</summary>
    private (string? EventType, StudioLiveChatSettings? Chat) DraftOptions() =>
        (Offers.Events ? StudioLiveEvents.Parse(DraftEventType) : null, Offers.Chat ? DraftChat.Clone() : null);

    /// <summary>The new stream's tags.</summary>
    public TagFieldViewModel TagField { get; }

    /// <summary>The server's tag suggestions; without them the field has none.</summary>
    public ITagsApi? TagsApi
    {
        get => TagField.Api;
        set => TagField.Api = value;
    }

    /// <summary>"From this video" follows the new stream's title and description.</summary>
    private void TellTagField() => TagField.SetVideo(VideoTagText.Of(null, DraftTitle, DraftDescription));

    private void ClearPlanDrafts()
    {
        TagField.Reset();
        DraftStart = null;
        DraftEventType = null;
        DraftChat = new StudioLiveChatSettings();
        PremiereVideo = null;
        ClearPremiereFile();
        PremiereTitle = "";
        PremiereQuery = "";
    }

    // ------------------------------------------------------------------ premiere form

    /// <summary>The channel's videos that can premiere, matching the search.</summary>
    public async Task FindPremiereVideosAsync(string? query = null)
    {
        if (_shell.ActiveChannel is not { } channel) return;
        if (query != null) PremiereQuery = query;
        var gen = Interlocked.Increment(ref _planGeneration);
        IsFindingVideos = true;
        try
        {
            var found = await FindVideos(channel.Id, string.IsNullOrWhiteSpace(PremiereQuery) ? null : PremiereQuery.Trim());
            if (gen != _planGeneration) return;
            var except = SelectedStream is { Kind: StudioLiveKind.Premiere } open && IsSwapping ? open.PremiereVideoId : null;
            PremiereCandidates = found.Where(v => LivePlan.CanPremiere(v) && v.Id != except).ToList();
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            Logger.Warn("premiere videos not read", ex);
            if (gen == _planGeneration) PremiereCandidates = Array.Empty<StudioVideo>();
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
        }
        finally
        {
            if (gen == _planGeneration) IsFindingVideos = false;
        }
    }

    public void ChoosePremiereVideo(StudioVideo video, string language)
    {
        PremiereVideo = video;
        PremiereTitle = video.TitleFor(language);
        Forget(LiveSpot.PremiereVideo, LiveSpot.PremiereTitle, LiveSpot.Premiere);
    }

    public void ChangePremiereVideo()
    {
        PremiereVideo = null;
        ClearPremiereFile();
        Forget(LiveSpot.PremiereVideo, LiveSpot.PremiereTitle);
        _ = FindPremiereVideosAsync();
    }

    public async Task SchedulePremiereAsync()
    {
        if (!CanManage || IsSchedulingPremiere || _shell.ActiveChannel is not { } channel) return;
        Forget(FormSpots);
        if (PremiereFile is { } file && Files is { } files)
        {
            await SchedulePremiereFileAsync(files, file, channel);
            return;
        }

        if (PremiereVideo is not { } video)
        {
            Tell(LiveSpot.PremiereVideo, "studio.live.videoRequired");
            return;
        }

        if (VideoTitle.IsTooLong(PremiereTitle))
        {
            Tell(LiveSpot.PremiereTitle, VideoTitleText.TooLongKey);
            return;
        }

        var (start, problem) = ReadDraftStart(required: true);
        if (problem != null)
        {
            Tell(LiveSpot.PremiereStart, problem);
            return;
        }

        var scopeKey = CurrentScopeKey;
        IsSchedulingPremiere = true;
        try
        {
            var (eventType, chat) = DraftOptions();
            var created = await _api.SchedulePremiereAsync(video.Id, new StudioPremiereRequest
            {
                Title = PremiereTitle,
                ScheduledStartTime = start!.Value,
                EventType = eventType,
                Chat = chat,
            }, channel.Id);
            if (CurrentScopeKey != scopeKey) return;
            ClearPlanDrafts();
            Streams = new[] { created }.Concat(Streams.Where(s => s.Id != created.Id)).ToList();
            await OpenAsync(created);
            Logger.Info("premiere scheduled");
        }
        catch (AuthRequiredException)
        {
            if (CurrentScopeKey == scopeKey) _shell.ReportAuthRequired();
        }
        catch (StudioApiException ex) when (ex.IsFeatureOff)
        {
            if (CurrentScopeKey == scopeKey) _ = _shell.RefreshFeaturesAsync(force: true);
        }
        catch (StudioApiException ex)
        {
            Logger.Warn("premiere not scheduled", ex);
            if (CurrentScopeKey != scopeKey) return;
            var refused = MapLiveError(ex);
            Tell(SpotOf(refused, LiveSpot.PremiereTitle, LiveSpot.Premiere), refused);
        }
        catch (RateLimitedException)
        {
            if (CurrentScopeKey == scopeKey) Tell(LiveSpot.Premiere, "studio.live.error.generic");
        }
        finally
        {
            IsSchedulingPremiere = false;
        }
    }

    // ------------------------------------------------------------------ the open stream

    /// <summary>Saves a changed start and event tag (web LiveSettings).</summary>
    public async Task SaveSettingsAsync()
    {
        if (!CanManage || IsSavingSettings || SelectedStream is not { } stream || _shell.ActiveChannel is not { } channel) return;
        var update = new StudioLiveUpdate();
        Forget(LiveSpot.SettingsStart);
        SettingsNoticeKey = null;
        if (SettingsTimed && SettingsStart != stream.ScheduledStartTime)
        {
            if (SettingsStart is not { } at)
            {
                Tell(LiveSpot.SettingsStart, "studio.live.timeRequired");
                return;
            }

            if (LivePlan.IsPast(at, _now()))
            {
                Tell(LiveSpot.SettingsStart, "studio.live.timeTooSoon");
                return;
            }

            update.ScheduledStartTime = at;
        }

        if (Offers.Events && StudioLiveEvents.Parse(SettingsEventType) != stream.EventType)
        {
            update.SetsEventType = true;
            update.EventType = StudioLiveEvents.Parse(SettingsEventType);
        }

        if (update.IsEmpty)
        {
            SetSettingsNotice("studio.live.saved", error: false);
            return;
        }

        IsSavingSettings = true;
        SettingsNoticeKey = null;
        try
        {
            var saved = await _api.UpdateLiveStreamAsync(stream.Id, update, channel.Id);
            if (SelectedStream?.Id != stream.Id) return;
            Replace(saved);
            SetSettingsNotice("studio.live.saved", error: false);
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            Logger.Warn("live settings not saved", ex);
            SetSettingsNotice(ex is StudioApiException api ? MapLiveError(api) : "studio.live.error.generic", error: true);
        }
        finally
        {
            IsSavingSettings = false;
        }
    }

    private bool ShowsChatSettings => Chat.IsVisible && Chat.CanManageSettings;

    /// <summary>The page ends with a Save: the open stream has settings here, its chat's among them.</summary>
    public bool ShowsSave => ShowsSettings || ShowsChatSettings || ShowsCollaborators;

    public bool IsSaving => IsSavingSettings || Chat.IsSavingSettings || IsSavingCollaborators;

    /// <summary>The page's one Save: the stream's settings, its chat's and the channels on its recording. Each is stored on its own, so one that fails keeps its edits.</summary>
    public async Task SaveAsync()
    {
        if (IsSaving) return;
        var chat = ShowsChatSettings && (Chat.SettingsDirty || !ShowsSettings);
        if (ShowsSettings) await SaveSettingsAsync();
        if (chat) await Chat.SaveSettingsAsync();
        if (ShowsCollaborators) await SaveCollaboratorsAsync();
    }

    /// <summary>How the last Save went: what failed first, and nothing while chat settings wait to be saved.</summary>
    public (string? Key, bool IsError) SaveNotice =>
        Message(LiveSpot.SettingsStart) != null ? (null, false) : // Said under its field: "Saved" beside the button would hide it
        ShowsSettings && SettingsNoticeKey != null && SettingsNoticeIsError ? (SettingsNoticeKey, true)
        : ShowsChatSettings && Chat.SettingsNoticeKey != null && Chat.SettingsNoticeIsError ? (Chat.SettingsNoticeKey, true)
        : ShowsCollaborators && Collaborators!.ErrorKey is { } refused ? (refused, true)
        : ShowsChatSettings && Chat.SettingsDirty || ShowsCollaborators && Collaborators!.HasChanges ? (null, false)
        : ((ShowsSettings ? SettingsNoticeKey : null) ?? (ShowsChatSettings ? Chat.SettingsNoticeKey : null) ?? (ShowsCollaborators ? _collaboratorsNoticeKey : null), false);

    private void SetSettingsNotice(string key, bool error)
    {
        SettingsNoticeIsError = error;
        SettingsNoticeKey = key;
    }

    /// <summary>A stream as the server now has it, in the list and open.</summary>
    private void Replace(StudioLiveStream fresh)
    {
        Streams = Streams.Select(s => s.Id == fresh.Id ? fresh : s).ToList();
        if (SelectedStream?.Id != fresh.Id) return;
        // The same stream: keep the control room's state, show the new fields
        SelectedStream = fresh;
        ResetSettings(fresh);
    }

    public async Task StartPremiereNowAsync()
    {
        if (SelectedStream is not { Kind: StudioLiveKind.Premiere, Status: StudioLiveStatus.Scheduled } s) return;
        if (!await Confirm("studio.live.startNowConfirm", Array.Empty<object>())) return;
        await ChangePremiereAsync(s, channel => _api.StartLiveStreamAsync(s.Id, channel), null);
    }

    public async Task EndPremiereAsync()
    {
        if (SelectedStream is not { Kind: StudioLiveKind.Premiere, Status: StudioLiveStatus.Live } s) return;
        if (!await Confirm("studio.live.endPremiereConfirm", Array.Empty<object>())) return;
        await ChangePremiereAsync(s, channel => _api.EndLiveStreamAsync(s.Id, channel), null);
    }

    public async Task CancelPremiereAsync()
    {
        if (SelectedStream is not { Kind: StudioLiveKind.Premiere, Status: StudioLiveStatus.Scheduled } s) return;
        if (!await Confirm("studio.live.cancelPremiereConfirm", Array.Empty<object>())) return;
        await ChangePremiereAsync(s, channel => _api.UpdateLiveStreamAsync(s.Id, new StudioLiveUpdate { Cancel = true }, channel), null);
    }

    public void ToggleSwap()
    {
        IsSwapping = !IsSwapping;
        if (IsSwapping) _ = FindPremiereVideosAsync("");
    }

    public async Task SwapPremiereAsync(StudioVideo video)
    {
        if (SelectedStream is not { Kind: StudioLiveKind.Premiere, Status: StudioLiveStatus.Scheduled } s) return;
        IsSwapping = false;
        await ChangePremiereAsync(s, channel => _api.SwapPremiereAsync(s.Id, video.Id, channel), "studio.live.swapped");
    }

    private async Task ChangePremiereAsync(StudioLiveStream stream, Func<string, Task> change, string? done)
    {
        if (!CanManage || IsChangingPremiere || _shell.ActiveChannel is not { } channel) return;
        IsChangingPremiere = true;
        PremiereNoticeKey = null;
        try
        {
            await change(channel.Id);
            if (done != null)
            {
                PremiereNoticeIsError = false;
                PremiereNoticeKey = done;
            }
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            Logger.Warn("premiere not changed", ex);
            if (ex is StudioApiException apiEx && IsLiveFeatureHidden(apiEx)) _ = _shell.RefreshFeaturesAsync(force: true);
            PremiereNoticeIsError = true;
            PremiereNoticeKey = ex is StudioApiException api ? MapLiveError(api) : "studio.live.error.generic";
        }
        finally
        {
            try
            {
                var fresh = await _api.GetLiveStreamAsync(stream.Id, channel.Id);
                var notice = (PremiereNoticeKey, PremiereNoticeIsError);
                Replace(fresh);
                (PremiereNoticeKey, PremiereNoticeIsError) = notice;
            }
            catch (Exception ex) when (ex is StudioApiException or RateLimitedException or AuthRequiredException)
            {
                Logger.Debug("premiere not read again: " + ex.Message);
            }

            IsChangingPremiere = false;
        }
    }

    public void OpenWatch(StudioLiveStream stream) => OpenWatchPage?.Invoke(stream);
}
