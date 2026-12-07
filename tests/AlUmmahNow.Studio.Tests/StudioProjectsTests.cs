using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Demo;
using AlUmmahNow.Studio.Engines;
using AlUmmahNow.Studio.Shell;
using AlUmmahNow.Studio.Timeline;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

/// <summary>
/// Server Studio Projects &amp; Timeline Parity (§4b): HTTP client contract matching <c>projects.ts</c>,
/// cut range with undo/redo, append channel video, save with revision conflict + reload, server MP4 export polling
/// and safe download, publish (replace / draft / restore), caption timing review dismiss, and channel/video switch
/// generation guards.
/// </summary>
public sealed class StudioProjectsTests : IDisposable
{
    private readonly FakeHttpServer _server = new();
    private readonly StudioHttpClient _http;
    private readonly StudioProjectsClient _client;
    private readonly string _dir = Directory.CreateTempSubdirectory("aun-studio-projects-").FullName;

    public StudioProjectsTests()
    {
        _http = new StudioHttpClient(new Uri(_server.BaseUri, "v1"), _ => Task.FromResult("tok"), "AlUmmahNowStudio/test", "en");
        _client = new StudioProjectsClient(_http);
    }

    public void Dispose()
    {
        _http.Dispose();
        _server.Dispose();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    private const string SampleProjectJson = """
        {"schemaVersion":1,"id":"project-v1","metadata":{"title":"Intro","createdAtMs":1700000000000,"updatedAtMs":1700000000000},
         "settings":{"width":1280,"height":720,"fps":30,"sampleRate":48000,"channels":2},
         "sources":[{"id":"source","path":"aun:video:v1","durationMs":30000,"video":{"codec":"h264","width":1280,"height":720,"fps":30}}],
         "tracks":[{"id":"video","kind":"video","clips":[{"id":"clip","sourceId":"source","inMs":0,"outMs":30000,"timelineStartMs":0}]}],
         "transitions":[],"markers":[]}
        """;

    // ---- HTTP protocol / contract tests --------------------------------------------------------

    [Fact]
    public async Task GetAndSaveProjectMatchServerContractAndDetectConflicts()
    {
        _server.On("GET /v1/api/studio/projects/v1", 200,
            $$$"""{"success":true,"data":{"project":{{{SampleProjectJson}}},"revision":"rev-1","captionTimingReview":true,"activeExportId":"exp-0"}}""");

        var loaded = await _client.GetProjectAsync("c1", "v1");
        Assert.Equal("rev-1", loaded.Revision);
        Assert.True(loaded.CaptionTimingReview);
        Assert.Equal("exp-0", loaded.ActiveExportId);
        Assert.Equal("c1", _server.Calls("GET /v1/api/studio/projects/v1").Single().Headers["channelId"]);

        _server.On("PUT /v1/api/studio/projects/v1", 200,
            $$$"""{"success":true,"data":{"project":{{{SampleProjectJson}}},"revision":"rev-2","captionTimingReview":false}}""");

        var saved = await _client.SaveProjectAsync("c1", "v1", "rev-1", SampleProjectJson);
        Assert.Equal("rev-2", saved.Revision);
        Assert.False(saved.CaptionTimingReview);
        Assert.Null(saved.ActiveExportId);

        var putCall = _server.Calls("PUT /v1/api/studio/projects/v1").Single();
        Assert.Equal("c1", putCall.Headers["channelId"]);
        using var sent = JsonDocument.Parse(putCall.Text);
        Assert.Equal("rev-1", sent.RootElement.GetProperty("revision").GetString());
        Assert.Equal("project-v1", sent.RootElement.GetProperty("project").GetProperty("id").GetString());

        // 409 project_changed conflict
        _server.On("PUT /v1/api/studio/projects/v1", 409, """{"success":false,"error":"project_changed"}""");
        var ex = await Assert.ThrowsAsync<StudioApiException>(() => _client.SaveProjectAsync("c1", "v1", "rev-1", SampleProjectJson));
        Assert.Equal(409, ex.Status);
        Assert.Equal("project_changed", ex.Code);
        Assert.True(StudioProjectsRules.IsProjectConflict(ex));
    }

    [Fact]
    public async Task TimelineSourceExportPublishAndCaptionDismissRoutesMatchContract()
    {
        _server.On("GET /v1/api/studio/projects/v1/sources/v2", 200,
            """{"success":true,"data":{"source":{"id":"source-v2","path":"aun:video:v2","durationMs":15000,"video":{"codec":"h264","width":1280,"height":720,"fps":30}},"title":"Part 2","playUrl":"https://cdn.example/v2.mp4"}}""");
        var src = await _client.GetTimelineSourceAsync("c1", "v1", "v2");
        Assert.Equal("source-v2", src.SourceId);
        Assert.Equal("aun:video:v2", src.Path);
        Assert.Equal(15000, src.DurationMs);
        Assert.Equal("Part 2", src.Title);
        Assert.Equal("c1", _server.Calls("GET /v1/api/studio/projects/v1/sources/v2").Single().Headers["channelId"]);

        _server.On("POST /v1/api/studio/projects/v1/exports", 200, """{"success":true,"data":{"exportId":"rev-2","status":"queued"}}""");
        var created = await _client.CreateExportAsync("c1", "v1", "rev-2");
        Assert.Equal("rev-2", created.ExportId);
        Assert.Equal(StudioExportStatus.Queued, created.Status);
        Assert.Equal("""{"revision":"rev-2"}""", _server.Calls("POST /v1/api/studio/projects/v1/exports").Single().Text);

        _server.On("GET /v1/api/studio/projects/v1/exports/rev-2", 200, """{"success":true,"data":{"exportId":"rev-2","status":"ready"}}""");
        var ready = await _client.GetExportAsync("c1", "v1", "rev-2");
        Assert.Equal(StudioExportStatus.Ready, ready.Status);

        _server.On("POST /v1/api/studio/projects/v1/exports/rev-2/publish", 200,
            """{"success":true,"data":{"videoId":"v1","status":"processing"}}""");
        var pub = await _client.PublishExportAsync("c1", "v1", "rev-2", StudioPublishMode.Replace);
        Assert.Equal("v1", pub.VideoId);
        Assert.Equal(StudioPublicationStatus.Processing, pub.Status);
        Assert.Equal("""{"mode":"replace"}""", _server.Calls("POST /v1/api/studio/projects/v1/exports/rev-2/publish").Single().Text);

        _server.On("GET /v1/api/studio/projects/v1/exports/rev-2/publish", 200,
            """{"success":true,"data":{"videoId":"v1","status":"ready","captionTimingReview":true}}""");
        var pubState = await _client.GetPublicationAsync("c1", "v1", "rev-2", StudioPublishMode.Replace);
        Assert.Equal(StudioPublicationStatus.Ready, pubState.Status);
        Assert.True(pubState.CaptionTimingReview);
        Assert.Equal("?mode=replace", _server.Calls("GET /v1/api/studio/projects/v1/exports/rev-2/publish").Single().Query);

        _server.On("DELETE /v1/api/studio/projects/v1/caption-timing-review", 200, """{"success":true,"data":true}""");
        await _client.DismissCaptionTimingReviewAsync("c1", "v1");
        Assert.Single(_server.Calls("DELETE /v1/api/studio/projects/v1/caption-timing-review"));
    }

    [Fact]
    public async Task DownloadExportStreamsBytesRefusesRedirectsAndSegmentsIds()
    {
        var payload = Encoding.ASCII.GetBytes("FAKE-MP4-BYTES-1234567890");
        _server.On("GET /v1/api/studio/projects/v1/exports/rev-2/download", 200, Encoding.ASCII.GetString(payload));

        using var ms = new MemoryStream();
        await _client.DownloadExportAsync("c1", "v1", "rev-2", ms);
        Assert.Equal(payload, ms.ToArray());
        var call = _server.Calls("GET /v1/api/studio/projects/v1/exports/rev-2/download").Single();
        Assert.Equal("c1", call.Headers["channelId"]);
        Assert.Equal("Bearer tok", call.Headers["Authorization"]);

        // Redirects are NEVER followed (prevents bearer token leakage to third-party origins).
        _server.On("GET /v1/api/studio/projects/v1/exports/rev-redir/download", 302, """{"error":"redirect"}""");
        using var ms2 = new MemoryStream();
        var ex = await Assert.ThrowsAsync<StudioApiException>(() => _client.DownloadExportAsync("c1", "v1", "rev-redir", ms2));
        Assert.Equal(302, ex.Status);
        Assert.Equal(0, ms2.Length);

        // Path traversal is neutralized by StudioHttpClient.Segment.
        _server.On("GET /v1/api/studio/projects/_invalid_", 404, """{"success":false,"error":"video_not_found"}""");
        var bad = await Assert.ThrowsAsync<StudioApiException>(() => _client.GetProjectAsync("c1", "../secret"));
        Assert.Equal(404, bad.Status);
        Assert.Single(_server.Calls("GET /v1/api/studio/projects/_invalid_"));
    }

    // ---- EditorViewModel CutRange & ServerProjectViewModel tests --------------------------------

    [Fact]
    public void CutRangeRippleDeletesAndSupportsUndoRedo()
    {
        var editor = MakeEditor();
        Assert.True(editor.LoadServerProject(SampleProjectJson, new Dictionary<string, string> { ["v1"] = "Intro" }));
        Assert.Single(editor.Clips);
        Assert.Equal(30_000, editor.Timeline.DurationMs);

        // Cannot cut entire timeline (covers all clips).
        Assert.False(editor.CanCutRange(0, 30_000));
        Assert.False(editor.CutRange(0, 30_000));
        Assert.Equal("studio.editor.error.cutRange", editor.ErrorKey);

        // Cut 5s..15s -> leaves 0..5s and 5s..20s (total 20s).
        Assert.True(editor.CanCutRange(5_000, 15_000));
        Assert.True(editor.CutRange(5_000, 15_000));
        Assert.Equal(2, editor.Clips.Count);
        Assert.Equal(20_000, editor.Timeline.DurationMs);
        Assert.Equal(5_000, editor.PlayheadMs);
        Assert.True(editor.CanUndo);

        editor.Undo();
        Assert.Single(editor.Clips);
        Assert.Equal(30_000, editor.Timeline.DurationMs);

        editor.Redo();
        Assert.Equal(2, editor.Clips.Count);
        Assert.Equal(20_000, editor.Timeline.DurationMs);
    }

    [Fact]
    public async Task SaveConflictShowsReloadAndReloadClearsConflict()
    {
        var (shell, api) = await MakeShellAsync();
        var editor = MakeEditor();
        var fakeProjects = new FakeProjectsApi();
        fakeProjects.SetProject("v1", new StudioProjectState(SampleProjectJson, "rev-1"));
        using var vm = new ServerProjectViewModel(shell, api, fakeProjects, editor, InstantDelay);

        Assert.True(await vm.OpenVideoByIdAsync("v1", "Intro"));
        Assert.True(vm.IsServerMode);
        Assert.Equal("rev-1", vm.Revision);

        // Edit locally, while another session saves rev-remote on the server.
        Assert.True(editor.CutRange(5_000, 10_000));
        Assert.True(vm.CanSave);
        fakeProjects.SetProject("v1", new StudioProjectState(SampleProjectJson, "rev-remote"));

        Assert.False(await vm.SaveProjectAsync());
        Assert.True(vm.HasConflict);
        Assert.Equal("studio.editor.server.conflict", vm.Notice?.Key);

        // Reload loads the latest revision and clears the conflict banner.
        Assert.True(await vm.ReloadProjectAsync());
        Assert.False(vm.HasConflict);
        Assert.Equal("rev-remote", vm.Revision);
        Assert.False(editor.IsDirty);
    }

    [Fact]
    public async Task SaveAuthRequiredMovesShellToReauth()
    {
        var (shell, api) = await MakeShellAsync();
        var editor = MakeEditor();
        var fakeProjects = new FakeProjectsApi();
        fakeProjects.SetProject("v1", new StudioProjectState(SampleProjectJson, "rev-1"));
        using var vm = new ServerProjectViewModel(shell, api, fakeProjects, editor, InstantDelay);

        Assert.True(await vm.OpenVideoByIdAsync("v1", "Intro"));
        Assert.True(editor.CutRange(5_000, 10_000));
        fakeProjects.SaveError = new AuthRequiredException("401");

        Assert.False(await vm.SaveProjectAsync());
        Assert.Equal(ShellState.NeedsReauth, shell.State);
        Assert.False(vm.HasConflict);
    }

    [Fact]
    public async Task AppendChannelVideoReusesPrimaryAndFetchesOtherChannelVideos()
    {
        var (shell, api) = await MakeShellAsync();
        var editor = MakeEditor();
        var fakeProjects = new FakeProjectsApi();
        fakeProjects.SetProject("v1", new StudioProjectState(SampleProjectJson, "rev-1"));
        fakeProjects.Sources["v2"] = new StudioTimelineSource(
            """{"id":"source-v2","path":"aun:video:v2","durationMs":12000,"video":{"codec":"h264","width":1280,"height":720,"fps":30}}""",
            "source-v2", "aun:video:v2", 12_000, "Second Video", "");

        using var vm = new ServerProjectViewModel(shell, api, fakeProjects, editor, InstantDelay);
        await vm.LoadVideosAsync();
        Assert.True(await vm.OpenVideoByIdAsync("v1", "Intro"));

        // Appending v1 reuses sources[0] with zero GetTimelineSourceAsync calls.
        var v1 = new StudioVideo { Id = "v1", Title = "Intro", Status = StudioVideoStatus.Ready };
        Assert.True(await vm.AppendChannelVideoAsync(v1));
        Assert.Equal(0, fakeProjects.SourceCalls);
        Assert.Equal(2, editor.Clips.Count);
        Assert.Equal(60_000, editor.Timeline.DurationMs);

        // Appending v2 calls GetTimelineSourceAsync and appends it.
        var v2 = new StudioVideo { Id = "v2", Title = "Second Video", Status = StudioVideoStatus.Ready };
        Assert.True(await vm.AppendChannelVideoAsync(v2));
        Assert.Equal(1, fakeProjects.SourceCalls);
        Assert.Equal(3, editor.Clips.Count);
        Assert.Equal(72_000, editor.Timeline.DurationMs);
        Assert.Equal("Second Video", editor.SourceNames["source-v2"]);

        // Undo removes the appended clip.
        editor.Undo();
        Assert.Equal(2, editor.Clips.Count);
        Assert.Equal(60_000, editor.Timeline.DurationMs);
    }

    [Fact]
    public async Task ExportPollsHandlesFailureRetryAndDownloadsAtomically()
    {
        var (shell, api) = await MakeShellAsync();
        var editor = MakeEditor();
        var fakeProjects = new FakeProjectsApi();
        fakeProjects.SetProject("v1", new StudioProjectState(SampleProjectJson, null));
        fakeProjects.ExportSequence.Enqueue(new StudioExportState("rev-1", StudioExportStatus.Queued));
        fakeProjects.ExportSequence.Enqueue(new StudioExportState("rev-1", StudioExportStatus.Failed, "transcode_error"));
        fakeProjects.ExportSequence.Enqueue(new StudioExportState("rev-1", StudioExportStatus.Queued));
        fakeProjects.ExportSequence.Enqueue(new StudioExportState("rev-1", StudioExportStatus.Ready));

        using var vm = new ServerProjectViewModel(shell, api, fakeProjects, editor, InstantDelay);
        Assert.True(await vm.OpenVideoByIdAsync("v1", "Intro"));

        // First export auto-saves (revision was null), queues, then polls -> Failed.
        Assert.True(await vm.StartExportAsync());
        await WaitUntilAsync(() => vm.Export?.Status == StudioExportStatus.Failed);
        Assert.Equal("transcode_error", vm.Export?.FailureReason);
        Assert.Equal(1, fakeProjects.SaveCalls);

        // Retry queues again and polls -> Ready.
        Assert.True(await vm.RetryExportAsync());
        await WaitUntilAsync(() => vm.Export?.Status == StudioExportStatus.Ready);
        Assert.True(vm.CanDownloadExport);

        // Download writes complete MP4 atomically.
        var outPath = Path.Combine(_dir, "export.mp4");
        Assert.True(await vm.DownloadExportAsync(outPath));
        Assert.True(File.Exists(outPath));
        Assert.Equal(fakeProjects.DownloadBytes, await File.ReadAllBytesAsync(outPath));
        Assert.Equal("studio.editor.server.downloaded", vm.Notice?.Key);

        // Failed download leaves no partial file behind.
        fakeProjects.FailDownload = true;
        var badPath = Path.Combine(_dir, "failed.mp4");
        Assert.False(await vm.DownloadExportAsync(badPath));
        Assert.False(File.Exists(badPath));
        Assert.Empty(Directory.GetFiles(_dir, "failed.mp4.part-*"));
    }

    [Fact]
    public async Task PublishReplaceDraftRestoreAndCaptionReviewDismissWorkEndToEnd()
    {
        var (shell, api) = await MakeShellAsync();
        var editor = MakeEditor();
        var fakeProjects = new FakeProjectsApi();
        fakeProjects.SetProject("v1", new StudioProjectState(SampleProjectJson, "rev-1"));
        fakeProjects.ExportSequence.Enqueue(new StudioExportState("rev-1", StudioExportStatus.Ready));

        var confirmAnswer = false;
        var confirmKeys = new List<string>();
        string? openedDraft = null;
        using var vm = new ServerProjectViewModel(shell, api, fakeProjects, editor, InstantDelay)
        {
            Confirm = (key, _) =>
            {
                confirmKeys.Add(key);
                return Task.FromResult(confirmAnswer);
            },
            OpenDraftVideo = id => openedDraft = id,
        };

        Assert.True(await vm.OpenVideoByIdAsync("v1", "Intro"));
        Assert.Equal(StudioExportStatus.Ready, vm.Export?.Status);

        // Replace declined -> does not call API.
        confirmAnswer = false;
        Assert.False(await vm.PublishAsync(StudioPublishMode.Replace));
        Assert.Equal(new[] { "studio.editor.server.replaceConfirm" }, confirmKeys);
        Assert.Equal(0, fakeProjects.PublishCalls);

        // Replace confirmed -> polls processing -> ready -> updates ActiveExportId + CaptionTimingReview.
        confirmAnswer = true;
        fakeProjects.PublishSequence.Enqueue(new StudioPublication("v1", StudioPublicationStatus.Processing));
        fakeProjects.PublishSequence.Enqueue(new StudioPublication("v1", StudioPublicationStatus.Ready, captionTimingReview: true));
        Assert.True(await vm.PublishAsync(StudioPublishMode.Replace));
        await WaitUntilAsync(() => vm.Publication?.Status == StudioPublicationStatus.Ready);
        Assert.Equal("rev-1", vm.ActiveExportId);
        Assert.True(vm.CaptionTimingReview);
        Assert.True(vm.CanRestoreOriginal);

        // Dismiss caption timing review.
        Assert.True(await vm.DismissCaptionReviewAsync());
        Assert.False(vm.CaptionTimingReview);
        Assert.Equal(1, fakeProjects.DismissCalls);

        // Save as new draft -> no confirm required -> Ready -> OpenPublishedDraft works.
        fakeProjects.PublishSequence.Enqueue(new StudioPublication("draft-99", StudioPublicationStatus.Ready));
        Assert.True(await vm.PublishAsync(StudioPublishMode.Draft));
        Assert.Equal("draft-99", vm.PublishedDraftVideoId);
        vm.OpenPublishedDraft();
        Assert.Equal("draft-99", openedDraft);

        // Restore original -> requires confirmation -> uses ActiveExportId -> clears ActiveExportId.
        confirmKeys.Clear();
        confirmAnswer = true;
        fakeProjects.PublishSequence.Enqueue(new StudioPublication("v1", StudioPublicationStatus.Ready, captionTimingReview: false));
        Assert.True(await vm.PublishAsync(StudioPublishMode.Revert));
        Assert.Equal(new[] { "studio.editor.server.restoreConfirm" }, confirmKeys);
        Assert.Null(vm.ActiveExportId);
        Assert.False(vm.CanRestoreOriginal);
    }

    [Fact]
    public async Task ChannelSwitchCancelsExportPollingAndIgnoresStaleResponses()
    {
        var (shell, api) = await MakeShellAsync(twoChannels: true);
        var editor = MakeEditor();
        var fakeProjects = new FakeProjectsApi();
        fakeProjects.SetProject("v1", new StudioProjectState(SampleProjectJson, "rev-1"));
        fakeProjects.ExportSequence.Enqueue(new StudioExportState("rev-1", StudioExportStatus.Queued));

        var pollStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pollCancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releasePoll = new TaskCompletionSource<StudioExportState>(TaskCreationOptions.RunContinuationsAsynchronously);
        var exportCalls = 0;
        fakeProjects.OnGetExport = (_, _, _, ct) =>
        {
            if (Interlocked.Increment(ref exportCalls) == 1)
            {
                // Initial status check during OpenVideoByIdAsync returns Queued, which starts polling.
                return Task.FromResult(new StudioExportState("rev-1", StudioExportStatus.Queued));
            }

            pollStarted.TrySetResult(true);
            ct.Register(() => pollCancelled.TrySetResult(true));
            return releasePoll.Task;
        };

        using var vm = new ServerProjectViewModel(shell, api, fakeProjects, editor, InstantDelay);
        Assert.True(await vm.OpenVideoByIdAsync("v1", "Intro"));
        await pollStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Switch channel while export poll is in flight.
        shell.SelectChannel(shell.Channels[1]);
        await pollCancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(vm.IsServerMode);
        Assert.Null(vm.ActiveVideo);
        Assert.Null(vm.Export);

        // Even if the in-flight task now completes with Ready, it must be ignored.
        releasePoll.TrySetResult(new StudioExportState("rev-1", StudioExportStatus.Ready));
        await Task.Delay(50);
        Assert.Null(vm.Export);
        Assert.False(vm.IsServerMode);
    }

    [Fact]
    public async Task EditorWithoutUploadPermissionCannotPublish()
    {
        var (shell, api) = await MakeShellAsync(capabilities: new[] { "video.edit" }, role: "editor");
        var editor = MakeEditor();
        var fakeProjects = new FakeProjectsApi();
        fakeProjects.SetProject("v1", new StudioProjectState(SampleProjectJson, "rev-1", activeExportId: "rev-1"));
        fakeProjects.ExportSequence.Enqueue(new StudioExportState("rev-1", StudioExportStatus.Ready));

        using var vm = new ServerProjectViewModel(shell, api, fakeProjects, editor, InstantDelay);
        Assert.True(vm.CanEdit);
        Assert.False(vm.CanPublish);
        Assert.True(await vm.OpenVideoByIdAsync("v1", "Intro"));
        Assert.True(vm.CanDownloadExport);
        Assert.False(vm.CanReplaceMedia);
        Assert.False(vm.CanSaveAsNew);
        Assert.False(vm.CanRestoreOriginal);
    }

    [Fact]
    public async Task VideoSwitchCancelsPublishPollingAndIgnoresStaleProjectLoad()
    {
        var (shell, api) = await MakeShellAsync();
        var editor = MakeEditor();
        var fakeProjects = new FakeProjectsApi();
        fakeProjects.SetProject("v1", new StudioProjectState(SampleProjectJson, "rev-1"));
        fakeProjects.SetProject("v2", new StudioProjectState(SampleProjectJson.Replace("project-v1", "project-v2").Replace("aun:video:v1", "aun:video:v2"), "rev-2"));
        fakeProjects.ExportSequence.Enqueue(new StudioExportState("rev-1", StudioExportStatus.Ready));

        var pubPollStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pubPollCancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releasePubPoll = new TaskCompletionSource<StudioPublication>(TaskCreationOptions.RunContinuationsAsynchronously);
        fakeProjects.OnGetPublication = (_, vid, _, _, ct) =>
        {
            if (vid == "v1" && fakeProjects.PublishCalls > 0)
            {
                pubPollStarted.TrySetResult(true);
                ct.Register(() => pubPollCancelled.TrySetResult(true));
                return releasePubPoll.Task;
            }

            throw StudioApiException.FromServer("Not found", 404, "publication_not_found");
        };

        using var vm = new ServerProjectViewModel(shell, api, fakeProjects, editor, InstantDelay)
        {
            Confirm = (_, _) => Task.FromResult(true),
        };

        Assert.True(await vm.OpenVideoByIdAsync("v1", "Intro"));
        fakeProjects.PublishSequence.Enqueue(new StudioPublication("v1", StudioPublicationStatus.Processing));
        Assert.True(await vm.PublishAsync(StudioPublishMode.Replace));
        await pubPollStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Switch to v2 while v1's publication poll is active.
        Assert.True(await vm.OpenVideoByIdAsync("v2", "Second Video"));
        await pubPollCancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("v2", vm.ActiveVideo?.Id);
        Assert.Null(vm.Publication);

        // Late completion from v1 must be ignored.
        releasePubPoll.TrySetResult(new StudioPublication("v1", StudioPublicationStatus.Ready, captionTimingReview: true));
        await Task.Delay(50);
        Assert.Equal("v2", vm.ActiveVideo?.Id);
        Assert.Null(vm.Publication);
        Assert.False(vm.CaptionTimingReview);
    }

    [Fact]
    public async Task DemoStudioProjectsAndSceneMeetAssertions()
    {
        var (shell, api) = await MakeShellAsync();
        var editor = MakeEditor();
        var demo = new DemoStudioProjects("en");
        using var vm = new ServerProjectViewModel(shell, api, demo, editor, InstantDelay);

        Assert.True(ServerProjectScenes.Is("editor-server"));
        await ServerProjectScenes.RunAsync(vm, "editor-server");
        Assert.True(ServerProjectScenes.Ok(vm, editor, "editor-server"));
    }

    // ---- Helpers -------------------------------------------------------------------------------

    private static async Task InstantDelay(TimeSpan _, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        await Task.Yield();
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition());
    }

