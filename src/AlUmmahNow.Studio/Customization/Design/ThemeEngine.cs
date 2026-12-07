using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AlUmmahNow.Studio.Customization.Design;

/// <summary>An ordered string map (JS object order matters to the derivation: the first role with a colour wins).</summary>
public sealed class OrderedStrings
{
    private readonly List<string> _keys = new();
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);

    public IReadOnlyList<string> Keys => _keys;

    public string? this[string key]
    {
        get => _values.TryGetValue(key, out var v) ? v : null;
        set
        {
            if (value == null) return;
            if (!_values.ContainsKey(key)) _keys.Add(key);
            _values[key] = value;
        }
    }

    public OrderedStrings Clone()
    {
        var copy = new OrderedStrings();
        foreach (var k in _keys) copy[k] = _values[k];
        return copy;
    }

    public static OrderedStrings From(JsonElement e)
    {
        var map = new OrderedStrings();
        if (e.ValueKind != JsonValueKind.Object) return map;
        foreach (var p in e.EnumerateObject())
        {
            if (p.Value.ValueKind == JsonValueKind.String) map[p.Name] = p.Value.GetString()!;
        }

        return map;
    }
}

/// <summary>
/// The colours of a theme package (web @al-ummah/theme-packages ThemePackage: tokens.brand, tokens.color, components.*.colors),
/// all the channel-colour derivation reads.
/// </summary>
public sealed class ThemePackage
{
    public string Id { get; init; } = "";
    public string Version { get; init; } = "";
    public OrderedStrings Brand { get; init; } = new();

    /// <summary>light and dark: role → value (#rrggbb or {color.x} / {brand.x}).</summary>
    public Dictionary<string, OrderedStrings> Color { get; init; } = new();

    /// <summary>Sections with colours, in the package's order.</summary>
    public List<string> Sections { get; init; } = new();

    /// <summary>section → mode → part → value.</summary>
    public Dictionary<string, Dictionary<string, OrderedStrings>> Components { get; init; } = new();

    public ThemePackage Clone() => new()
    {
        Id = Id,
        Version = Version,
        Brand = Brand.Clone(),
        Color = Color.ToDictionary(kv => kv.Key, kv => kv.Value.Clone()),
        Sections = Sections.ToList(),
        Components = Components.ToDictionary(kv => kv.Key, kv => kv.Value.ToDictionary(m => m.Key, m => m.Value.Clone())),
    };

    /// <summary>The compact form tools/theme-data.mjs writes.</summary>
    internal static ThemePackage FromData(JsonElement e)
    {
        var pkg = new ThemePackage
        {
            Id = e.GetProperty("id").GetString() ?? "",
            Version = e.GetProperty("version").GetString() ?? "",
            Brand = OrderedStrings.From(e.GetProperty("brand")),
        };
        foreach (var mode in ThemeEngine.Modes) pkg.Color[mode] = OrderedStrings.From(e.GetProperty("color").GetProperty(mode));
        foreach (var section in e.GetProperty("components").EnumerateObject()) pkg.AddSection(section.Name, section.Value);
        return pkg;
    }

    /// <summary>An installed package's theme.json; null when it isn't one.</summary>
    public static ThemePackage? FromThemeJson(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var e = doc.RootElement;
            if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty("tokens", out var tokens) || tokens.ValueKind != JsonValueKind.Object) return null;
            if (!tokens.TryGetProperty("color", out var color) || color.ValueKind != JsonValueKind.Object) return null;
            var pkg = new ThemePackage
            {
                Id = e.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String ? id.GetString()! : "",
                Version = e.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "",
                Brand = tokens.TryGetProperty("brand", out var brand) ? OrderedStrings.From(brand) : new OrderedStrings(),
            };
            foreach (var mode in ThemeEngine.Modes) pkg.Color[mode] = color.TryGetProperty(mode, out var m) ? OrderedStrings.From(m) : new OrderedStrings();
            if (e.TryGetProperty("components", out var components) && components.ValueKind == JsonValueKind.Object)
            {
                foreach (var section in components.EnumerateObject())
                {
                    if (section.Value.ValueKind == JsonValueKind.Object && section.Value.TryGetProperty("colors", out var colors) && colors.ValueKind == JsonValueKind.Object)
                    {
                        pkg.AddSection(section.Name, colors);
                    }
                }
            }

