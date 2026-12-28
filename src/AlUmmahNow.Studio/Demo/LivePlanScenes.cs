#if DEMO_HOOKS
using AlUmmahNow.Studio.Live;
using AlUmmahNow.Studio.Upload;

namespace AlUmmahNow.Studio.Demo;

/// <summary>
/// The review scenes of planning on the Live page, the same on both platforms: a stream with a start and an event tag,
/// a premiere being scheduled, a premiere's own page (its start, reminders, video and settings), and a stream's tags with
/// what its title and description have.
/// </summary>
public static class LivePlanScenes
{
    public static readonly IReadOnlyList<string> All = new[] { "live-plan", "live-premiere", "live-premiere-manage", Tags };

    public const string Tags = "live-tags";

    public static bool Is(string scene) => All.Contains(scene);

    public static async Task RunAsync(StudioLiveViewModel vm, string scene, string language, DateTimeOffset now)
    {
        for (var i = 0; i < 100 && (vm.IsLoading || vm.Streams.Count == 0); i++) await Task.Delay(100);
        switch (scene)
        {
            case "live-plan":
                vm.DraftIsPremiere = false;
                vm.DraftTitle = language == "ar" ? "بث الفجر الأسبوعي" : "Weekly dawn live stream";
                vm.DraftStart = SchedulePick.TomorrowMorning(now);
                vm.DraftEventType = "halqa";
                vm.SetDraftChat(c => c.SlowModeSeconds = 10);
                break;
            case Tags:
                vm.DraftIsPremiere = false;
                vm.DraftTitle = language == "ar" ? "خطبة الجمعة: الصبر على الصلاة" : "Friday sermon: patience in prayer";
                vm.DraftDescription = language == "ar" ? "ما جاء في فضل صلاة الفجر." : "What we learn from the Fajr prayer.";
                vm.TagField.Type("Tafsir, فقه,");
                for (var i = 0; i < 100 && vm.TagField.FromVideo.Count == 0; i++) await Task.Delay(100);
                break;
            case "live-premiere":
                vm.DraftIsPremiere = true;
                await vm.FindPremiereVideosAsync("");
                if (vm.PremiereCandidates.FirstOrDefault() is { } video) vm.ChoosePremiereVideo(video, language);
                vm.DraftStart = SchedulePick.TomorrowMorning(now).AddHours(10);
                vm.DraftEventType = "conference";
                break;
            case "live-premiere-manage":
                if (vm.Streams.FirstOrDefault(s => s.Kind == CoreBridge.Studio.StudioLiveKind.Premiere) is { } premiere) await vm.SelectStreamAsync(premiere);
                break;
        }
    }

    public static bool Ok(StudioLiveViewModel vm, string scene) => scene switch
    {
        "live-plan" => vm.ShowsStreamForm && vm.DraftStart != null && vm.DraftEventType != null,
        Tags => vm.ShowsStreamForm && vm.TagField.FromVideo.Count > 0 && vm.TagField.Offers.Count > 0,
        "live-premiere" => vm.ShowsPremiereForm && vm.PremiereVideo != null && vm.DraftStart != null,
        "live-premiere-manage" => vm.SelectedIsPremiere && vm.ShowsSettings && vm.SelectedStream?.ReminderCount > 0,
        _ => false,
    };
}
#endif
