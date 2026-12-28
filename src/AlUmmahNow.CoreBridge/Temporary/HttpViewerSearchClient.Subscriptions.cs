using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AlUmmahNow.CoreBridge.Temporary
{
    public sealed partial class HttpViewerSearchClient : IViewerSubscriptionsClient
    {
        private const int RowPageSize = 30;
        private const int ChannelsPageSize = 24;
        private const string Me = "me";
        private const string DefaultBell = "highlights";

        public async Task<SubscribedChannelsRowPage> SubscribedRowAsync(int page, CancellationToken cancellationToken)
        {
            using var doc = await SendAsMeAsync(HttpMethod.Get, "/api/profile/subscriptions/menu?" + Query(new[]
            {
                ("page", (string?)Whole(page)), ("pageSize", Whole(RowPageSize)),
            }), null, cancellationToken).ConfigureAwait(false);
            var root = doc.RootElement;
            var channels = ReadChannels(root);
            return new SubscribedChannelsRowPage(channels, Count(root, "total") ?? channels.Count, Flag(root, "hasMore"));
        }

        public async Task<SubscribedChannelsPage> SubscribedChannelsAsync(SubscribedChannelsQuery query, int page, CancellationToken cancellationToken)
        {
            // Without a sort the server answers the plain list: no live or new marks, no dates and no counts
            using var doc = await SendAsMeAsync(HttpMethod.Get, "/api/profile/subscriptions?" + Query(new[]
            {
                ("sort", (string?)query.Sort.ToString().ToLowerInvariant()), ("filter", query.Filter.ToString().ToLowerInvariant()),
                ("q", query.Text.Trim()), ("lang", query.Language), ("page", Whole(page)), ("pageSize", Whole(ChannelsPageSize)),
            }), null, cancellationToken).ConfigureAwait(false);
            var root = doc.RootElement;
            var channels = ReadChannels(root);
            var total = Count(root, "total") ?? channels.Count;
            var counts = root.TryGetProperty("counts", out var map) && map.ValueKind == JsonValueKind.Object
                ? new SubscriptionCounts(Count(map, "all") ?? total, Count(map, "new") ?? 0, Count(map, "live") ?? 0) : null;
            // A page can be short, as a deleted channel leaves its place: only the total says where the list ends
            var more = (long)page * (Count(root, "pageSize") is { } size && size > 0 ? size : ChannelsPageSize) < total;
            return new SubscribedChannelsPage(channels, total, more, counts);
        }

        public async Task MarkVisitedAsync(string? channelId, CancellationToken cancellationToken)
        {
            var body = new Dictionary<string, string> { ["target"] = channelId == null ? "all" : "channel" };
            if (channelId != null) body["channelId"] = channelId;
            using var done = await SendAsMeAsync(HttpMethod.Post, "/api/profile/subscriptions/visits", JsonSerializer.Serialize(body),
                cancellationToken).ConfigureAwait(false);
        }

        public async Task<EndedSubscription> UnsubscribeAsync(string channelId, CancellationToken cancellationToken)
        {
            using var doc = await SendAsMeAsync(HttpMethod.Delete, SubscriptionsPath(channelId) + "?scope=all", null, cancellationToken).ConfigureAwait(false);
            var result = Unwrap(doc.RootElement);
            var ended = Rows(result, "unsubscribed").Where(row => row.ValueKind == JsonValueKind.String)
                .Select(row => row.GetString()!).Where(id => id.Length > 0).ToArray();
            return new EndedSubscription(channelId, ended.Length > 0 ? ended : new[] { Me }, String(result, "bell"));
        }

        public async Task ResubscribeAsync(EndedSubscription ended, CancellationToken cancellationToken)
        {
            foreach (var subscriber in ended.Subscribers)
            {
                using var again = await SendAsMeAsync(HttpMethod.Post, SubscriptionsPath(ended.ChannelId), null, cancellationToken,
                    subscriber == Me ? null : subscriber).ConfigureAwait(false);
            }

            if (ended.Bell is null or DefaultBell) return;
            using var bell = await SendAsMeAsync(HttpMethod.Put,
                "/api/notifications/channels/" + SharedHttpHelper.SafePathSegment(ended.ChannelId, nameof(ended)) + "/bell",
                JsonSerializer.Serialize(new Dictionary<string, string> { ["bell"] = ended.Bell }), cancellationToken).ConfigureAwait(false);
        }

        private async Task<JsonDocument> SendAsMeAsync(HttpMethod method, string path, string? body, CancellationToken token, string? asChannel = null)
        {
            if (_http == null || _auth?.Account == null) throw new AuthRequiredException("Sign in required");
            var access = await _auth.GetAccessTokenAsync(token).ConfigureAwait(false);
            return await SharedHttpHelper.SendJsonAsync(_http, _api, method, path, body, access, token, asChannel).ConfigureAwait(false);
        }

        private static IReadOnlyList<SubscribedChannel> ReadChannels(JsonElement root)
        {
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
                throw new CatalogException("Invalid subscriptions response");
            return Rows(root, "data").Where(row => !string.IsNullOrEmpty(String(row, "id"))).Select(row => new SubscribedChannel(
                String(row, "id")!, Title(row, "name", "nameLocalized"), String(row, "handle"), SafeImage(String(row, "avatarUrl")),
                Flag(row, "isLive"), Flag(row, "hasNew"), ReadCount(row, "subscribersCount") is { } count && count > 0 ? count : null,
                DateTimeOffset.TryParse(String(row, "latestVideoAt"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at) ? at : null)).ToArray();
        }

        private static bool Flag(JsonElement row, string field) =>
            row.ValueKind == JsonValueKind.Object && row.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.True;

        private static int? Count(JsonElement row, string field) => ReadCount(row, field) is { } n && n >= 0 && n <= int.MaxValue ? (int)n : null;

        private static string Whole(int value) => value.ToString(CultureInfo.InvariantCulture);
    }
}
