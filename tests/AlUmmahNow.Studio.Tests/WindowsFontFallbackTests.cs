using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

public sealed class WindowsFontFallbackTests
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Theory]
    [InlineData("src/AlUmmahNow.Studio.Windows/App.xaml")]
    [InlineData("src/AlUmmahNow.Windows/App.xaml")]
    [InlineData("src/AlUmmahNow.Admin.Windows/App.xaml")]
    public void WindowsAppsOverrideContentControlThemeFontFamilyForArabicDigits(string relativePath)
    {
        var root = FindRepoRoot();
        var doc = XDocument.Load(Path.Combine(root, relativePath));
        var font = doc.Descendants(Xaml + "FontFamily")
            .FirstOrDefault(e => (string?)e.Attribute(X + "Key") == "ContentControlThemeFontFamily");
        Assert.NotNull(font);
        Assert.Equal("Segoe UI", font!.Value.Trim());
    }

    /// <summary>A box's font reaches its label, so a code font is only set through <c>Ui.CodeFont</c>, which gives the label its own.</summary>
    [Fact]
    public void A_box_gets_the_code_font_only_where_its_label_keeps_the_interface_font()
    {
        var pages = Directory.GetFiles(Path.Combine(FindRepoRoot(), "src/AlUmmahNow.Studio.Windows"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Split(Path.DirectorySeparatorChar).Contains("obj") && Path.GetFileName(f) != "Ui.cs");
        // "box.FontFamily = …Mono" on a control that exists already; a text built with that font has no label of its own
        var direct = pages.Where(f => File.ReadLines(f).Any(l => Regex.IsMatch(l, @"\w\.FontFamily = .*(Mono|Consolas)"))).Select(Path.GetFileName);
        Assert.Empty(direct);
        Assert.Contains("Ui.CodeFont(body)", File.ReadAllText(Path.Combine(FindRepoRoot(), "src/AlUmmahNow.Studio.Windows/PostsPage.cs")));
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "src")) && Directory.Exists(Path.Combine(dir.FullName, "tests")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Could not find repository root.");
    }
}
