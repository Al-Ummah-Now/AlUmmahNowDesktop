#if DEMO_HOOKS
using AlUmmahNow.App.Demo;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Collaborations;
using AlUmmahNow.Studio.Live;
using AlUmmahNow.Studio.Upload;

namespace AlUmmahNow.Studio.Demo;

/// <summary>
/// CI's frames of collaborations, the same on Linux and Windows. On Videos: <c>collab-field</c> (the Collaborators field in
/// the full editor), <c>collab-field-search</c> (channels found, one already added), <c>collab-field-refused</c> (after a
/// save with a channel that can't be invited), <c>collab-invitations</c>, <c>collab-joined</c>, <c>collab-empty</c>,
/// <c>collab-decline</c>, <c>collab-leave</c>, <c>collab-preview</c>, <c>collab-preview-waits</c> (not ready to watch) and
/// <c>collab-settings</c>. On Uploads: <c>collab-upload</c> (two channels picked for the files) and
/// <c>collab-upload-failed</c> (the invitations of an uploaded file were not sent). On General: <c>collab-general</c>. On
/// Live: <c>collab-recording</c> (the field of a finished stream). On Analytics: <c>collab-analytics</c> (a joined video's).
/// </summary>
public static class CollaborationScenes
{
    public const string Field = "collab-field";
    public const string FieldSearch = "collab-field-search";
    public const string FieldRefused = "collab-field-refused";
    public const string Invitations = "collab-invitations";
    public const string Joined = "collab-joined";
    public const string Empty = "collab-empty";
    public const string Decline = "collab-decline";
    public const string Leave = "collab-leave";
    public const string Preview = "collab-preview";
    public const string PreviewWaits = "collab-preview-waits";
    public const string Settings = "collab-settings";
    public const string Upload = "collab-upload";
    public const string UploadFailed = "collab-upload-failed";
    public const string General = "collab-general";
    public const string Analytics = "collab-analytics";
    public const string Recording = "collab-recording";

    /// <summary>The Home tab with a Collaborations section (a scene of Customization).</summary>
    public const string Layout = "layout-collaborations";

    /// <summary>The demo's video with other channels on it.</summary>
    public const string VideoId = "demo-v1";

    public static bool Is(string scene) => scene == Layout || scene.StartsWith("collab-", StringComparison.Ordinal);

    public static bool IsField(string scene) => scene is Field or FieldSearch or FieldRefused;

    /// <summary>A scene of the Videos page's Collaborations tab.</summary>
    public static bool IsTab(string scene) => scene is Invitations or Joined or Empty or Decline or Leave or Preview or PreviewWaits or Settings;

    public static bool IsUpload(string scene) => scene is Upload or UploadFailed;

    /// <summary>What the scene types in the field's search.</summary>
    public static string Query(string language) => language == "ar" ? "الدراسات" : "studi";

    /// <summary>Puts a loaded field in the scene's state.</summary>
    public static async Task RunAsync(CollaboratorsViewModel field, string scene)
    {
        if (scene == FieldRefused)
        {
            field.Add(DemoStudioCollaborations.Channel("demo-community"));
            await field.SaveAsync();
        }
        else if (scene is Upload or UploadFailed)
        {
            field.Add(DemoStudioCollaborations.Channel("demo-circle"));
            field.Add(DemoStudioCollaborations.Channel(scene == Upload ? "demo-centre" : "demo-community"));
            field.SetAnalytics("demo-circle", true);
        }
    }

    /// <summary>Two files with channels picked; for <see cref="UploadFailed"/> they are sent, and their invitations go wrong.</summary>
    public static async Task RunUploadAsync(UploadsViewModel vm, string scene)
    {
        vm.Watch(null);
        for (var i = 0; i < 100 && vm.Collaborators == null; i++) await Task.Delay(100);
        if (vm.Collaborators is not { } field) return;
        vm.ClearStaged();
        vm.FinishPause = (_, _) => Task.CompletedTask;
        var folder = Directory.CreateTempSubdirectory("aun-demo-collab-").FullName;
        var names = DemoHooks.Language == "ar" ? new[] { "لقاء الأربعاء", "أسئلة وأجوبة" } : new[] { "Wednesday talk", "Questions and answers" };
        foreach (var name in names) File.WriteAllText(Path.Combine(folder, name + ".mp4"), "demo");
        vm.AddFolder(folder, recursive: false);
        await UntilAsync(() => vm.Staged.Count == names.Length && !vm.IsChecking);
        await RunAsync(field, scene);
        if (scene == Upload) return;
        vm.Start();
        await UntilAsync(() => UploadOk(vm, scene));

        async Task UntilAsync(Func<bool> done)
        {
            for (var i = 0; i < 200 && !done(); i++)
            {
                await Task.Delay(50);
                vm.Tick();
            }
        }
    }

    public static bool UploadOk(UploadsViewModel vm, string scene) => scene == Upload
        ? vm.Staged.Count == 2 && Ok(vm.Collaborators, scene)
        : vm.Items.Any(row => vm.InvitationsFailed(row.Id)) && vm.Items.Any(row => vm.NotInvited(row.Id).Count == 1);

    /// <summary>The demo's ended stream, whose recording names other channels.</summary>
    public static async Task RunRecordingAsync(StudioLiveViewModel vm)
    {
        for (var i = 0; i < 100 && (vm.IsLoading || vm.Streams.Count == 0); i++) await Task.Delay(100);
        if (vm.Streams.FirstOrDefault(s => s.Status == CoreBridge.Studio.StudioLiveStatus.Ended && !string.IsNullOrEmpty(s.VodUrl)) is { } ended) await vm.SelectStreamAsync(ended);
    }

    /// <summary>The joined video whose channel shares its analytics.</summary>
    public static async Task<Collaboration?> SharedAsync(CollaborationsViewModel vm)
    {
        for (var i = 0; i < 100 && !vm.IsVisible; i++) await Task.Delay(100);
        await vm.ShowAsync(joined: true);
        return vm.Rows.FirstOrDefault(row => row.OpensAnalytics);
    }

    public static bool AnalyticsOk(AlUmmahNow.Studio.Analytics.AnalyticsViewModel vm) => vm is { SelectedCollaborationId: not null, IsVideoLoading: false, VideoAnalytics: not null, VideoRetention: not null };

    public static bool RecordingOk(StudioLiveViewModel vm) => vm.ShowsCollaborators && Ok(vm.Collaborators, Recording);

    public static bool Ok(CollaboratorsViewModel? field, string scene) => field is { Phase: CollaboratorsPhase.Ready } && scene switch
    {
        FieldSearch => field.Search == CollaboratorSearch.Found && field.Found.Count > 0,
        FieldRefused => field.ErrorKey != null && field.Rows.Any(r => r.State == CollaboratorState.Refused),
        Upload => field.Rows.Count == 2,
        _ => field.Rows.Count == 3,
    };

    public static bool TabOk(CollaborationsViewModel? tab, string scene) => tab is { IsVisible: true, Phase: CollaboratorsPhase.Ready } && scene switch
    {
        Joined or Leave => tab.Joined && tab.Rows.Count == 2,
        Empty => tab.Rows.Count == 0,
        _ => tab.Rows.Count == 3 && tab.Waiting == 3,
    };
}
#endif
