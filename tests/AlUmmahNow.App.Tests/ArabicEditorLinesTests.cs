using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace AlUmmahNow.App.Tests;

/// <summary>
/// Studio's video editor in Arabic (#188): no Latin word inside an Arabic line. File formats and the language-tag
/// example are lines of their own (keys ending in <c>formatNames</c> / <c>Example</c>), which hold no Arabic.
/// </summary>
public class ArabicEditorLinesTests
{
    private static readonly Regex Latin = new("[A-Za-z]");
    private static readonly Regex Arabic = new(@"[\u0620-\u064A\u0660-\u0669\u066E-\u06D3\u06F0-\u06FF]"); // letters and digits, not «،»
    private static readonly Regex Placeholder = new(@"\{\d+\}");

    private static bool OwnLine(string key) =>
        key.EndsWith("formatNames", StringComparison.Ordinal) || key.EndsWith("FormatNames", StringComparison.Ordinal) || key.EndsWith("Example", StringComparison.Ordinal);

    public static IEnumerable<object[]> EditorStrings() =>
        Strings("ar").Where(e => e.Key.StartsWith("studio.edit.", StringComparison.Ordinal)).Select(e => new object[] { e.Key, e.Value });

    [Fact]
    public void EditorHasArabicStrings() => Assert.True(EditorStrings().Count() > 200);

    [Theory]
    [MemberData(nameof(EditorStrings))]
    public void ArabicLinesHoldNoLatin(string key, string value)
    {
        if (OwnLine(key))
            Assert.False(Arabic.IsMatch(value), $"{key}: a line of format names holds no Arabic: «{value}»");
        else
            Assert.False(Latin.IsMatch(Placeholder.Replace(value, "")), $"{key}: Latin inside an Arabic line: «{value}»");
    }

    [Theory]
    [MemberData(nameof(EditorStrings))]
    public void FormatLinesKeepTheirDots(string key, string value)
    {
        if (!OwnLine(key)) return;
        // In a right-to-left paragraph a leading "." moves to the far end (Windows takes the page's direction, not
        // the first letter's): each extension starts with a left-to-right mark.
        foreach (var part in value.Split('،', ',').Select(p => p.Trim()))
            Assert.True(!part.TrimStart('\u200E').StartsWith('.') || part.StartsWith("\u200E.", StringComparison.Ordinal), $"{key}: «{part}» needs a left-to-right mark");
    }

    [Theory]
    [InlineData("studio.edit.subtitles.formatNames", "SRT، VTT، SBV")]
    [InlineData("studio.edit.thumbnail.formatNames", "JPEG، PNG، WebP")]
    [InlineData("studio.edit.chapters.fileFormatNames", "\u200E.txt، \u200E.srt")]
    public void FormatNamesAreTheSameInBothLanguages(string key, string arabic)
    {
        Assert.Equal(arabic, Strings("ar")[key]);
        Assert.Equal(arabic.Replace("\u200E", "").Replace('،', ','), Strings("en")[key]);
    }

    private static Dictionary<string, string> Strings(string lang)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(FindRoot(), "src", "AlUmmahNow.App", "I18n", lang + ".json")));
        return doc.RootElement.EnumerateObject().ToDictionary(e => e.Name, e => e.Value.GetString()!);
    }

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AlUmmahNow.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repository root not found");
    }
}
