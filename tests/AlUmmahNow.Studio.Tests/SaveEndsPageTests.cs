using System.Text.RegularExpressions;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

/// <summary>
/// When a page or tab has a Save, Save is the last thing on it, with nothing below, and a page has one (web
/// save-ends-page.test.ts). Read from the source of both apps, as the Windows one is not built here: every Save goes in
/// <c>Ui.PageSave</c>, and nothing is added after it to the panels it ends.
/// </summary>
public sealed class SaveEndsPageTests
{
    private static readonly string[] Apps = { "AlUmmahNow.Studio.Linux", "AlUmmahNow.Studio.Windows" };

    /// <summary>Buttons that save or publish something and are not the Save of a page, with why.</summary>
    private static readonly Dictionary<string, string> Exempt = new()
    {
        ["studio.editor.save"] = "the timeline editor's toolbar: the editor is one screen and has no end",
        ["studio.editor.saveTitle"] = "the timeline editor's title tool, beside the title it changes",
        ["studio.editor.server.save"] = "the timeline editor's toolbar",
        ["studio.editor.server.saveDraft"] = "publishes a finished export as a draft",
        ["studio.live.obs.saveService"] = "writes a file for OBS on this computer",
        ["studio.edit.schedule.publishNow"] = "publishes the video at once, in the schedule's own card",
        ["studio.upload.publishTime"] = "asks for another publish time, in the upload's own row",
    };

    /// <summary>Saves in a bar of their own kind, with why it is still the end.</summary>
    private static readonly Dictionary<string, string> OwnBar = new()
    {
        ["AlUmmahNow.Studio.Linux/CustomizationPage.cs studio.profile.saveChanges"] = "a bar under the page that shows while there is something to save",
    };

    /// <summary>Panels that show one of their children at a time, as a Gtk.Stack does: each child is a page of its own.</summary>
    private static readonly HashSet<string> Views = new()
    {
        "AlUmmahNow.Studio.Windows/StudioSitePage.cs Root",
        "AlUmmahNow.Studio.Windows/CustomizationPage.cs page",
    };

