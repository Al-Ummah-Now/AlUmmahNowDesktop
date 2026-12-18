using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AlUmmahNow.CoreBridge;

namespace AlUmmahNow.App.Demo
{
    internal sealed class DemoViewerSearchClient : IViewerSearchClient, IViewerExploreClient, IViewerBrowseClient
    {
        private static ViewerSearchItem Item(string type, string id, string en, string ar,
            bool shortVideo = false, long? views = null) => new(type, id,
                new LocalizedText(en, new Dictionary<string, string> { ["ar"] = ar }), null, shortVideo, views);

        private static readonly ViewerSearchItem[] Fixtures =
        {
            Item("video", "demo-v1", "Surah Al-Mulk, full recitation", "سورة الملك كاملة", views: 18400),
            Item("channel", "demo-channel", "Recitation and reflection", "تلاوة وتدبر"),
            Item("playlist", "demo-playlist", "Selected recitations", "تلاوات مختارة"),
            Item("video", "demo-v4", "The meaning of Al-Fatiha", "معاني سورة الفاتحة", shortVideo: true, views: 1245000)
        };

        private readonly ViewerSearchItem[] Items;

        public DemoViewerSearchClient(string? folder, string? language)
        {
            Items = Fixtures.Select((item, index) =>
            {
                if (string.IsNullOrEmpty(folder) || item.Type != "video") return item;
                var path = Path.Combine(folder!, "thumb-" + (index == 0 ? "1" : "4")
                    + (language == "ar" ? ".ar.jpg" : ".jpg"));
                return File.Exists(path) ? item with { ThumbnailUrl = new Uri(Path.GetFullPath(path)).AbsoluteUri } : item;
            }).ToArray();
        }

        public Task<ViewerExplorePage> ExploreAsync(string? language, CancellationToken cancellationToken) =>
            Task.FromResult(new ViewerExplorePage(
                new[] { new ExploreCategory("quran_recitation", Item("category", "quran_recitation",
                    "Quran recitation", "تلاوة القرآن").Title, 2400) },
                new[] { new ExploreRail(Item("rail", "seasonal", "Seasonal recitations", "تلاوات الموسم").Title,
                    new[] { Items[0] }) }, new[] { Items[1] }));

        public Task<ExploreTrending> TrendingAsync(string? language, CancellationToken cancellationToken) =>
            Task.FromResult(new ExploreTrending("new_this_week", new[] { Items[3] }));

        public Task<ViewerChannel> ChannelAsync(string id, CancellationToken cancellationToken) =>
            Task.FromResult(new ViewerChannel(Items[1], new LocalizedText(""), new[]
            {
                new ViewerChannelTab("videos", new LocalizedText("")),
                new ViewerChannelTab("shorts", new LocalizedText("")),
                new ViewerChannelTab("playlists", new LocalizedText(""))
            }));

        public Task<ViewerSearchPage> ChannelItemsAsync(string id, string section, string? cursor, CancellationToken cancellationToken) =>
            Task.FromResult(new ViewerSearchPage(new[] { Items[section == "shorts" ? 3 : section == "playlists" ? 2 : 0] }, null));

        public Task<ViewerSearchPage> SubscriptionsAsync(string? cursor, CancellationToken cancellationToken) =>
            Task.FromResult(new ViewerSearchPage(new[] { Items[0] }, null));

        public Task<ViewerSearchPage> SearchAsync(ViewerSearchQuery query, CancellationToken cancellationToken) =>
            Task.FromResult(new ViewerSearchPage(Items, null));

        public Task<IReadOnlyList<ViewerSearchItem>> SuggestAsync(string text, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ViewerSearchItem>>(Items);
    }
}
