using System.Text.Json;
using AlUmmahNow.CoreBridge.Studio;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

/// <summary>
/// The cases the website, the server and every app read (Fixtures/tag-rules.json, a copy of AlUmmahNow's
/// packages/shared-types/test/fixtures/tag-rules.json).
/// </summary>
public class TagRulesSharedCasesTests
{
    public static TheoryData<string> Parsed => Names("parse");
    public static TheoryData<string> Cleaned => Names("clean");

    [Theory]
    [MemberData(nameof(Parsed))]
    public void TypedOrPasted(string name)
    {
        var wanted = Case("parse", name);
        var existing = List(wanted, "existing");
        var add = TagRules.Add(existing, wanted.GetProperty("text").GetString());
        Assert.Equal(List(wanted, "tags"), add.Added);
        Assert.Equal(List(wanted, "tooLong").Concat(List(wanted, "overLimit")), add.Left);
    }

    [Theory]
    [MemberData(nameof(Cleaned))]
    public void FromAFile(string name)
    {
        var wanted = Case("clean", name);
        var input = wanted.GetProperty("input");
        var entries = input.ValueKind == JsonValueKind.String ? new[] { input.GetString()! } : List(wanted, "input");
        Assert.Equal(List(wanted, "tags"), TagRules.Fit(entries).Tags);
    }

    private static TheoryData<string> Names(string kind)
    {
        var names = new TheoryData<string>();
        foreach (var c in Read().GetProperty(kind).EnumerateArray()) names.Add(c.GetProperty("name").GetString()!);
        return names;
    }

    private static JsonElement Case(string kind, string name) => Read().GetProperty(kind).EnumerateArray().First(c => c.GetProperty("name").GetString() == name);

    private static string[] List(JsonElement of, string name) =>
        of.TryGetProperty(name, out var list) ? list.EnumerateArray().Select(t => t.GetString()!).ToArray() : [];

    private static JsonElement Read()
    {
        using var stream = typeof(TagRulesSharedCasesTests).Assembly.GetManifestResourceStream("tests/tag-rules.json")!;
        return JsonDocument.Parse(stream).RootElement;
    }
}
