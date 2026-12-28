using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Shell;
using AlUmmahNow.Studio.Tags;
using AlUmmahNow.Studio.Videos;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.Live;

public enum StudioGoLivePhase
{
    Ready,
    Waiting,
    Live,
    Ended,
}

/// <summary>
/// Studio Live control room (E19 19.7): channel live streams, creation/deletion, hidden-by-default stream key and
/// server URL with copy actions, one-click OBS export, live-refreshed stream health, and Go live / End stream.
/// Kept platform-neutral so Windows, Linux and macOS share or mirror the exact state machine.
/// </summary>
public sealed partial class StudioLiveViewModel : ObservableObject
{
    public static readonly TimeSpan DefaultHealthPollInterval = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan SecretClipboardLifetime = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan ErrorHealthPollInterval = TimeSpan.FromSeconds(15);

    private static readonly Logger Logger = Log.For("live");
    private static readonly HashSet<string> KnownErrorCodes = new(StringComparer.Ordinal)
    {
        "live_capacity",
        "live_provider_error",
        "live_hours_used",
        "live_concurrent_limit",
        "terms_required",
        "transfer_in_progress",
    };

    private readonly StudioShellViewModel _shell;
    private readonly IStudioLiveApi _api;
    private readonly Func<DateTimeOffset> _now;
    private int _loadGeneration;
    private int _ingestGeneration;
    private int _createGeneration;
    private int _healthGeneration;
    private CancellationTokenSource? _activeHealthPollCts;
    private string? _loadedKey;
    private string? _startedStreamId;
    private string? _copiedSecret;
    private LiveSpot _copiedFrom;
    private DateTimeOffset _clearSecretAt = DateTimeOffset.MaxValue;
    private DateTimeOffset _nextHealthPollAt = DateTimeOffset.MaxValue;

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
    [ObservableProperty] private bool _isStarting;
    [ObservableProperty] private bool _isEnding;
    [ObservableProperty] private bool _isKeyRevealed;
    [ObservableProperty] private bool _isTabSelected = true;
    [ObservableProperty] private bool _isPageActive = true;
    [ObservableProperty] private string _draftTitle = "";
    [ObservableProperty] private string _draftDescription = "";
    [ObservableProperty] private bool _draftIsPrivate;
    [ObservableProperty] private string? _ingestErrorKey;

    private Func<string, object[], Task<bool>> _confirm = (_, _) => Task.FromResult(false);

