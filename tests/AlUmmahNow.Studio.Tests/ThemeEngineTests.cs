using System.Text.Json;
using AlUmmahNow.Studio.Customization.Design;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

/// <summary>The C# port of the web theme library's channel colour, held to the library's own output (tools/accent-golden.mjs).</summary>
public class ThemeEngineTests
{
    private static JsonElement Golden()
    {
        using var stream = typeof(ThemeEngineTests).Assembly.GetManifestResourceStream("tests/accent-golden.json")!;
        return JsonDocument.Parse(stream).RootElement.Clone();
    }

    public static IEnumerable<object[]> Cases() =>
        Enumerable.Range(0, Golden().GetProperty("cases").GetArrayLength()).Select(i => new object[] { i });

    [Theory]
    [MemberData(nameof(Cases))]
    public void Derivation_matches_the_web_library(int index)
    {
        var c = Golden().GetProperty("cases")[index];
        var id = c.GetProperty("id").GetString()!;
        var accent = c.GetProperty("accent").ValueKind == JsonValueKind.Null ? null : c.GetProperty("accent").GetString();
        var modes = c.GetProperty("modes").GetString()!;
        var result = ThemeEngine.DeriveChannelAccent(ThemeEngine.BuiltIn(id)!, accent, modes);

        var what = $"{id} {accent ?? "null"} {modes}";
        Assert.Equal(c.GetProperty("clamped").EnumerateArray().Select(x => x.GetString()), result.Clamped);
        Assert.Equal(c.GetProperty("fellBack").EnumerateArray().Select(x => x.GetString()), result.FellBack);
        foreach (var mode in c.GetProperty("tokens").EnumerateObject())
        {
            var t = result.Tokens[mode.Name];
            var expected = mode.Value;
            Assert.True(expected.GetProperty("primary").GetString() == t.Primary, $"{what} {mode.Name} primary {t.Primary}");
            Assert.True(expected.GetProperty("onPrimary").GetString() == t.OnPrimary, $"{what} {mode.Name} onPrimary {t.OnPrimary}");
            Assert.True(expected.GetProperty("link").GetString() == t.Link, $"{what} {mode.Name} link {t.Link}");
            Assert.True(expected.GetProperty("indicator").GetString() == t.Indicator, $"{what} {mode.Name} indicator {t.Indicator}");
            Assert.True(expected.GetProperty("focusRing").GetString() == t.FocusRing, $"{what} {mode.Name} focusRing {t.FocusRing}");
            Assert.True(expected.GetProperty("accent").GetString() == t.Accent, $"{what} {mode.Name} accent {t.Accent}");
        }

        Assert.Equal(c.GetProperty("tokens").EnumerateObject().Select(p => p.Name).OrderBy(x => x), result.Tokens.Keys.OrderBy(x => x));
        foreach (var mode in c.GetProperty("checks").EnumerateObject())
        {
            var checks = result.Checks[mode.Name];
            var expected = mode.Value.EnumerateArray().ToList();
            Assert.Equal(expected.Count, checks.Count);
            for (var i = 0; i < checks.Count; i++)
            {
                Assert.Equal(expected[i][0].GetString(), checks[i].Fg);
                Assert.Equal(expected[i][1].GetString(), checks[i].Bg);
                Assert.Equal(expected[i][2].GetDouble(), Math.Round(checks[i].Ratio, 3, MidpointRounding.AwayFromZero), 3);
                Assert.Equal(expected[i][3].GetDouble(), checks[i].Min);
            }
        }
    }

    [Fact]
    public void ClampContrast_and_oklch_match_the_web_library()
    {
        var g = Golden();
        foreach (var c in g.GetProperty("clamps").EnumerateArray())
        {
            var against = c[1].EnumerateArray().Select(x => x.GetString()!).ToList();
            Assert.Equal(c[3].GetString(), ThemeEngine.ClampContrast(c[0].GetString()!, against, c[2].GetDouble()));
        }

        foreach (var c in g.GetProperty("oklch").EnumerateArray())
        {
            var o = ThemeEngine.HexToOklch(c[0].GetString()!);
            Assert.Equal(c[1].GetString(), ThemeEngine.OklchToHex(o with { L = 0.4 }));
        }
    }

