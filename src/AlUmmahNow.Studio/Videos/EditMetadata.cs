using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AlUmmahNow.Studio.Videos;

/// <summary>
/// The video editor's rules, as web Studio's (components/videoEdit/edit-metadata.ts, shared-types
/// title-suggestion.ts, ThumbnailSelector's unsignedFrameUrl): tags, the stored category, placeholder titles and
/// a picked frame's address.
/// </summary>
public static partial class EditMetadata
{
    public const int MaxTagLength = 50;

    /// <summary>The longest Short, in seconds (shared-types SHORT_MAX_SECONDS).</summary>
    public const int ShortMaxSeconds = 180;

    /// <summary>Trim, collapse whitespace, at most 50 characters; "" for blank input.</summary>
    public static string NormalizeTag(string? input)
    {
        var tag = Whitespace().Replace((input ?? "").Trim(), " ");
        return tag.Length > MaxTagLength ? tag.Substring(0, MaxTagLength) : tag;
    }

    /// <summary>Tags as stored: each normalized, blanks dropped, the first of exact repeats kept.</summary>
    public static List<string> ParseTags(IEnumerable<string> raw)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var tags = new List<string>();
        foreach (var item in raw)
        {
            var tag = NormalizeTag(item);
            if (tag.Length > 0 && seen.Add(tag)) tags.Add(tag);
        }

        return tags;
    }

    /// <summary>Tags are an ordered list: any difference in order or content is a change.</summary>
    public static bool TagsChanged(IReadOnlyList<string> original, IReadOnlyList<string> current) =>
        original.Count != current.Count || original.Where((tag, i) => tag != current[i]).Any();

    /// <summary>A stored category is kept when it is category-shaped (admins add categories); "" otherwise.</summary>
    public static string ParseCategory(string? raw) => raw != null && CategorySlug().IsMatch(raw) ? raw : "";

    /// <summary>"untitled", "VID_20240101", a bare YouTube id… : a title nobody chose.</summary>
    public static bool IsPlaceholderTitle(string? value)
    {
        var title = (value ?? "").Trim();
        var id = title.StartsWith('#') ? title.Substring(1) : title;
        if (Generic().IsMatch(title) || LabelledId().IsMatch(title)) return true;
        if (!BareId().IsMatch(id)) return false;
        // A single ordinary 11-letter word is ambiguous: an id needs some id-like structure without a label
        return title != id || (!WordlikeId().IsMatch(id) && (IdMarks().IsMatch(id) || LowerThenUpper().IsMatch(id) || TwoUpperThenLower().IsMatch(id)));
    }

    /// <summary>Every title the video has (the original and each language's) is a placeholder, and it has one.</summary>
    public static bool HasOnlyPlaceholderTitles(string title, IEnumerable<string?> localized)
    {
        var titles = new[] { title }.Concat(localized).Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
        return titles.Count > 0 && titles.All(IsPlaceholderTitle);
    }

    /// <summary>
    /// The titles an accepted suggestion replaces, as the server compares them:
    /// <c>JSON.stringify([title ?? null, entries(titleLocalized) sorted by language])</c>.
    /// </summary>
    public static string PlaceholderSnapshot(string? title, IReadOnlyDictionary<string, string> localized)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            w.WriteStartArray();
            if (title == null) w.WriteNullValue();
            else w.WriteStringValue(title);
            w.WriteStartArray();
            foreach (var kv in localized.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                w.WriteStartArray();
                w.WriteStringValue(kv.Key);
                w.WriteStringValue(kv.Value);
                w.WriteEndArray();
            }

            w.WriteEndArray();
            w.WriteEndArray();
        }

        return Encoding.UTF8.GetString(ms.ToArray());
    }

    /// <summary>
    /// A picked frame is saved without its delivery token (the API signs the stored thumbnail again on read):
    /// no <c>/bcdn_token=…/</c> prefix, the <c>/priv/fNNNNNNNNNN.x/</c> part of a generated choice as <c>/priv/-/</c>,
    /// and no <c>token</c>, <c>expires</c> or <c>token_path</c> query.
    /// </summary>
    public static string UnsignedFrameUrl(string url)
    {
        var tokenPath = TokenPrefix().Match(url);
        var output = tokenPath.Success ? tokenPath.Groups[1].Value + "/" + tokenPath.Groups[2].Value : url;
        if (!Uri.TryCreate(output, UriKind.Absolute, out var uri)) return output;
        var path = uri.AbsolutePath;
        if (ChoicePath().IsMatch(path)) path = PrivSegment().Replace(path, "/priv/-", 1);
        var query = uri.Query.TrimStart('?');
        var kept = query.Length == 0
            ? new List<string>()
            : query.Split('&').Where(p =>
            {
                var key = Uri.UnescapeDataString(p.Split('=')[0]);
                return key != "token" && key != "expires" && key != "token_path";
            }).ToList();
        var builder = new StringBuilder(uri.Scheme).Append("://").Append(uri.Authority).Append(path);
        if (kept.Count > 0) builder.Append('?').Append(string.Join("&", kept));
        builder.Append(uri.Fragment);
        return builder.ToString();
    }

    /// <summary>The format choice as the editor shows it: <c>short</c>, <c>video</c> or <c>auto</c>.</summary>
    public static string FormatChoice(string? format) => format is "short" or "video" ? format : "auto";

    /// <summary>The comment setting as the editor shows it: <c>held</c>, <c>off</c> or <c>on</c>.</summary>
    public static string CommentChoice(string? setting) => setting is "held" or "off" ? setting : "on";

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();

    [GeneratedRegex("^[a-z][a-z0-9_]{1,39}$", RegexOptions.CultureInvariant)]
    private static partial Regex CategorySlug();

    [GeneratedRegex(@"^(?:untitled|بدون عنوان|(?:youtube[ _-]+)?video|(?:video[ _#-]*|(?:img|vid|mov)[ _-]+)?[0-9٠-٩۰-۹]+(?:[ _.:/T-]+[0-9٠-٩۰-۹]+)*Z?)\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Generic();

    [GeneratedRegex(@"^[A-Za-z0-9_-]{11}\z", RegexOptions.CultureInvariant)]
    private static partial Regex BareId();

    [GeneratedRegex(@"^[A-Z]?[a-z]{2,}(?:(?:[-_][A-Z]?[a-z]{2,})+|[0-9]{1,4})\z", RegexOptions.CultureInvariant)]
    private static partial Regex WordlikeId();

    [GeneratedRegex(@"^(?:(?:youtube|video)[ _#:-]+){1,2}#?[A-Za-z0-9_-]{11}\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LabelledId();

    [GeneratedRegex("[0-9_-]", RegexOptions.CultureInvariant)]
    private static partial Regex IdMarks();

    [GeneratedRegex("[a-z].*[A-Z]", RegexOptions.CultureInvariant)]
    private static partial Regex LowerThenUpper();

    [GeneratedRegex("[A-Z].*[A-Z].*[a-z]", RegexOptions.CultureInvariant)]
    private static partial Regex TwoUpperThenLower();

    [GeneratedRegex(@"^(https://[^/?#]+)/bcdn_token=[^/?#]*/(.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex TokenPrefix();

    [GeneratedRegex(@"^/priv/f[0-9]{10}\.[A-Za-z0-9_-]+/[^/]+/[^/]+/choice_[1-5]\.jpg\z", RegexOptions.CultureInvariant)]
    private static partial Regex ChoicePath();

    [GeneratedRegex("^/priv/[^/]+", RegexOptions.CultureInvariant)]
    private static partial Regex PrivSegment();
}
