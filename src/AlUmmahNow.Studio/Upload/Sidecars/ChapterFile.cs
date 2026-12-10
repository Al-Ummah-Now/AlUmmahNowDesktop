using System.Globalization;
using System.Text;
using System.Text.Json;

namespace AlUmmahNow.Studio.Upload;

/// <summary>Chapters sent with the upload (the Tools importer's ChapterFile): the text file as it is, or a JSON list turned into the same lines.</summary>
public static class ChapterFile
{
    /// <summary>
    /// The chapter lines (<c>0:00 Introduction</c>). A JSON file is a list, or <c>{ "chapters": [...] }</c>, of
    /// <c>{ "start": "1:05" | 65, "title": "…" }</c> (also <c>time</c>, <c>startTime</c>, <c>name</c>).
    /// </summary>
    /// <exception cref="FormatException">The JSON is not a chapter list.</exception>
    public static string Read(string path) => Parse(path, File.ReadAllText(path, Encoding.UTF8));

    /// <param name="path">For its extension: JSON or text.</param>
    public static string Parse(string path, string text)
    {
        return Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase) ? FromJson(text) : text.Trim();
    }

    public static string FromJson(string json)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException ex)
        {
            throw new FormatException(ex.Message, ex);
        }
        using var parsed = document;
        var root = parsed.RootElement;
        if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("chapters", out var inner)) root = inner;
        if (root.ValueKind != JsonValueKind.Array) throw new FormatException("The chapters file is not a list");
        var lines = new List<string>();
        foreach (var c in root.EnumerateArray())
        {
            if (c.ValueKind != JsonValueKind.Object) throw new FormatException("Each chapter needs a start and a title");
            var start = Seconds(Get(c, "start", "time", "startTime"));
            if (Get(c, "end", "endTime") is { } end && Seconds(end) == null)
                throw new FormatException("Invalid chapter end time");
            var title = Get(c, "title", "name") is { ValueKind: JsonValueKind.String } t ? t.GetString()?.Trim() : null;
            if (start is null || string.IsNullOrEmpty(title)) throw new FormatException("Each chapter needs a start and a title");
            lines.Add($"{Stamp(start.Value)} {title}");
        }
        if (lines.Count == 0) throw new FormatException("The chapters file is empty");
        return string.Join("\n", lines);
    }

    private static JsonElement? Get(JsonElement o, params string[] names)
    {
        foreach (var p in o.EnumerateObject())
        {
            if (names.Any(n => string.Equals(n, p.Name, StringComparison.OrdinalIgnoreCase))) return p.Value;
        }
        return null;
    }

    private static double? Seconds(JsonElement? v)
    {
        if (v is null) return null;
        if (v.Value.ValueKind == JsonValueKind.Number) return ValidSeconds(v.Value.GetDouble());
        if (v.Value.ValueKind != JsonValueKind.String) return null;
        var parts = v.Value.GetString()!.Trim().Split(':');
        if (parts.Length is < 1 or > 3) return null;
        double total = 0;
        foreach (var p in parts)
        {
            if (!double.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) || n < 0) return null;
            total = total * 60 + n;
        }
        return ValidSeconds(total);
    }

    private static double? ValidSeconds(double seconds) =>
        double.IsFinite(seconds) && seconds >= 0 && seconds < TimeSpan.MaxValue.TotalSeconds ? seconds : null;

    internal static string Stamp(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Floor(seconds));
        return t.TotalHours >= 1
            ? string.Create(CultureInfo.InvariantCulture, $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}")
            : string.Create(CultureInfo.InvariantCulture, $"{t.Minutes}:{t.Seconds:00}");
    }
}
