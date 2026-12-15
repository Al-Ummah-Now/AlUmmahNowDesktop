using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace AlUmmahNow.App.Tests;

/// <summary>
/// Demo data is what review frames and store screenshots show, so it follows the copy tone guide like the UI strings:
/// Al Ummah Now is a content-sharing site, never lessons, lectures, courses, a library or "beneficial knowledge"
/// («دروس، محاضرات، مكتبة، العلم النافع»). Content categories keep their names (<c>islamic_lectures</c>).
/// </summary>
public class DemoCopyToneTests
{
    private static readonly string[] RuledOut =
    {
        "lesson", "lecture", "course", "library", "beneficial knowledge", "classes",
        "دروس", "درس", "محاضر", "مكتبة", "العلم النافع", "علم نافع",
    };

    // A category keeps its name; this is its id, not copy.
    private static readonly Regex CategoryIds = new(@"\bislamic_lectures\b", RegexOptions.Compiled);

    private static readonly Regex SceneId = new("^\"[a-z0-9]+(-[a-z0-9]+)*\"$", RegexOptions.Compiled);

    private static readonly Regex Literal = new("\"(?:[^\"\\\\\\n]|\\\\.)*\"", RegexOptions.Compiled);

    [Fact]
    public void DemoDataFollowsTheCopyToneGuide()
    {
        var root = Root();
        var found = new List<string>();
        foreach (var (file, line, text) in DemoText(root))
        {
            var copy = CategoryIds.Replace(text, "");
            foreach (var word in RuledOut.Where(w => copy.IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0))
                found.Add($"{Path.GetRelativePath(root, file)}:{line}: \"{word}\" in {text.Trim()}");
        }
        Assert.True(found.Count == 0, "Demo data uses words the copy tone guide rules out:\n" + string.Join("\n", found));
    }

    [Fact]
    public void TheScanReadsEveryKindOfDemoData()
    {
        var files = DemoText(Root()).Select(t => Path.GetFileName(t.File)).Distinct().ToList();
        Assert.Contains("DemoStudioPosts.cs", files);
        Assert.Contains("DemoStudioPlaylists.cs", files);
        Assert.Contains("studio-linux-scenes.sh", files);
        Assert.Contains("studio-windows-scenes.ps1", files);
        Assert.Contains("title-cards.py", files);
        Assert.Contains("watch.ar.vtt", files);
        Assert.Contains("CustomizationPage.cs", files);
    }

    /// <summary>
    /// The text of all demo data: string literals in every Demo folder's C# and in the platform pages' DEMO_HOOKS scenes,
    /// the lines of the scripts that make demo files and title cards (comments left out), and the text fixtures.
    /// </summary>
    private static IEnumerable<(string File, int Line, string Text)> DemoText(string root)
    {
        var sources = Directory.EnumerateDirectories(Path.Combine(root, "src"), "Demo", SearchOption.AllDirectories)
            .Where(d => !Skipped(d))
            .SelectMany(d => Directory.EnumerateFiles(d, "*.cs", SearchOption.AllDirectories));
        foreach (var file in sources)
        {
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                if (lines[i].TrimStart().StartsWith("//", StringComparison.Ordinal)) continue;
                foreach (Match m in Literal.Matches(lines[i])) yield return (file, i + 1, m.Value);
            }
        }

        // Review scenes in the platform pages fill in demo data too, inside #if DEMO_HOOKS. Their scene and automation ids
        // ("library", "profile-edit") are names, not copy.
        var pages = Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !Skipped(f) && !f.Split(Path.DirectorySeparatorChar).Contains("Demo"));
        foreach (var file in pages)
        {
            var lines = File.ReadAllLines(file);
            var depth = 0;
            for (var i = 0; i < lines.Length; i++)
            {
                var t = lines[i].Trim();
                if (t.StartsWith("#if", StringComparison.Ordinal) && (depth > 0 || t.Contains("DEMO_HOOKS"))) { depth++; continue; }
                if (depth > 0 && t.StartsWith("#endif", StringComparison.Ordinal)) { depth--; continue; }
                if (depth == 0 || t.StartsWith("//", StringComparison.Ordinal)) continue;
                foreach (Match m in Literal.Matches(lines[i]))
                    if (!SceneId.IsMatch(m.Value)) yield return (file, i + 1, m.Value);
            }
        }

        var scripts = new[] { "studio-linux-scenes.sh", "studio-linux-review-scenes.sh", "studio-windows-scenes.ps1", "title-cards.py" }
            .Select(n => Path.Combine(root, "scripts", n)).Where(File.Exists);
        var fixtures = Directory.EnumerateFiles(Path.Combine(root, "tests", "fixtures"), "*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".vtt", StringComparison.OrdinalIgnoreCase)
                || f.EndsWith(".srt", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".csv", StringComparison.OrdinalIgnoreCase));
        foreach (var file in scripts.Concat(fixtures))
        {
            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                var trimmed = lines[i].TrimStart();
                if (trimmed.StartsWith("#", StringComparison.Ordinal) && !file.EndsWith(".vtt", StringComparison.Ordinal)) continue;
                yield return (file, i + 1, lines[i]);
            }
        }
    }

    private static bool Skipped(string path) =>
        path.Split(Path.DirectorySeparatorChar).Any(p => p is "bin" or "obj");

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AlUmmahNow.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
