using Xunit;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Analytics;
using AlUmmahNow.Studio.Captions;
using AlUmmahNow.Studio.Demo;
using AlUmmahNow.Studio.Encode;
using AlUmmahNow.Studio.Engines;
using AlUmmahNow.Studio.Institution;
using AlUmmahNow.Studio.Shell;
using AlUmmahNow.Studio.Upload;

namespace AlUmmahNow.Studio.Tests;

/// <summary>Demo services with one-shot failures and a record of what was sent.</summary>
public sealed class ScriptedServices : ICaptionsApi, IInstitutionApi, IInsightsApi
{
    private readonly DemoStudioServices _demo = new();
    private readonly Dictionary<string, Queue<Exception>> _fail = new();
    public readonly List<string> Calls = new();
    public readonly List<OnDeviceTranscript> Transcripts = new();
    public readonly List<(string Version, int Revision)> Publishes = new();
    public readonly List<Guid> Requests = new();
    public readonly List<(CaptionVersion? Source, IReadOnlyList<string> Languages)> Translations = new();
    public readonly List<string?> Channels = new();
    public Func<int, CaptionVersionList>? VersionsOverride;
    public Func<IReadOnlyList<CaptionJob>>? JobsOverride;
    private int _versionCalls;

    internal DemoCaptions Captions => _demo.Captions;

    public void Fail(string method, Exception ex)
    {
        if (!_fail.TryGetValue(method, out var q)) _fail[method] = q = new Queue<Exception>();
        q.Enqueue(ex);
    }

    /// <summary>
    /// The page's waits: a press sent again waits 1 s and goes on; a check of what runs (2 s and more) waits until the test
    /// lets it (<see cref="Tick"/>).
    /// </summary>
    public Task Pause(TimeSpan delay, CancellationToken cancellationToken)
    {
        if (delay < TimeSpan.FromSeconds(2)) return Task.CompletedTask;
        lock (_checks)
        {
            var check = new TaskCompletionSource();
            _checks.Enqueue(check);
            Waits.Add(delay);
            return check.Task;
        }
    }

    public readonly List<TimeSpan> Waits = new();
    private readonly Queue<TaskCompletionSource> _checks = new();

    public void Tick()
    {
        TaskCompletionSource check;
        lock (_checks) check = _checks.Dequeue();
        check.SetResult();
    }

    private void Hit(string method, string? channel = null)
    {
        lock (Calls)
        {
            Calls.Add(method);
            Channels.Add(channel);
        }

        if (_fail.TryGetValue(method, out var q) && q.Count > 0) throw q.Dequeue();
    }

    public int Count(string method)
    {
        lock (Calls) return Calls.Count(c => c == method);
    }

    public Task<CaptionVersionList> VersionsAsync(string videoId, string? channelId, CancellationToken cancellationToken = default)
    {
        Hit("versions", channelId);
        var n = Interlocked.Increment(ref _versionCalls);
        return VersionsOverride != null ? Task.FromResult(VersionsOverride(n)) : _demo.VersionsAsync(videoId, channelId, cancellationToken);
    }

    public Task<CaptionVersionText> VersionAsync(string videoId, string versionId, string? channelId, CancellationToken cancellationToken = default)
    {
        Hit("version", channelId);
        return _demo.VersionAsync(videoId, versionId, channelId, cancellationToken);
    }

    /// <summary>What each save sent: the revision it built on and its first line.</summary>
    public List<(int BaseRevision, string? Text)> Saves { get; } = new();

    /// <summary>Awaited by each save before it is answered, by its number from 0; null answers at once.</summary>
    public Func<int, Task>? HoldSave { get; set; }

    public async Task<CaptionVersion> SaveVersionAsync(string videoId, string versionId, int baseRevision, IReadOnlyList<CaptionCue> cues, string? channelId, CancellationToken cancellationToken = default)
    {
        Hit("save", channelId);
        Saves.Add((baseRevision, cues[0].Segments[0].Speech));
        if (HoldSave is { } hold) await hold(Saves.Count - 1);
        return await _demo.SaveVersionAsync(videoId, versionId, baseRevision, cues, channelId, cancellationToken);
    }

    public Task DeleteVersionAsync(string videoId, string versionId, string? channelId, CancellationToken cancellationToken = default)
    {
        Hit("delete", channelId);
        return _demo.DeleteVersionAsync(videoId, versionId, channelId, cancellationToken);
    }

    public Task<CaptionVersion> PublishVersionAsync(string videoId, string versionId, int baseRevision, string? channelId, CancellationToken cancellationToken = default)
    {
        Publishes.Add((versionId, baseRevision));
        Hit("publish", channelId);
        return _demo.PublishVersionAsync(videoId, versionId, baseRevision, channelId, cancellationToken);
    }

    public Task<CaptionVersion> UnpublishVersionAsync(string videoId, string versionId, string? channelId, CancellationToken cancellationToken = default)
    {
        Hit("unpublish", channelId);
        return _demo.UnpublishVersionAsync(videoId, versionId, channelId, cancellationToken);
    }

    public Task<byte[]> DownloadVersionAsync(string videoId, string versionId, CaptionFormat format, string? channelId, CancellationToken cancellationToken = default)
    {
        Hit("download", channelId);
        return _demo.DownloadVersionAsync(videoId, versionId, format, channelId, cancellationToken);
    }

    public Task<IReadOnlyList<CaptionJob>> JobsAsync(string videoId, string? channelId, CancellationToken cancellationToken = default)
    {
        Hit("jobs", channelId);
        return JobsOverride != null ? Task.FromResult(JobsOverride()) : _demo.JobsAsync(videoId, channelId, cancellationToken);
    }

    public Task<CaptionJob> StartJobAsync(string videoId, string language, Guid requestId, string? channelId, CancellationToken cancellationToken = default)
    {
        Requests.Add(requestId);
        Hit("startJob", channelId);
        return _demo.StartJobAsync(videoId, language, requestId, channelId, cancellationToken);
    }

    public Task<IReadOnlyList<CaptionJob>> TranslateCaptionsAsync(string channelId, string videoId, string sourceLanguage, string? sourceVersionId, IReadOnlyList<string> languages, Guid requestId, CancellationToken cancellationToken = default)
    {
        Requests.Add(requestId);
        Translations.Add((_demo.Captions.Source(videoId, sourceVersionId, sourceLanguage), languages.ToList()));
        Hit("translate", channelId);
        return _demo.TranslateCaptionsAsync(channelId, videoId, sourceLanguage, sourceVersionId, languages, requestId, cancellationToken);
    }

    public Task<CaptionJob> CancelJobAsync(string videoId, string jobId, string? channelId, CancellationToken cancellationToken = default)
    {
        Hit("cancelJob", channelId);
        return _demo.CancelJobAsync(videoId, jobId, channelId, cancellationToken);
    }

    public Task<CaptionMinutes> MinutesAsync(string videoId, string? channelId, CancellationToken cancellationToken = default)
    {
        Hit("minutes", channelId);
        return _demo.MinutesAsync(videoId, channelId, cancellationToken);
    }

    public Task<QuranPassage?> QuranPassageAsync(string range, CancellationToken cancellationToken = default) => _demo.QuranPassageAsync(range, cancellationToken);

    public Task<TranscriptReceipt> SubmitTranscriptAsync(string videoId, string language, OnDeviceTranscript transcript, string? channelId, CancellationToken cancellationToken = default)
    {
        Transcripts.Add(transcript);
        Hit("transcript", channelId);
        return _demo.SubmitTranscriptAsync(videoId, language, transcript, channelId, cancellationToken);
    }

    public Task<BrandKitState> BrandKitAsync(string? channelId, CancellationToken cancellationToken = default)
    {
        Hit("kit", channelId);
        return _demo.BrandKitAsync(channelId, cancellationToken);
    }

    public Task<BrandKit> SaveBrandKitAsync(BrandKit kit, CancellationToken cancellationToken = default)
    {
        Hit("saveKit");
        return _demo.SaveBrandKitAsync(kit, cancellationToken);
    }

    public Task<StudioAssetLibrary> AssetsAsync(string? channelId, CancellationToken cancellationToken = default)
    {
        Hit("assets", channelId);
        return _demo.AssetsAsync(channelId, cancellationToken);
    }

    public Task<StudioAsset> AddAssetAsync(string name, byte[] bytes, CancellationToken cancellationToken = default)
    {
        Hit("addAsset");
        return _demo.AddAssetAsync(name, bytes, cancellationToken);
    }

