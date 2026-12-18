using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace AlUmmahNow.CoreBridge
{
    public sealed record DiscoveryHomeRail(string Key, string Label, string? Category, LocalizedText CategoryLabel,
        IReadOnlyList<Video> Videos);

    public interface IDiscoveryHomeClient
    {
        Task<IReadOnlyList<DiscoveryHomeRail>> HomeRailsAsync(string language, CancellationToken cancellationToken);
    }
}
