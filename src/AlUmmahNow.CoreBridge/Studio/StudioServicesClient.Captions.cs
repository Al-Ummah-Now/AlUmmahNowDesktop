using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AlUmmahNow.CoreBridge.Studio
{
    /// <summary>
    /// Caption versions and the runs that make them. A server without versions (404 on the list) has one draft per
    /// language instead: each is shown as a version whose id names its language, and its calls go to the drafts routes.
    /// </summary>
    public sealed partial class StudioServicesClient
    {
        private static string Versions(string videoId) => Captions(videoId) + "/versions";

        private static string DraftPath(string videoId, string language) => Captions(videoId) + "/drafts/" + Seg(language);

        /// <summary>The version's own path, or its draft's.</summary>
        private static string VersionPath(string videoId, string id) =>
            CaptionVersion.DraftLanguage(id) is { } language ? DraftPath(videoId, language) : Versions(videoId) + "/" + Seg(id);

        public async Task<CaptionVersionList> VersionsAsync(string videoId, string? channelId, CancellationToken cancellationToken = default)
        {
            try
            {
                return await Json(HttpMethod.Get, Versions(videoId), channelId, null, r => CaptionVersionJson.List(J.Data(r)), null, cancellationToken).ConfigureAwait(false);
            }
            catch (StudioApiException e) when (e.Status == 404)
            {
                // A video that is not there answers 404 here too.
                var drafts = await Json(HttpMethod.Get, Captions(videoId) + "/drafts", channelId, null, r => CaptionJson.DraftList(J.Data(r)), null, cancellationToken).ConfigureAwait(false);
                return new CaptionVersionList(drafts.Drafts.Select(CaptionVersion.FromDraft).ToList(), drafts.Claims);
            }
        }

        public Task<CaptionVersionText> VersionAsync(string videoId, string versionId, string? channelId, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Get, VersionPath(videoId, versionId), channelId, null, r =>
            {
                if (CaptionVersion.DraftLanguage(versionId) == null) return CaptionVersionJson.Text(J.Data(r));
                var draft = CaptionJson.Draft(J.Data(r));
                return new CaptionVersionText(CaptionVersion.FromDraft(draft.Summary), draft.Cues);
            }, null, cancellationToken);

        public Task<CaptionVersion> SaveVersionAsync(string videoId, string versionId, int baseRevision, IReadOnlyList<CaptionCue> cues, string? channelId, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Put, VersionPath(videoId, versionId), channelId, CaptionJson.SaveBody(baseRevision, cues),
                r => CaptionVersion.DraftLanguage(versionId) == null ? CaptionVersionJson.Version(J.Data(r)) : CaptionVersion.FromDraft(CaptionJson.Summary(J.Data(r))), null, cancellationToken);

        public Task DeleteVersionAsync(string videoId, string versionId, string? channelId, CancellationToken cancellationToken = default) =>
            Send(HttpMethod.Delete, VersionPath(videoId, versionId), channelId, null, cancellationToken);

        public Task<CaptionVersion> PublishVersionAsync(string videoId, string versionId, int baseRevision, string? channelId, CancellationToken cancellationToken = default)
        {
            var body = JsonSerializer.Serialize(new Dictionary<string, object> { ["baseVersion"] = baseRevision });
            return Json(HttpMethod.Post, VersionPath(videoId, versionId) + "/publish", channelId, body, r =>
            {
                var data = J.Data(r);
                if (CaptionVersion.DraftLanguage(versionId) == null) return CaptionVersionJson.Enveloped(data);
                return CaptionVersion.FromDraft(CaptionJson.Summary(data.TryGetProperty("draft", out var d) ? d : data));
            }, null, cancellationToken);
        }

        public Task<CaptionVersion> UnpublishVersionAsync(string videoId, string versionId, string? channelId, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Post, VersionPath(videoId, versionId) + "/unpublish", channelId, null, r => CaptionVersionJson.Enveloped(J.Data(r)), null, cancellationToken);

        public async Task<byte[]> DownloadVersionAsync(string videoId, string versionId, CaptionFormat format, string? channelId, CancellationToken cancellationToken = default)
        {
            using var file = new MemoryStream();
            await _http.DownloadAsync(VersionPath(videoId, versionId) + "/download", file, channelId,
                new Dictionary<string, string> { ["format"] = format == CaptionFormat.Srt ? "srt" : "vtt" }, cancellationToken).ConfigureAwait(false);
            return file.ToArray();
        }

        public Task<IReadOnlyList<CaptionJob>> JobsAsync(string videoId, string? channelId, CancellationToken cancellationToken = default) =>
            Json<IReadOnlyList<CaptionJob>>(HttpMethod.Get, Captions(videoId) + "/jobs", channelId, null, r => J.Array(J.Data(r), "jobs").Select(CaptionJson.Job).ToList(), null, cancellationToken);

        public Task<CaptionJob> StartJobAsync(string videoId, string language, Guid requestId, string? channelId, CancellationToken cancellationToken = default)
        {
            var body = JsonSerializer.Serialize(new Dictionary<string, object> { ["language"] = language, ["requestId"] = requestId });
            return Json(HttpMethod.Post, Captions(videoId) + "/jobs", channelId, body, r => OneJob(r), null, cancellationToken);
        }

        public Task<IReadOnlyList<CaptionJob>> TranslateCaptionsAsync(string channelId, string videoId, string sourceLanguage, string? sourceVersionId, IReadOnlyList<string> languages, Guid requestId, CancellationToken cancellationToken = default)
        {
            var body = CaptionJson.Write(w =>
            {
                w.WriteStartObject();
                w.WriteString("sourceLanguage", sourceLanguage);
                if (sourceVersionId != null && CaptionVersion.DraftLanguage(sourceVersionId) == null) w.WriteString("sourceVersionId", sourceVersionId);
                w.WriteStartArray("languages");
                foreach (var l in languages) w.WriteStringValue(l);
                w.WriteEndArray();
                w.WriteString("requestId", requestId);
                w.WriteEndObject();
            });
            return Json<IReadOnlyList<CaptionJob>>(HttpMethod.Post, Captions(videoId) + "/translations", channelId, body,
                r => J.Array(J.Data(r), "jobs").Select(CaptionJson.Job).ToList(), null, cancellationToken);
        }

        public Task<CaptionJob> CancelJobAsync(string videoId, string jobId, string? channelId, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Post, Captions(videoId) + "/jobs/" + Seg(jobId) + "/cancel", channelId, null, r => OneJob(r), null, cancellationToken);

        private static CaptionJob OneJob(JsonElement r) =>
            J.Data(r).TryGetProperty("job", out var j) ? CaptionJson.Job(j) : throw new StudioApiException("The caption job was not returned");

        public Task<CaptionMinutes> MinutesAsync(string videoId, string? channelId, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Get, Captions(videoId) + "/minutes", channelId, null, r => CaptionJson.Minutes(J.Data(r)), null, cancellationToken);

        public Task<TranscriptReceipt> SubmitTranscriptAsync(string videoId, string language, OnDeviceTranscript transcript, string? channelId, CancellationToken cancellationToken = default) =>
            Json(HttpMethod.Post, DraftPath(videoId, language) + "/transcript", channelId, CaptionJson.TranscriptBody(transcript),
                r => CaptionVersionJson.Receipt(J.Data(r)), null, cancellationToken);
    }
}
