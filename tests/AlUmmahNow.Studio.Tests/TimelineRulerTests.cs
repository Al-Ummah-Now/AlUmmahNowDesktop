using AlUmmahNow.Studio.Timeline;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

public sealed class TimelineRulerTests
{
    [Fact]
    public void ThePlayheadIsUnderTheLabelsAndOverTheTracks()
    {
        // A label is a line of 11 to 13 px text
        Assert.True(TimelineRuler.LabelRoom >= 20);
        Assert.True(TimelineRuler.LabelRoom + TimelineRuler.HandleHeight <= TimelineRuler.Height);
        Assert.True(TimelineRuler.Height - TimelineRuler.Tick >= TimelineRuler.LabelRoom);
    }

    [Theory]
    [InlineData(100, 40, 800, 104)]
    [InlineData(788, 40, 800, 760)]
    [InlineData(0, 900, 800, 0)]
    public void ALabelStartsAfterItsTickAndStaysInside(double tick, double label, double width, double left)
    {
        Assert.Equal(left, TimelineRuler.LabelLeft(tick, label, width));
    }

    [Theory]
    [InlineData("AlUmmahNow.Studio.Linux", "TimelinePage.cs", "TimelineRuler.LabelLeft(x, w, rw)", "rulerWidth: width")]
    [InlineData("AlUmmahNow.Studio.Windows", "TimelinePage.cs", "TimelineRuler.LabelLeft(x, label.DesiredSize.Width, v.Width)")]
    public void BothShellsKeepTheLastLabelInside(string project, string file, params string[] parts) => BothShellsDrawItThere(project, file, parts);

    /// <summary>
    /// Both systems draw from the label room down through the last lane, and nothing of the playhead from the top;
    /// the clips' names are drawn after it, over the line.
    /// </summary>
    [Theory]
    [InlineData("AlUmmahNow.Studio.Linux", "TimelinePage.cs", "const double head = TimelineRuler.LabelRoom;", "var bottom = Lanes[^1].Bottom + 2;", "px - 1, head, 2, bottom - head", "cr.MoveTo(px - 7, head)", "// The names and lengths last")]
    [InlineData("AlUmmahNow.Studio.Windows", "TimelinePage.cs", "const double under = TimelineRuler.LabelRoom;", "Lanes[^1].Bottom + 2 - under", "Canvas.SetTop(head, under)", "Point(px - 7, under)", "// The names and lengths last")]
    public void BothShellsDrawItThere(string project, string file, params string[] parts)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root != null && !File.Exists(Path.Combine(root.FullName, "AlUmmahNow.sln"))) root = root.Parent;
        Assert.NotNull(root);
        var source = File.ReadAllText(Path.Combine(root!.FullName, "src", project, file));
        foreach (var part in parts) Assert.Contains(part, source);
    }
}
