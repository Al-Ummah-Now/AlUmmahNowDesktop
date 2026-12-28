using System.Text.Json;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Demo;
using AlUmmahNow.Studio.Live;
using AlUmmahNow.Studio.Shell;
using AlUmmahNow.Studio.Upload;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

/// <summary>A premiere of a video file of this computer: uploaded, scheduled at once, followed until it is ready.</summary>
public sealed class PremiereUploadTests : IAsyncLifetime
{
    private readonly string _dir = Directory.CreateTempSubdirectory("aun-premiere").FullName;
    private readonly Dictionary<string, UploadSnapshot> _queue = [];
    private readonly List<UploadSpec> _specs = [];
    private readonly Server _server = new();
    private DateTimeOffset _now = new(2026, 11, 21, 12, 0, 0, TimeSpan.Zero);

    private DateTimeOffset Evening => new(2026, 11, 21, 20, 0, 0, TimeSpan.Zero);

    private readonly List<UploadsViewModel> _uploads = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        // What is still read and written in the background ends before its folder goes
        foreach (var uploads in _uploads) await uploads.StopAsync(detailsLimit: TimeSpan.FromSeconds(20));
        Directory.Delete(_dir, recursive: true);
    }

    /// <summary>An Arabic name reads right to left with its ending after it, and the size after both.</summary>
    [Fact]
    public async Task AnArabicFileNameKeepsItsOwnDirection()
    {
        var app = await AppAsync();
        var l = new Localizer("ar");
        await app.Live.ChoosePremiereFileAsync(Video("درس الجمعة.mp4"), "ar");
        Assert.StartsWith("\u200F\u2068درس الجمعة.mp4\u2069\u200F", app.Live.PremiereVideoName(l));
        Assert.Contains(l.Bytes(app.Live.PremiereFile!.Size), app.Live.PremiereVideoName(l));
    }

    [Fact]
    public async Task TheFormFillsItselfAndThePremiereIsTheServersAsSoonAsTheUploadBegins()
    {
        var app = await AppAsync();
        await app.Live.ChoosePremiereFileAsync(Video("Friday reminder.mp4"), "en");
        Assert.Equal("Friday reminder", app.Live.PremiereTitle);
        Assert.Equal(25, app.Live.PremiereThumbnail?.Position);

        app.Live.PremiereTitle = "The Friday reminder";
        app.Live.DraftStart = Evening;
        await app.Live.SchedulePremiereAsync();
        // Private whatever the upload form's own default is, and queued like any upload
        Assert.Equal("private", Assert.Single(_specs).Visibility);
        Assert.False(_specs[0].IsPublic);
        Assert.Equal("studio.live.file.queued", app.Live.Message(LiveSpot.Premiere)?.Key);
        Assert.Null(app.Live.PremiereFile);
        Assert.Equal(PremiereFileStage.Waiting, Assert.Single(app.Live.WaitingPremieres).Stage);
        Assert.Empty(_server.Premieres);

        Set(UploadPhase.Uploading, 10, "v1");
        app.Tick();
        var (video, request) = Assert.Single(_server.Premieres);
        Assert.Equal("v1", video);
        Assert.True(request.WaitForVideo);
        Assert.Equal(Evening, request.ScheduledStartTime);
        Assert.Equal("The Friday reminder", request.Title);
        // In the list from now on, with how far it is
        var row = app.Live.Streams[0];
        Assert.Equal("s1", row.Id);
        Assert.Empty(app.Live.WaitingPremieres);
        Assert.Equal("Uploading, 10%", Plain(StudioLiveViewModel.FileLine(new Localizer("en"), app.Files.Of(row.Id))));

        Set(UploadPhase.Done, 100, "v1");
        app.Tick();
        Assert.Equal(PremiereFileStage.Processing, app.Files.Of("s1")!.Stage);
        _server.Status = StudioVideoStatus.Ready;
        _now += TimeSpan.FromSeconds(20);
        app.Tick();
        Assert.Equal(PremiereFileStage.Ready, app.Files.Of("s1")!.Stage);
        Assert.Single(_server.Premieres);
    }

    [Fact]
    public async Task ClosingStudioBeforeTheUploadBeganLosesNothing()
    {
        await QueuedAsync();
        var again = await AppAsync();
        // Before the queue is read nothing is known of the upload: it is not taken for stopped
        again.Files.Tick();
        Assert.Single(again.Live.WaitingPremieres);
        Set(UploadPhase.Uploading, 40, "v1");
        again.Tick();
        Assert.Equal(Evening, Assert.Single(_server.Premieres).Request.ScheduledStartTime);
        Assert.False(Assert.Single(_server.Premieres).Request.Chat!.AllowChat);
    }

    [Fact]
    public async Task AServerThatDoesNotWaitIsAskedAgainUntilTheVideoIsReady()
    {
        var app = await QueuedAsync();
        _server.Refuse = StudioApiException.FromServer("premiere_video_not_ready", 409, "premiere_video_not_ready");
        Set(UploadPhase.Uploading, 40, "v1");
        app.Tick();
        app.Tick();
        Assert.Equal(1, _server.Asked);
        Assert.Equal(PremiereFileStage.Uploading, Assert.Single(app.Live.WaitingPremieres).Stage);
        Set(UploadPhase.Done, 100, "v1");
        _server.Status = StudioVideoStatus.Ready;
        _now += TimeSpan.FromSeconds(20);
        app.Tick();
        _server.Refuse = null;
        app.Tick();
        Assert.Single(_server.Premieres);
        Assert.Equal(PremiereFileStage.Ready, app.Files.Of("s1")!.Stage);
    }

    [Fact]
    public async Task ARefusalIsSaidOnItsRowAndNotAskedAgain()
    {
        var app = await QueuedAsync();
        _server.Refuse = StudioApiException.FromServer("premiere_exists", 409, "premiere_exists");
        Set(UploadPhase.Uploading, 40, "v1");
        app.Tick();
        _now += TimeSpan.FromHours(1);
        app.Tick();
        Assert.Equal(1, _server.Asked);
        var entry = Assert.Single(app.Live.WaitingPremieres);
        Assert.Equal("studio.live.file.refused", entry.ErrorKey);
        // Beside the button too, in place of "The upload has started"
        Assert.Equal("studio.live.file.refused", app.Live.Message(LiveSpot.Premiere)?.Key);
        Assert.True(app.Live.Message(LiveSpot.Premiere)!.IsError);
        await app.Live.CancelWaitingPremiereAsync(entry);
        Assert.Empty(app.Live.WaitingPremieres);
        // Only the line goes: the video goes on uploading, private
        Assert.Equal(UploadPhase.Uploading, _queue["up1"].Phase);
    }

    [Fact]
    public async Task AFailingServerIsAskedLaterAndTheUploadGoesOn()
    {
        var app = await QueuedAsync();
        _server.Refuse = new StudioApiException("busy", 503);
        Set(UploadPhase.Uploading, 40, "v1");
        app.Tick();
        app.Tick();
        Assert.Equal(1, _server.Asked);
        _server.Refuse = null;
        _now += TimeSpan.FromMinutes(1);
        app.Tick();
        Assert.Single(_server.Premieres);
    }

    [Theory]
    [InlineData(-3, true)]
    [InlineData(20, true)]
    [InlineData(61, false)]
    public async Task AnUploadThatBeganTooLateStartsLateButNeverMoreThanAnHour(int minutesAfterTheStart, bool isScheduled)
    {
        var app = await QueuedAsync();
        _now = Evening.AddMinutes(minutesAfterTheStart);
        Set(UploadPhase.Uploading, 1, "v1");
        app.Tick();
        if (isScheduled)
        {
            Assert.True(PremiereUploads.IsTimeAllowed(Assert.Single(_server.Premieres).Request.ScheduledStartTime, _now));
            return;
        }

        Assert.Empty(_server.Premieres);
        Assert.Equal("studio.live.file.missed", Assert.Single(app.Live.WaitingPremieres).ErrorKey);
    }

    [Fact]
    public async Task AStoppedUploadCallsThePremiereOff()
    {
        var app = await QueuedAsync();
        Set(UploadPhase.Uploading, 40, "v1");
        app.Tick();
        Set(UploadPhase.Cancelled, 40, "v1");
        app.Tick();
        Assert.Equal(["s1"], _server.Cancelled);
        Assert.Empty(app.Files.All);
    }

    [Fact]
    public async Task CancellingBeforeTheServerKnowsStopsTheUpload()
    {
        var app = await QueuedAsync();
        await app.Live.CancelWaitingPremiereAsync(Assert.Single(app.Live.WaitingPremieres));
        Assert.Equal(UploadPhase.Cancelled, _queue["up1"].Phase);
        app.Tick();
        Assert.Empty(app.Files.All);
        Assert.Empty(_server.Premieres);
    }

    [Fact]
    public async Task AFailedUploadSaysSoAndGoesOnWhenAsked()
    {
        var app = await QueuedAsync();
        Set(UploadPhase.Failed, 40, "v1");
        app.Tick();
        var entry = Assert.Single(app.Files.All);
        Assert.Equal(PremiereFileStage.UploadFailed, entry.Stage);
        Assert.True(entry.HasFailed);
        app.Files.Retry(entry);
        app.Tick();
        Assert.Equal(PremiereFileStage.Waiting, entry.Stage);
        Assert.Single(_server.Premieres);
    }

    [Fact]
    public async Task AVideoThatCouldNotBeProcessedIsSaidOnThePremiere()
    {
        var app = await QueuedAsync();
        Set(UploadPhase.Done, 100, "v1");
        app.Tick();
        _server.Status = StudioVideoStatus.Failed;
        _now += TimeSpan.FromSeconds(20);
        app.Tick();
        Assert.Equal("studio.live.file.videoFailed", app.Files.Of("s1")!.ErrorKey);
    }

    [Fact]
    public async Task APremiereCancelledInItsSettingsLeavesTheUploadAlone()
    {
        var app = await QueuedAsync();
        Set(UploadPhase.Uploading, 40, "v1");
        app.Tick();
        await app.Live.SelectStreamAsync(app.Live.Streams[0]);
        Assert.True(app.Live.PremiereWaitsForVideo);
        await app.Live.CancelPremiereAsync();
        Assert.Empty(app.Files.All);
        Assert.Equal(UploadPhase.Uploading, _queue["up1"].Phase);
    }

    [Fact]
    public async Task WhatCannotPremiereIsSaidUnderTheVideo()
    {
        var app = await AppAsync();
        await app.Live.ChoosePremiereFileAsync(Video("notes.txt"), "en");
        Assert.Equal("studio.live.file.notVideo", app.Live.Message(LiveSpot.PremiereVideo)?.Key);
        File.WriteAllText(Path.Combine(_dir, "empty.mp4"), "");
        await app.Live.ChoosePremiereFileAsync(Path.Combine(_dir, "empty.mp4"), "en");
        Assert.Equal("studio.live.file.unreadable", app.Live.Message(LiveSpot.PremiereVideo)?.Key);
        Assert.Null(app.Live.PremiereFile);
        // Dropped with other files: the video among them
        await app.Live.DropPremiereFilesAsync([Video("cover.png"), Video("talk.mov")], "en");
        Assert.Equal("talk.mov", app.Live.PremiereFile?.Name);
        Assert.Null(app.Live.Message(LiveSpot.PremiereVideo));
    }

    /// <summary>A slow computer: the first frame comes after the person has chosen an image of their own.</summary>
    [Fact]
    public async Task ALateFirstFrameDoesNotReplaceTheChosenImage()
    {
        var app = await AppAsync();
        var first = new TaskCompletionSource<byte[]?>();
        app.Uploads.Frames = new Frames { First = first };
        var choosing = app.Live.ChoosePremiereFileAsync(Video("talk.mp4"), "en");
        await ScreensSetup.Until(() => app.Live.PremiereFile != null);
        var image = Path.Combine(_dir, "mine.png");
        await File.WriteAllBytesAsync(image, Png);
        await app.Live.UsePremiereImageAsync(image);
        Assert.Null(app.Live.PremiereThumbnailProblem);
        Assert.Equal("mine.png", app.Live.PremiereThumbnail?.FileName);
        first.SetResult([0xFF, 0xD8, 0xFF]);
        await choosing;
        Assert.Equal("mine.png", app.Live.PremiereThumbnail?.FileName);
    }

    /// <summary>
    /// The person picks an image while the file is still being checked, so the first frame is asked for after it and
    /// comes last. It neither replaces the image nor takes away what was said about one that can't be used.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AFirstFrameAskedForAfterTheChosenImageDoesNotReplaceIt(bool isImage)
    {
        var app = await AppAsync();
        var frames = new Frames { First = new TaskCompletionSource<byte[]?>(), Middle = new TaskCompletionSource<byte[]?>() };
        app.Uploads.Frames = frames;
        using var check = new ManualResetEventSlim();
        app.Uploads.Fingerprint = path =>
        {
            check.Wait(TimeSpan.FromSeconds(30));
            return FileFingerprint.Compute(path);
        };
        var choosing = app.Live.ChoosePremiereFileAsync(Video("talk.mp4"), "en");
        var image = Path.Combine(_dir, "mine.png");
        await File.WriteAllBytesAsync(image, isImage ? Png : [1, 2, 3]);
        var picking = app.Live.UsePremiereImageAsync(image);
        check.Set();
        await ScreensSetup.Until(() => frames.FirstAsked);
        frames.Middle.SetResult(null);
        await picking;
        var said = app.Live.PremiereThumbnailProblem;
        Assert.Equal(isImage, said == null);
        frames.First.SetResult([0xFF, 0xD8, 0xFF]);
        await choosing;
        Assert.Equal(isImage ? "mine.png" : "frame-25.jpg", app.Live.PremiereThumbnail?.FileName);
        Assert.Equal(said, app.Live.PremiereThumbnailProblem);
    }

    [Fact]
    public async Task TheFormSaysWhatIsMissingAndKeepsTheFile()
    {
        var app = await AppAsync();
        await app.Live.ChoosePremiereFileAsync(Video("talk.mp4"), "en");
        await app.Live.SchedulePremiereAsync();
        Assert.Equal("studio.live.timeRequired", app.Live.Message(LiveSpot.PremiereStart)?.Key);
        app.Live.DraftStart = _now.AddMinutes(4);
        await app.Live.SchedulePremiereAsync();
        Assert.Equal("studio.live.file.time", app.Live.Message(LiveSpot.PremiereStart)?.Key);
        app.Live.DraftStart = Evening;
        app.Live.PremiereTitle = " ";
        await app.Live.SchedulePremiereAsync();
        Assert.Equal("studio.live.titleRequired", app.Live.Message(LiveSpot.PremiereTitle)?.Key);
        Assert.NotNull(app.Live.PremiereFile);
        Assert.Empty(_specs);
    }

    [Fact]
    public async Task AFileUploadedBeforeIsNotUploadedTwice()
    {
        var app = await QueuedAsync();
        Set(UploadPhase.Done, 100, "v1");
        app.Tick();
        await app.Uploads.WhenFingerprintedAsync();
        app.Uploads.Resume("up1");
        app.Tick();
        _server.Status = StudioVideoStatus.Ready;
        app.Live.DraftIsPremiere = true;
        await app.Live.ChoosePremiereFileAsync(Path.Combine(_dir, "talk.mp4"), "en");
        Assert.Equal("studio.live.file.uploadedBefore", app.Live.Message(LiveSpot.PremiereVideo)?.Key);
        Assert.Equal("v1", app.Live.PremiereVideo?.Id);
        Assert.Null(app.Live.PremiereFile);
    }

    [Fact]
    public void TheRequestAsksTheServerToWaitOnlyForAVideoOnItsWay()
    {
        Assert.True(JsonDocument.Parse(new StudioPremiereRequest { WaitForVideo = true }.ToJson()).RootElement.GetProperty("waitForVideo").GetBoolean());
        Assert.False(JsonDocument.Parse(new StudioPremiereRequest().ToJson()).RootElement.TryGetProperty("waitForVideo", out _));
    }

    private sealed record App(StudioLiveViewModel Live, PremiereUploads Files, UploadsViewModel Uploads)
    {
        public void Tick()
        {
            Uploads.Tick();
            Files.Tick();
            Assert.True(Files.Pending.IsCompletedSuccessfully);
        }
    }

    private async Task<App> QueuedAsync()
    {
        var app = await AppAsync();
        await app.Live.ChoosePremiereFileAsync(Video("talk.mp4"), "en");
        app.Live.DraftStart = Evening;
        app.Live.SetDraftChat(c => c.AllowChat = false);
        await app.Live.SchedulePremiereAsync();
        Assert.Single(app.Live.WaitingPremieres);
        return app;
    }

    /// <summary>A 1280×720 PNG's first bytes.</summary>
    private static byte[] Png => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52, 0, 0, 5, 0, 0, 0, 2, 0xD0, 8, 2, 0, 0, 0, 0, 0, 0, 0];

    private async Task<App> AppAsync()
    {
        var demo = new DemoTransport(DemoTransport.FeaturesOff(null), null, "en");
        var api = Studio.Of(new StudioApiClient(demo), _server);
        var shell = new StudioShellViewModel(new DemoAccounts("en"), api, new FeaturesClient(demo));
        await shell.InitializeAsync();
        var uploads = new UploadsViewModel(shell, api, _ => new Queue(this), _dir, () => _now) { Frames = new Frames() };
        _uploads.Add(uploads);
        var live = _server.Live = new DemoStudioServices("en");
        var files = new PremiereUploads(shell, uploads, Live.Of(live, _server), api, _dir, () => _now);
        var vm = new StudioLiveViewModel(shell, live, () => _now) { Confirm = (_, _) => Task.FromResult(true), Files = files };
        await vm.LoadAsync();
        vm.DraftIsPremiere = true;
        return new App(vm, files, uploads);
    }

    private string Video(string name)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, name);
        return path;
    }

    private void Set(UploadPhase phase, long sent, string? video)
    {
        var i = _queue["up1"];
        _queue["up1"] = new UploadSnapshot(i.Id, i.FilePath, i.Title, phase, sent, 100, video ?? i.VideoId, null);
        Moved?.Invoke();
    }

    private event Action? Moved;

    private static string? Plain(string? text) => text?.Replace("\u2068", "").Replace("\u2069", "");

    private sealed class Server
    {
        public List<(string Video, StudioPremiereRequest Request)> Premieres { get; } = [];
        public List<string> Cancelled { get; } = [];
        public Exception? Refuse { get; set; }
        public int Asked { get; set; }
        public StudioVideoStatus Status { get; set; } = StudioVideoStatus.Processing;
        public DemoStudioServices? Live { get; set; }
    }

    /// <summary>The demo's API, but for the premiere's video.</summary>
    private class Studio : System.Reflection.DispatchProxy
    {
        private IStudioApi _inner = null!;
        private Server _server = null!;

        public static IStudioApi Of(IStudioApi inner, Server server)
        {
            var proxy = Create<IStudioApi, Studio>();
            ((Studio)(object)proxy)._inner = inner;
            ((Studio)(object)proxy)._server = server;
            return proxy;
        }

        protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args) =>
            method!.Name == nameof(IStudioApi.GetVideoAsync)
                ? Task.FromResult(new StudioVideo { Id = (string)args![1]!, Title = "talk", ChannelId = (string)args[0]!, Status = _server.Status, DurationSeconds = 600 })
                : method.Invoke(_inner, args);
    }

    private class Live : System.Reflection.DispatchProxy
    {
        private IStudioLiveApi _inner = null!;
        private Server _server = null!;

        public static IStudioLiveApi Of(IStudioLiveApi inner, Server server)
        {
            var proxy = Create<IStudioLiveApi, Live>();
            ((Live)(object)proxy)._inner = inner;
            ((Live)(object)proxy)._server = server;
            return proxy;
        }

        protected override object? Invoke(System.Reflection.MethodInfo? method, object?[]? args)
        {
            if (method!.Name == nameof(IStudioLiveApi.SchedulePremiereAsync))
            {
                _server.Asked++;
                if (_server.Refuse is { } refused) return Task.FromException<StudioLiveStream>(refused);
                _server.Premieres.Add(((string)args![0]!, (StudioPremiereRequest)args[1]!));
                return Made((string)args[0]!, (StudioPremiereRequest)args[1]!, (string?)args[2]);
            }

            if (method.Name == nameof(IStudioLiveApi.UpdateLiveStreamAsync) && args![1] is StudioLiveUpdate { Cancel: true }) _server.Cancelled.Add((string)args[0]!);
            return method.Invoke(_inner, args);
        }

        private async Task<StudioLiveStream> Made(string video, StudioPremiereRequest request, string? channel)
        {
            var stream = await _inner.SchedulePremiereAsync(video, request, channel);
            stream.Id = "s" + _server.Premieres.Count;
            return stream;
        }
    }

    private sealed class Frames : IFrameGrabber
    {
        private volatile bool _firstAsked;

        /// <summary>The frames at 25% and 50%, when they come later.</summary>
        public TaskCompletionSource<byte[]?>? First { get; init; }
        public TaskCompletionSource<byte[]?>? Middle { get; init; }
        public bool FirstAsked => _firstAsked;

        public Task<byte[]?> FrameAsync(string path, double fraction, int width, CancellationToken cancellationToken = default)
        {
            if (fraction == .25) _firstAsked = true;
            var later = fraction == .25 ? First : fraction == .5 ? Middle : null;
            return later?.Task ?? Task.FromResult<byte[]?>([0xFF, 0xD8, 0xFF]);
        }
    }

    private sealed class Queue : IUploadService
    {
        private readonly PremiereUploadTests _t;

        public Queue(PremiereUploadTests t)
        {
            _t = t;
            t.Moved += () => Changed?.Invoke(this, "up1");
        }

        public event EventHandler<string>? Changed;
        public string AccountId => "demo";
        public IReadOnlyList<UploadSnapshot> List() => _t._queue.Values.ToList();

        public string Enqueue(UploadSpec spec)
        {
            _t._specs.Add(spec);
            var id = "up" + (_t._queue.Count + 1);
            _t._queue[id] = new UploadSnapshot(id, spec.FilePath, spec.Title, UploadPhase.Queued, 0, 100, null, null);
            return id;
        }

        public void Pause(string id) => _t.Set(UploadPhase.Paused, 0, null);
        public void Resume(string id) { }
        public void Retry(string id) => _t.Set(UploadPhase.Queued, 0, null);

        public Task CancelAsync(string id)
        {
            _t.Set(UploadPhase.Cancelled, 0, null);
            return Task.CompletedTask;
        }

        public void GoOn() { }
        public Task<bool> ChooseFileAsync(string id, string filePath) => Task.FromResult(true);
        public void Remove(string id) => _t._queue.Remove(id);
        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Dispose() { }
    }
}
