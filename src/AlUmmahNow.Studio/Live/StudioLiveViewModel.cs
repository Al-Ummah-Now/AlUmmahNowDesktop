using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Shell;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.Live;

/// <summary>
/// Studio Live control room (E19 19.7): channel live streams, creation/deletion, hidden-by-default stream key and
/// server URL with copy actions, and one-click OBS profile / service file export.
/// Kept platform-neutral so Windows, Linux and macOS share or mirror the exact state machine.
/// </summary>
public sealed partial class StudioLiveViewModel : ObservableObject
{
    private static readonly Logger Logger = Log.For("live");
    private static readonly HashSet<string> KnownErrorCodes = new(StringComparer.Ordinal)
    {
        "live_capacity",
        "live_provider_error",
        "live_hours_used",
        "live_concurrent_limit",
        "terms_required",
    };

    private readonly StudioShellViewModel _shell;
    private readonly IStudioLiveApi _api;
    private int _loadGeneration;
    private int _ingestGeneration;
    private string? _loadedKey;

    [ObservableProperty] private StudioLiveQuota? _quota;
    [ObservableProperty] private IReadOnlyList<StudioLiveStream> _streams = Array.Empty<StudioLiveStream>();
    [ObservableProperty] private string? _nextCursor;
    [ObservableProperty] private StudioLiveStream? _selectedStream;
    [ObservableProperty] private StudioLiveIngest? _ingest;
    [ObservableProperty] private StudioLiveState? _streamState;
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private bool _isLoadingMore;
    [ObservableProperty] private bool _isCreating;
    [ObservableProperty] private bool _isLoadingIngest;
    [ObservableProperty] private bool _isKeyRevealed;
    [ObservableProperty] private string _draftTitle = "";
    [ObservableProperty] private string _draftDescription = "";
    [ObservableProperty] private bool _draftIsPrivate;
    [ObservableProperty] private string? _errorKey;
    [ObservableProperty] private string? _ingestErrorKey;
    [ObservableProperty] private string? _noticeKey;
    [ObservableProperty] private IReadOnlyList<object> _noticeArgs = Array.Empty<object>();