    private static EditorViewModel MakeEditor() =>
        new(new FakeEdlEditing(), new NullProbe(), new NullRenderer());

    private static async Task<(StudioShellViewModel Shell, StudioApiClient Api)> MakeShellAsync(
        bool twoChannels = false,
        string[]? capabilities = null,
        string role = "owner")
    {
        var transport = new FakeTransport();
        var channels = new List<object>
        {
            new { id = "c1", name = "Noor Channel", handle = "alnoor", isMain = true, role, capabilities = capabilities ?? Array.Empty<string>() },
        };
        if (twoChannels)
        {
            channels.Add(new { id = "c2", name = "Second Channel", handle = "second", isMain = false, role = "owner", capabilities = Array.Empty<string>() });
        }

        transport.Responses["get_ChannelAccessList"] = _ => FakeTransport.Json(new { data = channels });
        transport.Responses["get_VideosList"] = _ => FakeTransport.Json(new
        {
            data = new
            {
                videos = new[]
                {
                    new { id = "v1", title = "Intro", channelId = "c1", uploadStatus = "ready", studioStatus = "published" },
                    new { id = "v2", title = "Second Video", channelId = "c1", uploadStatus = "ready", studioStatus = "drafts" },
                    new { id = DemoStudioProjects.PrimaryVideoId, title = "Reflections on Surah Al-Kahf, part one", channelId = "c1", uploadStatus = "ready", studioStatus = "published" },
                },
            },
        });
        transport.Responses["GET " + FeaturesClient.Route] = _ => """{"version":1,"features":{}}""";

        var accounts = new FakeAccounts();
        await accounts.SignInAsync(SignInMode.Default);
        var api = new StudioApiClient(transport);
        var shell = new StudioShellViewModel(accounts, api, new FeaturesClient(transport));
        await shell.InitializeAsync();
        return (shell, api);
    }

