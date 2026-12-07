using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Shell;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.Settings;

/// <summary>
/// Studio → Settings → General, as on the web (<c>components/studio/settings/GeneralTab.tsx</c>, spec §4.10): who owns
/// the channel, Move channel for its owner while <c>channelMove</c> is on (web <c>ChannelMoves/MoveChannel.tsx</c>: offer
/// it to one of its admins, or withdraw the open offer), the upload limits of the owner's creator tier, the account's
/// upload defaults (<see cref="UploadDefaultsViewModel"/>) and, for the owner, Delete channel (web
/// <c>DeleteChannelDialog.tsx</c>: type the name, pick the new main channel).
/// </summary>
/// <remarks>
/// The web asks for a fresh sign-in as Move channel opens, reading the session's sign-in time. Studio's token does not
/// carry it for the app to read, so the server's <c>reauth_required</c> is the signal: Studio asks, signs the same account
/// in again in the browser, and sends the offer once more.
/// </remarks>
public sealed partial class GeneralViewModel : ObservableObject
{
    private static readonly Logger Logger = Log.For("general");

    private readonly StudioShellViewModel _shell;
    private readonly IStudioChannelSettingsApi _api;
    private int _generation;

    /// <summary>Bumped on a channel change only (a reload keeps it): a move offer or withdrawal that finishes after it
    /// belongs to the channel left behind and changes nothing.</summary>
    private int _channelGeneration;
    private CancellationTokenSource? _search;

    [ObservableProperty] private bool _isLoading;

    /// <summary>The owner's name, for an admin (members.view).</summary>
    [ObservableProperty] private string? _ownerName;

    /// <summary>The owner's tier and limits (owners only); null while loading.</summary>
    [ObservableProperty] private CreatorLimits? _limits;

    [ObservableProperty] private bool _limitsFailed;

    // Move channel
    [ObservableProperty] private bool _moveOpen;
    [ObservableProperty] private MoveState? _move;
    [ObservableProperty] private bool _moveLoading;

    /// <summary>The move state could not be read: studio.move.loadFailed (or the refusal's own words), with Retry.</summary>
    [ObservableProperty] private string? _moveLoadErrorKey;

    /// <summary>The server says this account is not the channel's owner (web NotYours).</summary>
    [ObservableProperty] private bool _moveNotYours;

    [ObservableProperty] private string _receiverQuery = "";
    [ObservableProperty] private IReadOnlyList<MovePerson> _receivers = Array.Empty<MovePerson>();
    [ObservableProperty] private bool _receiversLoaded;
    [ObservableProperty] private MovePerson? _receiver;
    [ObservableProperty] private bool _keepContactEmail;
    [ObservableProperty] private string _moveTyped = "";

    /// <summary>"send", "withdraw", or null.</summary>
    [ObservableProperty] private string? _moveBusy;

    [ObservableProperty] private SettingsNotice? _moveNotice;

    // Delete channel
    [ObservableProperty] private bool _deleteOpen;
    [ObservableProperty] private string _deleteTyped = "";
    [ObservableProperty] private string? _newMainId;
    [ObservableProperty] private bool _deleting;
    [ObservableProperty] private bool _deleteFailed;

    /// <summary>A line after a channel was deleted (studio.general.deleted), shown on the next channel's page.</summary>
    [ObservableProperty] private SettingsNotice? _notice;

