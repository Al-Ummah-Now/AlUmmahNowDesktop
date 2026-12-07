#if DEMO_HOOKS
using AlUmmahNow.Studio.Customization.Design;

namespace AlUmmahNow.Studio.Demo;

/// <summary>Customization → Design's review frames, shared by the Windows and Linux views.</summary>
public static class DesignScenes
{
    /// <summary>The demo's hero block.</summary>
    public const string HeroId = "bdemohero001";

    /// <summary>
    /// design (the draft and its preview), design-block (the hero's fields open), design-colour (Nahas with a yellow
    /// that is adjusted for readability, light only), design-published (Undo publish offered), design-restore (Restore
    /// asks first), design-conflict (another window changed the draft).
    /// </summary>
    public static async Task<bool> RunAsync(DesignViewModel vm, DemoStudioDesign demo, string scene)
    {
        switch (scene)
        {
            case "design-block":
                vm.ToggleOpen(HeroId);
                return vm.OpenEntry == HeroId;
            case "design-colour":
                vm.SetTheme("nahas@1.0.0");
                vm.SetModes("light");
                vm.SetAccent("#ffcc00");
                return vm.Preview is { } p && p.Modes.Count == 1 && p.Modes[0].Clamped;
            case "design-published":
                vm.SetFont("naskh");
                await vm.PublishAsync();
                return vm.ShowPublished && vm.UndoVersion == 3 && !vm.Dirty;
            case "design-restore":
                _ = vm.RestoreAsync(2);
                await Task.Delay(300);
                return vm.View?.PublishedVersion == 3;
            case "design-conflict":
                demo.ConflictNext = true;
                vm.SetModes("dark");
                return await LayoutScenes.UntilAsync(() => vm.SaveState == DesignSave.Conflict);
            default:
                return vm.Preview != null && vm.Entries.Count == 10;
        }
    }
}
#endif
