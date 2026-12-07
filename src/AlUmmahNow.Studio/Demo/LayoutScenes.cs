#if DEMO_HOOKS
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Customization;

namespace AlUmmahNow.Studio.Demo;

/// <summary>What the Layout review frames do, the same on Windows and Linux (the platform opens the dialogs).</summary>
public static class LayoutScenes
{
    public static async Task<bool> UntilAsync(Func<bool> done, int tries = 80)
    {
        for (var i = 0; i < tries && !done(); i++) await Task.Delay(50);
        return done();
    }

    /// <summary>Our series moved above Start here: Publish is offered, the order not yet published.</summary>
    public static bool Moved(SectionsViewModel vm)
    {
        var index = vm.Sections.ToList().FindIndex(s => s.Type == ChannelSectionTypes.MultiplePlaylists);
        if (index < 0) return false;
        vm.Move(index, -1);
        return vm.HasChanges;
    }

    /// <summary>Shorts shown again and Videos made the default: Save is offered.</summary>
    public static bool Tabs(TabsViewModel vm)
    {
        vm.ToggleVisibility("shorts");
        vm.SetDefault("videos");
        return vm.HasChanges && vm.DefaultTab == "videos" && vm.Tabs.First(t => t.Id == "shorts").Visible;
    }

    /// <summary>Featured channels: a title and two recommended channels picked from the most viewed.</summary>
    public static async Task<bool> FormAsync(SectionFormViewModel form, bool arabic)
    {
        form.Title = arabic ? "مشايخنا" : "Our teachers";
        var picker = form.Channels!;
        await picker.OpenAsync();
        if (!await UntilAsync(() => picker.Options.Count >= 2)) return false;
        picker.Toggle(picker.Options[0]);
        picker.Toggle(picker.Options[1]);
        return picker.Selected.Count == 2 && form.Validate();
    }

    /// <summary>Featured playlists sent without a title or a playlist: both say what's missing.</summary>
    public static async Task<bool> ErrorsAsync(SectionsViewModel vm, SectionFormViewModel form)
    {
        await form.Playlists!.OpenAsync();
        var sent = await vm.SubmitAsync(form);
        return !sent && form.ErrorOf("title") != null && form.ErrorOf("playlists") != null;
    }

    /// <summary>Start here's picked videos, the last moved up; the channel's videos listed below.</summary>
    public static async Task<bool> EditAsync(SectionFormViewModel form)
    {
        var picker = form.Videos!;
        await picker.OpenAsync();
        if (!await UntilAsync(() => picker.Options.Count > 0)) return false;
        picker.MoveUp(picker.Selected.Count - 1);
        return picker.Selected.Count == 3;
    }
}
#endif
