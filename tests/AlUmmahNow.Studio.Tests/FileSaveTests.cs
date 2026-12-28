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
        Assert.Equal("There isn’t enough free space in " + Localizer.IsolatePath("/x") + ". Free up space or choose another folder.", FileSave.Problem(full, "/x").Text(new Localizer("en")));
        Assert.Equal("Couldn’t write to " + Localizer.IsolatePath("/x") + ". Choose another folder.", FileSave.Problem(new UnauthorizedAccessException(), "/x").Text(new Localizer("en")));
    }

    [Fact]
    public async Task APlaceWithoutAPathIsNotAClosedQuestion()
    {
        LiveMessage? said = null;
        Assert.Null(await FileSave.PickAsync(() => Task.FromResult<string?>(null), m => said = m));
        Assert.Null(said);
        Assert.Null(await FileSave.PickAsync(() => throw new IOException(), m => said = m));
        Assert.Equal(("studio.insights.noFolder", true), (said!.Key, said.IsError));
        // Windows' picker answers with a file that has no path
        await Assert.ThrowsAsync<IOException>(() => SavePick.RunAsync(() => Task.FromResult<string?>("")));
    }

    /// <summary>The sentence's full stop stood right before the path's first slash and read "./media/backup".</summary>
    [Theory]
    [InlineData("studio.live.obs.failedFolder")]
    [InlineData("studio.live.obs.failedFull")]
    [InlineData("studio.live.obs.savedService")]
    [InlineData("studio.upload.watchingFolder")]
    [InlineData("studio.insights.saved")]
    [InlineData("studio.editor.exported")]
    [InlineData("studio.editor.error.unreadable")]
    [InlineData("studio.editor.server.downloaded")]
    [InlineData("studio.upload.sidecar.unreadable")]
    [InlineData("studio.youtube.files.reading")]
    [InlineData("studio.youtube.files.unreadable")]
    public void AnArabicSentenceKeepsItsOwnPunctuationOffThePath(string key) => Assert.Contains("«{0}»", new Localizer("ar")[key]);

    [Theory]
    [InlineData("en")]
    [InlineData("ar")]
    public void TheFolderReadsLeftToRightInBothLanguages(string language) =>
        Assert.Contains("\u2066\u202A/media/backup\u202C\u2069", FileSave.Problem(new IOException(), "/media/backup").Text(new Localizer(language)), StringComparison.Ordinal);

    /// <summary>
    /// The Timeline, Brand and Live pages asked for a place themselves and took one without a path for a closed question.
    /// Read from the source, as the Linux app is not built here.
    /// </summary>
    [Fact]
    public void OnLinuxOnePlaceAsksWhereToSave()
    {
        var own = Directory.EnumerateFiles(Path.Combine(Sources(), "AlUmmahNow.Studio.Linux"), "*.cs")
            .Where(file => Regex.IsMatch(File.ReadAllText(file), @"dialog\.SaveAsync\("))
            .Select(Path.GetFileName);
        Assert.Equal(["Ui.cs"], own);
    }

    private static string Sources()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "AlUmmahNow.sln"))) root = root.Parent!;
        return Path.Combine(root.FullName, "src");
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
        var own = Directory.EnumerateFiles(Path.Combine(Sources(), project), "*Page.cs")
            .Where(file => Regex.IsMatch(File.ReadAllText(file), @"\bFile\.Write"))
            .Select(Path.GetFileName);
        Assert.Empty(own);
    }
}
