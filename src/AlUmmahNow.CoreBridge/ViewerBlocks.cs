using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AlUmmahNow.CoreBridge
{
    /// <summary>A channel, or a person without one, that the viewer does not want to see.</summary>
    /// <param name="Kind"><c>channel</c> or <c>user</c>.</param>
    public sealed record BlockedEntry(string Kind, string Id, LocalizedText? Name = null, string? AvatarUrl = null);

    /// <summary>The account's own list of blocked channels (wiki AUN-VIEWER-BLOCKS), and a report of a video.</summary>
    public interface IViewerBlocksClient
    {
        /// <param name="details">With each one's name and picture.</param>
        Task<IReadOnlyList<BlockedEntry>> ListAsync(bool details, CancellationToken cancellationToken);

        /// <summary>The identities it ended a subscription of, for an Undo. A full list is a <see cref="CatalogException"/> with <c>IsConflict</c>.</summary>
        Task<IReadOnlyList<string>> BlockAsync(string channelId, CancellationToken cancellationToken);

        Task UnblockAsync(string kind, string id, IReadOnlyList<string>? resubscribe, CancellationToken cancellationToken);

        /// <summary>Adds what this device kept while nobody was signed in; the whole list after it.</summary>
        Task<IReadOnlyList<BlockedEntry>> MergeAsync(IReadOnlyList<BlockedEntry> items, CancellationToken cancellationToken);

        /// <summary>The names and pictures, also for someone who is not signed in.</summary>
        Task<IReadOnlyList<BlockedEntry>> DetailsAsync(IReadOnlyList<BlockedEntry> items, CancellationToken cancellationToken);

        /// <summary>To the site's moderators. A second report of the same is a <see cref="CatalogException"/> with <c>IsConflict</c>.</summary>
        Task ReportVideoAsync(string videoId, string reason, string? description, CancellationToken cancellationToken);
    }

    /// <summary>
    /// Sends the list with every read that is made without the account (<c>X-Viewer-Blocks</c>), so that the server leaves
    /// blocked channels out of its lists. An account's list can be longer than that carries: then the account's token goes
    /// with it, and the server reads the list itself. Nothing here keeps an answer, so none reaches another account.
    /// </summary>
    public sealed class ViewerBlocksHandler : DelegatingHandler
    {
        public const string Header = "X-Viewer-Blocks";

        /// <summary>The most entries that the server reads.</summary>
        public const int Most = 50;

        private readonly Uri _api;

        public ViewerBlocksHandler(Uri api, HttpMessageHandler inner) : base(inner) => _api = api;

        /// <summary>The list as it is now, newest first.</summary>
        public Func<IReadOnlyList<BlockedEntry>>? Blocks { get; set; }

        /// <summary>The account's token; null for a guest.</summary>
        public Func<CancellationToken, Task<string?>>? Token { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Get && request.Headers.Authorization == null
                && request.RequestUri is { } uri && uri.Scheme == _api.Scheme && uri.Host == _api.Host && uri.Port == _api.Port
                && Blocks?.Invoke() is { Count: > 0 } blocks)
            {
                // Also beside the token, for a server that does not take it
                request.Headers.TryAddWithoutValidation(Header, Encode(blocks));
                if (blocks.Count > Most && await TokenAsync(cancellationToken).ConfigureAwait(false) is { Length: > 0 } token)
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }

            return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }

        private async Task<string?> TokenAsync(CancellationToken cancellationToken)
        {
            if (Token == null) return null;
            try { return await Token(cancellationToken).ConfigureAwait(false); }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                // With the header alone: the newest fifty
                return null;
            }
        }

        /// <summary><c>c</c> and a channel's id, or <c>u</c> and a person's, joined with a dot.</summary>
        public static string Encode(IEnumerable<BlockedEntry> blocks) =>
            string.Join(".", blocks.Where(b => IsId(b.Id)).Take(Most).Select(b => (b.Kind == "user" ? "u" : "c") + b.Id));

        internal static bool IsId(string id) =>
            id.Length is > 0 and <= 128 && id.All(c => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_');
    }
}

namespace AlUmmahNow.CoreBridge.Temporary
{
    public sealed class HttpViewerBlocksClient : IViewerBlocksClient
    {
        private const string Path = "/api/blocked-channels";

        private readonly HttpClient _http;
        private readonly Uri _api;
        private readonly IAuthSession _auth;

