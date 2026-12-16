using System;
using System.Collections.Generic;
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
            _token = token;
        }

        public ViewerSearchQuery Query { get; }
        public List<ViewerSearchItem> Items { get; } = new();
        public bool Loading { get; private set; }
        public bool Failed { get; private set; }
        public bool HasMore => _cursor != null;
        public event Action? Changed;

        public async Task LoadAsync()
        {
            if (Loading || _token.IsCancellationRequested) return;
            Loading = true;
            Failed = false;
            Changed?.Invoke();
            try
            {
                var page = await _search.LoadAsync(Query with { Cursor = _cursor }, _token);
                if (_token.IsCancellationRequested) return;
                Items.AddRange(page.Items);
                _cursor = page.NextCursor != _cursor ? page.NextCursor : null;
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
        }
    }
}