    public Task<byte[]> AssetDataAsync(string assetId, string? channelId, CancellationToken cancellationToken = default) => _demo.AssetDataAsync(assetId, channelId, cancellationToken);

    public Task DeleteAssetAsync(string assetId, CancellationToken cancellationToken = default)
    {
        Hit("deleteAsset");
        return _demo.DeleteAssetAsync(assetId, cancellationToken);
    }

    public Task<AnalyticsSummary> SummaryAsync(string? channelId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default)
    {
        Hit("summary", channelId);
        return _demo.SummaryAsync(channelId, from, to, cancellationToken);
    }

    public Task<IReadOnlyList<DailyMetric>> DailyAsync(string? channelId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default)
    {
        Hit("daily", channelId);
        return _demo.DailyAsync(channelId, from, to, cancellationToken);
    }

    public Task<VideoStats> VideoAsync(string videoId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default)
    {
        Hit("video:" + videoId);
        return _demo.VideoAsync(videoId, from, to, cancellationToken);
    }

    public Task<RetentionCurve> RetentionAsync(string videoId, DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default)
    {
        Hit("retention");
        return _demo.RetentionAsync(videoId, from, to, cancellationToken);
    }
}

internal static class ScreensSetup
{
    public static async Task<(StudioShellViewModel Shell, StudioApiClient Api, FakeTransport T)> ShellAsync(string role = "owner")
    {
        var accounts = new FakeAccounts();
        accounts.Saved.Add(new StudioAccount("u1", null, "A", null, null, false));
        accounts.ActiveId = "u1";
        var t = new FakeTransport();
        t.Responses["get_ChannelAccessList"] = _ => FakeTransport.Json(new { data = new[] { new { id = "c1", userId = "u1", name = "C", isMain = true, role, capabilities = Array.Empty<string>() } } });
        t.Responses["get_VideosList"] = _ => FakeTransport.Json(new { data = new object[] { new { id = "demo-v1", title = "One", channelId = "c1", isPublic = true }, new { id = "demo-v2", title = "Two", channelId = "c1", isPublic = true } } });
        t.Responses["get_AnalyticsChannelGet"] = _ => FakeTransport.Json(new
        {
            recentMetrics = new[] { new { date = "2026-11-01", views = 4, watchTime = 60 } },
            topPerformingVideos = new[] { new { videoId = "demo-v1", title = "One", views = 10 }, new { videoId = "demo-v2", title = "Two", views = 9 } },
        });
        var api = new StudioApiClient(t);
        var shell = new StudioShellViewModel(accounts, api);
        await shell.InitializeAsync();
        return (shell, api, t);
    }

    public static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 1000 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition());
    }
}

public sealed class CaptionsViewModelTests
{
    private static async Task<(CaptionsViewModel Vm, ScriptedServices S)> CreateAsync(IOnDeviceTranscriber? transcriber = null)
    {
        var (shell, api, t) = await ScreensSetup.ShellAsync();
        // The demo's videos: versions of every kind, runs and failures, and a server from before versions
        t.Responses["get_VideosList"] = _ => FakeTransport.Json(new
        {
            data = new[] { DemoCaptions.Versions, "demo-v2", DemoCaptions.Runs, DemoCaptions.OldServer }.Select(id => new { id, title = id, channelId = "c1", isPublic = true }),
        });
        var s = new ScriptedServices();
        var vm = new CaptionsViewModel(shell, api, s, transcriber) { Pause = s.Pause };
        await vm.LoadVideosAsync();
        await ScreensSetup.Until(() => vm.List != null && !vm.IsLoading);
        return (vm, s);
    }

    private static CaptionVersion Version(CaptionsViewModel vm, string language, int number) => vm.Versions.Single(v => v.Language == language && v.Number == number);

    private static async Task ShowAsync(CaptionsViewModel vm, string videoId)
    {
        vm.Video = vm.Videos.Single(v => v.Id == videoId);
        await ScreensSetup.Until(() => vm.List != null && !vm.IsLoading);
    }

    [Fact]
    public async Task LoadsVersionsRunsAndMinutesOfTheFirstVideo()
    {
        var (vm, s) = await CreateAsync();
        Assert.Equal("demo-v1", vm.Video!.Id);
        // A run the list does not have yet is a row too
        Assert.Equal(new[] { "ar", "en", "ur" }, vm.Groups.Select(g => g.Language).OrderBy(x => x));
        var ar = vm.Groups.Single(g => g.Language == "ar");
        Assert.Equal(new[] { 4, 3, 2, 1 }, ar.Versions.Select(v => v.Number));
        Assert.Equal(3, ar.Published!.Number);
        Assert.Equal(CaptionVersionState.InProgress, vm.Groups.Single(g => g.Language == "ur").Versions.Single().State);
        Assert.Equal(86, vm.Minutes!.Remaining);
        Assert.All(s.Channels.Where(c => c != null), c => Assert.Equal("c1", c));
    }

    [Fact]
    public async Task TheNewestThreeShowUntilAllAreAskedFor()
    {
        var (vm, _) = await CreateAsync();
        var ar = vm.Groups.Single(g => g.Language == "ar");
        Assert.Equal(new[] { 4, 3, 2 }, ar.Shortlist.Select(v => v.Number));
        Assert.True(ar.HasMore);
        Assert.False(vm.Groups.Single(g => g.Language == "en").HasMore);
        Assert.False(vm.IsExpanded("ar"));
        vm.ToggleExpanded("ar");
        Assert.True(vm.IsExpanded("ar"));
        vm.ToggleExpanded("ar");
        Assert.False(vm.IsExpanded("ar"));
    }

    [Fact]
    public void AFailedRunNeverHidesAGoodVersion()
    {
        CaptionVersion V(int number, CaptionVersionState state) => new() { Id = "cv_" + number, Number = number, Language = "ar", State = state };
        var group = new CaptionLanguageGroup("ar", new[]
        {
            V(9, CaptionVersionState.Failed), V(8, CaptionVersionState.InProgress), V(7, CaptionVersionState.Ready), V(6, CaptionVersionState.Failed),
            V(5, CaptionVersionState.Ready), V(4, CaptionVersionState.Ready), V(3, CaptionVersionState.InProgress), V(2, CaptionVersionState.Ready),
        });
        // Version 6 failed and 7 came after it: only "Show all" lists it
        Assert.Equal(new[] { 9, 8, 7, 5, 4, 3 }, group.Shortlist.Select(v => v.Number));
        Assert.True(group.HasMore);
    }

    [Fact]
    public async Task TranscribingAsksNothingAndEachPressMakesAVersion()
    {
        var (vm, s) = await CreateAsync();
        vm.Confirm = (key, _) => throw new InvalidOperationException("asked " + key);
        vm.Language = "ar";
        await vm.StartServerJobAsync();
        Assert.Null(vm.ErrorKey);
        Assert.Equal("studio.captions.jobStarted", vm.NoticeKey);
        // Again while the first is under way
        await vm.StartServerJobAsync();
        Assert.Equal(2, s.Requests.Distinct().Count());
        Assert.Equal(new[] { 6, 5, 4, 3, 2, 1 }, vm.Groups.Single(g => g.Language == "ar").Versions.Select(v => v.Number));
        Assert.Equal(3, vm.Groups.Single(g => g.Language == "ar").Published!.Number);
    }

    [Fact]
    public async Task APressWhoseAnswerWasLostIsSentOnceMoreWithItsOwnId()
    {
        var (vm, s) = await CreateAsync();
        s.Fail("startJob", StudioApiException.Network("the connection dropped", new System.Net.Http.HttpRequestException()));
        await vm.StartServerJobAsync();
        Assert.Equal(2, s.Requests.Count);
        Assert.Single(s.Requests.Distinct());
        Assert.Equal("studio.captions.jobStarted", vm.NoticeKey);
        Assert.Equal(5, vm.Groups.Single(g => g.Language == "ar").Versions.Count);
    }

    [Theory]
    [InlineData("upgrade_required", 402, "studio.captions.noMinutes")]
    [InlineData("video_not_ready", 409, "studio.captions.notReady")]
    // A server without versions still refuses a second draft: said plainly, never a question
    [InlineData("draft_exists", 409, "studio.captions.draftKept")]
    [InlineData("server_error", 500, "studio.captions.jobFailed")]
    public async Task ARefusedTranscriptionSaysWhy(string code, int status, string key)
    {
        var (vm, s) = await CreateAsync();
        s.Fail("startJob", StudioApiException.FromServer(code, status, code));
        await vm.StartServerJobAsync();
        Assert.Equal(key, vm.ErrorKey);
        Assert.Null(vm.NoticeKey);
        Assert.False(vm.Busy);
    }