            ThemeEngine.ResolvedColors(pkg); // every role and part must resolve
            return pkg;
        }
        catch (Exception e) when (e is JsonException or ThemeException or InvalidOperationException or KeyNotFoundException)
        {
            return null;
        }
    }

    private void AddSection(string name, JsonElement colors)
    {
        if (colors.ValueKind != JsonValueKind.Object || Components.ContainsKey(name)) return;
        Sections.Add(name);
        Components[name] = ThemeEngine.Modes.Where(m => colors.TryGetProperty(m, out _)).ToDictionary(m => m, m => OrderedStrings.From(colors.GetProperty(m)));
    }
}

public sealed class ThemeException : Exception
{
    public ThemeException(string message) : base(message) { }
}

/// <summary>One mode's colours, every role and component part as #rrggbb.</summary>
public sealed record ResolvedMode(IReadOnlyDictionary<string, string> Roles, IReadOnlyDictionary<string, string> Parts);

/// <summary>A checked pair: fg on bg is <see cref="Ratio"/>:1 and needs <see cref="Min"/>:1.</summary>
public sealed record ContrastCheck(string Fg, string Bg, double Ratio, double Min);

/// <summary>The few colours apps use, per mode.</summary>
public sealed record AccentTokens(string Primary, string OnPrimary, string Link, string Indicator, string FocusRing, string Accent);

/// <summary>The channel colour on a theme (web ChannelAccent, without the CSS variables the desktop doesn't use).</summary>
public sealed class ChannelAccent
{
    public Dictionary<string, AccentTokens> Tokens { get; } = new();
    public Dictionary<string, IReadOnlyList<ContrastCheck>> Checks { get; } = new();

    /// <summary>Modes whose colours were moved for readability.</summary>
    public List<string> Clamped { get; } = new();

    /// <summary>Modes the channel colour could not be applied to (the theme's own colours are used).</summary>
    public List<string> FellBack { get; } = new();
}

/// <summary>
/// The web theme library's channel-colour derivation (packages/theme-packages: contrast.ts, compile.ts resolvedColors,
/// validate.ts contrastIssues, channel-accent.ts deriveChannelAccent), so Studio's preview shows what the publish job ships.
/// The base roles, parts and built-in packages are tools/theme-data.mjs's output.
/// </summary>
public static class ThemeEngine
{
    public static readonly string[] Modes = { "light", "dark" };

    public const double AaText = 4.5;
    public const double AaNonText = 3;

    public static readonly string[] AccentRoles =
    {
        "primary", "onPrimary", "primaryHover", "onPrimaryHover", "primaryPressed", "onPrimaryPressed",
        "primaryEdge", "primarySheen", "link", "accent", "focusRing", "focusGlow",
    };

    /// <summary>Platform chrome: never repainted (CD-D7).</summary>
    public static readonly HashSet<string> ChromeSections = new(StringComparer.Ordinal) { "header", "drawer", "menu", "sidebar", "upload", "footer" };

    private static readonly Dictionary<string, Dictionary<string, string>> AccentParts = new()
    {
        ["tabs"] = new() { ["activeText"] = "link", ["indicator"] = "primaryEdge" },
        ["link"] = new() { ["text"] = "link" },
        ["player"] = new() { ["progress"] = "primaryEdge" },
        ["input"] = new() { ["checkOn"] = "primaryEdge", ["switchOn"] = "primaryEdge", ["focusRing"] = "focusRing" },
    };

