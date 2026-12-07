using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AlUmmahNow.CoreBridge.Studio
{
    /// <summary>What initiate answered: the video, its upload session, and an earlier upload of the same item to continue.</summary>
    public sealed class ImportInitiated
    {
        public string VideoId { get; set; } = "";
        public string TusSessionId { get; set; } = "";
        public string? TusUploadId { get; set; }
        public bool Reused { get; set; }
        public long ChunkSize { get; set; }
    }

    /// <summary>upload/resume: a new session (and the earlier upload when it is the same size), already complete, or gone.</summary>
    public sealed class ImportResume
    {
        public string Kind { get; set; } = "gone";
        public string TusSessionId { get; set; } = "";
        public string? TusUploadId { get; set; }
        public long? TusUploadFileSize { get; set; }
    }

    /// <summary>
    /// The normal resumable upload for a Move from YouTube item (web lib/youtube-import/uploader.ts): initiate with
    /// <c>youtubeImport</c> (the server takes the item's title, description, dates and visibility), TUS through the
    /// api-videos proxy, then complete. The upload engine in aun-core sends no <c>youtubeImport</c>, so these calls
    /// are made here.
    /// </summary>
    public interface IImportUploadApi
    {
        /// <summary>Throws <see cref="StudioApiException"/> with the server's code (terms_required, youtube_item_taken, upload_limit …).</summary>
        Task<ImportInitiated> InitiateAsync(string channelId, string importId, string itemId, string title, long size, string mimeType, ImportFingerprint fingerprint, CancellationToken cancellationToken = default);

        Task<ImportResume> ResumeAsync(string channelId, string videoId, CancellationToken cancellationToken = default);

        /// <summary>Creates the TUS upload; returns its address.</summary>
        Task<string> CreateAsync(long size, IReadOnlyDictionary<string, string> metadata, CancellationToken cancellationToken = default);

        /// <summary>How much of the upload arrived.</summary>
        Task<long> OffsetAsync(string upload, CancellationToken cancellationToken = default);

        /// <summary>Sends one chunk at <paramref name="offset"/>; returns the new offset.</summary>
        Task<long> PatchAsync(string upload, long offset, byte[] chunk, CancellationToken cancellationToken = default);

        Task CompleteAsync(string channelId, string videoId, long size, CancellationToken cancellationToken = default);

        /// <summary>The upload can't finish: the video is flagged for a re-upload (best effort).</summary>
        Task ReportFailedAsync(string channelId, string videoId, string reason, CancellationToken cancellationToken = default);
    }

    /// <summary>The initiate fingerprint: the same file (or zip entry) again finds the same unfinished video.</summary>
    public sealed class ImportFingerprint
    {
        public string Name { get; set; } = "";
        public long Size { get; set; }
        public long LastModified { get; set; }
        public string Hash { get; set; } = "";
    }

    /// <summary>A TUS answer the upload can't go on from: the session or upload is gone (404/410), or another refusal.</summary>
    public sealed class TusException : Exception
    {
        public TusException(string message, int status) : base(message) => Status = status;

        public int Status { get; }

        public bool IsGone => Status == 404 || Status == 410;

        /// <summary>Worth trying again after a pause: a timeout, too many requests, or the server's trouble.</summary>
        public bool IsTransient => Status == 408 || Status == 429 || Status >= 500;
    }

    public sealed class ImportUploadClient : IImportUploadApi
    {
        public const string TusPath = "api/videos/tus";
        private readonly StudioHttpClient _http;

        public ImportUploadClient(StudioHttpClient http) => _http = http;

        public async Task<ImportInitiated> InitiateAsync(string channelId, string importId, string itemId, string title, long size, string mimeType, ImportFingerprint fingerprint, CancellationToken cancellationToken = default)
        {
            var body = JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["title"] = title,
                ["fileSize"] = size,
                ["mimeType"] = mimeType,
                ["fingerprint"] = new Dictionary<string, object> { ["name"] = fingerprint.Name, ["size"] = fingerprint.Size, ["lastModified"] = fingerprint.LastModified, ["hash"] = fingerprint.Hash },
                ["youtubeImport"] = new Dictionary<string, object> { ["importId"] = importId, ["itemId"] = itemId },
            });
            using var doc = await _http.SendJsonAsync(HttpMethod.Post, "api/videos/upload/initiate", channelId, body, cancellationToken: cancellationToken).ConfigureAwait(false);
            var r = J.Result(doc.RootElement);
            var initiated = new ImportInitiated
            {
                VideoId = J.Str(r, "videoId") ?? "",
                TusSessionId = J.Str(r, "tusSessionId") ?? "",
                TusUploadId = J.Str(r, "tusUploadId"),
                Reused = J.Bool(r, "reused"),
                ChunkSize = J.Long(r, "chunkSize"),
            };
            if (initiated.VideoId.Length == 0) throw new StudioApiException("initiate returned no video");
            return initiated;
        }

        public async Task<ImportResume> ResumeAsync(string channelId, string videoId, CancellationToken cancellationToken = default)
        {
            try
            {
                using var doc = await _http.SendJsonAsync(HttpMethod.Get, "api/videos/upload/resume/" + StudioHttpClient.Segment(videoId), channelId, cancellationToken: cancellationToken).ConfigureAwait(false);
                var r = J.Result(doc.RootElement);
                var session = J.Str(r, "tusSessionId") ?? "";
                return session.Length == 0
                    ? new ImportResume { Kind = "gone" }
                    : new ImportResume { Kind = "grant", TusSessionId = session, TusUploadId = J.Str(r, "tusUploadId"), TusUploadFileSize = J.LongOrNull(r, "tusUploadFileSize") };
            }
            catch (StudioApiException e) when (e.Status == 409)
            {
                // Its bytes already arrived: only the completion is missing
                return new ImportResume { Kind = "completed" };
            }
            catch (StudioApiException e) when (e.Status is int s && s >= 400 && s < 500 && s != 408)
            {
                return new ImportResume { Kind = "gone" };
            }
        }

        /// <summary><c>Upload-Metadata</c>: comma-separated "key base64(value)" pairs, keys in order (as aun-core sends them).</summary>
        public static string EncodeMetadata(IReadOnlyDictionary<string, string> metadata) =>
            string.Join(",", metadata.OrderBy(m => m.Key, StringComparer.Ordinal).Select(m => m.Key + " " + Convert.ToBase64String(Encoding.UTF8.GetBytes(m.Value))));

        public async Task<string> CreateAsync(long size, IReadOnlyDictionary<string, string> metadata, CancellationToken cancellationToken = default)
        {
            var answer = await _http.SendTusAsync(HttpMethod.Post, TusPath, new Dictionary<string, string>
            {
                ["Upload-Length"] = size.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["Upload-Metadata"] = EncodeMetadata(metadata),
            }, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (answer.Status != 201 && (answer.Status < 200 || answer.Status >= 300)) throw new TusException("TUS create failed", answer.Status);
            return answer.Headers.TryGetValue("Location", out var location) && location.Length > 0 ? location : throw new TusException("TUS create returned no Location", answer.Status);
        }

        public async Task<long> OffsetAsync(string upload, CancellationToken cancellationToken = default)
        {
            var answer = await _http.SendTusAsync(HttpMethod.Head, upload, new Dictionary<string, string>(), cancellationToken: cancellationToken).ConfigureAwait(false);
            if (answer.Status < 200 || answer.Status >= 300) throw new TusException("TUS HEAD failed", answer.Status);
            return answer.Offset ?? throw new TusException("TUS HEAD returned no Upload-Offset", answer.Status);
        }

        public async Task<long> PatchAsync(string upload, long offset, byte[] chunk, CancellationToken cancellationToken = default)
        {
            var answer = await _http.SendTusAsync(new HttpMethod("PATCH"), upload, new Dictionary<string, string>
            {
                ["Upload-Offset"] = offset.ToString(System.Globalization.CultureInfo.InvariantCulture),
            }, chunk, cancellationToken).ConfigureAwait(false);
            if (answer.Status < 200 || answer.Status >= 300) throw new TusException("TUS PATCH failed", answer.Status);
            return answer.Offset ?? offset + chunk.Length;
        }

        public async Task CompleteAsync(string channelId, string videoId, long size, CancellationToken cancellationToken = default)
        {
            var body = JsonSerializer.Serialize(new Dictionary<string, object> { ["videoId"] = videoId, ["fileSize"] = size });
            using var _ = await _http.SendJsonAsync(HttpMethod.Post, "api/videos/upload/complete", channelId, body, cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        public async Task ReportFailedAsync(string channelId, string videoId, string reason, CancellationToken cancellationToken = default)
        {
            try
            {
                var body = JsonSerializer.Serialize(new Dictionary<string, object> { ["reason"] = reason.Length > 500 ? reason.Substring(0, 500) : reason });
                using var _ = await _http.SendJsonAsync(HttpMethod.Post, "api/videos/upload/failed/" + StudioHttpClient.Segment(videoId), channelId, body, cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (e is StudioApiException or RateLimitedException or AuthRequiredException)
            {
                // Best effort: the server also notices an upload that never completes
            }
        }
    }
}
