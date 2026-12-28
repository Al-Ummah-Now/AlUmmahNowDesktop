using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Collaborations;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.Live;

/// <summary>The channels named on the recording of an ended stream, saved with the page's one Save.</summary>
public sealed partial class StudioLiveViewModel
{
    private string? _recordingOf;
    private string? _collaboratorsNoticeKey;

    /// <summary>The field of the open stream's recording; null while there is no recording to watch, and while the feature is off.</summary>
    [ObservableProperty] private CollaboratorsViewModel? _collaborators;

    [ObservableProperty] private bool _isSavingCollaborators;

    /// <summary>Without it recordings have no Collaborators field.</summary>
    public ICollaborationsApi? CollaborationsApi { get; set; }

    public bool ShowsCollaborators => Collaborators is { Phase: CollaboratorsPhase.Ready };

    private void FollowCollaborators()
    {
        var stream = CollaborationsApi != null && RecordingStatusKey == "studio.live.health.recordingReady" && _shell.Features.IsOn(UserFeatures.Collaborations)
            && _shell.ActiveChannel?.Can("video.edit") == true ? SelectedStream?.Id : null;
        if (stream == _recordingOf) return;
        _recordingOf = stream;
        _collaboratorsNoticeKey = null;
        if (stream == null)
        {
            Collaborators = null;
            return;
        }

        var field = new CollaboratorsViewModel(CollaborationsApi!, _shell.ActiveChannel!.Id, new CreditedItem(stream, IsStream: true), authRequired: _shell.ReportAuthRequired);
        field.Edited += (_, _) => _collaboratorsNoticeKey = null;
        field.PropertyChanged += (_, _) =>
        {
            if (Collaborators == field) OnPropertyChanged(nameof(ShowsCollaborators));
        };
        Collaborators = field;
        _ = field.LoadAsync();
    }

    private async Task SaveCollaboratorsAsync()
    {
        if (Collaborators is not { HasChanges: true } field) return;
        IsSavingCollaborators = true;
        try
        {
            if (await field.SaveAsync() && Collaborators == field) _collaboratorsNoticeKey = "studio.collab.settings.saved";
        }
        finally
        {
            IsSavingCollaborators = false;
        }
    }
}