    private sealed class NullProbe : IMediaProbe
    {
        public Task<MediaSourceInfo> ProbeAsync(string path, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class NullRenderer : ITimelineRenderer
    {
        public Task RenderAsync(FlattenedTimeline timeline, ProjectSettings settings, IReadOnlyList<TitleOverlay> titles, string output, IProgress<double> progress, CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }

    /// <summary>Minimal Core EDL v1 implementation for Studio unit tests (split/append/rippleDeleteRange/flatten).</summary>
    private sealed class FakeEdlEditing : IEdlEditing
    {
        public string Load(string json)
        {
            using var _ = JsonDocument.Parse(json);
            return json;
        }

        public IReadOnlyList<string> Validate(string projectJson) => Array.Empty<string>();

        public FlattenedTimeline Flatten(string projectJson)
        {
            using var doc = JsonDocument.Parse(projectJson);
            var root = doc.RootElement;
            var sources = new Dictionary<string, string>(StringComparer.Ordinal);
            if (root.TryGetProperty("sources", out var sArr) && sArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var s in sArr.EnumerateArray())
                {
                    sources[s.GetProperty("id").GetString()!] = s.GetProperty("path").GetString()!;
                }
            }

            long duration = 0;
            var tracks = new List<FlatTrack>();
            var titles = new List<EdlTitle>();
            if (root.TryGetProperty("tracks", out var tArr) && tArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var t in tArr.EnumerateArray())
                {
                    var id = t.GetProperty("id").GetString()!;
                    var kind = t.GetProperty("kind").GetString()!;
                    var clips = new List<FlatClip>();
                    if (t.TryGetProperty("clips", out var cArr) && cArr.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var c in cArr.EnumerateArray())
                        {
                            var sid = c.GetProperty("sourceId").GetString()!;
                            var inMs = c.GetProperty("inMs").GetInt64();
                            var outMs = c.GetProperty("outMs").GetInt64();
                            var startMs = c.GetProperty("timelineStartMs").GetInt64();
                            var speed = c.TryGetProperty("speed", out var sp) ? sp.GetDouble() : 1.0;
                            var vol = c.TryGetProperty("volume", out var v) ? v.GetDouble() : 1.0;
                            var clip = new FlatClip(c.GetProperty("id").GetString()!, sid, sources.GetValueOrDefault(sid, ""), inMs, outMs, startMs, speed, vol);
                            clips.Add(clip);
                            duration = Math.Max(duration, startMs + clip.TimelineDurationMs);
                        }
                    }

                    tracks.Add(new FlatTrack(id, kind, false, clips.OrderBy(c => c.TimelineStartMs).ToList()));
                }
            }

            return new FlattenedTimeline(duration, tracks, titles);
        }

