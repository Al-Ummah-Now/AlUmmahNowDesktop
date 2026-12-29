using System.Globalization;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Encode;
using AlUmmahNow.Studio.Engines;
using AlUmmahNow.Studio.Shell;
using AlUmmahNow.Studio.Upload;
using AlUmmahNow.Studio.Videos;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

/// <summary>"Scan folder to upload again": the files of the failed videos that need uploading again, found and queued.</summary>
public sealed class ReuploadFolderScanTests : IDisposable
{
    private const string ContentRoute = "GET /api/channels/{id}/content";
    private const string FeaturesRoute = "GET " + FeaturesClient.Route;
    private readonly string _dir = Directory.CreateTempSubdirectory().FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    private static StudioVideo Failed(string id, string title, string recovery = "upload_again", string kind = "upload", long? size = null, string? original = null, IReadOnlyDictionary<string, string>? localized = null) => new()
    {
        Id = id,
        Title = title,
        TitleLocalized = localized ?? new Dictionary<string, string>(),
        StudioStatus = StudioContentStatus.Failed,
        FailureKind = kind,
        FailureRecovery = recovery,
        FileSize = size,
        OriginalFilename = original,
    };

    private string File(string relative, int bytes = 10)
    {
        var path = Path.Combine(_dir, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllBytes(path, new byte[bytes]);
        return path;
    }

    // ---- Names --------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("  Friday   Khutbah — Part_1!  ", "friday khutbah part 1")]
    [InlineData("FRIDAY-khutbah.part.1", "friday khutbah part 1")]
    [InlineData("خُطْبَةُ الجُمُعَة", "خطبة الجمعة")]
    [InlineData("خطـــبة الجمعة ١٢", "خطبة الجمعة 12")]
    [InlineData("درس ۳", "درس 3")]
    [InlineData("", "")]
    [InlineData(" ... ", "")]
    public void NormalizesNamesForComparison(string text, string expected) => Assert.Equal(expected, ReuploadFolderScanner.Normalize(text));

    // ---- The folder ---------------------------------------------------------------------------------------------------

    [Fact]
    public void ScansSubfoldersForVideoFilesOnly()
    {
        File("a.mp4");
        File("sub/deeper/b.MKV");
        File("sub/notes.txt");
        File("sub/.hidden.mp4");
        File("c.mov");
        var files = ReuploadFolderScanner.VideoFilesIn(_dir).Select(Path.GetFileName).ToList();
        Assert.Equal(new[] { "a.mp4", "b.MKV", "c.mov" }, files.OrderBy(f => f, StringComparer.Ordinal));
        Assert.Empty(ReuploadFolderScanner.VideoFilesIn(Path.Combine(_dir, "missing")));
    }

    [Fact]
    public void PassesOverHiddenFoldersAndFolderLinks()
    {
        File("a.mp4");
        File(".git/objects/b.mp4");
        File(".Trash-1000/files/c.mp4");
        File("sub/d.mp4");
        // A link back up the tree (a junction on Windows) must not be followed, or the scan never ends
        Directory.CreateSymbolicLink(Path.Combine(_dir, "sub", "loop"), _dir);
        Directory.CreateSymbolicLink(Path.Combine(_dir, "elsewhere"), Path.Combine(_dir, "sub"));
        var files = ReuploadFolderScanner.VideoFilesIn(_dir);
        Assert.Equal(new[] { Path.Combine(_dir, "a.mp4"), Path.Combine(_dir, "sub", "d.mp4") }, files.OrderBy(f => f, StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("videos", FileAttributes.Directory, true)]
    [InlineData(".git", FileAttributes.Directory, false)]
    [InlineData(".Trash-1000", FileAttributes.Directory | FileAttributes.Hidden, false)]
    [InlineData("junction", FileAttributes.Directory | FileAttributes.ReparsePoint, false)]
    public void EntersOnlyRealVisibleFolders(string name, FileAttributes attributes, bool entered) =>
        Assert.Equal(entered, ReuploadFolderScanner.EntersFolder(name, attributes));

    [Fact]
    public void MatchesByTitleInEitherLanguageAndByTheOriginalFilename()
    {
        File("Friday Khutbah.mp4");
        File("ar/خطبة الجمعة الثانية.mkv");
        File("raw/IMG_0042.MOV");
        File("other.mp4");
        var result = ReuploadFolderScanner.Scan(_dir, new[]
        {
            Failed("v1", "friday   khutbah!"),
            Failed("v2", "Second Friday", localized: new Dictionary<string, string> { ["en"] = "Second Friday", ["ar"] = "خُطبة الجمعة الثانية" }),
            Failed("v3", "Talk in the park", original: "img_0042.mov"),
            Failed("v4", "Not here"),
        });
        Assert.Equal(4, result.ScannedFileCount);
        Assert.Equal(4, result.VideoCount);
        Assert.Empty(result.Ambiguous);
        var found = result.Matched.ToDictionary(m => m.Video.Id);
        Assert.Equal("Friday Khutbah.mp4", Path.GetFileName(found["v1"].FilePath));
        Assert.Equal(ReuploadMatchReason.Title, found["v1"].Reason);
        Assert.Equal(10, found["v1"].FileSize);
        Assert.Equal("خطبة الجمعة الثانية.mkv", Path.GetFileName(found["v2"].FilePath));
        Assert.Equal(ReuploadMatchReason.Filename, found["v3"].Reason);
        Assert.Equal("v4", Assert.Single(result.Unmatched).Id);
    }

    [Fact]
    public void LeavesOutFailuresThatAnotherFixMends()
    {
        File("one.mp4");
        File("two.mp4");
        File("three.mp4");
        var result = ReuploadFolderScanner.Scan(_dir, new[]
        {
            Failed("v1", "one", recovery: "process_again"),
            Failed("v2", "two", kind: "publish", recovery: ""),
            Failed("v3", "three", recovery: "contact_team"),
            Failed("v4", "one"),
        });
        Assert.Equal("v4", Assert.Single(result.Matched).Video.Id);
        Assert.Empty(result.Unmatched);
        Assert.Equal(1, result.VideoCount);
    }

    [Fact]
    public void AKnownSizeDecidesBetweenFilesOfTheSameName()
    {
        File("a/Lesson.mp4", 10);
        var right = File("b/lesson.mkv", 25);
        var result = ReuploadFolderScanner.Scan(_dir, new[] { Failed("v1", "Lesson", size: 25) });
        var match = Assert.Single(result.Matched);
        Assert.Equal(right, match.FilePath);
        Assert.Equal(ReuploadMatchReason.NameAndSize, match.Reason);
        Assert.Empty(result.Ambiguous);
    }

    [Fact]
    public void AKnownSizeThatDiffersIsAnotherFile()
    {
        File("Lesson.mp4", 10);
        var result = ReuploadFolderScanner.Scan(_dir, new[] { Failed("v1", "Lesson", size: 99) });
        Assert.Empty(result.Matched);
        Assert.Equal("v1", Assert.Single(result.Unmatched).Id);
    }

    [Fact]
    public void ASizeAloneFindsAFileWhoseNameChanged()
    {
        var renamed = File("renamed by phone.mp4", 77);
        File("other.mp4", 12);
        var match = Assert.Single(ReuploadFolderScanner.Scan(_dir, new[] { Failed("v1", "Original title", size: 77) }).Matched);
        Assert.Equal(renamed, match.FilePath);
        Assert.Equal(ReuploadMatchReason.Size, match.Reason);
    }

    [Fact]
    public void ANameMatchWinsAFileFromASizeOnlyMatch()
    {
        // v2's size points at "Part 1.mp4", but that file is v1's by name
        File("Part 1.mp4", 40);
        var result = ReuploadFolderScanner.Scan(_dir, new[] { Failed("v1", "Part 1"), Failed("v2", "Something else", size: 40) });
        Assert.Equal("v1", Assert.Single(result.Matched).Video.Id);
        Assert.Equal("v2", Assert.Single(result.Unmatched).Id);
    }

    [Fact]
    public void PairingsThatAreNotOneToOneAreLeftToThePerson()
    {
        // Two videos with one title and one file; one video with two equally good files
        File("Same title.mp4");
        File("x/Twice.mp4");
        File("y/Twice.mov");
        File("Clear.mp4");
        var result = ReuploadFolderScanner.Scan(_dir, new[] { Failed("v1", "Same title"), Failed("v2", "same TITLE"), Failed("v3", "Twice"), Failed("v4", "Clear") });
        Assert.Equal("v4", Assert.Single(result.Matched).Video.Id);
        Assert.Equal(4, result.Ambiguous.Count);
        Assert.Equal(new[] { "v1", "v2", "v3", "v3" }, result.Ambiguous.Select(a => a.Video.Id).OrderBy(i => i, StringComparer.Ordinal));
        Assert.Empty(result.Unmatched);
        Assert.Equal(4, result.VideoCount);

        var review = new ReuploadReview(result);
        Assert.Equal(4, review.FoundCount);
        Assert.Equal(1, review.CheckedCount);
        Assert.All(result.Ambiguous, a => Assert.False(review.IsChecked(a)));
        var v1 = result.Ambiguous.Single(a => a.Video.Id == "v1");
        var v2 = result.Ambiguous.Single(a => a.Video.Id == "v2");
        review.SetChecked(v1, true);
        // The same file for another video takes it from the first
        review.SetChecked(v2, true);
        Assert.False(review.IsChecked(v1));
        var twice = result.Ambiguous.Where(a => a.Video.Id == "v3").ToList();
        review.SetChecked(twice[0], true);
        review.SetChecked(twice[1], true);
        Assert.False(review.IsChecked(twice[0]));
        Assert.Equal(new[] { "v4", "v2", "v3" }, review.Checked.Select(c => c.Video.Id));
        review.SetChecked(result.Matched[0], false);
        Assert.Equal(2, review.CheckedCount);
    }

    [Fact]
    public void ReviewNamesReasonsAndSizes()
    {
        Assert.Equal("studio.videos.reupload.reason.nameAndSize", ReuploadReview.ReasonKey(ReuploadMatchReason.NameAndSize));
        Assert.Equal("studio.videos.reupload.reason.title", ReuploadReview.ReasonKey(ReuploadMatchReason.Title));
        Assert.Equal(1.5, ReuploadReview.Megabytes(1024 * 1024 * 3 / 2));
        var en = Localizer();
        foreach (var reason in Enum.GetValues<ReuploadMatchReason>()) Assert.NotEqual(ReuploadReview.ReasonKey(reason), en[ReuploadReview.ReasonKey(reason)]);
        var ar = Localizer("ar");
        Assert.Equal("وُجد ٣ من ١٢ من المرئيات في x", ar.Format("studio.videos.reupload.summary", 3, 12, "x"));
        Assert.Equal("3 of 12 videos found in x", en.Format("studio.videos.reupload.summary", 3, 12, "x"));
    }

    private static AlUmmahNow.App.I18n.Localizer Localizer(string language = "en") => new(language);

    // ---- The view model -----------------------------------------------------------------------------------------------

    private static object Item(int i) => new
    {
        id = "v" + i.ToString(CultureInfo.InvariantCulture),
        title = "Video " + i.ToString(CultureInfo.InvariantCulture),
        channelId = "c1",
        isPublic = false,
        studioStatus = "failed",
        failureKind = "upload",
        processingFailure = new { reason = "corrupt", recovery = i % 5 == 0 ? "process_again" : "upload_again" },
    };

    private (FakeTransport T, StudioShellViewModel Shell, StudioApiClient Api) Channel(bool upload = true, int failed = 250)
    {
        var t = new FakeTransport();
        t.Responses["get_ChannelAccessList"] = _ => FakeTransport.Json(new { data = new[] { new { id = "c1", userId = "u1", name = "C", isMain = true, role = "owner", capabilities = Array.Empty<string>() } } });
        t.Responses[FeaturesRoute] = _ => FakeTransport.Json(new { version = 1, features = new { upload } });
        t.Responses[ContentRoute] = r =>
        {
            var limit = int.Parse(r.Query["limit"], CultureInfo.InvariantCulture);
            var offset = r.Query.TryGetValue("cursor", out var c) ? int.Parse(c, CultureInfo.InvariantCulture) : 0;
            var items = Enumerable.Range(offset + 1, Math.Max(0, Math.Min(limit, failed - offset))).Select(Item).ToArray();
            return FakeTransport.Json(new { success = true, result = new { items, cursor = offset + limit < failed ? (offset + limit).ToString(CultureInfo.InvariantCulture) : null } });
        };
        var accounts = new FakeAccounts();
        accounts.Saved.Add(new StudioAccount("u1", null, "A", null, null, false));
        accounts.ActiveId = "u1";
        var api = new StudioApiClient(t);
        return (t, new StudioShellViewModel(accounts, api, new FeaturesClient(t)), api);
    }

    [Fact]
    public async Task ReadsEveryPageOfTheFailedList()
    {
        var (t, shell, api) = Channel();
        await shell.InitializeAsync();
        var vm = new VideosViewModel(shell, api, () => Array.Empty<string>(), _ => { }, null, (_, _) => Task.CompletedTask);
        var all = await vm.LoadUploadAgainAsync();
        // 250 failed, of which every fifth can be processed again instead
        Assert.Equal(200, all.Count);
        Assert.Equal(all.Count, all.Select(v => v.Id).Distinct().Count());
        var calls = t.Calls(ContentRoute);
        Assert.Equal(3, calls.Count);
        Assert.All(calls, c => Assert.Equal("failed", c.Query["status"]));
        Assert.All(calls, c => Assert.Equal("100", c.Query["limit"]));
    }

    [Fact]
    public async Task AServerThatRepeatsACursorDoesNotKeepTheReadGoing()
    {
        var (t, shell, api) = Channel();
        t.Responses[ContentRoute] = _ => FakeTransport.Json(new { success = true, result = new { items = new[] { Item(1) }, cursor = "100" } });
        await shell.InitializeAsync();
        var vm = new VideosViewModel(shell, api, () => Array.Empty<string>(), _ => { }, null, (_, _) => Task.CompletedTask);
        Assert.Single(await vm.LoadUploadAgainAsync());
        Assert.Equal(2, t.Calls(ContentRoute).Count);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task TheScanIsOfferedOnTheFailedListWhileUploadsAreOn(bool upload, bool offered)
    {
        var (_, shell, api) = Channel(upload);
        await shell.InitializeAsync();
        var vm = new VideosViewModel(shell, api, () => Array.Empty<string>(), _ => { }, null, (_, _) => Task.CompletedTask);
        Assert.False(vm.CanScanForReupload);
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        vm.ShowStatus(StudioContentStatus.Failed);
        Assert.Contains(nameof(VideosViewModel.CanScanForReupload), raised);
        Assert.Equal(offered, vm.CanScanForReupload);
        vm.ShowDeleted();
        Assert.False(vm.CanScanForReupload);
    }

    [Fact]
    public async Task ScansAFolderForTheWholeFailedList()
    {
        var (_, shell, api) = Channel(failed: 60);
        await shell.InitializeAsync();
        var vm = new VideosViewModel(shell, api, () => Array.Empty<string>(), _ => { }, null, (_, _) => Task.CompletedTask);
        vm.ShowStatus(StudioContentStatus.Failed);
        File("Video 2.mp4");
        File("deep/er/Video 59.mp4");
        File("Video 5.mp4"); // process_again: not looked for
        var review = await vm.ScanFolderAsync(_dir);
        Assert.NotNull(review);
        Assert.False(vm.ScanningFolder);
        Assert.Equal(new[] { "v2", "v59" }, review!.Result.Matched.Select(m => m.Video.Id).OrderBy(i => i, StringComparer.Ordinal));
        Assert.Equal(48 - 2, review.Result.Unmatched.Count);
        Assert.Equal(48, review.Result.VideoCount);
        Assert.Equal("c1", review.Result.ChannelId);
        Assert.All(review.Result.Matched, m => Assert.Equal("c1", m.Video.ChannelId));
        Assert.Equal(3, review.Result.ScannedFileCount);
    }

    [Fact]
    public async Task AFailedReadSaysSo()
    {
        var (t, shell, api) = Channel();
        await shell.InitializeAsync();
        var vm = new VideosViewModel(shell, api, () => Array.Empty<string>(), _ => { }, null, (_, _) => Task.CompletedTask);
        vm.ShowStatus(StudioContentStatus.Failed);
        t.Responses[ContentRoute] = _ => throw new StudioApiException("boom", 500);
        Assert.Null(await vm.ScanFolderAsync(_dir));
        Assert.Equal("studio.videos.reupload.loadFailed", vm.ErrorKey);
        Assert.False(vm.ScanningFolder);
    }

    // ---- Queued with the video's details -----------------------------------------------------------------------------

    private sealed class Uploads : IUploadService
    {
        public readonly List<UploadSpec> Specs = new();

        /// <summary>The server has the video at once (for the pre-encode).</summary>
        public bool Started;
        public readonly Dictionary<string, UploadSnapshot> Items = new();

        public Uploads(string account) => AccountId = account;

        public event EventHandler<string>? Changed { add { } remove { } }
        public string AccountId { get; }
        public IReadOnlyList<UploadSnapshot> List() => Items.Values.ToList();

        public string Enqueue(UploadSpec spec)
        {
            Specs.Add(spec);
            var id = "up" + Specs.Count.ToString(CultureInfo.InvariantCulture);
            Items[id] = Started
                ? new UploadSnapshot(id, spec.FilePath, spec.Title, UploadPhase.Uploading, 0, 100, "vid-" + id, null)
                : new UploadSnapshot(id, spec.FilePath, spec.Title, UploadPhase.Queued, 0, 100, null, null);
            return id;
        }

        public void Pause(string id) { }
        public void Resume(string id) { }
        public void Retry(string id) { }
        public Task CancelAsync(string id) => Task.CompletedTask;
        public void GoOn()
        {
        }

        public Task<bool> ChooseFileAsync(string id, string filePath) => Task.FromResult(true);
        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Remove(string id) => Items.Remove(id);
        public void Dispose() { }
    }

    [Fact]
    public async Task QueuesEachFileWithItsVideosDetails()
    {
        var (_, shell, api) = Channel();
        await shell.InitializeAsync();
        var now = new DateTimeOffset(2026, 12, 7, 9, 0, 0, TimeSpan.Zero);
        Uploads? service = null;
        var state = Directory.CreateDirectory(Path.Combine(_dir, "state")).FullName;
        var uploads = new UploadsViewModel(shell, api, a => service = new Uploads(a), state, () => now);
        var unlisted = Failed("v1", "Friday Khutbah", localized: new Dictionary<string, string> { ["en"] = "Friday Khutbah", ["ar"] = "خطبة الجمعة", ["fr"] = " " });
        unlisted.Description = "  About it  ";
        unlisted.OriginalFilename = "khutbah.mp4";
        unlisted.DescriptionLocalized = new Dictionary<string, string> { ["ar"] = "عنها" };
        unlisted.Tags = new[] { "fiqh", " ", "jumuah " };
        unlisted.Category = "fiqh";
        unlisted.Language = "ar";
        unlisted.CommentSettings = "held";
        unlisted.IsUnlisted = true;
        var scheduled = Failed("v2", "Later");
        scheduled.IsPublic = true;
        scheduled.ScheduledFor = now.AddDays(2);
        var plain = Failed("v3", "Plain");
        plain.IsPublic = true;
        var a = File("a.mp4");
        var matches = new[]
        {
            new ReuploadMatch(unlisted, a, 10, ReuploadMatchReason.Title),
            new ReuploadMatch(scheduled, File("b.mp4"), 10, ReuploadMatchReason.Title),
            new ReuploadMatch(plain, File("c.mp4"), 10, ReuploadMatchReason.Title),
            // The same file again, and the same video again: once each
            new ReuploadMatch(plain, a, 10, ReuploadMatchReason.Title),
            new ReuploadMatch(plain, File("d.mp4"), 10, ReuploadMatchReason.Title),
        };
        Assert.Equal(3, uploads.QueueReuploads(matches));
        Assert.NotNull(service);
        Assert.Equal(3, service!.Specs.Count);
        Assert.Equal(3, uploads.Items.Count);

        var s = service.Specs[0];
        Assert.Equal(a, s.FilePath);
        Assert.Equal("Friday Khutbah", s.Title);
        Assert.Equal("About it", s.Description);
        Assert.Equal(new Dictionary<string, string> { ["en"] = "Friday Khutbah", ["ar"] = "خطبة الجمعة" }, s.TitleLocalized);
        Assert.Equal(new Dictionary<string, string> { ["ar"] = "عنها" }, s.DescriptionLocalized);
        Assert.Equal(new[] { "fiqh", "jumuah" }, s.Tags);
        Assert.Equal("fiqh", s.Category);
        Assert.Equal("unlisted", s.Visibility);
        Assert.False(s.IsPublic);
        Assert.Equal("c1", s.ChannelId);
        Assert.Equal("v1", s.ReuploadVideoId);
        Assert.Equal("khutbah.mp4", s.ReuploadFileName);
        var step = uploads.FinishStepFor("up1");
        Assert.NotNull(step);
        Assert.Equal("ar", step!.Language);
        Assert.Equal("held", step.CommentSettings);
        Assert.Null(step.PublishAt);

        // Scheduled ahead: private until its time, which the finish step sets again
        Assert.Equal("private", service.Specs[1].Visibility);
        Assert.False(service.Specs[1].IsPublic);
        Assert.Equal(now.AddDays(2), uploads.FinishStepFor("up2")!.PublishAt);

        Assert.Equal("public", service.Specs[2].Visibility);
        Assert.True(service.Specs[2].IsPublic);
        Assert.Null(uploads.FinishStepFor("up3"));

        // A file already in the queue is not queued twice
        Assert.Equal(0, uploads.QueueReuploads(new[] { new ReuploadMatch(plain, a, 10, ReuploadMatchReason.Title) }));
        Assert.Equal(3, service.Specs.Count);
        uploads.Dispose();
    }

    [Fact]
    public async Task QueuesOnlyOnTheChannelThatWasScanned()
    {
        var (_, shell, api) = Channel();
        await shell.InitializeAsync();
        Uploads? service = null;
        var state = Directory.CreateDirectory(Path.Combine(_dir, "state")).FullName;
        var uploads = new UploadsViewModel(shell, api, a => service = new Uploads(a), state);
        var mine = Failed("v1", "Mine");
        mine.ChannelId = "c1";
        var other = Failed("v2", "Other");
        other.ChannelId = "c2";
        var unknown = Failed("v3", "Unknown channel");

        // Scanned on another channel than the active one: nothing
        Assert.Equal(0, uploads.QueueReuploads(new[] { new ReuploadMatch(mine, File("a.mp4"), 10, ReuploadMatchReason.Title) }, "c2"));
        Assert.Empty(service!.Specs);

        // Another channel's video is left out; one with no channel named is the active channel's
        Assert.Equal(2, uploads.QueueReuploads(new[]
        {
            new ReuploadMatch(other, File("b.mp4"), 10, ReuploadMatchReason.Title),
            new ReuploadMatch(mine, File("a.mp4"), 10, ReuploadMatchReason.Title),
            new ReuploadMatch(unknown, File("c.mp4"), 10, ReuploadMatchReason.Title),
        }, "c1"));
        Assert.Equal(new[] { "v1", "v3" }, service.Specs.Select(s => s.ReuploadVideoId));
        Assert.All(service.Specs, s => Assert.Equal("c1", s.ChannelId));
        uploads.Dispose();
    }

    [Fact]
    public async Task UploadAgainKeepsALongTitleAndRefusesOneOverTheCap()
    {
        var (_, shell, api) = Channel();
        await shell.InitializeAsync();
        Uploads? service = null;
        var state = Directory.CreateDirectory(Path.Combine(_dir, "state")).FullName;
        var uploads = new UploadsViewModel(shell, api, a => service = new Uploads(a), state);

        Assert.True(uploads.QueueReupload(Failed("v1", new string('x', 101)), File("a.mp4")));
        Assert.Equal(new string('x', 101), Assert.Single(service!.Specs).Title);
        Assert.False(uploads.QueueReupload(Failed("v2", new string('x', VideoTitle.Max + 1)), File("b.mp4")));
        Assert.Single(service.Specs);
        Assert.Equal(VideoTitleText.TooLongKey, uploads.ErrorKey);
        uploads.Dispose();
    }

    [Fact]
    public async Task UploadAgainOnOneVideoUploadsIntoThatVideo()
    {
        var (_, shell, api) = Channel();
        await shell.InitializeAsync();
        Uploads? service = null;
        var state = Directory.CreateDirectory(Path.Combine(_dir, "state")).FullName;
        var uploads = new UploadsViewModel(shell, api, a => service = new Uploads(a), state);
        var video = Failed("v7", "Tafsir");
        video.IsPublic = true;
        var file = File("picked.mp4");

        Assert.True(uploads.QueueReupload(video, file));
        var s = Assert.Single(service!.Specs);
        Assert.Equal(file, s.FilePath);
        Assert.Equal("v7", s.ReuploadVideoId);
        Assert.Equal("Tafsir", s.Title);
        Assert.Equal("public", s.Visibility);
        Assert.False(s.IsDraft);

        // The same file again while it is queued: not twice
        Assert.False(uploads.QueueReupload(video, file));
        Assert.Single(service.Specs);
        uploads.Dispose();
    }

    [Fact]
    public async Task PreEncodesWhenItIsOn()
    {
        var (_, shell, api) = Channel();
        await shell.InitializeAsync();
        var state = Directory.CreateDirectory(Path.Combine(_dir, "state")).FullName;
        using var uploads = new UploadsViewModel(shell, api, a => new Uploads(a) { Started = true }, state);
        var media = new AlUmmahNow.Studio.Demo.DemoRenditionPackaging();
        var work = Directory.CreateDirectory(Path.Combine(_dir, "work")).FullName;
        uploads.PreEncoder = new PreEncodeCoordinator(() => new LocalRenditionJob(media, media, media, new AlUmmahNow.Studio.Demo.DemoStudioServices())
        {
            ConfigureUploader = u =>
            {
                u.Read = _ => new byte[8];
                u.Pause = (_, _) => Task.CompletedTask;
            },
        }, work);

        uploads.QueueReuploads(new[] { new ReuploadMatch(Failed("v1", "Off"), File("a.mp4"), 10, ReuploadMatchReason.Title) });
        Assert.Null(uploads.PreEncoder.StatusOf("up1"));

        uploads.PreEncode = true;
        uploads.QueueReuploads(new[] { new ReuploadMatch(Failed("v2", "On"), File("b.mp4"), 10, ReuploadMatchReason.Title) });
        Assert.NotNull(uploads.PreEncoder.StatusOf("up2"));
        Assert.Null(uploads.PreEncoder.StatusOf("up1"));
    }

    private sealed class GatedEncoder : IRungEncoder
    {
        public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource CancellationRequested = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Finish = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task EncodeAsync(string source, string output, HlsRung rung, MediaSourceInfo info, IProgress<double> progress, CancellationToken cancellationToken)
        {
            using var registration = cancellationToken.Register(() => CancellationRequested.TrySetResult());
            Started.SetResult();
            await Finish.Task;
            // An encoder can still write while winding down after cancellation.
            System.IO.File.WriteAllBytes(output, new byte[] { 0 });
            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ShutdownCancelsPreEncodeAndWaitsForCleanup(bool asyncShutdown)
    {
        var (_, shell, api) = Channel();
        await shell.InitializeAsync();
        var state = Path.Combine(_dir, "state");
        var work = Path.Combine(_dir, "work");
        var media = new AlUmmahNow.Studio.Demo.DemoRenditionPackaging();
        var encoder = new GatedEncoder();
        var coordinator = new PreEncodeCoordinator(
            () => new LocalRenditionJob(media, encoder, media, new AlUmmahNow.Studio.Demo.DemoStudioServices()), work);
        using var uploads = new UploadsViewModel(shell, api, a => new Uploads(a) { Started = true }, state)
        {
            PreEncoder = coordinator,
            PreEncode = true,
        };
        var timeout = TimeSpan.FromSeconds(10);
        var stopping = Task.CompletedTask;
        try
        {
            Assert.True(uploads.QueueReupload(Failed("v1", "On"), File("a.mp4")));
            await encoder.Started.Task.WaitAsync(timeout);
            stopping = asyncShutdown ? uploads.StopAsync() : Task.Run(uploads.Dispose);
            await Task.WhenAny(encoder.CancellationRequested.Task, stopping).WaitAsync(timeout);
            Assert.True(encoder.CancellationRequested.Task.IsCompleted);
            Assert.False(stopping.IsCompleted);
        }
        finally
        {
            encoder.Finish.TrySetResult();
            await stopping.WaitAsync(timeout);
        }

        Assert.Equal(RenditionOutcomeKind.Cancelled, coordinator.StatusOf("up1")?.Outcome);
        Assert.False(Directory.Exists(Path.Combine(work, "up1")));
    }

    [Fact]
    public void AVideoWithoutATitleTakesItsFilesName()
    {
        var spec = UploadsViewModel.SpecForReupload(Failed("v1", " ", localized: new Dictionary<string, string> { ["ar"] = " عنوان " }), "/x/file.mp4", "c1");
        Assert.Equal("عنوان", spec.Title);
        Assert.Equal("file", UploadsViewModel.SpecForReupload(Failed("v1", ""), "/x/file.mp4", "c1").Title);
        var past = Failed("v1", "Was scheduled");
        past.IsPublic = true;
        past.ScheduledFor = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var now = new DateTimeOffset(2026, 12, 7, 0, 0, 0, TimeSpan.Zero);
        Assert.Equal("public", UploadsViewModel.SpecForReupload(past, "/x/file.mp4", "c1", now).Visibility);
        Assert.Null(UploadsViewModel.FinishForReupload(past, "c1", now));
    }

    [Fact]
    public async Task TheListKeepsTheFileSizeAndDescriptionsWhenTheApiSendsThem()
    {
        var t = new FakeTransport();
        t.Responses[ContentRoute] = _ => """
            {"success":true,"result":{"items":[
              {"id":"v1","title":"T","channelId":"c1","fileSize":12345,"descriptionLocalized":{"ar":"وصف","en":"About"}},
              {"id":"v2","title":"U","channelId":"c1"}],"cursor":null}}
            """;
        var page = await new StudioApiClient(t).ListContentAsync(new StudioContentQuery { ChannelId = "c1", Status = StudioContentStatus.Failed });
        Assert.Equal(12345, page.Items[0].FileSize);
        Assert.Equal("وصف", page.Items[0].DescriptionLocalized["ar"]);
        Assert.Null(page.Items[1].FileSize);
        Assert.Empty(page.Items[1].DescriptionLocalized);
    }
}
