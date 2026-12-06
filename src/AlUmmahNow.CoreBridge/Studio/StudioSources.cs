using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace AlUmmahNow.CoreBridge.Studio
{
    /// <summary>A page reference of a Qaf passage: a volume (as the book writes it) and a page.</summary>
    public sealed class QafPage
    {
        public string? Volume { get; set; }
        public long? Page { get; set; }
    }

    /// <summary>A passage of a classical book found with Qaf (shared-types QafPassage).</summary>
    public sealed class QafPassage
    {
        public string Id { get; set; } = "";
        public string Title { get; set; } = "";
        public string Url { get; set; } = "";
        public string TurathUrl { get; set; } = "";
        public string Text { get; set; } = "";
        public IReadOnlyList<QafPage> Pages { get; set; } = Array.Empty<QafPage>();
        public string BookId { get; set; } = "";
        public string BookTitle { get; set; } = "";
        public string BookTitleArabic { get; set; } = "";
        public long AuthorId { get; set; }
        public string AuthorName { get; set; } = "";
        public string AuthorNameArabic { get; set; } = "";

        internal static QafPassage Read(JsonElement e)
        {
            var book = e.TryGetProperty("book", out var b) && b.ValueKind == JsonValueKind.Object ? b : default;
            var author = e.TryGetProperty("author", out var a) && a.ValueKind == JsonValueKind.Object ? a : default;
            return new QafPassage
            {
                Id = J.Str(e, "id") ?? "",
                Title = J.Str(e, "title") ?? "",
                Url = J.Str(e, "url") ?? "",
                TurathUrl = J.Str(e, "turathUrl") ?? "",
                Text = J.Str(e, "text") ?? "",
                Pages = J.Array(e, "pages").Select(p => new QafPage { Volume = J.Str(p, "vol"), Page = J.LongOrNull(p, "page") }).ToList(),
                BookId = book.ValueKind == JsonValueKind.Object ? J.Str(book, "id") ?? "" : "",
                BookTitle = book.ValueKind == JsonValueKind.Object ? J.Str(book, "title") ?? "" : "",
                BookTitleArabic = book.ValueKind == JsonValueKind.Object ? J.Str(book, "titleArabic") ?? "" : "",
                AuthorId = author.ValueKind == JsonValueKind.Object ? J.Long(author, "id") : 0,
                AuthorName = author.ValueKind == JsonValueKind.Object ? J.Str(author, "name") ?? "" : "",
                AuthorNameArabic = author.ValueKind == JsonValueKind.Object ? J.Str(author, "nameArabic") ?? "" : "",
            };
        }
    }

    /// <summary>A passage with the ones around it and its footnotes (shared-types QafContext).</summary>
    public sealed class QafContext
    {
        public QafPassage Passage { get; set; } = new QafPassage();
        public IReadOnlyList<QafPassage> Before { get; set; } = Array.Empty<QafPassage>();
        public IReadOnlyList<QafPassage> After { get; set; } = Array.Empty<QafPassage>();
        public string? Footnotes { get; set; }
    }

    public enum QafCatalogType { Author, Book }

    /// <summary>An author or a book found by name (shared-types QafCandidate).</summary>
    public sealed class QafCandidate
    {
        public QafCatalogType Type { get; set; }
        /// <summary>A number for an author, a UUID for a book (as the server sends it).</summary>
        public string Id { get; set; } = "";
        public string Label { get; set; } = "";
        public long? DeathYearAH { get; set; }
        public string? DeathInexactLabel { get; set; }
        public string? AuthorLabel { get; set; }
    }

    /// <summary>A source search (web SourceSearch): the topic and the filters.</summary>
    public sealed class QafSearch
    {
        public string Query { get; set; } = "";
        public string Locale { get; set; } = "en";
        public int Limit { get; set; } = 8;
        public string? Genre { get; set; }
        public long? AuthorId { get; set; }
        public string? BookId { get; set; }
        public long? FromYearAH { get; set; }
        public long? ToYearAH { get; set; }
    }

    /// <summary>Find a source (web QafSourcePicker): GET/POST /api/community/channels/:id/sources…</summary>
    public interface IStudioSourcesApi
    {
        /// <summary>GET …/sources: whether source search is on for this channel (false when it cannot be asked).</summary>
        Task<bool> IsEnabledAsync(string channelId, CancellationToken cancellationToken = default);

        /// <summary>POST …/sources/search</summary>
        Task<IReadOnlyList<QafPassage>> SearchAsync(string channelId, QafSearch search, CancellationToken cancellationToken = default);

        /// <summary>GET …/sources/catalog?type&amp;query&amp;locale</summary>
        Task<IReadOnlyList<QafCandidate>> CatalogAsync(string channelId, QafCatalogType type, string query, string locale, CancellationToken cancellationToken = default);

        /// <summary>GET …/sources/passages/:id?radius=2&amp;locale</summary>
        Task<QafContext> PassageAsync(string channelId, string passageId, string locale, CancellationToken cancellationToken = default);
    }

    public static class StudioSources
    {
        public const int MaxQuery = 2000, MaxCatalogQuery = 200, ContextRadius = 2;

        /// <summary>The genres the picker offers (slug, studio.sources.genre.* key), in the web's order.</summary>
        public static readonly IReadOnlyList<KeyValuePair<string, string>> Genres = new[]
        {
            new KeyValuePair<string, string>("hanafi-fiqh", "hanafi"), new KeyValuePair<string, string>("maliki-fiqh", "maliki"),
            new KeyValuePair<string, string>("shafii-fiqh", "shafii"), new KeyValuePair<string, string>("hanbali-fiqh", "hanbali"),
            new KeyValuePair<string, string>("general-fiqh", "generalFiqh"), new KeyValuePair<string, string>("fatwas", "fatwas"),
            new KeyValuePair<string, string>("principles-of-jurisprudence", "principles"), new KeyValuePair<string, string>("hadith-collections", "hadith"),
            new KeyValuePair<string, string>("hadith-commentary", "hadithCommentary"), new KeyValuePair<string, string>("quran-commentary", "tafsir"),
        };

        // ASCII classes, as the shared JavaScript patterns (\d and \w there are ASCII only)
        private const string PassagePattern = @"https://qaf\.ai/(?:(?:ar|en)/)?passages/[0-9a-fA-F-]{36}/?";
        private static readonly Regex PassageUrl = new Regex("^" + PassagePattern + @"\z", RegexOptions.CultureInvariant);
        private static readonly Regex TurathUrlPattern = new Regex(@"^https://app\.turath\.io/[A-Za-z0-9_/?%&=.,#-]+\z", RegexOptions.CultureInvariant);

        /// <summary>A citation link that may be shown and inserted (QAF_PASSAGE_URL).</summary>
        public static bool IsPassageUrl(string? url) => url != null && PassageUrl.IsMatch(url);

        /// <summary>A "Read in Turath" link that may be opened (QAF_TURATH_URL).</summary>
        public static bool IsTurathUrl(string? url) => url != null && TurathUrlPattern.IsMatch(url);

        /// <summary>
        /// shared-types writeQafQuote: a Markdown blockquote and the citation link. Punctuation and line breaks become
        /// entities so nothing of the passage reads as Markdown.
        /// </summary>
        public static string WriteQuote(string text, string label, string url)
        {
            if (!IsPassageUrl(url)) throw new ArgumentException("Invalid Qaf citation URL", nameof(url));
            return "> " + Literal(text) + "\n\n[" + Literal(label) + "](" + url + ")";
        }

        private static string Literal(string value)
        {
            var start = 0;
            var end = value.Length;
            while (start < end && value[start] == ' ') start++;
            while (end > start && value[end - 1] == ' ') end--;
            var sb = new StringBuilder();
            for (var i = 0; i < start; i++) sb.Append("&#32;");
            for (var i = start; i < end; i++)
            {
                var c = value[i];
                var entity = c == '\t' || c == '\n' || c == '\r' || (c >= '!' && c <= '/') || (c >= ':' && c <= '@') || (c >= '[' && c <= '`') || (c >= '{' && c <= '~');
                if (entity) sb.Append("&#").Append(((int)c).ToString(System.Globalization.CultureInfo.InvariantCulture)).Append(';');
                else sb.Append(c);
            }
            for (var i = end; i < value.Length; i++) sb.Append("&#32;");
            return sb.ToString();
        }

        internal static string SearchBody(QafSearch s)
        {
            using var stream = new MemoryStream();
            using (var w = new Utf8JsonWriter(stream))
            {
                w.WriteStartObject();
                w.WriteString("query", s.Query);
                w.WriteString("locale", s.Locale == "ar" ? "ar" : "en");
                w.WriteNumber("limit", Math.Max(1, Math.Min(20, s.Limit)));
                var any = s.Genre != null || s.AuthorId != null || s.BookId != null || s.FromYearAH != null || s.ToYearAH != null;
                if (any)
                {
                    w.WriteStartObject("filters");
                    if (s.Genre != null)
                    {
                        w.WriteStartArray("genres");
                        w.WriteStringValue(s.Genre);
                        w.WriteEndArray();
                    }
                    if (s.AuthorId is long author)
                    {
                        w.WriteStartArray("authorIds");
                        w.WriteNumberValue(author);
                        w.WriteEndArray();
                    }
                    if (s.BookId != null)
                    {
                        w.WriteStartArray("bookIds");
                        w.WriteStringValue(s.BookId);
                        w.WriteEndArray();
                    }
                    if (s.FromYearAH != null || s.ToYearAH != null)
                    {
                        w.WriteStartObject("deathYearAH");
                        if (s.FromYearAH is long from) w.WriteNumber("gte", from);
                        if (s.ToYearAH is long to) w.WriteNumber("lte", to);
                        w.WriteEndObject();
                    }
                    w.WriteEndObject();
                }
                w.WriteEndObject();
            }
            return Encoding.UTF8.GetString(stream.ToArray());
        }
    }

    public sealed class StudioSourcesClient : IStudioSourcesApi
    {
        private readonly StudioHttpClient _http;

        public StudioSourcesClient(StudioHttpClient http) => _http = http ?? throw new ArgumentNullException(nameof(http));

        private static string Sources(string channelId) => "/api/community/channels/" + StudioHttpClient.Segment(channelId) + "/sources";

        public async Task<bool> IsEnabledAsync(string channelId, CancellationToken cancellationToken = default)
        {
            try
            {
                using var doc = await _http.SendJsonAsync(HttpMethod.Get, Sources(channelId), channelId, null, null, cancellationToken).ConfigureAwait(false);
                return J.Bool(doc.RootElement, "enabled");
            }
            catch (StudioApiException)
            {
                // As the web: a channel that cannot ask (no post.manage, off) shows no "Find a source".
                return false;
            }
        }

        public async Task<IReadOnlyList<QafPassage>> SearchAsync(string channelId, QafSearch search, CancellationToken cancellationToken = default)
        {
            using var doc = await _http.SendJsonAsync(HttpMethod.Post, Sources(channelId) + "/search", channelId, StudioSources.SearchBody(search), null, cancellationToken).ConfigureAwait(false);
            return J.Array(doc.RootElement, "results").Select(QafPassage.Read).Where(p => p.Id.Length > 0).ToList();
        }

        public async Task<IReadOnlyList<QafCandidate>> CatalogAsync(string channelId, QafCatalogType type, string query, string locale, CancellationToken cancellationToken = default)
        {
            var q = new Dictionary<string, string>
            {
                ["type"] = type == QafCatalogType.Book ? "book" : "author",
                ["query"] = query.Trim(),
                ["locale"] = locale == "ar" ? "ar" : "en",
            };
            using var doc = await _http.SendJsonAsync(HttpMethod.Get, Sources(channelId) + "/catalog", channelId, null, q, cancellationToken).ConfigureAwait(false);
            return J.Array(doc.RootElement, "candidates").Select(c => new QafCandidate
            {
                Type = J.Str(c, "type") == "book" ? QafCatalogType.Book : QafCatalogType.Author,
                Id = c.TryGetProperty("id", out var id) ? (id.ValueKind == JsonValueKind.Number ? id.GetRawText() : id.GetString() ?? "") : "",
                Label = J.Str(c, "label") ?? "",
                DeathYearAH = J.LongOrNull(c, "deathYearAH"),
                DeathInexactLabel = J.Str(c, "deathInexactLabel"),
                AuthorLabel = J.Str(c, "authorLabel"),
            }).Where(c => c.Id.Length > 0).ToList();
        }

        public async Task<QafContext> PassageAsync(string channelId, string passageId, string locale, CancellationToken cancellationToken = default)
        {
            var q = new Dictionary<string, string>
            {
                ["radius"] = StudioSources.ContextRadius.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["locale"] = locale == "ar" ? "ar" : "en",
            };
            using var doc = await _http.SendJsonAsync(HttpMethod.Get, Sources(channelId) + "/passages/" + StudioHttpClient.Segment(passageId), channelId, null, q, cancellationToken).ConfigureAwait(false);
            var root = doc.RootElement;
            return new QafContext
            {
                Passage = QafPassage.Read(root),
                Before = J.Array(root, "before").Select(QafPassage.Read).ToList(),
                After = J.Array(root, "after").Select(QafPassage.Read).ToList(),
                Footnotes = J.Str(root, "footnotes"),
            };
        }
    }
}