    [Fact]
    public async Task ForbiddenLoadSaysTheRoleCannotChangeCaptions()
    {
        var (vm, s) = await CreateAsync();
        s.Fail("versions", StudioApiException.FromServer("forbidden", 403, "forbidden"));
        await vm.LoadAsync();
        Assert.Equal("studio.captions.notAllowed", vm.ErrorKey);
    }

    [Fact]
    public async Task PublishingSwapsWhatViewersSeeAndUnpublishingKeepsTheVersion()
    {
        var (vm, s) = await CreateAsync();
        await vm.PublishAsync(Version(vm, "ar", 4));
        Assert.Equal("studio.captions.editor.published", vm.NoticeKey);
        Assert.Equal(1, s.Publishes.Single().Revision);
        Assert.Equal(4, Assert.Single(vm.Versions, v => v is { Language: "ar", Published: true }).Number);
        await vm.UnpublishAsync(Version(vm, "ar", 4));
        Assert.Equal("studio.captions.unpublished", vm.NoticeKey);
        Assert.Equal(4, vm.Groups.Single(g => g.Language == "ar").Versions.Count);
        Assert.Null(vm.Groups.Single(g => g.Language == "ar").Published);
    }

    [Fact]
    public async Task DeletingAsksAndTakesOneVersion()
    {
        var (vm, s) = await CreateAsync();
        var l = new Localizer("en");
        var asked = new List<string>();
        vm.Confirm = (key, args) =>
        {
            asked.Add(ConfirmText.Of(l, key, args).Heading);
            return Task.FromResult(asked.Count > 1);
        };
        await vm.DeleteAsync(Version(vm, "ar", 2), l);
        Assert.Equal(0, s.Count("delete"));
        await vm.DeleteAsync(Version(vm, "ar", 2), l);
        Assert.Equal("studio.captions.deleted", vm.NoticeKey);
        Assert.Equal(new[] { 4, 3, 1 }, vm.Groups.Single(g => g.Language == "ar").Versions.Select(v => v.Number));
        Assert.All(asked, a => Assert.Equal("Delete Arabic · Version 2?", a.Replace("\u2068", "").Replace("\u2069", "")));
        // The one viewers see can't be deleted from here
        await vm.DeleteAsync(Version(vm, "ar", 3), l);
        Assert.Equal(2, asked.Count);
        Assert.Equal(1, s.Count("delete"));
    }

    [Fact]
    public async Task AVersionPublishedElsewhereMeanwhileIsKeptAndSaid()
    {
        var (vm, s) = await CreateAsync();
        vm.Confirm = (_, _) => Task.FromResult(true);
        s.Fail("delete", StudioApiException.FromServer("version_published", 409, "version_published"));
        var loads = s.Count("versions");
        await vm.DeleteAsync(Version(vm, "ar", 2), new Localizer("en"));
        Assert.Equal("studio.captions.deletePublished", vm.ErrorKey);
        Assert.True(s.Count("versions") > loads);
    }

    [Theory]
    [InlineData("version_in_progress", 409, "studio.captions.versionNotReady")]
    [InlineData("version_not_ready", 409, "studio.captions.versionNotReady")]
    [InlineData("draft_empty", 400, "studio.captions.empty")]
    public async Task WhyAVersionWasRefusedIsSaid(string code, int status, string said)
    {
        var (vm, s) = await CreateAsync();
        vm.Confirm = (_, _) => Task.FromResult(true);
        s.Fail("delete", StudioApiException.FromServer(code, status, code));
        await vm.DeleteAsync(Version(vm, "ar", 2), new Localizer("en"));
        Assert.Equal(said, vm.ErrorKey);
    }

    [Fact]
    public async Task AVersionGoneElsewhereIsSaidAndLeavesTheList()
    {
        var (vm, s) = await CreateAsync();
        var gone = Version(vm, "ar", 2);
        s.Captions.Delete("demo-v1", gone.Id);
        await vm.PublishAsync(gone);
        Assert.Equal("studio.captions.gone", vm.ErrorKey);
        Assert.DoesNotContain(vm.Versions, v => v.Id == gone.Id);
        await vm.OpenAsync(gone);
        Assert.Null(vm.Editor);
        Assert.Equal("studio.captions.gone", vm.ErrorKey);
    }

    [Fact]
    public async Task DownloadsAVersionAsAFile()
    {
        var (vm, _) = await CreateAsync();
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".vtt");
        try
        {
            await vm.DownloadAsync(Version(vm, "ar", 2), CaptionFormat.Vtt, () => Task.FromResult<string?>(path));
            Assert.StartsWith("WEBVTT", await File.ReadAllTextAsync(path));
            Assert.Equal("studio.captions.downloaded", vm.NoticeKey);
        }
        finally
        {
            File.Delete(path);
        }

