using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.CoreBridge.Temporary;

namespace AlUmmahNow.CoreBridge
{
    /// <summary>Outcome of checking the signed-in account's Videos profile (<c>GET /api/profile</c>).</summary>
    public enum VideosProfileStatus
    {
        /// <summary>200 OK: the signed-in user has a Videos profile.</summary>
        Exists,

        /// <summary>404 Not Found: the signed-in user has no Videos profile yet.</summary>
        Missing,

        /// <summary>403 Forbidden (e.g. <c>videos_banned</c> or <c>videos_account_pending_deletion</c>): never show the create prompt.</summary>
        Forbidden,

        /// <summary>Unauthenticated, 401, 429, 5xx or offline/transient error: fail-safe, never show the create prompt.</summary>
        Unavailable,
    }

    /// <summary>The status of <c>GET /api/profile</c> and the profile's resolved display name when present.</summary>
    public sealed class VideosProfileCheckResult
    {
        public VideosProfileCheckResult(VideosProfileStatus status, string? resolvedName = null)
        {
            Status = status;
            ResolvedName = resolvedName;
        }

        public VideosProfileStatus Status { get; }
        public string? ResolvedName { get; }
    }

    /// <summary>
    /// Checks and creates the signed-in user's Videos profile on api-videos:
    /// <c>GET /api/profile</c> (behind auth, ban and pending-deletion checks) and <c>POST /api/profiles</c>.
    /// </summary>
    public interface IVideosProfileApi
    {
        Task<VideosProfileCheckResult> CheckCurrentAsync(string? language = null, CancellationToken cancellationToken = default);

        /// <summary>Creates the user's Videos profile via <c>POST /api/profiles</c> with <c>{ displayName, timezone }</c>.</summary>
        /// <returns>The created profile's resolved display name.</returns>
        Task<string> CreateAsync(string displayName, string? timezone, string? language = null, CancellationToken cancellationToken = default);
    }

    /// <summary>No-op stand-in for canned demo and CI screenshot launches where no remote profile API is used.</summary>
    public sealed class AlwaysExistsVideosProfileApi : IVideosProfileApi
    {
        public static readonly AlwaysExistsVideosProfileApi Instance = new AlwaysExistsVideosProfileApi();

        private AlwaysExistsVideosProfileApi() { }

        public Task<VideosProfileCheckResult> CheckCurrentAsync(string? language = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new VideosProfileCheckResult(VideosProfileStatus.Exists));

        public Task<string> CreateAsync(string displayName, string? timezone, string? language = null, CancellationToken cancellationToken = default) =>
            Task.FromResult((displayName ?? "").Trim());
    }

    /// <summary>Validation, pre-fill, timezone and payload rules for creating a Videos profile.</summary>
    public static class VideosProfile
    {
        /// <summary>api-videos current-user profile route (<c>ProfileCurrentFetch</c>, guarded by auth, ban and pending-deletion middleware).</summary>
        public const string CurrentRoute = ProfileClient.Route;

        /// <summary>api-videos profile creation route (<c>ProfileCreate</c>).</summary>
        public const string CreateRoute = "/api/profiles";

        public const int MaxDisplayNameLength = 120;

        /// <summary>
        /// Pre-fills the display name from Auth when available and not an email address or @handle.
        /// </summary>
        public static string PrefillDisplayName(string? authDisplayName, string? email)
        {
            var trimmed = (authDisplayName ?? "").Trim();
            if (trimmed.Length == 0) return "";
            if (trimmed.IndexOf('@') >= 0) return "";
            var trimmedEmail = (email ?? "").Trim();
            if (trimmedEmail.Length > 0 && string.Equals(trimmed, trimmedEmail, StringComparison.OrdinalIgnoreCase)) return "";
            if (trimmed.Length > MaxDisplayNameLength) trimmed = trimmed.Substring(0, MaxDisplayNameLength).Trim();
            return trimmed;
        }

        /// <summary>Returns the trimmed display name when non-empty and within <see cref="MaxDisplayNameLength"/>, else null.</summary>
        public static string? ValidateDisplayName(string? displayName)
        {
            var trimmed = (displayName ?? "").Trim();
            return trimmed.Length > 0 && trimmed.Length <= MaxDisplayNameLength ? trimmed : null;
        }

