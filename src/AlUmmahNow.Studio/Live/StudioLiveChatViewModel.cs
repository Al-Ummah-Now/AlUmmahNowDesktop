using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Shell;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.Live;

public enum StudioLiveChatLoadStatus
{
    Idle,
    Loading,
    Ready,
    Failed,
    Closed,
}

/// <summary>
/// Studio Live control room chat &amp; moderation (E19 19.7, Slice 3): live message polling, composer with 500-codepoint
/// limit and slow-mode countdown, pin/unpin, remove with undo (<c>restore</c>), silent per-channel author block
/// (<c>block_author</c>), held-for-review moderation queue, and live chat settings.
/// </summary>
public sealed partial class StudioLiveChatViewModel : ObservableObject
{
    public static readonly TimeSpan LivePollInterval = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan SoonPollInterval = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan MaxErrorPollInterval = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan HeldPollInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan FreshPostWindow = TimeSpan.FromSeconds(5);
    private const int DefaultKeepLimit = 500;
    private const int MaxOlderHistoryCount = 200;
    private const int CounterThreshold = 100;

    private static readonly Logger Logger = Log.For("live-chat");
    private static readonly HashSet<string> KnownComposerCodes = new(StringComparer.Ordinal)
    {
        "live_chat_empty",
        "live_chat_too_long",
        "live_chat_link",
        "live_chat_blocked_word",
        "live_chat_subscribers_only",
        "live_chat_duplicate",
        "live_chat_slow_mode",
        "rate_limited",
    };

    private readonly StudioShellViewModel _shell;
    private readonly IStudioLiveApi _api;
    private readonly Func<DateTimeOffset> _now;
    private readonly Dictionary<string, DateTimeOffset> _postedAt = new(StringComparer.Ordinal);
    private int _generation;
    private int _chatSessionGeneration;
    private int _chatReadGeneration;
    private int _olderLoadedCount;
    private int _consecutiveFailures;
    private CancellationTokenSource? _activeChatPollCts;
    private CancellationTokenSource? _activeOlderLoadCts;
    private CancellationTokenSource? _activeHeldPollCts;
    private DateTimeOffset _nextChatPollAt = DateTimeOffset.MaxValue;
    private DateTimeOffset _nextHeldPollAt = DateTimeOffset.MaxValue;
    private DateTimeOffset _heldRateLimitedUntil = DateTimeOffset.MinValue;
    private DateTimeOffset _waitUntil = DateTimeOffset.MinValue;
    private StudioLiveStream? _stream;
    private StudioLiveState? _state;
    private StudioGoLivePhase _phase = StudioGoLivePhase.Ready;

    [ObservableProperty] private StudioLiveChatLoadStatus _status = StudioLiveChatLoadStatus.Idle;
    [ObservableProperty] private IReadOnlyList<StudioLiveChatMessage> _messages = Array.Empty<StudioLiveChatMessage>();
    [ObservableProperty] private StudioLiveChatMessage? _pinnedMessage;
    [ObservableProperty] private IReadOnlyList<StudioLiveChatMessage> _heldMessages = Array.Empty<StudioLiveChatMessage>();
    [ObservableProperty] private bool _hasMore;
    [ObservableProperty] private bool _isLoadingOlder;
    [ObservableProperty] private string _draftMessage = "";
    [ObservableProperty] private bool _isSending;
    [ObservableProperty] private int _waitSecondsRemaining;
    [ObservableProperty] private string? _composerErrorKey;
    [ObservableProperty] private string? _chatNoticeKey;
    [ObservableProperty] private bool _chatNoticeIsError;
    [ObservableProperty] private StudioLiveChatMessage? _undoMessage;
    [ObservableProperty] private StudioLiveChatSettings _savedSettings = new();
    [ObservableProperty] private StudioLiveChatSettings _editedSettings = new();
    [ObservableProperty] private bool _isSavingSettings;
    [ObservableProperty] private string? _settingsNoticeKey;
    [ObservableProperty] private bool _settingsNoticeIsError;
    [ObservableProperty] private bool _isPageActive = true;