        public string Apply(string projectJson, string opJson)
        {
            var project = JsonNode.Parse(projectJson)!.AsObject();
            var op = JsonNode.Parse(opJson)!.AsObject();
            var name = op["op"]!.GetValue<string>();
            var tracks = project["tracks"]!.AsArray();

            if (name == "append")
            {
                var trackId = op["trackId"]!.GetValue<string>();
                var track = tracks.OfType<JsonObject>().First(t => t["id"]!.GetValue<string>() == trackId);
                var clips = track["clips"] as JsonArray ?? new JsonArray();
                track["clips"] = clips;
                var end = clips.OfType<JsonObject>().Select(c => c["timelineStartMs"]!.GetValue<long>() + (c["outMs"]!.GetValue<long>() - c["inMs"]!.GetValue<long>())).DefaultIfEmpty(0L).Max();
                var clip = op["clip"]!.AsObject().DeepClone().AsObject();
                clip["timelineStartMs"] ??= end;
                clips.Add(clip);
                return project.ToJsonString();
            }

            if (name == "rippleDeleteRange")
            {
                var start = op["startMs"]!.GetValue<long>();
                var end = op["endMs"]!.GetValue<long>();
                var shift = end - start;
                foreach (var track in tracks.OfType<JsonObject>())
                {
                    if (track["clips"] is not JsonArray clips) continue;
                    var next = new JsonArray();
                    foreach (var c in clips.OfType<JsonObject>())
                    {
                        var cs = c["timelineStartMs"]!.GetValue<long>();
                        var inMs = c["inMs"]!.GetValue<long>();
                        var outMs = c["outMs"]!.GetValue<long>();
                        var ce = cs + (outMs - inMs);
                        if (ce <= start)
                        {
                            next.Add(c.DeepClone());
                        }
                        else if (cs >= end)
                        {
                            var moved = c.DeepClone().AsObject();
                            moved["timelineStartMs"] = cs - shift;
                            next.Add(moved);
                        }
                        else
                        {
                            var before = cs < start;
                            if (before)
                            {
                                var left = c.DeepClone().AsObject();
                                left["outMs"] = inMs + (start - cs);
                                next.Add(left);
                            }

                            if (ce > end)
                            {
                                var right = c.DeepClone().AsObject();
                                if (before) right["id"] = c["id"]!.GetValue<string>() + "_r";
                                right["inMs"] = inMs + (end - cs);
                                right["timelineStartMs"] = start;
                                next.Add(right);
                            }
                        }
                    }

                    track["clips"] = next;
                }

                return project.ToJsonString();
            }

            throw new EdlEditException(EdlErrorKind.Other, "Unsupported op in test fake: " + name);
        }
    }

