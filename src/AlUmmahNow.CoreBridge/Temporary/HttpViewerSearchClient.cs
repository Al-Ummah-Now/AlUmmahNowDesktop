using System;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AlUmmahNow.CoreBridge.Temporary
{
    public sealed partial class HttpViewerSearchClient : IViewerSearchClient, IViewerSaves, IViewerExploreClient, IViewerBrowseClient, IDiscoveryHomeClient, IViewerCollectionsClient, IViewerCardActions, IViewerIdentityClient
    {
        private readonly ICatalogClient _catalog;
        private readonly Uri _api;
        private readonly HttpClient? _http;
        private readonly IAuthSession? _auth;
        private readonly IViewerActingIdentity? _acting;

        public HttpViewerSearchClient(ICatalogClient catalog, Uri api, HttpClient? http = null, IAuthSession? auth = null, IViewerActingIdentity? acting = null)
        {
            _catalog = catalog;
            _api = api;
            _http = http;
            _auth = auth;
            _acting = acting;
        }

        public async Task<bool> ToggleSubscriptionAsync(string channelId, CancellationToken token)
        {
            // Read and changed as the same identity: what one account follows says nothing about another
            var (subject, channel) = (_auth?.Account?.Subject, _acting?.ChannelId);
            using var status = await AuthenticatedGetAsync(SubscriptionsPath(channelId) + "/status", true, token, acting: true).ConfigureAwait(false);
            var current = ReadSubscription(status.RootElement, false).IsSubscribed;
            if (_auth?.Account?.Subject != subject || _acting?.ChannelId != channel) throw new AuthRequiredException("The active account changed");
            await SetSubscribedAsync(channelId, !current, token).ConfigureAwait(false);
            return !current;
        }

        public async Task<ChannelSubscription> SubscriptionAsync(string channelId, CancellationToken token)
        {
            using var status = await AuthenticatedGetAsync(SubscriptionsPath(channelId) + "/status", false, token, acting: true).ConfigureAwait(false);
            return ReadSubscription(status.RootElement, false);
        }

        public async Task<ChannelSubscription> SetSubscribedAsync(string channelId, bool subscribed, CancellationToken token)
        {
            using var changed = await SendCardActionAsync(SubscriptionsPath(channelId), subscribed, token).ConfigureAwait(false);
            return ReadSubscription(changed.RootElement, subscribed);
        }

        private static string SubscriptionsPath(string channelId) =>
            "/api/channels/" + SharedHttpHelper.SafePathSegment(channelId, nameof(channelId)) + "/subscriptions";

        private static ChannelSubscription ReadSubscription(JsonElement root, bool unsaid)
        {
            var result = Unwrap(root);
            var said = result.ValueKind == JsonValueKind.Object && result.TryGetProperty("isSubscribed", out var value)
                && value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.ValueKind == JsonValueKind.True : unsaid;
            return new ChannelSubscription(said, ReadCount(result, "subscriberCount"));
        }

        public async Task SetLikedAsync(string videoId, bool liked, CancellationToken token)
        {
            using var response = await SendCardActionAsync("/api/videos/" + SharedHttpHelper.SafePathSegment(videoId, nameof(videoId)) + "/likes", liked, token).ConfigureAwait(false);
        }

        public async Task<bool> IsSavedAsync(string videoId, CancellationToken token)
        {
            using var response = await AuthenticatedGetAsync(WatchLater + "/" + SharedHttpHelper.SafePathSegment(videoId, nameof(videoId)), true, token).ConfigureAwait(false);
            return response.RootElement.TryGetProperty("result", out var result) && result.TryGetProperty("saved", out var saved) && saved.ValueKind == JsonValueKind.True;
        }

        public async Task SetSavedAsync(string videoId, bool saved, CancellationToken token)
        {
            if (_http == null || _auth?.Account == null) throw new AuthRequiredException("Sign in required");
            var access = await _auth.GetAccessTokenAsync(token).ConfigureAwait(false);
            using var response = saved
                ? await SharedHttpHelper.SendJsonAsync(_http, _api, HttpMethod.Post, WatchLater, JsonSerializer.Serialize(new { videoId }), access, token).ConfigureAwait(false)
                : await SharedHttpHelper.SendJsonAsync(_http, _api, HttpMethod.Delete, WatchLater + "/" + SharedHttpHelper.SafePathSegment(videoId, nameof(videoId)), null, access, token).ConfigureAwait(false);
        }

        private const string WatchLater = "/api/library/watch-later";

        public async Task<IReadOnlyList<ViewerComment>> CommentsAsync(string videoId, CancellationToken token)
        {
            var path = "/api/videos/" + SharedHttpHelper.SafePathSegment(videoId, nameof(videoId)) + "/comments?limit=10";
            using var response = await AuthenticatedGetAsync(path, false, token, acting: true).ConfigureAwait(false);
            if (!response.RootElement.TryGetProperty("result", out var result)) return Array.Empty<ViewerComment>();
            return Rows(result, "comments").Select(Comment).OfType<ViewerComment>().ToArray();
        }

        private static ViewerComment? Comment(JsonElement comment)
        {
            if ((String(comment, "text") ?? String(comment, "content")) is not { } text) return null;
            if (String(comment, "authorRole") is not ("creator" or "collaborator") || !comment.TryGetProperty("author", out var author)) return new ViewerComment(text);
            var name = HttpCatalogClient.ChannelNameOf(author, "displayName", "displayNameLocalized");
            return new ViewerComment(text, name.Fallback.Length > 0 ? name : null, String(comment, "authorRole"));
        }

        public async Task PostCommentAsync(string videoId, string text, CancellationToken token)
        {
            var trimmed = text?.Trim();
            if (string.IsNullOrEmpty(trimmed)) throw new ArgumentException("A comment needs text.", nameof(text));
            if (_http == null || _auth?.Account == null) throw new AuthRequiredException("Sign in required");
            var channel = _acting?.ChannelId;
            var access = await _auth.GetAccessTokenAsync(token).ConfigureAwait(false);
            var body = JsonSerializer.Serialize(new Dictionary<string, string> { ["text"] = trimmed! });
            using var response = await SharedHttpHelper.SendJsonAsync(_http, _api, HttpMethod.Post,
                "/api/videos/" + SharedHttpHelper.SafePathSegment(videoId, nameof(videoId)) + "/comments", body, access, token, channel).ConfigureAwait(false);
        }

        public async Task<ViewerPerson> MeAsync(string? language, CancellationToken cancellationToken)
        {
            var path = "/api/profile" + (string.IsNullOrEmpty(language) ? "" : "?lang=" + Uri.EscapeDataString(language));
            // Never as a channel: this is the person's own profile
            using var doc = await AuthenticatedGetAsync(path, true, cancellationToken).ConfigureAwait(false);
            var json = doc.RootElement.GetRawText();
            var p = doc.RootElement;
            foreach (var key in new[] { "result", "data" })
                if (p.ValueKind == JsonValueKind.Object && p.TryGetProperty(key, out var inner) && inner.ValueKind == JsonValueKind.Object) p = inner;
            if (p.ValueKind == JsonValueKind.Object && p.TryGetProperty("profile", out var profile) && profile.ValueKind == JsonValueKind.Object) p = profile;
            return new ViewerPerson(Studio.AccountName.FromProfileJson(json), SafeImage(String(p, "avatarUrl")));
        }

        public async Task<IReadOnlyList<Studio.StudioChannel>> MyChannelsAsync(CancellationToken cancellationToken)
        {
            // No channelId header: a channel whose role was just revoked would refuse the request
            using var doc = await AuthenticatedGetAsync("/api/channels/access", true, cancellationToken).ConfigureAwait(false);
            var channels = new List<Studio.StudioChannel>();
            foreach (var row in Rows(doc.RootElement, "data"))
            {
                if (String(row, "id") is not { Length: > 0 } id) continue;
                var role = String(row, "role") switch
                {
                    "admin" => Studio.ChannelRole.Admin,
                    "editor" => Studio.ChannelRole.Editor,
                    "moderator" => Studio.ChannelRole.Moderator,
                    _ => Studio.ChannelRole.Owner,
                };
                var names = new Dictionary<string, string>();
                if (row.TryGetProperty("nameLocalized", out var localized) && localized.ValueKind == JsonValueKind.Object)
                    foreach (var name in localized.EnumerateObject())
                        if (name.Value.ValueKind == JsonValueKind.String && name.Value.GetString() is { Length: > 0 } value) names[name.Name] = value;
                var suspended = row.TryGetProperty("isSuspended", out var flag) && flag.ValueKind == JsonValueKind.True;
                var main = row.TryGetProperty("isMain", out var isMain) && isMain.ValueKind == JsonValueKind.True;
                channels.Add(new Studio.StudioChannel(id, String(row, "name") ?? id, String(row, "handle"), SafeImage(String(row, "avatarUrl")),
                    main, role, Array.Empty<string>(), suspended, names));
            }

            return channels;
        }

        private async Task<JsonDocument> SendCardActionAsync(string path, bool enable, CancellationToken token)
        {
            if (_http == null || _auth?.Account == null) throw new AuthRequiredException("Sign in required");
            var channel = _acting?.ChannelId;
            var access = await _auth.GetAccessTokenAsync(token).ConfigureAwait(false);
            return await SharedHttpHelper.SendJsonAsync(_http, _api,
                enable ? HttpMethod.Post : HttpMethod.Delete, path, null, access, token, channel).ConfigureAwait(false);
        }

        public async Task<ViewerSearchPage> SearchAsync(ViewerSearchQuery query, CancellationToken cancellationToken)
        {
            using var document = await GetAsync("/api/search", cancellationToken,
                ("q", query.Text), ("type", query.Type), ("format", query.Format),
                ("sort", query.Sort), ("category", query.Category), ("cursor", query.Cursor),
                ("language", query.Language), ("date", query.Date), ("limit", query.Limit.ToString(CultureInfo.InvariantCulture)),
                ("duration", query.Duration), ("verified", query.Verified ? "true" : null), ("channelId", query.ChannelId)).ConfigureAwait(false);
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

                items.Add(ParseItem(type, id!, payload));
            }

            return new ViewerSearchPage(items, String(root, "nextCursor"));
        }

        private static DateTimeOffset? Published(JsonElement payload, bool history = false)
        {
            DateTimeOffset? Date(string key) => DateTimeOffset.TryParse(String(payload, key), CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var date) ? date : (DateTimeOffset?)null;
            return Date("publishedAt") ?? Date("videoPublishedAt") ?? Date("uploadedAt")
                ?? (history ? Date("videoCreatedAt") : Date("dateCreated") ?? Date("createdAt"));
        }

        private static ViewerSearchItem ParseItem(string type, string id, JsonElement payload)
        {
            var field = type switch { "channel" or "playlist" => "name", "post" => "content", _ => "title" };
            var title = Title(payload, field, type == "playlist" ? "titleLocalized" : field + "Localized");
            var subtitle = type == "channel" && String(payload, "handle") is { Length: > 0 } handle
                ? "@" + handle.TrimStart('@') : String(payload, "channelName");
            var isShort = payload.TryGetProperty("isShort", out var format) && format.ValueKind == JsonValueKind.True;
            long? views = ReadCount(payload, "views");
            var thumbnail = String(payload, type == "channel" ? "avatarUrl" : "thumbnailUrl") ?? String(payload, "poster");
            if (string.IsNullOrWhiteSpace(thumbnail) && payload.TryGetProperty("cover", out var cover))
                thumbnail = String(cover, "thumbnailUrl");
            if (type == "post")
            {
                // A post without words still says what it is: its question, or its picture
                if (string.IsNullOrWhiteSpace(title.Fallback) && payload.TryGetProperty("poll", out var poll)) title = Title(poll, "question", "questionLocalized");
                var picture = payload.TryGetProperty("image", out var image) ? image.ValueKind == JsonValueKind.String ? image.GetString() : String(image, "url") : null;
                thumbnail = picture ?? String(payload, "gifUrl") ?? thumbnail;
            }
            var published = Published(payload);
            return new ViewerSearchItem(type, id, title, subtitle, isShort, views, SafeImage(thumbnail),
                Duration: ReadCount(payload, "durationSeconds") ?? ReadCount(payload, "duration"), PublishedAt: published,
                AvatarUrl: SafeImage(String(payload, "channelAvatarUrl") ?? String(payload, "avatarUrl")),
                Count: type == "channel"
                    ? ReadCount(payload, "subscribersCount") ?? ReadCount(payload, "subscriberCount")
                    : ReadCount(payload, "videosCount") ?? ReadCount(payload, "videoCount"),
                Attribution: type == "channel" ? null : HttpCatalogClient.ChannelNameOf(payload),
                ChannelId: String(payload, "channelId"), Collaborators: type is "video" or "live" ? CollaboratorJson.Parse(payload) : null);
        }

        public async Task<IReadOnlyList<DiscoveryHomeRail>> HomeRailsAsync(string language, CancellationToken cancellationToken)
        {
            using var doc = await GetAsync("/api/discovery/home", cancellationToken,
                ("language", language), ("limit", "12")).ConfigureAwait(false);
            var root = doc.RootElement;
            if (!root.TryGetProperty("data", out var data)) throw new CatalogException("Invalid home discovery response");
            var rails = new List<DiscoveryHomeRail>();
            foreach (var rail in Rows(data, "rails"))
            {
                var key = String(rail, "key");
                if (key is not ("featured" or "trending" or "new" or "popular" or "categories")
                    || !rail.TryGetProperty("info", out var info) || String(info, "label") is not { } label) continue;
                var videos = Rows(rail, "data").Where(row => !string.IsNullOrEmpty(String(row, "id")))
                    .Select(HttpCatalogClient.ParseVideo).ToArray();
                if (videos.Length > 0)
                    rails.Add(new DiscoveryHomeRail(key, label, String(rail, "category"), MapTitle(rail, "categoryLabel"), videos));
            }
            return rails;
        }

        public async Task<ViewerExplorePage> ExploreAsync(string? language, CancellationToken cancellationToken)
        {
            using var document = await GetAsync("/api/explore", cancellationToken, ("language", language)).ConfigureAwait(false);
            var root = document.RootElement;
            if (!root.TryGetProperty("categories", out _)) throw new CatalogException("Invalid Explore response");
            var categories = Rows(root, "categories")
                .Select(row => new ExploreCategory(String(row, "value") ?? "", MapTitle(row, "label"), ReadCount(row, "count") ?? 0, SafeImage(String(row, "thumbnailUrl") ?? String(row, "imageUrl"))))
                .Where(item => item.Count > 0 && item.Value.Length > 0).ToArray();
            var seasonal = Rows(root, "seasonal").Select(row => new ExploreRail(MapTitle(row, "title"),
                ReadItems(row, "videos", "video"))).Where(rail => rail.Items.Count > 0).ToArray();
            return new ViewerExplorePage(categories, seasonal, ReadItems(root, "newChannels", "channel"));
        }

        public async Task<ExploreTrending> TrendingAsync(string? language, CancellationToken cancellationToken)
        {
            try
            {
                using var doc = await GetAsync("/api/trending", cancellationToken, ("period", "week"),
                    ("limit", "12"), ("language", language)).ConfigureAwait(false);
                var root = doc.RootElement;
                var videos = ReadItems(root, "data", "video");
                var label = root.TryGetProperty("rail", out var rail) ? String(rail, "label") : null;
                if (videos.Length > 0) return new ExploreTrending(label ?? "trending_this_week", videos);
            }
            catch (CatalogException) { }
            var fallback = await SearchAsync(new ViewerSearchQuery("", "video", Sort: "popular", Date: "month",
                Language: language, Limit: 12), cancellationToken).ConfigureAwait(false);
            return new ExploreTrending("popular_this_month", fallback.Items);
        }

        private static IEnumerable<JsonElement> Rows(JsonElement element, string field) =>
            element.ValueKind == JsonValueKind.Object && element.TryGetProperty(field, out var list)
                && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray().ToArray() : Array.Empty<JsonElement>();

        private static ViewerSearchItem[] ReadItems(JsonElement element, string field, string type) =>
            Rows(element, field).Where(row => !string.IsNullOrEmpty(String(row, "id")))
                .Select(row => ParseItem(type, String(row, "id")!, row)).ToArray();

        private static long? ReadCount(JsonElement row, string field) =>
            row.ValueKind == JsonValueKind.Object && row.TryGetProperty(field, out var count)
                && count.ValueKind == JsonValueKind.Number && count.TryGetInt64(out var value) ? value : null;

        private static LocalizedText MapTitle(JsonElement row, string field) =>
            row.ValueKind == JsonValueKind.Object && row.TryGetProperty(field, out var map)
                ? new LocalizedText(String(map, "en") ?? String(map, "ar") ?? "",
                    new Dictionary<string, string> { ["ar"] = String(map, "ar") ?? "" })
                : new LocalizedText("");

        public async Task<ViewerChannel> ChannelAsync(string id, CancellationToken cancellationToken)
        {
            var path = "/api/channels/" + SharedHttpHelper.SafePathSegment(id, nameof(id));
            using var doc = await GetAsViewerAsync(path, cancellationToken).ConfigureAwait(false);
            var row = doc.RootElement;
            if (row.TryGetProperty("data", out var data) || row.TryGetProperty("result", out data)) row = data;
            if (String(row, "id") is not { Length: > 0 } channelId) throw new CatalogException("Invalid channel response");
            var channel = ParseItem("channel", channelId, row);
            var description = Title(row, "description", "descriptionLocalized");
            try
            {
                using var tabsDoc = await GetAsViewerAsync(path + "/tabs", cancellationToken).ConfigureAwait(false);
                var config = tabsDoc.RootElement;
                if (config.TryGetProperty("data", out var nested) || config.TryGetProperty("result", out nested)) config = nested;
                config.TryGetProperty("counts", out var counts);
                config.TryGetProperty("hasCollaborations", out var credited);
                var tabs = Rows(config, "tabs")
                    .Where(tab => tab.TryGetProperty("visible", out var visible) && visible.ValueKind == JsonValueKind.True)
                    .OrderBy(tab => ReadCount(tab, "position"))
                    .Select(tab => new ViewerChannelTab(String(tab, "id") ?? "", Title(tab, "name", "nameLocalized"),
                        String(tab, "id") is { } tabId && CollaboratorJson.Flag(credited, tabId)))
                    // What is live is asked for apart from this, and the page leaves its tab out while there is nothing in it
                    .Where(tab => tab.Id is "videos" or "home" or "about" or "live" || tab.HasCollaborations
                        || (tab.Id is "shorts" or "playlists" or "community" or "channels" && ReadCount(counts, tab.Id) != 0))
                    .ToArray();
                return new ViewerChannel(channel, description, tabs, String(config, "defaultTab"), SafeImage(String(row, "coverUrl")));
            }
            catch (CatalogException)
            {
                return new ViewerChannel(channel, description, new[] { new ViewerChannelTab("videos", new LocalizedText("")), new ViewerChannelTab("live", new LocalizedText("")) },
                    CoverUrl: SafeImage(String(row, "coverUrl")));
            }
        }

        public async Task<ViewerSearchPage> ChannelItemsAsync(string id, string section, string? cursor, CancellationToken cancellationToken)
        {
            if (section is "community" or "channels")
                return await PublicChannelItemsAsync(id, section, cursor, cancellationToken).ConfigureAwait(false);
            if (section is not ("videos" or "shorts" or "playlists")) throw new ArgumentException("Unknown channel section", nameof(section));
            var path = "/api/channels/" + SharedHttpHelper.SafePathSegment(id, nameof(id)) + "/" + section;
            using var doc = await GetAsViewerAsync(path, cancellationToken, ("limit", "20"), ("cursor", cursor)).ConfigureAwait(false);
            return BrowsePage(doc.RootElement, section == "playlists" ? "playlist" : "video");
        }

        public async Task<ViewerSearchPage> SubscriptionsAsync(string? cursor, CancellationToken cancellationToken)
        {
            if (_http == null || _auth == null) throw new AuthRequiredException("Sign in required");
            var token = await _auth.GetAccessTokenAsync(cancellationToken).ConfigureAwait(false);
            var path = "/api/profile/subscriptions/feed?limit=20";
            if (cursor != null) path += "&cursor=" + Uri.EscapeDataString(cursor);
            using var doc = await SharedHttpHelper.SendJsonAsync(_http, _api, HttpMethod.Get, path, null, token,
                cancellationToken).ConfigureAwait(false);
            return BrowsePage(doc.RootElement, "video");
        }

        private static ViewerSearchPage BrowsePage(JsonElement root, string type)
        {
            if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
                throw new CatalogException("Invalid viewer feed response");
            return new ViewerSearchPage(ReadItems(root, "data", type), String(root, "cursor") ?? String(root, "nextCursor"));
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
                    Title(row, "text", "titleLocalized"), String(row, "subtitle"),
                    Views: ReadCount(row, "views"), PublishedAt: Published(row),
                    Attribution: HttpCatalogClient.ChannelNameOf(row, "subtitle", "subtitleLocalized")));
            }
            return items;
        }

        /// <summary>
        /// A channel's page as the signed-in person: a private channel opens for its own team. Whoever cannot be signed in
        /// now sees what everyone does.
        /// </summary>
        private async Task<JsonDocument> GetAsViewerAsync(string path, CancellationToken cancellationToken,
            params (string Name, string? Value)[] parameters)
        {
            if (_http != null && _auth?.Account != null)
            {
                try
                {
                    var query = Query(parameters);
                    return await AuthenticatedGetAsync(query.Length == 0 ? path : path + "?" + query, required: false, cancellationToken).ConfigureAwait(false);
                }
                catch (AuthRequiredException)
                {
                    // Asked again without the account, below
                }
            }

            return await GetAsync(path, cancellationToken, parameters).ConfigureAwait(false);
        }

        private static string Query((string Name, string? Value)[] parameters) =>
            string.Join("&", parameters.Where(p => !string.IsNullOrEmpty(p.Value)).Select(p => p.Name + "=" + Uri.EscapeDataString(p.Value!)));

        private async Task<JsonDocument> GetAsync(string path, CancellationToken cancellationToken,
            params (string Name, string? Value)[] parameters)
        {
            var url = new Uri(_api, path + "?" + Query(parameters));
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

        private static string? SafeImage(string? url) =>
            Uri.TryCreate(url, UriKind.Absolute, out var image) && image.Scheme == Uri.UriSchemeHttps ? url : null;

        private static string? String(JsonElement row, string field) =>
            row.ValueKind == JsonValueKind.Object && row.TryGetProperty(field, out var value)
                && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }
}