    public StudioLiveViewModel(StudioShellViewModel shell, IStudioLiveApi api, Func<DateTimeOffset>? now = null)
    {
        _shell = shell;
        _api = api;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        Chat = new StudioLiveChatViewModel(shell, api, _now);
        TagField = new TagFieldViewModel(null, () => _shell.ActiveChannel?.Id) { IsLive = true };
        TagField.Edited += (_, _) => Forget(LiveSpot.Tags);
        _shell.ChannelChanged += (_, _) =>
        {
            OnShellScopeChanged();
            TagField.ChannelChanged();
        };
        _shell.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(StudioShellViewModel.Features)) OnFeaturesChanged();
        };
    }

    public StudioLiveChatViewModel Chat { get; }

    public Func<string, object[], Task<bool>> Confirm
    {
        get => _confirm;
        set
        {
            _confirm = value ?? ((_, _) => Task.FromResult(false));
            Chat.Confirm = _confirm;
        }
    }

    public Func<Task<string?>> PickObsFolder { get; set; } = () => Task.FromResult<string?>(null);

    public Func<string, Task<string?>> PickObsServiceSavePath { get; set; } = _ => Task.FromResult<string?>(null);

    /// <summary>Copies non-secret text (such as the public server URL) to the clipboard; false when the clipboard refused.</summary>
    public Func<string, bool>? CopyToClipboard { get; set; }

    /// <summary>Copies secret credentials (stream key or ffmpeg command) excluded from clipboard history/roaming where supported; false when the clipboard refused.</summary>
    public Func<string, bool>? CopySecretToClipboard { get; set; }

    /// <summary>
    /// Clears the clipboard only if this application still owns the given secret write, and says whether it did. When it is
    /// busy callers can retry.
    /// </summary>
    public Func<string, ClipboardClear>? ClearOwnedSecretFromClipboard { get; set; }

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
        : (IsKeyRevealed ? FfmpegCommand : ObsProfileExport.MaskSecret(FfmpegCommand, Ingest.StreamKey));

    private string FfmpegCommand => LiveFfmpeg.Command(Ingest?.FfmpegExample ?? "", OperatingSystem.IsWindows());

    /// <summary>
    /// An encoder's own stream settings (a server and a key) reach this server. They do not over HTTPS: there OBS sends
    /// through its recording, set up by the exported profile.
    /// </summary>
    public bool TakesServerAndKey => Ingest is { Protocol: not StudioLiveProtocol.HttpsHls };

    /// <summary>The person opened a stream or made one: its place on the page is where to go now.</summary>
    public event Action? StreamOpened;

    public string? ProtocolHelpKey => Ingest?.Protocol switch
    {
        StudioLiveProtocol.HttpsHls => "studio.live.help.https_hls",
        StudioLiveProtocol.Srt => "studio.live.help.srt",
        StudioLiveProtocol.Rtmp => "studio.live.help.rtmp",
        _ => null,
    };

    /// <summary>Broadcast phase matching web Studio <c>goLivePhase(state, started)</c>.</summary>
    public StudioGoLivePhase Phase
    {
        get
        {
            if (SelectedStream == null) return StudioGoLivePhase.Ready;
            if (StreamState is { } st)
            {
                if (st.Status is StudioLiveStatus.Ended or StudioLiveStatus.Cancelled
                    || st.SessionStatus is "ended" or "failed")
                {
                    return StudioGoLivePhase.Ended;
                }

                if (st.Receiving) return StudioGoLivePhase.Live;
                if (st.Status == StudioLiveStatus.Live || st.SessionStatus == "live" || _startedStreamId == SelectedStream.Id)
                {
                    return StudioGoLivePhase.Waiting;
                }

                return StudioGoLivePhase.Ready;
            }

            return SelectedStream.IsSettled ? StudioGoLivePhase.Ended : StudioGoLivePhase.Ready;
        }
    }

    public string PhaseHeadlineKey => Phase switch
    {
        StudioGoLivePhase.Live => "studio.live.health.live",
        StudioGoLivePhase.Waiting => Ingest?.Protocol == StudioLiveProtocol.HttpsHls ? "studio.live.health.waitingHttps" : "studio.live.health.waiting",
        StudioGoLivePhase.Ended => "studio.live.health.ended",
        _ => TakesServerAndKey ? "studio.live.next.server" : "studio.live.next.https",
    };

    public string ConnectionStateKey
    {
        get
        {
            if (Phase == StudioGoLivePhase.Ended)
            {
                return StreamState?.SessionStatus == "failed"
                    ? "studio.live.health.connection.disconnected"
                    : "studio.live.health.connection.ended";
            }

            return Phase switch
            {
                StudioGoLivePhase.Live => "studio.live.health.connection.connected",
                StudioGoLivePhase.Waiting => "studio.live.health.connection.waiting",
                _ => "studio.live.health.connection.idle",
            };
        }
    }

    public bool IsSignalArriving => StreamState?.Receiving == true;

    public string SignalStateKey => IsSignalArriving
        ? "studio.live.health.signal.receiving"
        : "studio.live.health.signal.none";

    public string? EffectiveVodUrl =>
        !string.IsNullOrEmpty(StreamState?.VodUrl) ? StreamState!.VodUrl : SelectedStream?.VodUrl;

    private bool IsCancelledStream =>
        StreamState?.Status == StudioLiveStatus.Cancelled
        || (StreamState == null && SelectedStream?.Status == StudioLiveStatus.Cancelled);

    public string? RecordingStatusKey => Phase != StudioGoLivePhase.Ended
        ? null
        : (!string.IsNullOrEmpty(EffectiveVodUrl)
            ? "studio.live.health.recordingReady"
            : (IsCancelledStream ? null : "studio.live.health.recordingPreparing"));

    /// <summary>What the creator can do so that the next stream arrives better; null when there is nothing to say.</summary>
    public string? HealthHintKey => Phase == StudioGoLivePhase.Live && StreamState?.OldObsSettings == true
        ? "studio.live.health.oldObs"
        : null;

    public bool IsHealthSettled =>
        Phase == StudioGoLivePhase.Ended && (!string.IsNullOrEmpty(EffectiveVodUrl) || IsCancelledStream);

    public bool CanGoLive =>
        CanManage && SelectedStream is { HasEncoderIngest: true } && Phase == StudioGoLivePhase.Ready
        && !IsStarting && !IsEnding && !IsLoadingIngest;

    public bool CanEndStream =>
        CanManage && SelectedStream is { HasEncoderIngest: true }
        && (Phase == StudioGoLivePhase.Waiting || Phase == StudioGoLivePhase.Live)
        && !IsStarting && !IsEnding;

    public string BitrateDisplay(Localizer l) =>
        StreamState?.BitrateKbps is int kbps && kbps > 0
            ? l.Format("studio.live.health.kbps", l.Number(kbps))
            : l["studio.live.health.notReported"];

    public string DroppedFramesDisplay(Localizer l) =>
        StreamState?.DroppedFrames is long df && df >= 0
            ? l.Number(df)
            : l["studio.live.health.notReported"];

    public string WatchingDisplay(Localizer l) =>
        StreamState?.Viewers is int v && v >= 0
            ? l.Number(v)
            : l["studio.live.health.notReported"];

    public string? StartedAtDisplay(Localizer l)
    {
        var at = StreamState?.StartedAt ?? SelectedStream?.ActualStartTime;
        return at is DateTimeOffset t ? l.Format("studio.live.health.startedAt", l.DateTime(t)) : null;
    }

    private string? CurrentScopeKey =>
        _shell.ActiveAccount is { } a && _shell.ActiveChannel is { } c ? a.UserId + "\n" + c.Id : null;

    partial void OnNextCursorChanged(string? value) => OnPropertyChanged(nameof(HasMore));

    partial void OnSelectedStreamChanged(StudioLiveStream? value)
    {
        NotifyHealthChanged();
        ResetSettings(value);
    }

    partial void OnStreamStateChanged(StudioLiveState? value) => NotifyHealthChanged();

    partial void OnIsLoadingIngestChanged(bool value) => NotifyHealthChanged();

    partial void OnIsStartingChanged(bool value) => NotifyHealthChanged();

    partial void OnIsEndingChanged(bool value) => NotifyHealthChanged();

    partial void OnIsTabSelectedChanged(bool value)
    {
        if (!value)
        {
            ClearCopiedSecret();
            if (!DeviceProtected) CloseDevice();
        }
        else _ = CheckInputsAsync();
    }

    partial void OnIsPageActiveChanged(bool value)
    {
        Chat.IsPageActive = value;
        if (value && SelectedStream is { HasEncoderIngest: true } && !IsHealthSettled && _nextHealthPollAt == DateTimeOffset.MaxValue)
        {
            _nextHealthPollAt = _now();
        }
    }

    partial void OnIngestChanged(StudioLiveIngest? value)
    {
        OnPropertyChanged(nameof(DisplayedStreamKey));
        OnPropertyChanged(nameof(DisplayedFfmpegCommand));
        OnPropertyChanged(nameof(ProtocolHelpKey));
        OnPropertyChanged(nameof(TakesServerAndKey));
    }

    partial void OnIsKeyRevealedChanged(bool value)
    {
        OnPropertyChanged(nameof(DisplayedStreamKey));
        OnPropertyChanged(nameof(DisplayedFfmpegCommand));
    }

    private void NotifyHealthChanged()
    {
        OnPropertyChanged(nameof(Phase));
        OnPropertyChanged(nameof(PhaseHeadlineKey));
        OnPropertyChanged(nameof(ConnectionStateKey));
        OnPropertyChanged(nameof(IsSignalArriving));
        OnPropertyChanged(nameof(SignalStateKey));
        OnPropertyChanged(nameof(EffectiveVodUrl));
        OnPropertyChanged(nameof(RecordingStatusKey));
        OnPropertyChanged(nameof(HealthHintKey));
        OnPropertyChanged(nameof(IsHealthSettled));
        OnPropertyChanged(nameof(CanGoLive));
        OnPropertyChanged(nameof(CanEndStream));
        FollowCollaborators();
    }

    private void CancelInFlightHealthPoll()
    {
        Interlocked.Increment(ref _healthGeneration);
        var cts = Interlocked.Exchange(ref _activeHealthPollCts, null);
        if (cts != null)
        {
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    private void OnShellScopeChanged()
    {
        if (!DeviceProtected)
        {
            CloseDevice();
            personChose = false;
        }
        ResetState();
        OnPropertyChanged(nameof(ActiveChannel));
        OnPropertyChanged(nameof(CanManage));
        OnPropertyChanged(nameof(IsChannelOwner));
        NotifyHealthChanged();
        if (HasLivePage && CurrentScopeKey != null)
        {
            _ = LoadAsync();
        }
    }

    private bool HasLivePage => _shell.Features.IsOn(UserFeatures.Live) || _shell.Features.IsOn(UserFeatures.LivePremieres);

    private void OnFeaturesChanged()
    {
        if (!HasLivePage)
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
        Interlocked.Increment(ref _createGeneration);
        CancelInFlightHealthPoll();
        _loadedKey = null;
        _startedStreamId = null;
        _nextHealthPollAt = DateTimeOffset.MaxValue;
        ClearCopiedSecret();
        Quota = null;
        Streams = Array.Empty<StudioLiveStream>();
        NextCursor = null;
        SelectedStream = null;
        Ingest = null;
        StreamState = null;
        IsKeyRevealed = false;
        IsLoading = false;
        IsLoadingMore = false;
        IsCreating = false;
        IsLoadingIngest = false;
        IsStarting = false;
        IsEnding = false;
        IngestErrorKey = null;
        Forget(Enum.GetValues<LiveSpot>());
        Interlocked.Increment(ref _planGeneration);
        ClearPlanDrafts();
        PremiereCandidates = Array.Empty<StudioVideo>();
        IsFindingVideos = false;
        IsSchedulingPremiere = false;
        IsSavingSettings = false;
        SettingsNoticeKey = null;
        IsChangingPremiere = false;
        IsSwapping = false;
        PremiereNoticeKey = null;
        Chat.Reset();
    }

    /// <summary>Clears any copied stream credential if this session still owns that clipboard write.</summary>
    public void ClearCopiedSecret() => _ = TryClearCopiedSecret();

    /// <summary>
    /// Attempts to clear any copied stream credential if this session still owns that clipboard write.
    /// Retains the pending-clear record and returns <c>false</c> when the clipboard is temporarily locked/busy so <see cref="Tick"/> or shutdown can retry.
    /// </summary>
    public bool TryClearCopiedSecret() => TryClearCopiedSecret(out _);

    private bool TryClearCopiedSecret(out bool cleared)
    {
        cleared = false;
        var secret = _copiedSecret;
        if (secret == null)
        {
            _clearSecretAt = DateTimeOffset.MaxValue;
            return true;
        }

        var result = ClearOwnedSecretFromClipboard?.Invoke(secret) ?? ClipboardClear.NotOurs;
        if (result == ClipboardClear.Busy)
        {
            if (_clearSecretAt == DateTimeOffset.MaxValue)
            {
                _clearSecretAt = _now();
            }

            return false;
        }

        _copiedSecret = null;
        _clearSecretAt = DateTimeOffset.MaxValue;
        cleared = result == ClipboardClear.Cleared;
        return true;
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
                ? l.Format("studio.live.quota.usage", l.Decimal(usedHours), l.PluralDecimal("studio.live.quota.hours", totalHours), l.Plural("studio.live.quota.minutes", maxMinutes))
                : l.Format("studio.live.quota.usageNoMax", l.Decimal(usedHours), l.PluralDecimal("studio.live.quota.hours", totalHours));
        }

        if (q.Reason == "hours_used")
        {
            return l.Format("studio.live.quota.hoursUsed", l.Decimal(usedHours), l.PluralDecimal("studio.live.quota.hours", q.HoursMonth ?? 0));
        }

        if (q.Reason == "pending_deletion")
        {
            return l["studio.live.quota.pendingDeletion"];
        }

        return null;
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
        Forget(LiveSpot.List, LiveSpot.More, LiveSpot.Row);
        try
        {
            var listTask = _api.ListLiveStreamsAsync(channel.Id);
            var quotaTask = channel.Role == ChannelRole.Owner ? SafeQuotaAsync() : Task.FromResult<StudioLiveQuota?>(null);
            await Task.WhenAll(listTask, quotaTask);
            if (gen != _loadGeneration || CurrentScopeKey != scopeKey) return;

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
            if (gen != _loadGeneration) return;
            SettleSource();
            _ = CheckInputsAsync();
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
            if (gen == _loadGeneration) Tell(LiveSpot.List, "studio.live.loadFailed");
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
        var scopeKey = CurrentScopeKey;
        IsLoadingMore = true;
        Forget(LiveSpot.More);
        try
        {
            var page = await _api.ListLiveStreamsAsync(channel.Id, NextCursor);
            if (gen != _loadGeneration || CurrentScopeKey != scopeKey) return;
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
            if (gen == _loadGeneration) Tell(LiveSpot.More, "studio.live.loadFailed");
        }
        finally
        {
            if (gen == _loadGeneration) IsLoadingMore = false;
        }
    }

    /// <summary>Opens a stream. Its page is the encoder's: the list under this device's form leads there too.</summary>
    public Task SelectStreamAsync(StudioLiveStream? stream)
    {
        Forget([LiveSpot.Row, .. FormSpots]);
        if (!DeviceProtected)
        {
            CloseDevice();
            personChose = true;
            deviceChosen = false;
            DeviceChanged?.Invoke();
        }
        return OpenAsync(stream);
    }

    private Task OpenAsync(StudioLiveStream? stream)
    {
        var opening = SelectStreamCoreAsync(stream, _loadGeneration);
        if (stream != null) StreamOpened?.Invoke();
        return opening;
    }

    private async Task SelectStreamCoreAsync(StudioLiveStream? stream, int loadGen, bool device = false)
    {
        var ingestGen = Interlocked.Increment(ref _ingestGeneration);
        CancelInFlightHealthPoll();
        if (SelectedStream?.Id != stream?.Id)
        {
            _startedStreamId = null;
            ClearCopiedSecret();
            Forget(StreamSpots);
        }

        SelectedStream = stream;
        IsKeyRevealed = false;
        Ingest = null;
        StreamState = null;
        IngestErrorKey = null;
        _nextHealthPollAt = DateTimeOffset.MaxValue;

        var chatTask = Chat.AttachStreamAsync(stream, null, Phase);

        if (device || stream == null || !stream.HasEncoderIngest || _shell.ActiveChannel is not { } channel)
        {
            IsLoadingIngest = false;
            await chatTask;
            return;
        }

        if (stream.IsSettled)
        {
            IsLoadingIngest = false;
            if (string.IsNullOrEmpty(stream.VodUrl) && stream.Status != StudioLiveStatus.Cancelled)
            {
                _nextHealthPollAt = _now() + DefaultHealthPollInterval;
                _ = RefreshHealthAsync();
            }

            await chatTask;
            return;
        }

        var scopeKey = CurrentScopeKey;
        IsLoadingIngest = true;
        try
        {
            var view = await _api.GetLiveIngestAsync(stream.Id, channel.Id);
            if (loadGen != _loadGeneration || ingestGen != _ingestGeneration || CurrentScopeKey != scopeKey) return;
            ApplyStreamState(stream.Id, view.State);
            Ingest = Phase == StudioGoLivePhase.Ended ? null : view.Ingest;
            ScheduleNextHealthPoll(view.State?.PollAfterMs);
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
            if (loadGen == _loadGeneration && ingestGen == _ingestGeneration && CurrentScopeKey == scopeKey)
            {
                Ingest = null;
            }
        }
        catch (StudioApiException ex) when (ex.Status == 403)
        {
            if (loadGen == _loadGeneration && ingestGen == _ingestGeneration && CurrentScopeKey == scopeKey)
            {
                IngestErrorKey = "studio.live.ingestNotOwner";
                ScheduleNextHealthPoll(null);
                _ = RefreshHealthAsync();
            }
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            Logger.Warn("live ingest did not load", ex);
            if (loadGen == _loadGeneration && ingestGen == _ingestGeneration && CurrentScopeKey == scopeKey)
            {
                IngestErrorKey = "studio.live.ingestFailed";
            }
        }
        finally
        {
            if (ingestGen == _ingestGeneration) IsLoadingIngest = false;
        }

        await chatTask;
    }

    /// <summary>Called on the UI timer tick; expires copied secrets and polls stream health every 5 s while active and unsettled.</summary>
    public void Tick()
    {
        if (_copiedSecret != null && _now() >= _clearSecretAt)
        {
            var from = _copiedFrom;
            _ = TryClearCopiedSecret(out var cleared);
            // Pasting it would now give nothing: say why, by the key it was copied from
            if (cleared && Ingest != null) Tell(from, "studio.live.copyCleared", error: false);
        }

        DeviceTick();
        Files?.Tick();
        Chat.Tick();
        if (!IsPageActive || _activeHealthPollCts != null || IsLoading || IsLoadingIngest || IsStarting || IsEnding) return;
        if (SelectedStream is not { HasEncoderIngest: true } || IsHealthSettled) return;
        if (_now() < _nextHealthPollAt) return;
        _ = RefreshHealthAsync();
    }

    /// <summary>Polls <c>GET /api/live-streams/:id/state</c> once for the selected stream.</summary>
    public async Task RefreshHealthAsync()
    {
        if (_activeHealthPollCts != null || SelectedStream is not { HasEncoderIngest: true } stream || _shell.ActiveChannel is not { } channel) return;
        var loadGen = _loadGeneration;
        var ingestGen = _ingestGeneration;
        var healthGen = _healthGeneration;
        var scopeKey = CurrentScopeKey;
        using var cts = new CancellationTokenSource();
        _activeHealthPollCts = cts;
        try
        {
            var state = await _api.GetLiveStateAsync(stream.Id, channel.Id, cts.Token);
            if (cts.IsCancellationRequested
                || healthGen != _healthGeneration
                || loadGen != _loadGeneration
                || ingestGen != _ingestGeneration
                || CurrentScopeKey != scopeKey
                || SelectedStream?.Id != stream.Id)
            {
                return;
            }

            ApplyStreamState(stream.Id, state);
            if (Phase == StudioGoLivePhase.Ended)
            {
                Ingest = null;
                IsKeyRevealed = false;
                ClearCopiedSecret();
            }

            ScheduleNextHealthPoll(state.PollAfterMs);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
        }
        catch (AuthRequiredException)
        {
            if (!cts.IsCancellationRequested && loadGen == _loadGeneration && CurrentScopeKey == scopeKey)
            {
                _shell.ReportAuthRequired();
            }
        }
        catch (StudioApiException ex) when (IsLiveFeatureHidden(ex))
        {
            if (!cts.IsCancellationRequested && loadGen == _loadGeneration && CurrentScopeKey == scopeKey)
            {
                ResetState();
                _ = _shell.RefreshFeaturesAsync(force: true);
            }
        }
        catch (StudioApiException ex) when (ex.Status == 404)
        {
            if (!cts.IsCancellationRequested
                && healthGen == _healthGeneration
                && loadGen == _loadGeneration
                && CurrentScopeKey == scopeKey
                && SelectedStream?.Id == stream.Id)
            {
                if (ReferenceEquals(_activeHealthPollCts, cts)) _activeHealthPollCts = null;
                _nextHealthPollAt = DateTimeOffset.MaxValue;
                var remaining = Streams.Where(s => s.Id != stream.Id).ToList();
                Streams = remaining;
                var next = remaining.FirstOrDefault(s => s.HasEncoderIngest && !s.IsSettled) ?? remaining.FirstOrDefault();
                await SelectStreamCoreAsync(next, loadGen);
            }
        }
        catch (RateLimitedException rate)
        {
            if (!cts.IsCancellationRequested && healthGen == _healthGeneration && loadGen == _loadGeneration && ingestGen == _ingestGeneration)
            {
                var delay = rate.RetryAfter > DefaultHealthPollInterval ? rate.RetryAfter : DefaultHealthPollInterval;
                _nextHealthPollAt = _now() + delay;
            }
        }
        catch (StudioApiException ex)
        {
            Logger.Debug($"live state poll failed: {ex.Status}");
            if (!cts.IsCancellationRequested && healthGen == _healthGeneration && loadGen == _loadGeneration && ingestGen == _ingestGeneration)
            {
                _nextHealthPollAt = _now() + ErrorHealthPollInterval;
            }
        }
        finally
        {
            if (ReferenceEquals(_activeHealthPollCts, cts)) _activeHealthPollCts = null;
        }
    }

    public async Task GoLiveAsync()
    {
        if (!CanGoLive || SelectedStream is not { } stream || _shell.ActiveChannel is not { } channel) return;
        var loadGen = _loadGeneration;
        var ingestGen = _ingestGeneration;
        var scopeKey = CurrentScopeKey;
        CancelInFlightHealthPoll();
        IsStarting = true;
        Forget(LiveSpot.Control);
        try
        {
            var view = await _api.StartLiveStreamAsync(stream.Id, channel.Id);
            if (loadGen != _loadGeneration || ingestGen != _ingestGeneration || CurrentScopeKey != scopeKey || SelectedStream?.Id != stream.Id) return;
            CancelInFlightHealthPoll();
            _startedStreamId = stream.Id;
            if (view.Ingest != null)
            {
                if (Ingest?.StreamKey != view.Ingest.StreamKey)
                {
                    IsKeyRevealed = false;
                    ClearCopiedSecret();
                }

                Ingest = view.Ingest;
            }

            ApplyStreamState(stream.Id, view.State);
            if (view.State == null)
            {
                IsStarting = false;
                await RefreshHealthAsync();
            }
            else
            {
                ScheduleNextHealthPoll(view.State.PollAfterMs);
            }

            Logger.Info("live stream started");
        }
        catch (AuthRequiredException)
        {
            if (loadGen == _loadGeneration && CurrentScopeKey == scopeKey) _shell.ReportAuthRequired();
        }
        catch (StudioApiException ex) when (IsLiveFeatureHidden(ex))
        {
            if (loadGen == _loadGeneration && CurrentScopeKey == scopeKey)
            {
                ResetState();
                _ = _shell.RefreshFeaturesAsync(force: true);
            }
        }
        catch (StudioApiException ex)
        {
            Logger.Warn("go live failed", ex);
            if (loadGen == _loadGeneration && CurrentScopeKey == scopeKey)
            {
                Tell(LiveSpot.Control, MapLiveError(ex));
                ScheduleNextHealthPoll(null);
            }
        }
        catch (RateLimitedException)
        {
            if (loadGen == _loadGeneration && CurrentScopeKey == scopeKey)
            {
                Tell(LiveSpot.Control, "studio.live.error.generic");
                ScheduleNextHealthPoll(null);
            }
        }
        finally
        {
            if (loadGen == _loadGeneration) IsStarting = false;
        }
    }

    public async Task EndStreamAsync()
    {
        if (!CanEndStream || SelectedStream is not { } stream || _shell.ActiveChannel is not { } channel) return;
        var loadGen = _loadGeneration;
        var ingestGen = _ingestGeneration;
        var scopeKey = CurrentScopeKey;
        if (!await Confirm("studio.live.endConfirm", Array.Empty<object>())) return;
        if (loadGen != _loadGeneration || ingestGen != _ingestGeneration || CurrentScopeKey != scopeKey || SelectedStream?.Id != stream.Id || !CanEndStream) return;

        CancelInFlightHealthPoll();
        IsEnding = true;
        Forget(LiveSpot.Control);
        try
        {
            var state = await _api.EndLiveStreamAsync(stream.Id, channel.Id);
            if (loadGen != _loadGeneration || ingestGen != _ingestGeneration || CurrentScopeKey != scopeKey || SelectedStream?.Id != stream.Id) return;
            CancelInFlightHealthPoll();
            _startedStreamId = null;
            Ingest = null;
            IsKeyRevealed = false;
            ClearCopiedSecret();
            ApplyStreamState(stream.Id, state);
            if (channel.Role == ChannelRole.Owner)
            {
                var quota = await SafeQuotaAsync();
                if (loadGen != _loadGeneration || ingestGen != _ingestGeneration || CurrentScopeKey != scopeKey || SelectedStream?.Id != stream.Id) return;
                if (quota != null) Quota = quota;
            }

            ScheduleNextHealthPoll(state.PollAfterMs);
            Logger.Info("live stream ended");
        }
        catch (AuthRequiredException)
        {
            if (loadGen == _loadGeneration && CurrentScopeKey == scopeKey) _shell.ReportAuthRequired();
        }
        catch (StudioApiException ex) when (IsLiveFeatureHidden(ex))
        {
            if (loadGen == _loadGeneration && CurrentScopeKey == scopeKey)
            {
                ResetState();
                _ = _shell.RefreshFeaturesAsync(force: true);
            }
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            Logger.Warn("end live stream failed", ex);
            if (loadGen == _loadGeneration && CurrentScopeKey == scopeKey)
            {
                Tell(LiveSpot.Control, ex is StudioApiException apiEx ? MapLiveError(apiEx) : "studio.live.error.generic");
                ScheduleNextHealthPoll(null);
            }
        }
        finally
        {
            if (loadGen == _loadGeneration && CurrentScopeKey == scopeKey) IsEnding = false;
        }
    }

    private void ApplyStreamState(string streamId, StudioLiveState? state)
    {
        StreamState = state;
        if (state == null) return;

        var listChanged = false;
        var updated = new List<StudioLiveStream>(Streams.Count);
        StudioLiveStream? updatedSelected = SelectedStream;
        foreach (var item in Streams)
        {
            if (item.Id == streamId && (item.Status != state.Status || (!string.IsNullOrEmpty(state.VodUrl) && item.VodUrl != state.VodUrl) || (state.StartedAt != null && item.ActualStartTime != state.StartedAt)))
            {
                var copy = CloneWithState(item, state);
                updated.Add(copy);
                if (SelectedStream?.Id == streamId) updatedSelected = copy;
                listChanged = true;
            }
            else
            {
                updated.Add(item);
            }
        }

        if (listChanged)
        {
            Streams = updated;
            SelectedStream = updatedSelected;
        }

        NotifyHealthChanged();
        Chat.UpdateRuntimeState(SelectedStream, StreamState, Phase);
    }

    private static StudioLiveStream CloneWithState(StudioLiveStream source, StudioLiveState state) => new()
    {
        Id = source.Id,
        ChannelId = source.ChannelId,
        Title = source.Title,
        Description = source.Description,
        Status = state.Status,
        Kind = source.Kind,
        IsPrivate = source.IsPrivate,
        DateCreated = source.DateCreated,
        ScheduledStartTime = source.ScheduledStartTime,
        ActualStartTime = state.StartedAt ?? source.ActualStartTime,
        ActualEndTime = state.EndedAt ?? source.ActualEndTime,
        PlaybackUrl = state.PlaybackUrl ?? source.PlaybackUrl,
        VodUrl = state.VodUrl ?? source.VodUrl,
        AllowChat = source.AllowChat,
        ChatReplay = source.ChatReplay,
        SlowModeSeconds = source.SlowModeSeconds,
        SubscribersOnly = source.SubscribersOnly,
        AiHold = source.AiHold,
        EventType = source.EventType,
        PremiereVideoId = source.PremiereVideoId,
        ReminderCount = source.ReminderCount,
    };

    private void ScheduleNextHealthPoll(int? pollAfterMs)
    {
        if (IsHealthSettled || SelectedStream is not { HasEncoderIngest: true })
        {
            _nextHealthPollAt = DateTimeOffset.MaxValue;
            return;
        }

        var interval = pollAfterMs is int ms && ms >= 1000
            ? TimeSpan.FromMilliseconds(ms)
            : DefaultHealthPollInterval;
        _nextHealthPollAt = _now() + interval;
    }

    public Task CreateStreamAsync() => CreateStreamAsync(false);

    private async Task CreateStreamAsync(bool device)
    {
        if (!CanManage || IsCreating || _shell.ActiveChannel is not { } channel) return;
        Forget(LiveSpot.Title, LiveSpot.Start, LiveSpot.Create, LiveSpot.Row);
        var title = (DraftTitle ?? "").Trim();
        if (title.Length == 0)
        {
            Tell(LiveSpot.Title, "studio.live.titleRequired");
            return;
        }

        if (VideoTitle.IsTooLong(title))
        {
            Tell(LiveSpot.Title, VideoTitleText.TooLongKey);
            return;
        }

        var (start, startProblem) = Offers.Schedule ? ReadDraftStart(required: false) : (null, null);
        if (startProblem != null)
        {
            Tell(LiveSpot.Start, startProblem);
            return;
        }

        if (!TagField.Commit())
        {
            Tell(LiveSpot.Tags, TagField.ProblemKey!);
            return;
        }

        var scopeKey = CurrentScopeKey;
        var createGen = Interlocked.Increment(ref _createGeneration);
        IsCreating = true;
        try
        {
            var (eventType, chat) = DraftOptions();
            var created = await _api.CreateLiveStreamAsync(new StudioLiveCreateRequest
            {
                Title = title,
                Description = (DraftDescription ?? "").Trim(),
                IsPrivate = DraftIsPrivate,
                Tags = TagField.Tags,
                ScheduledStartTime = start,
                EventType = eventType,
                Chat = chat,
            }, channel.Id);
            if (createGen != _createGeneration || CurrentScopeKey != scopeKey) return;

            if (!device)
            {
                DraftTitle = "";
                DraftDescription = "";
                DraftIsPrivate = false;
                ClearPlanDrafts();
            }
            Streams = new[] { created }.Concat(Streams.Where(s => s.Id != created.Id)).ToList();
            if (device)
            {
                await SelectStreamCoreAsync(created, _loadGeneration, device);
                return;
            }

            await OpenAsync(created);
            if (createGen == _createGeneration && CurrentScopeKey == scopeKey && channel.Role == ChannelRole.Owner)
            {
                var quota = await SafeQuotaAsync();
                if (createGen == _createGeneration && CurrentScopeKey == scopeKey && quota != null)
                {
                    Quota = quota;
                }
            }

            Logger.Info("live stream created");
        }
        catch (AuthRequiredException)
        {
            if (createGen == _createGeneration && CurrentScopeKey == scopeKey) _shell.ReportAuthRequired();
        }
        catch (StudioApiException ex) when (!device && IsLiveFeatureHidden(ex))
        {
            if (createGen == _createGeneration && CurrentScopeKey == scopeKey)
            {
                ResetState();
                _ = _shell.RefreshFeaturesAsync(force: true);
            }
        }
        catch (StudioApiException ex)
        {
            Logger.Warn("live stream not created", ex);
            if (createGen != _createGeneration || CurrentScopeKey != scopeKey) return;
            var problem = device ? DeviceApiError(ex.Code) : MapLiveError(ex);
            Tell(SpotOf(problem, LiveSpot.Title, LiveSpot.Create), problem);
        }
        catch (RateLimitedException)
        {
            if (createGen == _createGeneration && CurrentScopeKey == scopeKey) Tell(LiveSpot.Create, "studio.live.error.generic");
        }
        finally
        {
            if (createGen == _createGeneration) IsCreating = false;
        }
    }

    public async Task DeleteStreamAsync(StudioLiveStream stream)
    {
        if (stream == null || !CanManage || _shell.ActiveChannel is not { } channel) return;
        var gen = _loadGeneration;
        var scopeKey = CurrentScopeKey;
        if (!await Confirm("studio.live.deleteConfirm", new object[] { VideoTitle.Short(stream.Title) })) return;
        if (gen != _loadGeneration || CurrentScopeKey != scopeKey || !CanManage || _shell.ActiveChannel?.Id != channel.Id) return;

        if (SelectedStream?.Id == stream.Id) CancelInFlightHealthPoll();
        Forget(LiveSpot.Row);
        // Where its row is, so what is said about it stands there also when the row is gone
        var index = Math.Max(0, Streams.ToList().FindIndex(s => s.Id == stream.Id));
        try
        {
            await _api.DeleteLiveStreamAsync(stream.Id, channel.Id);
            if (gen != _loadGeneration || CurrentScopeKey != scopeKey) return;

            var remaining = Streams.Where(s => s.Id != stream.Id).ToList();
            Streams = remaining;
            Tell(LiveSpot.Row, new("studio.live.deleted", false, [], stream.Id, index));
            if (SelectedStream?.Id == stream.Id)
            {
                ClearCopiedSecret();
                var next = remaining.FirstOrDefault(s => s.HasEncoderIngest && !s.IsSettled) ?? remaining.FirstOrDefault();
                await SelectStreamCoreAsync(next, gen);
            }

            if (gen == _loadGeneration && CurrentScopeKey == scopeKey && channel.Role == ChannelRole.Owner)
            {
                var quota = await SafeQuotaAsync();
                if (gen == _loadGeneration && CurrentScopeKey == scopeKey && quota != null)
                {
                    Quota = quota;
                }
            }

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
            if (gen == _loadGeneration) Tell(LiveSpot.Row, new(ex is StudioApiException apiEx ? MapLiveError(apiEx) : "studio.live.error.generic", true, [], stream.Id, index));
        }
    }

    public void ToggleRevealKey()
    {
        if (Ingest != null) IsKeyRevealed = !IsKeyRevealed;
    }

    /// <summary>Copies the server's address. False when the clipboard refused (another app holds it): nothing was copied.</summary>
    public bool CopyServerUrl()
    {
        if (Ingest is not { Url.Length: > 0 } ingest || CopyToClipboard?.Invoke(ingest.Url) != true) return false;
        // It took the place of a copied key
        _copiedSecret = null;
        _clearSecretAt = DateTimeOffset.MaxValue;
        return true;
    }

    public bool CopyStreamKey() => Ingest is { StreamKey.Length: > 0 } ingest && CopySecret(ingest.StreamKey, LiveSpot.StreamKey);

    public bool CopyFfmpegCommand() => Ingest is { FfmpegExample.Length: > 0 } && CopySecret(FfmpegCommand, LiveSpot.Ffmpeg);

    private bool CopySecret(string secret, LiveSpot spot)
    {
        Forget(LiveSpot.StreamKey, LiveSpot.Ffmpeg);
        if ((CopySecretToClipboard ?? CopyToClipboard)?.Invoke(secret) != true) return false;
        _copiedSecret = secret;
        _copiedFrom = spot;
        _clearSecretAt = _now() + SecretClipboardLifetime;
        return true;
    }

    private bool IsSameExportTarget(int loadGen, int ingestGen, string? scopeKey, string? streamId, StudioLiveIngest ingest) =>
        loadGen == _loadGeneration
        && ingestGen == _ingestGeneration
        && CurrentScopeKey == scopeKey
        && SelectedStream is { IsSettled: false } current
        && current.Id == streamId
        && Phase != StudioGoLivePhase.Ended
        && ReferenceEquals(Ingest, ingest);

    /// <summary>
    /// Writes a new OBS profile for the open stream: into OBS's own folder when OBS is here, else, or when
    /// <paramref name="elsewhere"/>, into the folder the person chooses. Says what to do in OBS next.
    /// </summary>
    public async Task ExportToObsAsync(bool elsewhere = false)
    {
        if (Ingest is not { } ingest || SelectedStream is not { IsSettled: false } stream || Phase == StudioGoLivePhase.Ended) return;
        var loadGen = _loadGeneration;
        var ingestGen = _ingestGeneration;
        var scopeKey = CurrentScopeKey;
        var channelName = ActiveChannel?.Name;

        LiveMessage? refused = null;
        var folder = elsewhere ? null : DetectObsProfilesDir();
        var inObs = !string.IsNullOrEmpty(folder);
        if (!inObs)
        {
            folder = await FileSave.PickAsync(PickObsFolder, m => refused = m);
            if (folder == null && refused == null) return;
        }

        if (!IsSameExportTarget(loadGen, ingestGen, scopeKey, stream.Id, ingest)) return;
        Forget(LiveSpot.ObsExport);
        if (refused != null)
        {
            Tell(LiveSpot.ObsExport, refused);
            return;
        }

        try
        {
            var made = ObsProfileExport.WriteProfile(folder!, ingest, channelName, stream.Title);
            Tell(LiveSpot.ObsExport, ExportedMessage(made, inObs, ingest.Protocol));
            Logger.Info("exported OBS profile");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Logger.Warn("OBS profile export failed", ex);
            Tell(LiveSpot.ObsExport, WriteProblem(ex, folder!));
        }
    }

    /// <summary>What was made, and what to do next in OBS and here.</summary>
    private static LiveMessage ExportedMessage(ObsExported made, bool inObs, StudioLiveProtocol protocol)
    {
        List<LiveMessage> steps =
        [
            inObs ? Step("studio.live.obs.stepProfile", made.ProfileName) : Step("studio.live.obs.stepImport", Localizer.IsolatePath(made.DirectoryPath)),
            Step("studio.live.obs.stepGoLive"),
            Step(protocol == StudioLiveProtocol.HttpsHls ? "studio.live.obs.stepRecord" : "studio.live.obs.stepStream"),
        ];
        if (!made.IsPrivate) steps.Insert(0, Step("studio.live.obs.notPrivate"));
        return Step("studio.live.obs.exported", made.ProfileName) with { Then = steps };

        static LiveMessage Step(string key, params object[] args) => new(key, false, args);
    }

    /// <summary>The export's folder refused: the page offers another one there.</summary>
    public bool CanChooseAnotherFolder => Message(LiveSpot.ObsExport) is { IsError: true, Key: not "studio.live.obs.failed" };

    /// <summary>Which folder could not be written, and what to do.</summary>
    private static LiveMessage WriteProblem(Exception ex, string folder) =>
        ex is ArgumentException ? new("studio.live.obs.failed", true, []) : FileSave.Problem(ex, folder);

    /// <summary>Saves OBS's stream settings as a file, for a server they can reach. The picker asked before it chose a file that exists.</summary>
    public async Task SaveObsServiceFileAsync()
    {
        if (!TakesServerAndKey || Ingest is not { } ingest || SelectedStream is not { IsSettled: false } stream || Phase == StudioGoLivePhase.Ended) return;
        var loadGen = _loadGeneration;
        var ingestGen = _ingestGeneration;
        var scopeKey = CurrentScopeKey;

        LiveMessage? refused = null;
        var path = await FileSave.PickAsync(() => PickObsServiceSavePath("service.json"), m => refused = m);
        if (path == null && refused == null) return;
        if (!IsSameExportTarget(loadGen, ingestGen, scopeKey, stream.Id, ingest)) return;
        Forget(LiveSpot.ObsService);
        if (refused != null)
        {
            Tell(LiveSpot.ObsService, refused);
            return;
        }

        try
        {
            var isPrivate = ObsProfileExport.WriteServiceFile(path!, ingest, overwrite: true);
            Tell(LiveSpot.ObsService, new("studio.live.obs.savedService", false, [Localizer.IsolatePath(path!)])
            {
                Then = isPrivate ? [] : [new("studio.live.obs.notPrivate", false, [])],
            });
            Logger.Info("saved OBS service file");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Logger.Warn("OBS service file save failed", ex);
            Tell(LiveSpot.ObsService, WriteProblem(ex, Path.GetDirectoryName(path) ?? path!));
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
        if (VideoTitleText.IsTooLong(ex)) return VideoTitleText.TooLongKey;
        if (ex.Code != null && KnownErrorCodes.Contains(ex.Code))
        {
            return "studio.live.error." + ex.Code;
        }

        if (ex.Status == 403) return "studio.live.readOnly";
        return "studio.live.error.generic";
    }
}
