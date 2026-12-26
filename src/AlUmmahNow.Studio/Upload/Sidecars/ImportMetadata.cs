using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AlUmmahNow.Studio.Videos;

namespace AlUmmahNow.Studio.Upload;

/// <summary>
/// A video's metadata for the upload, merged from its CSV row, <c>name.info.json</c>, and <c>name.json</c>: the same
/// columns and keys as the Tools importer (AlUmmahNowTools ToolsCore/Import/ImportMetadata.cs), so one folder works in
/// both apps. Keep the two in step.
/// </summary>
public sealed record ImportMetadata
{
    /// <summary>A language code as a caption file name or the metadata gives it (<c>ar</c>, <c>en</c>, <c>pt-br</c>).</summary>
    internal static readonly System.Text.RegularExpressions.Regex LanguagePattern =
        new("^[a-z]{2,3}(-[a-z0-9]{2,8})*$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    public static readonly IReadOnlyList<string> Visibilities = new[] { "public", "unlisted", "private" };

    public string? TitleEn { get; init; }
    public string? TitleAr { get; init; }
    public string? DescriptionEn { get; init; }
    public string? DescriptionAr { get; init; }
    public IReadOnlyList<string> Tags { get; init; } = Array.Empty<string>();
    public string? Category { get; init; }
    /// <summary>public, unlisted or private; null keeps the server's default</summary>
    public string? Visibility { get; init; }
    /// <summary>ISO 8601 (UTC)</summary>
    public string? PublishAt { get; init; }
    public string? PlaylistId { get; init; }
    /// <summary>The spoken language, also the language of a caption file named without one (<c>name.srt</c>)</summary>
    public string? Language { get; init; }
    /// <summary>The file name without its extension, the title when no other is given</summary>
    public string FallbackTitle { get; init; } = "";

    /// <summary>The Arabic title came from a stronger file than the English one, so it is the video's <see cref="Title"/>.</summary>
    public bool ArabicTitleFirst { get; init; }
    /// <summary>The same for the <see cref="Description"/>.</summary>
    public bool ArabicDescriptionFirst { get; init; }

    [JsonIgnore] public string Title => (ArabicTitleFirst ? FirstText(TitleAr, TitleEn) : FirstText(TitleEn, TitleAr)) ?? FallbackTitle;
    [JsonIgnore] public string? Description => ArabicDescriptionFirst ? FirstText(DescriptionAr, DescriptionEn) : FirstText(DescriptionEn, DescriptionAr);

    /// <summary>
    /// The values of <paramref name="over"/> where it has one, else these. A title or description it has in one language
    /// only joins the other language's from here, and is the one shown first.
    /// </summary>
    public ImportMetadata Merge(ImportMetadata? over)
    {
        if (over is null) return this;
        var title = MergeTexts((TitleEn, TitleAr, ArabicTitleFirst), (over.TitleEn, over.TitleAr, over.ArabicTitleFirst));
        // A name such as "video 12" is no title in the other language once another file gives a real one
        if ((over.TitleEn is null) != (over.TitleAr is null) && title is { En: { } en, Ar: { } ar } && EditMetadata.IsPlaceholderTitle(en) != EditMetadata.IsPlaceholderTitle(ar))
            title = EditMetadata.IsPlaceholderTitle(en) ? (null, ar, false) : (en, null, false);
        var description = MergeTexts((DescriptionEn, DescriptionAr, ArabicDescriptionFirst), (over.DescriptionEn, over.DescriptionAr, over.ArabicDescriptionFirst));
        return this with
        {
            TitleEn = title.En,
            TitleAr = title.Ar,
            ArabicTitleFirst = title.ArabicFirst,
            DescriptionEn = description.En,
            DescriptionAr = description.Ar,
            ArabicDescriptionFirst = description.ArabicFirst,
            Tags = over.Tags.Count > 0 ? over.Tags : Tags,
            Category = over.Category ?? Category,
            Visibility = over.Visibility ?? Visibility,
            PublishAt = over.PublishAt ?? PublishAt,
            PlaylistId = over.PlaylistId ?? PlaylistId,
            Language = over.Language ?? Language,
        };
    }

    private static (string? En, string? Ar, bool ArabicFirst) MergeTexts(
        (string? En, string? Ar, bool ArabicFirst) under, (string? En, string? Ar, bool ArabicFirst) over)
    {
        var (en, ar) = (over.En ?? under.En, over.Ar ?? under.Ar);
        var arabicFirst = over.En is not null ? over.ArabicFirst : over.Ar is not null || under.ArabicFirst;
        return (en, ar, arabicFirst && en is not null && ar is not null);
    }

    /// <summary>
    /// A text given without its language, in the field its letters say (<see cref="CaptionLanguageDetector.FieldLanguage"/>).
    /// <paramref name="en"/> and <paramref name="ar"/>, given with their language, always stay as written.
    /// </summary>
    internal static (string? En, string? Ar) ByLanguage(string? text, string? language, string? en = null, string? ar = null) =>
        Text(text) is not { } plain ? (en, ar)
        : CaptionLanguageDetector.FieldLanguage(plain, language) == "ar" ? (en, ar ?? plain)
        : (en ?? plain, ar);

    private static string? FirstText(params string?[] values) => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();

    internal static string? Text(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim();

    internal static IReadOnlyList<string> SplitTags(string? v) => string.IsNullOrWhiteSpace(v)
        ? Array.Empty<string>()
        : v.Split(new[] { ',', '،', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    internal static string? Visible(string? v)
    {
        var t = Text(v)?.ToLowerInvariant();
        return t is not null && Visibilities.Contains(t) ? t : null;
    }

    internal static string? Date(string? v)
    {
        var t = Text(v);
        if (t is null) return null;
        return DateTimeOffset.TryParse(t, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d)
            ? d.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture)
            : null;
    }

    internal static string? LanguageCode(string? v)
    {
        var t = Text(v)?.Replace('_', '-').ToLowerInvariant();
        return t is { Length: <= 35 } && LanguagePattern.IsMatch(t) ? t : null;
    }
    internal static string BaseLanguage(string tag) => tag.Split('-', '_')[0].ToLowerInvariant();

    internal static string? TranslationSource(IEnumerable<string> tracks, IReadOnlyList<string> siteLanguages) =>
        siteLanguages.SelectMany(language => tracks.Where(tag => BaseLanguage(tag) == language)
            .OrderByDescending(tag => tag.EndsWith("-orig", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(tag => tag == language)
            .ThenBy(tag => tag, StringComparer.Ordinal)).FirstOrDefault();

}

/// <summary>
/// Reads <c>name.json</c>: flat keys (<c>title</c>, <c>titleAr</c>, …) or per-language objects (<c>title: { en, ar }</c>).
/// A plain <c>title</c> or <c>description</c> goes into the language it is written in.
/// </summary>
public static class MetadataJson
{
    /// <exception cref="FormatException">The file is not a JSON object.</exception>
    public static ImportMetadata Parse(string json)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        }
        catch (JsonException ex)
        {
            throw new FormatException(ex.Message, ex);
        }
        using var parsed = document;
        var root = parsed.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new FormatException("The metadata file is not a JSON object");

        string? Str(params string[] names)
        {
            foreach (var n in names)
            {
                foreach (var p in root.EnumerateObject())
                {
                    if (!string.Equals(p.Name, n, StringComparison.OrdinalIgnoreCase)) continue;
                    if (p.Value.ValueKind == JsonValueKind.String) return ImportMetadata.Text(p.Value.GetString());
                    if (p.Value.ValueKind == JsonValueKind.Number) return p.Value.GetRawText();
                }
            }
            return null;
        }
        string? PerLanguage(string name, string language)
        {
            foreach (var p in root.EnumerateObject())
            {
                if (!string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase) || p.Value.ValueKind != JsonValueKind.Object) continue;
                foreach (var l in p.Value.EnumerateObject())
                {
                    if (string.Equals(l.Name, language, StringComparison.OrdinalIgnoreCase) && l.Value.ValueKind == JsonValueKind.String) return ImportMetadata.Text(l.Value.GetString());
                }
            }
            return null;
        }
        IReadOnlyList<string> Tags()
        {
            foreach (var p in root.EnumerateObject())
            {
                if (!string.Equals(p.Name, "tags", StringComparison.OrdinalIgnoreCase)) continue;
                if (p.Value.ValueKind == JsonValueKind.String) return ImportMetadata.SplitTags(p.Value.GetString());
                if (p.Value.ValueKind == JsonValueKind.Array)
                {
                    return p.Value.EnumerateArray().Where(t => t.ValueKind == JsonValueKind.String).Select(t => t.GetString()!.Trim()).Where(t => t.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                }
            }
            return Array.Empty<string>();
        }

        var language = ImportMetadata.LanguageCode(Str("language", "lang"));
        var title = ImportMetadata.ByLanguage(Str("title"), language,
            PerLanguage("title", "en") ?? Str("titleEn", "title_en"), PerLanguage("title", "ar") ?? Str("titleAr", "title_ar"));
        var description = ImportMetadata.ByLanguage(Str("description"), language,
            PerLanguage("description", "en") ?? Str("descriptionEn", "description_en"), PerLanguage("description", "ar") ?? Str("descriptionAr", "description_ar"));
        return new ImportMetadata
        {
            TitleEn = title.En,
            TitleAr = title.Ar,
            DescriptionEn = description.En,
            DescriptionAr = description.Ar,
            Tags = Tags(),
            Category = Str("category"),
            Visibility = ImportMetadata.Visible(Str("visibility")),
            PublishAt = ImportMetadata.Date(Str("publishAt", "publish_at", "publishDate", "publish_date")),
            PlaylistId = Str("playlistId", "playlist_id", "playlist"),
            Language = language,
        };
    }
}

/// <summary>
/// One CSV for a folder: a header row, then a row per video, matched on its <c>file</c> column (the file name, with
/// or without its extension). Columns, in any order and case: file, title, title_en, title_ar, description,
/// description_en, description_ar, tags, category, visibility, publish_at, playlist, language. A plain title or
/// description goes into the language it is written in.
/// </summary>
public sealed class MetadataCsv
{
    private readonly Dictionary<string, ImportMetadata> _rows = new(StringComparer.OrdinalIgnoreCase);

    private MetadataCsv() { }

    public int Count => _rows.Count;

    /// <summary>The row of a video file, by its name or its name without the extension.</summary>
    public ImportMetadata? For(string fileName) =>
        _rows.TryGetValue(fileName, out var m) || _rows.TryGetValue(Path.GetFileNameWithoutExtension(fileName), out m) ? m : null;

    /// <exception cref="FormatException">No header with a <c>file</c> column.</exception>
    public static MetadataCsv Parse(string text)
    {
        var rows = ReadRows(text);
        if (rows.Count == 0) throw new FormatException("The CSV file is empty");
        var header = rows[0].Select(h => h.Trim().TrimStart('﻿').ToLowerInvariant().Replace(' ', '_')).ToArray();
        int Col(params string[] names) => Array.FindIndex(header, h => names.Contains(h));
        var file = Col("file", "filename", "file_name");
        if (file < 0) throw new FormatException("The CSV file has no \"file\" column");
        var title = Col("title");
        var titleEn = Col("title_en");
        var titleAr = Col("title_ar");
        var desc = Col("description");
        var descEn = Col("description_en");
        var descAr = Col("description_ar");
        var tags = Col("tags");
        var category = Col("category");
        var visibility = Col("visibility");
        var publish = Col("publish_at", "publishat", "publish_date", "publish");
        var playlist = Col("playlist", "playlist_id", "playlistid");
        var language = Col("language", "lang");

        var csv = new MetadataCsv();
        foreach (var row in rows.Skip(1))
        {
            string? Cell(int i) => i >= 0 && i < row.Count ? ImportMetadata.Text(row[i]) : null;
            var name = Cell(file);
            if (name is null) continue;
            var spoken = ImportMetadata.LanguageCode(Cell(language));
            var titles = ImportMetadata.ByLanguage(Cell(title), spoken, Cell(titleEn), Cell(titleAr));
            var descriptions = ImportMetadata.ByLanguage(Cell(desc), spoken, Cell(descEn), Cell(descAr));
            csv._rows[name] = new ImportMetadata
            {
                TitleEn = titles.En,
                TitleAr = titles.Ar,
                DescriptionEn = descriptions.En,
                DescriptionAr = descriptions.Ar,
                Tags = ImportMetadata.SplitTags(Cell(tags)),
                Category = Cell(category),
                Visibility = ImportMetadata.Visible(Cell(visibility)),
                PublishAt = ImportMetadata.Date(Cell(publish)),
                PlaylistId = Cell(playlist),
                Language = spoken,
            };
        }
        return csv;
    }

    /// <summary>RFC 4180: commas, quoted fields with doubled quotes, line breaks inside quotes.</summary>
    internal static List<List<string>> ReadRows(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var cell = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c == '"' && i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                else if (c == '"') quoted = false;
                else cell.Append(c);
                continue;
            }
            switch (c)
            {
                case '"' when cell.Length == 0: quoted = true; break;
                case ',': row.Add(cell.ToString()); cell.Clear(); break;
                case '\r': break;
                case '\n':
                    row.Add(cell.ToString()); cell.Clear();
                    if (row.Count > 1 || row[0].Length > 0) rows.Add(row);
                    row = new List<string>();
                    break;
                default: cell.Append(c); break;
            }
        }
        row.Add(cell.ToString());
        if (row.Count > 1 || row[0].Length > 0) rows.Add(row);
        return rows;
    }
}