    private sealed class FakeProjectsApi : IStudioProjectsApi
    {
        private readonly Dictionary<string, StudioProjectState> _projects = new(StringComparer.Ordinal);
        public Dictionary<string, StudioTimelineSource> Sources { get; } = new(StringComparer.Ordinal);
        public Queue<StudioExportState> ExportSequence { get; } = new();
        public Queue<StudioPublication> PublishSequence { get; } = new();
        public Func<string, string, string, CancellationToken, Task<StudioExportState>>? OnGetExport { get; set; }
        public Func<string, string, string, StudioPublishMode, CancellationToken, Task<StudioPublication>>? OnGetPublication { get; set; }
        public byte[] DownloadBytes { get; } = Encoding.ASCII.GetBytes("MP4-SERVER-EXPORT");
        public bool FailDownload { get; set; }
        public Exception? SaveError { get; set; }
        public int SaveCalls { get; private set; }
        public int SourceCalls { get; private set; }
        public int PublishCalls { get; private set; }
        public int DismissCalls { get; private set; }

        public void SetProject(string videoId, StudioProjectState state) => _projects[videoId] = state;

        public Task<StudioProjectState> GetProjectAsync(string channelId, string videoId, CancellationToken cancellationToken = default) =>
            _projects.TryGetValue(videoId, out var state)
                ? Task.FromResult(state)
                : throw StudioApiException.FromServer("Not found", 404, "video_not_found");

