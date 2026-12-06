using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AlUmmahNow.CoreBridge.Studio
{
    public sealed partial class StudioApiClient : IStudioBulkApi
    {
        /// <summary>Videos per bulk edit request (web's BULK_BATCH_SIZE; the server takes up to 50).</summary>
        public const int BulkEditBatch = 25;

        /// <summary>Videos per caption title preview request (shared-types CAPTION_TITLE_PREVIEW_BATCH).</summary>
        public const int CaptionTitlePreviewBatch = 24;

        /// <summary>Videos one caption title replacement takes (BULK_CAPTION_TITLE_LIMIT).</summary>
        public const int CaptionTitleLimit = 500;

        public async Task<IReadOnlyList<BulkEditOutcome>> BulkEditAsync(string channelId, IReadOnlyList<string> videoIds, string operationId, BulkEditChanges changes,
            IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? titles, CancellationToken cancellationToken = default)
        {
            var body = new Dictionary<string, object?>
            {
                ["ids"] = videoIds,
                ["operationId"] = operationId,
                ["changes"] = BulkChangesJson(changes),
            };
            if (titles != null)
            {
                var perVideo = new Dictionary<string, object>();
                foreach (var id in videoIds)
                {
                    if (titles.TryGetValue(id, out var t) && t.Count > 0) perVideo[id] = new Dictionary<string, object> { ["title"] = t };
                }

                if (perVideo.Count > 0) body["perVideo"] = perVideo;
            }

            var r = ApiRequest.Path("PATCH", "/api/videos/bulk");
            r.BodyJson = JsonSerializer.Serialize(body);
            r.IdempotencyKey = Guid.NewGuid().ToString("N");
            r.Headers["channelId"] = channelId;
            using var doc = await SendAsync(r, cancellationToken).ConfigureAwait(false);
            return ReadOutcomes(doc.RootElement, videoIds);
        }

        public async Task<IReadOnlyList<BulkEditOutcome>> UndoBulkEditAsync(string channelId, string operationId, IReadOnlyList<string> videoIds, CancellationToken cancellationToken = default)
        {
            var r = ApiRequest.Path("POST", "/api/videos/bulk/undo");
            r.BodyJson = JsonSerializer.Serialize(new Dictionary<string, object> { ["operationId"] = operationId, ["ids"] = videoIds });
            r.IdempotencyKey = Guid.NewGuid().ToString("N");
            r.Headers["channelId"] = channelId;
            using var doc = await SendAsync(r, cancellationToken).ConfigureAwait(false);
            return ReadOutcomes(doc.RootElement, videoIds);
        }

        /// <summary>The JSON of the changes, with web's names; only what is set is sent.</summary>
        internal static Dictionary<string, object?> BulkChangesJson(BulkEditChanges c)
        {
            var server = new Dictionary<string, object?>();
            if (c.Visibility != null)
            {
                server["visibility"] = c.Visibility;
                // Older API versions read isPublic only
                server["isPublic"] = c.Visibility == "public";
            }

            if (c.Category != null) server["category"] = c.Category.Length == 0 ? null : c.Category;
            if (c.AddTags != null) server["addTags"] = Tags(c.AddTags);
            if (c.RemoveTags != null) server["removeTags"] = Tags(c.RemoveTags);
            if (c.ReplaceTags != null) server["replaceTags"] = Tags(c.ReplaceTags);
            if (c.Language != null) server["language"] = c.Language;
            if (c.CommentSettings != null) server["commentSettings"] = c.CommentSettings;
            if (c.Description != null)
            {
                server["description"] = c.Description.ToDictionary(p => p.Key, p => (object)new Dictionary<string, string> { ["mode"] = p.Value.Mode, ["text"] = p.Value.Text });
            }

            if (c.AddPlaylists != null) server["addPlaylists"] = c.AddPlaylists;
            if (c.RemovePlaylists != null) server["removePlaylists"] = c.RemovePlaylists;
            return server;
        }

        private static IReadOnlyList<BulkEditOutcome> ReadOutcomes(JsonElement root, IReadOnlyList<string> sent)
        {
            var byId = new Dictionary<string, BulkEditOutcome>();
            foreach (var x in Array(root, "results"))
            {
                var id = Str(x, "videoId");
                if (id == null) continue;
                byId[id] = new BulkEditOutcome(id, Bool(x, "success"), Str(x, "code") ?? (Bool(x, "success") ? null : "failed"), Bool(x, "changed"), Bool(x, "replayed"));
            }

            // A video the answer leaves out did not change
            return sent.Select(id => byId.TryGetValue(id, out var o) ? o : new BulkEditOutcome(id, false, "failed")).ToList();
        }

        public async Task<BulkSummary> BulkScheduleAsync(string channelId, IReadOnlyList<string> videoIds, DateTimeOffset startAt, int intervalMinutes, string timeZone, CancellationToken cancellationToken = default)
        {
            var r = ApiRequest.Path("POST", "/api/videos/bulk-schedule");
            r.BodyJson = JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["videoIds"] = videoIds,
                ["startAt"] = Iso(startAt),
                ["intervalMinutes"] = Math.Max(0, intervalMinutes),
                ["timezone"] = timeZone,
            });
            r.IdempotencyKey = Guid.NewGuid().ToString("N");
            r.Headers["channelId"] = channelId;
            using var doc = await SendAsync(r, cancellationToken).ConfigureAwait(false);
            var root = doc.RootElement;
            if (root.TryGetProperty("summary", out var s) && s.ValueKind == JsonValueKind.Object)
            {
                return new BulkSummary((int)Num(s, "total"), (int)Num(s, "succeeded"), (int)Num(s, "failed"));
            }

            var results = Array(root, "results").ToList();
            var ok = results.Count(x => Bool(x, "success"));
            return new BulkSummary(videoIds.Count, results.Count == 0 ? videoIds.Count : ok, results.Count == 0 ? 0 : results.Count - ok);
        }

        public async Task<IReadOnlyList<CaptionTitlePreview>> PreviewCaptionTitlesAsync(string channelId, IReadOnlyList<string> videoIds, CancellationToken cancellationToken = default)
        {
            var list = new List<CaptionTitlePreview>();
            for (var i = 0; i < videoIds.Count; i += CaptionTitlePreviewBatch)
            {
                var batch = videoIds.Skip(i).Take(CaptionTitlePreviewBatch).ToList();
                using var doc = await CaptionTitlesAsync(new Dictionary<string, object> { ["action"] = "preview", ["channelId"] = channelId, ["ids"] = batch }, channelId, cancellationToken).ConfigureAwait(false);
                foreach (var p in Array(Unwrap(doc.RootElement), "preview"))
                {
                    var id = Str(p, "videoId");
                    if (id == null) continue;
                    list.Add(new CaptionTitlePreview
                    {
                        VideoId = id,
                        Status = Str(p, "status") switch
                        {
                            "ready" => CaptionTitlePreviewStatus.Ready,
                            "no_suggestion" => CaptionTitlePreviewStatus.NoSuggestion,
                            "unavailable" => CaptionTitlePreviewStatus.Unavailable,
                            _ => CaptionTitlePreviewStatus.Failed,
                        },
                        Current = ReadLocalized(p, "current"),
                        Suggestion = ReadLocalized(p, "suggestion"),
                        HandSet = Bool(p, "handSet"),
                        Review = Str(p, "review"),
                    });
                }
            }

            return list;
        }

        public async Task<CaptionTitleJob> ApplyCaptionTitlesAsync(string channelId, string operationId, IReadOnlyList<CaptionTitleChoice> items, CancellationToken cancellationToken = default)
        {
            var choices = items.Select(c =>
            {
                var item = new Dictionary<string, object> { ["videoId"] = c.VideoId };
                if (c.Review != null) item["review"] = c.Review;
                if (c.Overwrite) item["overwrite"] = true;
                return item;
            }).ToList();
            using var doc = await CaptionTitlesAsync(new Dictionary<string, object> { ["action"] = "apply", ["channelId"] = channelId, ["operationId"] = operationId, ["items"] = choices }, channelId, cancellationToken).ConfigureAwait(false);
            return ReadJob(doc.RootElement);
        }

        public async Task<CaptionTitleJob> CaptionTitleJobAsync(string channelId, string jobId, CancellationToken cancellationToken = default)
        {
            using var doc = await CaptionTitlesAsync(new Dictionary<string, object> { ["action"] = "status", ["channelId"] = channelId, ["jobId"] = jobId }, channelId, cancellationToken).ConfigureAwait(false);
            return ReadJob(doc.RootElement);
        }

        public async Task<CaptionTitleJob> RetryCaptionTitlesAsync(string channelId, string jobId, string operationId, CancellationToken cancellationToken = default)
        {
            using var doc = await CaptionTitlesAsync(new Dictionary<string, object> { ["action"] = "retry", ["channelId"] = channelId, ["jobId"] = jobId, ["operationId"] = operationId }, channelId, cancellationToken).ConfigureAwait(false);
            return ReadJob(doc.RootElement);
        }

        public async Task UndoCaptionTitleAsync(string channelId, string jobId, string videoId, CancellationToken cancellationToken = default)
        {
            using var doc = await CaptionTitlesAsync(new Dictionary<string, object> { ["action"] = "undo", ["channelId"] = channelId, ["jobId"] = jobId, ["videoId"] = videoId }, channelId, cancellationToken).ConfigureAwait(false);
        }

        private Task<JsonDocument> CaptionTitlesAsync(Dictionary<string, object> body, string channelId, CancellationToken cancellationToken)
        {
            var r = ApiRequest.Path("POST", "/api/videos/bulk/caption-titles");
            r.BodyJson = JsonSerializer.Serialize(body);
            r.Headers["channelId"] = channelId;
            return SendAsync(r, cancellationToken);
        }

        private static CaptionTitleJob ReadJob(JsonElement root)
        {
            var result = Unwrap(root);
            if (!result.TryGetProperty("job", out var job) || job.ValueKind != JsonValueKind.Object) throw new StudioApiException("The caption title job was not returned");
            return new CaptionTitleJob
            {
                Id = Str(job, "id") ?? "",
                Status = Str(job, "status") ?? "queued",
                Total = (int)Num(job, "total"),
                Items = Array(job, "items").Select(i => new CaptionTitleJobItem(Str(i, "videoId") ?? "", Str(i, "status") ?? "failed")).Where(i => i.VideoId.Length > 0).ToList(),
            };
        }

        public async Task PublishNowAsync(string channelId, string videoId, CancellationToken cancellationToken = default)
        {
            var r = ApiRequest.Path("POST", "/api/videos/{id}/publish-now");
            r.PathParams["id"] = videoId;
            r.Headers["channelId"] = channelId;
            r.IdempotencyKey = Guid.NewGuid().ToString("N");
            (await SendAsync(r, cancellationToken).ConfigureAwait(false)).Dispose();
        }

        public async Task CancelScheduleAsync(string channelId, string videoId, CancellationToken cancellationToken = default)
        {
            var r = ApiRequest.Path("DELETE", "/api/videos/{id}/schedule");
            r.PathParams["id"] = videoId;
            r.Headers["channelId"] = channelId;
            (await SendAsync(r, cancellationToken).ConfigureAwait(false)).Dispose();
        }

        public async Task RescheduleAsync(string channelId, string videoId, DateTimeOffset at, string timeZone, CancellationToken cancellationToken = default)
        {
            var r = ApiRequest.Path("PATCH", "/api/videos/{id}/schedule");
            r.PathParams["id"] = videoId;
            r.Headers["channelId"] = channelId;
            r.BodyJson = JsonSerializer.Serialize(new Dictionary<string, object> { ["scheduledPublishDate"] = Iso(at), ["timezone"] = timeZone });
            (await SendAsync(r, cancellationToken).ConfigureAwait(false)).Dispose();
        }

        public async Task<ReprocessPage> ReprocessAsync(string channelId, string? videoId, string? cursor, CancellationToken cancellationToken = default)
        {
            var r = ApiRequest.Path("POST", "/api/channels/{id}/content/reprocess");
            r.PathParams["id"] = channelId;
            r.Headers["channelId"] = channelId;
            var body = new Dictionary<string, object>();
            if (videoId != null) body["videoId"] = videoId;
            else
            {
                body["all"] = true;
                if (cursor != null) body["cursor"] = cursor;
            }

            r.BodyJson = JsonSerializer.Serialize(body);
            using var doc = await SendAsync(r, cancellationToken).ConfigureAwait(false);
            var result = Unwrap(doc.RootElement);
            var results = Array(result, "results")
                .Select(x => new KeyValuePair<string, string>(Str(x, "videoId") ?? "", Str(x, "outcome") ?? "unavailable"))
                .Where(x => x.Key.Length > 0).ToList();
            var next = Str(result, "cursor");
            return new ReprocessPage(results, string.IsNullOrEmpty(next) ? null : next);
        }

        public async Task AppealReviewAsync(string channelId, string videoId, string message, CancellationToken cancellationToken = default)
        {
            var r = ApiRequest.Path("POST", "/api/videos/{id}/review/appeal");
            r.PathParams["id"] = videoId;
            r.Headers["channelId"] = channelId;
            r.BodyJson = JsonSerializer.Serialize(new Dictionary<string, object> { ["message"] = message });
            (await SendAsync(r, cancellationToken).ConfigureAwait(false)).Dispose();
        }

        public async Task ResubmitReviewAsync(string channelId, string videoId, CancellationToken cancellationToken = default)
        {
            var r = ApiRequest.Path("POST", "/api/videos/{id}/review/resubmit");
            r.PathParams["id"] = videoId;
            r.Headers["channelId"] = channelId;
            r.BodyJson = "{}";
            (await SendAsync(r, cancellationToken).ConfigureAwait(false)).Dispose();
        }
    }
}
