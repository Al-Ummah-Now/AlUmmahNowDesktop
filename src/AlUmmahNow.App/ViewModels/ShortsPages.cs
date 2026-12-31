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
        /// come back empty with more after it. An empty one with a cursor: there may be more, further on than was looked.
        /// </summary>
        internal static async Task<ViewerSearchPage> NextAsync(IViewerCollectionsClient client, string? after, CancellationToken cancellationToken)
        {
            for (var asked = 1; ; asked++)
            {
                var page = await client.ShortsAsync(after, cancellationToken);
                // The cursor that was asked with leads nowhere further
                if (string.IsNullOrEmpty(page.NextCursor) || page.NextCursor == after) return page with { NextCursor = null };
                if (page.Items.Count > 0 || asked == Most) return page;
                after = page.NextCursor;
            }
        }
    }
}