    [Fact]
    public void Contrast_ratio_is_wcag()
    {
        Assert.Equal(21, ThemeEngine.ContrastRatio("#000000", "#ffffff"), 6);
        Assert.Equal(1, ThemeEngine.ContrastRatio("#1f8a70", "#1f8a70"), 6);
        Assert.Equal(ThemeEngine.ContrastRatio("#ffffff", "#1f8a70"), ThemeEngine.ContrastRatio("#1f8a70", "#ffffff"));
    }

    [Fact]
    public void Built_in_packages_resolve_and_pass_their_own_rules()
    {
        foreach (var id in ThemeEngine.BuiltInIds)
        {
            var pkg = ThemeEngine.BuiltIn(id)!;
            var colors = ThemeEngine.ResolvedColors(pkg);
            Assert.All(colors["light"].Roles.Values.Concat(colors["dark"].Parts.Values), v => Assert.Matches("^#[0-9a-f]{6}([0-9a-f]{2})?$", v));
            Assert.Empty(ThemeEngine.ContrastIssues(pkg, true));
        }
    }

    [Fact]
    public void An_installed_theme_json_reads_and_a_broken_one_does_not()
    {
        var lantern = ThemeEngine.BuiltIn("lantern")!;
        var json = new System.Text.Json.Nodes.JsonObject
        {
            ["id"] = "mine",
            ["version"] = "2.0.0",
            ["tokens"] = new System.Text.Json.Nodes.JsonObject
            {
                ["brand"] = Map(lantern.Brand),
                ["color"] = new System.Text.Json.Nodes.JsonObject { ["light"] = Map(lantern.Color["light"]), ["dark"] = Map(lantern.Color["dark"]) },
            },
            ["components"] = new System.Text.Json.Nodes.JsonObject(lantern.Sections.Select(s => new KeyValuePair<string, System.Text.Json.Nodes.JsonNode?>(s,
                new System.Text.Json.Nodes.JsonObject { ["colors"] = new System.Text.Json.Nodes.JsonObject(lantern.Components[s].Select(m => new KeyValuePair<string, System.Text.Json.Nodes.JsonNode?>(m.Key, Map(m.Value)))) }))),
        };
        var pkg = ThemePackage.FromThemeJson(json.ToJsonString());
        Assert.NotNull(pkg);
        Assert.Equal("mine", pkg!.Id);
        Assert.Equal(ThemeEngine.DeriveChannelAccent(lantern, "#1f8a70", "both").Tokens["dark"], ThemeEngine.DeriveChannelAccent(pkg, "#1f8a70", "both").Tokens["dark"]);

        json["tokens"]!["color"]!["light"]!["primary"] = "{color.nope}";
        Assert.Null(ThemePackage.FromThemeJson(json.ToJsonString()));
        Assert.Null(ThemePackage.FromThemeJson("not json"));
        Assert.Null(ThemePackage.FromThemeJson("{}"));
    }

    [Fact]
    public void Reference_loops_throw()
    {
        var pkg = ThemeEngine.BuiltIn("lantern")!.Clone();
        pkg.Color["light"]["primary"] = "{color.link}";
        pkg.Color["light"]["link"] = "{color.primary}";
        Assert.Throws<ThemeException>(() => ThemeEngine.ResolvedColors(pkg));
        Assert.NotEqual("{color.link}", ThemeEngine.BuiltIn("lantern")!.Color["light"]["primary"]);
    }

    private static System.Text.Json.Nodes.JsonObject Map(OrderedStrings map) =>
        new(map.Keys.Select(k => new KeyValuePair<string, System.Text.Json.Nodes.JsonNode?>(k, map[k])));
}
