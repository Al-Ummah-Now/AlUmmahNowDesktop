using System.Text.RegularExpressions;
using AlUmmahNow.App.I18n;
using AlUmmahNow.Studio.Live;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

/// <summary>A file a person asked for is saved, or the page says that it was not (#271).</summary>
public sealed class FileSaveTests
{
    private static Task<LiveMessage?> Save(Exception ex) => FileSave.RunAsync(() => throw ex, [], _ => new("studio.insights.saved", false, []));

    [Fact]
    public async Task EveryRefusalIsSaid()
    {
        foreach (var ex in new Exception[] { new IOException(), new UnauthorizedAccessException(), new ArgumentException(), new NotSupportedException() })
            Assert.True((await Save(ex))!.IsError);
        // A mistake of ours is not dressed up as the folder's
        await Assert.ThrowsAsync<InvalidOperationException>(() => Save(new InvalidOperationException()));
    }

    [Fact]
    public void AFullDiskIsNotCalledALockedFolder()
    {
        var full = new IOException("full", OperatingSystem.IsWindows() ? unchecked((int)0x80070070) : 28);
        Assert.Equal("There isn’t enough free space in /x. Free up space or choose another folder.", FileSave.Problem(full, "/x").Text(new Localizer("en")));
        Assert.Equal("Couldn’t write to /x. Choose another folder.", FileSave.Problem(new UnauthorizedAccessException(), "/x").Text(new Localizer("en")));
    }

    /// <summary>
    /// A page that writes the file itself decides alone what a refusal says: the YouTube page said nothing on Windows and
    /// Linux, and Analytics nothing on Linux for a folder without permission. Read from the source, as neither is built here.
    /// </summary>
    [Theory]
    [InlineData("AlUmmahNow.Studio.Windows")]
    [InlineData("AlUmmahNow.Studio.Linux")]
    public void NoPageWritesAPersonsFileItself(string project)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "AlUmmahNow.sln"))) root = root.Parent!;
        var own = Directory.EnumerateFiles(Path.Combine(root.FullName, "src", project), "*Page.cs")
            .Where(file => Regex.IsMatch(File.ReadAllText(file), @"\bFile\.Write"))
            .Select(Path.GetFileName);
        Assert.Empty(own);
    }
}
