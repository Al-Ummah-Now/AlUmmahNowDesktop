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
