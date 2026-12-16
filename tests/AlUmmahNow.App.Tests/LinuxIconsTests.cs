using System.Text.RegularExpressions;
using Xunit;

namespace AlUmmahNow.App.Tests;

/// <summary>
/// The Linux apps draw only their own icons (src/Shared/Gtk/Icons): a system theme can lack one (Adwaita 50 has no
/// emblem-… icons, and GTK drew its "image missing" page in place of likes).
/// </summary>
public class LinuxIconsTests
{
    private static readonly Regex IconName = new(@"""([a-z0-9-]+-symbolic)""", RegexOptions.Compiled);

    private static string Root()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "AlUmmahNow.sln"))) root = root.Parent;
        Assert.NotNull(root);
        return root!.FullName;
    }

    private static IEnumerable<(string File, string Name)> Used()
    {
        var root = Root();
        foreach (var folder in new[] { "src/AlUmmahNow.Linux", "src/AlUmmahNow.Studio.Linux", "src/Shared/Gtk" })
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, folder), "*.cs"))
        foreach (Match m in IconName.Matches(File.ReadAllText(file)))
            yield return (Path.GetFileName(file), m.Groups[1].Value);
    }

    [Fact]
    public void Every_icon_the_linux_apps_name_ships_with_them()
    {
        var icons = Path.Combine(Root(), "src/Shared/Gtk/Icons");
        var used = Used().ToList();
        Assert.True(used.Count > 60, $"found {used.Count} icon names");
        foreach (var (file, name) in used)
        {
            // libadwaita's own icons come with it
            if (name.StartsWith("adw-", StringComparison.Ordinal)) continue;
            Assert.True(name.StartsWith("aun-", StringComparison.Ordinal), $"{file}: {name} is the system theme's, not the app's");
            Assert.True(File.Exists(Path.Combine(icons, name + ".svg")), $"{file}: {name}.svg is not in src/Shared/Gtk/Icons");
        }
    }

    [Fact]
    public void Every_icon_that_ships_is_used()
    {
        var used = Used().Select(u => u.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var svg in Directory.EnumerateFiles(Path.Combine(Root(), "src/Shared/Gtk/Icons"), "*.svg"))
        {
            var name = Path.GetFileNameWithoutExtension(svg);
            // Right-to-left and left-to-right forms of a used icon, which GTK picks by itself
            var plain = name.Replace("-rtl", "", StringComparison.Ordinal).Replace("-ltr", "", StringComparison.Ordinal);
            Assert.True(used.Contains(plain), $"{name}.svg is not used");
        }
    }
}
