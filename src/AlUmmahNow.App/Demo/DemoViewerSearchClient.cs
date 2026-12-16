using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AlUmmahNow.CoreBridge;

namespace AlUmmahNow.App.Demo
{
    internal sealed class DemoViewerSearchClient : IViewerSearchClient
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

        public Task<ViewerSearchPage> SearchAsync(ViewerSearchQuery query, CancellationToken cancellationToken) =>
            Task.FromResult(new ViewerSearchPage(Items, null));

        public Task<IReadOnlyList<ViewerSearchItem>> SuggestAsync(string text, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ViewerSearchItem>>(Items);
    }
}
