using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AlUmmahNow.CoreBridge.Studio
{
    /// <summary>public: listed; unlisted: anyone with the link, never listed; private: only you and the channel's managers.</summary>
    public enum PlaylistVisibility { Public, Unlisted, Private }

    /// <summary>Manual (your own order) or automatic by a field.</summary>
    public enum PlaylistSortMode { Manual, Auto }

    public enum PlaylistSortField { Added, Published, Title, Views, Duration }

    public enum PlaylistSortDirection { Asc, Desc }

    /// <summary>How a playlist orders its videos (shared-types PlaylistSort; manual, added, newest first by default).</summary>
    public sealed class PlaylistSort : IEquatable<PlaylistSort>
    {
        public PlaylistSortMode Mode { get; set; } = PlaylistSortMode.Manual;
        public PlaylistSortField Field { get; set; } = PlaylistSortField.Added;
        public PlaylistSortDirection Direction { get; set; } = PlaylistSortDirection.Desc;

        public PlaylistSort Clone() => new PlaylistSort { Mode = Mode, Field = Field, Direction = Direction };

        public bool Equals(PlaylistSort? other) => other != null && Mode == other.Mode && Field == other.Field && Direction == other.Direction;

        public override bool Equals(object? obj) => Equals(obj as PlaylistSort);

        public override int GetHashCode() => ((int)Mode * 31 + (int)Field) * 31 + (int)Direction;

        internal static PlaylistSort Read(JsonElement e) => new PlaylistSort
        {
            Mode = J.Str(e, "sortMode") == "auto" ? PlaylistSortMode.Auto : PlaylistSortMode.Manual,
            Field = StudioPlaylists.Parse(J.Str(e, "sortField"), PlaylistSortField.Added),
            Direction = J.Str(e, "sortDirection") == "asc" ? PlaylistSortDirection.Asc : PlaylistSortDirection.Desc,
        };
    }

    /// <summary>A channel playlist as Manage Playlists lists it.</summary>
    public sealed class StudioPlaylistInfo
    {
        public string Id { get; set; } = "";
        public string Title { get; set; } = "";
        public IReadOnlyDictionary<string, string> TitleLocalized { get; set; } = new Dictionary<string, string>();
        public string Description { get; set; } = "";
        public IReadOnlyDictionary<string, string> DescriptionLocalized { get; set; } = new Dictionary<string, string>();
        public PlaylistVisibility Visibility { get; set; } = PlaylistVisibility.Public;
        public PlaylistSort Sort { get; set; } = new PlaylistSort();
        public int VideosCount { get; set; }
        public string? ThumbnailUrl { get; set; }
        public string? CoverVideoId { get; set; }

        public string TitleIn(string language) => StudioPlaylists.In(Title, TitleLocalized, language);

        internal static StudioPlaylistInfo Read(JsonElement p) => new StudioPlaylistInfo
        {
            Id = J.Str(p, "id") ?? "",
            Title = J.Str(p, "title") ?? J.Str(p, "name") ?? "",
            TitleLocalized = StudioPlaylists.Localized(p, "titleLocalized"),
            Description = J.Str(p, "description") ?? "",
            DescriptionLocalized = StudioPlaylists.Localized(p, "descriptionLocalized"),
            Visibility = StudioPlaylists.VisibilityOf(p),
            Sort = PlaylistSort.Read(p),
            VideosCount = p.TryGetProperty("videosCount", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetInt32() : J.Array(p, "videos").Count(),
            ThumbnailUrl = J.Str(p, "thumbnailUrl"),
            CoverVideoId = J.Str(p, "coverVideoId"),
        };
    }

    public sealed class StudioPlaylistPage
    {
        public IReadOnlyList<StudioPlaylistInfo> Items { get; set; } = Array.Empty<StudioPlaylistInfo>();
        public string? Cursor { get; set; }
    }

    /// <summary>A video in a playlist (null <see cref="Video"/>: deleted, hidden or no longer viewable).</summary>
    public sealed class StudioPlaylistItem
    {
        public string Id { get; set; } = "";
        public int Position { get; set; }
        public StudioPlaylistVideo? Video { get; set; }
    }

    public sealed class StudioPlaylistVideo
    {
        public string Id { get; set; } = "";
        public string Title { get; set; } = "";
        public IReadOnlyDictionary<string, string> TitleLocalized { get; set; } = new Dictionary<string, string>();
        public string? ThumbnailUrl { get; set; }
        public double? Duration { get; set; }
        public bool IsPublic { get; set; } = true;
        public bool IsShort { get; set; }
        public string? UploadStatus { get; set; }

        public string TitleIn(string language) => StudioPlaylists.In(Title, TitleLocalized, language);
    }

    /// <summary>GET /api/playlists/:id/items: the playlist's details and one page of its videos.</summary>
    public sealed class StudioPlaylistManagePage
    {
        public StudioPlaylistInfo Playlist { get; set; } = new StudioPlaylistInfo();
        public IReadOnlyList<StudioPlaylistItem> Items { get; set; } = Array.Empty<StudioPlaylistItem>();
        public int? NextOffset { get; set; }
    }

    /// <summary>The answer of an add (shared-types PlaylistBulkAddResult).</summary>
    public sealed class PlaylistAddResult
    {
        /// <summary>done: every valid id is in; queued: the rest runs as <see cref="JobId"/>; failed: nothing could be queued (admin flagged).</summary>
        public string Status { get; set; } = "done";
        public int Added { get; set; }
        public int AlreadyInPlaylist { get; set; }
        public int NotInChannel { get; set; }
        public int Pending { get; set; }
        public int VideosCount { get; set; }
        public string? JobId { get; set; }

        internal static PlaylistAddResult Read(JsonElement e) => new PlaylistAddResult
        {
            Status = J.Str(e, "status") ?? "done",
            Added = StudioPlaylists.Int(e, "added"),
            AlreadyInPlaylist = StudioPlaylists.Int(e, "alreadyInPlaylist"),
            NotInChannel = StudioPlaylists.Int(e, "notInChannel"),
            Pending = StudioPlaylists.Int(e, "pending"),
            VideosCount = StudioPlaylists.Int(e, "videosCount"),
            JobId = J.Str(e, "jobId"),
        };
    }

    /// <summary>A queued add's state (shared-types PlaylistAddJobStatus): the server runs it and flags failures to admin.</summary>
    public sealed class PlaylistAddJob
    {
        public string Id { get; set; } = "";
        public string Status { get; set; } = "queued";
        public int Total { get; set; }
        public int Processed { get; set; }
        public int Added { get; set; }
        public int NotInChannel { get; set; }
        public bool IsFinished => Status == "succeeded" || Status == "failed";

        internal static PlaylistAddJob Read(JsonElement e) => new PlaylistAddJob
        {
            Id = J.Str(e, "id") ?? "",
            Status = J.Str(e, "status") ?? "queued",
            Total = StudioPlaylists.Int(e, "total"),
            Processed = StudioPlaylists.Int(e, "processed"),
            Added = StudioPlaylists.Int(e, "added"),
            NotInChannel = StudioPlaylists.Int(e, "notInChannel"),
        };
    }

    /// <summary>A new playlist, or the details to save (only set fields are sent).</summary>
    public sealed class PlaylistDraft
    {
        public IDictionary<string, string> Titles { get; } = new Dictionary<string, string>();
        public IDictionary<string, string> Descriptions { get; } = new Dictionary<string, string>();
        public PlaylistVisibility Visibility { get; set; } = PlaylistVisibility.Public;
        public PlaylistSort Sort { get; set; } = new PlaylistSort();

        /// <summary>A video of the playlist as its cover; null: automatic (the first video).</summary>
        public string? CoverVideoId { get; set; }

        /// <summary>New playlists only: the chosen videos, in order (the API adds them in the same request).</summary>
        public IList<string> VideoIds { get; } = new List<string>();

        /// <summary>A change of order alone: only sortMode, sortField and sortDirection are sent (the web's changeSort).</summary>
        public bool SortOnly { get; set; }
    }

    /// <summary>Studio → Playlists (web PlaylistManager, NewPlaylistPage, PlaylistEditor), with the channelId header.</summary>
    public interface IStudioPlaylistsApi
    {
        /// <summary>GET /api/playlists?channelId&amp;q&amp;cursor&amp;limit</summary>
        Task<StudioPlaylistPage> ListAsync(string channelId, string? search, string? cursor, int limit = 20, CancellationToken cancellationToken = default);

        /// <summary>POST /api/playlists: the new playlist, and what happened to its videos.</summary>
        Task<(StudioPlaylistInfo Playlist, PlaylistAddResult? Add)> CreateAsync(string channelId, PlaylistDraft draft, CancellationToken cancellationToken = default);

        /// <summary>PATCH /api/playlists/:id (details, visibility, order, cover).</summary>
        Task<StudioPlaylistInfo> SaveAsync(string channelId, string playlistId, PlaylistDraft draft, CancellationToken cancellationToken = default);

        /// <summary>DELETE /api/playlists/:id</summary>
        Task DeleteAsync(string channelId, string playlistId, CancellationToken cancellationToken = default);

        /// <summary>GET /api/playlists/:id/items?offset&amp;limit</summary>
        Task<StudioPlaylistManagePage> ItemsAsync(string channelId, string playlistId, int offset, int limit, CancellationToken cancellationToken = default);

        /// <summary>POST /api/playlists/:id/videos/bulk: up to 1000; over 200 the rest is queued as a server job.</summary>
        Task<PlaylistAddResult> AddAsync(string channelId, string playlistId, IReadOnlyList<string> videoIds, CancellationToken cancellationToken = default);

        /// <summary>POST /api/playlists/:id/videos/remove</summary>
        Task RemoveAsync(string channelId, string playlistId, IReadOnlyList<string> videoIds, CancellationToken cancellationToken = default);

        /// <summary>PUT /api/playlists/:id/videos/order (manual playlists; 409 for an automatic one).</summary>
        Task ReorderAsync(string channelId, string playlistId, IReadOnlyList<string> videoIds, CancellationToken cancellationToken = default);

        /// <summary>GET /api/playlists/:id/jobs/:jobId</summary>
        Task<PlaylistAddJob> JobAsync(string channelId, string playlistId, string jobId, CancellationToken cancellationToken = default);

        /// <summary>POST /api/playlists/:id/jobs/:jobId/retry</summary>
        Task<PlaylistAddJob> RetryJobAsync(string channelId, string playlistId, string jobId, CancellationToken cancellationToken = default);
    }

    public static class StudioPlaylists
    {
        /// <summary>Server limits (shared-types playlist-bulk): one add, the synchronous part, and a playlist's size.</summary>
        public const int BulkMax = 1000, SyncMax = 200, MaxVideos = 1000;

        public const int MaxTitle = 150, MaxDescription = 5000, PageSize = 20, ItemsPageSize = 100;

        public static readonly IReadOnlyList<PlaylistSortField> Fields = new[] { PlaylistSortField.Added, PlaylistSortField.Published, PlaylistSortField.Title, PlaylistSortField.Views, PlaylistSortField.Duration };

        public static string Key(PlaylistVisibility v) => v == PlaylistVisibility.Unlisted ? "unlisted" : v == PlaylistVisibility.Private ? "private" : "public";

        public static string Key(PlaylistSortField f) => f.ToString().ToLowerInvariant();

        internal static T Parse<T>(string? value, T fallback) where T : struct =>
            value != null && Enum.TryParse<T>(value, true, out var parsed) ? parsed : fallback;

        internal static int Int(JsonElement e, string name) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : 0;

        internal static PlaylistVisibility VisibilityOf(JsonElement p)
        {
            var v = J.Str(p, "visibility");
            if (v == "unlisted") return PlaylistVisibility.Unlisted;
            if (v == "private") return PlaylistVisibility.Private;
            if (v == "public") return PlaylistVisibility.Public;
            if (J.Bool(p, "isUnlisted")) return PlaylistVisibility.Unlisted;
            return p.TryGetProperty("isPublic", out var pub) && pub.ValueKind == JsonValueKind.False ? PlaylistVisibility.Private : PlaylistVisibility.Public;
        }

        internal static IReadOnlyDictionary<string, string> Localized(JsonElement e, string name)
        {
            var map = new Dictionary<string, string>();
            if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var o) && o.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in o.EnumerateObject())
                {
                    if (p.Value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(p.Value.GetString())) map[p.Name] = p.Value.GetString()!;
                }
            }
            return map;
        }

        internal static string In(string fallback, IReadOnlyDictionary<string, string> localized, string language) =>
            localized.TryGetValue(language, out var t) && !string.IsNullOrWhiteSpace(t) ? t : fallback;

        /// <summary>The JSON body of a create or save (createBody / patchBody on the web).</summary>
        private static void WriteSort(Utf8JsonWriter w, PlaylistSort sort)
        {
            w.WriteString("sortMode", sort.Mode == PlaylistSortMode.Auto ? "auto" : "manual");
            w.WriteString("sortField", Key(sort.Field));
            w.WriteString("sortDirection", sort.Direction == PlaylistSortDirection.Asc ? "asc" : "desc");
        }

        public static string Body(PlaylistDraft draft, bool create)
        {
            using var stream = new MemoryStream();
            using (var w = new Utf8JsonWriter(stream))
            {
                w.WriteStartObject();
                if (draft.SortOnly && !create)
                {
                    WriteSort(w, draft.Sort);
                    w.WriteEndObject();
                    w.Flush();
                    return Encoding.UTF8.GetString(stream.ToArray());
                }
                Text(w, "title", "titleLocalized", draft.Titles, MaxTitle);
                Text(w, "description", "descriptionLocalized", draft.Descriptions, MaxDescription);
                w.WriteString("visibility", Key(draft.Visibility));
                w.WriteBoolean("isPublic", draft.Visibility != PlaylistVisibility.Private);
                WriteSort(w, draft.Sort);
                if (create)
                {
                    if (draft.VideoIds.Count > 0)
                    {
                        w.WriteStartArray("videos");
                        foreach (var id in Unique(draft.VideoIds).Take(BulkMax)) w.WriteStringValue(id);
                        w.WriteEndArray();
                    }
                }
                else if (draft.CoverVideoId != null)
                {
                    w.WriteString("coverVideoId", draft.CoverVideoId);
                }
                else
                {
                    w.WriteNull("coverVideoId");
                }
                w.WriteEndObject();
            }
            return Encoding.UTF8.GetString(stream.ToArray());
        }

        private static void Text(Utf8JsonWriter w, string field, string localizedField, IDictionary<string, string> values, int max)
        {
            var localized = new Dictionary<string, string>();
            foreach (var language in new[] { "en", "ar" })
            {
                if (!values.TryGetValue(language, out var value) || string.IsNullOrWhiteSpace(value)) continue;
                var text = value.Trim();
                if (text.Length > max) text = text.Substring(0, char.IsHighSurrogate(text[max - 1]) ? max - 1 : max).TrimEnd();
                localized[language] = text;
            }
            if (localized.TryGetValue("en", out var fallback) || localized.TryGetValue("ar", out fallback)) w.WriteString(field, fallback);
            else if (field == "description") w.WriteString(field, "");
            w.WriteStartObject(localizedField);
            foreach (var kv in localized) w.WriteString(kv.Key, kv.Value);
            w.WriteEndObject();
        }

        /// <summary>Ids once each, trimmed, in the order given (shared-types uniqueVideoIds).</summary>
        public static List<string> Unique(IEnumerable<string> ids)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var list = new List<string>();
            foreach (var id in ids)
            {
                var t = (id ?? "").Trim();
                if (t.Length > 0 && seen.Add(t)) list.Add(t);
            }
            return list;
        }

        internal static string Ids(IReadOnlyList<string> ids)
        {
            using var stream = new MemoryStream();
            using (var w = new Utf8JsonWriter(stream))
            {
                w.WriteStartObject();
                w.WriteStartArray("videoIds");
                foreach (var id in Unique(ids)) w.WriteStringValue(id);
                w.WriteEndArray();
                w.WriteEndObject();
            }
            return Encoding.UTF8.GetString(stream.ToArray());
        }
    }

    /// <summary><see cref="IStudioPlaylistsApi"/> over <see cref="StudioHttpClient"/>.</summary>
    public sealed class StudioPlaylistsClient : IStudioPlaylistsApi
    {
        private readonly StudioHttpClient _http;

        public StudioPlaylistsClient(StudioHttpClient http) => _http = http ?? throw new ArgumentNullException(nameof(http));

        private static string Path(string playlistId) => "/api/playlists/" + StudioHttpClient.Segment(playlistId);

        public async Task<StudioPlaylistPage> ListAsync(string channelId, string? search, string? cursor, int limit = 20, CancellationToken cancellationToken = default)
        {
            var query = new Dictionary<string, string>
            {
                ["channelId"] = channelId,
                ["limit"] = Math.Max(1, Math.Min(100, limit)).ToString(CultureInfo.InvariantCulture),
            };
            if (!string.IsNullOrWhiteSpace(search)) query["q"] = search!.Trim();
            if (!string.IsNullOrEmpty(cursor)) query["cursor"] = cursor!;
            using var doc = await _http.SendJsonAsync(HttpMethod.Get, "/api/playlists", channelId, null, query, cancellationToken).ConfigureAwait(false);
            var root = doc.RootElement;
            var next = J.Str(root, "cursor");
            return new StudioPlaylistPage
            {
                Items = J.Array(root, "data").Select(StudioPlaylistInfo.Read).Where(p => p.Id.Length > 0).ToList(),
                Cursor = string.IsNullOrEmpty(next) ? null : next,
            };
        }

        public async Task<(StudioPlaylistInfo Playlist, PlaylistAddResult? Add)> CreateAsync(string channelId, PlaylistDraft draft, CancellationToken cancellationToken = default)
        {
            using var doc = await _http.SendJsonAsync(HttpMethod.Post, "/api/playlists", channelId, StudioPlaylists.Body(draft, create: true), null, cancellationToken).ConfigureAwait(false);
            var result = J.Result(doc.RootElement);
            var playlist = result.TryGetProperty("playlist", out var p) ? StudioPlaylistInfo.Read(p) : throw new StudioApiException("The new playlist was not returned", 200);
            var add = result.TryGetProperty("add", out var a) && a.ValueKind == JsonValueKind.Object ? PlaylistAddResult.Read(a) : null;
            return (playlist, add);
        }

        public async Task<StudioPlaylistInfo> SaveAsync(string channelId, string playlistId, PlaylistDraft draft, CancellationToken cancellationToken = default)
        {
            using var doc = await _http.SendJsonAsync(new HttpMethod("PATCH"), Path(playlistId), channelId, StudioPlaylists.Body(draft, create: false), null, cancellationToken).ConfigureAwait(false);
            var result = J.Result(doc.RootElement);
            return result.TryGetProperty("playlist", out var p) ? StudioPlaylistInfo.Read(p) : throw new StudioApiException("The saved playlist was not returned", 200);
        }

        public async Task DeleteAsync(string channelId, string playlistId, CancellationToken cancellationToken = default) =>
            (await _http.SendJsonAsync(HttpMethod.Delete, Path(playlistId), channelId, null, null, cancellationToken).ConfigureAwait(false)).Dispose();

        public async Task<StudioPlaylistManagePage> ItemsAsync(string channelId, string playlistId, int offset, int limit, CancellationToken cancellationToken = default)
        {
            var query = new Dictionary<string, string>
            {
                ["offset"] = Math.Max(0, offset).ToString(CultureInfo.InvariantCulture),
                ["limit"] = Math.Max(1, Math.Min(StudioPlaylists.ItemsPageSize, limit)).ToString(CultureInfo.InvariantCulture),
            };
            using var doc = await _http.SendJsonAsync(HttpMethod.Get, Path(playlistId) + "/items", channelId, null, query, cancellationToken).ConfigureAwait(false);
            var result = J.Result(doc.RootElement);
            return new StudioPlaylistManagePage
            {
                Playlist = result.TryGetProperty("playlist", out var p) ? StudioPlaylistInfo.Read(p) : new StudioPlaylistInfo { Id = playlistId },
                Items = J.Array(result, "items").Select(ReadItem).ToList(),
                NextOffset = result.TryGetProperty("nextOffset", out var n) && n.ValueKind == JsonValueKind.Number ? n.GetInt32() : (int?)null,
            };
        }

        private static StudioPlaylistItem ReadItem(JsonElement e)
        {
            StudioPlaylistVideo? video = null;
            if (e.TryGetProperty("video", out var v) && v.ValueKind == JsonValueKind.Object)
            {
                video = new StudioPlaylistVideo
                {
                    Id = J.Str(v, "id") ?? "",
                    Title = J.Str(v, "title") ?? "",
                    TitleLocalized = StudioPlaylists.Localized(v, "titleLocalized"),
                    ThumbnailUrl = J.Str(v, "thumbnailUrl"),
                    Duration = v.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetDouble() : (double?)null,
                    IsPublic = !(v.TryGetProperty("isPublic", out var pub) && pub.ValueKind == JsonValueKind.False),
                    IsShort = J.Bool(v, "isShort"),
                    UploadStatus = J.Str(v, "uploadStatus"),
                };
            }
            return new StudioPlaylistItem { Id = J.Str(e, "id") ?? video?.Id ?? "", Position = StudioPlaylists.Int(e, "position"), Video = video };
        }

        public async Task<PlaylistAddResult> AddAsync(string channelId, string playlistId, IReadOnlyList<string> videoIds, CancellationToken cancellationToken = default)
        {
            if (videoIds.Count > StudioPlaylists.BulkMax) throw new ArgumentOutOfRangeException(nameof(videoIds), "At most 1000 videos per add");
            using var doc = await _http.SendJsonAsync(HttpMethod.Post, Path(playlistId) + "/videos/bulk", channelId, StudioPlaylists.Ids(videoIds), null, cancellationToken).ConfigureAwait(false);
            return PlaylistAddResult.Read(J.Result(doc.RootElement));
        }

        public async Task RemoveAsync(string channelId, string playlistId, IReadOnlyList<string> videoIds, CancellationToken cancellationToken = default) =>
            (await _http.SendJsonAsync(HttpMethod.Post, Path(playlistId) + "/videos/remove", channelId, StudioPlaylists.Ids(videoIds), null, cancellationToken).ConfigureAwait(false)).Dispose();

        public async Task ReorderAsync(string channelId, string playlistId, IReadOnlyList<string> videoIds, CancellationToken cancellationToken = default) =>
            (await _http.SendJsonAsync(HttpMethod.Put, Path(playlistId) + "/videos/order", channelId, StudioPlaylists.Ids(videoIds), null, cancellationToken).ConfigureAwait(false)).Dispose();

        public async Task<PlaylistAddJob> JobAsync(string channelId, string playlistId, string jobId, CancellationToken cancellationToken = default)
        {
            using var doc = await _http.SendJsonAsync(HttpMethod.Get, Path(playlistId) + "/jobs/" + StudioHttpClient.Segment(jobId), channelId, null, null, cancellationToken).ConfigureAwait(false);
            return PlaylistAddJob.Read(J.Result(doc.RootElement));
        }

        public async Task<PlaylistAddJob> RetryJobAsync(string channelId, string playlistId, string jobId, CancellationToken cancellationToken = default)
        {
            using var doc = await _http.SendJsonAsync(HttpMethod.Post, Path(playlistId) + "/jobs/" + StudioHttpClient.Segment(jobId) + "/retry", channelId, null, null, cancellationToken).ConfigureAwait(false);
            return PlaylistAddJob.Read(J.Result(doc.RootElement));
        }
    }
}
