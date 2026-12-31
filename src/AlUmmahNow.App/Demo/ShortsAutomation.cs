#if DEMO_HOOKS
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.CoreBridge;

namespace AlUmmahNow.App.Demo
{
    /// <summary>What a window lets the scenes of the tall player do and see.</summary>
    public interface IShortsStage
    {
        /// <summary>How far down the page is, in the window's own units.</summary>
        double PageOffset { get; set; }

        bool AreShortActionsOpen { get; }

        /// <summary>The page is one that was left and come back to, not one that was drawn anew.</summary>
        bool IsPageKept { get; }

        void OpenShortActions();
    }

    /// <summary>
    /// The tall player's scenarios of CI (<c>AUN_AUTOMATION</c>): <c>shorts-player</c> is a Short amid others,
    /// <c>shorts-more</c> has More open, <c>shorts-playlist</c> is the last of a playlist, <c>shorts-error</c> cannot
    /// load, and <c>shorts-back</c> is Home after a Short that was opened from further down.
    /// </summary>
    public static class ShortsAutomation
    {
        private const double Down = 180;

        /// <summary>The scene ends with a Short that plays.</summary>
        public static bool Plays(string automation) => automation is "shorts-player" or "shorts-more" or "shorts-playlist";

        public static Route? RouteOf(string automation, string shorts, string playlist, string language)
        {
            var items = DemoShorts.Items(null, language);
            return automation switch
            {
                "shorts-player" or "shorts-more" or "blocks-ask" or "blocks-done" or "blocks-report" => new Route.PlaybackQueue(new LocalizedText(shorts), items, DemoShorts.Playable, true),
                "shorts-playlist" => new Route.PlaybackQueue(new LocalizedText(playlist),
                    new[] { new ViewerSearchItem("video", FixtureMediaCatalog.VideoId, new LocalizedText(playlist), null), items[DemoShorts.Playable] }, 1, false),
                "shorts-error" => new Route.PlaybackQueue(new LocalizedText(shorts),
                    new[] { items[0], new ViewerSearchItem("video", "demo-short-gone", items[1].Title, null, true), items[DemoShorts.Playable] }, 1, true),
                _ => null,
            };
        }

        public static async Task ActAsync(string automation, HomeShortsViewModel shorts, Navigator navigator, IShortsStage stage)
        {
            if (automation == "shorts-more")
            {
                await Task.Delay(3_000);
                stage.OpenShortActions();
            }

            if (automation != "shorts-back") return;
            await Task.Delay(2_000);
            stage.PageOffset = Down;
            await Task.Delay(500);
            shorts.Open(shorts.Cards[DemoShorts.Playable]);
            await Task.Delay(1_500);
            navigator.Back();
        }

        /// <summary>Whether the page is what the scenario asks for; null when it is none of these.</summary>
        public static bool? Passed(string automation, Navigator navigator, IShortsStage stage, WatchViewModel? watch) => automation switch
        {
            "shorts-player" or "shorts-playlist" => !stage.AreShortActionsOpen,
            "shorts-more" => stage.AreShortActionsOpen,
            "shorts-error" => watch?.State == LoadState.Error,
            "shorts-back" => navigator.Current is Route.Home && watch == null && stage.IsPageKept && Math.Abs(stage.PageOffset - Down) < 2,
            _ => null,
        };
    }
}
#endif
