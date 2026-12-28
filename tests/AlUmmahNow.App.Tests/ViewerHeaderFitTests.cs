using System.Text.RegularExpressions;
using AlUmmahNow.App.Navigation;
using Xunit;

namespace AlUmmahNow.App.Tests;

/// <summary>Search and every header button stay in the viewer's window at every width it can take (#302).</summary>
public sealed class ViewerHeaderFitTests
{
    [Theory]
    [InlineData(300, 130, 60, 40)] // English
    [InlineData(280, 90, 58, 40)] // Arabic
    [InlineData(560, 260, 120, 60)] // text at twice its size
    public void EverythingShownFits(double buttons, double name, double word, double icon)
    {
        var least = ViewerHeaderFit.For(0, buttons, name, word, icon).MinWidth;
        for (var width = least; width <= 1600; width++)
        {
            var fit = ViewerHeaderFit.For(width, buttons, name, word, icon);
            var row = buttons + (fit.ShowName ? name : 0) + (fit.ThemeIcon ? icon : word);
            Assert.True(row <= width, $"{width}: a button past the edge");
            Assert.True((fit.SearchBelow ? width : width - row) >= System.Math.Min(width, ViewerHeaderFit.SearchMinWidth), $"{width}: no room for the search");
        }
    }

    [Fact]
    public void AWideWindowKeepsTheHeaderAsItWasAndANarrowOneGivesWayInOrder()
    {
        (bool, bool, bool) At(double width)
        {
            var fit = ViewerHeaderFit.For(width, 300, 130, 60, 40);
            return (fit.SearchBelow, fit.ShowName, fit.ThemeIcon);
        }

        Assert.Equal((false, true, false), At(754));
        Assert.Equal((true, true, false), At(753));
        Assert.Equal((true, false, false), At(489));
        Assert.Equal((true, false, true), At(359));
    }

    /// <summary>The small video window has its own least size; the viewer's comes back with the viewer. Read from the source, as it is not built here.</summary>
    [Fact]
    public void TheWindowKeepsItsLeastSizeAfterTheSmallVideo()
    {
        var root = new System.IO.DirectoryInfo(System.AppContext.BaseDirectory);
        while (!System.IO.File.Exists(System.IO.Path.Combine(root.FullName, "AlUmmahNow.sln"))) root = root.Parent!;
        var windows = System.IO.Path.Combine(root.FullName, "src", "AlUmmahNow.Windows");
        Assert.DoesNotMatch(new Regex(@"PreferredMinimum(Width|Height) = null"), System.IO.File.ReadAllText(System.IO.Path.Combine(windows, "Shell.PictureInPicture.cs")));
        Assert.Contains("shell.KeepMinimumSize();", System.IO.File.ReadAllText(System.IO.Path.Combine(windows, "Program.cs")));
    }
}
