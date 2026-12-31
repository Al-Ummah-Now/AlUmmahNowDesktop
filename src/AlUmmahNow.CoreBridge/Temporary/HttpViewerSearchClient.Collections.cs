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
    public sealed partial class HttpViewerSearchClient
    {
        public async Task<ViewerSearchPage> CollectionAsync(ViewerCollection collection, string? cursor, CancellationToken cancellationToken)
        {
            var path = collection switch
            {
                ViewerCollection.History => "/api/watch-history?sort=newest&limit=24",
                ViewerCollection.WatchLater => "/api/library/watch-later?limit=24",
                _ => "/api/library/liked?limit=24"
            };
            if (cursor != null) path += "&cursor=" + Uri.EscapeDataString(cursor);
            using var doc = await AuthenticatedGetAsync(path, required: true, cancellationToken).ConfigureAwait(false);
            var data = Unwrap(doc.RootElement);
            if (collection != ViewerCollection.History)
                return new ViewerSearchPage(ReadItems(data, "items", "video"), String(data, "nextCursor"));

            var entries = Rows(data, "entries").Where(row => !string.IsNullOrEmpty(String(row, "videoId")));
            var items = entries.Select(row => new ViewerSearchItem("video", String(row, "videoId"),
                Title(row, "videoTitle", "videoTitleLocalized"), String(row, "channelName"),
                Views: ReadCount(row, "videoViews") ?? ReadCount(row, "views"), PublishedAt: Published(row, history: true),
                ThumbnailUrl: SafeImage(String(row, "videoThumbnail")),
                ResumeSeconds: row.TryGetProperty("completed", out var completed) && completed.ValueKind == JsonValueKind.True
                    ? 0 : Math.Max(0, Numeric(row, "progress") ?? 0),
                Attribution: HttpCatalogClient.ChannelNameOf(row), ChannelId: String(row, "channelId"),
                Collaborators: CollaboratorJson.Parse(row))).ToArray();
            return new ViewerSearchPage(items, String(data, "cursor"));
        }

        public async Task<ViewerPlaylistPage> PlaylistAsync(string id, string? offset, CancellationToken cancellationToken)
        {
            var path = "/api/playlists/" + SharedHttpHelper.SafePathSegment(id, nameof(id)) + "/queue?limit=24";
            if (offset != null) path += "&offset=" + Uri.EscapeDataString(offset);
            using var doc = await AuthenticatedGetAsync(path, required: false, cancellationToken).ConfigureAwait(false);
            var data = Unwrap(doc.RootElement);
            if (!data.TryGetProperty("playlist", out var playlist)) throw new CatalogException("Invalid playlist queue");
            var next = data.TryGetProperty("nextOffset", out var value) && value.ValueKind == JsonValueKind.Number
                && value.TryGetInt32(out var nextOffset) && nextOffset >= 0 ? value.GetRawText() : null;
            return new ViewerPlaylistPage(Title(playlist, "title", "titleLocalized"),
                new ViewerSearchPage(ReadItems(data, "items", "video"), next));
        }

        public async Task<ViewerSearchPage> ShortsAsync(string? after, CancellationToken cancellationToken)
        {
            // As the person who is signed in: the server leaves out the channels they blocked
            using var doc = await GetAsViewerAsync("/api/v1/shorts", cancellationToken, ("after", after), ("limit", "12")).ConfigureAwait(false);
            var data = Unwrap(doc.RootElement);
            var shorts = ReadItems(data, "items", "video").Select(item => item with { IsShort = true }).ToArray();
            var expiry = Rows(data, "items").Select(row => DateTimeOffset.TryParse(String(row, "expiresAt"), CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var at) ? at : (DateTimeOffset?)null).Min();
            return new ViewerSearchPage(shorts, String(data, "next"), expiry);
        }

        public async Task RecordProgressAsync(string account, string id, double seconds, double duration, CancellationToken cancellationToken)
        {
            if (_http == null || _auth?.Account?.Subject != account || seconds <= 0 || duration <= 0) return;
            var access = await _auth.GetAccessTokenAsync(cancellationToken).ConfigureAwait(false);
            if (_auth.Account?.Subject != account) return;
            var path = "/api/watch-history/" + SharedHttpHelper.SafePathSegment(id, nameof(id)) + "/progress";
            var progress = Math.Min(seconds, duration);
            var needsEntry = false;
            try
            {
                using var update = await SharedHttpHelper.SendJsonAsync(_http, _api, HttpMethod.Post, path,
                    JsonSerializer.Serialize(new { progress, duration }), access, cancellationToken).ConfigureAwait(false);
                var data = Unwrap(update.RootElement);
                needsEntry = data.TryGetProperty("recorded", out var recorded) && recorded.ValueKind == JsonValueKind.False;
            }
            catch (CatalogException ex) when (ex.IsNotFound) { needsEntry = true; }
            if (!needsEntry || _auth.Account?.Subject != account) return;

            using var create = await SharedHttpHelper.SendJsonAsync(_http, _api, HttpMethod.Post, "/api/watch-history",
                JsonSerializer.Serialize(new { videoId = id, progress, duration }), access, cancellationToken).ConfigureAwait(false);
        }

        public async Task<ViewerChannelAbout> ChannelAboutAsync(string id, CancellationToken cancellationToken)
        {
            var path = "/api/channels/" + SharedHttpHelper.SafePathSegment(id, nameof(id)) + "/about";
            using var doc = await GetAsViewerAsync(path, cancellationToken).ConfigureAwait(false);
            var row = Unwrap(doc.RootElement);
            var links = new List<(string, Uri)>();
            foreach (var entry in Rows(row, "links"))
                if (String(entry, "title") is { Length: > 0 } title && Uri.TryCreate(String(entry, "url"), UriKind.Absolute, out var url)
                    && (url.Scheme == Uri.UriSchemeHttps || url.Scheme == Uri.UriSchemeHttp))
                    links.Add((title, url));
            return new ViewerChannelAbout(Title(row, "description", "descriptionLocalized"), String(row, "location"),
                String(row, "joinedDate"), ReadCount(row, "totalViews"), links);
        }

        public async Task<IReadOnlyList<ViewerChannelSection>> ChannelHomeAsync(string id, CancellationToken cancellationToken)
        {
            var path = "/api/channels/" + SharedHttpHelper.SafePathSegment(id, nameof(id)) + "/sections/populated";
            using var doc = await GetAsViewerAsync(path, cancellationToken).ConfigureAwait(false);
            var sections = new List<ViewerChannelSection>();
            foreach (var row in Rows(Unwrap(doc.RootElement), "sections"))
            {
                if (row.TryGetProperty("isEmpty", out var empty) && empty.ValueKind == JsonValueKind.True
                    || !row.TryGetProperty("populatedContent", out var content)) continue;

                var items = ReadItems(content, "videos", "video")
                    .Concat(ReadItems(content, "playlists", "playlist"))
                    .Concat(ReadItems(content, "channels", "channel"))
                    .Concat(ReadStreams(content))
                    .Concat(ReadItems(content, "posts", "post")).ToList();
                // One row of both kinds, the newest first
                if (String(row, "type") == "collaborations")
                    items = items.OrderByDescending(item => item.Live is { } stream ? stream.EndedAt ?? stream.StartedAt ?? item.PublishedAt : item.PublishedAt).ToList();

                if (content.TryGetProperty("playlist", out var playlist) && String(playlist, "id") is { } playlistId)
                    items.Insert(0, ParseItem("playlist", playlistId, playlist));

                if (content.TryGetProperty("spotlight", out var spotlight) && spotlight.ValueKind == JsonValueKind.Object)
                    // One video: the trailer, or the one for those who come back
                    foreach (var part in new[] { "trailer", "returning" })
                        if (spotlight.TryGetProperty(part, out var video) && String(video, "id") is { } videoId)
                        {
                            items.Insert(0, ParseItem("video", videoId, video));
                            break;
                        }

                if (items.Count > 0) sections.Add(new ViewerChannelSection(
                    // "shorts section" is what the server keeps for a section without a title: the type's own words stand for it
                    String(row, "title") == String(row, "type") + " section" ? new LocalizedText("") : Title(row, "title", "titleLocalized"),
                    items, SectionKind(row)));
            }
            return sections;
        }

        private static IEnumerable<ViewerSearchItem> ReadStreams(JsonElement content) =>
            Rows(content, "streams").Select(row => (Row: row, Stream: HttpLiveClient.ParseStream(row))).Where(s => s.Stream != null)
                .Select(s => ParseItem("live", s.Stream!.Id, s.Row) with { Live = s.Stream });

        /// <summary>The section's type, and which half of it: past streams, or the Shorts most watched.</summary>
        private static string? SectionKind(JsonElement row) => String(row, "type") switch
        {
            "live_streams" when String(row, "liveFilter") == "past" => "live_streams_past",
            "shorts" when String(row, "sort") == "popular" => "shorts_popular",
            var kind => kind,
        };

        private async Task<ViewerSearchPage> PublicChannelItemsAsync(string id, string section, string? cursor, CancellationToken cancellationToken)
        {
            if (section == "channels")
            {
                var home = await ChannelHomeAsync(id, cancellationToken).ConfigureAwait(false);
                return new ViewerSearchPage(home.SelectMany(s => s.Items).Where(item => item.Type == "channel").ToArray(), null);
            }
            var segment = SharedHttpHelper.SafePathSegment(id, nameof(id));
            using var doc = await GetAsViewerAsync("/api/community/channels/" + segment + "/posts", cancellationToken, ("limit", "24"), ("cursor", cursor)).ConfigureAwait(false);
            var data = Unwrap(doc.RootElement);
            var items = ReadItems(data, "data", "post");
            if (items.Length == 0) items = ReadItems(data, "items", "post");
            if (items.Length == 0) items = ReadItems(data, "posts", "post");
            return new ViewerSearchPage(items, String(data, "nextCursor") ?? String(data, "cursor"));
        }

        /// <param name="acting">Send the acting channel (Act as): only for identity-scoped answers such as subscription status.</param>
        private async Task<JsonDocument> AuthenticatedGetAsync(string path, bool required, CancellationToken token, bool acting = false)
        {
            if (_http == null) throw new CatalogException("Viewer transport unavailable");
            var channel = acting ? _acting?.ChannelId : null;
            var access = _auth?.Account != null ? await _auth.GetAccessTokenAsync(token).ConfigureAwait(false) : null;
            if (required && string.IsNullOrEmpty(access)) throw new AuthRequiredException("Sign in required");
            return await SharedHttpHelper.SendJsonAsync(_http, _api, HttpMethod.Get, path, null, access, token, channel).ConfigureAwait(false);
        }

        private static JsonElement Unwrap(JsonElement root) =>
            root.ValueKind == JsonValueKind.Object && root.TryGetProperty("result", out var result)
                && result.ValueKind == JsonValueKind.Object ? result : root;

        private static double? Numeric(JsonElement row, string field) =>
            row.ValueKind == JsonValueKind.Object && row.TryGetProperty(field, out var result)
                && result.ValueKind == JsonValueKind.Number && result.TryGetDouble(out var number) ? number : null;
    }
}
