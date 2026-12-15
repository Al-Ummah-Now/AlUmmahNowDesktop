using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace AlUmmahNow.App.Tests;

/// <summary>
/// A WinUI ToggleSwitch says "On"/"Off" in English unless it is given its own words, so an Arabic page showed "On"
/// beside «وضع التعديل». Every ToggleSwitch in the Windows apps takes them from <c>Switches.Labelled</c>
/// (common.on / common.off). GTK's Switch shows no words, so Linux has nothing to check.
/// </summary>
public class ToggleSwitchWordsTests
{
    private static readonly Regex Made = new(@"new\s+ToggleSwitch\b|(?<!\w)<ToggleSwitch[\s/>]", RegexOptions.Compiled);
    private static readonly Regex Labelled = new(@"\.Labelled\(", RegexOptions.Compiled);
    private static readonly Regex OwnWords = new(@"\b(OnContent|OffContent)\s*=", RegexOptions.Compiled);

    [Fact]
    public void EveryToggleSwitchHasWordsInTheUisLanguage()
    {
        var root = Root();
        var problems = Sources(root)
            .Where(f => Path.GetFileName(f) != "Switches.cs")
            .SelectMany(f =>
            {
                var text = File.ReadAllText(f);
                var made = Made.Matches(text).Count;
                var labelled = Labelled.Matches(text).Count;
                var name = Path.GetRelativePath(root, f);
                return (made > labelled ? new[] { $"{name}: {made} ToggleSwitch, {labelled} Labelled" } : Array.Empty<string>())
                    .Concat(OwnWords.IsMatch(text) ? new[] { $"{name}: sets OnContent/OffContent itself; use Switches.Labelled" } : Array.Empty<string>());
            })
            .ToList();
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void TheScanFindsTheSwitches()
    {
        var made = Sources(Root()).Sum(f => Made.Matches(File.ReadAllText(f)).Count);
        Assert.True(made >= 7, $"only {made} ToggleSwitch found");
    }

    [Fact]
    public void TheWordsAreInBothLanguages()
    {
        var en = new I18n.Localizer("en");
        var ar = new I18n.Localizer("ar");
        Assert.Equal("On", en["common.on"]);
        Assert.Equal("Off", en["common.off"]);
        Assert.Equal("مفعّل", ar["common.on"]);
        Assert.Equal("متوقف", ar["common.off"]);
    }

    private static System.Collections.Generic.IEnumerable<string> Sources(string root) =>
        Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(p => p is "bin" or "obj"));

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AlUmmahNow.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repository root not found.");
    }
}
