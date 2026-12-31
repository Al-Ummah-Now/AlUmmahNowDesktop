#if DEMO_HOOKS
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Logging;

namespace AlUmmahNow.App.Demo
{
    /// <summary>What a window lets the scenes of the tall player do and see.</summary>
    public interface IShortsStage
    {
        /// <summary>How far down the page is, in the window's own units.</summary>
        double PageOffset { get; set; }

        /// <summary>How far Home's row of Shorts is from its first card.</summary>
        double RowOffset { get; set; }

        /// <summary>Where that row stands in the window's view of the page.</summary>
        double RowTop { get; }

        /// <summary>Asks what is live now, as the window does by itself.</summary>
        Task AskLiveAsync();

        bool AreShortActionsOpen { get; }

        /// <summary>What Comments opens is there.</summary>
        bool AreShortCommentsOpen { get; }

        /// <summary>The page is one that was left and come back to, not one that was drawn anew.</summary>
        bool IsPageKept { get; }

        /// <summary>Does nothing while the button is not there.</summary>
        void OpenShortActions();

        void OpenShortComments();
    }

    /// <summary>
    /// The tall player's scenarios of CI (<c>AUN_AUTOMATION</c>): <c>shorts-player</c> is a Short amid others,
    /// <c>shorts-more</c> has More open, <c>shorts-comments</c> the comments, <c>shorts-playlist</c> is the last of a playlist, <c>shorts-error</c> cannot
    /// load, and <c>shorts-back</c> is Home after a Short that was opened from further down and along the row, and the next one.
    /// <c>home-live</c> is Home while its live row comes and goes, under what is read and over it.
    /// </summary>
    public static class ShortsAutomation
    {
        private const double Down = 180, Along = 240;

        /// <summary>The scene ends with a Short that plays.</summary>
        public static bool Plays(string automation) => automation is "shorts-player" or "shorts-more" or "shorts-comments" or "shorts-playlist";

        public static Route? RouteOf(string automation, string shorts, string playlist, string language)
        {
            var items = DemoShorts.Items(null, language);
            return automation switch
            {
                "shorts-player" or "shorts-more" or "shorts-comments" or "blocks-ask" or "blocks-done" or "blocks-report" => new Route.PlaybackQueue(new LocalizedText(shorts), items, DemoShorts.Playable, true),
                "shorts-playlist" => new Route.PlaybackQueue(new LocalizedText(playlist),
                    new[] { new ViewerSearchItem("video", FixtureMediaCatalog.VideoId, new LocalizedText(playlist), null), items[DemoShorts.Playable] }, 1, false),
                "shorts-error" => new Route.PlaybackQueue(new LocalizedText(shorts),
                    new[] { items[0], new ViewerSearchItem("video", "demo-short-gone", items[1].Title, null, true), items[DemoShorts.Playable] }, 1, true),
                _ => null,
            };
        }

        public static async Task ActAsync(string automation, HomeShortsViewModel shorts, Navigator navigator, IShortsStage stage)
        {
            // As soon as the button is there, and again if the page was drawn anew and closed it
            for (var i = 0; i < 20 && (automation is "shorts-more" or "shorts-comments"); i++)
            {
                await Task.Delay(250);
                if (automation == "shorts-more" && !stage.AreShortActionsOpen) stage.OpenShortActions();
                if (automation == "shorts-comments" && !stage.AreShortCommentsOpen) stage.OpenShortComments();
            }

            if (automation == "home-live") _liveRow = await LiveRowAsync(stage);
            if (automation != "shorts-back") return;
            await Task.Delay(2_000);
            stage.PageOffset = Down;
            stage.RowOffset = Along;
            await Task.Delay(500);
            shorts.Open(shorts.Cards[DemoShorts.Playable]);
            await Task.Delay(1_000);
            if (navigator.Current is Route.PlaybackQueue queue) navigator.Replace(queue.At(queue.Index + 1));
            await Task.Delay(700);
            navigator.Back();
        }

        /// <summary>What moved that should have stayed; null while it is being tried.</summary>
        private static string? _liveRow;

        private static async Task<string> LiveRowAsync(IShortsStage stage)
        {
            var wrong = new List<string>();
            await Task.Delay(1_800);
            // The row is under what is read: nothing moves
            await GoTo(50);
            foreach (var isOn in new[] { true, false })
            {
                await Turn(isOn);
                if (Math.Abs(stage.PageOffset - 50) > 2) wrong.Add($"below on={isOn} offset={(int)stage.PageOffset}");
            }

            // Over it, also at the very end of the page: what is read stays where it is in the window
            foreach (var place in new[] { 700d, 100_000d })
                foreach (var isOn in new[] { true, false })
                {
                    if (isOn || place > 700) await GoTo(place);
                    var (offset, top) = (stage.PageOffset, stage.RowTop);
                    await Turn(isOn);
                    if (Math.Abs(stage.RowTop - top) > 2 || Math.Abs(stage.PageOffset - offset) < 100)
                        wrong.Add($"above {(int)place} on={isOn} offset={(int)offset}>{(int)stage.PageOffset} top={(int)top}>{(int)stage.RowTop}");
                }

            Log.For("automation").Info($"LIVE ROW wrong='{string.Join("; ", wrong)}'");
            return string.Join("; ", wrong);

            Task GoTo(double place)
            {
                stage.PageOffset = place;
                return Task.Delay(150);
            }

            async Task Turn(bool isOn)
            {
                DemoLiveClient.IsOnAir = isOn;
                await stage.AskLiveAsync();
                await Task.Delay(450);
            }
        }

        /// <summary>Whether the page is what the scenario asks for; null when it is none of these.</summary>
        public static bool? Passed(string automation, Navigator navigator, IShortsStage stage, WatchViewModel? watch) => automation switch
        {
            "shorts-player" or "shorts-playlist" => !stage.AreShortActionsOpen,
            "shorts-more" => stage.AreShortActionsOpen,
            "shorts-comments" => stage.AreShortCommentsOpen,
            "home-live" => _liveRow == "",
            "shorts-error" => watch?.State == LoadState.Error,
            "shorts-back" => navigator.Current is Route.Home && watch == null && stage.IsPageKept && Math.Abs(stage.PageOffset - Down) < 2 && Math.Abs(stage.RowOffset - Along) < 2,
            _ => null,
        };
    }
}
#endif