        public HttpViewerBlocksClient(HttpClient http, Uri api, IAuthSession auth)
        {
            _http = http;
            _api = api;
            _auth = auth;
        }

        public async Task<IReadOnlyList<BlockedEntry>> ListAsync(bool details, CancellationToken cancellationToken)
        {
            using var answer = await SendAsync(HttpMethod.Get, details ? Path + "?details=true" : Path, null, cancellationToken).ConfigureAwait(false);
            return Entries(answer);
        }

        public async Task<IReadOnlyList<string>> BlockAsync(string channelId, CancellationToken cancellationToken)
        {
            using var answer = await SendAsync(HttpMethod.Post, Path, JsonSerializer.Serialize(new { kind = "channel", id = channelId }), cancellationToken).ConfigureAwait(false);
            return answer.RootElement.TryGetProperty("unsubscribed", out var list) && list.ValueKind == JsonValueKind.Array
                ? list.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()!).ToArray()
                : Array.Empty<string>();
        }

        public async Task UnblockAsync(string kind, string id, IReadOnlyList<string>? resubscribe, CancellationToken cancellationToken)
        {
            var path = Path + "/" + (kind == "user" ? "user" : "channel") + "/" + SharedHttpHelper.SafePathSegment(id, nameof(id));
            if (resubscribe is { Count: > 0 }) path += "?resubscribe=" + Uri.EscapeDataString(string.Join(",", resubscribe));
            using var answer = await SendAsync(HttpMethod.Delete, path, null, cancellationToken).ConfigureAwait(false);
        }

        public async Task<IReadOnlyList<BlockedEntry>> MergeAsync(IReadOnlyList<BlockedEntry> items, CancellationToken cancellationToken)
        {
            using var answer = await SendAsync(HttpMethod.Post, Path + "/merge", Items(items), cancellationToken).ConfigureAwait(false);
            return Entries(answer);
        }

        public async Task<IReadOnlyList<BlockedEntry>> DetailsAsync(IReadOnlyList<BlockedEntry> items, CancellationToken cancellationToken)
        {
            using var answer = await SharedHttpHelper.SendJsonAsync(_http, _api, HttpMethod.Post, Path + "/details", Items(items), null, cancellationToken).ConfigureAwait(false);
            return Entries(answer);
        }

        public async Task ReportVideoAsync(string videoId, string reason, string? description, CancellationToken cancellationToken)
        {
            var body = new Dictionary<string, string> { ["entityType"] = "video", ["entityId"] = videoId, ["reason"] = reason };
            if (description?.Trim() is { Length: > 0 } words) body["description"] = words;
            using var answer = await SendAsync(HttpMethod.Post, "/api/moderation/reports", JsonSerializer.Serialize(body), cancellationToken).ConfigureAwait(false);
        }

        /// <summary>Never as a channel: the list is the person's own.</summary>
        private async Task<JsonDocument> SendAsync(HttpMethod method, string path, string? body, CancellationToken cancellationToken)
        {
            if (_auth.Account == null) throw new AuthRequiredException("Sign in required");
            var access = await _auth.GetAccessTokenAsync(cancellationToken).ConfigureAwait(false);
            return await SharedHttpHelper.SendJsonAsync(_http, _api, method, path, body, access, cancellationToken).ConfigureAwait(false);
        }

        private static string Items(IEnumerable<BlockedEntry> items) =>
            JsonSerializer.Serialize(new { items = items.Select(i => new { kind = i.Kind, id = i.Id }) });

        private static IReadOnlyList<BlockedEntry> Entries(JsonDocument answer)
        {
            if (!answer.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
                throw new CatalogException("Invalid list of blocked channels");
            var entries = new List<BlockedEntry>();
            foreach (var item in items.EnumerateArray())
            {
                if (String(item, "id") is not { Length: > 0 } id || !ViewerBlocksHandler.IsId(id)) continue;
                var name = HttpCatalogClient.ChannelNameOf(item, "displayName", "displayNameLocalized");
                var picture = String(item, "avatarUrl");
                entries.Add(new BlockedEntry(String(item, "kind") == "user" ? "user" : "channel", id, name.Fallback.Length > 0 ? name : null,
                    Uri.TryCreate(picture, UriKind.Absolute, out var url) && url.Scheme == Uri.UriSchemeHttps ? picture : null));
            }

            return entries;
        }

        private static string? String(JsonElement row, string field) =>
            row.ValueKind == JsonValueKind.Object && row.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }
}