    public StudioLiveViewModel(StudioShellViewModel shell, IStudioLiveApi api)
    {
        _shell = shell;
        _api = api;
        _shell.ChannelChanged += (_, _) => OnShellScopeChanged();
        _shell.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(StudioShellViewModel.Features)) OnFeaturesChanged();
        };
    }

    public Func<string, object[], Task<bool>> Confirm { get; set; } = (_, _) => Task.FromResult(false);

    public Func<Task<string?>> PickObsFolder { get; set; } = () => Task.FromResult<string?>(null);

    public Func<string, Task<string?>> PickObsServiceSavePath { get; set; } = _ => Task.FromResult<string?>(null);

    public Action<string>? CopyToClipboard { get; set; }

    public Func<string?> DetectObsProfilesDir { get; set; } = () => ObsProfileExport.DetectObsProfilesDirectory();

    public StudioChannel? ActiveChannel => _shell.ActiveChannel;

    public bool CanManage => _shell.ActiveChannel?.Can("live.manage") == true;

    public bool IsChannelOwner => _shell.ActiveChannel?.Role == ChannelRole.Owner;

    public bool HasMore => !string.IsNullOrEmpty(NextCursor);

    public string DisplayedStreamKey => Ingest == null
        ? ""
        : (IsKeyRevealed ? Ingest.StreamKey : ObsProfileExport.HiddenKeyMask);

    public string DisplayedFfmpegCommand => Ingest == null
        ? ""
        : (IsKeyRevealed ? Ingest.FfmpegExample : ObsProfileExport.MaskSecret(Ingest.FfmpegExample, Ingest.StreamKey));

    public string? ProtocolHelpKey => Ingest?.Protocol switch
    {
        StudioLiveProtocol.HttpsHls => "studio.live.help.https_hls",
        StudioLiveProtocol.Srt => "studio.live.help.srt",
        StudioLiveProtocol.Rtmp => "studio.live.help.rtmp",
        _ => null,
    };

    private string? CurrentScopeKey =>
        _shell.ActiveAccount is { } a && _shell.ActiveChannel is { } c ? a.UserId + "\n" + c.Id : null;

    partial void OnNextCursorChanged(string? value) => OnPropertyChanged(nameof(HasMore));

    partial void OnIngestChanged(StudioLiveIngest? value)
    {
        OnPropertyChanged(nameof(DisplayedStreamKey));
        OnPropertyChanged(nameof(DisplayedFfmpegCommand));
        OnPropertyChanged(nameof(ProtocolHelpKey));
    }

    partial void OnIsKeyRevealedChanged(bool value)
    {
        OnPropertyChanged(nameof(DisplayedStreamKey));
        OnPropertyChanged(nameof(DisplayedFfmpegCommand));
    }

    private void OnShellScopeChanged()
    {
        ResetState();
        OnPropertyChanged(nameof(ActiveChannel));
        OnPropertyChanged(nameof(CanManage));
        OnPropertyChanged(nameof(IsChannelOwner));
        if (_shell.Features.IsOn(UserFeatures.Live) && CurrentScopeKey != null)
        {
            _ = LoadAsync();
        }
    }

    private void OnFeaturesChanged()
    {
        if (!_shell.Features.IsOn(UserFeatures.Live))
        {
            ResetState();
            return;
        }

        if (CurrentScopeKey is { } key && _loadedKey != key && !IsLoading)
        {
            _ = LoadAsync();
        }
    }

    private void ResetState()
    {
        Interlocked.Increment(ref _loadGeneration);
        Interlocked.Increment(ref _ingestGeneration);
        _loadedKey = null;
        Quota = null;
        Streams = Array.Empty<StudioLiveStream>();
        NextCursor = null;
        SelectedStream = null;
        Ingest = null;
        StreamState = null;
        IsKeyRevealed = false;
        IsLoading = false;
        IsLoadingMore = false;
        IsLoadingIngest = false;
        ErrorKey = null;
        IngestErrorKey = null;
        ClearNotice();
    }

    /// <summary>Formats the owner's monthly live quota line (null when unlimited or acting as a team member).</summary>
    public string? QuotaLine(Localizer l)
    {
        if (!IsChannelOwner || Quota is not { } q) return null;
        var usedHours = Math.Round(q.UsedMinutes / 60.0, 1);
        if (q.Allowed)
        {
            if (q.Unlimited || q.HoursMonth is not double totalHours) return null;
            return q.MaxStreamMinutes is int maxMinutes && maxMinutes > 0
                ? l.Format("studio.live.quota.usage", l.Decimal(usedHours), l.Decimal(totalHours), l.Number(maxMinutes))
                : l.Format("studio.live.quota.usageNoMax", l.Decimal(usedHours), l.Decimal(totalHours));
        }

        if (q.Reason == "hours_used")
        {
            return l.Format("studio.live.quota.hoursUsed", l.Decimal(usedHours), l.Decimal(q.HoursMonth ?? 0));
        }

        if (q.Reason == "pending_deletion")
        {
            return l["studio.live.quota.pendingDeletion"];
        }

        return null;
    }

    public string? FormattedNotice(Localizer l)
    {
        if (string.IsNullOrEmpty(NoticeKey)) return null;
        return NoticeArgs.Count == 0 ? l[NoticeKey!] : l.Format(NoticeKey!, NoticeArgs.ToArray());
    }

    public async Task LoadAsync()
    {
        OnPropertyChanged(nameof(ActiveChannel));
        OnPropertyChanged(nameof(CanManage));
        OnPropertyChanged(nameof(IsChannelOwner));
        if (_shell.ActiveAccount == null || _shell.ActiveChannel is not { } channel)
        {
            ResetState();
            return;
        }

        var scopeKey = CurrentScopeKey;
        var gen = Interlocked.Increment(ref _loadGeneration);
        IsLoading = true;
        ErrorKey = null;
        ClearNotice();
        try
        {
            var listTask = _api.ListLiveStreamsAsync(channel.Id);
            var quotaTask = channel.Role == ChannelRole.Owner ? SafeQuotaAsync() : Task.FromResult<StudioLiveQuota?>(null);
            await Task.WhenAll(listTask, quotaTask);
            if (gen != _loadGeneration) return;

            _loadedKey = scopeKey;
            var page = listTask.Result;
            Quota = quotaTask.Result;
            Streams = page.Items;
            NextCursor = page.Cursor;

            var keepId = SelectedStream?.Id;
            var pick = (keepId == null ? null : page.Items.FirstOrDefault(s => s.Id == keepId))
                ?? page.Items.FirstOrDefault(s => s.HasEncoderIngest && !s.IsSettled)
                ?? page.Items.FirstOrDefault();
            await SelectStreamCoreAsync(pick, gen);
        }
        catch (AuthRequiredException)
        {
            if (gen == _loadGeneration) _shell.ReportAuthRequired();
        }
        catch (StudioApiException ex) when (IsLiveFeatureHidden(ex))
        {
            if (gen == _loadGeneration)
            {
                ResetState();
                _ = _shell.RefreshFeaturesAsync(force: true);
            }
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            Logger.Warn("live streams did not load", ex);
            if (gen == _loadGeneration) ErrorKey = "studio.live.loadFailed";
        }
        finally
        {
            if (gen == _loadGeneration) IsLoading = false;
        }
    }

    public async Task LoadMoreAsync()
    {
        if (IsLoading || IsLoadingMore || string.IsNullOrEmpty(NextCursor) || _shell.ActiveChannel is not { } channel) return;
        var gen = _loadGeneration;
        IsLoadingMore = true;
        ErrorKey = null;
        try
        {
            var page = await _api.ListLiveStreamsAsync(channel.Id, NextCursor);
            if (gen != _loadGeneration) return;
            var existing = new HashSet<string>(Streams.Select(s => s.Id), StringComparer.Ordinal);
            var combined = Streams.Concat(page.Items.Where(s => existing.Add(s.Id))).ToList();
            Streams = combined;
            NextCursor = page.Cursor;
        }
        catch (AuthRequiredException)
        {
            if (gen == _loadGeneration) _shell.ReportAuthRequired();
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            Logger.Warn("more live streams did not load", ex);
            if (gen == _loadGeneration) ErrorKey = "studio.live.loadFailed";
        }
        finally
        {
            if (gen == _loadGeneration) IsLoadingMore = false;
        }
    }

    public Task SelectStreamAsync(StudioLiveStream? stream) => SelectStreamCoreAsync(stream, _loadGeneration);

    private async Task SelectStreamCoreAsync(StudioLiveStream? stream, int loadGen)
    {
        var ingestGen = Interlocked.Increment(ref _ingestGeneration);
        SelectedStream = stream;
        IsKeyRevealed = false;
        Ingest = null;
        StreamState = null;
        IngestErrorKey = null;

        if (stream == null || !stream.HasEncoderIngest || stream.IsSettled || _shell.ActiveChannel is not { } channel)
        {
            IsLoadingIngest = false;
            return;
        }

        IsLoadingIngest = true;
        try
        {
            var view = await _api.GetLiveIngestAsync(stream.Id, channel.Id);
            if (loadGen != _loadGeneration || ingestGen != _ingestGeneration) return;
            Ingest = view.Ingest;
            StreamState = view.State;
        }
        catch (AuthRequiredException)
        {
            if (loadGen == _loadGeneration) _shell.ReportAuthRequired();
        }
        catch (StudioApiException ex) when (IsLiveFeatureHidden(ex))
        {
            if (loadGen == _loadGeneration)
            {
                ResetState();
                _ = _shell.RefreshFeaturesAsync(force: true);
            }
        }
        catch (StudioApiException ex) when (ex.Status == 409 && ex.Code == "premiere_no_ingest")
        {
            if (ingestGen == _ingestGeneration) Ingest = null;
        }
        catch (StudioApiException ex) when (ex.Status == 403)
        {
            if (ingestGen == _ingestGeneration) IngestErrorKey = "studio.live.ingestNotOwner";
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            Logger.Warn("live ingest did not load", ex);
            if (ingestGen == _ingestGeneration) IngestErrorKey = "studio.live.ingestFailed";
        }
        finally
        {
            if (ingestGen == _ingestGeneration) IsLoadingIngest = false;
        }
    }

    public async Task CreateStreamAsync()
    {
        if (!CanManage || IsCreating || _shell.ActiveChannel is not { } channel) return;
        var title = (DraftTitle ?? "").Trim();
        if (title.Length == 0)
        {
            ErrorKey = "studio.live.titleRequired";
            return;
        }

        var gen = _loadGeneration;
        IsCreating = true;
        ErrorKey = null;
        ClearNotice();
        try
        {
            var created = await _api.CreateLiveStreamAsync(new StudioLiveCreateRequest
            {
                Title = title,
                Description = (DraftDescription ?? "").Trim(),
                IsPrivate = DraftIsPrivate,
            }, channel.Id);
            if (gen != _loadGeneration) return;

            DraftTitle = "";
            DraftDescription = "";
            DraftIsPrivate = false;
            Streams = new[] { created }.Concat(Streams.Where(s => s.Id != created.Id)).ToList();
            await SelectStreamCoreAsync(created, gen);
            if (channel.Role == ChannelRole.Owner) Quota = await SafeQuotaAsync() ?? Quota;
            Logger.Info("live stream created");
        }
        catch (AuthRequiredException)
        {
            if (gen == _loadGeneration) _shell.ReportAuthRequired();
        }
        catch (StudioApiException ex) when (IsLiveFeatureHidden(ex))
        {
            if (gen == _loadGeneration)
            {
                ResetState();
                _ = _shell.RefreshFeaturesAsync(force: true);
            }
        }
        catch (StudioApiException ex)
        {
            Logger.Warn("live stream not created", ex);
            if (gen == _loadGeneration) ErrorKey = MapLiveError(ex);
        }
        catch (RateLimitedException)
        {
            if (gen == _loadGeneration) ErrorKey = "studio.live.error.generic";
        }
        finally
        {
            if (gen == _loadGeneration) IsCreating = false;
        }
    }

    public async Task DeleteStreamAsync(StudioLiveStream stream)
    {
        if (stream == null || !CanManage || _shell.ActiveChannel is not { } channel) return;
        if (!await Confirm("studio.live.deleteConfirm", new object[] { stream.Title })) return;

        var gen = _loadGeneration;
        ErrorKey = null;
        ClearNotice();
        try
        {
            await _api.DeleteLiveStreamAsync(stream.Id, channel.Id);
            if (gen != _loadGeneration) return;

            var remaining = Streams.Where(s => s.Id != stream.Id).ToList();
            Streams = remaining;
            SetNotice("studio.live.deleted");
            if (SelectedStream?.Id == stream.Id)
            {
                var next = remaining.FirstOrDefault(s => s.HasEncoderIngest && !s.IsSettled) ?? remaining.FirstOrDefault();
                await SelectStreamCoreAsync(next, gen);
            }

            if (channel.Role == ChannelRole.Owner) Quota = await SafeQuotaAsync() ?? Quota;
            Logger.Info("live stream deleted");
        }
        catch (AuthRequiredException)
        {
            if (gen == _loadGeneration) _shell.ReportAuthRequired();
        }
        catch (StudioApiException ex) when (IsLiveFeatureHidden(ex))
        {
            if (gen == _loadGeneration)
            {
                ResetState();
                _ = _shell.RefreshFeaturesAsync(force: true);
            }
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            Logger.Warn("live stream not deleted", ex);
            if (gen == _loadGeneration) ErrorKey = ex is StudioApiException apiEx ? MapLiveError(apiEx) : "studio.live.error.generic";
        }
    }

    public void ToggleRevealKey()
    {
        if (Ingest != null) IsKeyRevealed = !IsKeyRevealed;
    }

    public void CopyServerUrl()
    {
        if (Ingest is not { Url.Length: > 0 } ingest) return;
        CopyToClipboard?.Invoke(ingest.Url);
        SetNotice("studio.live.copiedServerUrl");
    }

    public void CopyStreamKey()
    {
        if (Ingest is not { StreamKey.Length: > 0 } ingest) return;
        CopyToClipboard?.Invoke(ingest.StreamKey);
        SetNotice("studio.live.copiedStreamKey");
    }

    public void CopyFfmpegCommand()
    {
        if (Ingest is not { FfmpegExample.Length: > 0 } ingest) return;
        CopyToClipboard?.Invoke(ingest.FfmpegExample);
        SetNotice("studio.live.copiedFfmpeg");
    }

    public async Task ExportToObsAsync()
    {
        if (Ingest is not { } ingest) return;
        ErrorKey = null;
        ClearNotice();
        var folder = DetectObsProfilesDir();
        if (string.IsNullOrEmpty(folder))
        {
            folder = await PickObsFolder();
            if (string.IsNullOrEmpty(folder)) return;
        }

        try
        {
            var (profileName, dir) = ObsProfileExport.WriteProfile(folder!, ingest, ActiveChannel?.Name);
            SetNotice("studio.live.obs.exported", profileName, dir);
            Logger.Info("exported OBS profile");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Logger.Warn("OBS profile export failed", ex);
            ErrorKey = "studio.live.obs.failed";
        }
    }

    public async Task SaveObsServiceFileAsync()
    {
        if (Ingest is not { } ingest) return;
        ErrorKey = null;
        ClearNotice();
        var path = await PickObsServiceSavePath("service.json");
        if (string.IsNullOrEmpty(path)) return;

        try
        {
            ObsProfileExport.WriteServiceFile(path!, ingest);
            SetNotice("studio.live.obs.savedService", path!);
            Logger.Info("saved OBS service file");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Logger.Warn("OBS service file save failed", ex);
            ErrorKey = "studio.live.obs.failed";
        }
    }

    private async Task<StudioLiveQuota?> SafeQuotaAsync()
    {
        try
        {
            return await _api.LiveQuotaAsync();
        }
        catch (AuthRequiredException)
        {
            throw;
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            Logger.Warn("live quota did not load", ex);
            return null;
        }
    }

    private static bool IsLiveFeatureHidden(StudioApiException ex) =>
        ex.IsFeatureOff || ex.Code == "upgrade_required" || ex.Code == "live_not_in_tier";

    private static string MapLiveError(StudioApiException ex)
    {
        if (ex.Code != null && KnownErrorCodes.Contains(ex.Code))
        {
            return "studio.live.error." + ex.Code;
        }

        if (ex.Status == 403) return "studio.live.readOnly";
        return "studio.live.error.generic";
    }

    private void SetNotice(string key, params object[] args)
    {
        NoticeArgs = args;
        NoticeKey = key;
    }

    private void ClearNotice()
    {
        NoticeArgs = Array.Empty<object>();
        NoticeKey = null;
    }
}
