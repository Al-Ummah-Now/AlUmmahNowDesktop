using System.Collections.Concurrent;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Collaborations;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.Upload;

/// <summary>A channel to invite, as kept on disk until its video exists.</summary>
public sealed class CollaboratorPart
{
    public string ChannelId { get; set; } = "";
    public bool Analytics { get; set; }
    public string Name { get; set; } = "";
    public string NameAr { get; set; } = "";

    public string NameFor(string language) => language == "ar" && NameAr.Length > 0 ? NameAr : Name;
}

/// <summary>The channels named on every video of an upload: picked on the form, invited once each video exists.</summary>
public sealed partial class UploadsViewModel
{
    /// <summary>Times one try reads the list again because somebody saved another meanwhile.</summary>
    private const int MaxListReads = 3;

    private readonly ConcurrentDictionary<string, IReadOnlyList<CollaboratorPart>> _notInvited = new();
    private string? _collaboratorsOf;

    /// <summary>The form's Collaborators field; null while the feature is off or for a role that cannot edit videos.</summary>
    [ObservableProperty] private CollaboratorsViewModel? _collaborators;

    /// <summary>Without it the form has no Collaborators field.</summary>
    public ICollaborationsApi? CollaborationsApi
    {
        get => _collaborationsApi;
        set
        {
            _collaborationsApi = value;
            FollowCollaborators();
        }
    }

    private ICollaborationsApi? _collaborationsApi;

    private void FollowCollaborators()
    {
        var channel = _collaborationsApi != null && _shell.Features.IsOn(UserFeatures.Collaborations) && _shell.ActiveChannel is { } active && active.Can("video.edit") ? active.Id : null;
        if (channel == _collaboratorsOf) return;
        _collaboratorsOf = channel;
        NewCollaborators();
    }

    private void NewCollaborators() =>
        Collaborators = _collaboratorsOf is { } channel ? new CollaboratorsViewModel(_collaborationsApi!, channel, null, authRequired: _shell.ReportAuthRequired) : null;

    private static FinishStep? WithCollaborators(FinishStep? step, string channelId, IReadOnlyList<CollaboratorDraft>? picked)
    {
        if (picked is not { Count: > 0 }) return step;
        step ??= new FinishStep { ChannelId = channelId };
        step.Collaborators = picked.Select(d => new CollaboratorPart
        {
            ChannelId = d.Channel.Id, Analytics = d.Analytics, Name = d.Channel.Name.For("en"), NameAr = d.Channel.Name.For("ar"),
        }).ToList();
        return step;
    }

    /// <summary>
    /// Invites the picked channels. The channels the server refuses are kept by name for the upload's row; anything else that
    /// goes wrong comes back and is tried again after a pause.
    /// A save replaces the whole list, so the channels on it by then stay as they are: named on the website meanwhile, or
    /// invited by a try whose answer was lost.
    /// </summary>
    private async Task<Exception?> InviteAsync(FinishSteps steps, FinishStep step, string videoId)
    {
        if (step.Collaborators.Count == 0 || _collaborationsApi is not { } api) return null;
        var item = new CreditedItem(videoId);
        try
        {
            for (var read = 1; ; read++)
            {
                var list = await api.CollaboratorsAsync(step.ChannelId, item).ConfigureAwait(false);
                var open = list.Collaborators.Where(c => c.State is CollaborationState.Waiting or CollaborationState.Accepted)
                    .Select(c => new CollaboratorChange(c.Channel.Id, c.Analytics)).ToList();
                var missing = step.Collaborators.Where(c => open.All(o => o.ChannelId != c.ChannelId)).ToList();
                if (missing.Count == 0) break;
                try
                {
                    var answer = await api.SaveCollaboratorsAsync(step.ChannelId, item, list.Revision,
                        open.Concat(missing.Select(c => new CollaboratorChange(c.ChannelId, c.Analytics))).ToList()).ConfigureAwait(false);
                    step.NotInvited = missing.Where(c => answer.Refused.Contains(c.ChannelId)).ToList();
                    break;
                }
                catch (StudioApiException ex) when (ex.Code == "changed_elsewhere" && read < MaxListReads)
                {
                    Logger.Info("the channels of an upload changed meanwhile: read again");
                }
            }
        }
        catch (StudioApiException ex) when (ex.IsFeatureOff)
        {
            Logger.Info("invitations are off: " + ex.Message);
        }
        catch (Exception ex) when (ex is StudioApiException or RateLimitedException)
        {
            return ex;
        }

        step.Collaborators = new();
        steps.Save();
        return null;
    }

    private static bool IsOnlyInvitations(FinishStep step) =>
        step.Collaborators.Count > 0 && step.Language == null && step.Format == null && step.CommentSettings == null && step.ThumbnailFile == null
        && step.PlaylistIds.Count == 0 && step.Captions.Count == 0 && step.PublishAt == null && step.Chapters == null;

    /// <summary>The upload's invitations were not sent: its row says so and offers <see cref="InviteAgain"/>.</summary>
    public bool InvitationsFailed(string uploadId) => _steps.Get(uploadId) is { Attempts: >= MaxFinishAttempts } step && step.Collaborators.Count > 0;

    /// <summary>The channels of this upload the server would not invite.</summary>
    public IReadOnlyList<CollaboratorPart> NotInvited(string uploadId) => _notInvited.TryGetValue(uploadId, out var names) ? names
        : _steps.Get(uploadId) is { IsOnlyTimeLeft: true } step ? step.NotInvited : Array.Empty<CollaboratorPart>();

    public void InviteAgain(string uploadId)
    {
        if (!InvitationsFailed(uploadId)) return;
        _steps.Get(uploadId)!.Attempts = 0;
        _steps.Save();
        lock (_finishing) _finishing.Remove(uploadId);
        Interlocked.Exchange(ref _dirty, 1);
        Tick();
    }
}
