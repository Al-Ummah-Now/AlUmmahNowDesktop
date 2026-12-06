using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Shell;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.Customization;

public enum ProfileLoad { Loading, Ready, Error }

/// <summary>The live @handle check (web useHandleAvailability).</summary>
public enum HandleState { Idle, Checking, Current, Available, Unavailable }

/// <summary>
/// Studio → Customization → Profile (web ProfileTab): the channel's banner and picture (crop, change, remove), its name
/// and description in English and Arabic, the @handle with a live availability check (channel.handle), the links,
/// contact email and location, the offline-downloads default (offlineDownloads), the translation settings, and the
/// unsaved-changes bar (count, Save, Discard, View channel).
/// </summary>
public sealed partial class ProfileViewModel : ObservableObject
{
    private static readonly Logger Logger = Log.For("profile");

    /// <summary>The handle is asked about once typing has paused this long.</summary>
    public static readonly TimeSpan HandleDebounce = TimeSpan.FromMilliseconds(400);

    private readonly StudioShellViewModel _shell;
    private readonly IStudioProfileApi _api;
    private readonly string _shortLinkHost;
    private readonly Func<string> _language;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly Dictionary<ChannelImageKind, (byte[] Data, string Name)> _pendingImages = new();
    private CancellationTokenSource? _handleCheck;
    private int _generation;
    private string? _loadedFor;

