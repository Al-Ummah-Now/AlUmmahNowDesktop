using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace AlUmmahNow.CoreBridge
{
    public sealed record ViewerSearchQuery(string Text, string? Type = null, string? Format = null,
        string? Sort = null, string? Category = null, string? Cursor = null);

    public sealed record ViewerSearchItem(string Type, string? Id, LocalizedText Title, string? Subtitle,
        bool IsShort = false, long? Views = null);

    public sealed record ViewerSearchPage(IReadOnlyList<ViewerSearchItem> Items, string? NextCursor);

    public interface IViewerSearchClient
    {
        Task<ViewerSearchPage> SearchAsync(ViewerSearchQuery query, CancellationToken cancellationToken);
        Task<IReadOnlyList<ViewerSearchItem>> SuggestAsync(string text, CancellationToken cancellationToken);
    }
}