    private static readonly HashSet<string> UnsafeKeys = new(StringComparer.Ordinal) { "__proto__", "constructor", "prototype" };
    private static readonly Regex Hex = new("^#[0-9a-f]{6}$", RegexOptions.CultureInvariant);
    private static readonly Regex Reference = new(@"^\{(color|brand)\.([a-zA-Z0-9]+)\}$", RegexOptions.CultureInvariant);
    private static readonly Regex ColorReference = new(@"^\{color\.([a-zA-Z0-9]+)\}$", RegexOptions.CultureInvariant);
    private static readonly Regex BrandReference = new(@"^\{brand\.([a-zA-Z0-9]+)\}$", RegexOptions.CultureInvariant);
    private static readonly Regex RolePath = new(@"^tokens\.color\.(light|dark)\.([a-zA-Z0-9]+)$", RegexOptions.CultureInvariant);
    private static readonly Regex PartPath = new(@"^components\.([a-zA-Z0-9]+)\.colors\.(light|dark)\.([a-zA-Z0-9]+)$", RegexOptions.CultureInvariant);

    private sealed record Role(string Name, string Kind, string? On);

    private static readonly Lazy<Data> Base = new(LoadData);

    private sealed class Data
    {
        public List<Role> Roles { get; } = new();
        public List<string> Parts { get; } = new();
        public List<(string Fg, string Bg, double Min)> Pairs { get; } = new();

        /// <summary>Component parts group → section (button.primary → buttonPrimary), first wins.</summary>
        public Dictionary<string, string> SectionOfGroup { get; } = new(StringComparer.Ordinal);
        public List<(string Id, string Version, string Kind, string NameEn, string NameAr)> Themes { get; } = new();
        public Dictionary<string, ThemePackage> Packages { get; } = new(StringComparer.Ordinal);
    }

    private static Data LoadData()
    {
        using var stream = typeof(ThemeEngine).Assembly.GetManifestResourceStream("studio/design/theme-data.json")
            ?? throw new InvalidOperationException("studio/design/theme-data.json is not embedded");
        using var doc = JsonDocument.Parse(stream);
        var root = doc.RootElement;
        var data = new Data();
        foreach (var r in root.GetProperty("roles").EnumerateArray())
        {
            data.Roles.Add(new Role(r.GetProperty("name").GetString()!, r.GetProperty("role").GetString()!, r.TryGetProperty("on", out var on) ? on.GetString() : null));
        }

        foreach (var p in root.GetProperty("parts").EnumerateArray()) data.Parts.Add(p.GetString()!);
        foreach (var p in root.GetProperty("componentPairs").EnumerateArray())
        {
            data.Pairs.Add((p[0].GetString()!, p[1].GetString()!, p[2].GetDouble()));
        }

        foreach (var s in root.GetProperty("componentParts").EnumerateObject())
        {
            if (s.Value.ValueKind == JsonValueKind.String) data.SectionOfGroup.TryAdd(s.Value.GetString()!, s.Name);
        }

        foreach (var t in root.GetProperty("themes").EnumerateArray())
        {
            var name = t.GetProperty("name");
            data.Themes.Add((t.GetProperty("id").GetString()!, t.GetProperty("version").GetString()!, t.GetProperty("kind").GetString()!, name.GetProperty("en").GetString()!, name.GetProperty("ar").GetString()!));
        }

        foreach (var p in root.GetProperty("packages").EnumerateObject()) data.Packages[p.Name] = ThemePackage.FromData(p.Value);
        return data;
    }

    /// <summary>A built-in package (they ship with every app), or null.</summary>
    public static ThemePackage? BuiltIn(string id) => Base.Value.Packages.TryGetValue(id, out var p) ? p : null;

    /// <summary>The built-in themes' ids, in the library's order.</summary>
    public static IReadOnlyList<string> BuiltInIds => Base.Value.Themes.Select(t => t.Id).ToList();

    /// <summary>The surface roles (what text sits on), in the base order.</summary>
    public static IReadOnlyList<string> SurfaceRoles => Base.Value.Roles.Where(r => r.Kind == "surface").Select(r => r.Name).ToList();

    // ---------------------------------------------------------------- contrast (WCAG 2.1)

