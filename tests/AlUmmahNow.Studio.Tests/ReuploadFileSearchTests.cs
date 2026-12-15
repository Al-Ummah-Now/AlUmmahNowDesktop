using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Videos;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

/// <summary>"Find file": a video's file searched by name in a folder, ranked, Arabic matched as people write it.</summary>
public sealed class ReuploadFileSearchTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory().FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    private static StudioVideo Video(string title, string? original = null, long? size = null, IReadOnlyDictionary<string, string>? localized = null) => new()
    {
        Id = "v1",
        Title = title,
        TitleLocalized = localized ?? new Dictionary<string, string>(),
        StudioStatus = StudioContentStatus.Failed,
        FailureKind = "upload",
        FailureRecovery = "upload_again",
        OriginalFilename = original,
        FileSize = size,
    };

    private static (string Path, long Size) F(string path, long size = 100) => (path, size);

    private static List<string> Names(IEnumerable<ReuploadFileHit> hits) => hits.Select(h => Path.GetFileName(h.Path)).ToList();

    // ---- What the search starts with ----------------------------------------------------------------------------------

    [Fact]
    public void StartsWithTheOriginalFileNameElseTheTitle()
    {
        Assert.Equal("seerah-ep11 final", ReuploadFileSearch.InitialQuery(Video("Seerah 11", " seerah-ep11 final.MP4 "), "en"));
        Assert.Equal("Seerah 11", ReuploadFileSearch.InitialQuery(Video("Seerah 11"), "en"));
        Assert.Equal("Seerah 11", ReuploadFileSearch.InitialQuery(Video("Seerah 11", "   "), "en"));
        // The title in the app's language
        var both = Video("Seerah 11", localized: new Dictionary<string, string> { ["en"] = "Seerah 11", ["ar"] = "السيرة ١١" });
        Assert.Equal("السيرة ١١", ReuploadFileSearch.InitialQuery(both, "ar"));
    }

    // ---- Arabic as people write it ------------------------------------------------------------------------------------

    [Theory]
    [InlineData("إيمان", "ايمان")]
    [InlineData("آيات القرآن", "ايات القران")]
    [InlineData("خطبة الجمعة", "خطبه الجمعه")]
    [InlineData("فتاوى", "فتاوي")]
    [InlineData("مسؤول", "مسوول")]
    [InlineData("ٱلرَّحْمَٰن", "الرحمن")]
    [InlineData("الحلقة ١٢", "الحلقه 12")]
    [InlineData("Part_۳", "part 3")]
    public void FoldsTheLettersWrittenEitherWay(string text, string expected) => Assert.Equal(expected, ReuploadFolderScanner.Key(text));

    [Fact]
    public void FindsArabicNamesWrittenAnotherWay()
    {
        var files = new[] { F("/v/خطبه الجمعه الحلقه 3.mp4"), F("/v/other.mp4") };
        var hits = ReuploadFileSearch.Rank(files, Video("x"), "خُطْبَة الجُمُعَة الحلقة ٣");
        Assert.Equal(new[] { "خطبه الجمعه الحلقه 3.mp4" }, Names(hits));
    }

    // ---- Ranking ------------------------------------------------------------------------------------------------------

    [Fact]
    public void TheSameFileNameComesFirstThenTheTitleThenTheMostWords()
    {
        var video = Video("Seerah the Makkan years episode 11", original: "seerah-ep11.mp4");
        var files = new[]
        {
            F("/v/seerah episode 2.mp4"),
            F("/v/Seerah the Makkan years episode 11.mov"),
            F("/v/seerah_ep11.mp4"),
            F("/v/seerah the makkan years.mp4"),
            F("/v/holiday.mp4"),
        };
        var hits = ReuploadFileSearch.Rank(files, video, "seerah episode 11");
        // One searched word of three is too few: "seerah the makkan years" and "holiday" are left out
        Assert.Equal(new[] { "seerah_ep11.mp4", "Seerah the Makkan years episode 11.mov", "seerah episode 2.mp4" }, Names(hits));
        Assert.Equal(ReuploadMatchReason.Filename, hits[0].Reason);
        Assert.Equal(ReuploadMatchReason.Title, hits[1].Reason);
        Assert.Null(hits[2].Reason);
    }

    [Fact]
    public void TheSizeTheServerKeptRaisesAFileAndKeepsItListed()
    {
        var video = Video("Friday khutbah", size: 5000);
        var files = new[] { F("/v/khutbah a.mp4", 10), F("/v/VID_0042.mp4", 5000), F("/v/khutbah b.mp4", 20) };
        var hits = ReuploadFileSearch.Rank(files, video, "khutbah");
        // Same size outranks a name with the word, and is listed though its name has none of the words
        Assert.Equal("VID_0042.mp4", Names(hits)[0]);
        Assert.Equal(ReuploadMatchReason.Size, hits[0].Reason);
        Assert.Equal(3, hits.Count);
    }

    [Fact]
    public void NameAndSizeTogetherIsTheStrongest()
    {
        var video = Video("Friday khutbah", original: "khutbah.mp4", size: 5000);
        var hits = ReuploadFileSearch.Rank(new[] { F("/v/other.mp4", 5000), F("/v/khutbah.mp4", 5000) }, video, "");
        Assert.Equal("khutbah.mp4", Names(hits)[0]);
        Assert.Equal(ReuploadMatchReason.NameAndSize, hits[0].Reason);
    }

    [Fact]
    public void AnEmptySearchListsEveryFileInNaturalOrder()
    {
        var hits = ReuploadFileSearch.Rank(new[] { F("/v/part 10.mp4"), F("/v/part 2.mp4"), F("/v/part 1.mp4") }, Video("x"), "  ");
        Assert.Equal(new[] { "part 1.mp4", "part 2.mp4", "part 10.mp4" }, Names(hits));
    }

    [Fact]
    public void LeavesOutFilesWithTooFewOfTheWords()
    {
        var hits = ReuploadFileSearch.Rank(new[] { F("/v/kahf.mp4"), F("/v/seerah.mp4") }, Video("x"), "Kahf");
        Assert.Equal(new[] { "kahf.mp4" }, Names(hits));
        Assert.Empty(ReuploadFileSearch.Rank(new[] { F("/v/kahf.mp4") }, Video("x"), "nothing like it"));
    }

    [Fact]
    public void AFolderNameCountsForLess()
    {
        var files = new[] { F(Path.Combine("/v", "kahf", "part 1.mp4")), F(Path.Combine("/v", "kahf part 1.mp4")) };
        var hits = ReuploadFileSearch.Rank(files, Video("x"), "kahf part 1", "/v");
        Assert.Equal(new[] { "kahf part 1.mp4", "part 1.mp4" }, Names(hits));
        Assert.Equal("", hits[0].Folder);
        Assert.Equal("kahf", hits[1].Folder);
    }

    [Fact]
    public void ArabicDigitsMatchLatinDigits()
    {
        var hits = ReuploadFileSearch.Rank(new[] { F("/v/الحلقة 11.mp4"), F("/v/الحلقة 12.mp4") }, Video("x"), "الحلقة ١١");
        Assert.Equal("الحلقة 11.mp4", Names(hits)[0]);
    }

    // ---- The folder ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ReadsTheFolderAndNarrowsAsTheSearchChanges()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "2024"));
        File.WriteAllBytes(Path.Combine(_dir, "2024", "seerah ep 11.mp4"), new byte[10]);
        File.WriteAllBytes(Path.Combine(_dir, "kahf 1.mp4"), new byte[10]);
        File.WriteAllBytes(Path.Combine(_dir, "notes.txt"), new byte[10]);
        File.WriteAllBytes(Path.Combine(_dir, "empty.mp4"), Array.Empty<byte>());
        var search = new ReuploadFileSearch(Video("Seerah episode 11"), "en");
        Assert.Equal("Seerah episode 11", search.Query);
        await search.LoadAsync(_dir);
        Assert.Equal(2, search.FileCount);
        Assert.Equal(new[] { "seerah ep 11.mp4" }, Names(search.Results));
        Assert.Equal("2024", search.Results[0].Folder);
        search.Query = "kahf";
        Assert.Equal(new[] { "kahf 1.mp4" }, Names(search.Results));
        search.Query = "";
        Assert.Equal(2, search.Results.Count);
    }

    [Fact]
    public void ListsAtMostTheBestFiles()
    {
        var files = Enumerable.Range(1, ReuploadFileSearch.MaxResults + 5).Select(i => F($"/v/clip {i}.mp4")).ToList();
        var search = new ReuploadFileSearch(Video("clip"), "en");
        search.SetFiles("/v", files);
        Assert.Equal(ReuploadFileSearch.MaxResults, search.Results.Count);
        Assert.True(search.Cut);
        // Each word typed narrows: "clip" and "17" are in 12 names
        search.Query = "clip 17 take";
        Assert.False(search.Cut);
        Assert.Equal(12, search.Results.Count);
        Assert.Equal("clip 17.mp4", Path.GetFileName(search.Results[0].Path));
    }

    // ---- The review ---------------------------------------------------------------------------------------------------

    [Fact]
    public void AFileChosenForAMissingVideoIsCheckedAndCounted()
    {
        var a = Video("A");
        var b = new StudioVideo { Id = "v2", Title = "B", StudioStatus = StudioContentStatus.Failed, FailureKind = "upload", FailureRecovery = "upload_again" };
        var result = ReuploadFolderScanner.Match("/v", new[] { F("/v/A.mp4"), F("/v/renamed.mp4") }, new[] { a, b });
        var review = new ReuploadReview(result);
        Assert.Equal(new[] { "v2" }, review.Missing.Select(v => v.Id));
        Assert.Equal(1, review.FoundCount);
        Assert.Equal(2, result.Files.Count);

        var chosen = review.Choose(b, "/v/renamed.mp4", 100);
        Assert.Equal(ReuploadMatchReason.Chosen, chosen.Reason);
        Assert.Empty(review.Missing);
        Assert.Equal(2, review.FoundCount);
        Assert.Equal(new[] { "/v/A.mp4", "/v/renamed.mp4" }, review.Checked.Select(m => m.FilePath));

        // Choosing again replaces it; choosing a file another video has takes it from that video
        review.Choose(b, "/v/A.mp4", 100);
        Assert.Single(review.Chosen);
        Assert.Equal(new[] { "v2" }, review.Checked.Select(m => m.Video.Id));
    }

    [Fact]
    public void ChoosingAnUnsureRowsFileChecksThatRow()
    {
        var a = Video("A", size: 100);
        var result = ReuploadFolderScanner.Match("/v", new[] { F("/v/x/A.mp4"), F("/v/y/A.mp4") }, new[] { a });
        var review = new ReuploadReview(result);
        Assert.True(review.IsUnsureVideo(a));
        var row = review.Choose(a, "/v/y/A.mp4", 100);
        Assert.Contains(row, result.Ambiguous);
        Assert.Empty(review.Chosen);
        Assert.Equal(new[] { "/v/y/A.mp4" }, review.Checked.Select(m => m.FilePath));
    }

    [Fact]
    public void TheScanMatchesArabicNamesWrittenAnotherWay()
    {
        var v = Video("خطبة الجمعة: الصبر");
        var result = ReuploadFolderScanner.Match("/v", new[] { F("/v/خطبه الجمعه الصبر.mp4") }, new[] { v });
        Assert.Single(result.Matched);
        Assert.Equal("studio.videos.reupload.reason.chosen", ReuploadReview.ReasonKey(ReuploadMatchReason.Chosen));
    }
}
