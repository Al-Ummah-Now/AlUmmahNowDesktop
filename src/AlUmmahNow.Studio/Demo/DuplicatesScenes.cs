#if DEMO_HOOKS
using AlUmmahNow.Studio.Duplicates;

namespace AlUmmahNow.Studio.Demo;

/// <summary>
/// Studio › Content › Duplicates review and CI scenes (shared by Linux and Windows).
/// </summary>
public static class DuplicatesScenes
{
    public static bool Is(string scene) =>
        scene is "duplicates" or "duplicates-compare" or "duplicates-bulk" or "duplicates-bulk-empty"
            or "duplicates-trash" or "duplicates-job" or "duplicates-empty" or "duplicates-error";

    public static async Task RunAsync(DuplicatesViewModel vm, DemoDuplicatesApi? demo, string scene)
    {
        for (var i = 0; i < 60 && vm.IsLoadingGroups; i++) await Task.Delay(100);

        switch (scene)
        {
            case "duplicates-compare":
                if (vm.Groups.Count == 0) await vm.LoadGroupsAsync();
                if (vm.Groups.FirstOrDefault() is { } first)
                {
                    await vm.OpenGroupAsync(first.Id);
                    var removable = vm.SelectedGroup?.Members.FirstOrDefault(m => vm.CanSelectForRemoval(m.Id));
                    if (removable != null) vm.ToggleRemoveSelection(removable.Id);
                }
                break;

            case "duplicates-bulk":
                if (vm.Groups.Count == 0) await vm.LoadGroupsAsync();
                await vm.OpenBulkPreviewAsync();
                break;

            case "duplicates-bulk-empty":
                if (demo != null) demo.ZeroBulkMatch = true;
                if (vm.Groups.Count == 0) await vm.LoadGroupsAsync();
                await vm.OpenBulkPreviewAsync();
                break;

            case "duplicates-trash":
                await vm.SetTabAsync(DuplicatesTab.Trash);
                break;

            case "duplicates-job":
                if (vm.Groups.Count == 0) await vm.LoadGroupsAsync();
                break;

            case "duplicates-empty":
                await vm.LoadGroupsAsync();
                break;

            case "duplicates-error":
                if (!vm.GroupsLoadFailed)
                {
                    if (demo != null) demo.FailNextList = true;
                    await vm.LoadGroupsAsync();
                }
                break;

            default:
                if (vm.Groups.Count == 0) await vm.LoadGroupsAsync();
                break;
        }
    }

    public static bool Ok(DuplicatesViewModel vm, string scene) => scene switch
    {
        "duplicates-compare" => vm.SelectedGroup != null && vm.SelectedGroup.Members.Count >= 2 && vm.SelectedRemoveCount >= 1,
        "duplicates-bulk" => vm.IsBulkPreviewOpen && vm.BulkPreview is { HasMatches: true },
        "duplicates-bulk-empty" => vm.IsBulkPreviewOpen && vm.BulkPreview is { HasMatches: false } && !vm.CanConfirmBulkRemove,
        "duplicates-trash" => vm.Tab == DuplicatesTab.Trash && vm.TrashItems.Count >= 1,
        "duplicates-job" => vm.HasActiveJobs && vm.FailedJob != null,
        "duplicates-empty" => vm.IsGroupsEmpty,
        "duplicates-error" => vm.GroupsLoadFailed && !string.IsNullOrEmpty(vm.ErrorKey),
        _ => vm.Groups.Count >= 2 && vm.LastScannedAt != null,
    };
}
#endif
