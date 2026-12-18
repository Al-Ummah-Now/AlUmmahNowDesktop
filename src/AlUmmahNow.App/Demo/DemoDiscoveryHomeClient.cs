#if DEMO_HOOKS
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AlUmmahNow.CoreBridge;

namespace AlUmmahNow.App.Demo
{
    internal sealed class DemoDiscoveryHomeClient : IDiscoveryHomeClient
    {
        private readonly ICatalogClient _catalog;

        public DemoDiscoveryHomeClient(ICatalogClient catalog) => _catalog = catalog;

        public async Task<IReadOnlyList<DiscoveryHomeRail>> HomeRailsAsync(string language, CancellationToken cancellationToken)
        {
            var newest = await _catalog.ListVideosAsync(new VideoQuery { Limit = 12, Sort = VideoSort.Date }, cancellationToken);
            var popular = await _catalog.ListVideosAsync(new VideoQuery { Limit = 12, Sort = VideoSort.Views }, cancellationToken);
            return new[]
            {
                new DiscoveryHomeRail("trending", "new_this_week", null, new LocalizedText(""), newest.Items.Skip(1).ToArray()),
                new DiscoveryHomeRail("popular", "featured", null, new LocalizedText(""), popular.Items)
            };
        }
    }
}
#endif
