using System.Text.RegularExpressions;
using Xunit;

namespace AlUmmahNow.App.Tests;

/// <summary>
/// A name set for screen readers is heard on every control (AlUmmahNowDesktop#178). GTK names a button by the text it shows
/// and a drop-down by its chosen item, before it reads the label property, so a page that sets the property itself is not
/// heard. Read from the source, as GTK is not built here; CI Studio Linux reads the names back from the running app.
/// </summary>
public class LinuxAccessibleNameTests
{
    private const string Setter = "src/Shared/Gtk/AccessibleName.cs";

    private static string Root()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "AlUmmahNow.sln"))) root = root.Parent;
        Assert.NotNull(root);
        return root!.FullName;
    }

    [Fact]
    public void Only_one_place_sets_a_name()
    {
        var root = Root();
        var own = new List<string>();
        foreach (var folder in new[] { "src/AlUmmahNow.Linux", "src/AlUmmahNow.Studio.Linux", "src/Shared/Gtk" })
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, folder), "*.cs"))
        {
            if (Path.GetFileName(file) == Path.GetFileName(Setter)) continue;
            if (Regex.IsMatch(File.ReadAllText(file), @"\bAccessibleProperty\.Label\b")) own.Add(folder + "/" + Path.GetFileName(file));
        }

        Assert.Empty(own);
    }

    [Fact]
    public void The_text_a_control_shows_gives_way_to_its_name()
    {
        var text = File.ReadAllText(Path.Combine(Root(), Setter));
        var drop = text.IndexOf("ResetRelation(widget.Handle.DangerousGetHandle(), Gtk.AccessibleRelation.LabelledBy)", StringComparison.Ordinal);
        var name = text.IndexOf("Gtk.AccessibleProperty.Label,", StringComparison.Ordinal);
        Assert.True(drop >= 0 && name > drop, "the labelled-by relation must be dropped before the name is set");
    }

    /// <summary>
    /// A check button's SetLabel writes the name itself, and a button made without text is labelled by the first text it
    /// gets: in both, a label set after the name takes its place, so the name is set again right after it.
    /// </summary>
    [Fact]
    public void No_label_set_later_takes_the_place_of_a_name()
    {
        var late = new List<string>();
        foreach (var folder in new[] { "src/AlUmmahNow.Linux", "src/AlUmmahNow.Studio.Linux", "src/Shared/Gtk" })
        foreach (var file in Directory.EnumerateFiles(Path.Combine(Root(), folder), "*.cs"))
        {
            var text = File.ReadAllText(file);
            foreach (Match made in Regex.Matches(text, @"\b(?<v>\w+) = Gtk\.(?:CheckButton\.New|(?:Toggle)?Button\.New(?:FromIconName)?\()"))
            {
                var v = Regex.Escape(made.Groups["v"].Value);
                var name = @"(?:Ui\.Say|AccessibleName\.Set)\(" + v + ",";
                if (!Regex.IsMatch(text, name)) continue;
                if (Regex.IsMatch(text, @"\b" + v + @"\.SetLabel\([^\n]*\n(?!\s*" + name + ")")) late.Add(Path.GetFileName(file) + ": " + v);
            }
        }

        Assert.Empty(late);
    }
}
