using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AlUmmahNow.CoreBridge;

namespace AlUmmahNow.App.Demo
{
    internal sealed class DemoViewerSearchClient : IViewerSearchClient, IViewerExploreClient
    {
        private static ViewerSearchItem Item(string type, string id, string en, string ar,
            bool shortVideo = false, long? views = null) => new(type, id,
                new LocalizedText(en, new Dictionary<string, string> { ["ar"] = ar }), null, shortVideo, views);

        private static readonly ViewerSearchItem[] Items =
        {
            Item("video", "demo-01", "Morning recitation", "تلاوة الصباح", views: 18400),
            Item("channel", "demo-channel", "Recitation and reflection", "تلاوة وتدبر"),
            Item("playlist", "demo-playlist", "Selected recitations", "تلاوات مختارة"),
            Item("video", "demo-02", "A minute of recitation", "دقيقة من التلاوة", shortVideo: true, views: 1245000)
        };

        public Task<ViewerExplorePage> ExploreAsync(string? language, CancellationToken cancellationToken) =>
            Task.FromResult(new ViewerExplorePage(
                new[] { new ExploreCategory("quran_recitation", Item("category", "quran_recitation",
                    "Quran recitation", "تلاوة القرآن").Title, 2400) },
                new[] { new ExploreRail(Item("rail", "seasonal", "Seasonal recitations", "تلاوات الموسم").Title,
                    new[] { Items[0] }) }, new[] { Items[1] }));

        public Task<ExploreTrending> TrendingAsync(string? language, CancellationToken cancellationToken) =>
            Task.FromResult(new ExploreTrending("new_this_week", new[] { Items[3] }));

        public Task<ViewerSearchPage> SearchAsync(ViewerSearchQuery query, CancellationToken cancellationToken) =>
            Task.FromResult(new ViewerSearchPage(Items, null));

        public Task<IReadOnlyList<ViewerSearchItem>> SuggestAsync(string text, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ViewerSearchItem>>(Items);
    }
}