        // A folder that refuses the file is named
        await vm.DownloadAsync(Version(vm, "ar", 2), CaptionFormat.Srt, () => Task.FromResult<string?>(Path.Combine(path, "no", "folder.srt")));
        Assert.Equal("studio.live.obs.failedFolder", vm.ErrorKey);
        Assert.Contains(Path.Combine(path, "no"), vm.ErrorText(new Localizer("ar")), StringComparison.Ordinal);
        Assert.Null(vm.NoticeKey);
        // So is a chosen place without a path on this computer
        await vm.DownloadAsync(Version(vm, "ar", 2), CaptionFormat.Vtt, () => throw new IOException());
        Assert.Equal("studio.insights.noFolder", vm.ErrorKey);
        // Closing the question says nothing
        vm.ErrorKey = null;
        await vm.DownloadAsync(Version(vm, "ar", 2), CaptionFormat.Vtt, () => Task.FromResult<string?>(null));
        Assert.Null(vm.ErrorKey);
        Assert.Null(vm.ErrorText(new Localizer("en")));
        Assert.Null(vm.NoticeKey);
    }

    [Fact]
    public async Task ARunIsCheckedWithBackoffUntilItIsDone()
    {
        var (vm, s) = await CreateAsync();
        var running = new CaptionVersion { Id = "cv_new", Number = 1, Language = "ar", State = CaptionVersionState.InProgress, JobId = "j1" };
        var status = CaptionJobStatus.Transcribing;
        s.JobsOverride = () => new[] { new CaptionJob { Id = "j1", Language = "ar", Status = status, VersionId = "cv_new" } };
        s.VersionsOverride = _ => new CaptionVersionList(new[] { status == CaptionJobStatus.Ready ? running with { State = CaptionVersionState.Ready, CueCount = 12 } : running });
        await vm.LoadAsync();
        s.Tick();
        await ScreensSetup.Until(() => s.Waits.Count == 2);
        var drawn = 0;
        vm.PropertyChanged += (_, _) => drawn++;
        s.Tick();
        await ScreensSetup.Until(() => s.Waits.Count == 3);
        s.Tick();
        await ScreensSetup.Until(() => s.Waits.Count == 4);
        // Nothing new to show: an open menu stays open
        Assert.Equal(0, drawn);
        Assert.Equal(new[] { 2, 4, 8, 16, 30, 30 }, Enumerable.Range(0, 6).Select(i => (int)CaptionsViewModel.PollDelay(i).TotalSeconds));
        status = CaptionJobStatus.Ready;
        s.Tick();
        await ScreensSetup.Until(() => !vm.IsWorking);
        Assert.Equal(12, Assert.Single(vm.Versions).CueCount);
        await Task.Delay(20);
        Assert.Equal(4, s.Waits.Count);
    }

    [Fact]
    public async Task ACancelledRunLeavesNoVersion()
    {
        var (vm, s) = await CreateAsync();
        await ShowAsync(vm, "demo-v3");
        var asked = new List<string>();
        vm.Confirm = (key, _) =>
        {
            asked.Add(key);
            return Task.FromResult(true);
        };
        var run = Version(vm, "ar", 3);
        await vm.CancelJobAsync(vm.JobOf(run)!);
        await vm.CancelJobAsync(vm.JobOf(Version(vm, "en", 1))!);
        Assert.Equal(new[] { "studio.captions.cancelTranscription", "studio.captions.cancelTranslation" }, asked);
        Assert.Equal("studio.captions.jobCancelled", vm.NoticeKey);
        Assert.DoesNotContain(vm.Versions, v => v.State == CaptionVersionState.InProgress);
        // Its last step writes the version: too late to stop
        Assert.False(CaptionsViewModel.CanCancel(new CaptionJob { Status = CaptionJobStatus.Postprocessing }));
        Assert.Equal(2, s.Count("cancelJob"));
    }

    [Fact]
    public async Task AFailedRunSaysWhyAndIsTriedAgainAsANewVersion()
    {
        var (vm, s) = await CreateAsync();
        await ShowAsync(vm, "demo-v3");
        var transcription = Version(vm, "ar", 2);
        var translation = Version(vm, "tr", 1);
        Assert.Equal("studio.captions.failed.audio_unavailable", CaptionWords.FailedKey(transcription, null));
        Assert.Equal("studio.captions.failed.source_changed", CaptionWords.FailedKey(translation, null));
        Assert.Equal("studio.captions.failed.failed", CaptionWords.FailedKey("some_new_code", translation: false));
        Assert.True(vm.CanRetry(transcription) && vm.CanRetry(translation));
        await vm.RetryAsync(transcription);
        Assert.Equal(CaptionVersionState.InProgress, Version(vm, "ar", 4).State);
        await vm.RetryAsync(translation);
        Assert.Equal(CaptionVersionState.InProgress, Version(vm, "tr", 2).State);
        Assert.Equal(1, Assert.Single(s.Translations).Source!.Number);
        Assert.Equal(CaptionVersionState.Failed, Version(vm, "tr", 1).State);
        // Nothing on the server to start these from
        Assert.False(vm.CanRetry(transcription with { Kind = CaptionKind.Upload }));
        Assert.False(vm.CanRetry(translation with { SourceVersionId = "cv_gone", SourceLanguage = "fr" }));
    }

    [Fact]
    public async Task TranslatesTheChosenVersionIntoNewOnes()
    {
        var (vm, s) = await CreateAsync();
        Assert.True(vm.CanTranslate);
        // Never from a translation, nor from a run without text
        Assert.All(vm.Translate.Sources, v => Assert.Equal("ar", v.Language));
        Assert.Equal(3, vm.Translate.DefaultSource("ar")!.Number);
        vm.Translate.Open(Version(vm, "ar", 2));
        Assert.DoesNotContain("ar", vm.Translate.Targets);
        vm.Translate.Toggle("en", true);
        vm.Translate.Toggle("tr", true);
        Assert.Equal(22, vm.Translate.Total);
        await vm.Translate.StartAsync();
        var sent = Assert.Single(s.Translations);
        Assert.Equal(2, sent.Source!.Number);
        Assert.Equal(new[] { "en", "tr" }, sent.Languages);
        Assert.Equal("studio.captions.translate.started", vm.NoticeKey);
        Assert.False(vm.Translate.IsOpen);
        // English had two versions already: this is its third
        Assert.Equal(CaptionVersionState.InProgress, Version(vm, "en", 3).State);
        Assert.Equal(CaptionVersionState.InProgress, Version(vm, "tr", 1).State);
    }

    [Fact]
    public async Task OnDeviceDownloadsTheModelTranscribesAndMakesAVersion()
    {
        var transcriber = new FakeTranscriber();
        var (vm, s) = await CreateAsync(transcriber);
        vm.RefreshModels();
        vm.Model = "large";
        vm.Language = "en";
        vm.Confirm = (key, _) => throw new InvalidOperationException("asked " + key);
        var stages = new List<OnDeviceStage>();
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(vm.Stage)) stages.Add(vm.Stage);
        };
        await vm.TranscribeOnDeviceAsync("/videos/one.mp4");
        Assert.Equal(new[] { OnDeviceStage.Downloading, OnDeviceStage.Transcribing, OnDeviceStage.Sending, OnDeviceStage.Done }, stages);
        Assert.Equal("large", transcriber.Downloaded.Single());
        var sent = s.Transcripts.Single();
        Assert.NotEqual(Guid.Empty, sent.RequestId);
        Assert.Equal("whisper.cpp", OnDeviceTranscript.Provider);
        Assert.Equal("large", sent.Model);
        Assert.Equal("studio.captions.device.sent", vm.NoticeKey);
        Assert.Equal(CaptionKind.Device, Version(vm, "en", 3).Kind);
        Assert.False(vm.CanSendAgain);
    }

    [Fact]
    public async Task ATranscriptThatCouldNotBeSentIsKeptAndSentAgainWithItsOwnId()
    {
        var (vm, s) = await CreateAsync(new FakeTranscriber());
        vm.RefreshModels();
        vm.Language = "en";
        s.Fail("transcript", StudioApiException.Network("offline", new System.Net.Http.HttpRequestException()));
        s.Fail("transcript", StudioApiException.Network("offline", new System.Net.Http.HttpRequestException()));
        await vm.TranscribeOnDeviceAsync("/videos/one.mp4");
        Assert.Equal(OnDeviceStage.Failed, vm.Stage);
        Assert.Equal("studio.captions.device.sendFailed", vm.ErrorKey);
        Assert.True(vm.CanSendAgain);
        await vm.SendAgainAsync();
        Assert.Equal(OnDeviceStage.Done, vm.Stage);
        Assert.Null(vm.ErrorKey);
        Assert.Equal(3, s.Transcripts.Count);
        Assert.Single(s.Transcripts.Select(t => t.RequestId).Distinct());
        Assert.Equal(3, vm.Versions.Count(v => v.Language == "en"));
    }

    [Fact]
    public async Task ATranscriptTheServerCannotUseIsNotSentAgain()
    {
        var (vm, s) = await CreateAsync(new FakeTranscriber());
        vm.RefreshModels();
        s.Fail("transcript", StudioApiException.FromServer("invalid_transcript", 400, "invalid_transcript"));
        await vm.TranscribeOnDeviceAsync("/videos/one.mp4");
        Assert.Equal("studio.captions.device.invalid", vm.ErrorKey);
        Assert.False(vm.CanSendAgain);
    }

    [Fact]
    public async Task OnDeviceWithNoSpeechSendsNothing()
    {
        var transcriber = new FakeTranscriber { Segments = Array.Empty<TranscriptSegment>() };
        var (vm, s) = await CreateAsync(transcriber);
        vm.RefreshModels();
        vm.Language = "en";
        await vm.TranscribeOnDeviceAsync("/videos/one.mp4");
        Assert.Equal(OnDeviceStage.Failed, vm.Stage);
        Assert.Equal("studio.captions.device.noSpeech", vm.ErrorKey);
        Assert.Empty(s.Transcripts);
    }

    [Fact]
    public async Task AServerWithoutVersionsShowsItsDrafts()
    {
        var (vm, _) = await CreateAsync();
        await ShowAsync(vm, "demo-v5");
        Assert.All(vm.Versions, v => Assert.True(v.IsDraft));
        var l = new Localizer("en");
        var ar = vm.Versions.Single(v => v.Language == "ar");
        Assert.Equal("Draft", CaptionWords.Title(l, ar));
        Assert.Equal("captions-ar", CaptionWords.FileName(ar));
        Assert.Equal("Viewers see captions in this language", CaptionWords.ViewersSee(l, vm.Groups.First(g => g.Published != null)));
        Assert.True(ar.EditedSincePublishing);
        // Deleting the draft leaves what viewers see
        Assert.True(CaptionsViewModel.CanDelete(ar));
    }

    /// <summary>In words: "٩/٢" can be read either way round.</summary>
    [Theory]
    [InlineData("en", CaptionJobStatus.Transcribing, "Transcribing: 2 of 9")]
    [InlineData("en", CaptionJobStatus.Translating, "Translating: 2 of 9")]
    [InlineData("ar", CaptionJobStatus.Transcribing, "جارٍ التفريغ: ٢ من ٩")]
    [InlineData("ar", CaptionJobStatus.Translating, "جارٍ الترجمة: ٢ من ٩")]
    public void HowFarARunIsIsSaidInWords(string language, CaptionJobStatus status, string words)
    {
        var said = CaptionWords.Step(new Localizer(language), new CaptionJob { Status = status, ProgressDone = 2, ProgressTotal = 9 });
        Assert.Equal(words, new string(said.Where(c => c is not ('\u2066' or '\u2067' or '\u2068' or '\u2069' or '\u200E' or '\u200F')).ToArray()));
    }

    [Theory]
    [InlineData("en", 1, "1 Quran suggestion to check")]
    [InlineData("en", 2, "2 Quran suggestions to check")]
    [InlineData("ar", 1, "اقتراح واحد من القرآن بحاجة إلى مراجعة")]
    [InlineData("ar", 3, "٣ اقتراحات من القرآن بحاجة إلى مراجعة")]
    public void QuranSuggestionsAgreeWithTheirNumber(string language, int count, string words)
    {
        var version = new CaptionVersion { Id = "cv_1", Language = "ar", Number = 1, CueCount = 4, PendingQuran = count };
        Assert.EndsWith(words, new string(CaptionWords.Contents(new Localizer(language), version).Where(c => c is not ('\u2066' or '\u2067' or '\u2068' or '\u2069' or '\u200E' or '\u200F')).ToArray()));
    }

    [Theory]
    [InlineData("en", "Version 1", "Automatic translation · ", "From Version 2 · Arabic", "Edited since publishing", "Viewers see Version 1")]
    [InlineData("ar", "النسخة ١", "ترجمة تلقائية، ", "من النسخة ٢، العربية", "عُدّلت بعد النشر", "يرى المشاهدون: النسخة ١")]
    public async Task AVersionIsDescribedInBothLanguages(string language, string title, string made, string source, string badge, string viewers)
    {
        var (vm, _) = await CreateAsync();
        var l = new Localizer(language);
        var version = Version(vm, "en", 1);
        static string Plain(string text) => new(text.Where(c => c is not ('\u2066' or '\u2067' or '\u2068' or '\u2069' or '\u200E' or '\u200F')).ToArray());
        Assert.Equal(title, Plain(CaptionWords.Title(l, version)));
        Assert.StartsWith(made, Plain(CaptionWords.Made(l, version)));
        Assert.Equal(source, Plain(CaptionWords.Source(l, version)!));
        Assert.Equal(badge, l[CaptionWords.Badge(version)!.Value.Key]);
        Assert.Equal(viewers, Plain(CaptionWords.ViewersSee(l, vm.Groups.Single(g => g.Language == "en"))));
        Assert.Equal("captions-en-v1", CaptionWords.FileName(version));
    }

    [Theory]
    [InlineData("")]
    [InlineData("captions-editor")]
    [InlineData("captions-all")]
    [InlineData("captions-translate")]
    [InlineData("captions-publish")]
    [InlineData("captions-runs")]
    [InlineData("captions-old")]
    public async Task TheFramesShowWhatTheyAreOf(string scene)
    {
        var (vm, _) = await CreateAsync();
        await CaptionScenes.RunAsync(vm, scene);
        await ScreensSetup.Until(() => CaptionScenes.Ok(vm, scene));
    }

    [Fact]
    public async Task OpensTheEditorAndClosingReloads()
    {
        var (vm, s) = await CreateAsync();
        await vm.OpenAsync(Version(vm, "ar", 3));
        Assert.NotNull(vm.Editor);
        Assert.True(vm.Editor!.IsRtl);
        var before = s.Count("versions");
        await vm.Editor.CloseAsync();
        Assert.Null(vm.Editor);
        await ScreensSetup.Until(() => s.Count("versions") > before);
    }

    [Fact]
    public async Task LoadsAllPagesPastFirst50VideosAndDeduplicates()
    {
        var (shell, api, t) = await ScreensSetup.ShellAsync();
        var s = new ScriptedServices();
        var all = Enumerable.Range(1, 117).Select(i => new { id = $"vid-{i}", title = $"Video {i}", channelId = "c1", isPublic = true }).ToList();
        t.Responses["get_VideosList"] = req =>
        {
            var cursor = req.Query.TryGetValue("cursor", out var c) ? c : null;
            return cursor switch
            {
                null => FakeTransport.Json(new { data = all.Take(50).ToArray(), cursor = "50" }),
                // Repeat vid-50 at the boundary to verify deduplication
                "50" => FakeTransport.Json(new { data = all.Skip(49).Take(51).ToArray(), cursor = "100" }),
                "100" => FakeTransport.Json(new { data = all.Skip(100).ToArray(), cursor = "" }),
                _ => FakeTransport.Json(new { data = Array.Empty<object>(), cursor = "" }),
            };
        };

        var vm = new CaptionsViewModel(shell, api, s, null) { Pause = (_, _) => Task.CompletedTask };
        await vm.LoadVideosAsync();
        Assert.Equal(117, vm.Videos.Count);
        Assert.Equal("vid-1", vm.Videos[0].Id);
        Assert.Equal("vid-117", vm.Videos[^1].Id);
        Assert.Equal("vid-1", vm.Video!.Id);
        Assert.Equal(3, t.Calls("get_VideosList").Count);
    }

    [Fact]
    public async Task SwitchingChannelMidVideoLoadDropsStaleResults()
    {
        var accounts = new FakeAccounts();
        accounts.Saved.Add(new StudioAccount("u1", null, "A", null, null, false));
        accounts.ActiveId = "u1";
        var c1Page1Release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var c1Page1Started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var c1PagesRequested = 0;

        var transport = new AsyncTransport(async req =>
        {
            if (req.OperationId == "get_ChannelAccessList")
            {
                return FakeTransport.Json(new
                {
                    data = new[]
                    {
                        new { id = "c1", userId = "u1", name = "Channel One", isMain = true, role = "owner", capabilities = Array.Empty<string>() },
                        new { id = "c2", userId = "u1", name = "Channel Two", isMain = false, role = "owner", capabilities = Array.Empty<string>() },
                    },
                });
            }

            if (req.OperationId == "get_VideosList")
            {
                var channel = req.Query["channelId"];
                var cursor = req.Query.TryGetValue("cursor", out var c) ? c : null;
                if (channel == "c1")
                {
                    Interlocked.Increment(ref c1PagesRequested);
                    if (cursor == null)
                    {
                        c1Page1Started.TrySetResult();
                        await c1Page1Release.Task;
                        return FakeTransport.Json(new { data = new[] { new { id = "c1-v1", title = "Old", channelId = "c1", isPublic = true } }, cursor = "page2" });
                    }

                    return FakeTransport.Json(new { data = new[] { new { id = "c1-v2", title = "Old 2", channelId = "c1", isPublic = true } }, cursor = "" });
                }

                return FakeTransport.Json(new { data = new[] { new { id = "c2-v1", title = "New", channelId = "c2", isPublic = true } }, cursor = "" });
            }

            return "{}";
        });

        var api = new StudioApiClient(transport);
        var shell = new StudioShellViewModel(accounts, api);
        await shell.InitializeAsync();
        var s = new ScriptedServices();
        var vm = new CaptionsViewModel(shell, api, s, null) { Pause = (_, _) => Task.CompletedTask };

        var firstLoad = vm.LoadVideosAsync();
        await c1Page1Started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Switch channel while c1 page 1 is still in flight
        shell.SelectChannel(shell.Channels.Single(c => c.Id == "c2"));
        await ScreensSetup.Until(() => vm.Videos.Count == 1 && vm.Videos[0].Id == "c2-v1");

        // Now complete c1 page 1: its result must be dropped and page 2 must never be requested
        c1Page1Release.SetResult();
        await firstLoad;

        Assert.Single(vm.Videos);
        Assert.Equal("c2-v1", vm.Videos[0].Id);
        Assert.Equal("c2-v1", vm.Video!.Id);
        Assert.Equal(1, c1PagesRequested);
    }

    [Fact]
    public async Task DeleteModelAsyncConfirmsDeletesAndRespectsBusyState()
    {
        var transcriber = new FakeTranscriber();
        var (vm, _) = await CreateAsync(transcriber);
        vm.RefreshModels();
        Assert.True(vm.Models.Single(m => m.Id == "base").Installed);

        // Declining confirmation leaves the model installed
        var asked = new List<(string Key, object[] Args)>();
        vm.Confirm = (key, args) =>
        {
            asked.Add((key, args));
            return Task.FromResult(false);
        };
        await vm.DeleteModelAsync("base");
        Assert.Single(asked);
        Assert.Equal("studio.captions.device.removeConfirm", asked[0].Key);
        Assert.Equal(new object[] { "base" }, asked[0].Args);
        Assert.True(vm.Models.Single(m => m.Id == "base").Installed);

        // While on-device transcription is busy, deletion is ignored
        vm.Stage = OnDeviceStage.Transcribing;
        vm.Confirm = (_, _) => Task.FromResult(true);
        await vm.DeleteModelAsync("base");
        Assert.True(vm.Models.Single(m => m.Id == "base").Installed);
        vm.DeleteModel("base");
        Assert.True(vm.Models.Single(m => m.Id == "base").Installed);

        // Once idle and confirmed, the model is removed and notice is shown
        vm.Stage = OnDeviceStage.Idle;
        await vm.DeleteModelAsync("base");
        Assert.False(vm.Models.Single(m => m.Id == "base").Installed);
        Assert.Equal("studio.captions.device.removed", vm.NoticeKey);
        Assert.Null(vm.ErrorKey);

        // Deleting a model when the transcriber throws sets ErrorKey
        await transcriber.DownloadAsync("large", new Progress<double>(), CancellationToken.None);
        vm.RefreshModels();
        transcriber.FailDelete = true;
        await vm.DeleteModelAsync("large");
        Assert.Equal("studio.captions.device.removeFailed", vm.ErrorKey);
    }

    private sealed class AsyncTransport : IApiTransport
    {
        private readonly Func<ApiRequest, Task<string>> _send;

        public AsyncTransport(Func<ApiRequest, Task<string>> send) => _send = send;

        public Task<string> SendAsync(ApiRequest request, CancellationToken cancellationToken = default) => _send(request);

        public Task<IReadOnlyList<Suggestion>> SuggestAsync(string text, string? channelId, int limit, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<Suggestion>>(Array.Empty<Suggestion>());
    }

    private sealed class FakeTranscriber : IOnDeviceTranscriber
    {
        private readonly HashSet<string> _installed = new() { "base" };
        public readonly List<string> Downloaded = new();
        public bool FailDelete;
        public IReadOnlyList<TranscriptSegment> Segments = new[] { new TranscriptSegment(0, 1500, "Hello"), new TranscriptSegment(1500, 3000, "everyone") };

        public bool IsAvailable => true;

        public IReadOnlyList<TranscriptionModel> Models() => new[] { new TranscriptionModel("base", _installed.Contains("base"), 1), new TranscriptionModel("large", _installed.Contains("large"), 2) };

        public Task DownloadAsync(string model, IProgress<double> progress, CancellationToken cancellationToken)
        {
            progress.Report(1);
            Downloaded.Add(model);
            _installed.Add(model);
            return Task.CompletedTask;
        }

        public void DeleteModel(string id)
        {
            if (FailDelete) throw new IOException("locked");
            _installed.Remove(id);
        }

        public Task<IReadOnlyList<TranscriptSegment>> TranscribeAsync(string model, string mediaPath, string? language, IProgress<double> progress, CancellationToken cancellationToken)
        {
            progress.Report(1);
            return Task.FromResult(Segments);
        }
    }
}