    private static double Channel(int c)
    {
        var v = c / 255.0;
        return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
    }

    public static double Luminance(string hex)
    {
        var r = Channel(Convert.ToInt32(hex.Substring(1, 2), 16));
        var g = Channel(Convert.ToInt32(hex.Substring(3, 2), 16));
        var b = Channel(Convert.ToInt32(hex.Substring(5, 2), 16));
        return 0.2126 * r + 0.7152 * g + 0.0722 * b;
    }

    public static double ContrastRatio(string a, string b)
    {
        var la = Luminance(a);
        var lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    // ---------------------------------------------------------------- OKLCH (Björn Ottosson's OKLab)

    public readonly record struct Oklch(double L, double C, double H);

    private static double ToLinear(double c) => c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
    private static double ToGamma(double c) => c <= 0.0031308 ? 12.92 * c : 1.055 * Math.Pow(c, 1 / 2.4) - 0.055;

    /// <summary>JS Math.round for the non-negative values here.</summary>
    private static int Round(double x) => (int)Math.Floor(x + 0.5);

    private static string RgbToHex(double r, double g, double b)
    {
        static string Part(double c) => Round(Math.Min(1, Math.Max(0, c)) * 255).ToString("x2", System.Globalization.CultureInfo.InvariantCulture);
        return "#" + Part(r) + Part(g) + Part(b);
    }

    public static Oklch HexToOklch(string hex)
    {
        var r = ToLinear(Convert.ToInt32(hex.Substring(1, 2), 16) / 255.0);
        var g = ToLinear(Convert.ToInt32(hex.Substring(3, 2), 16) / 255.0);
        var b = ToLinear(Convert.ToInt32(hex.Substring(5, 2), 16) / 255.0);
        var l = Math.Cbrt(0.4122214708 * r + 0.5363325363 * g + 0.0514459929 * b);
        var m = Math.Cbrt(0.2119034982 * r + 0.6806995451 * g + 0.1073969566 * b);
        var s = Math.Cbrt(0.0883024619 * r + 0.2817188376 * g + 0.6299787005 * b);
        var L = 0.2104542553 * l + 0.793617785 * m - 0.0040720468 * s;
        var A = 1.9779984951 * l - 2.428592205 * m + 0.4505937099 * s;
        var B = 0.0259040371 * l + 0.7827717662 * m - 0.808675766 * s;
        return new Oklch(L, Math.Sqrt(A * A + B * B), Math.Atan2(B, A));
    }

    private static (double R, double G, double B) OklchToLinear(double L, double c, double h)
    {
        var A = c * Math.Cos(h);
        var B = c * Math.Sin(h);
        var l = Math.Pow(L + 0.3963377774 * A + 0.2158037573 * B, 3);
        var m = Math.Pow(L - 0.1055613458 * A - 0.0638541728 * B, 3);
        var s = Math.Pow(L - 0.0894841775 * A - 1.291485548 * B, 3);
        return (
            4.0767416621 * l - 3.3077115913 * m + 0.2309699292 * s,
            -1.2684380046 * l + 2.6097574011 * m - 0.3413193965 * s,
            -0.0041960863 * l - 0.7034186147 * m + 1.707614701 * s);
    }

    private static bool InGamut((double R, double G, double B) rgb) =>
        rgb.R >= -1e-4 && rgb.R <= 1 + 1e-4 && rgb.G >= -1e-4 && rgb.G <= 1 + 1e-4 && rgb.B >= -1e-4 && rgb.B <= 1 + 1e-4;

    /// <summary>OKLCH to #rrggbb, lowering chroma (never lightness or hue) until it fits sRGB.</summary>
    public static string OklchToHex(Oklch color)
    {
        var l = Math.Min(1, Math.Max(0, color.L));
        var rgb = OklchToLinear(l, color.C, color.H);
        if (!InGamut(rgb))
        {
            double lo = 0, hi = color.C;
            for (var i = 0; i < 24; i++)
            {
                var mid = (lo + hi) / 2;
                if (InGamut(OklchToLinear(l, mid, color.H))) lo = mid;
                else hi = mid;
            }

            rgb = OklchToLinear(l, lo, color.H);
        }

        static double G(double v) => ToGamma(Math.Min(1, Math.Max(0, v)));
        return RgbToHex(G(rgb.R), G(rgb.G), G(rgb.B));
    }

    private static string ShiftL(string hex, double dl)
    {
        var o = HexToOklch(hex);
        return OklchToHex(o with { L = o.L + dl });
    }

    private static double MinRatio(string hex, IReadOnlyList<string> against) => against.Min(b => ContrastRatio(hex, b));

    /// <summary>
    /// The colour nearest to <paramref name="hex"/> (in OKLCH lightness) whose contrast against every colour in
    /// <paramref name="against"/> is at least <paramref name="min"/>; black or white is the last resort.
    /// </summary>
    public static string ClampContrast(string hex, IReadOnlyList<string> against, double min)
    {
        if (against.Count == 0 || MinRatio(hex, against) >= min) return hex;
        var o = HexToOklch(hex);
        var candidates = new List<(string Hex, double Dl)>();
        foreach (var end in new double[] { 0, 1 })
        {
            var extreme = OklchToHex(o with { L = end });
            if (MinRatio(extreme, against) < min) continue;
            var near = o.L;
            var far = end;
            for (var i = 0; i < 30; i++)
            {
                var mid = (near + far) / 2;
                if (MinRatio(OklchToHex(o with { L = mid }), against) >= min) far = mid;
                else near = mid;
            }

            candidates.Add((OklchToHex(o with { L = far }), Math.Abs(far - o.L)));
        }

        if (candidates.Count > 0) return candidates.OrderBy(c => c.Dl).First().Hex;
        return MinRatio("#000000", against) >= MinRatio("#ffffff", against) ? "#000000" : "#ffffff";
    }

    // ---------------------------------------------------------------- resolving

    /// <summary>Resolves {color.*} and {brand.*} to #rrggbb. Throws on an unknown name or a cycle.</summary>
    public static string ResolveColor(ThemePackage pkg, string mode, string value, List<string>? seen = null)
    {
        var m = Reference.Match(value);
        if (!m.Success) return value.ToLowerInvariant();
        var name = m.Groups[2].Value;
        if (m.Groups[1].Value == "brand")
        {
            return pkg.Brand[name] is { Length: > 0 } brand ? brand.ToLowerInvariant() : throw new ThemeException("unknown brand colour " + name);
        }

        seen ??= new List<string>();
        if (seen.Contains(name)) throw new ThemeException("colour references loop: " + string.Join(" -> ", seen.Append(name)));
        var next = pkg.Color.TryGetValue(mode, out var roles) ? roles[name] : null;
        if (next == null) throw new ThemeException("unknown colour role " + name);
        return ResolveColor(pkg, mode, next, seen.Append(name).ToList());
    }

    /// <summary>Every role and component part, per mode, as #rrggbb.</summary>
    public static Dictionary<string, ResolvedMode> ResolvedColors(ThemePackage pkg)
    {
        var data = Base.Value;
        var out_ = new Dictionary<string, ResolvedMode>();
        foreach (var mode in Modes)
        {
            var roles = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var r in data.Roles)
            {
                var raw = pkg.Color.TryGetValue(mode, out var rs) ? rs[r.Name] : null;
                roles[r.Name] = ResolveColor(pkg, mode, raw ?? throw new ThemeException("colour role " + r.Name + " is missing"));
            }

            var parts = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var part in data.Parts)
            {
                var dot = part.LastIndexOf('.');
                string? value = null;
                if (data.SectionOfGroup.TryGetValue(part.Substring(0, dot), out var section) && pkg.Components.TryGetValue(section, out var byMode) && byMode.TryGetValue(mode, out var colors))
                {
                    value = colors[part.Substring(dot + 1)];
                }

                parts[part] = ResolveColor(pkg, mode, value ?? throw new ThemeException("component colour " + part + " is missing"));
            }

            out_[mode] = new ResolvedMode(roles, parts);
        }

