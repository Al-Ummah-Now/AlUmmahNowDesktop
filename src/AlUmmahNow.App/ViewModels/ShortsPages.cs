using System.Threading;
using System.Threading.Tasks;
using AlUmmahNow.CoreBridge;

namespace AlUmmahNow.App.ViewModels
{
    internal static class ShortsPages
    {
        /// <summary>How many pages without anything are passed at one time.</summary>
        internal const int Most = 5;

        /// <summary>
        /// The next Shorts there are. The server leaves the blocked channels out of a page it has already cut, so one can
        /// come back empty with more after it.
        /// </summary>
        internal static async Task<ViewerSearchPage> NextAsync(IViewerCollectionsClient client, string? after, CancellationToken cancellationToken)
        {
            for (var asked = 1; ; asked++)
            {
                var page = await client.ShortsAsync(after, cancellationToken);
                if (page.Items.Count > 0 || string.IsNullOrEmpty(page.NextCursor) || page.NextCursor == after || asked == Most) return page;
                after = page.NextCursor;
            }
        }
    }
}