public sealed class CueEditorViewModelTests
{
    private static async Task<(CueEditorViewModel Vm, ScriptedServices S)> CreateAsync(string language = "ar")
    {
        var s = new ScriptedServices();
        var version = s.Captions.Source("demo-v1", null, language)!;
        return (new CueEditorViewModel(s, "demo-v1", "c1", await s.VersionAsync("demo-v1", version.Id, "c1")), s);
    }

    [Fact]
    public async Task AConfirmedQuranLineShowsTheOfficialText()
    {
        var (vm, _) = await CreateAsync("ar");
        Assert.Empty(vm.Passages);
        await vm.LoadPassagesAsync();
        var passage = Assert.Single(vm.Passages).Value;
        Assert.Equal("18:1", passage.Label);
        Assert.StartsWith("ٱلْحَمْدُ لِلَّهِ", passage.Text);
        Assert.Equal("المصدر: مؤسسة القرآن", passage.Credit("ar"));
        Assert.Equal("Source: Quran Foundation", passage.Credit("en"));
        // Speech lines never quote the verse: it shows only as the official text.
        Assert.DoesNotContain(vm.Cues.SelectMany(c => c.Segments), s => s.Speech?.Contains("عوجا") == true);
    }

    [Theory]
    [InlineData("السلام عليكم", false, true)]
    [InlineData("Peace be upon you", true, false)]
    [InlineData("«السلام» 12", false, true)]
    [InlineData("12 ...", true, true)]
    [InlineData("", false, false)]
    public async Task EachLineReadsInItsOwnTextsDirection(string text, bool arabicDraft, bool rtl)
    {
        var (vm, _) = await CreateAsync(arabicDraft ? "ar" : "en");
        Assert.Equal(rtl, vm.IsRtlText(text));
    }

