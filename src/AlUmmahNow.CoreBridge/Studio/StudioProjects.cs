using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AlUmmahNow.CoreBridge.Studio
{
    /// <summary>State of a server MP4 render (<c>apps/api-videos/src/endpoints/studio/projects.ts</c>).</summary>
    public enum StudioExportStatus
    {
        Queued,
        Ready,
        Failed,
    }

    /// <summary>How a finished server MP4 render is published back to the channel.</summary>
    public enum StudioPublishMode
    {
        Replace,
        Draft,
        Revert,
    }

    /// <summary>Processing state of a published edit (replacement, new draft, or restore).</summary>
    public enum StudioPublicationStatus
    {
        Processing,
        Ready,
        Failed,
    }

    /// <summary>
    /// A video's editing project on the server (<c>GET/PUT /api/studio/projects/:videoId</c>): the Core EDL v1 JSON,
    /// its optimistic-concurrency revision (null until first saved), whether the caption timing review banner is active,
    /// and the export id currently replacing the video's media (null when the original is active).
    /// </summary>
    public sealed class StudioProjectState
    {
        public StudioProjectState(string projectJson, string? revision, bool captionTimingReview = false, string? activeExportId = null)
        {
            ProjectJson = projectJson ?? throw new ArgumentNullException(nameof(projectJson));
            Revision = revision;
            CaptionTimingReview = captionTimingReview;
            ActiveExportId = string.IsNullOrEmpty(activeExportId) ? null : activeExportId;
        }

        public string ProjectJson { get; }
        public string? Revision { get; }
        public bool CaptionTimingReview { get; }
        public string? ActiveExportId { get; }

        public StudioProjectState With(string? projectJson = null, string? revision = null, bool keepRevision = false, bool? captionTimingReview = null, string? activeExportId = null, bool keepActiveExportId = false) =>
            new StudioProjectState(
                projectJson ?? ProjectJson,
                keepRevision ? Revision : revision,
                captionTimingReview ?? CaptionTimingReview,
                keepActiveExportId ? ActiveExportId : activeExportId);

        internal static StudioProjectState Read(JsonElement data)
        {
            if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("project", out var project) || project.ValueKind != JsonValueKind.Object)
            {
                throw new StudioApiException("The Studio project was not returned");
            }

            var revision = J.Str(data, "revision");
            if (revision != null && revision.Length == 0) revision = null;
            var activeExportId = J.Str(data, "activeExportId");
            if (activeExportId != null && activeExportId.Length == 0) activeExportId = null;
            return new StudioProjectState(project.GetRawText(), revision, J.Bool(data, "captionTimingReview"), activeExportId);
        }
    }

    /// <summary>A server MP4 export job (<c>POST/GET /api/studio/projects/:videoId/exports</c>).</summary>
    public sealed class StudioExportState
    {
        public StudioExportState(string exportId, StudioExportStatus status, string? failureReason = null)
        {
            ExportId = exportId ?? throw new ArgumentNullException(nameof(exportId));
            Status = status;
            FailureReason = string.IsNullOrWhiteSpace(failureReason) ? null : failureReason;
        }

        public string ExportId { get; }
        public StudioExportStatus Status { get; }
        public string? FailureReason { get; }

        internal static StudioExportState Read(JsonElement data)
        {
            var id = J.Str(data, "exportId");
            if (string.IsNullOrEmpty(id)) throw new StudioApiException("The export id was not returned");
            var status = StudioProjectsRules.ParseExportStatus(J.Str(data, "status"));
            var reason = J.Str(data, "reason") ?? J.Str(data, "error");
            return new StudioExportState(id!, status, reason);
        }
    }

    /// <summary>Publication state for a replacement, new draft, or restore (<c>POST/GET .../publish</c>).</summary>
    public sealed class StudioPublication
    {
        public StudioPublication(string videoId, StudioPublicationStatus status, bool captionTimingReview = false, bool reused = false)
        {
            VideoId = videoId ?? throw new ArgumentNullException(nameof(videoId));
            Status = status;
            CaptionTimingReview = captionTimingReview;
            Reused = reused;
        }

        public string VideoId { get; }
        public StudioPublicationStatus Status { get; }
        public bool CaptionTimingReview { get; }
        public bool Reused { get; }

        internal static StudioPublication Read(JsonElement data)
        {
            var videoId = J.Str(data, "videoId");
            if (string.IsNullOrEmpty(videoId)) throw new StudioApiException("The published video id was not returned");
            var status = StudioProjectsRules.ParsePublicationStatus(J.Str(data, "status"));
            return new StudioPublication(videoId!, status, J.Bool(data, "captionTimingReview"), J.Bool(data, "reused"));
        }
    }

    /// <summary>An authorized video from the same channel resolved for appending to a timeline (<c>GET .../sources/:sourceId</c>).</summary>
    public sealed class StudioTimelineSource
    {
        public StudioTimelineSource(string sourceJson, string sourceId, string path, long durationMs, string title, string playUrl)
        {
            SourceJson = sourceJson ?? throw new ArgumentNullException(nameof(sourceJson));
            SourceId = sourceId ?? throw new ArgumentNullException(nameof(sourceId));
            Path = path ?? throw new ArgumentNullException(nameof(path));
            DurationMs = durationMs;
            Title = title ?? "";
            PlayUrl = playUrl ?? "";
        }

        public string SourceJson { get; }
        public string SourceId { get; }
        public string Path { get; }
        public long DurationMs { get; }
        public string Title { get; }
        public string PlayUrl { get; }

        internal static StudioTimelineSource Read(JsonElement data)
        {
            if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("source", out var source) || source.ValueKind != JsonValueKind.Object)
            {
                throw new StudioApiException("The timeline source was not returned");
            }

            var sourceId = J.Str(source, "id");
            var path = J.Str(source, "path");
            var durationMs = J.Long(source, "durationMs");
            if (string.IsNullOrEmpty(sourceId) || string.IsNullOrEmpty(path) || durationMs <= 0)
            {
                throw new StudioApiException("The timeline source is incomplete");
            }

            return new StudioTimelineSource(
                source.GetRawText(),
                sourceId!,
                path!,
                durationMs,
                J.Str(data, "title") ?? "",
                J.Str(data, "playUrl") ?? "");
        }
    }

    /// <summary>Shared rules for Server Studio Projects (§4b, matching web <c>project-client.ts</c> and <c>projects.ts</c>).</summary>
    public static class StudioProjectsRules
    {
        public const string VideoSourcePrefix = "aun:video:";

        public static string WireMode(StudioPublishMode mode) => mode switch
        {
            StudioPublishMode.Replace => "replace",
            StudioPublishMode.Draft => "draft",
            StudioPublishMode.Revert => "revert",
            _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, null),
        };

        public static StudioExportStatus ParseExportStatus(string? value) => value switch
        {
            "ready" => StudioExportStatus.Ready,
            "failed" => StudioExportStatus.Failed,
            "queued" => StudioExportStatus.Queued,
            _ => throw new StudioApiException("Unknown Studio export status: " + (value ?? "(null)")),
        };

        public static StudioPublicationStatus ParsePublicationStatus(string? value) => value switch
        {
            "ready" => StudioPublicationStatus.Ready,
            "failed" => StudioPublicationStatus.Failed,
            "processing" => StudioPublicationStatus.Processing,
            _ => throw new StudioApiException("Unknown Studio publication status: " + (value ?? "(null)")),
        };

        /// <summary>Whether a channel video can be opened or appended in the server timeline editor (web <c>StudioTimeline.tsx</c>).</summary>
        public static bool CanEditVideoTimeline(StudioVideo? video) =>
            video != null
            && (video.Status == StudioVideoStatus.Ready || video.Status == StudioVideoStatus.Unknown)
            && (video.StudioStatus == null
                || video.StudioStatus == StudioContentStatus.Published
                || video.StudioStatus == StudioContentStatus.Drafts
                || video.StudioStatus == StudioContentStatus.Scheduled);

        /// <summary>Whether an API error represents a revision conflict (409 <c>project_changed</c>).</summary>
        public static bool IsProjectConflict(Exception ex) =>
            ex is StudioApiException api && (api.Status == 409 || string.Equals(api.Code, "project_changed", StringComparison.Ordinal));

        /// <summary>Extracts the video id from a server source path (<c>aun:video:&lt;id&gt;</c>), or null.</summary>
        public static string? SourceVideoId(string? path)
        {
            if (path == null || !path.StartsWith(VideoSourcePrefix, StringComparison.Ordinal)) return null;
            var id = path.Substring(VideoSourcePrefix.Length);
            return id.Length > 0 ? id : null;
        }

        /// <summary>Suggested file name (without extension) when saving a downloaded server export.</summary>
        public static string SuggestedDownloadName(string videoId) => "studio-" + StudioHttpClient.Segment(videoId);
    }

    /// <summary>
    /// Server Studio Projects API (§4b, <c>apps/api-videos/src/endpoints/studio/projects.ts</c>):
    /// load/save Core EDL v1 projects with revision checks, resolve channel video sources, queue/poll/download server
    /// MP4 exports, publish (replace, save as new draft, restore original), and dismiss caption timing review notices.
    /// </summary>
    public interface IStudioProjectsApi
    {
        Task<StudioProjectState> GetProjectAsync(string channelId, string videoId, CancellationToken cancellationToken = default);

        /// <summary>Saves against <paramref name="revision"/>; throws 409 <c>project_changed</c> on concurrent modification.</summary>
        Task<StudioProjectState> SaveProjectAsync(string channelId, string videoId, string? revision, string projectJson, CancellationToken cancellationToken = default);

        Task<StudioTimelineSource> GetTimelineSourceAsync(string channelId, string videoId, string sourceVideoId, CancellationToken cancellationToken = default);

        Task<StudioExportState> CreateExportAsync(string channelId, string videoId, string revision, CancellationToken cancellationToken = default);

        Task<StudioExportState> GetExportAsync(string channelId, string videoId, string exportId, CancellationToken cancellationToken = default);

        /// <summary>Streams the completed MP4 bytes into <paramref name="destination"/> via first-party <see cref="StudioHttpClient"/>.</summary>
        Task DownloadExportAsync(string channelId, string videoId, string exportId, Stream destination, CancellationToken cancellationToken = default);

        Task<StudioPublication> PublishExportAsync(string channelId, string videoId, string exportId, StudioPublishMode mode, CancellationToken cancellationToken = default);

        Task<StudioPublication> GetPublicationAsync(string channelId, string videoId, string exportId, StudioPublishMode mode, CancellationToken cancellationToken = default);

        Task DismissCaptionTimingReviewAsync(string channelId, string videoId, CancellationToken cancellationToken = default);
    }

    /// <summary>First-party HTTP client for <see cref="IStudioProjectsApi"/> over <see cref="StudioHttpClient"/>.</summary>
    public sealed class StudioProjectsClient : IStudioProjectsApi
    {
        private readonly StudioHttpClient _http;

        public StudioProjectsClient(StudioHttpClient http) => _http = http ?? throw new ArgumentNullException(nameof(http));

        private static string Seg(string value) => StudioHttpClient.Segment(value);

        private static string ProjectPath(string videoId) => "/api/studio/projects/" + Seg(videoId);

        private static JsonElement CheckedData(JsonElement root)
        {
            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("success", out var ok)
                && ok.ValueKind == JsonValueKind.False)
            {
                var code = J.Str(root, "code") ?? J.Str(root, "error");
                throw StudioApiException.FromServer("Studio project request refused" + (code == null ? "" : ": " + code), 200, code);
            }

            return J.Data(root);
        }

        private async Task<T> SendAsync<T>(HttpMethod method, string path, string channelId, string? body, Func<JsonElement, T> read, IReadOnlyDictionary<string, string>? query = null, CancellationToken ct = default)
        {
            using var doc = await _http.SendJsonAsync(method, path, channelId, body, query, ct).ConfigureAwait(false);
            return read(CheckedData(doc.RootElement));
        }

        public Task<StudioProjectState> GetProjectAsync(string channelId, string videoId, CancellationToken cancellationToken = default) =>
            SendAsync(HttpMethod.Get, ProjectPath(videoId), channelId, null, StudioProjectState.Read, null, cancellationToken);

        public Task<StudioProjectState> SaveProjectAsync(string channelId, string videoId, string? revision, string projectJson, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(projectJson)) throw new ArgumentException("Project JSON is required.", nameof(projectJson));
            // Embed the parsed EDL object directly so the request body matches { "project": {...}, "revision": ... }.
            using var projectDoc = JsonDocument.Parse(projectJson);
            var body = WriteJson(w =>
            {
                w.WriteStartObject();
                w.WritePropertyName("project");
                projectDoc.RootElement.WriteTo(w);
                if (revision == null) w.WriteNull("revision");
                else w.WriteString("revision", revision);
                w.WriteEndObject();
            });
            return SendAsync(HttpMethod.Put, ProjectPath(videoId), channelId, body, StudioProjectState.Read, null, cancellationToken);
        }

        public Task<StudioTimelineSource> GetTimelineSourceAsync(string channelId, string videoId, string sourceVideoId, CancellationToken cancellationToken = default) =>
            SendAsync(HttpMethod.Get, ProjectPath(videoId) + "/sources/" + Seg(sourceVideoId), channelId, null, StudioTimelineSource.Read, null, cancellationToken);

        public Task<StudioExportState> CreateExportAsync(string channelId, string videoId, string revision, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(revision)) throw new ArgumentException("A saved project revision is required to export.", nameof(revision));
            var body = WriteJson(w =>
            {
                w.WriteStartObject();
                w.WriteString("revision", revision);
                w.WriteEndObject();
            });
            return SendAsync(HttpMethod.Post, ProjectPath(videoId) + "/exports", channelId, body, StudioExportState.Read, null, cancellationToken);
        }

        public Task<StudioExportState> GetExportAsync(string channelId, string videoId, string exportId, CancellationToken cancellationToken = default) =>
            SendAsync(HttpMethod.Get, ProjectPath(videoId) + "/exports/" + Seg(exportId), channelId, null, StudioExportState.Read, null, cancellationToken);

        public Task DownloadExportAsync(string channelId, string videoId, string exportId, Stream destination, CancellationToken cancellationToken = default) =>
            _http.DownloadAsync(ProjectPath(videoId) + "/exports/" + Seg(exportId) + "/download", destination, channelId, null, cancellationToken);

        public Task<StudioPublication> PublishExportAsync(string channelId, string videoId, string exportId, StudioPublishMode mode, CancellationToken cancellationToken = default)
        {
            var body = WriteJson(w =>
            {
                w.WriteStartObject();
                w.WriteString("mode", StudioProjectsRules.WireMode(mode));
                w.WriteEndObject();
            });
            return SendAsync(HttpMethod.Post, ProjectPath(videoId) + "/exports/" + Seg(exportId) + "/publish", channelId, body, StudioPublication.Read, null, cancellationToken);
        }

        public Task<StudioPublication> GetPublicationAsync(string channelId, string videoId, string exportId, StudioPublishMode mode, CancellationToken cancellationToken = default) =>
            SendAsync(
                HttpMethod.Get,
                ProjectPath(videoId) + "/exports/" + Seg(exportId) + "/publish",
                channelId,
                null,
                StudioPublication.Read,
                new Dictionary<string, string> { ["mode"] = StudioProjectsRules.WireMode(mode) },
                cancellationToken);

        public async Task DismissCaptionTimingReviewAsync(string channelId, string videoId, CancellationToken cancellationToken = default)
        {
            using var doc = await _http.SendJsonAsync(HttpMethod.Delete, ProjectPath(videoId) + "/caption-timing-review", channelId, null, null, cancellationToken).ConfigureAwait(false);
            CheckedData(doc.RootElement);
        }

        private static string WriteJson(Action<Utf8JsonWriter> write)
        {
            using var ms = new MemoryStream();
            using (var writer = new Utf8JsonWriter(ms))
            {
                write(writer);
            }

            return Encoding.UTF8.GetString(ms.ToArray());
        }
    }
}
