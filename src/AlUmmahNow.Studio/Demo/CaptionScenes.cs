#if DEMO_HOOKS
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Captions;

namespace AlUmmahNow.Studio.Demo;

/// <summary>
/// The Captions page's CI frames beside its list: <c>captions-editor</c> (the published Arabic version), <c>captions-all</c>
/// (every Arabic version), <c>captions-menu</c> (what can be done with one), <c>captions-translate</c> (the form filled in),
/// <c>captions-publish</c> (another version put in front of viewers), <c>captions-delete</c> (the question before one goes),
/// <c>captions-runs</c> (under way and failed) and <c>captions-old</c> (a server without versions).
/// </summary>
public static class CaptionScenes
{
    /// <summary>The version whose menu and editor the frames open.</summary>
    public static CaptionVersion? Subject(CaptionsViewModel vm) => vm.Versions.FirstOrDefault(v => v is { Language: "ar", Published: true });

    /// <summary>The newest Arabic version, which viewers do not see: the frames publish it, or ask to delete it.</summary>
    public static CaptionVersion? Newest(CaptionsViewModel vm) =>
        vm.Versions.Where(v => v is { Language: "ar", State: CaptionVersionState.Ready, Published: false }).MaxBy(v => v.Number);

    public static async Task RunAsync(CaptionsViewModel vm, string scene)
    {
        switch (scene)
        {
            case "captions-editor" when Subject(vm) is { } version:
                await vm.OpenAsync(version);
                break;
            case "captions-all":
                vm.ToggleExpanded("ar");
                break;
            case "captions-translate":
                vm.Translate.Open(Subject(vm));
                vm.Translate.Toggle("ur", true);
                vm.Translate.Toggle("tr", true);
                break;
            case "captions-publish" when Newest(vm) is { } version:
                await vm.PublishAsync(version);
                break;
            case "captions-runs":
                vm.Video = vm.Videos.First(v => v.Id == DemoCaptions.Runs);
                break;
            case "captions-old":
                vm.Video = vm.Videos.First(v => v.Id == DemoCaptions.OldServer);
                break;
        }
    }

    public static bool Ok(CaptionsViewModel vm, string scene) => vm is { ErrorKey: null, IsLoading: false } && scene switch
    {
        "captions-editor" => vm.Editor != null,
        "captions-all" => vm.IsExpanded("ar") && vm.Groups.Any(g => g.Language == "ar" && g.Versions.Count == 4),
        "captions-translate" => vm.Translate is { IsOpen: true, Total: 22, CanTranslate: true },
        "captions-publish" => vm.NoticeKey == "studio.captions.editor.published" && Subject(vm)?.Number == 4,
        "captions-runs" => vm.Versions.Count(v => v.State == CaptionVersionState.InProgress) == 2 && vm.Versions.Count(v => v.State == CaptionVersionState.Failed) == 2,
        "captions-old" => vm.Versions.Count == 2 && vm.Versions.All(v => v.IsDraft),
        _ => vm.Groups.Count == 3 && vm.CanTranslate,
    };
}
#endif