    [Fact]
    public void APassageReadsTheServersAnswer()
    {
        using var doc = System.Text.Json.JsonDocument.Parse("""
            {"range":"112:1:1-112:1:4","label":"112:1","surah":{"number":112,"nameArabic":"الإخلاص","nameSimple":"Al-Ikhlas"},
             "ayat":[{"ayah":1,"text":"قُلْ هُوَ ٱللَّهُ أَحَدٌ","partial":false}],"quranComUrl":"https://quran.com/112/1",
             "credit":{"en":"Source: Quran Foundation","ar":"المصدر: مؤسسة القرآن","url":"https://quran.foundation/"},"version":"v1"}
            """);
        var p = CaptionJson.Passage(doc.RootElement);
        Assert.Equal("112:1", p.Label);
        Assert.Equal("قُلْ هُوَ ٱللَّهُ أَحَدٌ", p.Text);
        Assert.Equal("https://quran.foundation/", p.CreditUrl);
    }

    [Fact]
    public async Task TypingInOneSegmentIsOneUndoStep()
    {
        var (vm, _) = await CreateAsync();
        var original = vm.Cues[0].Segments[0].Speech;
        vm.SetText(0, 0, "a");
        vm.SetText(0, 0, "ab");
        vm.SetText(0, 0, "abc");
        Assert.True(vm.IsDirty);
        vm.Undo();
        Assert.Equal(original, vm.Cues[0].Segments[0].Speech);
        Assert.False(vm.IsDirty);
        vm.Redo();
        Assert.Equal("abc", vm.Cues[0].Segments[0].Speech);
    }

    [Fact]
    public async Task OverlappingTimesAreRefused()
    {
        var (vm, _) = await CreateAsync();
        Assert.False(vm.SetTimes(1, 1000, 5000));
        Assert.Equal("studio.captions.editor.badTimes", vm.ErrorKey);
        Assert.False(vm.IsDirty);
        Assert.True(vm.SetTimes(1, 2700, 6000));
        Assert.Null(vm.ErrorKey);
    }

    [Fact]
    public async Task SplitMergeAndDeleteKeepASelection()
    {
        var (vm, _) = await CreateAsync();
        var count = vm.Cues.Count;
        Assert.True(vm.Split(0, 0, 6));
        Assert.Equal(count + 1, vm.Cues.Count);
        Assert.True(vm.MergeWithNext(0));
        Assert.Equal(count, vm.Cues.Count);
        vm.Delete(count - 1);
        Assert.Equal(count - 1, vm.Cues.Count);
        Assert.Equal(count - 2, vm.Selected);
    }

    [Fact]
    public async Task SaveSendsTheChannelAndClearsDirty()
    {
        var (vm, s) = await CreateAsync();
        vm.SetText(0, 0, "مرحبًا");
        Assert.True(await vm.SaveAsync());
        Assert.False(vm.IsDirty);
        Assert.Equal(6, vm.Version.Revision);
        Assert.Equal("c1", s.Channels[s.Calls.LastIndexOf("save")]);
        Assert.Equal("studio.captions.editor.saved", vm.NoticeKey);
    }

    [Fact]
    public async Task ConflictTellsTheCreatorToReopen()
    {
        var (vm, s) = await CreateAsync();
        vm.SetText(0, 0, "x");
        s.Fail("save", StudioApiException.FromServer("draft_conflict", 409, "draft_conflict"));
        Assert.False(await vm.SaveAsync());
        Assert.Equal("studio.captions.editor.conflict", vm.ErrorKey);
        Assert.True(vm.IsDirty);
    }

    [Fact]
    public async Task PublishSavesFirstAndPublishesThatRevision()
    {
        var (vm, s) = await CreateAsync();
        vm.SetText(0, 0, "مرحبًا");
        Assert.True(await vm.PublishAsync());
        Assert.Equal((vm.Version.Id, 6), Assert.Single(s.Publishes));
        Assert.True(vm.Version.Published);
        Assert.False(vm.Version.EditedSincePublishing);
        Assert.Equal("studio.captions.editor.published", vm.NoticeKey);
    }

    private static TaskCompletionSource[] HoldSaves(ScriptedServices s)
    {
        var gates = new[] { new TaskCompletionSource(), new TaskCompletionSource() };
        s.HoldSave = n => gates[n].Task;
        return gates;
    }

