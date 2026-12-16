using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AlUmmahNow.CoreBridge.Temporary
{
    public sealed class HttpViewerSearchClient : IViewerSearchClient
    {
        private readonly ICatalogClient _catalog;
        private readonly Uri _api;

        public HttpViewerSearchClient(ICatalogClient catalog, Uri api)
        {
            _catalog = catalog;
            _api = api;
        }

        public async Task<ViewerSearchPage> SearchAsync(ViewerSearchQuery query, CancellationToken cancellationToken)
        {
            using var document = await GetAsync("/api/search", cancellationToken,
                ("q", query.Text), ("type", query.Type), ("format", query.Format),
                ("sort", query.Sort), ("category", query.Category), ("cursor", query.Cursor),
                ("limit", "20")).ConfigureAwait(false);
            var root = document.RootElement;
            var items = new List<ViewerSearchItem>();
            if (!root.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
                throw new CatalogException("Invalid search response");

            foreach (var row in results.EnumerateArray())
            {
                var type = String(row, "type");
                var id = String(row, "id");
                if (type is not ("video" or "channel" or "playlist" or "post") || string.IsNullOrEmpty(id)
                    || !row.TryGetProperty(type, out var payload) || payload.ValueKind != JsonValueKind.Object)
                    continue;

                var field = type switch { "channel" or "playlist" => "name", "post" => "content", _ => "title" };
                var title = Title(payload, field, type == "playlist" ? "titleLocalized" : field + "Localized");

                var subtitle = type == "channel" ? String(payload, "handle") : String(payload, "channelName");
                var isShort = payload.TryGetProperty("isShort", out var format) && format.ValueKind == JsonValueKind.True;
                long? views = payload.TryGetProperty("views", out var count) && count.ValueKind == JsonValueKind.Number
                    && count.TryGetInt64(out var value) ? value : null;
                items.Add(new ViewerSearchItem(type, id, title, subtitle, isShort, views));
            }

            return new ViewerSearchPage(items, String(root, "nextCursor"));
        }

        public async Task<IReadOnlyList<ViewerSearchItem>> SuggestAsync(string text, CancellationToken cancellationToken)
        {
            if (text.Length > 100) text = text.Substring(0, 100);
            using var document = await GetAsync("/api/search/suggestions", cancellationToken,
                ("q", text), ("limit", "8")).ConfigureAwait(false);
            var rows = document.RootElement;
            if (rows.ValueKind == JsonValueKind.Object && rows.TryGetProperty("data", out var data)) rows = data;
            var items = new List<ViewerSearchItem>();
            if (rows.ValueKind != JsonValueKind.Array) return items;
            foreach (var row in rows.EnumerateArray())
            {
                if (String(row, "text") is not { Length: > 0 }) continue;
                items.Add(new ViewerSearchItem(String(row, "type") ?? "query", String(row, "id"),
                    Title(row, "text", "titleLocalized"), String(row, "subtitle")));
            }
            return items;
        }

        private async Task<JsonDocument> GetAsync(string path, CancellationToken cancellationToken,
            params (string Name, string? Value)[] parameters)
        {
            var query = string.Join("&", parameters.Where(p => !string.IsNullOrEmpty(p.Value))
                .Select(p => p.Name + "=" + Uri.EscapeDataString(p.Value!)));
            var url = new Uri(_api, path + "?" + query);
            return SharedHttpHelper.ParseJson(await _catalog.GetTextAsync(url.AbsoluteUri, cancellationToken).ConfigureAwait(false));
        }

        private static LocalizedText Title(JsonElement row, string field, string localized)
        {
            var translations = new Dictionary<string, string>();
            if (row.ValueKind == JsonValueKind.Object && row.TryGetProperty(localized, out var map)
                && map.ValueKind == JsonValueKind.Object)
            {
                foreach (var entry in map.EnumerateObject())
                    if (entry.Value.ValueKind == JsonValueKind.String) translations[entry.Name] = entry.Value.GetString()!;
            }
            return new LocalizedText(String(row, field) ?? "", translations);
        }

        private static string? String(JsonElement row, string field) =>
            row.ValueKind == JsonValueKind.Object && row.TryGetProperty(field, out var value)
                && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }
}
