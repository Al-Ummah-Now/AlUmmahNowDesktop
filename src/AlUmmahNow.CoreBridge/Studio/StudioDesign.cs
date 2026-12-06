using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace AlUmmahNow.CoreBridge.Studio
{
    /// <summary>
    /// A channel's design as Studio edits it (web ChannelDesignInput, wiki AUN-CHANNEL-DESIGN): its theme, light and dark,
    /// one theme colour, its fonts, and its Home tab's layout.
    /// </summary>
    public sealed class ChannelDesign : IEquatable<ChannelDesign>
    {
        public const int Version = 1;

        /// <summary>'&lt;themeId&gt;@&lt;version&gt;'; null is the site's theme.</summary>
        public string? ThemeRef { get; set; }

        /// <summary>both, light or dark.</summary>
        public string Modes { get; set; } = "both";

        /// <summary>'#rrggbb'; null is the theme's own colours.</summary>
        public string? Accent { get; set; }

        /// <summary>theme, kufi or naskh.</summary>
        public string Font { get; set; } = "theme";

        /// <summary>The Home tab's entries; null is the channel's sections in their order.</summary>
        public IReadOnlyList<JsonObject>? Layout { get; set; }

        public static ChannelDesign Default => new();

        public ChannelDesign With(string? themeRef = null, bool setTheme = false, string? modes = null, string? accent = null, bool setAccent = false,
            string? font = null, IReadOnlyList<JsonObject>? layout = null, bool setLayout = false) => new()
        {
            ThemeRef = setTheme ? themeRef : ThemeRef,
            Modes = modes ?? Modes,
            Accent = setAccent ? accent : Accent,
            Font = font ?? Font,
            Layout = setLayout ? layout : Layout,
        };

        public static ChannelDesign Parse(JsonElement e)
        {
            IReadOnlyList<JsonObject>? layout = null;
            if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty("layout", out var l) && l.ValueKind == JsonValueKind.Array)
            {
                layout = l.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object).Select(x => (JsonObject)JsonNode.Parse(x.GetRawText())!).ToList();
            }

            return new ChannelDesign
            {
                ThemeRef = J.Str(e, "themeRef") is { Length: > 0 } t ? t : null,
                Modes = J.Str(e, "modes") ?? "both",
                Accent = J.Str(e, "accent") is { Length: > 0 } a ? a.ToLowerInvariant() : null,
                Font = J.Str(e, "font") ?? "theme",
                Layout = layout,
            };
        }

        public JsonObject ToNode()
        {
            var o = new JsonObject
            {
                ["v"] = Version,
                ["themeRef"] = ThemeRef,
                ["modes"] = Modes,
                ["accent"] = Accent,
                ["font"] = Font,
            };
            if (Layout == null) o["layout"] = null;
            else
            {
                var list = new JsonArray();
                foreach (var entry in Layout) list.Add(entry.DeepClone());
                o["layout"] = list;
            }

            return o;
        }

        public string LayoutJson => Layout == null ? "null" : "[" + string.Join(",", Layout.Select(x => x.ToJsonString())) + "]";

        /// <summary>The same design (web sameDesign).</summary>
        public bool Equals(ChannelDesign? o) => o != null && o.ThemeRef == ThemeRef && o.Modes == Modes && o.Accent == Accent && o.Font == Font && o.LayoutJson == LayoutJson;

        public override bool Equals(object? obj) => Equals(obj as ChannelDesign);

        public override int GetHashCode() => (ThemeRef ?? "").GetHashCode() ^ Modes.GetHashCode() ^ (Accent ?? "").GetHashCode() ^ Font.GetHashCode();
    }

    /// <summary>A theme a channel may choose: the built-ins and the installed packages.</summary>
    public sealed class ChannelDesignTheme
    {
        public string Ref { get; set; } = "";
        public string Id { get; set; } = "";
        public string Version { get; set; } = "";
        public string NameEn { get; set; } = "";
        public string NameAr { get; set; } = "";
        public bool BuiltIn { get; set; }

        /// <summary>An installed package's stylesheet (its theme.json sits next to it).</summary>
        public string? Css { get; set; }

        public string NameIn(string language) => language == "ar" && NameAr.Length > 0 ? NameAr : NameEn;
    }

    /// <summary>A published version, in History.</summary>
    public sealed class ChannelDesignVersion
    {
        public int Version { get; set; }
        public DateTimeOffset PublishedAt { get; set; }
    }

    /// <summary>A publish or restore: the admin job that writes it.</summary>
    public sealed class ChannelDesignJob
    {
        public string Id { get; set; } = "";

        /// <summary>queued, running, retrying, succeeded, failed or cancelled.</summary>
        public string Status { get; set; } = "queued";
        public string? Error { get; set; }
        public int? Version { get; set; }

        public static ChannelDesignJob Parse(JsonElement e) => new()
        {
            Id = J.Str(e, "id") ?? "",
            Status = J.Str(e, "status") ?? "queued",
            Error = J.Str(e, "error"),
            Version = J.LongOrNull(e, "version") is long v ? (int)v : null,
        };
    }

    /// <summary>The Studio read (GET /api/channels/:id/design/draft).</summary>
    public sealed class ChannelDesignView
    {
        public bool Entitled { get; set; }

        /// <summary>Without the entitlement: pay, request or closed (what the Upgrade page offers).</summary>
        public string Upgrade { get; set; } = "closed";
        public ChannelDesign Draft { get; set; } = ChannelDesign.Default;

        /// <summary>The stored draft's ETag; null when there is none yet.</summary>
        public string? DraftEtag { get; set; }
        public ChannelDesign? Published { get; set; }
        public int? PublishedVersion { get; set; }
        public IReadOnlyList<ChannelDesignVersion> History { get; set; } = Array.Empty<ChannelDesignVersion>();
        public IReadOnlyList<ChannelDesignTheme> Themes { get; set; } = Array.Empty<ChannelDesignTheme>();

        public static ChannelDesignView Parse(JsonElement r)
        {
            var published = r.ValueKind == JsonValueKind.Object && r.TryGetProperty("published", out var p) && p.ValueKind == JsonValueKind.Object ? p : default;
            return new ChannelDesignView
            {
                Entitled = J.Bool(r, "entitled"),
                Upgrade = J.Str(r, "upgrade") ?? "closed",
                Draft = r.TryGetProperty("draft", out var d) && d.ValueKind == JsonValueKind.Object ? ChannelDesign.Parse(d) : ChannelDesign.Default,
                DraftEtag = J.Str(r, "draftEtag"),
                Published = published.ValueKind == JsonValueKind.Object ? ChannelDesign.Parse(published) : null,
                PublishedVersion = published.ValueKind == JsonValueKind.Object && J.LongOrNull(published, "version") is long v ? (int)v : null,
                History = J.Array(r, "history").Select(h => new ChannelDesignVersion
                {
                    Version = (int)J.Long(h, "version"),
                    PublishedAt = DateTimeOffset.TryParse(J.Str(h, "publishedAt"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var at) ? at : DateTimeOffset.MinValue,
                }).ToList(),
                Themes = J.Array(r, "themes").Select(t =>
                {
                    var name = t.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.Object ? n : default;
                    return new ChannelDesignTheme
                    {
                        Ref = J.Str(t, "ref") ?? "",
                        Id = J.Str(t, "id") ?? "",
                        Version = J.Str(t, "version") ?? "",
                        NameEn = J.Str(name, "en") ?? J.Str(t, "id") ?? "",
                        NameAr = J.Str(name, "ar") ?? "",
                        BuiltIn = J.Bool(t, "builtIn"),
                        Css = J.Str(t, "css"),
                    };
                }).Where(t => t.Ref.Length > 0).ToList(),
            };
        }
    }

    public interface IStudioDesignApi
    {
        Task<ChannelDesignView> DesignAsync(string channelId, CancellationToken cancellationToken = default);

        /// <summary>Saves the draft against <paramref name="etag"/>; the new ETag. 409 <c>channel_design_conflict</c>, 400 with the field.</summary>
        Task<string> SaveDraftAsync(string channelId, ChannelDesign draft, string? etag, CancellationToken cancellationToken = default);

        Task<ChannelDesignJob> PublishAsync(string channelId, string etag, string idempotencyKey, CancellationToken cancellationToken = default);

        Task<ChannelDesignJob> RestoreAsync(string channelId, int version, string idempotencyKey, CancellationToken cancellationToken = default);

        Task<ChannelDesignJob> JobAsync(string channelId, string jobId, CancellationToken cancellationToken = default);

        /// <summary>An installed theme's package (its theme.json, next to <paramref name="cssUrl"/>), or null.</summary>
        Task<string?> ThemePackageAsync(string cssUrl, CancellationToken cancellationToken = default);
    }

    public sealed class StudioDesignClient : IStudioDesignApi
    {
        /// <summary>The most a theme.json may be (the web's packages are tens of KB).</summary>
        public const int MaxPackageBytes = 512 * 1024;

        private readonly StudioHttpClient _http;
        private readonly HttpClient _public;

        /// <param name="publicHttp">Fetches installed themes' public theme.json from admin-api, without the session's token.</param>
        public StudioDesignClient(StudioHttpClient http, HttpClient publicHttp)
        {
            _http = http;
            _public = publicHttp;
        }

        private static string Path(string channelId, string rest) => "/api/channels/" + StudioHttpClient.Segment(channelId) + "/design" + rest;

        private static string Body(Action<Utf8JsonWriter> write)
        {
            using var stream = new MemoryStream();
            using (var w = new Utf8JsonWriter(stream))
            {
                w.WriteStartObject();
                write(w);
                w.WriteEndObject();
            }

            return Encoding.UTF8.GetString(stream.ToArray());
        }

        private static ChannelDesignJob Job(JsonElement root)
        {
            var r = J.Result(root);
            return ChannelDesignJob.Parse(r.ValueKind == JsonValueKind.Object && r.TryGetProperty("job", out var j) ? j : r);
        }

        public async Task<ChannelDesignView> DesignAsync(string channelId, CancellationToken cancellationToken = default)
        {
            using var doc = await _http.SendJsonAsync(HttpMethod.Get, Path(channelId, "/draft"), channelId, null, null, cancellationToken).ConfigureAwait(false);
            return ChannelDesignView.Parse(J.Result(doc.RootElement));
        }

        public async Task<string> SaveDraftAsync(string channelId, ChannelDesign draft, string? etag, CancellationToken cancellationToken = default)
        {
            var body = new JsonObject { ["draft"] = draft.ToNode(), ["etag"] = etag }.ToJsonString();
            using var doc = await _http.SendJsonAsync(HttpMethod.Put, Path(channelId, "/draft"), channelId, body, null, cancellationToken).ConfigureAwait(false);
            return J.Str(J.Result(doc.RootElement), "etag") ?? "";
        }

        public async Task<ChannelDesignJob> PublishAsync(string channelId, string etag, string idempotencyKey, CancellationToken cancellationToken = default)
        {
            var body = Body(w =>
            {
                w.WriteString("etag", etag);
                w.WriteString("idempotencyKey", idempotencyKey);
            });
            using var doc = await _http.SendJsonAsync(HttpMethod.Post, Path(channelId, "/publish"), channelId, body, null, cancellationToken).ConfigureAwait(false);
            return Job(doc.RootElement);
        }

        public async Task<ChannelDesignJob> RestoreAsync(string channelId, int version, string idempotencyKey, CancellationToken cancellationToken = default)
        {
            var body = Body(w =>
            {
                w.WriteNumber("version", version);
                w.WriteString("idempotencyKey", idempotencyKey);
            });
            using var doc = await _http.SendJsonAsync(HttpMethod.Post, Path(channelId, "/restore"), channelId, body, null, cancellationToken).ConfigureAwait(false);
            return Job(doc.RootElement);
        }

        public async Task<ChannelDesignJob> JobAsync(string channelId, string jobId, CancellationToken cancellationToken = default)
        {
            using var doc = await _http.SendJsonAsync(HttpMethod.Get, Path(channelId, "/jobs/" + StudioHttpClient.Segment(jobId)), channelId, null, null, cancellationToken).ConfigureAwait(false);
            return Job(doc.RootElement);
        }

        public async Task<string?> ThemePackageAsync(string cssUrl, CancellationToken cancellationToken = default)
        {
            var url = PackageUrl(cssUrl);
            if (url == null) return null;
            try
            {
                using var response = await _public.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode) return null;
                if (response.Content.Headers.ContentLength > MaxPackageBytes) return null;
                using var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
                using var buffer = new MemoryStream();
                var chunk = new byte[16 * 1024];
                int read;
                while ((read = await stream.ReadAsync(chunk, 0, chunk.Length, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    buffer.Write(chunk, 0, read);
                    if (buffer.Length > MaxPackageBytes) return null;
                }

                return Encoding.UTF8.GetString(buffer.ToArray());
            }
            catch (HttpRequestException)
            {
                return null;
            }
            catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return null;
            }
        }

        /// <summary>theme.json next to an https theme.css the API named (web DesignPreview), or null.</summary>
        public static Uri? PackageUrl(string? cssUrl)
        {
            if (cssUrl == null || !cssUrl.EndsWith("/theme.css", StringComparison.Ordinal)) return null;
            if (!Uri.TryCreate(cssUrl.Substring(0, cssUrl.Length - "theme.css".Length) + "theme.json", UriKind.Absolute, out var uri)) return null;
            return uri.Scheme == Uri.UriSchemeHttps && string.IsNullOrEmpty(uri.UserInfo) ? uri : null;
        }
    }
}