    [Fact]
    public async Task AnEditDuringASaveStaysUnsavedAndIsSavedNext()
    {
        var (vm, s) = await CreateAsync();
        var gates = HoldSaves(s);
        var original = vm.Cues[0].Segments[0].Speech;
        vm.SetText(0, 0, "one");
        var first = vm.SaveAsync();
        vm.SetText(0, 0, "two");
        // Ctrl+S again while the first save is on its way waits its turn, and builds on the revision the first one made.
        var second = vm.SaveAsync();
        Assert.Equal((5, "one"), Assert.Single(s.Saves));
        gates[0].SetResult();
        Assert.True(await first);
        Assert.True(vm.IsDirty);
        Assert.Equal("two", vm.Cues[0].Segments[0].Speech);
        gates[1].SetResult();
        Assert.True(await second);
        Assert.Equal(new (int, string?)[] { (5, "one"), (6, "two") }, s.Saves);
        Assert.False(vm.IsDirty);
        Assert.Null(vm.ErrorKey);
        while (vm.CanUndo) vm.Undo();
        Assert.Equal(original, vm.Cues[0].Segments[0].Speech);
    }

    [Fact]
    public async Task PublishIncludesAnEditMadeDuringItsSave()
    {
        var (vm, s) = await CreateAsync();
        var gates = HoldSaves(s);
        vm.SetText(0, 0, "one");
        var publish = vm.PublishAsync();
        vm.SetText(0, 0, "two");
        gates[0].SetResult();
        Assert.Empty(s.Publishes);
        gates[1].SetResult();
        Assert.True(await publish);
        Assert.Equal(new (int, string?)[] { (5, "one"), (6, "two") }, s.Saves);
        Assert.Equal((vm.Version.Id, 7), Assert.Single(s.Publishes));
        Assert.False(vm.IsDirty);
    }

    [Fact]
    public async Task AFailedSaveIsNotPublishedAndDoesNotStopTheNext()
    {
        var (vm, s) = await CreateAsync();
        vm.SetText(0, 0, "one");
        s.Fail("save", StudioApiException.FromServer("server_error", 500, "server_error"));
        Assert.False(await vm.PublishAsync());
        Assert.Empty(s.Publishes);
        Assert.True(vm.IsDirty);
        Assert.True(await vm.PublishAsync());
        Assert.Single(s.Publishes);
    }

    /// <summary>Only a server without versions refuses this: nothing is replaced, and nothing is asked.</summary>
    [Fact]
    public async Task AnUploadedTrackIsNeverReplacedOnAnOldServer()
    {
        var (vm, s) = await CreateAsync();
        s.Fail("publish", StudioApiException.FromServer("replaces_upload", 409, "replaces_upload"));
        vm.Confirm = (key, _) => throw new InvalidOperationException("asked " + key);
        Assert.False(await vm.PublishAsync());
        Assert.Single(s.Publishes);
        Assert.Equal("studio.captions.uploadKept", vm.ErrorKey);
    }

    [Fact]
    public async Task ClosingWithChangesAsks()
    {
        var (vm, _) = await CreateAsync();
        var closed = 0;
        vm.Closed += (_, _) => closed++;
        vm.SetText(0, 0, "x");
        await vm.CloseAsync();
        Assert.Equal(0, closed);
        vm.Confirm = (_, _) => Task.FromResult(true);
        await vm.CloseAsync();
        Assert.Equal(1, closed);
    }

    [Fact]
    public async Task EnglishIsLeftToRight()
    {
        var (vm, _) = await CreateAsync("en");
        Assert.False(vm.IsRtl);
    }

    [Theory]
    [InlineData(0, "0:00.000")]
    [InlineData(61_500, "1:01.500")]
    [InlineData(3_723_004, "1:02:03.004")]
    public void TimeRoundTrips(int ms, string text)
    {
        Assert.Equal(text, CueEditorViewModel.Time(ms));
        Assert.Equal(ms, CueEditorViewModel.ParseTime(text));
    }

    [Fact]
    public void BadTimesDoNotParse()
    {
        Assert.Null(CueEditorViewModel.ParseTime("abc"));
        Assert.Null(CueEditorViewModel.ParseTime(""));
    }
}

public sealed class InsightsViewModelTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 10, 15, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task ChannelLoadsSummaryDailyAndTopVideosByPeriodViews()
    {
        var (shell, api, _) = await ScreensSetup.ShellAsync();
        var s = new ScriptedServices();
        var vm = new InsightsViewModel(shell, api, s, () => Now);
        await vm.LoadAsync();
        Assert.Equal(6340, vm.Summary!.TotalViews);
        Assert.Equal(28, vm.Daily.Count);
        Assert.Equal(new[] { "demo-v1", "demo-v2" }, vm.VideoStats.Select(v => v.VideoId));
        Assert.Null(vm.Retention);
        Assert.Equal(new DateTimeOffset(2026, 10, 14, 0, 0, 0, TimeSpan.Zero), vm.Period().From);
    }

    [Fact]
    public async Task VideoScopeLoadsItsStatsAndRetention()
    {
        var (shell, api, _) = await ScreensSetup.ShellAsync();
        var s = new ScriptedServices();
        var vm = new InsightsViewModel(shell, api, s, () => Now);
        vm.VideoId = "demo-v2";
        await vm.LoadAsync();
        Assert.Equal("demo-v2", vm.SelectedVideo!.VideoId);
        Assert.Equal(RetentionCurve.Buckets, vm.Retention!.Points!.Count);
        var csv = vm.ExportRetention(new[] { "pct", "share" });
        Assert.NotNull(csv);
        Assert.EndsWith(".csv", csv!.Value.FileName, StringComparison.Ordinal);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, csv.Value.Bytes.Take(3));
    }

    [Fact]
    public async Task ChartMetricSwitchesBetweenViewsAndWatchHours()
    {
        var (shell, api, _) = await ScreensSetup.ShellAsync();
        var vm = new InsightsViewModel(shell, api, new ScriptedServices(), () => Now);
        await vm.LoadAsync();
        Assert.Equal(vm.Daily.Select(d => (double)d.Views), vm.DailySeries);
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        vm.Metric = "watch";
        Assert.Contains(nameof(InsightsViewModel.DailySeries), changed);
        Assert.Equal(vm.Daily.Select(d => Math.Round(d.WatchTimeSeconds / 3600, 1)), vm.DailySeries);
    }

    [Fact]
    public async Task RebuildingAnalyticsSaysSo()
    {
        var (shell, api, _) = await ScreensSetup.ShellAsync();
        var s = new ScriptedServices();
        s.Fail("summary", StudioApiException.FromServer("rebuilding", 503, "rebuilding"));
        var vm = new InsightsViewModel(shell, api, s, () => Now);
        await vm.LoadAsync();
        Assert.Equal("studio.insights.rebuilding", vm.ErrorKey);
    }

    [Fact]
    public async Task DailyCsvHasIsoDatesAndTheGivenHeader()
    {
        var (shell, api, _) = await ScreensSetup.ShellAsync();
        var vm = new InsightsViewModel(shell, api, new ScriptedServices(), () => Now) { Days = 7 };
        await vm.LoadAsync();
        var (name, bytes) = vm.ExportDaily(new[] { "Date", "Views", "Watch time (minutes)", "Likes", "Comments", "Subscribers" });
        var text = System.Text.Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        Assert.StartsWith("Date,Views", text);
        Assert.Contains("2026-11-04", text, StringComparison.Ordinal);
        Assert.Contains("daily", name, StringComparison.Ordinal);
    }
}

