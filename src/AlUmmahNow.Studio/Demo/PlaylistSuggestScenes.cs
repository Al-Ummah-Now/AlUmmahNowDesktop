#if DEMO_HOOKS
using AlUmmahNow.CoreBridge.PlaylistSuggest;
using AlUmmahNow.Studio.Playlists;

namespace AlUmmahNow.Studio.Demo;

/// <summary>
/// Studio › Playlists › Suggested review and CI scenes (wiki AUN-PLAYLIST-SUGGEST; shared by Linux and Windows):
/// the list, one suggestion in review, the notice after creating it, Not now, a running scan, empty and error.
/// The picker's Suggested rows show in the existing <c>playlists-picker</c> scene.
/// </summary>
public static class PlaylistSuggestScenes
{
    public static readonly IReadOnlyList<string> All = new[]
    {
        "playlists-suggested", "playlists-suggested-review", "playlists-suggested-created", "playlists-suggested-notnow",
        "playlists-suggested-scan", "playlists-suggested-empty", "playlists-suggested-error",
    };

    public static bool Is(string scene) => All.Contains(scene);

    public static async Task<bool> RunAsync(PlaylistsViewModel vm, string scene)
    {
        await vm.LoadAsync();
        await vm.LoadSuggestionCountAsync();
        if (vm.OpenSuggested() is not { } s) return false;
        for (var i = 0; i < 60 && s.IsLoading; i++) await Task.Delay(100);

        switch (scene)
        {
            case "playlists-suggested-review":
            case "playlists-suggested-created":
                if (s.Items.FirstOrDefault() is not { } first) return false;
                await s.ReviewAsync(first.Id);
                if (s.Review is not { } review) return false;
                // Untick the draft, so the frame shows both states and the count follows.
                if (review.Members.FirstOrDefault(m => m.IsDraft) is { } draft) s.ToggleMember(draft.Id);
                if (scene == "playlists-suggested-created") await s.CreateAsync();
                break;
            case "playlists-suggested-notnow":
                await s.SetStatusAsync(PlaylistSuggestionStatus.Dismissed);
                break;
            case "playlists-suggested-scan":
                _ = s.FindAsync();
                for (var i = 0; i < 30 && !s.IsScanning; i++) await Task.Delay(100);
                break;
        }
        return Ok(vm, scene);
    }

    public static bool Ok(PlaylistsViewModel vm, string scene)
    {
        if (vm.Suggested is not { } s) return false;
        return scene switch
        {
            "playlists-suggested-review" => s.Review != null && s.TickedCount == s.Review.Members.Count - 1,
            "playlists-suggested-created" => s.Created != null && s.Review == null,
            "playlists-suggested-notnow" => s.Status == PlaylistSuggestionStatus.Dismissed && s.Items.Count >= 1,
            "playlists-suggested-scan" => s.IsScanning,
            "playlists-suggested-empty" => s.IsEmpty,
            "playlists-suggested-error" => s.LoadFailed,
            _ => s.Items.Count >= 2 && s.LastScannedAt != null,
        };
    }
}
#endif