    private static string Source(string app) => Path.Combine(Root(), "src", app);

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AlUmmahNow.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repository root not found");
    }

    public static TheoryData<string, string> Pages()
    {
        var data = new TheoryData<string, string>();
        foreach (var app in Apps)
        {
            foreach (var file in Directory.GetFiles(Source(app), "*.cs").OrderBy(f => f, StringComparer.Ordinal))
            {
                var name = Path.GetFileName(file);
                if (name != "Ui.cs" && File.ReadAllText(file).Contains("Ui.PageSave(", StringComparison.Ordinal)) data.Add(app, name);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Pages))]
    public void NothingComesAfterSaveAndAPageHasOne(string app, string page)
    {
        var text = File.ReadAllText(Path.Combine(Source(app), page)).Replace("\r\n", "\n", StringComparison.Ordinal);
        var problems = Problems(text, app + "/" + page);
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void BothAppsEndTheSamePages()
    {
        // The profile's bar is Linux's own (OwnBar)
        var pages = Apps.Select(app => Directory.GetFiles(Source(app), "*.cs").Where(f => Path.GetFileName(f) != "Ui.cs")
            .ToDictionary(f => Path.GetFileName(f)!, f => Regex.Count(File.ReadAllText(f), @"Ui\.PageSave\("))
            .Where(p => p.Value > 0 && p.Key != "CustomizationPage.cs").OrderBy(p => p.Key, StringComparer.Ordinal).ToList()).ToList();
        Assert.Equal(pages[0], pages[1]);
        Assert.True(pages[0].Count >= 9);
    }

    [Fact]
    public void EverySaveIsAPagesSaveOrSaysWhyNot()
    {
        var loose = new List<string>();
        var used = new HashSet<string>();
        foreach (var app in Apps)
        {
            foreach (var file in Directory.GetFiles(Source(app), "*.cs"))
            {
                var text = File.ReadAllText(file);
                // A button whose label is a save or publish key, and the variable it is kept in
                foreach (Match m in Regex.Matches(text, @"(?:(?<name>\w+) = )?(?:\w+\(""\w+"", )?(?:Ui\.Button|Push|Flat)\([^\n]*?""(?<key>studio\.[\w.]*\.(?:save\w*|publish\w*))""\]"))
                {
                    var key = m.Groups["key"].Value;
                    var name = m.Groups["name"].Value;
                    if (Exempt.ContainsKey(key))
                    {
                        used.Add(key);
                        continue;
                    }

                    if (OwnBar.ContainsKey(app + "/" + Path.GetFileName(file) + " " + key)) continue;
                    // A post's "Publish now" in its row of the list acts on that row
                    if (key == "studio.posts.publishNow" && name == "now") continue;
                    if (name.Length == 0 || !Regex.IsMatch(text, @"Ui\.PageSave\([^\n]*\b" + Regex.Escape(name) + @"\b")) loose.Add(app + "/" + Path.GetFileName(file) + ": " + key);
                }
            }
        }

        Assert.Empty(loose);
        Assert.Equal(Exempt.Keys.Order(), used.Order());
    }

    [Theory]
    [InlineData("page.Append(Ui.PageSave(_save));\n        page.Append(_list);", false)]
    [InlineData("_ready.Append(Ui.PageSave(_save));\n        page.Append(_ready);\n        page.Append(_danger);", false)]
    [InlineData("page.Children.Add(_ready);\n        _ready.Children.Add(Ui.EndBar(Ui.PageSave(_save)));\n        page.Children.Add(_list);", false)]
    [InlineData("page.Append(Ui.PageSave(_save));\n        page.Append(Ui.PageSave(_other));", false)]
    [InlineData("_row = Ui.PageSave(_save);\n        page.Append(_row);\n        page.Append(_list);", false)]
    [InlineData("_page.Append(Ui.PageSave(_save));\n        Section(\"danger\");\n    }\n\n    private void Section(string id)\n    {\n        _page.Append(Ui.Card(id));", false)]
    [InlineData("page.Append(Ui.PageSave(_save));\n        _stack.AddNamed(page, \"edit\");\n        _stack.AddNamed(_list, \"list\");", true)]
    [InlineData("page.Append(_list);\n        page.Append(Ui.PageSave(_save));\n        _list.Append(_more);", true)]
    public void TheGuardSeesWhatIsBelowSave(string body, bool fine) =>
        Assert.Equal(fine, Problems("    private void Build()\n    {\n        " + body + "\n    }\n", "").Count == 0);

    private const string Add = @"\.(?:Children\.Add|Append|SetChild|AddNamed|AddBottomBar)\(";

    /// <summary>What is added under a Save, followed from its row up through every panel it is in.</summary>
    private static List<string> Problems(string text, string file)
    {
        var problems = new List<string>();
        var ends = new HashSet<string>();
        // The panel a page's Section helper adds its cards to
        var sections = Regex.Match(text, @" Section\([^\n]*\)\n(?:.*\n){1,30}?\s+(?:if \(append\) )?(?<into>_\w+)" + Add).Groups["into"].Value;
        foreach (Match save in Regex.Matches(text, @"Ui\.PageSave\("))
        {
            var lineStart = text.LastIndexOf('\n', save.Index) + 1;
            var line = text.Substring(lineStart, text.IndexOf('\n', save.Index) - lineStart);
            var at = lineStart;
            var panel = Regex.Match(line, @"^\s*(?:var )?(?<p>\w+) = ").Groups["p"].Value;
            if (panel.Length > 0)
            {
                var (into, where) = Placed(text, panel, at);
                Assert.True(into.Length > 0, "a Save that is put nowhere: " + line.Trim());
                (panel, at) = (into, where);
            }
            else
            {
                panel = Regex.Match(line, @"^\s*(?<p>\w+)" + Add).Groups["p"].Value;
            }

            Assert.True(panel.Length > 0, "a Save whose panel is not seen: " + line.Trim());
            var seen = new HashSet<string>();
            while (seen.Add(panel))
            {
                // To the end of the method: the same panel gets nothing more, nor the page a card (Section adds one)
                var rest = text.Substring(text.IndexOf('\n', at) + 1);
                var end = Regex.Match(rest, "^ {" + (Method(text, at)?.Groups["indent"].Length ?? 4) + "}}$", RegexOptions.Multiline);
                var after = end.Success ? rest.Substring(0, end.Index) : rest;
                var below = Regex.Match(after, @"^\s*(?:" + Regex.Escape(panel) + Add + (panel == sections ? @".*|.*[ (]Section\(.*)$" : ".*)$"), RegexOptions.Multiline);
                if (below.Success) problems.Add("below " + line.Trim() + ": " + below.Value.Trim());
                var (outer, put) = Placed(text, panel, at);
                // A card's body that the Section helper made is in the panel Section adds to
                if (outer.Length == 0 && sections.Length > 0 && panel != sections
                    && Regex.Matches(text, @"^.*(?:\b" + Regex.Escape(panel) + @"\) = Section\(|[ (]Section\(.*out var " + Regex.Escape(panel) + @"\)).*$", RegexOptions.Multiline).LastOrDefault(m => m.Index < at) is { } made) (outer, put) = (sections, made.Index);
                if (outer.Length == 0 || Views.Contains(file + " " + outer) || text.Substring(put).TrimStart().StartsWith(outer + ".AddNamed(", StringComparison.Ordinal)) break;
                (panel, at) = (outer, put);
            }

            // Named by its method too: pages in one file reuse names
            if (!ends.Add(Method(text, at)?.Value.Trim() + " " + panel)) problems.Add("a second Save on " + panel);
        }

        return problems;
    }

    /// <summary>The method (or constructor) that a place in the source is in.</summary>
    private static Match? Method(string text, int at) =>
        Regex.Matches(text.Substring(0, at), @"^(?<indent> {4}| {8})(?:public|private|internal)[^\n;=]*\([^\n]*$", RegexOptions.Multiline).LastOrDefault();

    /// <summary>The panel another one is put in, nearest to where it was filled, and where that happens.</summary>
    private static (string Into, int At) Placed(string text, string panel, int near)
    {
        var put = Regex.Matches(text, @"^[ ]*(?<into>\w+)" + Add + Regex.Escape(panel) + @"(?:, ""\w+"")?\);", RegexOptions.Multiline).OrderBy(m => Math.Abs(m.Index - near)).FirstOrDefault();
        return put == null ? ("", 0) : (put.Groups["into"].Value, put.Index);
    }
}
