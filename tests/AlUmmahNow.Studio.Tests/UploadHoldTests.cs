using System.Collections.Concurrent;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Demo;
using AlUmmahNow.Studio.Encode;
using AlUmmahNow.Studio.Engines;
using AlUmmahNow.Studio.Shell;
using AlUmmahNow.Studio.Upload;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

/// <summary>"Pause new uploads": what sends finishes, what has not started waits for "Resume uploads".</summary>
public sealed class UploadHoldTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory().FullName;
    private readonly FakeAccounts _accounts = new();
    private readonly FakeTransport _t = new();
    private readonly Dictionary<string, Queue> _queues = new();

    public UploadHoldTests()
    {
        _t.Responses["get_ChannelAccessList"] = _ => FakeTransport.Json(new { data = new[] { new { id = "c1", userId = "u1", name = "C", isMain = true, role = "owner", capabilities = Array.Empty<string>() } } });
        _accounts.Saved.Add(new StudioAccount("u1", null, "A", null, null, false));
        _accounts.Saved.Add(new StudioAccount("u2", null, "B", null, null, false));
        _accounts.ActiveId = "u1";
    }

    public void Dispose() => TempFolder.Delete(_dir);

    /// <summary>A queue as the engine keeps it: pause and resume change the phase; it survives a restart (one per account).</summary>
    private sealed class Queue
    {
        public readonly Dictionary<string, UploadSnapshot> Items = new();
        public readonly List<string> Calls = new();
        public int Next;

        /// <summary>As the engine: an upload that is paused while it sends frees its place, and the next queued file begins.</summary>
        public bool FillsFreePlaces;
    }

    private sealed class FakeUploads : IUploadService
    {
        private readonly Queue _q;

        public FakeUploads(string account, Queue queue)
        {
            AccountId = account;
            _q = queue;
        }

        public event EventHandler<string>? Changed;
        public string AccountId { get; }
        public IReadOnlyList<UploadSnapshot> List() => _q.Items.Values.ToList();

        public string Enqueue(UploadSpec spec)
        {
            var id = "up" + ++_q.Next;
            _q.Items[id] = new UploadSnapshot(id, spec.FilePath, spec.Title, UploadPhase.Queued, 0, 100, null, null);
            _q.Calls.Add("enqueue " + id);
            return id;
        }

        public void Set(string id, UploadPhase phase, long sent = 0, string? videoId = null)
        {
            var i = _q.Items[id];
            _q.Items[id] = new UploadSnapshot(id, i.FilePath, i.Title, phase, sent, 100, videoId, null);
            Changed?.Invoke(this, id);
        }

        public void Pause(string id)
        {
            _q.Calls.Add("pause " + id);
            var i = _q.Items[id];
            if (i.Phase is not (UploadPhase.Done or UploadPhase.Failed or UploadPhase.Cancelled)) Set(id, UploadPhase.Paused, i.SentBytes, i.VideoId);
            if (_q.FillsFreePlaces && i.Phase == UploadPhase.Uploading && _q.Items.Values.FirstOrDefault(n => n.Phase == UploadPhase.Queued) is { } next)
            {
                _q.Calls.Add("begin " + next.Id);
                Set(next.Id, UploadPhase.Uploading, 0, "v-" + next.Id);
            }
        }

        public void Resume(string id)
        {
            _q.Calls.Add("resume " + id);
            var i = _q.Items[id];
            if (i.Phase == UploadPhase.Paused) Set(id, UploadPhase.Queued, i.SentBytes, i.VideoId);
        }

        public void Retry(string id)
        {
            var i = _q.Items[id];
            if (i.Phase == UploadPhase.Failed) Set(id, UploadPhase.Queued, i.SentBytes, i.VideoId);
        }

        public Task CancelAsync(string id)
        {
            Set(id, UploadPhase.Cancelled);
            return Task.CompletedTask;
        }

        public void GoOn() { }
        public Task<bool> ChooseFileAsync(string id, string filePath) => Task.FromResult(true);
        public void Remove(string id) => _q.Items.Remove(id);
        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Dispose() { }
    }

    private readonly List<FakeUploads> _services = new();

    private async Task<(StudioShellViewModel Shell, UploadsViewModel Vm)> CreateAsync()
    {
        var api = new StudioApiClient(_t);
        var shell = new StudioShellViewModel(_accounts, api);
        await shell.InitializeAsync();
        var vm = new UploadsViewModel(shell, api, a =>
        {
            if (!_queues.TryGetValue(a, out var q)) q = _queues[a] = new Queue();
            var s = new FakeUploads(a, q);
            _services.Add(s);
            return s;
        }, _dir, () => new DateTimeOffset(2026, 11, 10, 9, 0, 0, TimeSpan.Zero));
        return (shell, vm);
    }

    private string Video(string name)
    {
        var p = Path.Combine(_dir, name);
        File.WriteAllText(p, "x");
        return p;
    }

    /// <summary>Three files queued; the first is sending.</summary>
    private async Task<(StudioShellViewModel Shell, UploadsViewModel Vm, FakeUploads Service)> ThreeQueuedAsync()
    {
        var (shell, vm) = await CreateAsync();
        vm.AddFiles(new[] { Video("a.mp4"), Video("b.mp4"), Video("c.mp4") });
        Assert.Equal(3, vm.Start());
        var service = _services.Last();
        service.Set("up1", UploadPhase.Uploading, 40, "v1");
        vm.Tick();
        return (shell, vm, service);
    }

    private static UploadPhase PhaseOf(UploadsViewModel vm, string id) => vm.Items.Single(i => i.Id == id).Phase;

    [Fact]
    public async Task RunningUploadsGoOnAndWhatHasNotStartedWaits()
    {
        var (_, vm, _) = await ThreeQueuedAsync();
        Assert.False(vm.NewUploadsPaused);

        vm.PauseNewUploads();

        Assert.True(vm.NewUploadsPaused);
        Assert.Equal(UploadPhase.Uploading, PhaseOf(vm, "up1"));
        Assert.False(vm.IsHeld("up1"));
        Assert.All(new[] { "up2", "up3" }, id =>
        {
            Assert.Equal(UploadPhase.Paused, PhaseOf(vm, id));
            Assert.True(vm.IsHeld(id));
        });
        Assert.Equal(2, vm.HeldCount);
        // Nothing is removed or failed: all three are still in the queue
        Assert.Equal(3, vm.Items.Count);
        // The one sending is the only one that is working
        Assert.Equal(1, vm.ActiveCount);
    }

    [Fact]
    public async Task ResumeUploadsHandsBackOnlyWhatItHeldInOrder()
    {
        var (_, vm, service) = await ThreeQueuedAsync();
        // Paused by hand before: not the hold's to resume
        vm.Pause("up1");
        vm.PauseNewUploads();
        _queues["u1"].Calls.Clear();

        vm.ToggleNewUploads();

        Assert.False(vm.NewUploadsPaused);
        Assert.Equal(new[] { "resume up2", "resume up3" }, _queues["u1"].Calls);
        Assert.Equal(UploadPhase.Paused, PhaseOf(vm, "up1"));
        Assert.Equal(UploadPhase.Queued, PhaseOf(vm, "up2"));
        Assert.Equal(UploadPhase.Queued, PhaseOf(vm, "up3"));
        Assert.Equal(0, vm.HeldCount);
        Assert.False(vm.IsHeld("up2"));
    }

    [Fact]
    public async Task FilesQueuedWhilePausedWaitAtOnce()
    {
        var (_, vm, _) = await ThreeQueuedAsync();
        vm.PauseNewUploads();
        _queues["u1"].Calls.Clear();

        vm.AddFiles(new[] { Video("d.mp4") });
        vm.Start();

        // Paused straight after it is queued, before the queue's next turn
        Assert.Equal(new[] { "enqueue up4", "pause up4" }, _queues["u1"].Calls);
        Assert.True(vm.IsHeld("up4"));
        Assert.Equal(UploadPhase.Paused, PhaseOf(vm, "up4"));
    }

    [Fact]
    public async Task StartNowOnARowLetsThatFileGoAndItIsNotHeldAgain()
    {
        var (_, vm, _) = await ThreeQueuedAsync();
        vm.PauseNewUploads();

        vm.Resume("up2");
        vm.Tick();

        Assert.True(vm.NewUploadsPaused);
        Assert.False(vm.IsHeld("up2"));
        Assert.Equal(UploadPhase.Queued, PhaseOf(vm, "up2"));
        Assert.True(vm.IsHeld("up3"));
        Assert.Equal(1, vm.HeldCount);
    }

    [Fact]
    public async Task AFileThatSentAlreadyIsRunningEvenWhenItWaitsForTheNetwork()
    {
        var (_, vm, service) = await ThreeQueuedAsync();
        // up1 sent part of itself and now waits for the network; up2 waits for the network and sent nothing
        service.Set("up1", UploadPhase.Waiting, 40, "v1");
        service.Set("up2", UploadPhase.Waiting);
        vm.Tick();

        vm.PauseNewUploads();

        Assert.Equal(UploadPhase.Waiting, PhaseOf(vm, "up1"));
        Assert.False(vm.IsHeld("up1"));
        Assert.True(vm.IsHeld("up2"));
        Assert.True(vm.IsHeld("up3"));
    }

    [Fact]
    public async Task ThePauseIsKeptAfterTheAppIsClosedAndOpenedAgain()
    {
        var (_, vm, _) = await ThreeQueuedAsync();
        vm.PauseNewUploads();
        // StopAsync gives the files just queued only DetailsLimit to be fingerprinted: a busy test run can need longer
        await vm.WhenFingerprintedAsync();
        await vm.StopAsync();

        // The queue keeps its uploads (the engine's store); the page starts again with the same state folder
        var (_, again) = await CreateAsync();
        again.Tick();

        Assert.True(again.NewUploadsPaused);
        Assert.True(again.IsHeld("up2"));
        Assert.True(again.IsHeld("up3"));
        Assert.Equal(UploadPhase.Uploading, PhaseOf(again, "up1"));

        again.ResumeNewUploads();
        Assert.False(again.NewUploadsPaused);
        Assert.Equal(UploadPhase.Queued, PhaseOf(again, "up2"));

        var (_, third) = await CreateAsync();
        Assert.False(third.NewUploadsPaused);
    }

    [Fact]
    public async Task ACancelledOrRemovedFileIsNoLongerWaiting()
    {
        var (_, vm, _) = await ThreeQueuedAsync();
        vm.PauseNewUploads();

        await vm.CancelAsync("up2");
        vm.Tick();
        Assert.False(vm.IsHeld("up2"));
        vm.Remove("up2");
        Assert.Equal(1, vm.HeldCount);

        _queues["u1"].Calls.Clear();
        vm.ResumeNewUploads();
        Assert.Equal(new[] { "resume up3" }, _queues["u1"].Calls);
    }

    [Fact]
    public async Task ThePauseIsTheAccountsOwn()
    {
        var (shell, vm, _) = await ThreeQueuedAsync();
        vm.PauseNewUploads();

        await shell.SwitchAccountAsync("u2");
        Assert.False(vm.NewUploadsPaused);
        Assert.Equal(0, vm.HeldCount);

        await shell.SwitchAccountAsync("u1");
        Assert.True(vm.NewUploadsPaused);
        Assert.Equal(2, vm.HeldCount);
    }

    [Fact]
    public async Task PausingWithNothingQueuedStillHoldsTheNextFiles()
    {
        var (_, vm) = await CreateAsync();
        vm.PauseNewUploads();
        Assert.True(vm.NewUploadsPaused);
        Assert.Equal(0, vm.HeldCount);

        vm.AddFiles(new[] { Video("a.mp4") });
        vm.Start();
        Assert.True(vm.IsHeld("up1"));
        Assert.False(vm.IsWorking);
    }

    [Fact]
    public void NotStartedIsQueuedOrWaitingWithNothingSentAndNoVideo()
    {
        UploadSnapshot Row(UploadPhase phase, long sent = 0, string? video = null) => new("x", "f", "t", phase, sent, 100, video, null);
        Assert.True(QueueHold.NotStarted(Row(UploadPhase.Queued)));
        Assert.True(QueueHold.NotStarted(Row(UploadPhase.Waiting)));
        Assert.False(QueueHold.NotStarted(Row(UploadPhase.Queued, sent: 10)));
        Assert.False(QueueHold.NotStarted(Row(UploadPhase.Queued, video: "v")));
        Assert.False(QueueHold.NotStarted(Row(UploadPhase.Hashing)));
        Assert.False(QueueHold.NotStarted(Row(UploadPhase.Uploading)));
        Assert.False(QueueHold.NotStarted(Row(UploadPhase.Paused)));
        Assert.False(QueueHold.NotStarted(Row(UploadPhase.Failed)));
    }

    [Fact]
    public void AnUnreadableSavedHoldStartsOff()
    {
        var path = Path.Combine(_dir, "hold.json");
        File.WriteAllText(path, "{not json");
        Assert.False(new QueueHold(path).IsOn);
    }

    /// <summary>A rung encoder that stays on a file until it is let go, and says which files it began.</summary>
    private sealed class HeldEncoder : IRungEncoder
    {
        public readonly ConcurrentQueue<string> Began = new();
        private readonly ConcurrentDictionary<string, TaskCompletionSource> _finish = new();

        public TaskCompletionSource For(string file) => _finish.GetOrAdd(file, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));

        public bool HasBegun(string file) => Began.Contains(file);

        public async Task EncodeAsync(string source, string output, HlsRung rung, MediaSourceInfo info, IProgress<double> progress, CancellationToken cancellationToken)
        {
            var file = Path.GetFileName(source);
            if (!Began.Contains(file)) Began.Enqueue(file);
            await For(file).Task.WaitAsync(cancellationToken);
            File.WriteAllBytes(output, new byte[] { 0 });
        }
    }

    private PreEncodeCoordinator PreEncoderOf(IRungEncoder encoder)
    {
        var media = new DemoRenditionPackaging();
        return new PreEncodeCoordinator(() => new LocalRenditionJob(media, encoder, media, new DemoStudioServices())
        {
            ConfigureUploader = u =>
            {
                u.Read = _ => new byte[] { 0, 0, 0, 0, 0, 0, 0, 0 };
                u.Pause = (_, _) => Task.CompletedTask;
            },
        }, Path.Combine(_dir, "work"));
    }

    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition());
    }

    /// <summary>
    /// The owner's case: files that are encoded on this computer, one encode at a time. Two are sending; the first one's
    /// encode runs and the second one's waits for its turn. Pause new uploads: when the first encode ends, the second must
    /// not begin.
    /// </summary>
    [Fact]
    public async Task PauseNewUploadsStartsNoNewEncode()
    {
        var (_, vm) = await CreateAsync();
        var encoder = new HeldEncoder();
        var pre = PreEncoderOf(encoder);
        vm.PreEncoder = pre;
        pre.MaxRunning = 1;
        vm.PreEncode = true;
        vm.AddFiles(new[] { Video("a.mp4"), Video("b.mp4"), Video("c.mp4") });
        Assert.Equal(3, vm.Start());
        var service = _services.Last();
        service.Set("up1", UploadPhase.Uploading, 40, "v1");
        service.Set("up2", UploadPhase.Uploading, 30, "v2");
        vm.Tick();
        await Until(() => encoder.HasBegun("a.mp4"));
        Assert.True(pre.StatusOf("up2")?.Waiting);

        vm.PauseNewUploads();
        // The running encode finishes
        encoder.For("a.mp4").SetResult();
        await Until(() => pre.StatusOf("up1")?.Outcome != null);
        service.Set("up1", UploadPhase.Uploading, 60, "v1");
        vm.Tick();
        await Task.Delay(200);

        Assert.False(encoder.HasBegun("b.mp4"), "an encode began after Pause new uploads");
        Assert.True(pre.StatusOf("up2")?.Waiting);
        encoder.For("b.mp4").TrySetResult();
        encoder.For("c.mp4").TrySetResult();
    }

    [Fact]
    public async Task PauseEverythingNowPausesTheUploadsThatAreSendingAndResumeSendsThemOn()
    {
        var (_, vm, _) = await ThreeQueuedAsync();
        _queues["u1"].Calls.Clear();

        vm.PauseEverythingNow();

        Assert.True(vm.NewUploadsPaused);
        Assert.True(vm.EverythingPaused);
        Assert.Equal(HoldLevel.Everything, vm.Pipeline.Level);
        Assert.All(new[] { "up1", "up2", "up3" }, id =>
        {
            Assert.Equal(UploadPhase.Paused, PhaseOf(vm, id));
            Assert.True(vm.IsHeld(id));
        });
        Assert.Equal(0, vm.ActiveCount);
        // What it had sent stays: it goes on from there
        Assert.Equal(40, vm.Items.Single(i => i.Id == "up1").SentBytes);

        _queues["u1"].Calls.Clear();
        vm.ToggleNewUploads();

        Assert.False(vm.NewUploadsPaused);
        Assert.False(vm.EverythingPaused);
        Assert.Equal(HoldLevel.Off, vm.Pipeline.Level);
        Assert.Equal(new[] { "resume up1", "resume up2", "resume up3" }, _queues["u1"].Calls);
    }

    /// <summary>With an upload that was sending and waits for its turn again (it has its video already) as well.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PauseEverythingNowBeginsNoFileInThePlaceOfOneItStops(bool oneWaitsAgain)
    {
        var (_, vm, service) = await ThreeQueuedAsync();
        if (oneWaitsAgain) service.Set("up2", UploadPhase.Queued, 20, "v2");
        vm.Tick();
        var queue = _queues["u1"];
        queue.FillsFreePlaces = true;
        queue.Calls.Clear();

        vm.PauseEverythingNow();

        Assert.DoesNotContain(queue.Calls, c => c.StartsWith("begin", StringComparison.Ordinal));
        Assert.All(vm.Items, i => Assert.Equal(UploadPhase.Paused, i.Phase));
        Assert.Null(vm.Items.Single(i => i.Id == "up3").VideoId);
        Assert.Equal(3, vm.HeldCount);

        // Resumed in their order all the same, what was sending first
        queue.Calls.Clear();
        vm.ResumeNewUploads();
        Assert.Equal(new[] { "resume up1", "resume up2", "resume up3" }, queue.Calls);
    }

    [Fact]
    public async Task PauseEverythingNowAfterPauseNewUploadsAlsoPausesWhatRuns()
    {
        var (_, vm, _) = await ThreeQueuedAsync();
        vm.PauseNewUploads();
        Assert.Equal(UploadPhase.Uploading, PhaseOf(vm, "up1"));

        vm.PauseEverythingNow();

        Assert.True(vm.EverythingPaused);
        Assert.Equal(UploadPhase.Paused, PhaseOf(vm, "up1"));
        Assert.Equal(3, vm.HeldCount);
    }

    [Fact]
    public async Task EverythingPausedIsKeptAfterTheAppIsClosedAndOpenedAgain()
    {
        var (_, vm, _) = await ThreeQueuedAsync();
        vm.PauseEverythingNow();
        // StopAsync gives the files just queued only DetailsLimit to be fingerprinted: a busy test run can need longer
        await vm.WhenFingerprintedAsync();
        await vm.StopAsync();

        var (_, again) = await CreateAsync();
        again.Tick();

        Assert.True(again.EverythingPaused);
        Assert.Equal(UploadPhase.Paused, PhaseOf(again, "up1"));
        Assert.Equal(3, again.HeldCount);
    }

    [Fact]
    public async Task PauseEverythingNowStopsTheRunningEncodeAndItBeginsAgainWhenResumed()
    {
        var (_, vm) = await CreateAsync();
        var encoder = new HeldEncoder();
        var pre = PreEncoderOf(encoder);
        vm.PreEncoder = pre;
        vm.PreEncode = true;
        vm.AddFiles(new[] { Video("a.mp4") });
        vm.Start();
        var service = _services.Last();
        service.Set("up1", UploadPhase.Uploading, 40, "v1");
        vm.Tick();
        await Until(() => encoder.HasBegun("a.mp4") && pre.RunningCount == 1);
        Assert.Equal(1, vm.RunningEncodeCount);

        vm.PauseEverythingNow();

        await Until(() => pre.RunningCount == 0);
        Assert.Equal(UploadPhase.Paused, PhaseOf(vm, "up1"));
        // It did not end: it waits to begin again
        Assert.Equal(new PreEncodeStatus(LocalRenditionStage.Probing, 0, null) { Waiting = true, Held = true }, pre.StatusOf("up1"));
        Assert.Equal("studio.upload.preEncode.held", pre.StatusOf("up1")!.LabelKey);

        encoder.For("a.mp4").SetResult();
        vm.ResumeNewUploads();
        await Until(() => pre.StatusOf("up1")?.Outcome == RenditionOutcomeKind.Ready);
    }

    [Fact]
    public async Task TheEncodePageWaitsWhileUploadsArePaused()
    {
        var (_, vm, _) = await ThreeQueuedAsync();
        var encodes = new EncodeQueue(new InstantEncodes());
        vm.Encodes = encodes;

        vm.PauseNewUploads();
        var job = encodes.Add(new EncodeRequest("a.mp4", "a.out.mp4", EncodePreset.Lecture));
        await encodes.WhenIdleAsync();
        Assert.True(encodes.IsHeld);
        Assert.Equal(EncodeStatus.Queued, job.Status);

        vm.ResumeNewUploads();
        await encodes.WhenIdleAsync();
        Assert.False(encodes.IsHeld);
        Assert.Equal(EncodeStatus.Completed, job.Status);
    }

    [Fact]
    public async Task AnEncodeQueueSetWhileUploadsArePausedWaitsToo()
    {
        var (_, vm, _) = await ThreeQueuedAsync();
        vm.PauseNewUploads();
        var encodes = new EncodeQueue(new InstantEncodes());
        vm.Encodes = encodes;
        Assert.True(encodes.IsHeld);
    }

    [Fact]
    public async Task TheNoteSaysWhatStillRunsAndThatItFinishes()
    {
        var (_, vm) = await CreateAsync();
        var encoder = new HeldEncoder();
        vm.PreEncoder = PreEncoderOf(encoder);
        vm.PreEncode = true;
        vm.AddFiles(new[] { Video("a.mp4"), Video("b.mp4"), Video("c.mp4") });
        vm.Start();
        var service = _services.Last();
        service.Set("up1", UploadPhase.Uploading, 40, "v1");
        service.Set("up2", UploadPhase.Uploading, 30, null);
        vm.Tick();
        await Until(() => encoder.HasBegun("a.mp4"));

        vm.PauseNewUploads();

        var en = new Localizer("en");
        Assert.Equal("Uploads are paused: nothing new starts, no upload, encode or file from Move from YouTube, until you choose Resume uploads, also after you close the app. "
            + "Still running, and will finish: 2 files uploading and 1 file encoding.", vm.HoldNote(en));
        var ar = new Localizer("ar");
        Assert.Contains("ملفان يُرفعان", vm.HoldNote(ar));
        Assert.Contains("ملف يُرمَّز", vm.HoldNote(ar));

        vm.PauseEverythingNow();
        Assert.Equal(en["studio.upload.allPaused"], vm.HoldNote(en));
        encoder.For("a.mp4").TrySetResult();
    }

    private sealed class InstantEncodes : IEncodeBackend
    {
        public IReadOnlyList<EncoderChoice> AvailableEncoders() => new[] { new EncoderChoice("sw", EncoderKind.Software) };

        public Task EncodeAsync(EncodeRequest request, EncoderChoice encoder, IProgress<double> progress, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
