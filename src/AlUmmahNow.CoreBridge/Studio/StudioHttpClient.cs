using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AlUmmahNow.CoreBridge.Studio
{
    /// <summary>
    /// Plain HTTP to api-videos for the Studio routes the core's ApiClient can't carry: raw file bodies
    /// (renditions, assets), binary answers, and the error codes and lists in 4xx bodies.
    /// Bearer token from the active account on every call; one fresh token on 401, then <see cref="AuthRequiredException"/>.
    /// </summary>
    public sealed class StudioHttpClient : IDisposable
    {
        private static readonly TimeSpan JsonTimeout = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan BytesTimeout = TimeSpan.FromMinutes(10);

        private readonly HttpClient _http;
        private readonly Uri _base;
        private readonly Func<CancellationToken, Task<string>> _token;
        private readonly bool _ownsHttp;

        public StudioHttpClient(Uri videosApi, Func<CancellationToken, Task<string>> accessToken, string userAgent, string? locale = null, HttpMessageHandler? handler = null)
        {
            _base = new Uri(videosApi.AbsoluteUri.TrimEnd('/') + "/");
            _token = accessToken;
            _ownsHttp = true;
            _http = handler == null ? new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }, true) : new HttpClient(handler, true);
            _http.Timeout = Timeout.InfiniteTimeSpan;
            _http.DefaultRequestHeaders.UserAgent.TryParseAdd(userAgent);
            _http.DefaultRequestHeaders.TryAddWithoutValidation(AunClient.Header, AunClient.FromUserAgent(userAgent));
            if (!string.IsNullOrEmpty(locale)) _http.DefaultRequestHeaders.AcceptLanguage.TryParseAdd(locale);
        }

        /// <summary>
        /// One path segment. Server ids and language codes are <c>[A-Za-z0-9_.-]</c>; anything else (a "/", "..")
        /// becomes "_invalid_" so an id can never reach another route.
        /// </summary>
        public static string Segment(string? value)
        {
            if (string.IsNullOrEmpty(value) || value == "." || value == "..") return "_invalid_";
            foreach (var ch in value!)
            {
                var ok = (ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') || (ch >= '0' && ch <= '9') || ch == '-' || ch == '_' || ch == '.';
                if (!ok) return "_invalid_";
            }

            return value;
        }

        /// <summary>Sends JSON (or nothing) and returns the parsed answer ("{}" when empty).</summary>
        public async Task<JsonDocument> SendJsonAsync(HttpMethod method, string path, string? channelId = null, string? bodyJson = null, IReadOnlyDictionary<string, string>? query = null, CancellationToken cancellationToken = default)
        {
            var bytes = await SendAsync(method, path, channelId, query, bodyJson == null ? null : Encoding.UTF8.GetBytes(bodyJson), "application/json", JsonTimeout, cancellationToken).ConfigureAwait(false);
            return Parse(bytes, method + " " + path);
        }

        /// <summary>Sends a raw body with an exact Content-Length and returns the parsed answer.</summary>
        public async Task<JsonDocument> SendBytesAsync(HttpMethod method, string path, byte[] body, string? channelId = null, IReadOnlyDictionary<string, string>? query = null, CancellationToken cancellationToken = default)
        {
            var bytes = await SendAsync(method, path, channelId, query, body, "application/octet-stream", BytesTimeout, cancellationToken).ConfigureAwait(false);
            return Parse(bytes, method + " " + path);
        }

        /// <summary>
        /// Sends multipart/form-data (community post images and GIFs): text fields, then the files, each under its
        /// form field name. Returns the parsed answer.
        /// </summary>
        public async Task<JsonDocument> SendFormAsync(string path, IReadOnlyList<StudioFormFile> files, IReadOnlyDictionary<string, string>? fields = null, string? channelId = null, CancellationToken cancellationToken = default)
        {
            var boundary = "aun-" + Guid.NewGuid().ToString("N");
            var body = StudioFormFile.Encode(boundary, files, fields);
            var bytes = await SendAsync(HttpMethod.Post, path, channelId, null, body, "multipart/form-data; boundary=" + boundary, BytesTimeout, cancellationToken).ConfigureAwait(false);
            return Parse(bytes, "POST " + path);
        }

        /// <summary>
        /// Sends a <c>multipart/form-data</c> body: text fields, then one file under <paramref name="fileField"/>
        /// (a thumbnail, a captions file), and returns the parsed answer.
        /// </summary>
        public async Task<JsonDocument> SendMultipartAsync(HttpMethod method, string path, IReadOnlyList<KeyValuePair<string, string>> fields, string fileField, string fileName, string fileContentType, byte[] file, string? channelId = null, CancellationToken cancellationToken = default)
        {
            HttpContent Build()
            {
                var form = new MultipartFormDataContent();
                foreach (var f in fields) form.Add(new StringContent(f.Value, Encoding.UTF8), f.Key);
                var part = new ByteArrayContent(file);
                part.Headers.ContentType = new MediaTypeHeaderValue(fileContentType);
                form.Add(part, fileField, fileName);
                return form;
            }

            var bytes = await SendAsync(method, path, channelId, null, null, null, BytesTimeout, cancellationToken, Build).ConfigureAwait(false);
            return Parse(bytes, method + " " + path);
        }

        /// <summary>multipart/form-data with another method (the channel picture and banner are PUT).</summary>
        public async Task<JsonDocument> SendFormAsync(HttpMethod method, string path, IReadOnlyList<StudioFormFile> files, string? channelId = null, CancellationToken cancellationToken = default)
        {
            var boundary = "aun-" + Guid.NewGuid().ToString("N");
            var body = StudioFormFile.Encode(boundary, files, null);
            var bytes = await SendAsync(method, path, channelId, null, body, "multipart/form-data; boundary=" + boundary, BytesTimeout, cancellationToken).ConfigureAwait(false);
            return Parse(bytes, method + " " + path);
        }

        /// <summary>Returns the raw answer (an asset's file).</summary>
        public Task<byte[]> GetBytesAsync(string path, string? channelId = null, CancellationToken cancellationToken = default) =>
            SendAsync(HttpMethod.Get, path, channelId, null, null, null, BytesTimeout, cancellationToken);

        /// <summary>
        /// Streams a binary answer (a server MP4 export) from a first-party relative path into <paramref name="destination"/>.
        /// Never follows redirects and never sends the bearer token to another origin; retries once on 401.
        /// </summary>
        public async Task DownloadAsync(string path, Stream destination, string? channelId = null, IReadOnlyDictionary<string, string>? query = null, CancellationToken cancellationToken = default)
        {
            if (destination == null) throw new ArgumentNullException(nameof(destination));
            var what = "GET " + path;
            for (var attempt = 0; ; attempt++)
            {
                var token = await _token(cancellationToken).ConfigureAwait(false);
                using var request = new HttpRequestMessage(HttpMethod.Get, Url(path, query));
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                if (!string.IsNullOrEmpty(channelId)) request.Headers.TryAddWithoutValidation("channelId", channelId);

                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCts.CancelAfter(BytesTimeout);
                HttpResponseMessage response;
                try
                {
                    response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (OperationCanceledException ex)
                {
                    throw StudioApiException.Network(what + " timed out", ex);
                }
                catch (HttpRequestException ex)
                {
                    throw StudioApiException.Network(what + ": network unavailable", ex);
                }

                using (response)
                {
                    var status = (int)response.StatusCode;
                    if (status >= 200 && status < 300)
                    {
                        if (response.Content == null) return;
                        using var body = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
                        try
                        {
                            await body.CopyToAsync(destination, 81920, timeoutCts.Token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                        {
                            throw;
                        }
                        catch (OperationCanceledException ex)
                        {
                            throw StudioApiException.Network(what + " timed out", ex);
                        }
                        catch (HttpRequestException ex)
                        {
                            throw StudioApiException.Network(what + ": network unavailable", ex);
                        }

                        return;
                    }

                    var bytes = response.Content == null ? new byte[0] : await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                    if (status == 401)
                    {
                        if (attempt == 0) continue;
                        throw new AuthRequiredException(what + ": sign in again");
                    }

                    if (status == 429)
                    {
                        var retryHeader = response.Headers.RetryAfter?.Delta
                            ?? (response.Headers.RetryAfter?.Date is DateTimeOffset retryAt ? retryAt - DateTimeOffset.UtcNow : (TimeSpan?)null);
                        throw RateLimited(retryHeader, bytes);
                    }

                    throw Error(what, status, bytes);
                }
            }
        }

        /// <summary>
        /// Sends JSON guarded by an ETag (<c>If-Match: "etag"</c>): the server answers 412 when someone else saved first,
        /// so a concurrent edit is reported, never lost.
        /// </summary>
        public async Task<JsonDocument> SendJsonIfMatchAsync(HttpMethod method, string path, string? channelId, string bodyJson, string etag, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrEmpty(etag) || etag.IndexOfAny(new[] { '"', '\r', '\n', '\0' }) >= 0) throw new ArgumentException("Not an ETag.", nameof(etag));
            var headers = new Dictionary<string, string> { ["If-Match"] = "\"" + etag + "\"" };
            var bytes = await SendAsync(method, path, channelId, null, Encoding.UTF8.GetBytes(bodyJson), "application/json", JsonTimeout, cancellationToken, headers: headers).ConfigureAwait(false);
            return Parse(bytes, method + " " + path);
        }

        /// <summary>Sends one file as <c>multipart/form-data</c> under <paramref name="field"/> and returns the parsed answer.</summary>
        public async Task<JsonDocument> SendFileAsync(string path, string field, string fileName, string fileType, byte[] file, string? channelId = null, CancellationToken cancellationToken = default)
        {
            var boundary = "aun" + Guid.NewGuid().ToString("N");
            var body = MultipartBody(boundary, field, fileName, fileType, file);
            var bytes = await SendAsync(HttpMethod.Post, path, channelId, null, body, "multipart/form-data; boundary=" + boundary, BytesTimeout, cancellationToken).ConfigureAwait(false);
            return Parse(bytes, "POST " + path);
        }

        /// <summary>One file part: the name and type are kept to safe ASCII, so nothing in them can break the form.</summary>
        internal static byte[] MultipartBody(string boundary, string field, string fileName, string fileType, byte[] file)
        {
            static string Safe(string value, string fallback)
            {
                var sb = new StringBuilder();
                foreach (var ch in value ?? "")
                {
                    if (ch >= 0x20 && ch < 0x7f && ch != '"' && ch != '\\') sb.Append(ch);
                    else if (ch > 0x7f) sb.Append('_');
                }
                var safe = sb.ToString().Trim();
                return safe.Length == 0 ? fallback : safe;
            }

            var head = "--" + boundary + "\r\n"
                + "Content-Disposition: form-data; name=\"" + Safe(field, "file") + "\"; filename=\"" + Safe(fileName, "file") + "\"\r\n"
                + "Content-Type: " + Safe(fileType, "application/octet-stream") + "\r\n\r\n";
            var tail = "\r\n--" + boundary + "--\r\n";
            using var stream = new MemoryStream();
            var h = Encoding.ASCII.GetBytes(head);
            stream.Write(h, 0, h.Length);
            stream.Write(file, 0, file.Length);
            var t = Encoding.ASCII.GetBytes(tail);
            stream.Write(t, 0, t.Length);
            return stream.ToArray();
        }

        private async Task<byte[]> SendAsync(HttpMethod method, string path, string? channelId, IReadOnlyDictionary<string, string>? query, byte[]? body, string? contentType, TimeSpan timeout, CancellationToken cancellationToken, Func<HttpContent>? makeContent = null, IReadOnlyDictionary<string, string>? headers = null)
        {
            var what = method + " " + path;
            for (var attempt = 0; ; attempt++)
            {
                var token = await _token(cancellationToken).ConfigureAwait(false);
                using var request = new HttpRequestMessage(method, Url(path, query));
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                if (!string.IsNullOrEmpty(channelId)) request.Headers.TryAddWithoutValidation("channelId", channelId);
                if (headers != null)
                {
                    foreach (var header in headers) request.Headers.TryAddWithoutValidation(header.Key, header.Value);
                }
                if (makeContent != null)
                {
                    request.Content = makeContent();
                }
                else if (body != null)
                {
                    var content = new ByteArrayContent(body);
                    content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType ?? "application/octet-stream");
                    content.Headers.ContentLength = body.Length;
                    request.Content = content;
                }

                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCts.CancelAfter(timeout);
                HttpResponseMessage response;
                try
                {
                    response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeoutCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (OperationCanceledException ex)
                {
                    throw StudioApiException.Network(what + " timed out", ex);
                }
                catch (HttpRequestException ex)
                {
                    throw StudioApiException.Network(what + ": network unavailable", ex);
                }

                using (response)
                {
                    var bytes = response.Content == null ? new byte[0] : await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                    var status = (int)response.StatusCode;
                    if (status >= 200 && status < 300) return bytes;
                    if (status == 401)
                    {
                        if (attempt == 0) continue;
                        throw new AuthRequiredException(what + ": sign in again");
                    }

                    if (status == 429)
                    {
                        var retryHeader = response.Headers.RetryAfter?.Delta
                            ?? (response.Headers.RetryAfter?.Date is DateTimeOffset retryAt ? retryAt - DateTimeOffset.UtcNow : (TimeSpan?)null);
                        throw RateLimited(retryHeader, bytes);
                    }

                    throw Error(what, status, bytes);
                }
            }
        }

        /// <summary>
        /// A resumable-upload (TUS) request through the api-videos proxy: its own headers, an optional body, and the
        /// answer's status and headers whatever the status (the caller decides). One fresh token on 401.
        /// <paramref name="path"/> may be an absolute address on the API's own host (a TUS Location).
        /// </summary>
        public async Task<TusAnswer> SendTusAsync(HttpMethod method, string path, IReadOnlyDictionary<string, string> headers, byte[]? body = null, CancellationToken cancellationToken = default)
        {
            var what = method + " tus";
            for (var attempt = 0; ; attempt++)
            {
                var token = await _token(cancellationToken).ConfigureAwait(false);
                using var request = new HttpRequestMessage(method, TusUrl(path));
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                request.Headers.TryAddWithoutValidation("Tus-Resumable", "1.0.0");
                foreach (var h in headers) request.Headers.TryAddWithoutValidation(h.Key, h.Value);
                if (body != null)
                {
                    var content = new ByteArrayContent(body);
                    content.Headers.ContentType = new MediaTypeHeaderValue("application/offset+octet-stream");
                    content.Headers.ContentLength = body.Length;
                    request.Content = content;
                }
                else if (method != HttpMethod.Get && method != HttpMethod.Head)
                {
                    request.Content = new ByteArrayContent(new byte[0]);
                }

                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCts.CancelAfter(BytesTimeout);
                HttpResponseMessage response;
                try
                {
                    response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeoutCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (OperationCanceledException ex)
                {
                    throw StudioApiException.Network(what + " timed out", ex);
                }
                catch (HttpRequestException ex)
                {
                    throw StudioApiException.Network(what + ": network unavailable", ex);
                }

                using (response)
                {
                    var status = (int)response.StatusCode;
                    if (status == 401 && attempt == 0) continue;
                    if (status == 401) throw new AuthRequiredException(what + ": sign in again");
                    var answer = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var h in response.Headers) answer[h.Key] = string.Join(",", h.Value);
                    if (response.Content != null) foreach (var h in response.Content.Headers) answer[h.Key] = string.Join(",", h.Value);
                    if (response.Headers.Location is { } location) answer["Location"] = location.IsAbsoluteUri ? location.AbsoluteUri : new Uri(TusUrl(path), location).AbsoluteUri;
                    return new TusAnswer(status, answer);
                }
            }
        }

        /// <summary>A TUS address: a path on the API, or an absolute one on its host (never another).</summary>
        private Uri TusUrl(string path)
        {
            if (Uri.TryCreate(path, UriKind.Absolute, out var absolute) && (absolute.Scheme == Uri.UriSchemeHttps || absolute.Scheme == Uri.UriSchemeHttp))
            {
                if (!SameOrigin(_base, absolute)) throw new ArgumentException("TUS address is not on the API's host.", nameof(path));
                return absolute;
            }

            return Url(path, null);
        }

        private Uri Url(string path, IReadOnlyDictionary<string, string>? query)
        {
            if (string.IsNullOrEmpty(path) || path.Contains("://") || path.StartsWith("//", StringComparison.Ordinal) || path.IndexOfAny(new[] { '\\', '\r', '\n', '\0' }) >= 0)
            {
                throw new ArgumentException("API path must be a relative path.", nameof(path));
            }

            var sb = new StringBuilder(path.TrimStart('/'));
            if (query != null && query.Count > 0)
            {
                sb.Append('?');
                sb.Append(string.Join("&", query.Select(kv => Uri.EscapeDataString(kv.Key) + "=" + Uri.EscapeDataString(kv.Value))));
            }

            var uri = new Uri(_base, sb.ToString());
            if (!SameOrigin(_base, uri))
            {
                throw new ArgumentException("API path escaped the configured base host.", nameof(path));
            }

            return uri;
        }

        private static bool SameOrigin(Uri expected, Uri actual) =>
            actual.IsAbsoluteUri
            && string.Equals(expected.Scheme, actual.Scheme, StringComparison.OrdinalIgnoreCase)
            && string.Equals(expected.Host, actual.Host, StringComparison.OrdinalIgnoreCase)
            && expected.Port == actual.Port
            && string.IsNullOrEmpty(actual.UserInfo);

        internal static StudioApiException Error(string what, int status, byte[] body)
        {
            string? code = null;
            string? reason = null;
            int? segment = null;
            int? maxChannels = null;
            DateTimeOffset? resetsAt = null;
            string? language = null;
            int? max = null;
            string? field = null;
            var missing = new List<string>();
            try
            {
                using var doc = JsonDocument.Parse(body.Length == 0 ? Encoding.UTF8.GetBytes("{}") : body);
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object)
                {
                    // Routes sending both a machine "code" and human "error" sentence prefer "code"; NAT-S2 routes
                    // sending { "success": false, "error": "draft_exists" } fall back to "error".
                    if (root.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String) code = c.GetString();
                    if (code == null && root.TryGetProperty("error", out var e))
                    {
                        if (e.ValueKind == JsonValueKind.String) code = e.GetString();
                        else if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty("code", out var ec) && ec.ValueKind == JsonValueKind.String) code = ec.GetString();
                    }
                    if (root.TryGetProperty("reason", out var r) && r.ValueKind == JsonValueKind.String) reason = r.GetString();
                    if (root.TryGetProperty("segment", out var s) && s.ValueKind == JsonValueKind.Number && s.TryGetInt32(out var si)) segment = si;
                    if (root.TryGetProperty("maxChannels", out var mc) && mc.ValueKind == JsonValueKind.Number && mc.TryGetInt32(out var mci)) maxChannels = mci;
                    resetsAt = J.Date(root, "resetsAt");
                    // Details of a refusal: at the top or under "details" (language_not_offered, language_cap)
                    var details = root.TryGetProperty("details", out var dt) && dt.ValueKind == JsonValueKind.Object ? dt : root;
                    language = J.Str(details, "language") ?? J.Str(root, "language");
                    max = J.NumOrNull(details, "max") is double mx ? (int?)(int)mx : J.NumOrNull(root, "max") is double rmx ? (int?)(int)rmx : null;
                    if (root.TryGetProperty("field", out var f) && f.ValueKind == JsonValueKind.String) field = f.GetString();
                    if (root.TryGetProperty("missing", out var m) && m.ValueKind == JsonValueKind.Array)
                    {
                        missing.AddRange(m.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString() ?? "").Where(x => x.Length > 0));
                    }
                }
            }
            catch (JsonException)
            {
                // Not JSON (a proxy's page): the status alone.
            }

            var message = what + " failed: HTTP " + status.ToString(CultureInfo.InvariantCulture) + (code == null ? "" : " " + code);
            var error = StudioApiException.FromServer(message, status, code, missing, reason, segment, maxChannels: maxChannels, field: field);
            error.ResetsAt = resetsAt;
            error.Language = language;
            error.Max = max;
            return error;
        }

        internal static RateLimitedException RateLimited(TimeSpan? headerDelta, byte[] body)
        {
            string? code = null;
            double? bodySeconds = null;
            DateTimeOffset? resetsAt = null;
            if (body.Length > 0)
            {
                try
                {
                    using var doc = JsonDocument.Parse(body);
                    var root = doc.RootElement;
                    if (root.ValueKind == JsonValueKind.Object)
                    {
                        if (root.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String) code = c.GetString();
                        // Qaf's limits ({ "error": "week" | "user_week" | "minute", "retryAfter" }) and Translate's fair-use refusal
                        // ({"error":"fair_use_limit","resetsAt":…}) name themselves in "error", with no "code" (as Error())
                        if (code == null && root.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String) code = e.GetString();
                        if (root.TryGetProperty("retryAfter", out var ra) && ra.ValueKind == JsonValueKind.Number) bodySeconds = ra.GetDouble();
                        resetsAt = J.Date(root, "resetsAt");
                    }
                }
                catch (JsonException)
                {
                }
            }

            var after = (headerDelta is TimeSpan hd && hd > TimeSpan.Zero)
                ? hd
                : (bodySeconds is double s && s > 0 ? TimeSpan.FromSeconds(s) : TimeSpan.FromSeconds(5));
            return new RateLimitedException(after, code) { ResetsAt = resetsAt };
        }

        private static JsonDocument Parse(byte[] body, string what)
        {
            try
            {
                return JsonDocument.Parse(body.Length == 0 ? Encoding.UTF8.GetBytes("{}") : body);
            }
            catch (JsonException ex)
            {
                throw new StudioApiException(what + " returned invalid JSON", null, ex);
            }
        }

        public void Dispose()
        {
            if (_ownsHttp) _http.Dispose();
        }
    }

    /// <summary>One file of a multipart/form-data request.</summary>
    public sealed class StudioFormFile
    {
        public StudioFormFile(string field, string fileName, string contentType, byte[] data)
        {
            Field = field;
            FileName = fileName;
            ContentType = contentType;
            Data = data ?? throw new ArgumentNullException(nameof(data));
        }

        public string Field { get; }
        public string FileName { get; }
        public string ContentType { get; }
        public byte[] Data { get; }

        /// <summary>The request body: fields, then files, each part ended by CRLF and the closing boundary.</summary>
        public static byte[] Encode(string boundary, IReadOnlyList<StudioFormFile> files, IReadOnlyDictionary<string, string>? fields)
        {
            using var stream = new MemoryStream();
            void Write(string text)
            {
                var b = Encoding.UTF8.GetBytes(text);
                stream.Write(b, 0, b.Length);
            }

            if (fields != null)
            {
                foreach (var kv in fields)
                {
                    Write("--" + boundary + "\r\nContent-Disposition: form-data; name=\"" + Quote(kv.Key) + "\"\r\n\r\n" + kv.Value + "\r\n");
                }
            }

            foreach (var f in files)
            {
                Write("--" + boundary + "\r\nContent-Disposition: form-data; name=\"" + Quote(f.Field) + "\"; filename=\"" + Quote(f.FileName) + "\"\r\n");
                Write("Content-Type: " + Quote(f.ContentType) + "\r\n\r\n");
                stream.Write(f.Data, 0, f.Data.Length);
                Write("\r\n");
            }

            Write("--" + boundary + "--\r\n");
            return stream.ToArray();
        }

        /// <summary>A header value without quotes or line breaks (a file name is the person's own).</summary>
        private static string Quote(string value)
        {
            var sb = new StringBuilder(value.Length);
            foreach (var c in value)
            {
                if (c == '"' || c == '\\' || c == '\r' || c == '\n' || char.IsControl(c)) sb.Append('_');
                else sb.Append(c);
            }
            return sb.ToString();
        }
    }

    /// <summary>A TUS request's answer: its status and headers.</summary>
    public sealed class TusAnswer
    {
        public TusAnswer(int status, IReadOnlyDictionary<string, string> headers)
        {
            Status = status;
            Headers = headers;
        }

        public int Status { get; }

        public IReadOnlyDictionary<string, string> Headers { get; }

        public long? Offset => Headers.TryGetValue("Upload-Offset", out var v) && long.TryParse(v, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var o) ? o : (long?)null;
    }
}
