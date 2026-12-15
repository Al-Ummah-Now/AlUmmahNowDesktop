using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AlUmmahNow.CoreBridge.Studio
{
    /// <summary>Maps <see cref="IStudioApi"/> onto api-videos operations and their JSON.</summary>
    public sealed partial class StudioApiClient : IStudioApi
    {
        /// <summary>The server's limit for one bulk call.</summary>
        public const int BulkLimit = 50;

        private readonly IApiTransport _transport;

        public StudioApiClient(IApiTransport transport) => _transport = transport;

        public async Task<IReadOnlyList<StudioChannel>> ListMyChannelsAsync(CancellationToken cancellationToken = default)
        {
            using var doc = await SendAsync(new ApiRequest("get_ChannelAccessList"), cancellationToken).ConfigureAwait(false);
            var list = new List<StudioChannel>();
            foreach (var c in Array(doc.RootElement, "data"))
            {
                var id = Str(c, "id");
                if (string.IsNullOrEmpty(id)) continue;
                var caps = Array(c, "capabilities").Select(x => x.ValueKind == JsonValueKind.String ? x.GetString() ?? "" : "").Where(x => x.Length > 0).ToList();
                list.Add(new StudioChannel(id!, Str(c, "name") ?? id!, Str(c, "handle"), Str(c, "avatarUrl"), Bool(c, "isMain"), Role(Str(c, "role")), caps, Bool(c, "isSuspended"), ReadLocalized(c, "nameLocalized")));
            }

            return list;
        }

        public async Task<StudioVideoPage> ListVideosAsync(StudioVideoQuery query, CancellationToken cancellationToken = default)
        {
            var r = new ApiRequest("get_VideosList");
            r.Query["channelId"] = query.ChannelId;
            r.Headers["channelId"] = query.ChannelId;
            r.Query["limit"] = query.Limit.ToString(CultureInfo.InvariantCulture);
            r.Query["sort"] = "date";
            r.Query["filter"] = query.Visibility == StudioVisibilityFilter.Public ? "public" : query.Visibility == StudioVisibilityFilter.Private ? "private" : "all";
            if (!string.IsNullOrWhiteSpace(query.Text)) r.Query["q"] = query.Text!.Trim();
            if (!string.IsNullOrEmpty(query.Cursor)) r.Query["cursor"] = query.Cursor!;
            if (query.Format is "video" or "short") r.Query["format"] = query.Format;
            using var doc = await SendAsync(r, cancellationToken).ConfigureAwait(false);
            var items = Array(doc.RootElement, "data").Select(ReadVideo).Where(v => v.ChannelId.Length == 0 || v.ChannelId == query.ChannelId).ToList();
            var cursor = Str(doc.RootElement, "cursor");
            return new StudioVideoPage(items, string.IsNullOrEmpty(cursor) ? null : cursor);
        }

        public async Task<StudioVideoPage> ListContentAsync(StudioContentQuery query, CancellationToken cancellationToken = default)
        {
            var r = ApiRequest.Path("GET", "/api/channels/{id}/content");
            r.PathParams["id"] = query.ChannelId;
            r.Headers["channelId"] = query.ChannelId;
            r.Query["status"] = StudioContent.Wire(query.Status);
            r.Query["limit"] = query.Limit.ToString(CultureInfo.InvariantCulture);
            r.Query["sort"] = StudioContent.Wire(query.Sort);
            // As web Studio: "all" (and an empty value) is left out
            if (query.Visibility != StudioVisibilityFilter.All) r.Query["visibility"] = query.Visibility == StudioVisibilityFilter.Public ? "public" : "private";
            if (query.Type != StudioTypeFilter.All) r.Query["type"] = query.Type == StudioTypeFilter.Shorts ? "shorts" : "videos";
            if (query.Duration != StudioDurationFilter.All) r.Query["duration"] = query.Duration.ToString().ToLowerInvariant();
            if (!string.IsNullOrEmpty(query.Category)) r.Query["category"] = query.Category!;
            if (!string.IsNullOrEmpty(query.Language)) r.Query["language"] = query.Language!;
            if (!string.IsNullOrWhiteSpace(query.Text)) r.Query["q"] = query.Text!.Trim();
            if (query.HasTitleSuggestion) r.Query["hasTitleSuggestion"] = "true";
            if (StudioContent.Wire(query.Uploaded) is { } uploaded) r.Query["uploaded"] = uploaded;
            if (query.HasDuplicates) r.Query["duplicates"] = "true";
            if (!string.IsNullOrEmpty(query.Cursor)) r.Query["cursor"] = query.Cursor!;
            using var doc = await SendAsync(r, cancellationToken).ConfigureAwait(false);
            var result = Unwrap(doc.RootElement);
            var items = Array(result, "items").Select(ReadVideo).Where(v => v.ChannelId.Length == 0 || v.ChannelId == query.ChannelId).ToList();
            var cursor = Str(result, "cursor");
            return new StudioVideoPage(items, string.IsNullOrEmpty(cursor) ? null : cursor);
        }

        public async Task<StudioContentCounts> ContentCountsAsync(string channelId, CancellationToken cancellationToken = default)
        {
            var r = ApiRequest.Path("GET", "/api/channels/{id}/content/summary");
            r.PathParams["id"] = channelId;
            r.Headers["channelId"] = channelId;
            using var doc = await SendAsync(r, cancellationToken).ConfigureAwait(false);
            var counts = new Dictionary<StudioContentStatus, int>();
            int? duplicates = null;
            if (Unwrap(doc.RootElement) is var result && result.ValueKind == JsonValueKind.Object && result.TryGetProperty("counts", out var c) && c.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in c.EnumerateObject())
                {
                    if (p.Value.ValueKind != JsonValueKind.Number || !p.Value.TryGetInt32(out var n)) continue;
                    if (StudioContent.Parse(p.Name) is { } status) counts[status] = n;
                    else if (p.Name == StudioContent.DuplicatesWire) duplicates = n;
                }
            }

            return new StudioContentCounts(counts, duplicates);
        }

        public async Task<StudioVideo> GetVideoAsync(string channelId, string videoId, CancellationToken cancellationToken = default)
        {
            var r = new ApiRequest("get_VideoFetch");
            r.PathParams["id"] = videoId;
            r.Headers["channelId"] = channelId;
            using var doc = await SendAsync(r, cancellationToken).ConfigureAwait(false);
            var root = doc.RootElement;
            if (root.TryGetProperty("result", out var result) && result.ValueKind == JsonValueKind.Object) root = result;
            return ReadVideo(root);
        }

        public async Task UpdateVideoAsync(string channelId, string videoId, VideoChanges changes, CancellationToken cancellationToken = default)
        {
            if (changes.IsEmpty) return;
            var body = new Dictionary<string, object?>();
            if (changes.Title != null) body["title"] = changes.Title;
            if (changes.Description != null) body["description"] = changes.Description;
            if (changes.IsPublic != null) body["isPublic"] = changes.IsPublic.Value;
            if (changes.Category != null) body["category"] = changes.Category.Length == 0 ? null : changes.Category;
            if (changes.Language != null) body["language"] = changes.Language;
            if (changes.Tags != null) body["tags"] = Tags(changes.Tags);
            if (changes.Format != null) body["format"] = changes.Format;
            if (changes.CommentSettings != null) body["commentSettings"] = changes.CommentSettings;
            var r = new ApiRequest("put_VideoUpdate") { BodyJson = JsonSerializer.Serialize(body) };
            r.PathParams["id"] = videoId;
            r.Headers["channelId"] = channelId;
            (await SendAsync(r, cancellationToken).ConfigureAwait(false)).Dispose();
        }

        public async Task BulkUpdateAsync(string channelId, IReadOnlyList<string> videoIds, BulkVideoChanges changes, CancellationToken cancellationToken = default)
        {
            if (changes.IsEmpty || videoIds.Count == 0) return;
            var server = new Dictionary<string, object?>();
            if (changes.IsPublic != null) server["isPublic"] = changes.IsPublic.Value;
            if (changes.Category != null) server["category"] = changes.Category.Length == 0 ? null : changes.Category;
            if (changes.AddTags.Count > 0) server["addTags"] = Tags(changes.AddTags);
            if (changes.RemoveTags.Count > 0) server["removeTags"] = Tags(changes.RemoveTags);
            if (server.Count > 0)
            {
                for (var i = 0; i < videoIds.Count; i += BulkLimit)
                {
                    var batch = videoIds.Skip(i).Take(BulkLimit).ToList();
                    var r = new ApiRequest("post_VideoBulkUpdate")
                    {
                        BodyJson = JsonSerializer.Serialize(new Dictionary<string, object?> { ["videoIds"] = batch, ["changes"] = server }),
                        IdempotencyKey = Guid.NewGuid().ToString("N"),
                    };
                    r.Headers["channelId"] = channelId;
                    (await SendAsync(r, cancellationToken).ConfigureAwait(false)).Dispose();
                }
            }

            // The bulk route has no language: set it per video.
            if (changes.Language != null)
            {
                foreach (var id in videoIds)
                {
                    await UpdateVideoAsync(channelId, id, new VideoChanges { Language = changes.Language }, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        public Task<BulkOutcome> DeleteVideosAsync(string channelId, IReadOnlyList<string> videoIds, CancellationToken cancellationToken = default) =>
            BulkAsync(() => new ApiRequest("post_VideoBulkDelete"), channelId, videoIds, cancellationToken);

        public Task<BulkOutcome> RestoreVideosAsync(string channelId, IReadOnlyList<string> videoIds, CancellationToken cancellationToken = default) =>
            BulkAsync(() => ApiRequest.Path("POST", "/api/videos/bulk-restore"), channelId, videoIds, cancellationToken);

        public Task<BulkOutcome> PurgeVideosAsync(string channelId, IReadOnlyList<string> videoIds, CancellationToken cancellationToken = default) =>
            BulkAsync(() => ApiRequest.Path("POST", "/api/videos/bulk-purge"), channelId, videoIds, cancellationToken);

        public async Task<IReadOnlyList<DeletedVideo>> ListDeletedAsync(string channelId, CancellationToken cancellationToken = default)
        {
            var list = new List<DeletedVideo>();
            string? cursor = null;
            // Up to 10 pages of 50: the list only holds the last 30 days.
            for (var page = 0; page < 10; page++)
            {
                var r = ApiRequest.Path("GET", "/api/channels/{id}/content/deleted");
                r.PathParams["id"] = channelId;
                r.Headers["channelId"] = channelId;
                r.Query["limit"] = "50";
                if (cursor != null) r.Query["cursor"] = cursor;
                using var doc = await SendAsync(r, cancellationToken).ConfigureAwait(false);
                var result = Unwrap(doc.RootElement);
                foreach (var e in Array(result, "items"))
                {
                    var id = Str(e, "id");
                    if (string.IsNullOrEmpty(id)) continue;
                    var status = Str(e, "status") switch
                    {
                        "queued" => DeletionStatus.Queued,
                        "purging" => DeletionStatus.Purging,
                        "purged" => DeletionStatus.Purged,
                        _ => DeletionStatus.Deleted,
                    };
                    if (status == DeletionStatus.Purged) continue;
                    list.Add(new DeletedVideo
                    {
                        Id = id!,
                        Title = Str(e, "title") ?? "",
                        DeletedAt = DateTimeOffsetOrNull(Str(e, "deletedAt")) ?? DateTimeOffset.MinValue,
                        PurgeAfter = DateTimeOffsetOrNull(Str(e, "purgeAfter")),
                        Status = status,
                    });
                }

                cursor = Str(result, "cursor");
                if (string.IsNullOrEmpty(cursor)) break;
            }

            return list.OrderByDescending(d => d.DeletedAt).ToList();
        }

        private async Task<BulkOutcome> BulkAsync(Func<ApiRequest> make, string channelId, IReadOnlyList<string> videoIds, CancellationToken cancellationToken)
        {
            var ok = new List<string>();
            var failed = new Dictionary<string, string>();
            for (var i = 0; i < videoIds.Count; i += BulkLimit)
            {
                var batch = videoIds.Skip(i).Take(BulkLimit).ToList();
                var r = make();
                r.BodyJson = JsonSerializer.Serialize(new Dictionary<string, object> { ["videoIds"] = batch });
                r.IdempotencyKey = Guid.NewGuid().ToString("N");
                r.Headers["channelId"] = channelId;
                using var doc = await SendAsync(r, cancellationToken).ConfigureAwait(false);
                var results = Array(doc.RootElement, "results").ToList();
                if (results.Count == 0)
                {
                    ok.AddRange(batch);
                    continue;
                }

                foreach (var x in results)
                {
                    var id = Str(x, "videoId");
                    if (id == null) continue;
                    if (Bool(x, "success")) ok.Add(id);
                    else failed[id] = Str(x, "error") ?? "failed";
                }
            }

            return new BulkOutcome(ok, failed);
        }

        public async Task ScheduleAsync(string channelId, string videoId, DateTimeOffset at, string timeZone, CancellationToken cancellationToken = default)
        {
            var r = new ApiRequest("post_VideoScheduleCreate")
            {
                BodyJson = JsonSerializer.Serialize(new Dictionary<string, object>
                {
                    ["scheduledPublishDate"] = at.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                    ["timezone"] = timeZone,
                }),
                IdempotencyKey = Guid.NewGuid().ToString("N"),
            };
            r.PathParams["id"] = videoId;
            r.Headers["channelId"] = channelId;
            (await SendAsync(r, cancellationToken).ConfigureAwait(false)).Dispose();
        }

        public async Task<IReadOnlyList<StudioPlaylist>> ListPlaylistsAsync(string channelId, CancellationToken cancellationToken = default)
        {
            var r = new ApiRequest("get_PlaylistsList");
            r.Query["channelId"] = channelId;
            r.Query["limit"] = "100";
            r.Headers["channelId"] = channelId;
            using var doc = await SendAsync(r, cancellationToken).ConfigureAwait(false);
            return Array(doc.RootElement, "data").Select(ReadPlaylist).Where(p => p.Id.Length > 0).ToList();
        }

        public Task<StudioPlaylist> CreatePlaylistAsync(string channelId, string title, bool isPublic, CancellationToken cancellationToken = default) =>
            CreatePlaylistAsync(channelId, new Dictionary<string, object> { ["title"] = title }, isPublic, cancellationToken);

        public Task<StudioPlaylist> CreatePlaylistAsync(string channelId, IReadOnlyDictionary<string, string> titles, bool isPublic,
            IReadOnlyDictionary<string, string>? descriptions = null, CancellationToken cancellationToken = default)
        {
            var body = PlaylistText(titles, descriptions);
            if (!body.ContainsKey("title")) throw new ArgumentException("At least one playlist name is required.", nameof(titles));
            return CreatePlaylistAsync(channelId, body, isPublic, cancellationToken);
        }

        private Task<StudioPlaylist> CreatePlaylistAsync(string channelId, Dictionary<string, object> body,
            bool isPublic, CancellationToken cancellationToken)
        {
            body["isPublic"] = isPublic;
            var request = new ApiRequest("post_PlaylistCreate") { IdempotencyKey = Guid.NewGuid().ToString("N") };
            return SavePlaylistAsync(request, channelId, body, cancellationToken);
        }

        public Task<StudioPlaylist> UpdatePlaylistAsync(string channelId, string playlistId, IReadOnlyDictionary<string, string>? titles,
            IReadOnlyDictionary<string, string>? descriptions, CancellationToken cancellationToken = default)
        {
            var request = new ApiRequest("patch_PlaylistUpdate");
            request.PathParams["id"] = playlistId;
            return SavePlaylistAsync(request, channelId, PlaylistText(titles, descriptions), cancellationToken);
        }

        private async Task<StudioPlaylist> SavePlaylistAsync(ApiRequest request, string channelId,
            Dictionary<string, object> body, CancellationToken cancellationToken)
        {
            request.BodyJson = JsonSerializer.Serialize(body);
            request.Headers["channelId"] = channelId;
            using var doc = await SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (Unwrap(doc.RootElement).TryGetProperty("playlist", out var playlist)) return ReadPlaylist(playlist);
            throw new StudioApiException("The saved playlist was not returned");
        }

        private static Dictionary<string, object> PlaylistText(IReadOnlyDictionary<string, string>? titles,
            IReadOnlyDictionary<string, string>? descriptions)
        {
            var body = new Dictionary<string, object>();
            AddPlaylistText(body, "title", titles, 150);
            AddPlaylistText(body, "description", descriptions, 5000);
            return body;
        }

        private static void AddPlaylistText(Dictionary<string, object> body, string field,
            IReadOnlyDictionary<string, string>? values, int max)
        {
            if (values == null) return;
            var localized = new Dictionary<string, string>();
            foreach (var language in new[] { "en", "ar" })
            {
                if (!values.TryGetValue(language, out var value) || string.IsNullOrWhiteSpace(value)) continue;
                var text = value.Trim();
                if (text.Length > max)
                {
                    var length = char.IsHighSurrogate(text[max - 1]) ? max - 1 : max;
                    text = text.Substring(0, length).TrimEnd();
                }

                localized[language] = text;
            }

            body[field + "Localized"] = localized;
            if (localized.TryGetValue("en", out var fallback) || localized.TryGetValue("ar", out fallback))
                body[field] = fallback;
        }

        /// <summary>
        /// One request for up to 1000 videos, as the web sends it; over 200 the server continues the rest as a queued
        /// job (the result's jobId), never a loop of requests here.
        /// </summary>
        public async Task<PlaylistAddResult> AddToPlaylistAsync(string channelId, string playlistId, IReadOnlyList<string> videoIds, CancellationToken cancellationToken = default)
        {
            if (videoIds.Count > StudioPlaylists.BulkMax) throw new ArgumentOutOfRangeException(nameof(videoIds), "At most 1000 videos per add");
            var r = new ApiRequest("post_PlaylistVideosBulkAdd")
            {
                BodyJson = JsonSerializer.Serialize(new Dictionary<string, object> { ["videoIds"] = videoIds.ToList() }),
                IdempotencyKey = Guid.NewGuid().ToString("N"),
            };
            r.PathParams["id"] = playlistId;
            r.Headers["channelId"] = channelId;
            using var doc = await SendAsync(r, cancellationToken).ConfigureAwait(false);
            return PlaylistAddResult.Read(Unwrap(doc.RootElement));
        }

        public async Task<ChannelAnalytics> ChannelAnalyticsAsync(string channelId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default)
        {
            var r = new ApiRequest("get_AnalyticsChannelGet");
            r.PathParams["channelId"] = channelId;
            r.Query["dateFrom"] = Iso(from);
            r.Query["dateTo"] = Iso(to);
            using var doc = await SendAsync(r, cancellationToken).ConfigureAwait(false);
            var root = Unwrap(doc.RootElement);
            var daily = Array(root, "recentMetrics")
                .Select(m => (Date: Date(Str(m, "date")), Views: Long(m, "views"), Watch: Num(m, "watchTime") / 60.0))
                .Where(m => m.Date != null)
                .OrderBy(m => m.Date)
                .Select(m => new AnalyticsDay(m.Date!.Value, m.Views, m.Watch))
                .ToList();
            var top = Array(root, "topPerformingVideos").Select(v => new TopVideo(Str(v, "videoId") ?? "", Str(v, "title") ?? "", Long(v, "views"), ReadLocalized(v, "titleLocalized"), Str(v, "thumbnailUrl"))).Where(v => v.Id.Length > 0).ToList();
            // The cards are the chosen period's numbers, the sum of the chart (the total* fields are lifetime)
            var days = Array(root, "recentMetrics").ToList();
            return new ChannelAnalytics
            {
                Totals = new AnalyticsTotals
                {
                    Views = daily.Sum(d => d.Views),
                    Likes = days.Sum(m => Long(m, "likes")),
                    Comments = days.Sum(m => Long(m, "comments")),
                    Subscribers = days.Sum(m => Long(m, "subscribers")),
                    WatchTimeMinutes = daily.Sum(d => d.WatchTimeMinutes),
                },
                Daily = daily,
                TopVideos = top,
            };
        }

        public async Task<AnalyticsTotals> VideoAnalyticsAsync(string videoId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default)
        {
            var r = new ApiRequest("get_AnalyticsVideoGet");
            r.PathParams["videoId"] = videoId;
            r.Query["dateFrom"] = Iso(from);
            r.Query["dateTo"] = Iso(to);
            using var doc = await SendAsync(r, cancellationToken).ConfigureAwait(false);
            var root = Unwrap(doc.RootElement);
            return new AnalyticsTotals
            {
                Views = Long(root, "views"),
                Likes = Long(root, "likes"),
                Comments = Long(root, "comments"),
                WatchTimeMinutes = Num(root, "watchTime") / 60.0,
                AverageViewSeconds = Num(root, "avgViewDuration"),
            };
        }

        public Task<IReadOnlyList<Suggestion>> SuggestAsync(string text, string? channelId, CancellationToken cancellationToken = default) =>
            _transport.SuggestAsync(text, channelId, 8, cancellationToken);

        private static Dictionary<string, string> ReadLocalized(JsonElement v, string name)
        {
            var localized = new Dictionary<string, string>();
            if (v.TryGetProperty(name, out var tl) && tl.ValueKind == JsonValueKind.Object)
            {
                foreach (var p in tl.EnumerateObject())
                {
                    if (p.Value.ValueKind == JsonValueKind.String) localized[p.Name] = p.Value.GetString() ?? "";
                }
            }

            return localized;
        }

        internal static StudioVideo ReadVideo(JsonElement v)
        {
            var localized = ReadLocalized(v, "titleLocalized");
            return new StudioVideo
            {
                Id = Str(v, "id") ?? "",
                Title = Str(v, "title") ?? "",
                Description = Str(v, "description") ?? "",
                TitleLocalized = localized,
                ThumbnailUrl = Str(v, "thumbnailUrl"),
                ChannelId = Str(v, "channelId") ?? "",
                IsPublic = Bool(v, "isPublic"),
                Category = Str(v, "category"),
                Language = Str(v, "language"),
                Tags = Array(v, "tags").Where(t => t.ValueKind == JsonValueKind.String).Select(t => t.GetString() ?? "").ToList(),
                Status = Status(Str(v, "uploadStatus")),
                DurationSeconds = v.TryGetProperty("duration", out var d) && d.ValueKind == JsonValueKind.Number ? d.GetDouble() : (double?)null,
                Views = Long(v, "views"),
                Likes = Long(v, "likesCount"),
                Comments = Long(v, "commentsCount"),
                CreatedAt = DateTimeOffsetOrNull(Str(v, "dateCreated")),
                ScheduledFor = DateTimeOffsetOrNull(Str(v, "scheduledPublishDate")),
                IsShort = Bool(v, "isShort"),
                // needs_attention and all are lists, never a video's own status
                StudioStatus = StudioContent.Parse(Str(v, "studioStatus")) is { } st && !StudioContent.IsView(st) ? st : (StudioContentStatus?)null,
                Attention = Array(v, "attention").Where(a => a.ValueKind == JsonValueKind.String).Select(a => StudioAttention.Parse(a.GetString()))
                    .Where(a => a != null).Select(a => a!.Value).Distinct().OrderBy(a => (int)a).ToList(),
                DuplicateGroupId = Str(v, "duplicateGroupId"),
                IsUnlisted = Bool(v, "isUnlisted") || Str(v, "visibility") == "unlisted",
                OriginalFilename = Str(v, "originalFilename"),
                FileSize = v.TryGetProperty("fileSize", out var fs) && fs.ValueKind == JsonValueKind.Number && fs.TryGetInt64(out var size) && size > 0 ? size : (long?)null,
                DescriptionLocalized = ReadLocalized(v, "descriptionLocalized"),
                FailureKind = Str(v, "failureKind"),
                FailureReason = v.TryGetProperty("processingFailure", out var pf) ? Str(pf, "reason") : null,
                FailureRecovery = v.TryGetProperty("processingFailure", out var pr) ? Str(pr, "recovery") : null,
                CaptionTitleReady = Bool(v, "captionTitleReady"),
                AppealUsed = v.TryGetProperty("review", out var review) && Bool(review, "appealUsed"),
                PremiereHeld = v.TryGetProperty("premiere", out var premiere) && premiere.ValueKind == JsonValueKind.Object,
                CommentSettings = Str(v, "commentSettings"),
            };
        }

        private async Task<JsonDocument> SendAsync(ApiRequest request, CancellationToken cancellationToken)
        {
            var body = await _transport.SendAsync(request, cancellationToken).ConfigureAwait(false);
            try
            {
                return JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
            }
            catch (JsonException ex)
            {
                throw new StudioApiException(request.OperationId + " returned invalid JSON", null, ex);
            }
        }

        private static StudioPlaylist ReadPlaylist(JsonElement p)
        {
            var count = p.TryGetProperty("videosCount", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetInt32() : Array(p, "videos").Count();
            return new StudioPlaylist(Str(p, "id") ?? "", Str(p, "title") ?? Str(p, "name") ?? "", count, Bool(p, "isPublic"))
            {
                Description = Str(p, "description") ?? "",
                TitleLocalized = ReadLocalized(p, "titleLocalized"),
                DescriptionLocalized = ReadLocalized(p, "descriptionLocalized"),
                VideoIds = Array(p, "videos")
                    .Select(v => v.ValueKind == JsonValueKind.String ? v.GetString() : v.ValueKind == JsonValueKind.Object ? Str(v, "id") ?? Str(v, "videoId") : null)
                    .Where(id => !string.IsNullOrEmpty(id)).Select(id => id!).ToList(),
            };
        }

        private static List<string> Tags(IEnumerable<string> tags) =>
            tags.Select(t => t.Trim()).Where(t => t.Length > 0).Select(t => t.Length > 50 ? t.Substring(0, 50) : t).Distinct(StringComparer.OrdinalIgnoreCase).Take(30).ToList();

        private static JsonElement Unwrap(JsonElement root) =>
            root.TryGetProperty("result", out var r) && r.ValueKind == JsonValueKind.Object ? r
            : root.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Object ? d
            : root;

        private static string Iso(DateTimeOffset t) => t.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

        private static ChannelRole Role(string? role) => role switch
        {
            "admin" => ChannelRole.Admin,
            "editor" => ChannelRole.Editor,
            "moderator" => ChannelRole.Moderator,
            _ => ChannelRole.Owner,
        };

        private static StudioVideoStatus Status(string? s) => s switch
        {
            "initiated" => StudioVideoStatus.Initiated,
            "uploading" => StudioVideoStatus.Uploading,
            "processing" => StudioVideoStatus.Processing,
            "ready" => StudioVideoStatus.Ready,
            "failed" => StudioVideoStatus.Failed,
            _ => StudioVideoStatus.Unknown,
        };

        private static IEnumerable<JsonElement> Array(JsonElement e, string name) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray().ToList() : Enumerable.Empty<JsonElement>();

        private static string? Str(JsonElement e, string name) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        private static bool Bool(JsonElement e, string name) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

        private static double Num(JsonElement e, string name) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;

        private static long Long(JsonElement e, string name) => (long)Math.Round(Num(e, name));

        private static DateTimeOffset? DateTimeOffsetOrNull(string? s) =>
            DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t : (DateTimeOffset?)null;

        private static DateTime? Date(string? s) => DateTimeOffsetOrNull(s)?.UtcDateTime.Date;
    }
}