    public GeneralViewModel(StudioShellViewModel shell, IStudioChannelSettingsApi api, UploadDefaultsViewModel uploadDefaults)
    {
        _shell = shell;
        _api = api;
        UploadDefaults = uploadDefaults;
        _shell.ChannelChanged += (_, _) => OnChannelChanged(keepNotice: false);
        _shell.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(StudioShellViewModel.Features)) return;
            var could = Move != null || MoveLoading;
            OnPropertyChanged(nameof(CanMove));
            if (CanMove && !could) _ = LoadMoveAsync();
            // Features can arrive after the channel: the upload defaults then load too
            if (IsAvailable && UploadDefaults.IsAvailable && !UploadDefaults.Loaded && !UploadDefaults.IsLoading) _ = UploadDefaults.LoadAsync();
        };
    }

    /// <summary>Asks before Withdraw and the fresh sign-in, by i18n key ("&lt;key&gt;.heading", "&lt;key&gt;", "&lt;key&gt;.ok").</summary>
    public Func<string, object[], Task<bool>> Confirm { get; set; } = (_, _) => Task.FromResult(false);

    /// <summary>The page language, for names.</summary>
    public Func<string> Language { get; set; } = () => "ar";

    public UploadDefaultsViewModel UploadDefaults { get; }

    public StudioChannel? Channel => _shell.ActiveChannel;

    /// <summary>The nav item: roles with <c>channel.view_private</c> (web nav Settings → General).</summary>
    public bool IsAvailable => Channel?.Can("channel.view_private") == true;

    public bool IsOwner => Channel?.Role == ChannelRole.Owner;

    /// <summary>The Permissions page link (members.view).</summary>
    public bool CanSeeTeam => Channel?.Can("members.view") == true;

    /// <summary>Move channel: the owner, while <c>channelMove</c> is on.</summary>
    public bool CanMove => IsOwner && _shell.Features.IsOn(UserFeatures.ChannelMove);

    /// <summary>The danger zone (channel.delete: the owner).</summary>
    public bool CanDelete => Channel?.Can("channel.delete") == true;

    /// <summary>The account's other channels it owns, for a new main channel.</summary>
    public IReadOnlyList<StudioChannel> OtherChannels =>
        Channel is { } c ? _shell.Channels.Where(x => x.Id != c.Id && x.Role == ChannelRole.Owner).ToList() : Array.Empty<StudioChannel>();

    /// <summary>The name to type: the channel's name, or its id when it has none.</summary>
    public string DeleteName => Channel is { } c ? (string.IsNullOrWhiteSpace(c.Name) ? c.Id : c.Name.Trim()) : "";

    public bool DeleteConfirmed => Channel is { } c && ChannelSettingsRules.DeleteConfirmed(DeleteTyped, c);

    public bool CanConfirmDelete => DeleteConfirmed && !Deleting;

    /// <summary>The channel's @handle, the text Move channel asks to type.</summary>
    public string? Handle => Channel?.Handle;

    public bool MoveMatches => ChannelSettingsRules.MoveConfirmed(MoveTyped, Handle);

    public bool CanSendOffer => Receiver != null && MoveMatches && MoveBusy == null;

    /// <summary>The channel has no admins to receive it (an empty search found nobody).</summary>
    public bool NoAdmins => ReceiversLoaded && ReceiverQuery.Trim().Length == 0 && Receivers.Count == 0;

    public string NameOf(MovePerson person, Localizer l) => ChannelSettingsRules.MoveName(person, Language() == "ar" ? "ar" : "en") ?? l["studio.move.someone"];

    /// <summary>The Upload limits line (web GeneralTab), or null while it loads.</summary>
    public string? LimitsText(Localizer l)
    {
        if (!IsOwner) return l["studio.general.limitsOwnerOnly"];
        if (LimitsFailed) return l["studio.general.limitsFailed"];
        if (Limits is not { } limits) return null;
        if (!limits.HasTier) return l["studio.general.limitsNone"];
        if (limits.Unlimited) return l["studio.general.limitsUnlimited"];
        var tier = Localizer.Isolate(limits.NameIn(Language() == "ar" ? "ar" : "en") ?? "");
        return l.Format("studio.general.limitsTier", tier, l.Number(limits.PerHour ?? 0), l.Number(limits.PerDay ?? 0));
    }

    /// <summary>The ownership line: "You own this channel", "This channel belongs to …", or the admin's line without a name.</summary>
    public string OwnershipText(Localizer l) =>
        IsOwner ? l["studio.general.ownedByYou"] : OwnerName is { Length: > 0 } owner ? l.Format("studio.general.ownedBy", Localizer.Isolate(owner)) : l["studio.general.ownedBySomeone"];

    partial void OnDeleteTypedChanged(string value)
    {
        DeleteFailed = false;
        OnPropertyChanged(nameof(DeleteConfirmed));
        OnPropertyChanged(nameof(CanConfirmDelete));
    }

    partial void OnDeletingChanged(bool value) => OnPropertyChanged(nameof(CanConfirmDelete));

    partial void OnMoveTypedChanged(string value)
    {
        OnPropertyChanged(nameof(MoveMatches));
        OnPropertyChanged(nameof(CanSendOffer));
    }

    partial void OnReceiverChanged(MovePerson? value) => OnPropertyChanged(nameof(CanSendOffer));

    partial void OnMoveBusyChanged(string? value) => OnPropertyChanged(nameof(CanSendOffer));

    partial void OnReceiversChanged(IReadOnlyList<MovePerson> value) => OnPropertyChanged(nameof(NoAdmins));

    partial void OnReceiversLoadedChanged(bool value) => OnPropertyChanged(nameof(NoAdmins));

    private void OnChannelChanged(bool keepNotice)
    {
        Interlocked.Increment(ref _generation);
        Interlocked.Increment(ref _channelGeneration);
        if (!keepNotice) Notice = null;
        OwnerName = null;
        Limits = null;
        LimitsFailed = false;
        MoveOpen = false;
        Move = null;
        MoveLoading = false;
        MoveLoadErrorKey = null;
        MoveNotYours = false;
        MoveNotice = null;
        ResetMoveForm();
        DeleteOpen = false;
        DeleteTyped = "";
        DeleteFailed = false;
        NewMainId = OtherChannels.FirstOrDefault()?.Id;
        foreach (var name in new[] { nameof(IsAvailable), nameof(IsOwner), nameof(CanSeeTeam), nameof(CanMove), nameof(CanDelete), nameof(OtherChannels), nameof(DeleteName), nameof(Handle) })
        {
            OnPropertyChanged(name);
        }

        if (IsAvailable) _ = LoadAsync();
    }

    private void ResetMoveForm()
    {
        _search?.Cancel();
        ReceiverQuery = "";
        Receivers = Array.Empty<MovePerson>();
        ReceiversLoaded = false;
        Receiver = null;
        KeepContactEmail = false;
        MoveTyped = "";
        MoveBusy = null;
    }

    /// <summary>Reads the owner's name (admins), the tier's limits (owners) and the move state (owners, channelMove on).</summary>
    public async Task LoadAsync()
    {
        if (Channel is not { } channel || !IsAvailable) return;
        var generation = Interlocked.Increment(ref _generation);
        IsLoading = true;
        try
        {
            var work = new List<Task>();
            if (IsOwner) work.Add(LoadLimitsAsync(generation));
            else if (CanSeeTeam) work.Add(LoadOwnerAsync(channel, generation));
            if (CanMove) work.Add(LoadMoveAsync());
            // The account's upload defaults are shown on this page (once per account)
            if (UploadDefaults.IsAvailable) work.Add(UploadDefaults.LoadAsync());
            await Task.WhenAll(work);
        }
        finally
        {
            if (generation == _generation) IsLoading = false;
        }
    }

    private async Task LoadLimitsAsync(int generation)
    {
        try
        {
            var limits = await _api.CreatorAsync();
            if (generation == _generation) Limits = limits;
        }
        catch (Exception ex) when (Failure(ex))
        {
            if (generation != _generation) return;
            Logger.Warn("creator limits did not load", ex);
            LimitsFailed = true;
        }
    }

    private async Task LoadOwnerAsync(StudioChannel channel, int generation)
    {
        try
        {
            var team = await _api.TeamAsync(channel.Id);
            if (generation == _generation) OwnerName = team.Members.FirstOrDefault(m => m.Role == ChannelRole.Owner)?.DisplayName;
        }
        catch (Exception ex) when (Failure(ex))
        {
            // The line reads without the owner's name
            Logger.Warn("owner name did not load", ex);
        }
    }

    /// <summary>Reads the open offer, or when the channel may move again.</summary>
    public async Task LoadMoveAsync()
    {
        if (Channel is not { } channel || !CanMove) return;
        var generation = _generation;
        MoveLoading = true;
        MoveLoadErrorKey = null;
        try
        {
            var state = await _api.MoveStateAsync(channel.Id);
            if (generation != _generation) return;
            Move = state;
        }
        catch (Exception ex) when (Failure(ex))
        {
            if (generation != _generation) return;
            Logger.Warn("move state did not load", ex);
            if (ex is StudioApiException { Code: "channel_not_found" or "move_not_owner" }) MoveNotYours = true;
            else MoveLoadErrorKey = ex is StudioApiException { Status: >= 400 and < 500 } api && api.Code is { } code && ChannelSettingsRules.MoveErrors.Contains(code)
                ? "studio.move.error." + code
                : "studio.move.loadFailed";
        }
        finally
        {
            if (generation == _generation) MoveLoading = false;
        }
    }

    /// <summary>Opens Move channel (the web's own page) and lists the admins who could receive the channel.</summary>
    public async Task OpenMoveAsync()
    {
        if (!CanMove) return;
        MoveOpen = true;
        MoveNotice = null;
        if (Move == null && !MoveLoading) await LoadMoveAsync();
        if (!ReceiversLoaded) await SearchReceiversAsync("");
    }

    public void CloseMove()
    {
        MoveOpen = false;
        ResetMoveForm();
    }

    /// <summary>The receiver search changed (an empty search lists every admin).</summary>
    public async Task SearchReceiversAsync(string query)
    {
        if (Channel is not { } channel) return;
        ReceiverQuery = query ?? "";
        _search?.Cancel();
        var cts = _search = new CancellationTokenSource();
        try
        {
            var people = await _api.MoveReceiversAsync(channel.Id, ReceiverQuery.Trim(), cts.Token);
            if (cts.IsCancellationRequested) return;
            Receivers = people;
            ReceiversLoaded = true;
            OnPropertyChanged(nameof(NoAdmins));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (Failure(ex))
        {
            Logger.Warn("move receivers did not load", ex);
            if (!cts.IsCancellationRequested) MoveNotice = MoveError(ex);
        }
    }

    public void ChooseReceiver(MovePerson person)
    {
        Receiver = person;
        MoveNotice = null;
    }

    /// <summary>Choose someone else.</summary>
    public void ClearReceiver()
    {
        Receiver = null;
        ReceiverQuery = "";
    }

    /// <summary>
    /// Sends the offer. When the server wants a recent sign-in, asks (studio.move.signIn), signs the same account in again
    /// in the browser and sends it once more.
    /// </summary>
    public async Task SendOfferAsync()
    {
        if (!CanSendOffer || Channel is not { } channel || Receiver is not { } receiver) return;
        var gen = _channelGeneration;
        MoveBusy = "send";
        MoveNotice = null;
        try
        {
            var confirm = ChannelSettingsRules.MoveConfirmText(MoveTyped);
            try
            {
                await _api.OfferMoveAsync(channel.Id, receiver.UserId, confirm, KeepContactEmail);
            }
            catch (StudioApiException ex) when (ex.Code == "reauth_required")
            {
                Logger.Info("move channel wants a recent sign-in");
                // Send stays busy while the browser sign-in is open, so a second click cannot start another one
                var asked = await Confirm("studio.move.signIn", Array.Empty<object>());
                if (gen != _channelGeneration) return;
                var again = asked && await _shell.SignInAgainAsync();
                if (gen != _channelGeneration) return;
                if (!again)
                {
                    MoveNotice = new SettingsNotice("studio.move.error.reauth_required", true);
                    return;
                }

                await _api.OfferMoveAsync(channel.Id, receiver.UserId, confirm, KeepContactEmail);
            }

            if (gen != _channelGeneration) return;
            ResetMoveForm();
            MoveNotice = new SettingsNotice("studio.move.sent", false);
            await LoadMoveAsync();
        }
        catch (Exception ex) when (Failure(ex))
        {
            Logger.Warn("move offer was not sent", ex);
            if (gen != _channelGeneration) return;
            if (ex is StudioApiException { Code: "move_not_owner" or "channel_not_found" }) MoveNotYours = true;
            else MoveNotice = MoveError(ex);
        }
        finally
        {
            if (gen == _channelGeneration) MoveBusy = null;
        }
    }

    /// <summary>Withdraw offer, after asking.</summary>
    public async Task WithdrawAsync()
    {
        if (MoveBusy != null || Move?.Offer is not { } offer || offer.Status == "accepting") return;
        var gen = _channelGeneration;
        if (!await Confirm("studio.move.withdrawConfirm", Array.Empty<object>()) || gen != _channelGeneration || MoveBusy != null) return;
        MoveBusy = "withdraw";
        MoveNotice = null;
        try
        {
            await _api.WithdrawMoveAsync(offer.Id);
            if (gen == _channelGeneration) MoveNotice = new SettingsNotice("studio.move.withdrawn", false);
        }
        catch (Exception ex) when (Failure(ex))
        {
            Logger.Warn("move offer was not withdrawn", ex);
            if (gen == _channelGeneration) MoveNotice = MoveError(ex);
        }
        finally
        {
            if (gen == _channelGeneration) MoveBusy = null;
        }

        if (gen == _channelGeneration) await LoadMoveAsync();
    }

    public void OpenDelete()
    {
        if (!CanDelete) return;
        DeleteOpen = true;
        DeleteTyped = "";
        DeleteFailed = false;
        if (NewMainId == null || OtherChannels.All(c => c.Id != NewMainId)) NewMainId = OtherChannels.FirstOrDefault()?.Id;
    }

    public void CancelDelete()
    {
        if (Deleting) return;
        DeleteOpen = false;
        DeleteTyped = "";
        DeleteFailed = false;
    }

    /// <summary>Deletes the channel once its name is typed; Studio then opens the new main channel (or another one).</summary>
    public async Task DeleteAsync()
    {
        if (!CanConfirmDelete || Channel is not { } channel) return;
        Deleting = true;
        DeleteFailed = false;
        try
        {
            var others = OtherChannels;
            var newMain = channel.IsMain && others.Count > 0 ? NewMainId ?? others[0].Id : null;
            var result = await _api.DeleteChannelAsync(channel.Id, newMain);
            Logger.Info("channel deleted");
            var next = result ?? newMain ?? others.FirstOrDefault()?.Id;
            DeleteOpen = false;
            Deleting = false;
            await _shell.RetryAsync();
            if (next != null && _shell.Channels.FirstOrDefault(c => c.Id == next) is { } nextChannel) _shell.SelectChannel(nextChannel);
            Notice = new SettingsNotice("studio.general.deleted", false);
        }
        catch (Exception ex) when (Failure(ex))
        {
            Logger.Warn("channel was not deleted", ex);
            DeleteFailed = true;
        }
        finally
        {
            Deleting = false;
        }
    }

    private static SettingsNotice MoveError(Exception ex) =>
        new("studio.move.error." + ChannelSettingsRules.MoveErrorKey(ex is StudioApiException api ? api.Code : ex is RateLimitedException ? "rate_limited" : null, (ex as StudioApiException)?.Status), true);

    private bool Failure(Exception ex)
    {
        if (ex is AuthRequiredException)
        {
            _shell.ReportAuthRequired();
            return true;
        }

        return ex is StudioApiException or RateLimitedException or OperationCanceledException or HttpRequestException;
    }
}
