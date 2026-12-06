using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AlUmmahNow.CoreBridge.Studio
{
    /// <summary>The YouTube channel an import reads.</summary>
    public sealed class YtChannelSummary
    {
        public string Id { get; set; } = "";
        public string Title { get; set; } = "";
        public string? ThumbnailUrl { get; set; }
        public long? VideoCount { get; set; }
    }

    public sealed class YtImportCounts
    {
        public int Videos { get; set; }
        public int Selected { get; set; }
        public int Matched { get; set; }
        public int Uploading { get; set; }
        public int Processing { get; set; }
        public int Ready { get; set; }
        public int Failed { get; set; }
        public int Playlists { get; set; }
    }

    /// <summary>
    /// One Move from YouTube (wiki AUN-YT-IMPORT). Status: listing, ready, importing, finished, cancelled, failed.
    /// Visibility mode: keep (each video's YouTube visibility) or private.
    /// </summary>
    public sealed class YtImport
    {
        public string Id { get; set; } = "";
        public string ChannelId { get; set; } = "";
        public string Status { get; set; } = "listing";
        public YtChannelSummary? YtChannel { get; set; }
        public bool Captions { get; set; }
        public string VisibilityMode { get; set; } = "keep";
        public bool Connected { get; set; }
        public string? Error { get; set; }
        public YtImportCounts Counts { get; set; } = new YtImportCounts();
        public DateTimeOffset? CreatedAt { get; set; }
        public DateTimeOffset? FinishedAt { get; set; }
    }

    /// <summary>Which Takeout file is a video's: a zip part's entry, or a loose file (empty <see cref="ZipName"/>). By: id, title or manual.</summary>
    public sealed class YtFileMatch : IEquatable<YtFileMatch>
    {
        public string ZipName { get; set; } = "";
        public string EntryName { get; set; } = "";
        public string FileName { get; set; } = "";
        public long Size { get; set; }
        public string By { get; set; } = "manual";

        /// <summary>The file's key: zip part and entry, or the loose file's name.</summary>
        public string Key => ZipName.Length > 0 ? ZipName + "/" + EntryName : EntryName;

        public bool Equals(YtFileMatch? other) =>
            other != null && other.ZipName == ZipName && other.EntryName == EntryName && other.FileName == FileName && other.Size == Size && other.By == By;

        public override bool Equals(object? obj) => Equals(obj as YtFileMatch);

        public override int GetHashCode() => Key.GetHashCode();

        public YtFileMatch With(string by) => new YtFileMatch { ZipName = ZipName, EntryName = EntryName, FileName = FileName, Size = Size, By = by };
    }

    /// <summary>
    /// A YouTube video of the import. State: available, selected, uploading, processing, ready, failed, imported.
    /// Thumbnail and captions steps: none, pending, waiting_quota, done, failed.
    /// </summary>
    public sealed class YtImportItem
    {
        public string Id { get; set; } = "";
        public string YtVideoId { get; set; } = "";
        public string Title { get; set; } = "";
        public DateTimeOffset? PublishedAt { get; set; }
        public DateTimeOffset? PublishAt { get; set; }
        public double? DurationSeconds { get; set; }

        /// <summary>public, unlisted or private.</summary>
        public string YtVisibility { get; set; } = "public";
        public bool MadeForKids { get; set; }
        public string? ThumbnailUrl { get; set; }
        public bool Selected { get; set; }
        public YtFileMatch? Match { get; set; }
        public string? VideoId { get; set; }
        public string State { get; set; } = "available";
        public string Thumbnail { get; set; } = "none";
        public string Captions { get; set; } = "none";
        public string? Error { get; set; }

        public YtImportItem Copy() => (YtImportItem)MemberwiseClone();
    }

    public sealed class YtImportPlaylist
    {
        public string YtPlaylistId { get; set; } = "";
        public string Title { get; set; } = "";
        public string YtVisibility { get; set; } = "public";

        /// <summary>The playlist's YouTube video ids, in its order.</summary>
        public IReadOnlyList<string> YtVideoIds { get; set; } = Array.Empty<string>();
        public bool Selected { get; set; }
    }

    /// <summary>GET status: whether the feature is ready here, whether captions can be asked for, and the latest import.</summary>
    public sealed class YtImportStatus
    {
        public bool Ready { get; set; }
        public bool CaptionsAvailable { get; set; }
        public YtImport? Import { get; set; }
    }

    public sealed class YtImportDetail
    {
        public YtImport Import { get; set; } = new YtImport();
        public IReadOnlyList<YtImportItem> Items { get; set; } = Array.Empty<YtImportItem>();
        public IReadOnlyList<YtImportPlaylist> Playlists { get; set; } = Array.Empty<YtImportPlaylist>();
    }

    /// <summary>Studio → Content → Move from YouTube (api-videos /api/youtube-import, wiki AUN-YT-IMPORT).</summary>
    public interface IYoutubeImportApi
    {
        Task<YtImportStatus> StatusAsync(string channelId, CancellationToken cancellationToken = default);

        /// <summary>The Google consent page; Google sends the browser back to the web wizard, which finishes the connection.</summary>
        Task<string> StartOAuthAsync(string channelId, bool captions, string locale, CancellationToken cancellationToken = default);

        Task<YtImportDetail> ImportAsync(string channelId, string importId, CancellationToken cancellationToken = default);

        Task<YtImport> SaveSelectionAsync(string channelId, string importId, IReadOnlyList<string> itemIds, IReadOnlyList<string> playlistIds, string visibilityMode, CancellationToken cancellationToken = default);

        /// <summary>One entry per chosen video (null: no file), sent in calls of <see cref="YoutubeImportClient.MatchesPerCall"/>.</summary>
        Task<int> SaveMatchesAsync(string channelId, string importId, IReadOnlyList<KeyValuePair<string, YtFileMatch?>> matches, CancellationToken cancellationToken = default);

        Task<YtImport> StartAsync(string channelId, string importId, CancellationToken cancellationToken = default);

        Task<YtImportItem> RetryItemAsync(string channelId, string importId, string itemId, CancellationToken cancellationToken = default);

        Task<YtImport> CancelAsync(string channelId, string importId, CancellationToken cancellationToken = default);

        /// <summary>youtube_video_id,youtube_url,al_ummah_now_url,title for each imported video.</summary>
        Task<byte[]> LinkBackCsvAsync(string channelId, string importId, CancellationToken cancellationToken = default);
    }

    public sealed class YoutubeImportClient : IYoutubeImportApi
    {
        /// <summary>The server takes at most this many matches per call.</summary>
        public const int MatchesPerCall = 500;

        private const string Base = "api/youtube-import";
        private readonly StudioHttpClient _http;

        public YoutubeImportClient(StudioHttpClient http) => _http = http;

        private static string ImportPath(string id) => Base + "/" + StudioHttpClient.Segment(id);

        public async Task<YtImportStatus> StatusAsync(string channelId, CancellationToken cancellationToken = default)
        {
            using var doc = await _http.SendJsonAsync(HttpMethod.Get, Base + "/status", channelId, query: new Dictionary<string, string> { ["channelId"] = channelId }, cancellationToken: cancellationToken).ConfigureAwait(false);
            var r = J.Result(doc.RootElement);
            return new YtImportStatus
            {
                Ready = J.Bool(r, "ready"),
                CaptionsAvailable = J.Bool(r, "captionsAvailable"),
                Import = r.TryGetProperty("import", out var i) && i.ValueKind == JsonValueKind.Object ? ParseImport(i) : null,
            };
        }

        public async Task<string> StartOAuthAsync(string channelId, bool captions, string locale, CancellationToken cancellationToken = default)
        {
            var body = JsonSerializer.Serialize(new Dictionary<string, object> { ["channelId"] = channelId, ["captions"] = captions, ["locale"] = locale == "ar" ? "ar" : "en" });
            using var doc = await _http.SendJsonAsync(HttpMethod.Post, Base + "/oauth/start", channelId, body, cancellationToken: cancellationToken).ConfigureAwait(false);
            var url = J.Str(J.Result(doc.RootElement), "url") ?? "";
            // Only Google's own https page is opened
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) throw new StudioApiException("oauth/start returned no https address");
            return uri.AbsoluteUri;
        }

        public async Task<YtImportDetail> ImportAsync(string channelId, string importId, CancellationToken cancellationToken = default)
        {
            using var doc = await _http.SendJsonAsync(HttpMethod.Get, ImportPath(importId), channelId, cancellationToken: cancellationToken).ConfigureAwait(false);
            return ParseDetail(J.Result(doc.RootElement));
        }

        public async Task<YtImport> SaveSelectionAsync(string channelId, string importId, IReadOnlyList<string> itemIds, IReadOnlyList<string> playlistIds, string visibilityMode, CancellationToken cancellationToken = default)
        {
            var body = JsonSerializer.Serialize(new Dictionary<string, object> { ["itemIds"] = itemIds, ["playlistIds"] = playlistIds, ["visibilityMode"] = visibilityMode == "private" ? "private" : "keep" });
            using var doc = await _http.SendJsonAsync(HttpMethod.Put, ImportPath(importId) + "/selection", channelId, body, cancellationToken: cancellationToken).ConfigureAwait(false);
            return ImportOf(doc);
        }

        public async Task<int> SaveMatchesAsync(string channelId, string importId, IReadOnlyList<KeyValuePair<string, YtFileMatch?>> matches, CancellationToken cancellationToken = default)
        {
            var updated = 0;
            for (var i = 0; i < matches.Count; i += MatchesPerCall)
            {
                var body = MatchesBody(matches.Skip(i).Take(MatchesPerCall));
                using var doc = await _http.SendJsonAsync(HttpMethod.Put, ImportPath(importId) + "/matches", channelId, body, cancellationToken: cancellationToken).ConfigureAwait(false);
                updated += (int)J.Long(J.Result(doc.RootElement), "updated");
            }

            return updated;
        }

        /// <summary>The PUT matches body for one call.</summary>
        public static string MatchesBody(IEnumerable<KeyValuePair<string, YtFileMatch?>> part) =>
            JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["matches"] = part.Select(m => new Dictionary<string, object?>
                {
                    ["itemId"] = m.Key,
                    ["match"] = m.Value == null ? null : new Dictionary<string, object>
                    {
                        ["zipName"] = m.Value.ZipName,
                        ["entryName"] = m.Value.EntryName,
                        ["fileName"] = m.Value.FileName,
                        ["size"] = m.Value.Size,
                        ["by"] = m.Value.By,
                    },
                }).ToList(),
            });

        public async Task<YtImport> StartAsync(string channelId, string importId, CancellationToken cancellationToken = default)
        {
            using var doc = await _http.SendJsonAsync(HttpMethod.Post, ImportPath(importId) + "/start", channelId, cancellationToken: cancellationToken).ConfigureAwait(false);
            return ImportOf(doc);
        }

        public async Task<YtImportItem> RetryItemAsync(string channelId, string importId, string itemId, CancellationToken cancellationToken = default)
        {
            using var doc = await _http.SendJsonAsync(HttpMethod.Post, ImportPath(importId) + "/items/" + StudioHttpClient.Segment(itemId) + "/retry", channelId, cancellationToken: cancellationToken).ConfigureAwait(false);
            var r = J.Result(doc.RootElement);
            return ParseItem(r.TryGetProperty("item", out var it) ? it : r);
        }

        public async Task<YtImport> CancelAsync(string channelId, string importId, CancellationToken cancellationToken = default)
        {
            using var doc = await _http.SendJsonAsync(HttpMethod.Post, ImportPath(importId) + "/cancel", channelId, cancellationToken: cancellationToken).ConfigureAwait(false);
            return ImportOf(doc);
        }

        public Task<byte[]> LinkBackCsvAsync(string channelId, string importId, CancellationToken cancellationToken = default) =>
            _http.GetBytesAsync(ImportPath(importId) + "/link-back.csv", channelId, cancellationToken);

        private static YtImport ImportOf(JsonDocument doc)
        {
            var r = J.Result(doc.RootElement);
            return ParseImport(r.TryGetProperty("import", out var i) ? i : r);
        }

        public static YtImportDetail ParseDetail(JsonElement r) => new YtImportDetail
        {
            Import = ParseImport(r.TryGetProperty("import", out var i) ? i : default),
            Items = J.Array(r, "items").Select(ParseItem).ToList(),
            Playlists = J.Array(r, "playlists").Select(ParsePlaylist).ToList(),
        };

        public static YtImport ParseImport(JsonElement e)
        {
            var counts = e.ValueKind == JsonValueKind.Object && e.TryGetProperty("counts", out var c) ? c : default;
            var channel = e.ValueKind == JsonValueKind.Object && e.TryGetProperty("ytChannel", out var ch) && ch.ValueKind == JsonValueKind.Object ? ch : (JsonElement?)null;
            return new YtImport
            {
                Id = J.Str(e, "id") ?? "",
                ChannelId = J.Str(e, "channelId") ?? "",
                Status = J.Str(e, "status") ?? "listing",
                YtChannel = channel is { } yc ? new YtChannelSummary { Id = J.Str(yc, "id") ?? "", Title = J.Str(yc, "title") ?? "", ThumbnailUrl = Https(J.Str(yc, "thumbnailUrl")), VideoCount = J.LongOrNull(yc, "videoCount") } : null,
                Captions = J.Bool(e, "captions"),
                VisibilityMode = J.Str(e, "visibilityMode") == "private" ? "private" : "keep",
                Connected = J.Bool(e, "connected"),
                Error = J.Str(e, "error"),
                Counts = new YtImportCounts
                {
                    Videos = (int)J.Long(counts, "videos"),
                    Selected = (int)J.Long(counts, "selected"),
                    Matched = (int)J.Long(counts, "matched"),
                    Uploading = (int)J.Long(counts, "uploading"),
                    Processing = (int)J.Long(counts, "processing"),
                    Ready = (int)J.Long(counts, "ready"),
                    Failed = (int)J.Long(counts, "failed"),
                    Playlists = (int)J.Long(counts, "playlists"),
                },
                CreatedAt = J.Date(e, "createdAt"),
                FinishedAt = J.Date(e, "finishedAt"),
            };
        }

        public static YtImportItem ParseItem(JsonElement e)
        {
            var match = e.ValueKind == JsonValueKind.Object && e.TryGetProperty("match", out var m) && m.ValueKind == JsonValueKind.Object ? m : (JsonElement?)null;
            return new YtImportItem
            {
                Id = J.Str(e, "id") ?? "",
                YtVideoId = J.Str(e, "ytVideoId") ?? "",
                Title = J.Str(e, "title") ?? "",
                PublishedAt = J.Date(e, "publishedAt"),
                PublishAt = J.Date(e, "publishAt"),
                DurationSeconds = J.NumOrNull(e, "durationSeconds"),
                YtVisibility = J.Str(e, "ytVisibility") ?? "public",
                MadeForKids = J.Bool(e, "madeForKids"),
                ThumbnailUrl = Https(J.Str(e, "thumbnailUrl")),
                Selected = J.Bool(e, "selected"),
                Match = match is { } mm ? new YtFileMatch { ZipName = J.Str(mm, "zipName") ?? "", EntryName = J.Str(mm, "entryName") ?? "", FileName = J.Str(mm, "fileName") ?? "", Size = J.Long(mm, "size"), By = J.Str(mm, "by") ?? "manual" } : null,
                VideoId = J.Str(e, "videoId"),
                State = J.Str(e, "state") ?? "available",
                Thumbnail = J.Str(e, "thumbnail") ?? "none",
                Captions = J.Str(e, "captions") ?? "none",
                Error = J.Str(e, "error"),
            };
        }

        public static YtImportPlaylist ParsePlaylist(JsonElement e) => new YtImportPlaylist
        {
            YtPlaylistId = J.Str(e, "ytPlaylistId") ?? "",
            Title = J.Str(e, "title") ?? "",
            YtVisibility = J.Str(e, "ytVisibility") ?? "public",
            YtVideoIds = J.Array(e, "ytVideoIds").Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString() ?? "").ToList(),
            Selected = J.Bool(e, "selected"),
        };

        private static string? Https(string? url) => url != null && url.StartsWith("https://", StringComparison.Ordinal) ? url : null;
    }
}