        public Task<StudioProjectState> SaveProjectAsync(string channelId, string videoId, string? revision, string projectJson, CancellationToken cancellationToken = default)
        {
            SaveCalls++;
            if (SaveError is not null) throw SaveError;
            if (!_projects.TryGetValue(videoId, out var current)) throw StudioApiException.FromServer("Not found", 404, "video_not_found");
            if (current.Revision != revision) throw StudioApiException.FromServer("Conflict", 409, "project_changed");
            var next = new StudioProjectState(projectJson, "rev-" + SaveCalls, current.CaptionTimingReview, current.ActiveExportId);
            _projects[videoId] = next;
            return Task.FromResult(next);
        }

        public Task<StudioTimelineSource> GetTimelineSourceAsync(string channelId, string videoId, string sourceVideoId, CancellationToken cancellationToken = default)
        {
            SourceCalls++;
            return Sources.TryGetValue(sourceVideoId, out var src)
                ? Task.FromResult(src)
                : throw StudioApiException.FromServer("Not found", 404, "video_not_found");
        }

        public Task<StudioExportState> CreateExportAsync(string channelId, string videoId, string revision, CancellationToken cancellationToken = default) =>
            Task.FromResult(ExportSequence.Count > 0 ? ExportSequence.Dequeue() : new StudioExportState(revision, StudioExportStatus.Queued));

