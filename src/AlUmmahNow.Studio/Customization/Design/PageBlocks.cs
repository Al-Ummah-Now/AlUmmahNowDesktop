using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.Studio.Customization.Design;

/// <summary>
/// The Home tab's layout entries and the page-builder blocks a channel may use (web shared-types page-blocks.ts,
/// channel-design.ts and LayoutEditor.tsx). Entries stay JSON, as the API stores them, so a field the desktop
/// doesn't edit is kept as it is.
/// </summary>
public static class PageBlocks
{
    /// <summary>Up to 24 entries on the Home tab.</summary>
    public const int MaxLayout = 24;
    public const int MaxCardItems = 12;
    public const int MaxFaq = 30;
    public const int MaxStats = 12;
    public const int MaxHeroButtons = 2;

    /// <summary>The blocks a channel's Home tab may use, in the picker's order.</summary>
    public static readonly IReadOnlyList<string> Types = new[] { "hero", "markdown", "cardgrid", "cta", "quote", "faq", "stats", "video", "divider" };

    public static readonly IReadOnlyList<string> Aligns = new[] { "start", "center" };
    public static readonly IReadOnlyList<string> Widths = new[] { "content", "wide", "full" };
    public static readonly IReadOnlyList<string> Tones = new[] { "none", "soft", "raised", "accent", "night" };
    public static readonly IReadOnlyList<string> Spaces = new[] { "s", "m", "l" };

    /// <summary>A fresh block of each type (emptyPageBlock), after its id.</summary>
    private static readonly Dictionary<string, string> EmptyBodies = new()
    {
        ["hero"] = "\"type\":\"hero\",\"appearance\":{\"align\":\"center\",\"width\":\"full\",\"tone\":\"night\",\"space\":\"l\"},\"eyebrow\":\"\",\"title\":\"\",\"subtitle\":\"\",\"background\":\"gradient\",\"media_id\":null,\"alt\":\"\",\"height\":\"m\",\"buttons\":[]",
        ["markdown"] = "\"type\":\"markdown\",\"appearance\":{\"align\":\"start\",\"width\":\"content\",\"tone\":\"none\",\"space\":\"m\"},\"text\":\"\"",
        ["cardgrid"] = "\"type\":\"cardgrid\",\"appearance\":{\"align\":\"start\",\"width\":\"wide\",\"tone\":\"none\",\"space\":\"m\"},\"heading\":\"\",\"intro\":\"\",\"columns\":3,\"items\":[]",
        ["cta"] = "\"type\":\"cta\",\"appearance\":{\"align\":\"start\",\"width\":\"content\",\"tone\":\"accent\",\"space\":\"m\"},\"heading\":\"\",\"text\":\"\",\"label\":\"\",\"url\":\"\",\"tone\":\"primary\"",
        ["quote"] = "\"type\":\"quote\",\"appearance\":{\"align\":\"start\",\"width\":\"content\",\"tone\":\"none\",\"space\":\"m\"},\"variant\":\"quote\",\"text\":\"\",\"cite\":\"\"",
        ["faq"] = "\"type\":\"faq\",\"appearance\":{\"align\":\"start\",\"width\":\"content\",\"tone\":\"none\",\"space\":\"m\"},\"heading\":\"\",\"items\":[]",
        ["stats"] = "\"type\":\"stats\",\"appearance\":{\"align\":\"center\",\"width\":\"wide\",\"tone\":\"soft\",\"space\":\"m\"},\"heading\":\"\",\"variant\":\"features\",\"items\":[]",
        ["video"] = "\"type\":\"video\",\"appearance\":{\"align\":\"start\",\"width\":\"content\",\"tone\":\"none\",\"space\":\"m\"},\"kind\":\"video\",\"ref_id\":\"\",\"caption\":\"\"",
        ["divider"] = "\"type\":\"divider\",\"appearance\":{\"align\":\"center\",\"width\":\"content\",\"tone\":\"none\",\"space\":\"m\"},\"style_kind\":\"line\",\"size\":\"m\"",
    };

    /// <summary>Which style options the editor offers for a type (STYLE_OPTIONS); the rest stay at the default.</summary>
    private static readonly Dictionary<string, string[]> StyleOffered = new()
    {
        ["hero"] = new[] { "align", "width", "space" },
        ["markdown"] = new[] { "align", "width", "tone", "space" },
        ["cardgrid"] = new[] { "align", "width", "tone", "space" },
        ["cta"] = new[] { "align", "width", "tone", "space" },
        ["quote"] = new[] { "align", "width", "tone", "space" },
        ["faq"] = new[] { "width", "tone", "space" },
        ["video"] = new[] { "width", "space" },
        ["stats"] = new[] { "align", "width", "tone", "space" },
        ["divider"] = new[] { "width", "space" },
    };