    public ProfileViewModel(StudioShellViewModel shell, IStudioProfileApi api, string shortLinkHost, Func<string> language,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _shell = shell;
        _api = api;
        _shortLinkHost = shortLinkHost;
        _language = language;
        _delay = delay ?? Task.Delay;
        _editLanguage = language() == "ar" ? "ar" : "en";
        Translation = new TranslationSettingsViewModel(shell, api);
        _shell.ChannelChanged += (_, _) => _ = LoadAsync();
        _shell.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(StudioShellViewModel.Features))
            {
                OnPropertyChanged(nameof(OfflineDownloadsOn));
                Recount();
            }
        };
    }

    public TranslationSettingsViewModel Translation { get; }

    /// <summary>Asks by i18n key: "&lt;key&gt;.heading", "&lt;key&gt;" and "&lt;key&gt;.ok".</summary>
    public Func<string, object[], Task<bool>> Confirm { get; set; } = (_, _) => Task.FromResult(false);

    [ObservableProperty] private ProfileLoad _load = ProfileLoad.Loading;
    [ObservableProperty] private ChannelProfile? _channel;
    [ObservableProperty] private ProfileDraft? _saved;
    [ObservableProperty] private ProfileDraft? _draft;

    /// <summary>Off: the profile shows as visitors see it, nothing to edit.</summary>
    [ObservableProperty] private bool _editMode = true;

    /// <summary>"en" or "ar": which name and description the fields edit.</summary>
    [ObservableProperty] private string _editLanguage;

    [ObservableProperty] private HandleState _handleState;

    /// <summary>too_short, too_long, invalid_characters, reserved or taken.</summary>
    [ObservableProperty] private string? _handleReason;

    [ObservableProperty] private bool _isSaving;
    [ObservableProperty] private bool _justSaved;

    /// <summary>The i18n key of why the last save failed.</summary>
    [ObservableProperty] private string? _saveErrorKey;

    [ObservableProperty] private string? _imageErrorKey;
    [ObservableProperty] private bool _uploadingAvatar;
    [ObservableProperty] private bool _uploadingCover;

    /// <summary>The cropped picture while it uploads (shown in place of the saved one).</summary>
    [ObservableProperty] private byte[]? _avatarPreview;

    [ObservableProperty] private byte[]? _coverPreview;

    [ObservableProperty] private IReadOnlyList<string> _changed = Array.Empty<string>();

    public bool OfflineDownloadsOn => _shell.Features.IsOn(UserFeatures.OfflineDownloads);

    /// <summary>A role without channel.handle (an admin) sees the handle but cannot change it.</summary>
    public bool HandleLocked => _shell.ActiveChannel?.Can("channel.handle") != true;

    public bool IsArabic => EditLanguage == "ar";

    public string Name => Draft == null ? "" : IsArabic ? Draft.NameAr : Draft.NameEn;

    public string Description => Draft == null ? "" : IsArabic ? Draft.DescriptionAr : Draft.DescriptionEn;

    /// <summary>The name is required here only while the other language has none.</summary>
    public bool NameRequired => Draft != null && (IsArabic ? Draft.NameEn : Draft.NameAr).Trim().Length == 0;

    /// <summary>The field is in the language that isn't the app's: its label names the language.</summary>
    public string? FieldSuffixKey => (_language() == "ar") == IsArabic ? null : IsArabic ? "studio.language.ar" : "studio.language.en";

    public bool CanAddLink => Draft != null && Draft.Links.Count < ProfileDraft.MaxLinks;

    public bool EmailInvalid => Draft != null && !ProfileDraft.IsValidContactEmail(Draft.ContactEmail);

    public bool LinksInvalid => Draft != null && Draft.Links.Any(ProfileDraft.IsIncompleteLink);

    public bool CanSave
    {
        get
        {
            if (Draft == null || !Draft.HasName || LinksInvalid || EmailInvalid || IsSaving) return false;
            return HandleLocked || (HandleState != HandleState.Unavailable && HandleState != HandleState.Checking);
        }
    }

    public bool IsDirty => Changed.Count > 0;

    /// <summary>The public channel page: its @handle once saved, else its id.</summary>
    public string? ChannelUrl => Channel == null ? null
        : Saved?.Handle is { Length: > 0 } handle && ShortLinks.ChannelHandle(handle, _shortLinkHost, _language()) is { } byHandle ? byHandle
        : ShortLinks.ChannelId(Channel.Id, _shortLinkHost, _language());

    public async Task LoadAsync(bool force = false)
    {
        var channel = _shell.ActiveChannel;
        if (channel == null || !channel.Can("channel.edit"))
        {
            _loadedFor = null;
            return;
        }
        // Loaded once per channel: a later refresh must not overwrite the draft
        if (!force && _loadedFor == channel.Id && Load == ProfileLoad.Ready) return;
        var gen = Interlocked.Increment(ref _generation);
        CancelHandleCheck();
        Load = ProfileLoad.Loading;
        SaveErrorKey = null;
        ImageErrorKey = null;
        JustSaved = false;
        _ = Translation.LoadAsync();
        try
        {
            var data = await _api.GetAsync(channel.Id);
            if (gen != _generation) return;
            _loadedFor = channel.Id;
            Channel = data;
            var draft = ProfileDraft.From(data);
            Saved = draft;
            Draft = draft;
            HandleState = draft.Handle.Length > 0 ? HandleState.Current : HandleState.Idle;
            HandleReason = null;
            Load = ProfileLoad.Ready;
        }
        catch (AuthRequiredException)
        {
            if (gen != _generation) return;
            Load = ProfileLoad.Error;
            _shell.ReportAuthRequired();
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or HttpRequestException)
        {
            Logger.Warn("channel profile not loaded", ex);
            if (gen == _generation) Load = ProfileLoad.Error;
        }
    }

    public Task RetryAsync() => LoadAsync(force: true);

    private void Update(Func<ProfileDraft, ProfileDraft> change)
    {
        if (Draft == null || !EditMode) return;
        JustSaved = false;
        SaveErrorKey = null;
        Draft = change(Draft);
    }

    public void SetName(string value) => Update(d => IsArabic ? d with { NameAr = value } : d with { NameEn = value });

    public void SetDescription(string value) => Update(d => IsArabic ? d with { DescriptionAr = value } : d with { DescriptionEn = value });

    public void SetContactEmail(string value) => Update(d => d with { ContactEmail = value });

    public void SetLocation(string value) => Update(d => d with { Location = value });

    public void SetDefaultAllowDownloads(bool value) => Update(d => d with { DefaultAllowDownloads = value });

    public void AddLink()
    {
        if (!CanAddLink) return;
        Update(d => d with { Links = d.Links.Append(new ChannelLink("", "")).ToList() });
    }

    public void SetLink(int index, string title, string url) =>
        Update(d => index < 0 || index >= d.Links.Count ? d : d with { Links = d.Links.Select((l, i) => i == index ? new ChannelLink(title, url) : l).ToList() });

    public void RemoveLink(int index) =>
        Update(d => index < 0 || index >= d.Links.Count ? d : d with { Links = d.Links.Where((_, i) => i != index).ToList() });

    /// <summary>The handle as typed: checked locally, then with the server once typing pauses.</summary>
    public void SetHandle(string value)
    {
        if (HandleLocked || Draft == null || !EditMode) return;
        Update(d => d with { Handle = value });
        CheckHandle();
    }

    private void CheckHandle()
    {
        CancelHandleCheck();
        var current = Saved?.Handle ?? "";
        var handle = ChannelHandles.Normalize(Draft?.Handle);
        if (handle.Length == 0 || (current.Length > 0 && handle == current))
        {
            SetHandleState(current.Length > 0 && handle == current ? HandleState.Current : HandleState.Idle, null);
            return;
        }

        if (ChannelHandles.LocalProblem(handle) is { } problem)
        {
            SetHandleState(HandleState.Unavailable, problem);
            return;
        }

        SetHandleState(HandleState.Checking, null);
        var cts = _handleCheck = new CancellationTokenSource();
        _ = AskAsync(handle, cts);
    }

    private async Task AskAsync(string handle, CancellationTokenSource cts)
    {
        try
        {
            await _delay(HandleDebounce, cts.Token);
            if (cts.IsCancellationRequested || _shell.ActiveChannel is not { } channel) return;
            var result = await _api.HandleAvailabilityAsync(channel.Id, handle, cts.Token);
            if (cts.IsCancellationRequested) return;
            SetHandleState(result.Available ? HandleState.Available : HandleState.Unavailable, result.Available ? null : result.Reason ?? "taken");
        }
        catch (OperationCanceledException)
        {
            // typed again
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or HttpRequestException or AuthRequiredException)
        {
            Logger.Warn("handle availability check failed", ex);
            if (!cts.IsCancellationRequested) SetHandleState(HandleState.Idle, null);
        }
    }

    private void SetHandleState(HandleState state, string? reason)
    {
        HandleReason = reason;
        HandleState = state;
    }

    private void CancelHandleCheck()
    {
        _handleCheck?.Cancel();
        _handleCheck = null;
    }

    /// <summary>The i18n key of the handle's status line, or null when there is none.</summary>
    public string? HandleStatusKey => HandleState switch
    {
        HandleState.Checking => "studio.profile.handleChecking",
        HandleState.Available => "studio.profile.handleAvailable",
        HandleState.Current => "studio.profile.handleCurrent",
        HandleState.Unavailable => HandleReason switch
        {
            "too_short" => "studio.profile.handleTooShort",
            "too_long" => "studio.profile.handleTooLong",
            "invalid_characters" => "studio.profile.handleInvalid",
            "reserved" => "studio.profile.handleReserved",
            _ => "studio.profile.handleTaken",
        },
        _ => null,
    };

    public async Task SaveAsync()
    {
        if (Draft is not { } draft || Saved is not { } saved || !CanSave || _shell.ActiveChannel is not { } channel) return;
        IsSaving = true;
        SaveErrorKey = null;
        var handle = ChannelHandles.Normalize(draft.Handle);
        var gen = _generation;
        try
        {
            var en = draft.NameEn.Trim();
            var ar = draft.NameAr.Trim();
            var update = new ChannelProfileUpdate
            {
                // Plain field: English when filled, else Arabic
                Name = en.Length > 0 ? en : ar.Length > 0 ? ar : Channel?.Name ?? "",
                NameLocalized = new Dictionary<string, string> { ["en"] = en, ["ar"] = ar },
                Description = draft.DescriptionEn.Trim().Length > 0 ? draft.DescriptionEn.Trim() : draft.DescriptionAr.Trim(),
                DescriptionLocalized = new Dictionary<string, string> { ["en"] = draft.DescriptionEn, ["ar"] = draft.DescriptionAr },
                // Only a changed handle is sent; an empty field keeps the current one, and admins never send one
                Handle = !HandleLocked && handle.Length > 0 && handle != saved.Handle ? handle : null,
                Links = ProfileDraft.CleanLinks(draft.Links),
                ContactEmail = draft.ContactEmail.Trim(),
                Location = draft.Location.Trim(),
                DefaultAllowDownloads = OfflineDownloadsOn && draft.DefaultAllowDownloads != saved.DefaultAllowDownloads ? draft.DefaultAllowDownloads : null,
            };
            var result = await _api.UpdateAsync(channel.Id, update);
            if (gen != _generation) return;
            Logger.Info("channel profile saved: " + string.Join(",", Changed));
            Channel = result;
            var next = ProfileDraft.From(result);
            Saved = next;
            Draft = next;
            CancelHandleCheck();
            SetHandleState(next.Handle.Length > 0 ? HandleState.Current : HandleState.Idle, null);
            JustSaved = true;
            _ = _shell.RefreshChannelsAsync();
        }
        catch (AuthRequiredException)
        {
            SaveErrorKey = "studio.profile.saveFailedRetry";
            _shell.ReportAuthRequired();
        }
        catch (StudioApiException ex) when (ex.Status is int)
        {
            Logger.Warn("channel profile save refused", ex);
            SaveErrorKey = SaveErrorKeyOf(ex);
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or HttpRequestException)
        {
            Logger.Warn("channel profile save failed", ex);
            SaveErrorKey = "studio.profile.saveFailedRetry";
        }
        finally
        {
            IsSaving = false;
        }
    }

    /// <summary>web channelSaveError: a move under way, a handle someone took meanwhile, or that it failed.</summary>
    public static string SaveErrorKeyOf(StudioApiException ex) =>
        ex.Code == "move_in_progress" ? "studio.profile.moveInProgress"
        : ex.Reason == "taken" ? "studio.profile.handleTaken"
        : "studio.profile.saveFailed";

    public void Discard()
    {
        if (Saved == null) return;
        CancelHandleCheck();
        Draft = Saved;
        SaveErrorKey = null;
        SetHandleState(Saved.Handle.Length > 0 ? HandleState.Current : HandleState.Idle, null);
    }

    /// <summary>
    /// A cropped picture (JPEG) to upload. Picking again while one uploads sends the last pick once that finishes.
    /// </summary>
    public async Task UploadImageAsync(ChannelImageKind kind, byte[] jpeg, string fileName)
    {
        if (_shell.ActiveChannel is not { } channel) return;
        SetPreview(kind, jpeg);
        if (IsUploading(kind))
        {
            _pendingImages[kind] = (jpeg, fileName);
            return;
        }

        SetUploading(kind, true);
        ImageErrorKey = null;
        try
        {
            var data = jpeg;
            var name = fileName;
            while (true)
            {
                try
                {
                    var updated = await _api.UploadImageAsync(channel.Id, kind, data, name);
                    // Another channel opened meanwhile: its draft stays as it is
                    if (_loadedFor == channel.Id) SetSavedImage(kind, kind == ChannelImageKind.Avatar ? updated.AvatarUrl ?? "" : updated.CoverUrl ?? "");
                    _ = _shell.RefreshChannelsAsync();
                }
                catch (AuthRequiredException)
                {
                    ImageErrorKey = "studio.profile.imageFailed";
                    _shell.ReportAuthRequired();
                }
                catch (Exception ex) when (ex is StudioApiException or RateLimitedException or HttpRequestException)
                {
                    Logger.Warn("channel image upload failed", ex);
                    ImageErrorKey = "studio.profile.imageFailed";
                }

                if (!_pendingImages.TryGetValue(kind, out var next)) break;
                _pendingImages.Remove(kind);
                (data, name) = next;
            }
        }
        finally
        {
            SetUploading(kind, false);
            SetPreview(kind, null);
        }
    }

    /// <summary>Remove picture / Remove banner, after the in-app confirmation.</summary>
    public async Task RemoveImageAsync(ChannelImageKind kind)
    {
        if (_shell.ActiveChannel is not { } channel || IsUploading(kind)) return;
        if (!await Confirm("studio.profile.removeImage", Array.Empty<object>())) return;
        ImageErrorKey = null;
        SetUploading(kind, true);
        try
        {
            await _api.UpdateAsync(channel.Id, kind == ChannelImageKind.Avatar ? new ChannelProfileUpdate { AvatarUrl = "" } : new ChannelProfileUpdate { CoverUrl = "" });
            if (_loadedFor == channel.Id) SetSavedImage(kind, "");
            _ = _shell.RefreshChannelsAsync();
        }
        catch (AuthRequiredException)
        {
            ImageErrorKey = "studio.profile.saveFailed";
            _shell.ReportAuthRequired();
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or HttpRequestException)
        {
            Logger.Warn("channel image not removed", ex);
            ImageErrorKey = "studio.profile.saveFailed";
        }
        finally
        {
            SetUploading(kind, false);
        }
    }

    /// <summary>A picked file could not be read as an image.</summary>
    public void ImageUnreadable() => ImageErrorKey = "studio.crop.loadFailed";

    public bool IsUploading(ChannelImageKind kind) => kind == ChannelImageKind.Avatar ? UploadingAvatar : UploadingCover;

    private void SetUploading(ChannelImageKind kind, bool on)
    {
        if (kind == ChannelImageKind.Avatar) UploadingAvatar = on;
        else UploadingCover = on;
    }

    private void SetPreview(ChannelImageKind kind, byte[]? data)
    {
        if (kind == ChannelImageKind.Avatar) AvatarPreview = data;
        else CoverPreview = data;
    }

    private void SetSavedImage(ChannelImageKind kind, string url)
    {
        ProfileDraft With(ProfileDraft d) => kind == ChannelImageKind.Avatar ? d with { AvatarUrl = url } : d with { CoverUrl = url };
        if (Saved != null) Saved = With(Saved);
        if (Draft != null) Draft = With(Draft);
        if (Channel != null)
        {
            if (kind == ChannelImageKind.Avatar) Channel.AvatarUrl = url;
            else Channel.CoverUrl = url;
        }
    }

    private void Recount()
    {
        if (Saved == null || Draft == null)
        {
            Changed = Array.Empty<string>();
            return;
        }

        var list = ProfileDraft.Changed(Saved, Draft);
        Changed = OfflineDownloadsOn ? list : list.Where(f => f != "defaultAllowDownloads").ToList();
    }

    partial void OnSavedChanged(ProfileDraft? value)
    {
        Recount();
        OnPropertyChanged(nameof(ChannelUrl));
    }

    partial void OnDraftChanged(ProfileDraft? value)
    {
        Recount();
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(NameRequired));
        OnPropertyChanged(nameof(CanAddLink));
        OnPropertyChanged(nameof(EmailInvalid));
        OnPropertyChanged(nameof(LinksInvalid));
        OnPropertyChanged(nameof(CanSave));
    }

    partial void OnChangedChanged(IReadOnlyList<string> value) => OnPropertyChanged(nameof(IsDirty));

    partial void OnEditLanguageChanged(string value)
    {
        OnPropertyChanged(nameof(IsArabic));
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(NameRequired));
        OnPropertyChanged(nameof(FieldSuffixKey));
    }

    partial void OnHandleStateChanged(HandleState value)
    {
        OnPropertyChanged(nameof(CanSave));
        OnPropertyChanged(nameof(HandleStatusKey));
    }

    partial void OnHandleReasonChanged(string? value) => OnPropertyChanged(nameof(HandleStatusKey));

    partial void OnIsSavingChanged(bool value) => OnPropertyChanged(nameof(CanSave));

    partial void OnChannelChanged(ChannelProfile? value) => OnPropertyChanged(nameof(ChannelUrl));
}