public sealed class InstitutionViewModelTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory().FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    private static async Task<(InstitutionViewModel Vm, ScriptedServices S)> CreateAsync(string role = "owner")
    {
        var (shell, _, _) = await ScreensSetup.ShellAsync(role);
        var s = new ScriptedServices();
        var vm = new InstitutionViewModel(shell, s);
        await vm.LoadAsync();
        return (vm, s);
    }

    [Fact]
    public async Task OwnerEditsSavesAndReverts()
    {
        var (vm, s) = await CreateAsync();
        Assert.True(vm.CanEdit);
        Assert.Null(s.Channels[s.Calls.IndexOf("kit")]);
        vm.Edit(k => k.Primary = "#112233");
        Assert.True(vm.IsDirty);
        vm.Revert();
        Assert.False(vm.IsDirty);
        vm.Edit(k => k.NameEn = "New name");
        await vm.SaveAsync();
        Assert.False(vm.IsDirty);
        Assert.Equal("New name", vm.State!.Kit.NameEn);
        Assert.Equal("studio.brand.saved", vm.NoticeKey);
    }

    [Fact]
    public async Task InvalidColourIsCaughtBeforeSending()
    {
        var (vm, s) = await CreateAsync();
        vm.Edit(k => k.TextColor = "red");
        await vm.SaveAsync();
        Assert.Equal("studio.brand.invalid.colors_text", vm.ErrorKey);
        Assert.Equal(0, s.Count("saveKit"));
    }

    [Fact]
    public async Task TeamMembersSeeTheOwnersKitReadOnly()
    {
        var (vm, s) = await CreateAsync("editor");
        Assert.Equal("c1", s.Channels[s.Calls.IndexOf("kit")]);
        Assert.False(vm.CanEdit);
        vm.Edit(k => k.Primary = "#000000");
        Assert.False(vm.IsDirty);
        await vm.DeleteAssetAsync(vm.Library!.Assets[0]);
        Assert.Equal(0, s.Count("deleteAsset"));
    }

    [Fact]
    public async Task DeletingAKitAssetWarnsAndReloadsTheKit()
    {
        var (vm, s) = await CreateAsync();
        var asked = new List<string>();
        vm.Confirm = (key, _) =>
        {
            asked.Add(key);
            return Task.FromResult(true);
        };
        await vm.DeleteAssetAsync(vm.Library!.Assets.Single(a => a.Id == "asset-logo"));
        await vm.DeleteAssetAsync(vm.Library!.Assets.Single(a => a.Id == "asset-bg"));
        Assert.Equal(new[] { "studio.assets.deleteUsed", "studio.assets.deleteConfirm" }, asked);
        Assert.Null(vm.Kit.Logo);
        Assert.DoesNotContain(vm.Library.Assets, a => a.Id is "asset-logo" or "asset-bg");
    }

    [Fact]
    public async Task ADownloadSaysUnderItsFileHowItWent()
    {
        var (vm, _) = await CreateAsync();
        var asset = vm.Library!.Assets[0];
        await vm.DownloadAssetAsync(asset, () => Task.FromResult<string?>(null));
        Assert.Null(vm.DownloadMessage);

        // Said again when the same place refuses again
        var told = 0;
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(vm.DownloadMessage) && vm.DownloadMessage != null) told++; };
        for (var i = 0; i < 2; i++) await vm.DownloadAssetAsync(asset, () => throw new IOException());
        Assert.Equal((asset.Id, "studio.insights.noFolder", 2), (vm.DownloadMessage!.AssetId, vm.DownloadMessage.Message.Key, told));

        await vm.DownloadAssetAsync(asset, () => Task.FromResult<string?>(Path.Combine(_dir, "gone", "logo.png")));
        Assert.Equal("studio.live.obs.failedFolder", vm.DownloadMessage!.Message.Key);

        var file = Path.Combine(_dir, "saved.png");
        await vm.DownloadAssetAsync(asset, () => Task.FromResult<string?>(file));
        Assert.Equal(("studio.assets.downloaded", false), (vm.DownloadMessage!.Message.Key, vm.DownloadMessage.Message.IsError));
        Assert.True(File.Exists(file));
    }

    [Fact]
    public async Task AddsAFileAndMapsServerRefusals()
    {
        var (vm, s) = await CreateAsync();
        var path = Path.Combine(_dir, "logo.png");
        await File.WriteAllBytesAsync(path, new byte[] { 1, 2, 3 });
        await vm.AddAssetAsync(path);
        Assert.Equal("studio.assets.added", vm.NoticeKey);
        Assert.Contains(vm.Library!.Assets, a => a.Name == "logo");

        s.Fail("addAsset", StudioApiException.FromServer("unsupported_type", 415, "unsupported_type"));
        await vm.AddAssetAsync(path);
        Assert.Equal("studio.assets.unsupported", vm.ErrorKey);

        var empty = Path.Combine(_dir, "empty.png");
        await File.WriteAllBytesAsync(empty, Array.Empty<byte>());
        var before = s.Count("addAsset");
        await vm.AddAssetAsync(empty);
        Assert.Equal("studio.assets.empty", vm.ErrorKey);
        Assert.Equal(before, s.Count("addAsset"));
    }
}

public sealed class PreEncodeCoordinatorTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory().FullName;

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    private static UploadSnapshot Snap(string id, UploadPhase phase, string? videoId) => new(id, "/v.mp4", "V", phase, 0, 100, videoId, null);

    private PreEncodeCoordinator Create(DemoRenditionPackaging media, IRenditionsApi api)
    {
        return new PreEncodeCoordinator(() => new LocalRenditionJob(media, media, media, api)
        {
            ConfigureUploader = u =>
            {
                u.Read = _ => new byte[] { 0, 0, 0, 0, 0, 0, 0, 0 };
                u.Pause = (_, _) => Task.CompletedTask;
            },
        }, _dir);
    }

    [Fact]
    public async Task StartsOnceTheVideoExistsAndCleansUp()
    {
        var c = Create(new DemoRenditionPackaging(), new DemoStudioServices());
        c.Want("u1", "/v.mp4", "c1");
        c.Observe(new[] { Snap("u1", UploadPhase.Starting, null) });
        Assert.Null(c.StatusOf("u1"));
        c.Observe(new[] { Snap("u1", UploadPhase.Uploading, "vid1") });
        Assert.NotNull(c.StatusOf("u1"));
        var finished = new TaskCompletionSource();
        c.Changed += (_, _) =>
        {
            if (c.StatusOf("u1")?.Outcome != null) finished.TrySetResult();
        };
        if (c.StatusOf("u1")?.Outcome == null) await finished.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(RenditionOutcomeKind.Ready, c.StatusOf("u1")!.Outcome);
        Assert.False(Directory.Exists(Path.Combine(_dir, "u1")));

        // Not run twice
        c.Observe(new[] { Snap("u1", UploadPhase.Uploading, "vid1") });
        Assert.Equal(RenditionOutcomeKind.Ready, c.StatusOf("u1")!.Outcome);
    }

    [Fact]
    public void UploadsNotWantedAreIgnored()
    {
        var c = Create(new DemoRenditionPackaging(), new DemoStudioServices());
        c.Observe(new[] { Snap("u2", UploadPhase.Uploading, "vid2") });
        Assert.Null(c.StatusOf("u2"));
    }

    [Fact]
    public async Task CancellingTheUploadCancelsThePreEncode()
    {
        var c = Create(new DemoRenditionPackaging(), new DemoStudioServices());
        c.Want("u3", "/v.mp4", "c1");
        c.Observe(new[] { Snap("u3", UploadPhase.Uploading, "vid3") });
        c.Observe(new[] { Snap("u3", UploadPhase.Cancelled, "vid3") });
        await ScreensSetup.Until(() => c.StatusOf("u3")?.Outcome != null);
        Assert.Equal(RenditionOutcomeKind.Cancelled, c.StatusOf("u3")!.Outcome);
    }

    [Fact]
    public async Task OnlyAsManyAsUploadSpeedAllowsRunAtOnce()
    {
        var c = Create(new DemoRenditionPackaging(), new DemoStudioServices());
        c.MaxRunning = 1;
        c.Want("u4", "/v.mp4", "c1");
        c.Want("u5", "/v.mp4", "c1");
        c.Want("u6", "/v.mp4", "c1");
        var uploading = new[] { Snap("u4", UploadPhase.Uploading, "vid4"), Snap("u5", UploadPhase.Uploading, "vid5"), Snap("u6", UploadPhase.Uploading, "vid6") };
        c.Observe(uploading);
        Assert.False(c.StatusOf("u4")!.Waiting);
        Assert.Equal("studio.upload.preEncode.waiting", c.StatusOf("u5")!.LabelKey);
        Assert.True(c.StatusOf("u6")!.Waiting);

        // u6's upload ends while it waits: the server encodes it
        c.Observe(new[] { Snap("u6", UploadPhase.Done, "vid6") });
        Assert.Equal(RenditionOutcomeKind.TooLate, c.StatusOf("u6")!.Outcome);

        // u5 takes its turn once u4 is done
        await ScreensSetup.Until(() => c.StatusOf("u4")?.Outcome != null);
        c.Observe(uploading.Take(2).ToArray());
        Assert.False(c.StatusOf("u5")!.Waiting);
        await ScreensSetup.Until(() => c.StatusOf("u5")?.Outcome != null);
        Assert.Equal(RenditionOutcomeKind.Ready, c.StatusOf("u5")!.Outcome);
        Assert.Equal(RenditionOutcomeKind.TooLate, c.StatusOf("u6")!.Outcome);
    }
}
