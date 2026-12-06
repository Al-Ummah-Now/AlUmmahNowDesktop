using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Studio;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.Shell;

/// <summary>
/// The web Studio switcher's channel actions (StudioFrame): View channel, Create channel and Leave this channel
/// (not for the owner). Also the first channel, from the "No channel yet" screen (web StudioNoChannel).
/// </summary>
public sealed partial class ChannelActionsViewModel : ObservableObject
{
    private static readonly Logger Logger = Log.For("studio-channels");
    private readonly StudioShellViewModel _shell;
    private readonly IStudioChannelsApi _api;

    [ObservableProperty] private string _newName = "";
    [ObservableProperty] private bool _isCreating;
    [ObservableProperty] private bool _isLeaving;

    /// <summary>Why creating failed: studio.channelActions.termsRequired, .channelLimit, .nameTaken or .createFailed.</summary>
    [ObservableProperty] private string? _createErrorKey;

    /// <summary>The tier's channel limit, the {0} of studio.channelActions.channelLimit.</summary>
    [ObservableProperty] private int? _createErrorMax;

    /// <summary>Why creating failed, as text.</summary>
    public string? CreateError(AlUmmahNow.App.I18n.Localizer l) =>
        CreateErrorKey is not { } key ? null : CreateErrorMax is { } max ? l.Format(key, max) : l[key];

    /// <summary>studio.switcher.leaveFailed when leaving failed.</summary>
    [ObservableProperty] private string? _leaveErrorKey;

    public ChannelActionsViewModel(StudioShellViewModel shell, IStudioChannelsApi api)
    {
        _shell = shell;
        _api = api;
        _shell.ChannelChanged += (_, _) =>
        {
            LeaveErrorKey = null;
            OnPropertyChanged(nameof(CanLeave));
        };
    }

    /// <summary>Asks before leaving: "studio.switcher.leaveConfirm" (heading takes the channel's name).</summary>
    public Func<string, object[], Task<bool>> Confirm { get; set; } = (_, _) => Task.FromResult(false);

    /// <summary>Owners can't leave their own channel; everyone else can.</summary>
    public bool CanLeave => _shell.ActiveChannel is { Role: not ChannelRole.Owner } && _shell.ActiveAccount != null && !IsLeaving;

    public bool CanCreate => !string.IsNullOrWhiteSpace(NewName) && NewName.Trim().Length <= StudioChannelsClient.MaxNameLength && !IsCreating;

    partial void OnNewNameChanged(string value)
    {
        CreateErrorKey = null;
        OnPropertyChanged(nameof(CanCreate));
    }

    partial void OnIsCreatingChanged(bool value) => OnPropertyChanged(nameof(CanCreate));

    partial void OnIsLeavingChanged(bool value) => OnPropertyChanged(nameof(CanLeave));

    /// <summary>The channel's public page: its @handle short link, else its id.</summary>
    public static string? ViewLink(StudioChannel channel, string shortLinkHost, string language) =>
        !string.IsNullOrEmpty(channel.Handle) ? ShortLinks.ChannelHandle(channel.Handle!, shortLinkHost, language) : ShortLinks.ChannelId(channel.Id, shortLinkHost, language);

    /// <summary>Creates a channel named <see cref="NewName"/>, reloads the list and opens it. True when created.</summary>
    public async Task<bool> CreateAsync()
    {
        if (!CanCreate) return false;
        IsCreating = true;
        CreateErrorKey = null;
        CreateErrorMax = null;
        try
        {
            var id = await _api.CreateChannelAsync(NewName.Trim());
            NewName = "";
            await _shell.RetryAsync();
            if (_shell.Channels.FirstOrDefault(c => c.Id == id) is { } created) _shell.SelectChannel(created);
            return true;
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
            return false;
        }
        catch (StudioApiException ex)
        {
            Logger.Warn("channel was not created", ex);
            CreateErrorMax = ex.Code == "channel_limit" ? ex.MaxChannels : null;
            CreateErrorKey = ex.Code == "terms_required" ? "studio.channelActions.termsRequired"
                : ex.Code == "channel_limit" ? (ex.MaxChannels == null ? "studio.channelActions.channelLimitReached" : "studio.channelActions.channelLimit")
                : ex.Status == 409 ? "studio.channelActions.nameTaken"
                : "studio.channelActions.createFailed";
            return false;
        }
        catch (Exception ex) when (ex is RateLimitedException or OperationCanceledException)
        {
            Logger.Warn("channel was not created", ex);
            CreateErrorKey = "studio.channelActions.createFailed";
            return false;
        }
        finally
        {
            IsCreating = false;
        }
    }

    /// <summary>Leaves the active channel after asking; Studio then opens another channel (or "No channel yet").</summary>
    public async Task LeaveAsync()
    {
        if (!CanLeave || _shell.ActiveChannel is not { } channel || _shell.ActiveAccount is not { } account) return;
        if (!await Confirm("studio.switcher.leaveConfirm", new object[] { channel.Name })) return;
        IsLeaving = true;
        LeaveErrorKey = null;
        try
        {
            await _api.LeaveChannelAsync(channel.Id, account.UserId);
            await _shell.RetryAsync();
        }
        catch (AuthRequiredException)
        {
            _shell.ReportAuthRequired();
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException or OperationCanceledException)
        {
            Logger.Warn("leaving the channel failed", ex);
            LeaveErrorKey = "studio.switcher.leaveFailed";
        }
        finally
        {
            IsLeaving = false;
        }
    }
}
