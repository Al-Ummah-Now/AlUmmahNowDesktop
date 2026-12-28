#if DEMO_HOOKS
using AlUmmahNow.Studio.YoutubeImport;

namespace AlUmmahNow.Studio.Demo;

/// <summary>
/// The Move from YouTube review scenes, the same on both platforms: where the import stands comes from
/// <see cref="DemoYoutubeImport"/>; these steps are what the creator does on the page before the frame.
/// </summary>
public static class YoutubeImportScenes
{
    public static readonly IReadOnlyList<string> All = new[]
    {
        "youtube", "youtube-browser", "youtube-listing", "youtube-pick", "youtube-files", "youtube-review", "youtube-import", "youtube-terms", "youtube-done", "youtube-csv-failed", "youtube-cancel",
    };

    /// <summary>A save scene's choice: a drive or folder that is no longer there, so the file really cannot be written.</summary>
    public static Task<string?> GoneFolder() => Task.FromResult<string?>(OperatingSystem.IsWindows() ? @"Q:\Backup\links.csv" : "/media/backup/links.csv");

    public static bool Is(string scene) => All.Contains(scene);

    /// <summary>The videos the scenes choose: all but the imported one and the last.</summary>
    private static readonly string[] Chosen = Enumerable.Range(1, 10).Select(i => "yt-item-" + i).ToArray();

    public static async Task RunAsync(YoutubeImportViewModel vm, DemoYoutubeImport demo, string scene, string folder)
    {
        for (var i = 0; i < 100 && vm.Load != ImportLoad.Ready; i++) await Task.Delay(100);
        switch (scene)
        {
            case "youtube-browser":
                await vm.ConnectAsync();
                break;
            case "youtube-pick":
                foreach (var id in Chosen.Take(4)) vm.Toggle(id);
                vm.TogglePlaylist("PLdemoKhutbahs");
                break;
            case "youtube-files" or "youtube-review":
                foreach (var id in Chosen) vm.Toggle(id);
                await vm.ToFilesAsync();
                await vm.AddFilesAsync(demo.WriteTakeout(folder));
                if (scene == "youtube-review")
                {
                    vm.ToReview();
                    if (vm.Takeout.Files.FirstOrDefault(f => f.FileName.StartsWith("Ramadan night", StringComparison.Ordinal)) is { } extra) vm.SetMatch("yt-item-10", extra);
                }

                break;
            case "youtube-import" or "youtube-terms" or "youtube-cancel":
                // After a restart: the same files picked again, and the uploads continue
                await vm.AddFilesAsync(demo.WriteTakeout(folder));
                break;
            case "youtube-csv-failed":
                await vm.SaveLinkBackCsvAsync(GoneFolder);
                break;
        }
    }

    /// <summary>The scene's state is on the page (the frame shows what it should).</summary>
    public static bool Ok(YoutubeImportViewModel vm, string scene) => vm.Load == ImportLoad.Ready && scene switch
    {
        "youtube" => vm.Step == ImportStep.Connect && vm.Current == null && !vm.IsWaitingForBrowser,
        "youtube-browser" => vm.IsWaitingForBrowser,
        "youtube-listing" => vm.Step == ImportStep.Connect && vm.Current?.Status == "listing",
        "youtube-pick" => vm.Step == ImportStep.Pick && vm.Selected.Count == 4 && vm.SelectedPlaylists.Count == 1,
        "youtube-files" => vm.Step == ImportStep.Files && vm.Takeout.Files.Count == 9 && vm.Takeout.Problems.Count == 1 && vm.Takeout.Csv.Count > 0,
        "youtube-review" => vm.Step == ImportStep.Review && ImportWizard.ReviewGroups.All(g => vm.InGroup(g).Count > 0),
        "youtube-import" or "youtube-cancel" => vm.Step == ImportStep.Import && !vm.WaitingForFiles
            && vm.Live.Values.Any(l => l.Phase == LivePhase.Uploading && l.Percent == 40) && vm.Live.Values.Any(l => l.Phase == LivePhase.Preparing),
        "youtube-terms" => vm.Step == ImportStep.Import && vm.TermsPaused,
        "youtube-done" => vm.IsDone && vm.LinkBackItems.Count > 0,
        "youtube-csv-failed" => vm.IsDone && vm.CsvMessage is { IsError: true, Args.Count: 1 },
        _ => false,
    };
}
#endif
