using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace AlUmmahNow.CoreBridge
{
    public sealed record ViewerSearchQuery(string Text, string? Type = null, string? Format = null,
        string? Sort = null, string? Category = null, string? Cursor = null, string? Language = null, string? Date = null, int Limit = 20, string? Duration = null, bool Verified = false, string? ChannelId = null);

    public sealed record ViewerSearchItem(string Type, string? Id, LocalizedText Title, string? Subtitle,
        bool IsShort = false, long? Views = null, string? ThumbnailUrl = null);

    public sealed record ViewerSearchPage(IReadOnlyList<ViewerSearchItem> Items, string? NextCursor);

    public sealed record ExploreCategory(string Value, LocalizedText Title, long Count);
    public sealed record ExploreRail(LocalizedText Title, IReadOnlyList<ViewerSearchItem> Items);
    public sealed record ViewerExplorePage(IReadOnlyList<ExploreCategory> Categories,
        IReadOnlyList<ExploreRail> Seasonal, IReadOnlyList<ViewerSearchItem> NewChannels);
    public sealed record ExploreTrending(string Label, IReadOnlyList<ViewerSearchItem> Videos);

    public interface IViewerExploreClient
    {
        Task<ViewerExplorePage> ExploreAsync(string? language, CancellationToken cancellationToken);
        Task<ExploreTrending> TrendingAsync(string? language, CancellationToken cancellationToken);
    }

    public sealed record ViewerChannelTab(string Id, LocalizedText Title);
    public sealed record ViewerChannel(ViewerSearchItem Channel, LocalizedText Description,
        IReadOnlyList<ViewerChannelTab> Tabs, string? DefaultTab = null);

    public interface IViewerBrowseClient
    {
        Task<ViewerChannel> ChannelAsync(string id, CancellationToken cancellationToken);
        Task<ViewerSearchPage> ChannelItemsAsync(string id, string section, string? cursor, CancellationToken cancellationToken);
        Task<ViewerSearchPage> SubscriptionsAsync(string? cursor, CancellationToken cancellationToken);
    }

    public interface IViewerSearchClient
    {
        Task<ViewerSearchPage> SearchAsync(ViewerSearchQuery query, CancellationToken cancellationToken);
        Task<IReadOnlyList<ViewerSearchItem>> SuggestAsync(string text, CancellationToken cancellationToken);
    }
}
