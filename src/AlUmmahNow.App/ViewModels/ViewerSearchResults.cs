using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AlUmmahNow.CoreBridge;

namespace AlUmmahNow.App.ViewModels
{
    public sealed class ViewerSearchResults
    {
        public static readonly (string Label, string? Type, string? Format)[] Filters =
        {
            ("all", null, null), ("video", "video", "video"), ("short", "video", "short"),
            ("channel", "channel", null), ("playlist", "playlist", null), ("post", "post", null)
        };

        private readonly ViewerSearchViewModel _search;
        private readonly CancellationToken _token;
        private string? _cursor;

        public ViewerSearchResults(ViewerSearchViewModel search, ViewerSearchQuery query, CancellationToken token)
        {
            _search = search;
            Query = query;
            Discovery = search.Discovery(token);
            _token = token;
        }

        public ViewerSearchQuery Query { get; }
        public List<ViewerSearchItem> Items { get; } = new();
        public ViewerExploreViewModel Discovery { get; }
        public IReadOnlyList<ViewerSearchItem> Channels { get; private set; } = Array.Empty<ViewerSearchItem>();
        public IReadOnlyList<ExploreCategory> Topics { get; private set; } = Array.Empty<ExploreCategory>();
        public bool Empty { get; private set; }
        public bool Filtered => Query with { Cursor = null } != Cleared;
        public ViewerSearchQuery Cleared => new ViewerSearchQuery(Query.Text, Limit: Query.Limit);
        public bool Loading { get; private set; }
        public bool Failed { get; private set; }
        public bool HasMore => _cursor != null;
        public event Action? Changed;

        public async Task LoadAsync()
        {
            if (Loading || _token.IsCancellationRequested) return;
            Empty = false;
            Channels = Array.Empty<ViewerSearchItem>();
            Topics = Array.Empty<ExploreCategory>();
            Loading = true;
            Failed = false;
            Changed?.Invoke();
            try
            {
                var page = await _search.LoadAsync(Query with { Cursor = _cursor }, _token);
                if (_token.IsCancellationRequested) return;
                Items.AddRange(page.Items);
                _cursor = page.NextCursor != _cursor ? page.NextCursor : null;
                Empty = Items.Count == 0 && !HasMore;
            }
            catch (OperationCanceledException) when (_token.IsCancellationRequested) { }
            catch (Exception e) when (e is CatalogException or OperationCanceledException)
            {
                Failed = true;
            }
            finally
            {
                Loading = false;
                if (!_token.IsCancellationRequested) Changed?.Invoke();
            }

            // Paint the explanation immediately. Explore is optional and never owns the loading or retry UI.
            if (!Empty || _token.IsCancellationRequested || _search.Explore == null) return;
            await Discovery.LoadExploreAsync(data =>
            {
                if (data == null || !Empty) return;
                Channels = data.NewChannels.Where(c => c.Type == "channel" && !string.IsNullOrWhiteSpace(c.Id)).Take(6).ToArray();
                Topics = data.Categories.Where(c => !string.IsNullOrWhiteSpace(c.Value)).Take(8).ToArray();
                if (Channels.Count + Topics.Count > 0) Changed?.Invoke();
            });
        }
    }
}
