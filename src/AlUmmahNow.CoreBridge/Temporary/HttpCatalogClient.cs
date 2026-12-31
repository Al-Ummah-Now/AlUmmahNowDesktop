using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AlUmmahNow.CoreBridge.Temporary
{
    /// <summary>
    /// TEMPORARY stand-in for aun-api: reads the public REST API directly.
    /// Replace with the uniffi-bindgen-cs binding when AlUmmahNowCore is released.
    /// </summary>
    public sealed class HttpCatalogClient : ICatalogClient
    {
        private readonly HttpClient _http;
        private readonly Uri _baseUri;
        private readonly Func<CancellationToken, Task<string?>>? _accessToken;

        public HttpCatalogClient(HttpClient http, Uri baseUri, Func<CancellationToken, Task<string?>>? accessToken = null)
        {
            _http = http;
            _baseUri = baseUri;
            _accessToken = accessToken;
        }

        public async Task<VideoPage> ListVideosAsync(VideoQuery query, CancellationToken cancellationToken = default)
        {
            var url = "/api/videos?limit=" + query.Limit.ToString(CultureInfo.InvariantCulture)
                + "&sort=" + query.Sort.ToString().ToLowerInvariant();
            if (!string.IsNullOrEmpty(query.Category)) url += "&category=" + Uri.EscapeDataString(query.Category);
            if (!string.IsNullOrEmpty(query.Format)) url += "&format=" + Uri.EscapeDataString(query.Format);
            if (!string.IsNullOrEmpty(query.Cursor)) url += "&cursor=" + Uri.EscapeDataString(query.Cursor);

            using var doc = await GetJsonAsync(new Uri(_baseUri, url).ToString(), cancellationToken).ConfigureAwait(false);
            var items = new List<Video>();
            if (doc.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
            {
                foreach (var element in data.EnumerateArray()) items.Add(ParseVideo(element));
            }

            return new VideoPage(items, Str(doc.RootElement, "cursor"));
        }

        /// <summary>
        /// An admin can hide the video categories from viewers (AlUmmahNow #3063). A server from before that does not say
        /// so: they are shown.
        /// </summary>
        public async Task<bool> AreCategoriesHiddenAsync(CancellationToken cancellationToken = default)
        {
            using var doc = await GetJsonAsync(new Uri(_baseUri, "/api/categories").ToString(), cancellationToken).ConfigureAwait(false);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Object
                || !result.TryGetProperty("categories", out var list) || list.ValueKind != JsonValueKind.Array)
                throw new CatalogException("Not a list of categories");
            return result.TryGetProperty("hidden", out var hidden) && hidden.ValueKind == JsonValueKind.True;
        }

        public async Task<Video> GetVideoAsync(string id, CancellationToken cancellationToken = default)
        {
            var url = SharedHttpHelper.ResolveSameOrigin(_baseUri, "/api/videos/" + SharedHttpHelper.SafePathSegment(id, nameof(id))).ToString();
            using var doc = await GetVideoJsonAsync(new Uri(url).PathAndQuery, cancellationToken).ConfigureAwait(false);
            var root = doc.RootElement;
            if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object) root = data;
            return ParseVideo(root);
        }

        public async Task<IReadOnlyList<SubtitleTrack>> GetSubtitleTracksAsync(string videoId, CancellationToken cancellationToken = default)
        {
            var url = SharedHttpHelper.ResolveSameOrigin(_baseUri, "/api/videos/" + SharedHttpHelper.SafePathSegment(videoId, nameof(videoId)) + "/subtitles").ToString();
            using var doc = await GetVideoJsonAsync(new Uri(url).PathAndQuery, cancellationToken).ConfigureAwait(false);
            var result = new List<SubtitleTrack>();
            if (doc.RootElement.TryGetProperty("data", out var data)
                && data.ValueKind == JsonValueKind.Object
                && data.TryGetProperty("tracks", out var tracks)
                && tracks.ValueKind == JsonValueKind.Array)
            {
                foreach (var t in tracks.EnumerateArray())
                {
                    if (Str(t, "status") != "ready" || Str(t, "url") is not { } trackUrl) continue;
                    var language = Str(t, "language") ?? "";
                    var isDefault = t.TryGetProperty("isDefault", out var d) && d.ValueKind == JsonValueKind.True;
                    result.Add(new SubtitleTrack(language, Str(t, "label") ?? language, trackUrl, isDefault));
                }
            }

            return result;
        }

        public async Task<string> GetTextAsync(string url, CancellationToken cancellationToken = default)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var parsed)
                || (parsed.Scheme != Uri.UriSchemeHttps && !(parsed.Scheme == Uri.UriSchemeHttp && parsed.IsLoopback)))
            {
                throw new CatalogException("Refusing insecure URL");
            }

            try
            {
                using var response = await _http.GetAsync(parsed, cancellationToken).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    throw new CatalogException("HTTP " + (int)response.StatusCode + " for " + parsed.AbsolutePath, isNotFound: response.StatusCode == System.Net.HttpStatusCode.NotFound);
                }

                return await SharedHttpHelper.ReadTextAsync(response.Content).ConfigureAwait(false);
            }
            catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
            {
                throw new CatalogException("Request timed out", ex);
            }
            catch (HttpRequestException ex)
            {
                throw new CatalogException("Network error", ex);
            }
        }

        private async Task<JsonDocument> GetVideoJsonAsync(string path, CancellationToken token)
        {
            var access = _accessToken == null ? null : await _accessToken(token).ConfigureAwait(false);
            return await SharedHttpHelper.SendJsonAsync(_http, _baseUri, HttpMethod.Get, path, null, access, token).ConfigureAwait(false);
        }

        private async Task<JsonDocument> GetJsonAsync(string url, CancellationToken cancellationToken) =>
            SharedHttpHelper.ParseJson(await GetTextAsync(url, cancellationToken).ConfigureAwait(false));

        /// <summary>For an answer without <c>isShort</c>: the format, or the length and the measures where they are stored.</summary>
        private static bool IsShort(string? format, double? seconds, double? width, double? height) => format switch
        {
            "short" => true,
            "video" => false,
            _ => seconds is > 0 and <= 180 && width > 0 && height >= width,
        };

        internal static Video ParseVideo(JsonElement e)
        {
            var isPublic = e.TryGetProperty("isPublic", out var p) && p.ValueKind == JsonValueKind.True;
            var isLive = e.TryGetProperty("isLive", out var l) && l.ValueKind == JsonValueKind.True;
            var width = Num(e, "width");
            var height = Num(e, "height");
            var shortFlag = e.TryGetProperty("isShort", out var shortValue) && shortValue.ValueKind == JsonValueKind.True;
            var featured = e.TryGetProperty("isFeatured", out var featuredValue) && featuredValue.ValueKind == JsonValueKind.True;
            return new Video
            {
                Id = Str(e, "id") ?? "",
                Title = Localized(e, "title", "titleLocalized"),
                Description = Localized(e, "description", "descriptionLocalized"),
                ChannelName = ChannelNameOf(e),
                ChannelId = Str(e, "channelId"),
                OwnerId = Str(e, "userId"),
                ChannelAvatarUrl = Str(e, "channelAvatarUrl"),
                Collaborators = CollaboratorJson.Parse(e),
                MadeForKids = CollaboratorJson.Flag(e, "madeForKids"),
                ThumbnailUrl = Str(e, "thumbnailUrl"),
                PlayUrl = Str(e, "playUrl"),
                DurationSeconds = Num(e, "duration"),
                Views = (long)(Num(e, "views") ?? 0),
                LikesCount = (long?)Num(e, "likesCount"),
                CommentsCount = (long?)Num(e, "commentsCount"),
                SharesCount = (long?)Num(e, "sharesCount"),
                PublishedAt = Date(e, "publishedAt") ?? Date(e, "uploadedAt") ?? Date(e, "dateCreated") ?? Date(e, "createdAt"),
                Category = Str(e, "category"),
                IsLive = isLive,
                IsFeatured = featured,
                IsUpright = shortFlag || width > 0 && height > 0 && height > width,
                IsShort = shortFlag || !isLive && IsShort(Str(e, "format"), Num(e, "duration"), width, height),
                IsPublic = isPublic,
                UploadStatus = Str(e, "uploadStatus") ?? "",
                Chapters = ParseChapters(e),
                CaptionSources = e.TryGetProperty("captionSources", out var sources) && sources.ValueKind == JsonValueKind.Array
                    ? sources.EnumerateArray().Where(s => s.ValueKind == JsonValueKind.String).Select(s => s.GetString()!).ToArray() : Array.Empty<string>(),
            };
        }

        /// <summary>
        /// The channel's names on anything that carries them, by the website's rule (lib/channel-name.ts): the language's own
        /// name, else the default one, else any other language's.
        /// </summary>
        internal static LocalizedText ChannelNameOf(JsonElement e, string plain = "channelName", string localized = "channelNameLocalized")
        {
            var fallback = Str(e, plain)?.Trim() ?? "";
            var names = new Dictionary<string, string>();
            if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty(localized, out var map) && map.ValueKind == JsonValueKind.Object)
            {
                foreach (var entry in map.EnumerateObject())
                {
                    if (entry.Value.ValueKind != JsonValueKind.String || entry.Value.GetString()?.Trim() is not { Length: > 0 } name) continue;
                    names[entry.Name] = name;
                    if (fallback.Length == 0) fallback = name;
                }
            }

            return new LocalizedText(fallback, names);
        }

        private static IReadOnlyList<Chapter> ParseChapters(JsonElement e)
        {
            var result = new List<Chapter>();
            if (!e.TryGetProperty("chapters", out var outer) || outer.ValueKind != JsonValueKind.Object) return result;
            if (!outer.TryGetProperty("chapters", out var list) || list.ValueKind != JsonValueKind.Array) return result;
            foreach (var c in list.EnumerateArray())
            {
                result.Add(new Chapter(Num(c, "startTime") ?? 0, Num(c, "endTime") ?? 0, Localized(c, "title", "titleLocalized")));
            }

            return result;
        }

        private static LocalizedText Localized(JsonElement e, string plain, string localized)
        {
            var translations = new Dictionary<string, string>();
            if (e.TryGetProperty(localized, out var map) && map.ValueKind == JsonValueKind.Object)
            {
                foreach (var entry in map.EnumerateObject())
                {
                    if (entry.Value.ValueKind == JsonValueKind.String) translations[entry.Name] = entry.Value.GetString() ?? "";
                }
            }

            return new LocalizedText(Str(e, plain) ?? "", translations);
        }

        private static string? Str(JsonElement e, string name) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        private static double? Num(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : (double?)null;

        private static DateTimeOffset? Date(JsonElement e, string name) =>
            DateTimeOffset.TryParse(Str(e, name), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d) ? d : (DateTimeOffset?)null;
    }
}