        /// <summary>The local IANA timezone identifier (e.g. <c>America/New_York</c>, <c>Asia/Riyadh</c>) when available, else null.</summary>
        public static string? LocalIanaTimezone(TimeZoneInfo? zone = null)
        {
            try
            {
                var tz = zone ?? TimeZoneInfo.Local;
                var id = tz.Id;
                if (string.IsNullOrWhiteSpace(id)) return null;
#if NET6_0_OR_GREATER
                if (tz.HasIanaId) return id;
                if (TimeZoneInfo.TryConvertWindowsIdToIanaId(id, out var iana) && !string.IsNullOrWhiteSpace(iana))
                {
                    return iana;
                }
#endif
                if (id == "UTC" || (id.IndexOf('/') > 0 && id.IndexOf(' ') < 0)) return id;
                return MapCommonWindowsTimezone(id);
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>Builds <c>{"displayName":"...","timezone":"..."}</c> (omitting <c>timezone</c> when unavailable).</summary>
        public static string BuildCreateBodyJson(string displayName, string? timezone)
        {
            var valid = ValidateDisplayName(displayName) ?? throw new ArgumentException("Display name is required.", nameof(displayName));
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream))
            {
                writer.WriteStartObject();
                writer.WriteString("displayName", valid);
                var cleanZone = (timezone ?? "").Trim();
                if (cleanZone.Length > 0) writer.WriteString("timezone", cleanZone);
                writer.WriteEndObject();
            }

            return Encoding.UTF8.GetString(stream.ToArray());
        }

        private static string? MapCommonWindowsTimezone(string windowsId) => windowsId switch
        {
            "Dateline Standard Time" => "Etc/GMT+12",
            "Hawaiian Standard Time" => "Pacific/Honolulu",
            "Alaskan Standard Time" => "America/Anchorage",
            "Pacific Standard Time" => "America/Los_Angeles",
            "US Mountain Standard Time" => "America/Phoenix",
            "Mountain Standard Time" => "America/Denver",
            "Central Standard Time" => "America/Chicago",
            "Eastern Standard Time" => "America/New_York",
            "Atlantic Standard Time" => "America/Halifax",
            "GMT Standard Time" => "Europe/London",
            "W. Europe Standard Time" => "Europe/Berlin",
            "Romance Standard Time" => "Europe/Paris",
            "Central European Standard Time" => "Europe/Warsaw",
            "Turkey Standard Time" => "Europe/Istanbul",
            "Egypt Standard Time" => "Africa/Cairo",
            "Jordan Standard Time" => "Asia/Amman",
            "Middle East Standard Time" => "Asia/Beirut",
            "Syria Standard Time" => "Asia/Damascus",
            "Arabic Standard Time" => "Asia/Baghdad",
            "Arab Standard Time" => "Asia/Riyadh",
            "Arabian Standard Time" => "Asia/Dubai",
            "Pakistan Standard Time" => "Asia/Karachi",
            "India Standard Time" => "Asia/Kolkata",
            "Bangladesh Standard Time" => "Asia/Dhaka",
            "SE Asia Standard Time" => "Asia/Jakarta",
            "Singapore Standard Time" => "Asia/Singapore",
            "China Standard Time" => "Asia/Shanghai",
            "Tokyo Standard Time" => "Asia/Tokyo",
            "AUS Eastern Standard Time" => "Australia/Sydney",
            _ => null,
        };
    }

    /// <summary>
    /// <see cref="IVideosProfileApi"/> over <see cref="HttpClient"/> and <see cref="IAuthSession"/> (used by Desktop Viewer).
    /// Never sends a <c>channelId</c> header because profiles belong to the signed-in person.
    /// </summary>
    public sealed class HttpVideosProfileClient : IVideosProfileApi
    {
        private readonly HttpClient _http;
        private readonly Uri _baseUri;
        private readonly IAuthSession _auth;