        public Task<StudioExportState> GetExportAsync(string channelId, string videoId, string exportId, CancellationToken cancellationToken = default)
        {
            if (OnGetExport != null) return OnGetExport(channelId, videoId, exportId, cancellationToken);
            if (ExportSequence.Count > 0) return Task.FromResult(ExportSequence.Dequeue());
            throw StudioApiException.FromServer("Not found", 404, "export_not_found");
        }

        public async Task DownloadExportAsync(string channelId, string videoId, string exportId, Stream destination, CancellationToken cancellationToken = default)
        {
            if (FailDownload)
            {
                await destination.WriteAsync(new byte[] { 1, 2, 3 }, 0, 3, cancellationToken);
                throw StudioApiException.FromServer("Download failed", 500, "internal_error");
            }

            await destination.WriteAsync(DownloadBytes, 0, DownloadBytes.Length, cancellationToken);
        }

        public Task<StudioPublication> PublishExportAsync(string channelId, string videoId, string exportId, StudioPublishMode mode, CancellationToken cancellationToken = default)
        {
            PublishCalls++;
            return Task.FromResult(PublishSequence.Count > 0
                ? PublishSequence.Dequeue()
                : new StudioPublication(mode == StudioPublishMode.Draft ? exportId : videoId, StudioPublicationStatus.Ready));
        }

        public Task<StudioPublication> GetPublicationAsync(string channelId, string videoId, string exportId, StudioPublishMode mode, CancellationToken cancellationToken = default)
        {
            if (OnGetPublication != null) return OnGetPublication(channelId, videoId, exportId, mode, cancellationToken);
            if (PublishSequence.Count > 0) return Task.FromResult(PublishSequence.Dequeue());
            throw StudioApiException.FromServer("Not found", 404, "publication_not_found");
        }

        public Task DismissCaptionTimingReviewAsync(string channelId, string videoId, CancellationToken cancellationToken = default)
        {
            DismissCalls++;
            return Task.CompletedTask;
        }
    }
}
