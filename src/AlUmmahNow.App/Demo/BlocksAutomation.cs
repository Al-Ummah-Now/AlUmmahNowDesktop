#if DEMO_HOOKS
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.Services;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.CoreBridge;

namespace AlUmmahNow.App.Demo
{
    /// <summary>What a window lets the scenes of blocked channels do and see.</summary>
    public interface IBlocksStage
    {
        ViewerBlocksViewModel? Blocks { get; }

        bool IsBlocksDialogOpen { get; }

        /// <summary>How far down the page is, in the window's own units.</summary>
        double PageOffset { get; set; }

        /// <summary>As pressing Block channel in More.</summary>
        void AskBlock();

        /// <summary>As pressing Report in More.</summary>
        void AskReport();
    }

    /// <summary>
    /// The scenarios of blocked channels (<c>AUN_AUTOMATION</c>): <c>blocks-ask</c> is the question before a block,
    /// <c>blocks-done</c> the next Short after it, <c>blocks-report</c> the report of a Short, <c>blocks-settings</c> and
    /// <c>blocks-settings-empty</c> the list in Settings, and <c>blocks-channel</c> the page of a blocked channel.
    /// </summary>
    public static class BlocksAutomation
    {
        /// <summary>The scene ends with a Short that plays.</summary>
        public static bool Plays(string automation) => automation is "blocks-ask" or "blocks-done" or "blocks-report";

        /// <summary>A client that keeps nothing, and the scene's own list on this device.</summary>
        public static IViewerBlocksClient Client(string automation, string? thumbs, AppSettings settings)
        {
            settings.ViewerBlocks = automation is "blocks-settings" or "blocks-channel"
                ? new Dictionary<string, List<string>> { [""] = new List<string> { "cdemo-channel-1", "cdemo-channel-3", "udemo-person" } }
                : null;
            return new DemoViewerBlocks(thumbs);
        }

        public static Route? RouteOf(string automation) => automation switch
        {
            "blocks-settings" or "blocks-settings-empty" => new Route.Settings(),
            "blocks-channel" => new Route.Channel("demo-channel-1"),
            _ => null,
        };

        public static async Task ActAsync(string automation, AuthViewModel auth, IBlocksStage stage)
        {
            if (automation is "blocks-settings" or "blocks-settings-empty")
            {
                // The list is the last of Settings
                await Task.Delay(3_000);
                stage.PageOffset = 10_000;
                return;
            }

            if (!Plays(automation)) return;
            await Task.Delay(1_000);
            // Only who is signed in reports in the app
            if (automation == "blocks-report") await auth.SignInAsync();
            await Task.Delay(2_500);
            if (automation == "blocks-ask") stage.AskBlock();
            else if (automation == "blocks-report") stage.AskReport();
            else if (stage.Blocks is { } blocks) await blocks.BlockAsync("demo-channel-2", DemoCatalogClient.ChannelNames(2));
        }

        /// <summary>Whether the page is what the scenario asks for; null when it is none of these.</summary>
        public static bool? Passed(string automation, Navigator navigator, IBlocksStage stage) => automation switch
        {
            "blocks-ask" or "blocks-report" => stage.IsBlocksDialogOpen,
            "blocks-done" => stage.Blocks is { CanUndo: true } blocks && blocks.IsBlocked("demo-channel-2")
                && navigator.Current is Route.PlaybackQueue { IsTall: true } queue && queue.Items.All(item => !blocks.Hides(item)),
            "blocks-settings" or "blocks-channel" => stage.Blocks?.Entries.Count == 3,
            "blocks-settings-empty" => stage.Blocks?.Entries.Count == 0,
            _ => null,
        };

        private sealed class DemoViewerBlocks : IViewerBlocksClient
        {
            private static readonly LocalizedText Person = new LocalizedText("Yusuf Al-Hasan", new Dictionary<string, string> { ["en"] = "Yusuf Al-Hasan", ["ar"] = "يوسف الحسن" });

            private readonly string? _thumbs;

            public DemoViewerBlocks(string? thumbs) => _thumbs = thumbs;

            public Task<IReadOnlyList<BlockedEntry>> ListAsync(bool details, CancellationToken cancellationToken) =>
                Task.FromResult<IReadOnlyList<BlockedEntry>>(Array.Empty<BlockedEntry>());

            public Task<IReadOnlyList<string>> BlockAsync(string channelId, CancellationToken cancellationToken) =>
                Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());

            public Task UnblockAsync(string kind, string id, IReadOnlyList<string>? resubscribe, CancellationToken cancellationToken) => Task.CompletedTask;

            public Task<IReadOnlyList<BlockedEntry>> MergeAsync(IReadOnlyList<BlockedEntry> items, CancellationToken cancellationToken) => Task.FromResult(items);

            public Task<IReadOnlyList<BlockedEntry>> DetailsAsync(IReadOnlyList<BlockedEntry> items, CancellationToken cancellationToken) =>
                Task.FromResult<IReadOnlyList<BlockedEntry>>(items.Select(item => item.Kind == "user"
                    ? item with { Name = Person }
                    : item with { Name = DemoCatalogClient.ChannelNames(item.Id[item.Id.Length - 1] - '0'), AvatarUrl = item.Id.EndsWith("1", StringComparison.Ordinal) ? Picture : null }).ToArray());

            public Task ReportVideoAsync(string videoId, string reason, string? description, CancellationToken cancellationToken) => Task.CompletedTask;

            private string? Picture => _thumbs is { Length: > 0 } folder ? new Uri(Path.GetFullPath(Path.Combine(folder, "channel-avatar.jpg"))).AbsoluteUri : null;
        }
    }
}
#endif