        public HttpVideosProfileClient(HttpClient http, Uri baseUri, IAuthSession auth)
        {
            _http = http ?? throw new ArgumentNullException(nameof(http));
            _baseUri = baseUri ?? throw new ArgumentNullException(nameof(baseUri));
            _auth = auth ?? throw new ArgumentNullException(nameof(auth));
        }

        public async Task<VideosProfileCheckResult> CheckCurrentAsync(string? language = null, CancellationToken cancellationToken = default)
        {
            if (_auth.Account == null) return new VideosProfileCheckResult(VideosProfileStatus.Unavailable);
            string token;
            try
            {
                token = await _auth.GetAccessTokenAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is AuthRequiredException || ex is CatalogException)
            {
                return new VideosProfileCheckResult(VideosProfileStatus.Unavailable);
            }

            if (string.IsNullOrWhiteSpace(token)) return new VideosProfileCheckResult(VideosProfileStatus.Unavailable);
            var path = VideosProfile.CurrentRoute + (string.IsNullOrEmpty(language) ? "" : "?lang=" + Uri.EscapeDataString(language!));
            using var req = new HttpRequestMessage(HttpMethod.Get, SharedHttpHelper.ResolveSameOrigin(_baseUri, path));
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            try
            {
                using var resp = await _http.SendAsync(req, cancellationToken).ConfigureAwait(false);
                var status = (int)resp.StatusCode;
                var raw = resp.Content == null ? "" : await SharedHttpHelper.ReadTextAsync(resp.Content).ConfigureAwait(false);
                if (status >= 200 && status < 300)
                {
                    return new VideosProfileCheckResult(VideosProfileStatus.Exists, AccountName.FromProfileJson(raw));
                }

                if (resp.StatusCode == HttpStatusCode.NotFound)
                {
                    if (StudioApiException.CodeFromBody(raw) == "feature_off")
                    {
                        return new VideosProfileCheckResult(VideosProfileStatus.Unavailable);
                    }

                    return new VideosProfileCheckResult(VideosProfileStatus.Missing);
                }

                if (resp.StatusCode == HttpStatusCode.Forbidden)
                {
                    return new VideosProfileCheckResult(VideosProfileStatus.Forbidden);
                }

                return new VideosProfileCheckResult(VideosProfileStatus.Unavailable);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException || ex is OperationCanceledException || ex is CatalogException)
            {
                return new VideosProfileCheckResult(VideosProfileStatus.Unavailable);
            }
        }

        public async Task<string> CreateAsync(string displayName, string? timezone, string? language = null, CancellationToken cancellationToken = default)
        {
            var valid = VideosProfile.ValidateDisplayName(displayName) ?? throw new ArgumentException("Display name is required.", nameof(displayName));
            if (_auth.Account == null) throw new AuthRequiredException("Not signed in");
            var token = await _auth.GetAccessTokenAsync(cancellationToken).ConfigureAwait(false);
            var body = VideosProfile.BuildCreateBodyJson(valid, timezone);
            var path = VideosProfile.CreateRoute + (string.IsNullOrEmpty(language) ? "" : "?lang=" + Uri.EscapeDataString(language!));
            using var req = new HttpRequestMessage(HttpMethod.Post, SharedHttpHelper.ResolveSameOrigin(_baseUri, path));
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            req.Content = new StringContent(body, Encoding.UTF8, "application/json");
            HttpResponseMessage resp;
            try
            {
                resp = await _http.SendAsync(req, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException ex)
            {
                throw StudioApiException.Network("POST /api/profiles timed out", ex);
            }
            catch (HttpRequestException ex)
            {
                throw StudioApiException.Network("POST /api/profiles: network unavailable", ex);
            }

            using (resp)
            {
                var status = (int)resp.StatusCode;
                var raw = resp.Content == null ? "" : await SharedHttpHelper.ReadTextAsync(resp.Content).ConfigureAwait(false);
                if (status >= 200 && status < 300)
                {
                    return AccountName.FromProfileJson(raw) ?? valid;
                }

                if (status == 401) throw new AuthRequiredException("Unauthorized");
                throw StudioApiException.FromServer("POST /api/profiles failed: HTTP " + status, status, StudioApiException.CodeFromBody(raw));
            }
        }
    }
}
