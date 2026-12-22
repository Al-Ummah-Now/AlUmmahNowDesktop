using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AlUmmahNow.CoreBridge.Studio
{
    /// <summary>Caption drafts, server transcription and on-device transcripts of one video (AUN-CAPTIONS, E19 19.4).</summary>
    public interface ICaptionsApi
    {
        Task<CaptionDraftList> DraftsAsync(string videoId, string? channelId, CancellationToken cancellationToken = default);

        Task<CaptionDraft> DraftAsync(string videoId, string language, string? channelId, CancellationToken cancellationToken = default);

        /// <summary>Saves over <paramref name="baseVersion"/>; <see cref="StudioApiException.Code"/> <c>draft_conflict</c> when it changed meanwhile.</summary>
        Task<CaptionDraftSummary> SaveDraftAsync(string videoId, string language, int baseVersion, IReadOnlyList<CaptionCue> cues, string? channelId, CancellationToken cancellationToken = default);

        Task DeleteDraftAsync(string videoId, string language, string? channelId, CancellationToken cancellationToken = default);

        /// <summary><c>replaces_upload</c> (409) when an uploaded track exists and <paramref name="replaceUpload"/> is false.</summary>
        Task<CaptionDraftSummary> PublishDraftAsync(string videoId, string language, int baseVersion, bool replaceUpload, string? channelId, CancellationToken cancellationToken = default);

        Task<IReadOnlyList<CaptionJob>> JobsAsync(string videoId, string? channelId, CancellationToken cancellationToken = default);

        Task<CaptionJob> StartJobAsync(string videoId, string language, bool replace, string? channelId, CancellationToken cancellationToken = default);

        Task<CaptionJob> CancelJobAsync(string videoId, string jobId, string? channelId, CancellationToken cancellationToken = default);

        Task<CaptionMinutes> MinutesAsync(string videoId, string? channelId, CancellationToken cancellationToken = default);

        /// <summary>Queues a draft from a transcript made on this computer; returns the segment count. 409 <c>draft_exists</c> / <c>claim_pending</c>.</summary>
        Task<int> SubmitTranscriptAsync(string videoId, string language, OnDeviceTranscript transcript, string? channelId, CancellationToken cancellationToken = default);

        /// <summary>
        /// The official text of a Quran range (public, <c>GET /api/quran/passage</c>); null when the server has no fresh
        /// copy of the text (404 <c>feature_off</c>) or the range is not in the Quran.
        /// </summary>
        Task<QuranPassage?> QuranPassageAsync(string range, CancellationToken cancellationToken = default);
    }

    /// <summary>Institution mode (E19 19.9): the account's brand kit and shared assets. Writes are owner-only (403 otherwise).</summary>
    public interface IInstitutionApi
    {
        Task<BrandKitState> BrandKitAsync(string? channelId, CancellationToken cancellationToken = default);

        Task<BrandKit> SaveBrandKitAsync(BrandKit kit, CancellationToken cancellationToken = default);

        Task<StudioAssetLibrary> AssetsAsync(string? channelId, CancellationToken cancellationToken = default);

        /// <summary>The server reads the type from the bytes. 409 <c>library_full</c>; 400 <c>too_large</c>, <c>empty</c>, <c>unsupported_type</c>.</summary>
        Task<StudioAsset> AddAssetAsync(string name, byte[] bytes, CancellationToken cancellationToken = default);

        Task<byte[]> AssetDataAsync(string assetId, string? channelId, CancellationToken cancellationToken = default);

        Task DeleteAssetAsync(string assetId, CancellationToken cancellationToken = default);
    }

    /// <summary>Analytics beyond the overview (E19 19.6).</summary>
    public interface IInsightsApi
    {
        Task<AnalyticsSummary> SummaryAsync(string? channelId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default);

        Task<IReadOnlyList<DailyMetric>> DailyAsync(string? channelId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default);

        Task<VideoStats> VideoAsync(string videoId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default);

        Task<RetentionCurve> RetentionAsync(string videoId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default);
    }

    /// <summary>Renditions encoded on this computer (D11). <c>too_late</c> comes back as a 409 <see cref="StudioApiException"/>.</summary>
    public interface IRenditionsApi
    {
        Task<RenditionStaging> CreateAsync(string videoId, IReadOnlyList<string> rungs, IReadOnlyList<StagedFile> files, string encoder, string? channelId, CancellationToken cancellationToken = default);

        Task PutFileAsync(string videoId, string stagingId, StagedFile file, byte[] bytes, string? channelId, CancellationToken cancellationToken = default);

        /// <summary>Part <paramref name="part"/> (from 1) of a file above one PUT (<see cref="RenditionStaging.Parts"/>).</summary>
        Task PutPartAsync(string videoId, string stagingId, StagedFile file, int part, byte[] bytes, string? channelId, CancellationToken cancellationToken = default);

        /// <summary>409 <c>files_missing</c> with <see cref="StudioApiException.Missing"/> lists files to send again.</summary>
        Task CompleteAsync(string videoId, string stagingId, string? channelId, CancellationToken cancellationToken = default);

        Task CancelAsync(string videoId, string stagingId, string? channelId, CancellationToken cancellationToken = default);
    }

    public interface IDeviceLiveApi
    {
        Task<StudioLiveIngestView> GetDeviceIngestAsync(string streamId, string? channelId, CancellationToken cancellationToken);
        Task<StudioLiveState> EndLiveStreamAsync(string streamId, string? channelId = null, CancellationToken cancellationToken = default);
    }

    /// <summary>The NAT-S2 and Studio Live routes over <see cref="StudioHttpClient"/>.</summary>
    public sealed partial class StudioServicesClient : IDeviceLiveApi, ICaptionsApi, IInstitutionApi, IInsightsApi, IRenditionsApi, IStudioLiveApi
    {
        private readonly StudioHttpClient _http;

        public StudioServicesClient(StudioHttpClient http) => _http = http;

        private static string Seg(string v) => StudioHttpClient.Segment(v);

        private static string Captions(string videoId) => "/api/videos/" + Seg(videoId) + "/captions";

        private async Task<T> Json<T>(HttpMethod method, string path, string? channelId, string? body, Func<JsonElement, T> read, IReadOnlyDictionary<string, string>? query = null, CancellationToken ct = default)
        {
            using var doc = await _http.SendJsonAsync(method, path, channelId, body, query, ct).ConfigureAwait(false);
            return read(doc.RootElement);
        }

        // Captions

        public async Task<QuranPassage?> QuranPassageAsync(string range, CancellationToken cancellationToken = default)
        {
            try
            {
                return await Json(HttpMethod.Get, "/api/quran/passage", null, null, r => CaptionJson.Passage(J.Data(r)),
                    new Dictionary<string, string> { ["range"] = range }, cancellationToken).ConfigureAwait(false);
            }
            catch (StudioApiException e) when (e.Status == 404)
            {
                return null;
            }
        }

        public Task<CaptionDraftList> DraftsAsync(string videoId, string? channelId, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Get, Captions(videoId) + "/drafts", channelId, null, r => CaptionJson.DraftList(J.Data(r)), null, cancellationToken);

        public Task<CaptionDraft> DraftAsync(string videoId, string language, string? channelId, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Get, Captions(videoId) + "/drafts/" + Seg(language), channelId, null, r => CaptionJson.Draft(J.Data(r)), null, cancellationToken);

        public Task<CaptionDraftSummary> SaveDraftAsync(string videoId, string language, int baseVersion, IReadOnlyList<CaptionCue> cues, string? channelId, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Put, Captions(videoId) + "/drafts/" + Seg(language), channelId, CaptionJson.SaveBody(baseVersion, cues), r => CaptionJson.Summary(J.Data(r)), null, cancellationToken);

        public async Task DeleteDraftAsync(string videoId, string language, string? channelId, CancellationToken cancellationToken = default) =>
            (await _http.SendJsonAsync(HttpMethod.Delete, Captions(videoId) + "/drafts/" + Seg(language), channelId, null, null, cancellationToken).ConfigureAwait(false)).Dispose();

        public Task<CaptionDraftSummary> PublishDraftAsync(string videoId, string language, int baseVersion, bool replaceUpload, string? channelId, CancellationToken cancellationToken = default)
        {
            var body = JsonSerializer.Serialize(new Dictionary<string, object> { ["baseVersion"] = baseVersion, ["replaceUpload"] = replaceUpload });
            return Json(HttpMethod.Post, Captions(videoId) + "/drafts/" + Seg(language) + "/publish", channelId, body,
                r => J.Data(r).TryGetProperty("draft", out var d) ? CaptionJson.Summary(d) : CaptionJson.Summary(J.Data(r)), null, cancellationToken);
        }

        public Task<IReadOnlyList<CaptionJob>> JobsAsync(string videoId, string? channelId, CancellationToken cancellationToken = default) =>
            Json<IReadOnlyList<CaptionJob>>(HttpMethod.Get, Captions(videoId) + "/jobs", channelId, null, r => J.Array(J.Data(r), "jobs").Select(CaptionJson.Job).ToList(), null, cancellationToken);

        public Task<CaptionJob> StartJobAsync(string videoId, string language, bool replace, string? channelId, CancellationToken cancellationToken = default)
        {
            var body = JsonSerializer.Serialize(new Dictionary<string, object> { ["language"] = language, ["replace"] = replace });
            return Json(HttpMethod.Post, Captions(videoId) + "/jobs", channelId, body, r => OneJob(r), null, cancellationToken);
        }

        public Task<CaptionJob> CancelJobAsync(string videoId, string jobId, string? channelId, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Post, Captions(videoId) + "/jobs/" + Seg(jobId) + "/cancel", channelId, null, r => OneJob(r), null, cancellationToken);

        private static CaptionJob OneJob(JsonElement r) =>
            J.Data(r).TryGetProperty("job", out var j) ? CaptionJson.Job(j) : throw new StudioApiException("The caption job was not returned");

        public Task<CaptionMinutes> MinutesAsync(string videoId, string? channelId, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Get, Captions(videoId) + "/minutes", channelId, null, r => CaptionJson.Minutes(J.Data(r)), null, cancellationToken);

        public Task<int> SubmitTranscriptAsync(string videoId, string language, OnDeviceTranscript transcript, string? channelId, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Post, Captions(videoId) + "/drafts/" + Seg(language) + "/transcript", channelId, CaptionJson.TranscriptBody(transcript),
                r => (int)J.Num(J.Data(r), "segments"), null, cancellationToken);

        // Institution

        public Task<BrandKitState> BrandKitAsync(string? channelId, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Get, "/api/studio/brand-kit", channelId, null, r =>
            {
                var d = J.Data(r);
                var kit = d.TryGetProperty("kit", out var k) ? BrandKit.Read(k) : new BrandKit();
                return new BrandKitState(kit, J.Bool(d, "saved"), J.Bool(d, "canEdit"));
            }, null, cancellationToken);

        public Task<BrandKit> SaveBrandKitAsync(BrandKit kit, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Put, "/api/studio/brand-kit", null, kit.ToJson(), r => J.Data(r).TryGetProperty("kit", out var k) ? BrandKit.Read(k) : kit, null, cancellationToken);

        public Task<StudioAssetLibrary> AssetsAsync(string? channelId, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Get, "/api/studio/assets", channelId, null, r => StudioAssetLibrary.Read(J.Data(r)), null, cancellationToken);

        public async Task<StudioAsset> AddAssetAsync(string name, byte[] bytes, CancellationToken cancellationToken = default)
        {
            var trimmed = (name ?? "").Trim();
            if (trimmed.Length > StudioAssetLibrary.MaxNameChars) trimmed = trimmed.Substring(0, StudioAssetLibrary.MaxNameChars);
            var query = new Dictionary<string, string> { ["name"] = trimmed };
            using var doc = await _http.SendBytesAsync(HttpMethod.Post, "/api/studio/assets", bytes, null, query, cancellationToken).ConfigureAwait(false);
            return StudioAsset.Read(J.Data(doc.RootElement));
        }

        public Task<byte[]> AssetDataAsync(string assetId, string? channelId, CancellationToken cancellationToken = default) =>
            _http.GetBytesAsync("/api/studio/assets/" + Seg(assetId), channelId, cancellationToken);

        public async Task DeleteAssetAsync(string assetId, CancellationToken cancellationToken = default) =>
            (await _http.SendJsonAsync(HttpMethod.Delete, "/api/studio/assets/" + Seg(assetId), null, null, null, cancellationToken).ConfigureAwait(false)).Dispose();

        // Insights (raw objects, no envelope)

        private static Dictionary<string, string> Range(DateTimeOffset from, DateTimeOffset to, string? channelId = null)
        {
            var q = new Dictionary<string, string> { ["dateFrom"] = Iso(from), ["dateTo"] = Iso(to) };
            if (!string.IsNullOrEmpty(channelId)) q["channelId"] = channelId!;
            return q;
        }

        private static string Iso(DateTimeOffset t) => t.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

        public Task<AnalyticsSummary> SummaryAsync(string? channelId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Get, "/api/analytics/summary", null, null, r => AnalyticsSummary.Read(J.Data(r)), Range(from, to, channelId), cancellationToken);

        public Task<IReadOnlyList<DailyMetric>> DailyAsync(string? channelId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default) =>
            Json<IReadOnlyList<DailyMetric>>(HttpMethod.Get, "/api/analytics/metrics", null, null, r =>
            {
                var arr = r.ValueKind == JsonValueKind.Array ? r : J.Data(r);
                return arr.ValueKind == JsonValueKind.Array
                    ? arr.EnumerateArray().Select(DailyMetric.Read).Where(d => d != null).Select(d => d!).OrderBy(d => d.Day).ToList()
                    : new List<DailyMetric>();
            }, Range(from, to, channelId), cancellationToken);

        public Task<VideoStats> VideoAsync(string videoId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Get, "/api/analytics/videos/" + Seg(videoId), null, null, r =>
            {
                var d = J.Data(r);
                return VideoStats.Read(d.TryGetProperty("result", out var res) && res.ValueKind == JsonValueKind.Object ? res : d);
            }, Range(from, to), cancellationToken);

        public Task<RetentionCurve> RetentionAsync(string videoId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Get, "/api/analytics/videos/" + Seg(videoId) + "/retention", null, null, r => RetentionCurve.Read(J.Data(r)), Range(from, to), cancellationToken);

        // Renditions

        private static string Renditions(string videoId) => "/api/videos/" + Seg(videoId) + "/renditions";

        public Task<RenditionStaging> CreateAsync(string videoId, IReadOnlyList<string> rungs, IReadOnlyList<StagedFile> files, string encoder, string? channelId, CancellationToken cancellationToken = default)
        {
            var body = CaptionJson.Write(w =>
            {
                w.WriteStartObject();
                w.WriteStartArray("rungs");
                foreach (var r in rungs) w.WriteStringValue(r);
                w.WriteEndArray();
                w.WriteStartArray("files");
                foreach (var f in files)
                {
                    w.WriteStartObject();
                    w.WriteString("path", f.Path);
                    w.WriteNumber("bytes", f.Bytes);
                    w.WriteEndObject();
                }

                w.WriteEndArray();
                w.WriteString("encoder", encoder);
                w.WriteEndObject();
            });
            return Json(HttpMethod.Post, Renditions(videoId), channelId, body, r =>
            {
                var d = J.Data(r);
                var id = J.Str(d, "stagingId") ?? throw new StudioApiException("No staging id was returned");
                return new RenditionStaging(
                    id,
                    J.Str(d, "status") ?? "uploading",
                    J.NumOrNull(d, "maxFileBytes") is double m ? (long)m : (long?)null,
                    J.NumOrNull(d, "partBytes") is double p && p > 0 ? (long)p : (long?)null);
            }, null, cancellationToken);
        }

        public async Task PutFileAsync(string videoId, string stagingId, StagedFile file, byte[] bytes, string? channelId, CancellationToken cancellationToken = default)
        {
            var parts = file.Parts ?? throw new ArgumentException("Not a <rung>/<file> path: " + file.Path, nameof(file));
            if (bytes.LongLength != file.Bytes) throw new ArgumentException(file.Path + " is " + bytes.LongLength + " bytes, declared " + file.Bytes, nameof(bytes));
            var path = Renditions(videoId) + "/" + Seg(stagingId) + "/files/" + Seg(parts.Rung) + "/" + Seg(parts.File);
            (await _http.SendBytesAsync(HttpMethod.Put, path, bytes, channelId, null, cancellationToken).ConfigureAwait(false)).Dispose();
        }

        public async Task PutPartAsync(string videoId, string stagingId, StagedFile file, int part, byte[] bytes, string? channelId, CancellationToken cancellationToken = default)
        {
            var parts = file.Parts ?? throw new ArgumentException("Not a <rung>/<file> path: " + file.Path, nameof(file));
            if (part < 1 || part > 99_999) throw new ArgumentOutOfRangeException(nameof(part));
            var path = Renditions(videoId) + "/" + Seg(stagingId) + "/files/" + Seg(parts.Rung) + "/" + Seg(parts.File);
            var query = new Dictionary<string, string> { ["part"] = part.ToString(CultureInfo.InvariantCulture) };
            (await _http.SendBytesAsync(HttpMethod.Put, path, bytes, channelId, query, cancellationToken).ConfigureAwait(false)).Dispose();
        }

        public async Task CompleteAsync(string videoId, string stagingId, string? channelId, CancellationToken cancellationToken = default) =>
            (await _http.SendJsonAsync(HttpMethod.Post, Renditions(videoId) + "/" + Seg(stagingId) + "/complete", channelId, null, null, cancellationToken).ConfigureAwait(false)).Dispose();

        public async Task CancelAsync(string videoId, string stagingId, string? channelId, CancellationToken cancellationToken = default) =>
            (await _http.SendJsonAsync(HttpMethod.Delete, Renditions(videoId) + "/" + Seg(stagingId), channelId, null, null, cancellationToken).ConfigureAwait(false)).Dispose();

        // Live control room (E19 19.7)

        private static string LiveStreamPath(string streamId) => "/api/live-streams/" + Seg(streamId);

        private static StudioLiveStream OneLiveStream(JsonElement root)
        {
            var payload = J.Result(root);
            var stream = payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("stream", out var s) && s.ValueKind == JsonValueKind.Object ? s : payload;
            var parsed = StudioLiveStream.Read(stream);
            if (string.IsNullOrEmpty(parsed.Id)) throw new StudioApiException("The live stream was not returned");
            return parsed;
        }

        public Task<StudioLiveQuota?> LiveQuotaAsync(CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Get, "/api/me/creator", null, null, StudioLiveQuota.Read, null, cancellationToken);

        public Task<StudioLivePage> ListLiveStreamsAsync(string channelId, string? cursor = null, int limit = 30, CancellationToken cancellationToken = default)
        {
            var q = new Dictionary<string, string>
            {
                ["channelId"] = channelId ?? "",
                ["limit"] = limit.ToString(CultureInfo.InvariantCulture),
            };
            if (!string.IsNullOrEmpty(cursor)) q["cursor"] = cursor!;
            return Json(HttpMethod.Get, "/api/live-streams", channelId, null, StudioLivePage.Read, q, cancellationToken);
        }

        public Task<StudioLiveStream> GetLiveStreamAsync(string streamId, string? channelId = null, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Get, LiveStreamPath(streamId), channelId, null, OneLiveStream, null, cancellationToken);

        public Task<StudioLiveStream> CreateLiveStreamAsync(StudioLiveCreateRequest request, string? channelId = null, CancellationToken cancellationToken = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return Json(HttpMethod.Post, "/api/live-streams", channelId, request.ToJson(), OneLiveStream, null, cancellationToken);
        }

        public async Task DeleteLiveStreamAsync(string streamId, string? channelId = null, CancellationToken cancellationToken = default) =>
            (await _http.SendJsonAsync(HttpMethod.Delete, LiveStreamPath(streamId), channelId, null, null, cancellationToken).ConfigureAwait(false)).Dispose();

        public Task<StudioLiveIngestView> GetDeviceIngestAsync(string streamId, string? channelId, CancellationToken cancellationToken) =>
            Json(HttpMethod.Get, LiveStreamPath(streamId) + "/ingest", channelId, null, StudioLiveIngestView.Read, new Dictionary<string, string> { ["protocol"] = "https-hls" }, cancellationToken);

        public Task<StudioLiveIngestView> GetLiveIngestAsync(string streamId, string? channelId = null, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Get, LiveStreamPath(streamId) + "/ingest", channelId, null, StudioLiveIngestView.Read, null, cancellationToken);

        private static StudioLiveState OneLiveState(JsonElement root)
        {
            var payload = J.Result(root);
            var node = payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("state", out var s) && s.ValueKind == JsonValueKind.Object ? s : payload;
            return StudioLiveState.Read(node) ?? throw new StudioApiException("The live stream state was not returned");
        }

        public Task<StudioLiveState> GetLiveStateAsync(string streamId, string? channelId = null, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Get, LiveStreamPath(streamId) + "/state", channelId, null, OneLiveState, null, cancellationToken);

        public Task<StudioLiveIngestView> StartLiveStreamAsync(string streamId, string? channelId = null, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Post, LiveStreamPath(streamId) + "/start", channelId, null, StudioLiveIngestView.Read, null, cancellationToken);

        public Task<StudioLiveState> EndLiveStreamAsync(string streamId, string? channelId = null, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Post, LiveStreamPath(streamId) + "/end", channelId, null, OneLiveState, null, cancellationToken);

        private static readonly HttpMethod PatchMethod = new HttpMethod("PATCH");

        public Task<StudioLiveChatPage> GetLiveChatAsync(string streamId, string? afterId = null, string? before = null, int limit = 50, string? channelId = null, CancellationToken cancellationToken = default)
        {
            var q = new Dictionary<string, string> { ["limit"] = limit.ToString(CultureInfo.InvariantCulture) };
            if (!string.IsNullOrEmpty(afterId)) q["afterId"] = afterId!;
            if (!string.IsNullOrEmpty(before)) q["before"] = before!;
            return Json(HttpMethod.Get, LiveStreamPath(streamId) + "/chat", channelId, null, StudioLiveChatPage.Read, q, cancellationToken);
        }

        public Task<IReadOnlyList<StudioLiveChatMessage>> GetHeldLiveChatAsync(string streamId, string? channelId = null, CancellationToken cancellationToken = default) =>
            Json<IReadOnlyList<StudioLiveChatMessage>>(HttpMethod.Get, LiveStreamPath(streamId) + "/chat/held", channelId, null,
                r => J.Array(J.Result(r), "messages").Select(StudioLiveChatMessage.Read).Where(m => !string.IsNullOrEmpty(m.Id)).ToList(),
                null, cancellationToken);

        public Task<StudioLiveChatMessage> PostLiveChatAsync(string streamId, string text, string? channelId = null, CancellationToken cancellationToken = default)
        {
            var body = CaptionJson.Write(w =>
            {
                w.WriteStartObject();
                w.WriteString("text", text ?? "");
                w.WriteEndObject();
            });
            return Json(HttpMethod.Post, LiveStreamPath(streamId) + "/chat", channelId, body, r =>
            {
                var payload = J.Result(r);
                var node = payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("message", out var m) ? m : payload;
                var msg = StudioLiveChatMessage.Read(node);
                if (string.IsNullOrEmpty(msg.Id)) throw new StudioApiException("The chat message was not returned");
                return msg;
            }, null, cancellationToken);
        }

        public async Task ModerateLiveChatAsync(string streamId, string messageId, StudioLiveChatAction action, string? channelId = null, CancellationToken cancellationToken = default)
        {
            var body = CaptionJson.Write(w =>
            {
                w.WriteStartObject();
                w.WriteString("action", StudioLiveChatActions.Wire(action));
                w.WriteEndObject();
            });
            (await _http.SendJsonAsync(HttpMethod.Post, LiveStreamPath(streamId) + "/chat/" + Seg(messageId) + "/moderate", channelId, body, null, cancellationToken).ConfigureAwait(false)).Dispose();
        }

        public Task<StudioLiveChatSettings> UpdateLiveChatSettingsAsync(string streamId, StudioLiveChatSettings settings, string? channelId = null, CancellationToken cancellationToken = default)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            return Json(PatchMethod, LiveStreamPath(streamId) + "/chat/settings", channelId, settings.ToJson(), StudioLiveChatSettings.Read, null, cancellationToken);
        }

        public Task<StudioLiveStream> UpdateLiveStreamAsync(string streamId, StudioLiveUpdate update, string? channelId = null, CancellationToken cancellationToken = default)
        {
            if (update == null) throw new ArgumentNullException(nameof(update));
            return Json(PatchMethod, LiveStreamPath(streamId), channelId, update.ToJson(), OneLiveStream, null, cancellationToken);
        }

        public Task<StudioLiveStream> SchedulePremiereAsync(string videoId, StudioPremiereRequest request, string? channelId = null, CancellationToken cancellationToken = default)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            return Json(HttpMethod.Post, "/api/videos/" + Uri.EscapeDataString(videoId) + "/premiere", channelId, request.ToJson(), OneLiveStream, null, cancellationToken);
        }

        public Task<StudioLiveStream> SwapPremiereAsync(string streamId, string videoId, string? channelId = null, CancellationToken cancellationToken = default) =>
            Json(PatchMethod, LiveStreamPath(streamId) + "/premiere", channelId, CaptionJson.Write(w =>
            {
                w.WriteStartObject();
                w.WriteString("videoId", videoId);
                w.WriteEndObject();
            }), OneLiveStream, null, cancellationToken);
    }
}
