using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AlUmmahNow.CoreBridge.Studio
{
    /// <summary>The fourteen kinds of channel-page section (shared-types CHANNEL_SECTION_TYPES).</summary>
    public static class ChannelSectionTypes
    {
        public const string Spotlight = "channel_spotlight";
        public const string FeaturedVideos = "featured_videos";
        public const string RecentUploads = "recent_uploads";
        public const string PopularUploads = "popular_uploads";
        public const string Shorts = "shorts";
        public const string LiveStreams = "live_streams";
        public const string Collaborations = "collaborations";
        public const string LikedVideos = "liked_videos";
        public const string SinglePlaylist = "single_playlist";
        public const string MultiplePlaylists = "multiple_playlists";
        public const string CreatedPlaylists = "created_playlists";
        public const string FeaturedChannels = "featured_channels";
        public const string SubscribedChannels = "subscribed_channels";
        public const string CommunityPosts = "community_posts";

        public static readonly IReadOnlyList<string> All = new[]
        {
            Spotlight, FeaturedVideos, RecentUploads, PopularUploads, Shorts, LiveStreams, Collaborations, LikedVideos,
            SinglePlaylist, MultiplePlaylists, CreatedPlaylists, FeaturedChannels, SubscribedChannels, CommunityPosts,
        };
    }

    /// <summary>A video, playlist or channel a section shows or a picker offers.</summary>
    public sealed class SectionItem : IEquatable<SectionItem>
    {
        public SectionItem(string id, string label, string? thumbnailUrl = null, bool round = false, string? subtitle = null)
        {
            Id = id ?? "";
            Label = string.IsNullOrWhiteSpace(label) ? Id : label;
            ThumbnailUrl = string.IsNullOrEmpty(thumbnailUrl) ? null : thumbnailUrl;
            Round = round;
            Subtitle = string.IsNullOrEmpty(subtitle) ? null : subtitle;
        }

        public string Id { get; }
        public string Label { get; }
        public string? ThumbnailUrl { get; }

        /// <summary>A channel: its picture is round.</summary>
        public bool Round { get; }

        /// <summary>A channel's @handle, or the channel a found video is on.</summary>
        public string? Subtitle { get; }

        public bool Equals(SectionItem? other) => other != null && Id == other.Id;

        public override bool Equals(object? obj) => Equals(obj as SectionItem);

        public override int GetHashCode() => Id.GetHashCode();
    }

    /// <summary>A section of the channel page as its editors see it (GET /api/channels/:id/sections/populated).</summary>
    public sealed class ChannelSection
    {
        public string Id { get; set; } = "";
        public string Type { get; set; } = "";
        public string Title { get; set; } = "";
        public IReadOnlyDictionary<string, string> TitleLocalized { get; set; } = new Dictionary<string, string>();
        public int Position { get; set; }
        public int? ItemCount { get; set; }
        public IReadOnlyList<string> VideoIds { get; set; } = Array.Empty<string>();
        public string? PlaylistId { get; set; }
        public IReadOnlyList<string> PlaylistIds { get; set; } = Array.Empty<string>();
        public IReadOnlyList<string> ChannelIds { get; set; } = Array.Empty<string>();
        public string? TrailerVideoId { get; set; }
        public string? ReturningVideoId { get; set; }

        /// <summary>shorts: latest or popular.</summary>
        public string? Sort { get; set; }

        /// <summary>live_streams: live_and_upcoming or past.</summary>
        public string? LiveFilter { get; set; }

        /// <summary>community_posts: latest or pinned.</summary>
        public string? PostMode { get; set; }

        /// <summary>The owner allowed showing their subscriptions or likes.</summary>
        public bool Consented { get; set; }

        public bool IsEmpty { get; set; }

        /// <summary>Why visitors don't see it: noContent, consentMissing, communityTabHidden or loadFailed.</summary>
        public string? EmptyHint { get; set; }

        /// <summary>What the server filled in: the picked videos, playlists and channels.</summary>
        public IReadOnlyList<SectionItem> Videos { get; set; } = Array.Empty<SectionItem>();
        public IReadOnlyList<SectionItem> Playlists { get; set; } = Array.Empty<SectionItem>();
        public IReadOnlyList<SectionItem> Channels { get; set; } = Array.Empty<SectionItem>();
        public SectionItem? Trailer { get; set; }
        public SectionItem? Returning { get; set; }

        /// <summary>Visitors don't see it.</summary>
        public bool IsHidden => IsEmpty || !string.IsNullOrEmpty(EmptyHint);

        /// <summary>The title in <paramref name="language"/>, else the stored one.</summary>
        public string TitleIn(string language) =>
            TitleLocalized.TryGetValue(language, out var t) && !string.IsNullOrWhiteSpace(t) ? t : Title;

        public static ChannelSection Parse(JsonElement e, string language)
        {
            // Older responses had the picked ids at the top level, newer ones under content
            var content = e.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.Object ? c : default;
            string? Pick(string name) => J.Str(content, name) ?? J.Str(e, name);
            IReadOnlyList<string> Ids(string name)
            {
                var list = SectionJson.Strings(content, name);
                return list.Count > 0 ? list : SectionJson.Strings(e, name);
            }

            var populated = e.TryGetProperty("populatedContent", out var p) && p.ValueKind == JsonValueKind.Object ? p : default;
            var spotlight = populated.ValueKind == JsonValueKind.Object && populated.TryGetProperty("spotlight", out var s) && s.ValueKind == JsonValueKind.Object ? s : default;
            var playlists = J.Array(populated, "playlists").Select(x => SectionJson.Playlist(x, language)).ToList();
            if (playlists.Count == 0 && populated.ValueKind == JsonValueKind.Object && populated.TryGetProperty("playlist", out var one) && one.ValueKind == JsonValueKind.Object)
            {
                playlists.Add(SectionJson.Playlist(one, language));
            }

            return new ChannelSection
            {
                Id = J.Str(e, "id") ?? "",
                Type = J.Str(e, "type") ?? "",
                Title = J.Str(e, "title") ?? "",
                TitleLocalized = SectionJson.Map(e, "titleLocalized"),
                Position = (int)J.Long(e, "position"),
                ItemCount = J.LongOrNull(e, "itemCount") is long n ? (int)n : (int?)null,
                VideoIds = Ids("videoIds"),
                PlaylistId = Pick("playlistId"),
                PlaylistIds = Ids("playlistIds"),
                ChannelIds = Ids("channelIds"),
                TrailerVideoId = Pick("trailerVideoId"),
                ReturningVideoId = Pick("returningVideoId"),
                Sort = J.Str(e, "sort"),
                LiveFilter = J.Str(e, "liveFilter"),
                PostMode = J.Str(e, "postMode"),
                Consented = J.Bool(e, "consented"),
                IsEmpty = J.Bool(e, "isEmpty"),
                EmptyHint = J.Str(e, "emptyHint"),
                Videos = J.Array(populated, "videos").Select(v => SectionJson.Video(v, language)).ToList(),
                Playlists = playlists,
                Channels = J.Array(populated, "channels").Select(x => SectionJson.Channel(x, language)).ToList(),
                Trailer = spotlight.ValueKind == JsonValueKind.Object && spotlight.TryGetProperty("trailer", out var tr) && tr.ValueKind == JsonValueKind.Object ? SectionJson.Video(tr, language) : null,
                Returning = spotlight.ValueKind == JsonValueKind.Object && spotlight.TryGetProperty("returning", out var re) && re.ValueKind == JsonValueKind.Object ? SectionJson.Video(re, language) : null,
            };
        }
    }

    /// <summary>A new section, or the changes to one (ChannelSectionCreateInput / UpdateInput).</summary>
    public sealed class SectionInput
    {
        public string Type { get; set; } = "";
        public string Title { get; set; } = "";
        public IReadOnlyList<string>? VideoIds { get; set; }
        public string? PlaylistId { get; set; }
        public IReadOnlyList<string>? PlaylistIds { get; set; }
        public IReadOnlyList<string>? ChannelIds { get; set; }

        /// <summary>Sent when set: a value, or null to clear it (editing the spotlight).</summary>
        public bool SendSpotlight { get; set; }
        public string? TrailerVideoId { get; set; }
        public string? ReturningVideoId { get; set; }
        public string? Sort { get; set; }
        public string? LiveFilter { get; set; }
        public string? PostMode { get; set; }
        public int? ItemCount { get; set; }
        public bool? Consent { get; set; }

        /// <summary>The body: a new section has its type; a change never does.</summary>
        public string ToJson(bool create)
        {
            using var stream = new MemoryStream();
            using (var w = new Utf8JsonWriter(stream))
            {
                w.WriteStartObject();
                if (create) w.WriteString("type", Type);
                w.WriteString("title", Title);
                Array(w, "videoIds", VideoIds);
                if (PlaylistId != null) w.WriteString("playlistId", PlaylistId);
                Array(w, "playlistIds", PlaylistIds);
                Array(w, "channelIds", ChannelIds);
                if (SendSpotlight)
                {
                    // A new spotlight leaves out what it doesn't have; an edited one clears it with null
                    if (TrailerVideoId != null) w.WriteString("trailerVideoId", TrailerVideoId);
                    else if (!create) w.WriteNull("trailerVideoId");
                    if (ReturningVideoId != null) w.WriteString("returningVideoId", ReturningVideoId);
                    else if (!create) w.WriteNull("returningVideoId");
                }

                if (Sort != null) w.WriteString("sort", Sort);
                if (LiveFilter != null) w.WriteString("liveFilter", LiveFilter);
                if (PostMode != null) w.WriteString("postMode", PostMode);
                if (ItemCount is int n) w.WriteNumber("itemCount", n);
                if (Consent is bool consent) w.WriteBoolean("consent", consent);
                w.WriteEndObject();
            }

            return Encoding.UTF8.GetString(stream.ToArray());
        }

        private static void Array(Utf8JsonWriter w, string name, IReadOnlyList<string>? ids)
        {
            if (ids == null) return;
            w.WriteStartArray(name);
            foreach (var id in ids) w.WriteStringValue(id);
            w.WriteEndArray();
        }
    }

    /// <summary>A tab of the channel page (ChannelTab).</summary>
    public sealed class ChannelTab
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public IReadOnlyDictionary<string, string> NameLocalized { get; set; } = new Dictionary<string, string>();
        public bool Visible { get; set; } = true;
        public int Position { get; set; }

        public string NameIn(string language) =>
            NameLocalized.TryGetValue(language, out var n) && !string.IsNullOrWhiteSpace(n) ? n : Name.Length > 0 ? Name : Id;

        public ChannelTab With(bool? visible = null, int? position = null) => new ChannelTab
        {
            Id = Id, Name = Name, NameLocalized = NameLocalized, Visible = visible ?? Visible, Position = position ?? Position,
        };
    }

    /// <summary>Which tabs the channel page shows, in what order, and which opens first (GET /api/channels/:id/tabs).</summary>
    public sealed class ChannelTabConfig
    {
        public string DefaultTab { get; set; } = "home";
        public IReadOnlyList<ChannelTab> Tabs { get; set; } = Array.Empty<ChannelTab>();

        public static ChannelTabConfig Parse(JsonElement e)
        {
            // GET answers the config itself; PUT answers {success, result: {config}}
            var r = J.Result(e);
            if (r.ValueKind == JsonValueKind.Object && r.TryGetProperty("config", out var c) && c.ValueKind == JsonValueKind.Object) r = c;
            return new ChannelTabConfig
            {
                DefaultTab = J.Str(r, "defaultTab") ?? "home",
                Tabs = J.Array(r, "tabs").Select(t => new ChannelTab
                {
                    Id = J.Str(t, "id") ?? "",
                    Name = J.Str(t, "name") ?? "",
                    NameLocalized = SectionJson.Map(t, "nameLocalized"),
                    Visible = J.BoolOr(t, "visible", true),
                    Position = (int)J.Long(t, "position"),
                }).OrderBy(t => t.Position).ToList(),
            };
        }

        public static string ToJson(string defaultTab, IReadOnlyList<ChannelTab> tabs)
        {
            using var stream = new MemoryStream();
            using (var w = new Utf8JsonWriter(stream))
            {
                w.WriteStartObject();
                w.WriteString("defaultTab", defaultTab);
                w.WriteStartArray("tabs");
                for (var i = 0; i < tabs.Count; i++)
                {
                    w.WriteStartObject();
                    w.WriteString("id", tabs[i].Id);
                    w.WriteBoolean("visible", tabs[i].Visible);
                    w.WriteNumber("position", i);
                    w.WriteEndObject();
                }

                w.WriteEndArray();
                w.WriteEndObject();
            }

            return Encoding.UTF8.GetString(stream.ToArray());
        }
    }

    /// <summary>A page of what a picker lists, and where the next page starts.</summary>
    public sealed class PickPage
    {
        public PickPage(IReadOnlyList<SectionItem> items, string? next)
        {
            Items = items;
            Next = string.IsNullOrEmpty(next) ? null : next;
        }

        public IReadOnlyList<SectionItem> Items { get; }
        public string? Next { get; }
    }

    /// <summary>A video found by its link: whether visitors can see it, and whose it is.</summary>
    public sealed class PickedVideo
    {
        public SectionItem Item { get; set; } = new SectionItem("", "");
        public string ChannelId { get; set; } = "";
        public bool IsPublic { get; set; }
    }

    public interface IStudioLayoutApi
    {
        Task<IReadOnlyList<ChannelSection>> SectionsAsync(string channelId, string language, CancellationToken cancellationToken = default);
        Task<ChannelSection> CreateSectionAsync(string channelId, SectionInput input, string language, CancellationToken cancellationToken = default);
        Task<ChannelSection> UpdateSectionAsync(string channelId, string sectionId, SectionInput input, string language, CancellationToken cancellationToken = default);
        Task DeleteSectionAsync(string channelId, string sectionId, CancellationToken cancellationToken = default);
        Task ReorderSectionsAsync(string channelId, IReadOnlyList<string> sectionIds, CancellationToken cancellationToken = default);
        Task<ChannelTabConfig> TabsAsync(string channelId, CancellationToken cancellationToken = default);
        Task<ChannelTabConfig> SaveTabsAsync(string channelId, string defaultTab, IReadOnlyList<ChannelTab> tabs, CancellationToken cancellationToken = default);

        /// <summary>The channel's latest public videos, a page at a time.</summary>
        Task<PickPage> ChannelVideosAsync(string channelId, string? cursor, string language, CancellationToken cancellationToken = default);

        /// <summary>The channel's public playlists, a page at a time.</summary>
        Task<PickPage> ChannelPlaylistsAsync(string channelId, string? cursor, string language, CancellationToken cancellationToken = default);

        /// <summary>Search suggestions of one type (video, playlist or channel); an empty query lists the most viewed channels.</summary>
        Task<IReadOnlyList<SectionItem>> SuggestAsync(string query, string type, string? channelId, int limit, int offset, CancellationToken cancellationToken = default);

        /// <summary>A video by id, or null when there is none.</summary>
        Task<PickedVideo?> VideoAsync(string videoId, string language, CancellationToken cancellationToken = default);
    }

    /// <summary>Readers for the section and picker JSON.</summary>
    internal static class SectionJson
    {
        public static IReadOnlyList<string> Strings(JsonElement e, string name) =>
            J.Array(e, name).Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString() ?? "").Where(v => v.Length > 0).ToList();

        public static IReadOnlyDictionary<string, string> Map(JsonElement e, string name)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var o) && o.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in o.EnumerateObject())
                {
                    if (p.Value.ValueKind == JsonValueKind.String) map[p.Name] = p.Value.GetString() ?? "";
                }
            }

            return map;
        }

        private static string In(JsonElement e, string localized, string fallback, string language) =>
            Map(e, localized).TryGetValue(language, out var v) && !string.IsNullOrWhiteSpace(v) ? v : fallback;

        public static SectionItem Video(JsonElement v, string language) =>
            new SectionItem(J.Str(v, "id") ?? "", In(v, "titleLocalized", J.Str(v, "title") ?? "", language), J.Str(v, "thumbnailUrl"));

        public static SectionItem Playlist(JsonElement p, string language)
        {
            var name = J.Str(p, "name") ?? J.Str(p, "title") ?? "";
            name = In(p, "nameLocalized", In(p, "titleLocalized", name, language), language);
            var cover = J.Str(p, "thumbnailUrl");
            if (cover == null && p.TryGetProperty("cover", out var c) && c.ValueKind == JsonValueKind.Object) cover = J.Str(c, "thumbnailUrl");
            return new SectionItem(J.Str(p, "id") ?? "", name, cover);
        }

        public static SectionItem Channel(JsonElement c, string language) =>
            new SectionItem(J.Str(c, "id") ?? "", In(c, "nameLocalized", J.Str(c, "name") ?? "", language), J.Str(c, "avatarUrl"), round: true,
                subtitle: J.Str(c, "handle") is { Length: > 0 } h ? "@" + h : null);

        /// <summary>Whether visitors can see a video, so a section may show it (web isPublicVideo).</summary>
        public static bool IsPublic(JsonElement v)
        {
            if (J.Bool(v, "isDeleted") || J.Bool(v, "isHidden")) return false;
            if (v.TryGetProperty("isPublic", out var p) && p.ValueKind == JsonValueKind.False) return false;
            var status = J.Str(v, "uploadStatus");
            return string.IsNullOrEmpty(status) || status == "ready";
        }

        /// <summary>A list page: <c>{data, cursor | pagination.nextCursor}</c>, or the same under result.</summary>
        public static (IReadOnlyList<JsonElement> Items, string? Next) Page(JsonElement root, string listName)
        {
            var r = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Array ? root : J.Result(root);
            var items = J.Array(r, "data").ToList();
            if (items.Count == 0) items = J.Array(r, listName).ToList();
            var next = J.Str(r, "cursor") ?? J.Str(r, "nextCursor");
            if (next == null && r.ValueKind == JsonValueKind.Object && r.TryGetProperty("pagination", out var pg) && pg.ValueKind == JsonValueKind.Object) next = J.Str(pg, "nextCursor");
            return (items, next);
        }
    }

    public sealed class StudioLayoutClient : IStudioLayoutApi
    {
        private const int PickerPage = 30;
        private readonly StudioHttpClient _http;

        public StudioLayoutClient(StudioHttpClient http) => _http = http;

        private static string Channel(string channelId) => "/api/channels/" + StudioHttpClient.Segment(channelId);

        private static ChannelSection Section(JsonElement root, string language)
        {
            var r = J.Result(root);
            return ChannelSection.Parse(r.ValueKind == JsonValueKind.Object && r.TryGetProperty("section", out var s) ? s : r, language);
        }

        public async Task<IReadOnlyList<ChannelSection>> SectionsAsync(string channelId, string language, CancellationToken cancellationToken = default)
        {
            using var doc = await _http.SendJsonAsync(HttpMethod.Get, Channel(channelId) + "/sections/populated", channelId, null, null, cancellationToken).ConfigureAwait(false);
            return J.Array(J.Result(doc.RootElement), "sections").Select(s => ChannelSection.Parse(s, language)).ToList();
        }

        public async Task<ChannelSection> CreateSectionAsync(string channelId, SectionInput input, string language, CancellationToken cancellationToken = default)
        {
            using var doc = await _http.SendJsonAsync(HttpMethod.Post, Channel(channelId) + "/sections", channelId, input.ToJson(create: true), null, cancellationToken).ConfigureAwait(false);
            return Section(doc.RootElement, language);
        }

        public async Task<ChannelSection> UpdateSectionAsync(string channelId, string sectionId, SectionInput input, string language, CancellationToken cancellationToken = default)
        {
            using var doc = await _http.SendJsonAsync(HttpMethod.Put, Channel(channelId) + "/sections/" + StudioHttpClient.Segment(sectionId), channelId, input.ToJson(create: false), null, cancellationToken).ConfigureAwait(false);
            return Section(doc.RootElement, language);
        }

        public async Task DeleteSectionAsync(string channelId, string sectionId, CancellationToken cancellationToken = default)
        {
            using var doc = await _http.SendJsonAsync(HttpMethod.Delete, Channel(channelId) + "/sections/" + StudioHttpClient.Segment(sectionId), channelId, null, null, cancellationToken).ConfigureAwait(false);
        }

        public async Task ReorderSectionsAsync(string channelId, IReadOnlyList<string> sectionIds, CancellationToken cancellationToken = default)
        {
            using var stream = new MemoryStream();
            using (var w = new Utf8JsonWriter(stream))
            {
                w.WriteStartObject();
                w.WriteStartArray("sectionIds");
                foreach (var id in sectionIds) w.WriteStringValue(id);
                w.WriteEndArray();
                w.WriteEndObject();
            }

            using var doc = await _http.SendJsonAsync(new HttpMethod("PATCH"), Channel(channelId) + "/sections/reorder", channelId, Encoding.UTF8.GetString(stream.ToArray()), null, cancellationToken).ConfigureAwait(false);
        }

        public async Task<ChannelTabConfig> TabsAsync(string channelId, CancellationToken cancellationToken = default)
        {
            using var doc = await _http.SendJsonAsync(HttpMethod.Get, Channel(channelId) + "/tabs", channelId, null, null, cancellationToken).ConfigureAwait(false);
            return ChannelTabConfig.Parse(doc.RootElement);
        }

        public async Task<ChannelTabConfig> SaveTabsAsync(string channelId, string defaultTab, IReadOnlyList<ChannelTab> tabs, CancellationToken cancellationToken = default)
        {
            using var doc = await _http.SendJsonAsync(HttpMethod.Put, Channel(channelId) + "/tabs", channelId, ChannelTabConfig.ToJson(defaultTab, tabs), null, cancellationToken).ConfigureAwait(false);
            return ChannelTabConfig.Parse(doc.RootElement);
        }

        public async Task<PickPage> ChannelVideosAsync(string channelId, string? cursor, string language, CancellationToken cancellationToken = default)
        {
            var query = new Dictionary<string, string> { ["limit"] = "30", ["sort"] = "latest" };
            if (!string.IsNullOrEmpty(cursor)) query["cursor"] = cursor!;
            using var doc = await _http.SendJsonAsync(HttpMethod.Get, Channel(channelId) + "/videos", channelId, null, query, cancellationToken).ConfigureAwait(false);
            var (items, next) = SectionJson.Page(doc.RootElement, "videos");
            return new PickPage(items.Where(SectionJson.IsPublic).Select(v => SectionJson.Video(v, language)).ToList(), next);
        }

        public async Task<PickPage> ChannelPlaylistsAsync(string channelId, string? cursor, string language, CancellationToken cancellationToken = default)
        {
            var query = new Dictionary<string, string> { ["limit"] = "30" };
            if (!string.IsNullOrEmpty(cursor)) query["cursor"] = cursor!;
            using var doc = await _http.SendJsonAsync(HttpMethod.Get, Channel(channelId) + "/playlists", channelId, null, query, cancellationToken).ConfigureAwait(false);
            var (items, next) = SectionJson.Page(doc.RootElement, "playlists");
            return new PickPage(items.Where(p => !(p.TryGetProperty("isPublic", out var v) && v.ValueKind == JsonValueKind.False)).Select(p => SectionJson.Playlist(p, language)).ToList(), next);
        }

        public async Task<IReadOnlyList<SectionItem>> SuggestAsync(string query, string type, string? channelId, int limit, int offset, CancellationToken cancellationToken = default)
        {
            var q = new Dictionary<string, string>
            {
                ["q"] = query,
                ["limit"] = limit.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["types"] = type,
            };
            if (offset > 0) q["offset"] = offset.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (!string.IsNullOrEmpty(channelId)) q["channelId"] = channelId!;
            using var doc = await _http.SendJsonAsync(HttpMethod.Get, "/api/search/suggestions", null, null, q, cancellationToken).ConfigureAwait(false);
            var root = doc.RootElement;
            var list = root.ValueKind == JsonValueKind.Array ? root.EnumerateArray().ToList() : J.Array(root, "data").ToList();
            return list.Where(s => !string.IsNullOrEmpty(J.Str(s, "id")))
                .Select(s => new SectionItem(J.Str(s, "id")!, J.Str(s, "text") ?? "", J.Str(s, "thumbnailUrl"), round: type == "channel", subtitle: J.Str(s, "subtitle")))
                .ToList();
        }

        public async Task<PickedVideo?> VideoAsync(string videoId, string language, CancellationToken cancellationToken = default)
        {
            try
            {
                using var doc = await _http.SendJsonAsync(HttpMethod.Get, "/api/videos/" + StudioHttpClient.Segment(videoId), null, null,
                    new Dictionary<string, string> { ["for"] = "edit" }, cancellationToken).ConfigureAwait(false);
                var v = J.Result(doc.RootElement);
                if (v.ValueKind == JsonValueKind.Object && v.TryGetProperty("video", out var inner) && inner.ValueKind == JsonValueKind.Object) v = inner;
                if (J.Str(v, "id") == null) return null;
                return new PickedVideo { Item = SectionJson.Video(v, language), ChannelId = J.Str(v, "channelId") ?? "", IsPublic = SectionJson.IsPublic(v) };
            }
            catch (StudioApiException e) when (e.Status == 404 || e.Status == 403)
            {
                return null;
            }
        }
    }
}