        return out_;
    }

    // ---------------------------------------------------------------- the theme builder's contrast rules

    /// <summary>A contrast rule a package breaks (validate.ts contrastIssues).</summary>
    public sealed record Issue(string Path, string? Color, string? Background, double Min);

    public static string SectionOf(string part)
    {
        var group = part.Substring(0, part.LastIndexOf('.'));
        return Base.Value.SectionOfGroup.TryGetValue(group, out var s) ? s : group;
    }

    /// <summary>Text and controls against what they sit on, in both modes.</summary>
    public static List<Issue> ContrastIssues(ThemePackage pkg, bool builtIn = false)
    {
        var data = Base.Value;
        var issues = new List<Issue>();
        var colors = ResolvedColors(pkg);
        var surfaces = data.Roles.Where(r => r.Kind == "surface").Select(r => r.Name).ToList();
        foreach (var mode in Modes)
        {
            var roles = colors[mode].Roles;
            foreach (var r in data.Roles)
            {
                IEnumerable<(string Bg, double Min)> pairs =
                    r.Kind == "text" ? surfaces.Select(s => (s, AaText)) :
                    r.Kind == "nontext" ? surfaces.Select(s => (s, AaNonText)) :
                    r.Kind == "on" && r.On != null ? new[] { (r.On, builtIn && Regex.IsMatch(r.Name, "^onPrimary(Hover|Pressed)?$") ? 7.0 : AaText) } :
                    Array.Empty<(string, double)>();
                foreach (var (bg, min) in pairs)
                {
                    if (ContrastRatio(roles[r.Name], roles[bg]) < min) issues.Add(new Issue($"tokens.color.{mode}.{r.Name}", r.Name, bg, min));
                }
            }

            // The header is dark in every theme and both modes, as on the site
            if (ContrastRatio("#ffffff", colors[mode].Parts["nav.bg"]) < AaText) issues.Add(new Issue($"components.header.colors.{mode}.bg", null, null, AaText));
            foreach (var (fg, bg, min) in data.Pairs)
            {
                if (ContrastRatio(colors[mode].Parts[fg], colors[mode].Parts[bg]) < min)
                {
                    issues.Add(new Issue($"components.{SectionOf(fg)}.colors.{mode}.{fg.Substring(fg.LastIndexOf('.') + 1)}", fg, bg, min));
                }
            }
        }

        return issues;
    }

    // ---------------------------------------------------------------- the channel colour

    public static IReadOnlyList<string> ModesOf(string modes) => modes == "both" ? Modes : new[] { modes };

    private static List<string> SurfacesOf(ResolvedMode colors) => SurfaceRoles.Select(s => colors.Roles[s]).ToList();

    /// <summary>The accent family for one mode, each colour clamped against what it is painted on.</summary>
    private static Dictionary<string, string> DeriveRoles(ThemePackage pkg, string mode, string accent, bool highContrast)
    {
        var colors = ResolvedColors(pkg)[mode];
        var surfaces = SurfacesOf(colors);
        var textMin = highContrast ? 7 : AaText;
        const double onMin = 7;
        var darkInk = string.CompareOrdinal(colors.Roles["background"], colors.Roles["textPrimary"]) < 0
            ? colors.Roles["background"]
            : pkg.Brand["night"]?.ToLowerInvariant() ?? "#000000";
        var inks = new[] { "#ffffff", Hex.IsMatch(darkInk) && ContrastRatio(darkInk, "#ffffff") > 7 ? darkInk : "#09151e" };

        (string Fill, string Ink) FillWithInk(string fill)
        {
            var l0 = HexToOklch(fill).L;
            return inks
                .Select(ink =>
                {
                    var moved = ClampContrast(fill, new[] { ink }, onMin);
                    return (Fill: moved, Ink: ink, Dl: Math.Abs(HexToOklch(moved).L - l0), Stands: MinRatio(moved, surfaces) >= 3);
                })
                .OrderByDescending(o => o.Stands ? 1 : 0)
                .ThenBy(o => o.Dl)
                .Select(o => (o.Fill, o.Ink))
                .First();
        }

        var b = FillWithInk(accent);
        var away = ContrastRatio(b.Ink, "#ffffff") > ContrastRatio(b.Ink, "#000000") ? 1 : -1;
        var hover = ClampContrast(ShiftL(b.Fill, 0.05 * away), new[] { b.Ink }, onMin);
        var pressed = ClampContrast(ShiftL(b.Fill, 0.1 * away), new[] { b.Ink }, onMin);
        var ui = ClampContrast(accent, surfaces, 3);
        var text = ClampContrast(accent, surfaces, textMin);
        return new Dictionary<string, string>
        {
            ["primary"] = b.Fill,
            ["onPrimary"] = b.Ink,
            ["primaryHover"] = hover,
            ["onPrimaryHover"] = b.Ink,
            ["primaryPressed"] = pressed,
            ["onPrimaryPressed"] = b.Ink,
            ["primaryEdge"] = ui,
            ["primarySheen"] = ShiftL(b.Fill, 0.15),
            ["link"] = text,
            ["accent"] = text,
            ["focusRing"] = ui,
            ["focusGlow"] = ui,
        };
    }

    /// <summary>A copy of <paramref name="pkg"/> with the channel colour applied to <paramref name="modes"/>.</summary>
    public static ThemePackage AccentPackage(ThemePackage pkg, string accent, IReadOnlyList<string> modes, bool highContrast = false)
    {
        var out_ = pkg.Clone();
        var original = ResolvedColors(pkg);
        foreach (var mode in modes)
        {
            if (mode != "light" && mode != "dark") continue;
            var derived = DeriveRoles(pkg, mode, accent, highContrast);
            foreach (var role in AccentRoles) out_.Color[mode][role] = derived[role];
            var byColor = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var role in AccentRoles) byColor.TryAdd(original[mode].Roles[role], role);
            foreach (var section in out_.Sections)
            {
                if (ChromeSections.Contains(section) || UnsafeKeys.Contains(section)) continue;
                if (!out_.Components[section].TryGetValue(mode, out var colors)) continue;
                foreach (var part in colors.Keys.ToList())
                {
                    if (UnsafeKeys.Contains(part)) continue;
                    var raw = colors[part]!;
                    if (AccentParts.TryGetValue(section, out var named) && named.TryGetValue(part, out var namedRole))
                    {
                        colors[part] = "{color." + namedRole + "}";
                        continue;
                    }

                    var reference = ColorReference.Match(raw);
                    if (reference.Success) continue; // an accent role follows the new role; another is the theme's own
                    string resolved;
                    if (BrandReference.Match(raw) is { Success: true } brand)
                    {
                        if (pkg.Brand[brand.Groups[1].Value] is not { } b) continue;
                        resolved = b.ToLowerInvariant();
                    }
                    else resolved = raw.ToLowerInvariant();

                    if (byColor.TryGetValue(resolved, out var role)) colors[part] = "{color." + role + "}";
                }
            }
        }

        return out_;
    }

    private static string IssueKey(Issue i) => i.Path + "|" + (i.Background ?? "");

    private static bool InModes(Issue i, IReadOnlyList<string> modes) => modes.Any(m => i.Path.Contains("." + m + ".", StringComparison.Ordinal));

    /// <summary>Fixes every contrast issue the repainting introduced; false when issues remain.</summary>
    private static bool ClampIssues(ThemePackage basePkg, ThemePackage pkg, IReadOnlyList<string> modes)
    {
        var known = new HashSet<string>(ContrastIssues(basePkg, true).Select(IssueKey), StringComparer.Ordinal);
        for (var round = 0; round < 8; round++)
        {
            var fresh = ContrastIssues(pkg, true).Where(i => !known.Contains(IssueKey(i)) && InModes(i, modes)).ToList();
            if (fresh.Count == 0) return true;
            var colors = ResolvedColors(pkg);
            foreach (var issue in fresh)
            {
                if (issue.Color == null || issue.Background == null) continue;
                var role = RolePath.Match(issue.Path);
                var part = PartPath.Match(issue.Path);
                if (!role.Success && !part.Success) continue;
                var mode = role.Success ? role.Groups[1].Value : part.Groups[2].Value;
                var c = colors[mode];
                string? fg = role.Success ? c.Roles.GetValueOrDefault(role.Groups[2].Value) : c.Parts.GetValueOrDefault(issue.Color);
                var bg = c.Roles.GetValueOrDefault(issue.Background) ?? c.Parts.GetValueOrDefault(issue.Background);
                if (fg == null || bg == null) continue;
                var value = ClampContrast(fg, new[] { bg }, issue.Min);
                if (role.Success)
                {
                    if (!UnsafeKeys.Contains(role.Groups[2].Value)) pkg.Color[mode][role.Groups[2].Value] = value;
                }
                else
                {
                    var section = part.Groups[1].Value;
                    if (!UnsafeKeys.Contains(section) && !UnsafeKeys.Contains(part.Groups[3].Value) && pkg.Components.TryGetValue(section, out var byMode) && byMode.TryGetValue(mode, out var parts))
                    {
                        parts[part.Groups[3].Value] = value;
                    }
                }
            }
        }

        return ContrastIssues(pkg, true).All(i => known.Contains(IssueKey(i)) || !InModes(i, modes));
    }

    /// <summary>
    /// The channel's colour on <paramref name="pkg"/> for the enabled modes: the summary tokens and their checks.
    /// Every colour passes the same contrast rules as a built-in theme; null accent is the theme's own colours.
    /// </summary>
    public static ChannelAccent DeriveChannelAccent(ThemePackage pkg, string? accent, string modes, bool highContrast = false)
    {
        var enabled = ModesOf(modes);
        var result = new ChannelAccent();
        var accentHex = accent != null && Hex.IsMatch(accent.ToLowerInvariant()) ? accent.ToLowerInvariant() : null;
        var applied = pkg;
        if (accentHex != null)
        {
            var painted = AccentPackage(pkg, accentHex, enabled, highContrast);
            if (ClampIssues(pkg, painted, enabled)) applied = painted;
            else result.FellBack.AddRange(enabled);
        }

        var colors = ResolvedColors(applied);
        var surfaceNames = SurfaceRoles;
        foreach (var mode in enabled)
        {
            var r = colors[mode].Roles;
            var parts = colors[mode].Parts;
            var surfaces = SurfacesOf(colors[mode]);
            result.Tokens[mode] = new AccentTokens(r["primary"], r["onPrimary"], r["link"], parts.GetValueOrDefault("tabs.indicator") ?? r["accent"], r["focusRing"], r["accent"]);
            var textMin = highContrast ? 7 : AaText;
            ContrastCheck Worst(string fg, double min)
            {
                var pick = new ContrastCheck(fg, surfaceNames[0], double.PositiveInfinity, min);
                for (var i = 0; i < surfaces.Count; i++)
                {
                    var ratio = ContrastRatio(r.GetValueOrDefault(fg) ?? fg, surfaces[i]);
                    if (ratio < pick.Ratio) pick = new ContrastCheck(fg, surfaceNames[i], ratio, min);
                }

                return pick;
            }

            result.Checks[mode] = new[]
            {
                new ContrastCheck("onPrimary", "primary", ContrastRatio(r["onPrimary"], r["primary"]), 7),
                Worst("link", textMin),
                Worst("accent", textMin),
                Worst("focusRing", 3),
                Worst("primaryEdge", 3),
                new ContrastCheck("tabs.indicator", "tabs.bg", ContrastRatio(parts["tabs.indicator"], parts["tabs.bg"]), 3),
            };
            if (accentHex != null && !ReferenceEquals(applied, pkg) && (r["link"] != accentHex || r["primary"] != accentHex)) result.Clamped.Add(mode);
        }

        return result;
    }
}