    public StudioLiveChatViewModel(StudioShellViewModel shell, IStudioLiveApi api, Func<DateTimeOffset>? now = null)
    {
        _shell = shell;
        _api = api;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _shell.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(StudioShellViewModel.Features))
            {
                OnPropertyChanged(nameof(IsVisible));
                if (!IsVisible) ClearAll();
                else if (_stream != null && Status == StudioLiveChatLoadStatus.Idle) _ = ReloadAsync();
            }
        };
    }

    public Func<string, object[], Task<bool>> Confirm { get; set; } = (_, _) => Task.FromResult(false);

    /// <summary>Hidden-when-off: shown only when <c>liveChat</c> is enabled and a stream is selected.</summary>
    public bool IsVisible => _shell.Features.IsOn(UserFeatures.LiveChat) && _stream != null;

    public string? CurrentUserId => _shell.ActiveAccount?.UserId;

    private string? ChannelId => _shell.ActiveChannel?.Id;

    private bool IsSettled => _stream?.IsSettled == true || _phase == StudioGoLivePhase.Ended;

    private int KeepLimit => DefaultKeepLimit + _olderLoadedCount;

    public bool CanModerate =>
        _state?.CanModerate == true
        || _shell.ActiveChannel?.Can("live.manage") == true
        || _shell.ActiveChannel?.Can("live.moderate") == true
        || _shell.ActiveChannel?.Can("comment.moderate") == true;

    public bool CanManageSettings =>
        _shell.ActiveChannel?.Can("live.manage") == true
        || _shell.ActiveChannel?.Can("live.moderate") == true;

    public bool CanPost
    {
        get
        {
            if (!IsVisible || IsSettled || Status == StudioLiveChatLoadStatus.Closed || !SavedSettings.AllowChat) return false;
            if (_state != null) return _state.Chat.CanPost || (CanModerate && SavedSettings.AllowChat);
            return true;
        }
    }

    public int RemainingCharacters => StudioLiveChatMessage.MaxLength - CodePointLength(DraftMessage);

    public bool ShowCharacterCounter => RemainingCharacters <= CounterThreshold;

    public bool CanSend =>
        CanPost
        && !IsSending
        && WaitSecondsRemaining == 0
        && !string.IsNullOrWhiteSpace(DraftMessage)
        && RemainingCharacters >= 0;

    public int EffectiveSlowModeSeconds => _state?.Chat.SlowModeSeconds ?? SavedSettings.SlowModeSeconds;

    public bool SettingsDirty =>
        EditedSettings.AllowChat != SavedSettings.AllowChat
        || EditedSettings.ChatReplay != SavedSettings.ChatReplay
        || EditedSettings.SlowModeSeconds != SavedSettings.SlowModeSeconds
        || EditedSettings.SubscribersOnly != SavedSettings.SubscribersOnly
        || !string.Equals(EditedSettings.AiHold, SavedSettings.AiHold, StringComparison.Ordinal);

    public bool IsOwnMessage(StudioLiveChatMessage message) =>
        CurrentUserId != null && string.Equals(message.UserId, CurrentUserId, StringComparison.Ordinal);

    private bool BelongsToActiveStream(StudioLiveChatMessage message) =>
        _stream != null
        && (string.IsNullOrEmpty(message.StreamId) || string.Equals(message.StreamId, _stream.Id, StringComparison.Ordinal));

    public bool CanPin(StudioLiveChatMessage message) =>
        message != null && BelongsToActiveStream(message) && Status != StudioLiveChatLoadStatus.Closed && CanModerate && !IsSettled;

    public bool CanRemove(StudioLiveChatMessage message) =>
        message != null && BelongsToActiveStream(message) && Status != StudioLiveChatLoadStatus.Closed && (CanModerate || IsOwnMessage(message)) && !IsSettled;

    /// <summary>Authors on the channel's team and the caller themselves are never blockable (server + web rule).</summary>
    public bool CanBlockAuthor(StudioLiveChatMessage message) =>
        message != null
        && BelongsToActiveStream(message)
        && Status != StudioLiveChatLoadStatus.Closed
        && CanModerate
        && !IsSettled
        && !IsOwnMessage(message)
        && !message.IsTeamAuthor
        && _shell.ActiveChannel != null;

    partial void OnDraftMessageChanged(string value)
    {
        if (ComposerErrorKey != null) ComposerErrorKey = null;
        OnPropertyChanged(nameof(RemainingCharacters));
        OnPropertyChanged(nameof(ShowCharacterCounter));
        OnPropertyChanged(nameof(CanSend));
    }

    partial void OnIsSendingChanged(bool value) => OnPropertyChanged(nameof(CanSend));

    partial void OnWaitSecondsRemainingChanged(int value) => OnPropertyChanged(nameof(CanSend));

    partial void OnStatusChanged(StudioLiveChatLoadStatus value)
    {
        OnPropertyChanged(nameof(CanPost));
        OnPropertyChanged(nameof(CanSend));
    }

    internal async Task AttachStreamAsync(StudioLiveStream? stream, StudioLiveState? state, StudioGoLivePhase phase)
    {
        ClearAll();
        _stream = stream;
        _state = state;
        _phase = phase;
        if (stream != null)
        {
            SavedSettings = StudioLiveChatSettings.FromStream(stream);
            EditedSettings = SavedSettings.Clone();
        }

        NotifyPermissions();
        if (!IsVisible) return;
        await ReloadAsync();
    }

    internal void UpdateRuntimeState(StudioLiveStream? stream, StudioLiveState? state, StudioGoLivePhase phase)
    {
        var wasModerator = CanModerate;
        if (stream != null && _stream?.Id == stream.Id) _stream = stream;
        _state = state;
        _phase = phase;
        NotifyPermissions();
        if (IsSettled)
        {
            CancelHeldPoll();
            HeldMessages = Array.Empty<StudioLiveChatMessage>();
            _nextChatPollAt = DateTimeOffset.MaxValue;
            _nextHeldPollAt = DateTimeOffset.MaxValue;
        }
        else if (!wasModerator && CanModerate && IsVisible && _stream != null && _activeHeldPollCts == null)
        {
            _ = RefreshHeldAsync();
        }
    }

    internal void Reset() => ClearAll();

    /// <summary>
    /// A chat or held-messages read is on its way. Its answer sets the next poll and any Retry-After deadline from the
    /// clock at the time it lands, so tests wait for this before they move the clock.
    /// </summary>
    internal bool IsPolling => _activeChatPollCts != null || _activeHeldPollCts != null;

    public async Task ReloadAsync()
    {
        if (!IsVisible || _stream == null) return;
        if (!SavedSettings.AllowChat && !IsSettled)
        {
            CloseChat();
            return;
        }

        Status = StudioLiveChatLoadStatus.Loading;
        var chatTask = RefreshChatAsync();
        var heldTask = CanModerate && !IsSettled ? RefreshHeldAsync() : Task.CompletedTask;
        await Task.WhenAll(chatTask, heldTask);
    }

    public void Tick()
    {
        UpdateWaitCountdown();
        if (!IsVisible || !IsPageActive || IsSettled || Status == StudioLiveChatLoadStatus.Closed || !SavedSettings.AllowChat) return;

        var now = _now();
        if (_activeChatPollCts == null && now >= _nextChatPollAt) _ = RefreshChatAsync();
        if (CanModerate && _activeHeldPollCts == null && now >= _nextHeldPollAt && now >= _heldRateLimitedUntil) _ = RefreshHeldAsync();
    }

    private bool IsSameChatSession(int gen, int sessionGen, string streamId, string? channelId) =>
        gen == _generation
        && sessionGen == _chatSessionGeneration
        && Status != StudioLiveChatLoadStatus.Closed
        && _stream?.Id == streamId
        && ChannelId == channelId;

    private bool IsChatReadStillApplicable(CancellationTokenSource cts, int gen, int sessionGen, int readGen, string streamId, string? channelId) =>
        !cts.IsCancellationRequested
        && gen == _generation
        && sessionGen == _chatSessionGeneration
        && readGen == _chatReadGeneration
        && _stream?.Id == streamId
        && ChannelId == channelId
        && IsVisible
        && Status != StudioLiveChatLoadStatus.Closed
        && (SavedSettings.AllowChat || IsSettled);

    private bool CanScheduleChatPoll =>
        IsVisible
        && _stream != null
        && !IsSettled
        && Status != StudioLiveChatLoadStatus.Closed
        && SavedSettings.AllowChat;

    public async Task RefreshChatAsync()
    {
        if (!IsVisible || Status == StudioLiveChatLoadStatus.Closed || (!SavedSettings.AllowChat && !IsSettled) || _activeChatPollCts != null || _stream is not { } stream)
        {
            return;
        }

        var gen = _generation;
        var sessionGen = _chatSessionGeneration;
        var readGen = _chatReadGeneration;
        var channelId = ChannelId;
        using var cts = new CancellationTokenSource();
        _activeChatPollCts = cts;
        try
        {
            var page = await _api.GetLiveChatAsync(stream.Id, limit: 50, channelId: channelId, cancellationToken: cts.Token);
            if (!IsChatReadStillApplicable(cts, gen, sessionGen, readGen, stream.Id, channelId)) return;

            var verifiedOlder = Array.Empty<StudioLiveChatMessage>();
            var hasMore = page.HasMore;
            if (_olderLoadedCount > 0)
            {
                if (!page.HasMore || page.Messages.Count == 0)
                {
                    _olderLoadedCount = 0;
                    hasMore = false;
                }
                else
                {
                    var reconciled = await ReconcileOlderPagesAsync(stream.Id, page.Messages[0].Id, _olderLoadedCount, channelId, cts.Token);
                    if (!IsChatReadStillApplicable(cts, gen, sessionGen, readGen, stream.Id, channelId)) return;

                    if (reconciled.Discarded)
                    {
                        _olderLoadedCount = 0;
                        hasMore = page.HasMore;
                    }
                    else
                    {
                        verifiedOlder = reconciled.Messages;
                        _olderLoadedCount = verifiedOlder.Length;
                        hasMore = reconciled.HasMore;
                    }
                }
            }

            Messages = MergeLatest(
                Messages,
                verifiedOlder,
                page.Messages,
                id => _postedAt.TryGetValue(id, out var at) && _now() - at < FreshPostWindow,
                KeepLimit);
            PinnedMessage = page.Pinned;
            HasMore = hasMore;
            Status = StudioLiveChatLoadStatus.Ready;
            _consecutiveFailures = 0;
            ScheduleNextChatPoll(page.PollAfterMs);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
        }
        catch (AuthRequiredException)
        {
            if (!cts.IsCancellationRequested && gen == _generation && ChannelId == channelId) _shell.ReportAuthRequired();
        }
        catch (StudioApiException ex) when (ex.IsFeatureOff)
        {
            if (!cts.IsCancellationRequested && gen == _generation)
            {
                ClearAll();
                _ = _shell.RefreshFeaturesAsync(force: true);
            }
        }
        catch (StudioApiException ex) when (ex.Status == 404)
        {
            if (!cts.IsCancellationRequested
                && gen == _generation
                && sessionGen == _chatSessionGeneration
                && readGen == _chatReadGeneration
                && _stream?.Id == stream.Id
                && ChannelId == channelId)
            {
                CloseChat();
            }
        }
        catch (RateLimitedException rate)
        {
            if (IsChatReadStillApplicable(cts, gen, sessionGen, readGen, stream.Id, channelId))
            {
                if (_olderLoadedCount > 0) TrimToLatestWindow();
                if (CanScheduleChatPoll)
                {
                    var floor = (_phase == StudioGoLivePhase.Live || _phase == StudioGoLivePhase.Waiting) ? LivePollInterval : SoonPollInterval;
                    var delay = rate.RetryAfter > floor ? rate.RetryAfter : floor;
                    _nextChatPollAt = _now() + delay;
                }
                else
                {
                    _nextChatPollAt = DateTimeOffset.MaxValue;
                }
            }
        }
        catch (StudioApiException ex)
        {
            Logger.Debug($"live chat poll failed: {ex.Status}");
            if (IsChatReadStillApplicable(cts, gen, sessionGen, readGen, stream.Id, channelId))
            {
                if (_olderLoadedCount > 0) TrimToLatestWindow();
                _consecutiveFailures++;
                if (Status != StudioLiveChatLoadStatus.Ready) Status = StudioLiveChatLoadStatus.Failed;
                ScheduleNextChatPoll(null);
            }
        }
        finally
        {
            if (ReferenceEquals(_activeChatPollCts, cts)) _activeChatPollCts = null;
        }
    }

    private async Task<(StudioLiveChatMessage[] Messages, bool HasMore, bool Discarded)> ReconcileOlderPagesAsync(
        string streamId,
        string anchorId,
        int targetCount,
        string? channelId,
        CancellationToken ct)
    {
        var collected = new List<StudioLiveChatMessage>();
        var remaining = Math.Min(MaxOlderHistoryCount, targetCount);
        var currentAnchor = anchorId;
        var hasMore = true;
        while (remaining > 0 && hasMore && !string.IsNullOrEmpty(currentAnchor))
        {
            var batchLimit = Math.Min(100, remaining);
            StudioLiveChatPage older;
            try
            {
                older = await _api.GetLiveChatAsync(streamId, before: currentAnchor, limit: batchLimit, channelId: channelId, cancellationToken: ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (StudioApiException ex) when (ex.Status == 404 || ex.IsFeatureOff)
            {
                throw;
            }
            catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
            {
                return (Array.Empty<StudioLiveChatMessage>(), false, true);
            }

            if (older.Resync)
            {
                return (Array.Empty<StudioLiveChatMessage>(), false, true);
            }

            if (older.Messages.Count == 0)
            {
                hasMore = false;
                break;
            }

            collected.InsertRange(0, older.Messages);
            remaining -= older.Messages.Count;
            hasMore = older.HasMore;
            currentAnchor = older.Messages[0].Id;
        }

        return (collected.ToArray(), hasMore, false);
    }

    private void TrimToLatestWindow()
    {
        _olderLoadedCount = 0;
        if (Messages.Count > 50)
        {
            Messages = Messages.Skip(Messages.Count - 50).ToList();
            HasMore = true;
        }
    }

    public async Task RefreshHeldAsync()
    {
        var now = _now();
        if (!IsVisible
            || !CanModerate
            || IsSettled
            || Status == StudioLiveChatLoadStatus.Closed
            || !SavedSettings.AllowChat
            || _activeHeldPollCts != null
            || now < _heldRateLimitedUntil
            || _stream is not { } stream)
        {
            return;
        }

        var gen = _generation;
        var sessionGen = _chatSessionGeneration;
        var channelId = ChannelId;
        using var cts = new CancellationTokenSource();
        _activeHeldPollCts = cts;
        try
        {
            var held = await _api.GetHeldLiveChatAsync(stream.Id, channelId, cts.Token);
            if (cts.IsCancellationRequested || !IsSameChatSession(gen, sessionGen, stream.Id, channelId) || !SavedSettings.AllowChat) return;
            _heldRateLimitedUntil = DateTimeOffset.MinValue;
            HeldMessages = held;
            _nextHeldPollAt = _now() + HeldPollInterval;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
        }
        catch (AuthRequiredException)
        {
            if (!cts.IsCancellationRequested && gen == _generation && ChannelId == channelId) _shell.ReportAuthRequired();
        }
        catch (StudioApiException ex) when (ex.Status is 403 or 404)
        {
            if (!cts.IsCancellationRequested && IsSameChatSession(gen, sessionGen, stream.Id, channelId))
            {
                HeldMessages = Array.Empty<StudioLiveChatMessage>();
                _nextHeldPollAt = DateTimeOffset.MaxValue;
            }
        }
        catch (RateLimitedException rate)
        {
            Logger.Debug("held chat poll rate-limited");
            if (!cts.IsCancellationRequested && IsSameChatSession(gen, sessionGen, stream.Id, channelId))
            {
                var serverWait = rate.RetryAfter > TimeSpan.Zero ? rate.RetryAfter : HeldPollInterval;
                var pollDelay = serverWait > HeldPollInterval ? serverWait : HeldPollInterval;
                var at = _now();
                _heldRateLimitedUntil = at + serverWait;
                _nextHeldPollAt = at + pollDelay;
            }
        }
        catch (StudioApiException)
        {
            Logger.Debug("held chat poll failed");
            if (!cts.IsCancellationRequested && IsSameChatSession(gen, sessionGen, stream.Id, channelId))
            {
                _nextHeldPollAt = _now() + HeldPollInterval;
            }
        }
        finally
        {
            if (ReferenceEquals(_activeHeldPollCts, cts)) _activeHeldPollCts = null;
        }
    }

    public async Task LoadOlderAsync()
    {
        if (!IsVisible
            || Status == StudioLiveChatLoadStatus.Closed
            || (!SavedSettings.AllowChat && !IsSettled)
            || _activeOlderLoadCts != null
            || IsLoadingOlder
            || !HasMore
            || Messages.Count == 0
            || _stream is not { } stream)
        {
            return;
        }

        var gen = _generation;
        var sessionGen = _chatSessionGeneration;
        var readGen = _chatReadGeneration;
        var channelId = ChannelId;
        var beforeId = Messages[0].Id;
        using var cts = new CancellationTokenSource();
        _activeOlderLoadCts = cts;
        IsLoadingOlder = true;
        try
        {
            var page = await _api.GetLiveChatAsync(stream.Id, before: beforeId, limit: 50, channelId: channelId, cancellationToken: cts.Token);
            if (!IsChatReadStillApplicable(cts, gen, sessionGen, readGen, stream.Id, channelId)) return;
            if (page.Resync)
            {
                _olderLoadedCount = 0;
                IsLoadingOlder = false;
                await RefreshChatAsync();
                return;
            }

            _olderLoadedCount = Math.Min(MaxOlderHistoryCount, _olderLoadedCount + page.Messages.Count);
            var seen = new HashSet<string>(Messages.Select(m => m.Id), StringComparer.Ordinal);
            var combined = page.Messages.Where(m => seen.Add(m.Id)).Concat(Messages).ToList();
            combined.Sort(StudioLiveChatMessage.CompareChronological);
            Messages = combined;
            HasMore = page.HasMore;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
        }
        catch (AuthRequiredException)
        {
            if (!cts.IsCancellationRequested && gen == _generation && ChannelId == channelId) _shell.ReportAuthRequired();
        }
        catch (StudioApiException ex) when (ex.IsFeatureOff)
        {
            if (!cts.IsCancellationRequested && gen == _generation)
            {
                ClearAll();
                _ = _shell.RefreshFeaturesAsync(force: true);
            }
        }
        catch (StudioApiException ex) when (ex.Status == 404)
        {
            if (!cts.IsCancellationRequested
                && gen == _generation
                && sessionGen == _chatSessionGeneration
                && readGen == _chatReadGeneration
                && _stream?.Id == stream.Id
                && ChannelId == channelId)
            {
                CloseChat();
            }
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            Logger.Debug("older live chat messages did not load");
        }
        finally
        {
            if (ReferenceEquals(_activeOlderLoadCts, cts)) _activeOlderLoadCts = null;
            if (gen == _generation && sessionGen == _chatSessionGeneration) IsLoadingOlder = false;
        }
    }

    public async Task SendMessageAsync()
    {
        if (!IsVisible || Status == StudioLiveChatLoadStatus.Closed || IsSending || _stream is not { } stream) return;
        UpdateWaitCountdown();
        if (WaitSecondsRemaining > 0) return;

        var trimmed = (DraftMessage ?? "").Trim();
        if (trimmed.Length == 0)
        {
            ComposerErrorKey = "studio.live.chat.error.live_chat_empty";
            return;
        }

        if (CodePointLength(trimmed) > StudioLiveChatMessage.MaxLength)
        {
            ComposerErrorKey = "studio.live.chat.error.live_chat_too_long";
            return;
        }

        var gen = _generation;
        var sessionGen = _chatSessionGeneration;
        var streamId = stream.Id;
        var channelId = ChannelId;
        IsSending = true;
        ComposerErrorKey = null;
        try
        {
            var posted = await _api.PostLiveChatAsync(streamId, trimmed, channelId);
            if (!IsSameChatSession(gen, sessionGen, streamId, channelId)) return;

            DraftMessage = "";
            _postedAt[posted.Id] = _now();
            Messages = InsertMessage(Messages, posted, KeepLimit);
            if (EffectiveSlowModeSeconds > 0 && !CanModerate)
            {
                _waitUntil = _now().AddSeconds(EffectiveSlowModeSeconds);
                UpdateWaitCountdown();
            }
        }
        catch (AuthRequiredException)
        {
            if (gen == _generation && ChannelId == channelId) _shell.ReportAuthRequired();
        }
        catch (StudioApiException ex) when (ex.IsFeatureOff)
        {
            if (gen == _generation)
            {
                ClearAll();
                _ = _shell.RefreshFeaturesAsync(force: true);
            }
        }
        catch (StudioApiException ex) when (ex.Status == 404)
        {
            if (IsSameChatSession(gen, sessionGen, streamId, channelId))
            {
                CloseChat();
            }
        }
        catch (RateLimitedException rate)
        {
            if (IsSameChatSession(gen, sessionGen, streamId, channelId))
            {
                _waitUntil = _now() + (rate.RetryAfter > TimeSpan.Zero ? rate.RetryAfter : TimeSpan.FromSeconds(5));
                UpdateWaitCountdown();
                var code = rate.Code != null && KnownComposerCodes.Contains(rate.Code) ? rate.Code : "rate_limited";
                ComposerErrorKey = "studio.live.chat.error." + code;
            }
        }
        catch (StudioApiException ex)
        {
            if (IsSameChatSession(gen, sessionGen, streamId, channelId))
            {
                ComposerErrorKey = ex.Code != null && KnownComposerCodes.Contains(ex.Code)
                    ? "studio.live.chat.error." + ex.Code
                    : "studio.live.chat.actionFailed";
            }
        }
        finally
        {
            if (gen == _generation && sessionGen == _chatSessionGeneration) IsSending = false;
        }
    }

    public async Task PinOrUnpinAsync(StudioLiveChatMessage message)
    {
        if (message == null || !CanPin(message) || _stream is not { } stream) return;
        var gen = _generation;
        var sessionGen = _chatSessionGeneration;
        var streamId = stream.Id;
        var channelId = ChannelId;
        var unpin = PinnedMessage?.Id == message.Id;
        ClearChatNotice();
        PlaceChatNotice(message, held: false);
        try
        {
            await _api.ModerateLiveChatAsync(streamId, message.Id, unpin ? StudioLiveChatAction.Unpin : StudioLiveChatAction.Pin, channelId);
            if (!IsSameChatSession(gen, sessionGen, streamId, channelId)) return;
            PinnedMessage = unpin ? null : ClonePinned(message, pinned: true);
        }
        catch (AuthRequiredException)
        {
            if (gen == _generation && ChannelId == channelId) _shell.ReportAuthRequired();
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            Logger.Warn("pin/unpin chat message failed", ex);
            if (IsSameChatSession(gen, sessionGen, streamId, channelId))
            {
                SetChatNotice("studio.live.chat.actionFailed", isError: true);
                _ = RefreshChatAsync();
            }
        }
    }

    public async Task RemoveMessageAsync(StudioLiveChatMessage message)
    {
        if (message == null || !CanRemove(message) || _stream is not { } stream) return;
        var gen = _generation;
        var sessionGen = _chatSessionGeneration;
        var streamId = stream.Id;
        var channelId = ChannelId;
        var own = IsOwnMessage(message);
        if (own)
        {
            if (!await Confirm("studio.live.chat.removeOwnConfirm", Array.Empty<object>())) return;
            if (!IsSameChatSession(gen, sessionGen, streamId, channelId) || !CanRemove(message)) return;
        }

        ClearChatNotice();
        PlaceChatNotice(message, held: false);
        try
        {
            await _api.ModerateLiveChatAsync(streamId, message.Id, StudioLiveChatAction.Remove, channelId);
            if (!IsSameChatSession(gen, sessionGen, streamId, channelId)) return;
            Messages = Messages.Where(m => m.Id != message.Id).ToList();
            if (PinnedMessage?.Id == message.Id) PinnedMessage = null;
            SetChatNotice("studio.live.chat.removed", isError: false, undo: own ? null : message);
        }
        catch (AuthRequiredException)
        {
            if (gen == _generation && ChannelId == channelId) _shell.ReportAuthRequired();
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            Logger.Warn("remove chat message failed", ex);
            if (IsSameChatSession(gen, sessionGen, streamId, channelId))
            {
                SetChatNotice("studio.live.chat.actionFailed", isError: true);
                _ = RefreshChatAsync();
            }
        }
    }

    public async Task UndoRemoveAsync()
    {
        if (UndoMessage is not { } message || Status == StudioLiveChatLoadStatus.Closed || _stream is not { } stream || !BelongsToActiveStream(message)) return;
        var gen = _generation;
        var sessionGen = _chatSessionGeneration;
        var streamId = stream.Id;
        var channelId = ChannelId;
        ClearChatNotice();
        PlaceChatNotice(message, held: false);
        try
        {
            await _api.ModerateLiveChatAsync(streamId, message.Id, StudioLiveChatAction.Restore, channelId);
            if (!IsSameChatSession(gen, sessionGen, streamId, channelId)) return;
            var restored = ClonePinned(message, pinned: false);
            _postedAt[restored.Id] = _now();
            Messages = InsertMessage(Messages, restored, KeepLimit);
        }
        catch (AuthRequiredException)
        {
            if (gen == _generation && ChannelId == channelId) _shell.ReportAuthRequired();
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            Logger.Warn("restore chat message failed", ex);
            if (IsSameChatSession(gen, sessionGen, streamId, channelId))
            {
                SetChatNotice("studio.live.chat.actionFailed", isError: true);
            }
        }
    }

    public async Task BlockAuthorAsync(StudioLiveChatMessage message)
    {
        if (message == null || !CanBlockAuthor(message) || _stream is not { } stream) return;
        var gen = _generation;
        var sessionGen = _chatSessionGeneration;
        var streamId = stream.Id;
        var channelId = ChannelId;
        if (!await Confirm("studio.live.chat.blockConfirm", new object[] { message.AuthorName })) return;
        if (!IsSameChatSession(gen, sessionGen, streamId, channelId) || !CanBlockAuthor(message)) return;

        ClearChatNotice();
        PlaceChatNotice(message, held: false);
        try
        {
            await _api.ModerateLiveChatAsync(streamId, message.Id, StudioLiveChatAction.BlockAuthor, channelId);
            if (!IsSameChatSession(gen, sessionGen, streamId, channelId)) return;
            Messages = Messages.Where(m => !string.Equals(m.UserId, message.UserId, StringComparison.Ordinal)).ToList();
            HeldMessages = HeldMessages.Where(m => !string.Equals(m.UserId, message.UserId, StringComparison.Ordinal)).ToList();
            if (PinnedMessage != null && string.Equals(PinnedMessage.UserId, message.UserId, StringComparison.Ordinal))
            {
                PinnedMessage = null;
            }

            SetChatNotice("studio.live.chat.blocked", isError: false);
        }
        catch (AuthRequiredException)
        {
            if (gen == _generation && ChannelId == channelId) _shell.ReportAuthRequired();
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            Logger.Warn("block chat author failed", ex);
            if (IsSameChatSession(gen, sessionGen, streamId, channelId))
            {
                SetChatNotice("studio.live.chat.actionFailed", isError: true);
                _ = RefreshChatAsync();
            }
        }
    }

    public Task ApproveHeldAsync(StudioLiveChatMessage message) => DecideHeldCoreAsync(message, StudioLiveChatAction.Restore);

    public Task RemoveHeldAsync(StudioLiveChatMessage message) => DecideHeldCoreAsync(message, StudioLiveChatAction.Remove);

    private async Task DecideHeldCoreAsync(StudioLiveChatMessage message, StudioLiveChatAction action)
    {
        if (message == null || Status == StudioLiveChatLoadStatus.Closed || !BelongsToActiveStream(message) || !CanModerate || _stream is not { } stream) return;
        var gen = _generation;
        var sessionGen = _chatSessionGeneration;
        var streamId = stream.Id;
        var channelId = ChannelId;
        ClearChatNotice();
        PlaceChatNotice(message, held: true);
        try
        {
            await _api.ModerateLiveChatAsync(streamId, message.Id, action, channelId);
            if (!IsSameChatSession(gen, sessionGen, streamId, channelId)) return;
            HeldMessages = HeldMessages.Where(m => m.Id != message.Id).ToList();
            if (action == StudioLiveChatAction.Restore)
            {
                var shown = ClonePinned(message, pinned: false);
                _postedAt[shown.Id] = _now();
                Messages = InsertMessage(Messages, shown, KeepLimit);
            }
        }
        catch (AuthRequiredException)
        {
            if (gen == _generation && ChannelId == channelId) _shell.ReportAuthRequired();
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            Logger.Warn("held message moderation failed", ex);
            if (IsSameChatSession(gen, sessionGen, streamId, channelId))
            {
                SetChatNotice("studio.live.chat.actionFailed", isError: true);
                _ = RefreshHeldAsync();
            }
        }
    }

    public void EditSettings(Action<StudioLiveChatSettings> change)
    {
        if (!CanManageSettings) return;
        var next = EditedSettings.Clone();
        change(next);
        EditedSettings = next;
        SettingsNoticeKey = null;
        OnPropertyChanged(nameof(SettingsDirty));
    }

    public async Task SaveSettingsAsync()
    {
        if (!CanManageSettings || IsSavingSettings || _stream is not { } stream) return;
        var gen = _generation;
        var streamId = stream.Id;
        var channelId = ChannelId;
        IsSavingSettings = true;
        SettingsNoticeKey = null;
        SettingsNoticeIsError = false;
        try
        {
            var updated = await _api.UpdateLiveChatSettingsAsync(streamId, EditedSettings, channelId);
            if (gen != _generation || _stream?.Id != streamId || ChannelId != channelId) return;

            SavedSettings = updated.Clone();
            EditedSettings = updated.Clone();
            stream.AllowChat = updated.AllowChat;
            stream.ChatReplay = updated.ChatReplay;
            stream.SlowModeSeconds = updated.SlowModeSeconds;
            stream.SubscribersOnly = updated.SubscribersOnly;
            stream.AiHold = updated.AiHold;
            SettingsNoticeKey = "studio.live.chat.settingsSaved";
            SettingsNoticeIsError = false;
            NotifyPermissions();

            if (!updated.AllowChat)
            {
                CloseChat();
            }
            else if (Status == StudioLiveChatLoadStatus.Closed)
            {
                await ReloadAsync();
            }
        }
        catch (AuthRequiredException)
        {
            if (gen == _generation && ChannelId == channelId) _shell.ReportAuthRequired();
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            Logger.Warn("chat settings not saved", ex);
            if (gen == _generation && _stream?.Id == streamId && ChannelId == channelId)
            {
                SettingsNoticeKey = "studio.live.chat.actionFailed";
                SettingsNoticeIsError = true;
            }
        }
        finally
        {
            if (gen == _generation)
            {
                IsSavingSettings = false;
                OnPropertyChanged(nameof(SettingsDirty));
            }
        }
    }

    private static void CancelCts(ref CancellationTokenSource? slot)
    {
        var cts = Interlocked.Exchange(ref slot, null);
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

    private void CancelChatPoll()
    {
        Interlocked.Increment(ref _chatReadGeneration);
        CancelCts(ref _activeChatPollCts);
        CancelCts(ref _activeOlderLoadCts);
    }

    private void CancelHeldPoll() => CancelCts(ref _activeHeldPollCts);

    private void CloseChat()
    {
        Interlocked.Increment(ref _chatSessionGeneration);
        CancelChatPoll();
        CancelHeldPoll();
        _olderLoadedCount = 0;
        _consecutiveFailures = 0;
        _nextChatPollAt = DateTimeOffset.MaxValue;
        _nextHeldPollAt = DateTimeOffset.MaxValue;
        _waitUntil = DateTimeOffset.MinValue;
        _postedAt.Clear();
        Messages = Array.Empty<StudioLiveChatMessage>();
        PinnedMessage = null;
        HeldMessages = Array.Empty<StudioLiveChatMessage>();
        HasMore = false;
        IsLoadingOlder = false;
        IsSending = false;
        WaitSecondsRemaining = 0;
        ComposerErrorKey = null;
        ClearChatNotice();
        Status = StudioLiveChatLoadStatus.Closed;
    }

    private void ClearAll()
    {
        Interlocked.Increment(ref _generation);
        Interlocked.Increment(ref _chatSessionGeneration);
        CancelChatPoll();
        CancelHeldPoll();
        _stream = null;
        _state = null;
        _olderLoadedCount = 0;
        _consecutiveFailures = 0;
        _nextChatPollAt = DateTimeOffset.MaxValue;
        _nextHeldPollAt = DateTimeOffset.MaxValue;
        _heldRateLimitedUntil = DateTimeOffset.MinValue;
        _waitUntil = DateTimeOffset.MinValue;
        _postedAt.Clear();
        Status = StudioLiveChatLoadStatus.Idle;
        Messages = Array.Empty<StudioLiveChatMessage>();
        PinnedMessage = null;
        HeldMessages = Array.Empty<StudioLiveChatMessage>();
        HasMore = false;
        IsLoadingOlder = false;
        DraftMessage = "";
        IsSending = false;
        WaitSecondsRemaining = 0;
        ComposerErrorKey = null;
        ClearChatNotice();
        SavedSettings = new StudioLiveChatSettings();
        EditedSettings = new StudioLiveChatSettings();
        IsSavingSettings = false;
        SettingsNoticeKey = null;
        SettingsNoticeIsError = false;
        NotifyPermissions();
    }

    private void NotifyPermissions()
    {
        OnPropertyChanged(nameof(IsVisible));
        OnPropertyChanged(nameof(CanModerate));
        OnPropertyChanged(nameof(CanManageSettings));
        OnPropertyChanged(nameof(CanPost));
        OnPropertyChanged(nameof(CanSend));
        OnPropertyChanged(nameof(EffectiveSlowModeSeconds));
        OnPropertyChanged(nameof(SettingsDirty));
    }

    private void UpdateWaitCountdown()
    {
        if (_waitUntil == DateTimeOffset.MinValue)
        {
            if (WaitSecondsRemaining != 0) WaitSecondsRemaining = 0;
            return;
        }

        var diff = (_waitUntil - _now()).TotalSeconds;
        var secs = diff > 0 ? (int)Math.Ceiling(diff) : 0;
        if (secs == 0) _waitUntil = DateTimeOffset.MinValue;
        if (WaitSecondsRemaining != secs) WaitSecondsRemaining = secs;
    }

    private void ScheduleNextChatPoll(int? pollAfterMs)
    {
        if (!CanScheduleChatPoll)
        {
            _nextChatPollAt = DateTimeOffset.MaxValue;
            return;
        }

        TimeSpan interval;
        if (pollAfterMs is int ms && ms >= 1000)
        {
            interval = TimeSpan.FromMilliseconds(ms);
        }
        else if (_consecutiveFailures > 0)
        {
            var seconds = Math.Min(MaxErrorPollInterval.TotalSeconds, LivePollInterval.TotalSeconds * Math.Pow(2, _consecutiveFailures));
            interval = TimeSpan.FromSeconds(seconds);
        }
        else
        {
            interval = (_phase == StudioGoLivePhase.Live || _phase == StudioGoLivePhase.Waiting)
                ? LivePollInterval
                : SoonPollInterval;
        }

        _nextChatPollAt = _now() + interval;
    }

    private static IReadOnlyList<StudioLiveChatMessage> InsertMessage(
        IReadOnlyList<StudioLiveChatMessage> current,
        StudioLiveChatMessage message,
        int kept)
    {
        var list = current.Where(m => m.Id != message.Id).Append(message).ToList();
        list.Sort(StudioLiveChatMessage.CompareChronological);
        return list.Count > kept ? list.Skip(list.Count - kept).ToList() : list;
    }

    /// <summary>
    /// Replaces chat rows with authoritative <paramref name="verifiedOlder"/> + <paramref name="page"/> windows,
    /// preserving only brand-new local posts that have not yet appeared in the server snapshot.
    /// </summary>
    internal static IReadOnlyList<StudioLiveChatMessage> MergeLatest(
        IReadOnlyList<StudioLiveChatMessage> current,
        IReadOnlyList<StudioLiveChatMessage> verifiedOlder,
        IReadOnlyList<StudioLiveChatMessage> page,
        Func<string, bool> isFresh,
        int kept)
    {
        if (page.Count == 0)
        {
            return current.Where(m => isFresh(m.Id)).ToList();
        }

        var last = page[page.Count - 1];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var combined = new List<StudioLiveChatMessage>(verifiedOlder.Count + page.Count + 4);
        foreach (var m in verifiedOlder)
        {
            if (seen.Add(m.Id)) combined.Add(m);
        }

        foreach (var m in page)
        {
            if (seen.Add(m.Id)) combined.Add(m);
        }

        foreach (var m in current)
        {
            if (!seen.Contains(m.Id) && isFresh(m.Id) && StudioLiveChatMessage.CompareChronological(m, last) > 0 && seen.Add(m.Id))
            {
                combined.Add(m);
            }
        }

        combined.Sort(StudioLiveChatMessage.CompareChronological);
        return combined.Count > kept ? combined.Skip(combined.Count - kept).ToList() : combined;
    }

    private static StudioLiveChatMessage ClonePinned(StudioLiveChatMessage m, bool pinned) => new()
    {
        Id = m.Id,
        StreamId = m.StreamId,
        UserId = m.UserId,
        AuthorName = m.AuthorName,
        AuthorHandle = m.AuthorHandle,
        AuthorAvatar = m.AuthorAvatar,
        AuthorRole = m.AuthorRole,
        Text = m.Text,
        OffsetMs = m.OffsetMs,
        IsPinned = pinned,
        CreatedAt = m.CreatedAt,
        CreatedAtRaw = m.CreatedAtRaw,
    };

    private static int CodePointLength(string? text)
    {
        if (string.IsNullOrEmpty(text)) return 0;
        var count = 0;
        foreach (var _ in text.EnumerateRunes()) count++;
        return count;
    }

    private void SetChatNotice(string key, bool isError, StudioLiveChatMessage? undo = null)
    {
        UndoMessage = undo;
        ChatNoticeIsError = isError;
        ChatNoticeKey = key;
    }

    /// <summary>
    /// Where the notice of the last action belongs: under its message, or where that message was. -1: the message is held.
    /// </summary>
    public int ChatNoticeIndex
    {
        get
        {
            if (noticeHeld) return -1;
            var now = Messages.ToList().FindIndex(m => m.Id == noticeMessage);
            return now >= 0 ? now + 1 : Math.Min(noticeIndex, Messages.Count);
        }
    }

    private string? noticeMessage;
    private int noticeIndex;
    private bool noticeHeld;

    private void PlaceChatNotice(StudioLiveChatMessage message, bool held)
    {
        noticeMessage = message.Id;
        noticeHeld = held;
        var at = Messages.ToList().FindIndex(m => m.Id == message.Id);
        if (at >= 0) noticeIndex = at;
    }

    private void ClearChatNotice()
    {
        UndoMessage = null;
        ChatNoticeIsError = false;
        ChatNoticeKey = null;
    }
}
