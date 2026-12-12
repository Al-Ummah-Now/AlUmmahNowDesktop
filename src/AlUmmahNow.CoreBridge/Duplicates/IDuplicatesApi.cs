using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.CoreBridge.Duplicates
{
    /// <summary>
    /// Duplicate video and playlist management client matching the AUN-DUPLICATES contract (/api/v1/duplicates/*).
    /// Backed directly by AlUmmahNowCore #95 (<c>CoreDuplicatesApi</c>) in production and <c>DemoDuplicatesApi</c> in demo scenes.
    /// </summary>
    public interface IDuplicatesApi
    {
        Task<DuplicateGroupsPage> ListGroupsAsync(string? channelId = null, DuplicateConfidence? confidence = null, string? cursor = null, int limit = 25, CancellationToken cancellationToken = default);
        Task<DuplicateGroup> GetGroupAsync(string groupId, CancellationToken cancellationToken = default);
        Task<DuplicateGroup> KeepAsync(string groupId, string revision, string? keeperId, string idempotencyKey, CancellationToken cancellationToken = default);
        Task DismissAsync(string groupId, string revision, string idempotencyKey, CancellationToken cancellationToken = default);
        Task<DuplicateJob> RemoveGroupAsync(string groupId, string revision, string keeperId, IReadOnlyList<string> removeIds, string idempotencyKey, CancellationToken cancellationToken = default);
        Task<DuplicateBulkPreview> PreviewBulkRemoveAsync(string? channelId, string idempotencyKey, CancellationToken cancellationToken = default);
        Task<DuplicateJob> StartBulkRemoveAsync(string previewId, string idempotencyKey, CancellationToken cancellationToken = default);
        Task<DuplicateJob> StartScanAsync(string? channelId, string idempotencyKey, CancellationToken cancellationToken = default);
        Task<DuplicateJob> GetJobAsync(string jobId, CancellationToken cancellationToken = default);
        Task<DuplicateTrashPage> ListTrashAsync(string? channelId = null, string? cursor = null, int limit = 25, CancellationToken cancellationToken = default);
        Task<DuplicateJob> RestoreTrashAsync(string videoId, string idempotencyKey, CancellationToken cancellationToken = default);
        Task<DuplicatePlaylistEntriesPage> ListPlaylistEntriesAsync(DuplicatePlaylistCollectionType collectionType, string collectionId, string? cursor = null, int limit = 25, CancellationToken cancellationToken = default);
        Task<DuplicateJob> RemovePlaylistEntriesAsync(DuplicatePlaylistCollectionType collectionType, string collectionId, string revision, IReadOnlyList<DuplicatePlaylistRemoveGroup> groups, string idempotencyKey, CancellationToken cancellationToken = default);
    }

    /// <summary>Implemented by Core #95's native duplicates client so polling runs through Core's shared poller.</summary>
    public interface ICoreDuplicateJobPoller
    {
        Task<DuplicateJob> PollJobAsync(DuplicateJob initial, CancellationToken cancellationToken = default);
    }

    /// <summary>Implemented by Core #95's native duplicates client to mint idempotency keys via Core.</summary>
    public interface ICoreDuplicateActionKeySource
    {
        string NewActionKey();
    }

    public static class DuplicateActionKeys
    {
        public static string NewKey(IDuplicatesApi? api) =>
            api is ICoreDuplicateActionKeySource src ? src.NewActionKey() : Guid.NewGuid().ToString("D");
    }

    /// <summary>Signed-in viewer personal library collections (Watch later + personal playlists) and viewer features.</summary>
    public interface IViewerLibraryApi
    {
        Task<UserFeatures> GetFeaturesAsync(CancellationToken cancellationToken = default);
        Task<IReadOnlyList<ViewerLibraryCollection>> ListCollectionsAsync(CancellationToken cancellationToken = default);
    }

    /// <summary>
    /// Shared exponential-backoff poller for duplicate jobs: delegates to Core #95's shared poller when backed by
    /// <see cref="ICoreDuplicateJobPoller"/>, and uses the matching 2s-to-30s jittered schedule in tests and demo mode.
    /// </summary>
    public static class DuplicateJobPoller
    {
        public static readonly TimeSpan InitialDelay = TimeSpan.FromSeconds(2);
        public static readonly TimeSpan MaxDelay = TimeSpan.FromSeconds(30);

        public static TimeSpan NextDelay(int attempt, double jitterUnit)
        {
            var clamped = Math.Max(0, Math.Min(1, jitterUnit));
            var baseSeconds = Math.Min(MaxDelay.TotalSeconds, InitialDelay.TotalSeconds * Math.Pow(2, Math.Max(0, attempt)));
            // +/- 20% jitter, still capped at MaxDelay.
            var jittered = baseSeconds * (0.8 + 0.4 * clamped);
            return TimeSpan.FromSeconds(Math.Min(MaxDelay.TotalSeconds, Math.Max(InitialDelay.TotalSeconds * 0.8, jittered)));
        }

        public static async Task<DuplicateJob> PollUntilTerminalAsync(
            IDuplicatesApi api,
            DuplicateJob initial,
            Action<DuplicateJob>? onUpdate,
            Func<TimeSpan, CancellationToken, Task>? delay = null,
            Func<double>? jitter = null,
            CancellationToken cancellationToken = default)
        {
            var current = initial ?? throw new ArgumentNullException(nameof(initial));
            if (current.IsTerminal) return current;

            if (delay == null && api is ICoreDuplicateJobPoller corePoller)
            {
                current = await corePoller.PollJobAsync(current, cancellationToken).ConfigureAwait(false);
                onUpdate?.Invoke(current);
                return current;
            }

            var wait = delay ?? ((d, ct) => Task.Delay(d, ct));
            var rng = new Random();
            var nextJitter = jitter ?? (() => rng.NextDouble());

            for (var step = 0; !current.IsTerminal && !cancellationToken.IsCancellationRequested; step++)
            {
                await wait(NextDelay(step, nextJitter()), cancellationToken).ConfigureAwait(false);
                current = await api.GetJobAsync(current.Id, cancellationToken).ConfigureAwait(false);
                onUpdate?.Invoke(current);
            }

            return current;
        }
    }

    /// <summary>
    /// <see cref="IDuplicatesApi"/> over <see cref="IApiTransport"/> (which runs on <c>AlUmmahNow.Core.ApiClient</c>).
    /// Never sets the <c>channelId</c> HTTP header (contract: duplicate routes omit it) and always sends <c>X-App-Locale</c>
    /// and <c>Idempotency-Key</c> on every POST.
    /// </summary>
    public sealed class DuplicatesTransportClient : IDuplicatesApi
    {
        public const int MaxRemovalsPerAction = 100;
        public const int MaxPlaylistGroupsPerAction = 100;

        private readonly IApiTransport _transport;
        private readonly Func<string> _locale;

        public DuplicatesTransportClient(IApiTransport transport, Func<string>? locale = null)
        {
            _transport = transport ?? throw new ArgumentNullException(nameof(transport));
            _locale = locale ?? (() => "en");
        }

        public Task<DuplicateGroupsPage> ListGroupsAsync(string? channelId = null, DuplicateConfidence? confidence = null, string? cursor = null, int limit = 25, CancellationToken cancellationToken = default)
        {
            var req = Req("GET", "/api/v1/duplicates/groups");
            if (!string.IsNullOrEmpty(channelId)) req.Query["channelId"] = channelId!;
            if (confidence.HasValue) req.Query["confidence"] = DuplicateWire.Wire(confidence.Value);
            if (!string.IsNullOrEmpty(cursor)) req.Query["cursor"] = cursor!;
            req.Query["limit"] = ClampLimit(limit);
            return SendAsync(req, d => DuplicateGroupsPage.Read(J.Data(d)), cancellationToken);
        }

        public Task<DuplicateGroup> GetGroupAsync(string groupId, CancellationToken cancellationToken = default)
        {
            var req = Req("GET", "/api/v1/duplicates/groups/{groupId}");
            req.PathParams["groupId"] = groupId;
            return SendAsync(req, d => DuplicateGroup.Read(J.Data(d)), cancellationToken);
        }

        public Task<DuplicateGroup> KeepAsync(string groupId, string revision, string? keeperId, string idempotencyKey, CancellationToken cancellationToken = default)
        {
            var req = Post("/api/v1/duplicates/groups/{groupId}/keep", idempotencyKey);
            req.PathParams["groupId"] = groupId;
            req.BodyJson = WriteJson(w =>
            {
                w.WriteStartObject();
                w.WriteString("revision", revision);
                if (keeperId == null) w.WriteNull("keeperId");
                else w.WriteString("keeperId", keeperId);
                w.WriteEndObject();
            });
            return SendAsync(req, d => DuplicateGroup.Read(J.Data(d)), cancellationToken);
        }

        public async Task DismissAsync(string groupId, string revision, string idempotencyKey, CancellationToken cancellationToken = default)
        {
            var req = Post("/api/v1/duplicates/groups/{groupId}/dismiss", idempotencyKey);
            req.PathParams["groupId"] = groupId;
            req.BodyJson = WriteJson(w =>
            {
                w.WriteStartObject();
                w.WriteString("revision", revision);
                w.WriteEndObject();
            });
            await SendAsync(req, _ => true, cancellationToken).ConfigureAwait(false);
        }

        public Task<DuplicateJob> RemoveGroupAsync(string groupId, string revision, string keeperId, IReadOnlyList<string> removeIds, string idempotencyKey, CancellationToken cancellationToken = default)
        {
            var req = Post("/api/v1/duplicates/groups/{groupId}/remove", idempotencyKey);
            req.PathParams["groupId"] = groupId;
            req.BodyJson = WriteJson(w =>
            {
                w.WriteStartObject();
                w.WriteString("revision", revision);
                w.WriteString("keeperId", keeperId);
                w.WriteStartArray("removeIds");
                foreach (var id in removeIds) w.WriteStringValue(id);
                w.WriteEndArray();
                w.WriteEndObject();
            });
            return SendAsync(req, d => DuplicateJob.Read(J.Data(d)), cancellationToken);
        }

        public Task<DuplicateBulkPreview> PreviewBulkRemoveAsync(string? channelId, string idempotencyKey, CancellationToken cancellationToken = default)
        {
            var req = Post("/api/v1/duplicates/bulk/preview", idempotencyKey);
            req.BodyJson = WriteJson(w =>
            {
                w.WriteStartObject();
                if (!string.IsNullOrEmpty(channelId)) w.WriteString("channelId", channelId);
                w.WriteEndObject();
            });
            return SendAsync(req, d => DuplicateBulkPreview.Read(J.Data(d)), cancellationToken);
        }

        public Task<DuplicateJob> StartBulkRemoveAsync(string previewId, string idempotencyKey, CancellationToken cancellationToken = default)
        {
            var req = Post("/api/v1/duplicates/bulk/remove", idempotencyKey);
            req.BodyJson = WriteJson(w =>
            {
                w.WriteStartObject();
                w.WriteString("previewId", previewId);
                w.WriteEndObject();
            });
            return SendAsync(req, d => DuplicateJob.Read(J.Data(d)), cancellationToken);
        }

        public Task<DuplicateJob> StartScanAsync(string? channelId, string idempotencyKey, CancellationToken cancellationToken = default)
        {
            var req = Post("/api/v1/duplicates/scans", idempotencyKey);
            req.BodyJson = WriteJson(w =>
            {
                w.WriteStartObject();
                if (!string.IsNullOrEmpty(channelId)) w.WriteString("channelId", channelId);
                w.WriteEndObject();
            });
            return SendAsync(req, d => DuplicateJob.Read(J.Data(d)), cancellationToken);
        }

        public Task<DuplicateJob> GetJobAsync(string jobId, CancellationToken cancellationToken = default)
        {
            var req = Req("GET", "/api/v1/duplicates/jobs/{jobId}");
            req.PathParams["jobId"] = jobId;
            return SendAsync(req, d => DuplicateJob.Read(J.Data(d)), cancellationToken);
        }

        public Task<DuplicateTrashPage> ListTrashAsync(string? channelId = null, string? cursor = null, int limit = 25, CancellationToken cancellationToken = default)
        {
            var req = Req("GET", "/api/v1/duplicates/trash");
            if (!string.IsNullOrEmpty(channelId)) req.Query["channelId"] = channelId!;
            if (!string.IsNullOrEmpty(cursor)) req.Query["cursor"] = cursor!;
            req.Query["limit"] = ClampLimit(limit);
            return SendAsync(req, d => DuplicateTrashPage.Read(J.Data(d)), cancellationToken);
        }

        public Task<DuplicateJob> RestoreTrashAsync(string videoId, string idempotencyKey, CancellationToken cancellationToken = default)
        {
            var req = Post("/api/v1/duplicates/trash/{videoId}/restore", idempotencyKey);
            req.PathParams["videoId"] = videoId;
            req.BodyJson = "{}";
            return SendAsync(req, d => DuplicateJob.Read(J.Data(d)), cancellationToken);
        }

        public Task<DuplicatePlaylistEntriesPage> ListPlaylistEntriesAsync(DuplicatePlaylistCollectionType collectionType, string collectionId, string? cursor = null, int limit = 25, CancellationToken cancellationToken = default)
        {
            var req = Req("GET", "/api/v1/duplicates/playlists/{collectionType}/{collectionId}/entries");
            req.PathParams["collectionType"] = DuplicateWire.Wire(collectionType);
            req.PathParams["collectionId"] = collectionType == DuplicatePlaylistCollectionType.WatchLater ? "me" : collectionId;
            if (!string.IsNullOrEmpty(cursor)) req.Query["cursor"] = cursor!;
            req.Query["limit"] = ClampLimit(limit);
            return SendAsync(req, d => DuplicatePlaylistEntriesPage.Read(J.Data(d)), cancellationToken);
        }

        public Task<DuplicateJob> RemovePlaylistEntriesAsync(DuplicatePlaylistCollectionType collectionType, string collectionId, string revision, IReadOnlyList<DuplicatePlaylistRemoveGroup> groups, string idempotencyKey, CancellationToken cancellationToken = default)
        {
            var req = Post("/api/v1/duplicates/playlists/{collectionType}/{collectionId}/remove", idempotencyKey);
            req.PathParams["collectionType"] = DuplicateWire.Wire(collectionType);
            req.PathParams["collectionId"] = collectionType == DuplicatePlaylistCollectionType.WatchLater ? "me" : collectionId;
            req.BodyJson = WriteJson(w =>
            {
                w.WriteStartObject();
                w.WriteString("revision", revision);
                w.WriteStartArray("groups");
                foreach (var g in groups)
                {
                    w.WriteStartObject();
                    w.WriteString("videoId", g.VideoId);
                    w.WriteString("keeperEntryId", g.KeeperEntryId);
                    w.WriteStartArray("removeEntryIds");
                    foreach (var id in g.RemoveEntryIds) w.WriteStringValue(id);
                    w.WriteEndArray();
                    w.WriteEndObject();
                }

                w.WriteEndArray();
                w.WriteEndObject();
            });
            return SendAsync(req, d => DuplicateJob.Read(J.Data(d)), cancellationToken);
        }

        private ApiRequest Req(string method, string path)
        {
            var r = ApiRequest.Path(method, path);
            var lang = string.Equals(_locale(), "ar", StringComparison.OrdinalIgnoreCase) ? "ar" : "en";
            r.Headers["X-App-Locale"] = lang;
            return r;
        }

        private ApiRequest Post(string path, string idempotencyKey)
        {
            if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 128)
                throw new ArgumentException("Idempotency-Key must be 1-128 characters.", nameof(idempotencyKey));
            var r = Req("POST", path);
            r.IdempotencyKey = idempotencyKey;
            r.Headers["Idempotency-Key"] = idempotencyKey;
            return r;
        }

        private async Task<T> SendAsync<T>(ApiRequest req, Func<JsonElement, T> read, CancellationToken ct)
        {
            try
            {
                var body = await _transport.SendAsync(req, ct).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
                return read(doc.RootElement);
            }
            catch (StudioApiException ex)
            {
                throw DuplicateApiException.FromStudioError(ex);
            }
            catch (RateLimitedException ex)
            {
                throw DuplicateApiException.FromRateLimit(ex);
            }
        }

        private static string ClampLimit(int limit) =>
            Math.Max(1, Math.Min(100, limit)).ToString(CultureInfo.InvariantCulture);

        private static string WriteJson(Action<Utf8JsonWriter> write)
        {
            using var ms = new MemoryStream();
            using (var w = new Utf8JsonWriter(ms)) write(w);
            return Encoding.UTF8.GetString(ms.ToArray());
        }
    }
}