    private static readonly Regex RefId = new("^[A-Za-z0-9_-]{1,128}$", RegexOptions.CultureInvariant);
    private static readonly Regex FeaturedPath = new(@"/(video|watch|playlist|playlists)/([^/]+)/?$", RegexOptions.CultureInvariant);
    private static readonly Regex Https = new(@"^https://[^\s/$.?#].[^\s]*$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    private static readonly Regex MarkdownMarks = new("[#*_>`]", RegexOptions.CultureInvariant);

    /// <summary>The block type's name key (blockHero …).</summary>
    public static string NameKey(string type) => "studio.design.block." + type;

    /// <summary>A new block id: "b" and 12 hex digits (web newBlockId).</summary>
    public static string NewBlockId() => "b" + Guid.NewGuid().ToString("N").Substring(0, 12);

    /// <summary>A fresh, empty block of <paramref name="type"/> (the editor's starting values).</summary>
    public static JsonObject Empty(string type, string id) =>
        (JsonObject)JsonNode.Parse("{\"id\":" + JsonValue.Create(id).ToJsonString() + "," + EmptyBodies[type] + "}")!;

    public static IReadOnlyList<string> StyleOptions(string type) => StyleOffered.TryGetValue(type, out var o) ? o : Array.Empty<string>();

    /// <summary>The block's style (appearance), or the type's default.</summary>
    public static JsonObject Style(JsonObject block) =>
        block["appearance"] is JsonObject st ? st : (JsonObject)Empty(Str(block, "type"), "x")["appearance"]!.DeepClone();

    public static string Str(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    public static JsonArray Items(JsonObject o, string key) => o[key] as JsonArray ?? new JsonArray();

    /// <summary>True when the block has what it needs to show on the site.</summary>
    public static bool IsComplete(JsonObject b)
    {
        var items = Items(b, "items").OfType<JsonObject>().ToList();
        return Str(b, "type") switch
        {
            "hero" => (Str(b, "title") != "" || Str(b, "subtitle") != "") && (Str(b, "background") != "image" || b["media_id"] != null),
            "markdown" => Str(b, "text").Trim() != "",
            "cardgrid" => items.Any(x => Str(x, "title") != ""),
            "cta" => Str(b, "label") != "" && Str(b, "url") != "",
            "quote" => Str(b, "text") != "",
            "faq" => items.Any(x => Str(x, "q") != "" && Str(x, "a") != ""),
            "stats" => items.Any(x => Str(x, "label") != ""),
            "video" => Str(b, "ref_id") != "",
            _ => true,
        };
    }

    /// <summary>A block's own words, for its line in the list.</summary>
    public static string Snippet(JsonObject b)
    {
        foreach (var k in new[] { "title", "heading", "text", "label", "caption", "ref_id" })
        {
            var v = Str(b, k);
            if (v.Trim().Length == 0) continue;
            var plain = MarkdownMarks.Replace(v, "").Trim();
            return plain.Length > 120 ? plain.Substring(0, 120) : plain;
        }

        return "";
    }

    /// <summary>Empty, or an https:// address (the web's check before the server's).</summary>
    public static bool HttpsOk(string url) => url.Length == 0 || Https.IsMatch(url);

    /// <summary>A pasted link to a video or playlist on this site, or a bare id; null when it is neither.</summary>
    public static (string? Kind, string Id)? ParseFeatured(string input)
    {
        var value = input.Trim();
        if (RefId.IsMatch(value)) return (null, value);
        if (!value.Contains("://", StringComparison.Ordinal) || !Uri.TryCreate(value, UriKind.Absolute, out var url)) return null;
        var query = SectionRules.Query(url.Query);
        var v = query.GetValueOrDefault("v") ?? query.GetValueOrDefault("list");
        if (v != null && RefId.IsMatch(v)) return (query.ContainsKey("list") && !query.ContainsKey("v") ? "playlist" : "video", v);
        var m = FeaturedPath.Match(url.AbsolutePath);
        if (m.Success)
        {
            string id;
            try
            {
                id = Uri.UnescapeDataString(m.Groups[2].Value);
            }
            catch (UriFormatException)
            {
                return null;
            }

            if (RefId.IsMatch(id)) return (m.Groups[1].Value.StartsWith("playlist", StringComparison.Ordinal) ? "playlist" : "video", id);
        }

        return null;
    }

    public static bool IsSection(JsonObject e) => Str(e, "kind") == "section";

    public static JsonObject? BlockOf(JsonObject e) => Str(e, "kind") == "block" ? e["block"] as JsonObject : null;

    public static string EntryId(JsonObject e) => IsSection(e) ? Str(e, "id") : BlockOf(e) is { } b ? Str(b, "id") : "";

    public static JsonObject SectionEntry(string id, string sectionId) => new() { ["kind"] = "section", ["id"] = id, ["sectionId"] = sectionId };

    public static JsonObject BlockEntry(JsonObject block) => new() { ["kind"] = "block", ["block"] = block };

    /// <summary>The Home tab as stored sections, as layout entries (s-1, s-2 …), in their order.</summary>
    public static List<JsonObject> FromSections(IReadOnlyList<ChannelSection> sections) => sections
        .Select((s, i) => (s, i))
        .OrderBy(x => x.s.Position)
        .ThenBy(x => x.i)
        .Take(MaxLayout)
        .Select((x, i) => SectionEntry("s-" + (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), x.s.Id))
        .ToList();

    /// <summary>The entries the editor shows: the layout (or the sections as they are), then any section it doesn't name.</summary>
    public static List<JsonObject> Shown(IReadOnlyList<JsonObject>? layout, IReadOnlyList<ChannelSection> sections)
    {
        var entries = layout != null ? layout.Select(e => (JsonObject)e.DeepClone()).ToList() : FromSections(sections);
        var named = new HashSet<string>(entries.Where(IsSection).Select(e => Str(e, "sectionId")), StringComparer.Ordinal);
        var used = new HashSet<string>(entries.Select(EntryId), StringComparer.Ordinal);
        var n = entries.Count;
        foreach (var s in sections)
        {
            if (named.Contains(s.Id)) continue;
            string id;
            do id = "s-" + (++n).ToString(System.Globalization.CultureInfo.InvariantCulture);
            while (used.Contains(id));
            used.Add(id);
            entries.Add(SectionEntry(id, s.Id));
        }

        return entries;
    }
}
