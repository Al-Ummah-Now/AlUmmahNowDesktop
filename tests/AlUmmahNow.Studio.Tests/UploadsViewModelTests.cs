using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Shell;
using AlUmmahNow.Studio.Upload;
using AlUmmahNow.Studio.Videos;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

public sealed class UploadsViewModelTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory().FullName;
    private readonly FakeAccounts _accounts = new();
    private readonly FakeTransport _t = new();
    private readonly List<FakeUploads> _services = new();

    public UploadsViewModelTests()
    {
        _t.Responses["get_ChannelAccessList"] = _ => FakeTransport.Json(new { data = new[] { new { id = "c1", userId = "u1", name = "C", isMain = true, role = "owner", capabilities = Array.Empty<string>() } } });
        _accounts.Saved.Add(new StudioAccount("u1", null, "A", null, null, false));
        _accounts.Saved.Add(new StudioAccount("u2", null, "B", null, null, false));
        _accounts.ActiveId = "u1";
    }

    public void Dispose() => TempFolder.Delete(_dir);

    private sealed class FakeUploads : IUploadService
    {
        public readonly List<UploadSpec> Specs = new();
        public readonly Dictionary<string, UploadSnapshot> Items = new();
        public bool Disposed;

        public FakeUploads(string account) => AccountId = account;

        public event EventHandler<string>? Changed;
        public string AccountId { get; }
        public IReadOnlyList<UploadSnapshot> List() => Items.Values.ToList();

        public string Enqueue(UploadSpec spec)
        {
            Specs.Add(spec);
            var id = "up" + Specs.Count;
            Items[id] = new UploadSnapshot(id, spec.FilePath, spec.Title, UploadPhase.Queued, 0, 100, null, null);
            return id;
        }

        public void Finish(string id, string videoId)
        {
            var i = Items[id];
            Items[id] = new UploadSnapshot(id, i.FilePath, i.Title, UploadPhase.Done, 100, 100, videoId, null);
            Changed?.Invoke(this, id);
        }

        public void Pause(string id) { }
        public void Resume(string id) { }
        public void Retry(string id) => Retried.Add(id);
        public Task CancelAsync(string id) => Task.CompletedTask;
        public int WentOn;
        public readonly List<string> Chosen = new();
        public readonly List<string> Retried = new();

        public void GoOn() => WentOn++;

        /// <summary>Another file than the upload's is one with "other" in its name.</summary>
        public Task<bool> ChooseFileAsync(string id, string filePath)
        {
            Chosen.Add(filePath);
            return Task.FromResult(!filePath.Contains("other", StringComparison.Ordinal));
        }

        public void Stands(string id, UploadPhase phase, long sent, Action<UploadSnapshot>? more = null)
        {
            var i = Items[id];
            Items[id] = new UploadSnapshot(id, i.FilePath, i.Title, phase, sent, 100, "v", null);
            more?.Invoke(Items[id]);
            Changed?.Invoke(this, id);
        }

        public void Remove(string id) => Items.Remove(id);
        public Task? Stops;
        public int Stopped;

        public async Task StopAsync(CancellationToken cancellationToken = default)
        {
            Stopped++;
            if (Stops != null) await Stops.WaitAsync(cancellationToken);
        }

        public void Dispose() => Disposed = true;
    }

    private async Task<(StudioShellViewModel Shell, UploadsViewModel Vm)> CreateAsync()
    {
        var api = new StudioApiClient(_t);
        var shell = new StudioShellViewModel(_accounts, api);
        await shell.InitializeAsync();
        var vm = new UploadsViewModel(shell, api, a =>
        {
            var s = new FakeUploads(a);
            _services.Add(s);
            return s;
        }, _dir, () => new DateTimeOffset(2026, 11, 10, 9, 0, 0, TimeSpan.Zero));
        return (shell, vm);
    }

    /// <summary>The core tells of an account from a thread of its own; the page's queue is changed on the UI thread only.</summary>
    [Fact]
    public Task An_account_change_told_on_another_thread_opens_its_queue_on_the_ui_thread() => UiThread.RunAsync(async () =>
    {
        var ui = Environment.CurrentManagedThreadId;
        var openedOn = new List<int>();
        var api = new StudioApiClient(_t);
        var shell = new StudioShellViewModel(_accounts, api);
        await shell.InitializeAsync();
        using var vm = new UploadsViewModel(shell, api, a =>
        {
            openedOn.Add(Environment.CurrentManagedThreadId);
            _services.Add(new FakeUploads(a));
            return _services[^1];
        }, _dir);

        await Task.Run(() =>
        {
            Assert.NotEqual(ui, Environment.CurrentManagedThreadId);
            _accounts.Switch("u2");
        });
        Assert.Equal(new[] { "u1", "u2" }, _services.Select(s => s.AccountId));
        await shell.SwitchAccountAsync("u1");

        Assert.Equal(new[] { "u1", "u2", "u1" }, _services.Select(s => s.AccountId));
        Assert.All(openedOn, thread => Assert.Equal(ui, thread));
    });

    private string Video(string name)
    {
        var p = Path.Combine(_dir, name);
        File.WriteAllText(p, "x");
        return p;
    }

    [Theory]
    [InlineData("en", "English")]
    [InlineData("ar", "العربية")]
    public async Task PlaylistCreatedFromBothNamesIsAvailableToThePicker(string language, string expected)
    {
        _t.Responses["post_PlaylistCreate"] = _ => """
            {"result":{"playlist":{"id":"p1","title":"English","titleLocalized":{"en":"English","ar":"العربية"}}}}
            """;
        var (_, vm) = await CreateAsync();
        Assert.Null(await vm.CreatePlaylistAsync(" ", "", isPublic: true));
        Assert.Empty(_t.Calls("post_PlaylistCreate"));
        var created = await vm.CreatePlaylistAsync(" English ", " العربية ", isPublic: true);
        var playlist = Assert.Single(vm.Playlists);
        Assert.Same(created, playlist);
        Assert.Equal(expected, playlist.TitleFor(language));
    }

    private async Task<(UploadsViewModel Vm, FakeUploads Uploads)> OneUploadAsync()
    {
        var (_, vm) = await CreateAsync();
        vm.AddFiles(new[] { Video("a.mp4") });
        vm.ApplyDefaults();
        Assert.Equal(1, vm.Start());
        return (vm, _services.Single());
    }

    private static string RowOf(UploadsViewModel vm)
    {
        vm.Tick();
        var text = vm.RowText(new App.I18n.Localizer("en"), Assert.Single(vm.Items));
        return string.Concat((text.Main + "|" + text.Second).Where(c => !"\u2066\u2067\u2068\u2069".Contains(c)));
    }

    [Fact]
    public async Task ARowSaysThatItGoesOnUntilMoreIsSaved()
    {
        var (vm, uploads) = await OneUploadAsync();
        Assert.Equal("Waiting its turn|", RowOf(vm));
        // The first bytes of a new upload are no "going on"
        uploads.Stands("up1", UploadPhase.Uploading, 5);
        Assert.Equal("5% uploaded|", RowOf(vm));
        uploads.Stands("up1", UploadPhase.Waiting, 42, u => u.Waiting = UploadWaiting.Internet);
        Assert.Equal("Waiting for internet. Your upload will continue on its own.|42% is saved.", RowOf(vm));
        uploads.Stands("up1", UploadPhase.Uploading, 42);
        Assert.Equal("Continuing from 42%|", RowOf(vm));
        Assert.Equal("Continuing from 42%|", RowOf(vm));
        uploads.Stands("up1", UploadPhase.Uploading, 43);
        Assert.Equal("43% uploaded|", RowOf(vm));
    }

    [Fact]
    public async Task AnotherFileThanTheUploadsIsRefusedInWords()
    {
        var (vm, uploads) = await OneUploadAsync();
        uploads.Stands("up1", UploadPhase.Failed, 0, u => u.Stop = UploadStop.FileGone);
        Assert.Equal("The video file is no longer on this device.|Choose it again to finish the upload.", RowOf(vm));
        await vm.ChooseFileAsync("up1", "/other.mp4");
        Assert.NotEqual("The video file is no longer on this device.|Choose it again to finish the upload.", RowOf(vm));
        await vm.ChooseFileAsync("up1", "/a.mp4");
        Assert.Equal("The video file is no longer on this device.|Choose it again to finish the upload.", RowOf(vm));
        Assert.Equal(new[] { "/other.mp4", "/a.mp4" }, uploads.Chosen);
    }

    [Fact]
    public async Task UploadsRefusedForTheTermsAreTriedAgainOnceAfterReadingThem()
    {
        var (vm, uploads) = await OneUploadAsync();
        var opened = 0;
        vm.OpenTerms = () => opened++;
        uploads.Stands("up1", UploadPhase.Failed, 0, u => u.Stop = UploadStop.Terms);
        vm.Tick();
        vm.CameBack();
        Assert.Empty(uploads.Retried);
        vm.ReadTerms();
        vm.CameBack();
        vm.CameBack();
        Assert.Equal(1, opened);
        Assert.Equal(new[] { "up1" }, uploads.Retried);
    }

    [Fact]
    public async Task TryAgainAsksNowForAnUploadThatWaits()
    {
        var (vm, uploads) = await OneUploadAsync();
        uploads.Stands("up1", UploadPhase.Waiting, 0, u => u.Waiting = UploadWaiting.Later);
        vm.Tick();
        var before = uploads.WentOn;
        vm.TryAgain("up1");
        Assert.Equal((before + 1, 0), (uploads.WentOn, uploads.Retried.Count));
        uploads.Stands("up1", UploadPhase.Failed, 0);
        vm.Tick();
        vm.TryAgain("up1");
        Assert.Equal(new[] { "up1" }, uploads.Retried);
    }

    [Fact]
    public async Task TheTagStillInTheBoxIsUploadedAndOneThatCantBeStopsTheStart()
    {
        var (_, vm) = await CreateAsync();
        vm.AddFiles(new[] { Video("a.mp4") });
        vm.TagField.Type("fiqh, " + new string('x', 60));
        Assert.Equal(0, vm.Start());
        Assert.Equal("studio.tags.tooLong", vm.ErrorKey);
        Assert.Single(vm.Staged);
        vm.TagField.Type("#صلاة_الفجر");
        Assert.Null(vm.ErrorKey);
        Assert.Equal(1, vm.Start());
        Assert.Equal(new[] { "fiqh", "صلاة الفجر" }, Assert.Single(_services.Single().Specs).Tags);
    }

    [Fact]
    public async Task StagesAppliesDefaultsAndQueuesOnTheActiveChannel()
    {
        var (_, vm) = await CreateAsync();
        vm.AddFiles(new[] { Video("b.mp4"), Video("a.mp4"), Path.Combine(_dir, "notes.txt") });
        Assert.Equal(2, vm.Staged.Count);
        vm.Defaults.TitlePattern = "{n}. {filename}";
        vm.Defaults.Visibility = UploadVisibility.Public;
        vm.TagField.Type("fiqh");
        vm.ApplyDefaults();
        Assert.Equal("1. b", vm.Staged[0].Title);
        vm.RenameStaged(vm.Staged[1].FilePath, "  Custom  ");
        Assert.True(vm.CanStart);
        Assert.Equal(2, vm.Start());
        var s = _services.Single();
        Assert.Equal(new[] { "1. b", "Custom" }, s.Specs.Select(x => x.Title));
        Assert.All(s.Specs, x => Assert.Equal("c1", x.ChannelId));
        Assert.All(s.Specs, x => Assert.True(x.IsPublic));
        Assert.Empty(vm.Staged);
        Assert.Equal(2, vm.Items.Count);
        Assert.Null(vm.FinishStepFor("up1"));
    }

    [Fact]
    public async Task ALongTitleIsUploadedWholeAndOneOverTheCapIsNot()
    {
        var (_, vm) = await CreateAsync();
        var file = Video("a.mp4");
        vm.AddFiles(new[] { file });
        var en = new string('x', 101);
        var ar = VideoTitleTests.LongArabic;

        vm.EditStaged(file, StagedField.TitleEn, new string('x', VideoTitle.Max + 1));
        Assert.Equal(VideoTitle.Max + 1, vm.Staged[0].Title.Length);
        Assert.False(vm.CanStart);
        Assert.Equal(0, vm.Start());
        Assert.Single(vm.Staged);

        vm.EditStaged(file, StagedField.TitleEn, en);
        vm.EditStaged(file, StagedField.TitleAr, new string('ع', VideoTitle.Max + 1));
        Assert.False(vm.CanStart);
        vm.EditStaged(file, StagedField.TitleAr, ar);
        Assert.True(vm.CanStart);
        Assert.Equal(1, vm.Start());
        var spec = Assert.Single(_services.Single().Specs);
        Assert.Equal((en, en, ar), (spec.Title, spec.TitleLocalized["en"], spec.TitleLocalized["ar"]));
    }

    [Fact]
    public async Task AWatchedFilesTitleOverTheCapWaitsForAPerson()
    {
        var (_, vm) = await CreateAsync();
        var folder = Directory.CreateDirectory(Path.Combine(_dir, "watched")).FullName;
        File.WriteAllText(Path.Combine(folder, "a.mp4"), "x");
        File.WriteAllText(Path.Combine(folder, "a.json"), "{\"title\":\"" + new string('x', VideoTitle.Max + 1) + "\"}");
        vm.Watch(folder);
        for (var i = 0; i < 4; i++)
        {
            vm.Tick();
            await vm.WatchCheck;
        }

        Assert.Empty(_services.SelectMany(s => s.Specs));
        Assert.True(Assert.Single(vm.Staged).TitleIsTooLong);
        Assert.Equal(VideoTitleText.TooLongKey, vm.ErrorKey);
    }

    private async Task<(UploadsViewModel Vm, FakeUploads Service)> WithUploadAsync()
    {
        var (_, vm) = await CreateAsync();
        vm.Defaults.PlaylistIds = new List<string> { "p1" };
        vm.AddFiles(new[] { Video("a.mp4") });
        vm.Start();
        return (vm, _services.Single());
    }

    private string SavedSteps => File.ReadAllText(Directory.GetFiles(_dir, "finish-*.json").Single());

    /// <summary>What an update must not interrupt: as the queue says now, not as it was at the last tick.</summary>
    [Fact]
    public async Task WorkingIsAsTheQueueSaysNow()
    {
        var (vm, service) = await WithUploadAsync();
        Assert.True(vm.IsWorking);
        // Done, and nothing has ticked since: the list itself says so
        service.Finish("up1", "v1");
        Assert.Equal(1, vm.ActiveCount);
        Assert.False(vm.IsWorking);
    }

    [Fact]
    public async Task DetailsBeingSentAreWork()
    {
        var (vm, service) = await WithUploadAsync();
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _t.Waits = answer.Task;
        service.Finish("up1", "v1");
        vm.Tick();
        Assert.True(vm.IsWorking);
        answer.SetResult();
        await vm.WhenDetailsSentAsync();
        Assert.False(vm.IsWorking);
    }

    [Fact]
    public async Task StoppingWaitsForDetailsSavesWhatIsLeftAndClosesTheQueue()
    {
        var (vm, service) = await WithUploadAsync();
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _t.Waits = answer.Task;
        service.Finish("up1", "v1");
        vm.Tick();
        // What is checked is that it waits, not for how long: a busy test run can need more than DetailsLimit
        var stopping = vm.StopAsync(detailsLimit: TimeSpan.FromSeconds(20));
        Assert.False(stopping.IsCompleted);
        Assert.Equal(0, service.Stopped);
        answer.SetResult();
        await stopping;
        // Sent, so not again at the next start
        Assert.DoesNotContain("up1", SavedSteps);
        Assert.Equal(1, service.Stopped);
        Assert.False(vm.IsWorking);
        // Nothing begins after it
        vm.AddFiles(new[] { Video("b.mp4") });
        Assert.Equal(0, vm.Start());
        vm.Tick();
        Assert.Single(service.Specs);
        // Closing it again is nothing
        vm.Dispose();
        Assert.False(service.Disposed);
    }

    /// <summary>The app's end, with its message loop blocked by the end itself or gone.</summary>
    [Fact]
    public async Task StoppingNeedsNoMessageLoop()
    {
        var (vm, service) = await WithUploadAsync();
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _t.Waits = answer.Task;
        service.Finish("up1", "v1");
        var loop = DeadLoop.Around(vm.Tick);
        answer.SetResult();
        await Task.Run(() => vm.StopAsync(detailsLimit: TimeSpan.FromSeconds(20)));
        Assert.Equal(0, loop.Posted);
        Assert.DoesNotContain("up1", SavedSteps);
        Assert.Equal(1, service.Stopped);
    }

    /// <summary>What was still on its way when the app had to end does not write into the next start's file.</summary>
    [Fact]
    public async Task DetailsThatArriveAfterTheEndChangeNothingOnDisk()
    {
        var (vm, service) = await WithUploadAsync();
        var answer = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _t.Waits = answer.Task;
        service.Finish("up1", "v1");
        vm.Tick();
        await Assert.ThrowsAsync<TimeoutException>(() => vm.StopAsync(detailsLimit: TimeSpan.FromMilliseconds(50)));
        var saved = SavedSteps;
        answer.SetResult();
        await vm.WhenDetailsSentAsync();
        Assert.Equal(saved, SavedSteps);
        Assert.Contains("up1", saved);
    }

    [Fact]
    public async Task StepsAreSavedFromManyThreadsAtOnce()
    {
        var path = Path.Combine(_dir, "finish-many.json");
        var steps = new FinishSteps(path);
        await Task.WhenAll(Enumerable.Range(0, 24).Select(i => Task.Run(() =>
        {
            for (var n = 0; n < 10; n++)
            {
                steps.Add($"{i}-{n}", new FinishStep { ChannelId = "c1" });
                steps.Save();
                if (n % 2 == 0) steps.Remove($"{i}-{n}");
            }
        })));
        steps.Close();
        var again = new FinishSteps(path);
        Assert.NotNull(again.Get("3-1"));
        Assert.Null(again.Get("3-2"));
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
    }

    [Fact]
    public async Task DetailsThatAreNotSentInTimeAreKeptAndTheQueueIsClosedAllTheSame()
    {
        var (vm, service) = await WithUploadAsync();
        _t.Waits = new TaskCompletionSource().Task;
        service.Finish("up1", "v1");
        vm.Tick();
        await Assert.ThrowsAsync<TimeoutException>(() => vm.StopAsync(detailsLimit: TimeSpan.FromMilliseconds(50)));
        Assert.Contains("up1", SavedSteps);
        Assert.Equal(1, service.Stopped);
    }

    [Fact]
    public async Task AQueueThatDoesNotLetGoFailsTheStop()
    {
        var (vm, service) = await WithUploadAsync();
        service.Stops = new TaskCompletionSource().Task;
        using var late = new CancellationTokenSource(50);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => vm.StopAsync(late.Token));
    }

    [Fact]
    public async Task NothingStartsAtATimeThatIsTooSoon()
    {
        var (_, vm) = await CreateAsync();
        vm.Defaults.Visibility = UploadVisibility.Scheduled;
        vm.Defaults.ScheduleStart = vm.Now.AddMinutes(14);
        vm.AddFiles(new[] { Video("a.mp4") });
        Assert.True(vm.ScheduleIsTooSoon);
        Assert.False(vm.CanStart);
        var said = 0;
        vm.PropertyChanged += (_, e) => said += e.PropertyName == nameof(UploadsViewModel.CanStart) ? 1 : 0;
        Assert.Equal(0, vm.Start());
        Assert.Equal(1, said);
        Assert.Single(vm.Staged);
        // What a watched folder finds does not wait for someone to choose
        var folder = Directory.CreateDirectory(Path.Combine(_dir, "watched")).FullName;
        File.WriteAllBytes(Path.Combine(folder, "b.mp4"), new byte[10]);
        vm.Watch(folder);
        vm.Tick();
        vm.Tick();
        Assert.Equal("b", Assert.Single(_services[0].Specs).Title);
        Assert.Equal(vm.Now.AddMinutes(15), vm.FinishStepFor("up1")?.PublishAt);
        vm.Defaults.ScheduleStart = vm.Now.AddMinutes(15);
        vm.ApplyDefaults();
        Assert.True(vm.CanStart);
        // Not scheduled: its time is not asked for
        vm.Defaults.ScheduleStart = vm.Now.AddMinutes(-1);
        vm.Defaults.Visibility = UploadVisibility.Private;
        Assert.True(vm.CanStart);
    }

    [Fact]
    public async Task FinishStepsRunOnceTheVideoExistsAndSurviveARestart()
    {
        var (_, vm) = await CreateAsync();
        vm.Defaults.Visibility = UploadVisibility.Scheduled;
        vm.Defaults.ScheduleStart = new DateTimeOffset(2026, 11, 12, 6, 0, 0, TimeSpan.Zero);
        vm.Defaults.Language = "ar";
        vm.Defaults.PlaylistIds = new List<string> { "p1" };
        vm.AddFiles(new[] { Video("a.mp4") });
        vm.Start();
        Assert.False(_services[0].Specs[0].IsPublic);
        Assert.NotNull(vm.FinishStepFor("up1"));

        // Restart: a new view-model reads the saved step.
        vm.Dispose();
        var (_, again) = await CreateAsync();
        var service = _services[1];
        service.Items["up1"] = new UploadSnapshot("up1", "a.mp4", "a", UploadPhase.Uploading, 50, 100, "vid1", null);
        Assert.NotNull(again.FinishStepFor("up1"));
        service.Finish("up1", "vid1");
        again.Tick();
        await again.WhenDetailsSentAsync();
        Assert.Null(again.FinishStepFor("up1"));
        Assert.Equal("{\"language\":\"ar\"}", Assert.Single(_t.Calls("put_VideoUpdate")).BodyJson);
        Assert.Equal("p1", Assert.Single(_t.Calls("post_PlaylistVideosBulkAdd")).PathParams["id"]);
        Assert.Contains("2026-11-12T06:00:00Z", Assert.Single(_t.Calls("post_VideoScheduleCreate")).BodyJson);
    }

    [Fact]
    public async Task AFailedFinishIsKeptForRetry()
    {
        _t.Responses["post_VideoScheduleCreate"] = _ => throw new StudioApiException("busy", 503);
        var (_, vm) = await CreateAsync();
        vm.Defaults.Visibility = UploadVisibility.Scheduled;
        vm.AddFiles(new[] { Video("a.mp4") });
        vm.Start();
        _services[0].Finish("up1", "vid1");
        vm.Tick();
        await vm.WhenDetailsSentAsync();
        var step = vm.FinishStepFor("up1");
        Assert.NotNull(step);
        Assert.Equal(1, step!.Attempts);
    }

    private static readonly DateTimeOffset PublishAt = new(2026, 11, 12, 6, 0, 0, TimeSpan.Zero);

    /// <summary>An uploaded video with a language, a playlist and a publish time still to be sent.</summary>
    private async Task<UploadsViewModel> ScheduledAsync(DateTimeOffset? at = null)
    {
        var (_, vm) = await CreateAsync();
        vm.FinishPause = (_, _) => Task.CompletedTask;
        vm.Defaults.Visibility = UploadVisibility.Scheduled;
        vm.Defaults.ScheduleStart = at ?? PublishAt;
        vm.Defaults.Language = "ar";
        vm.Defaults.PlaylistIds = new List<string> { "p1" };
        vm.AddFiles(new[] { Video("a.mp4") });
        vm.Start();
        _services[0].Finish("up1", "vid1");
        return vm;
    }

    private static async Task TickUntil(UploadsViewModel vm, Func<bool> done)
    {
        await ScreensSetup.Until(() =>
        {
            vm.Tick();
            return done();
        });
        await vm.WhenDetailsSentAsync();
    }

    private int Asked(string operation) => _t.Calls(operation).Count;

    [Fact]
    public async Task APublishTimeThatPassedAsksForAnotherOne()
    {
        _t.Responses["post_VideoScheduleCreate"] = _ => throw StudioApiException.FromServer("no", 400, "SCH001");
        var vm = await ScheduledAsync();
        await TickUntil(vm, () => vm.HasPublishPassed("up1"));
        for (var i = 0; i < 3; i++) vm.Tick();
        await vm.WhenDetailsSentAsync();
        // Asked once, everything else is sent, nothing publishes and nothing failed
        Assert.Equal((1, 1, 1), (Asked("put_VideoUpdate"), Asked("post_PlaylistVideosBulkAdd"), Asked("post_VideoScheduleCreate")));
        Assert.Null(vm.ErrorKey);
        var row = vm.RowText(new AlUmmahNow.App.I18n.Localizer("en"), Assert.Single(vm.Items));
        Assert.Equal(UploadRowButton.PublishTime, row.Buttons[0]);

        // Said after a restart too
        vm.Dispose();
        var (_, again) = await CreateAsync();
        _services[1].Items["up1"] = new UploadSnapshot("up1", "a.mp4", "a", UploadPhase.Done, 100, 100, "vid1", null);
        again.Tick();
        await again.WhenDetailsSentAsync();
        Assert.True(again.HasPublishPassed("up1"));
        Assert.Equal(1, Asked("post_VideoScheduleCreate"));

        _t.Responses["post_VideoScheduleCreate"] = _ => "{}";
        again.ChoosePublishTime("up1", new DateTimeOffset(2026, 11, 20, 6, 0, 0, TimeSpan.Zero), "Asia/Riyadh");
        await again.WhenDetailsSentAsync();
        Assert.Null(again.FinishStepFor("up1"));
        Assert.False(again.HasPublishPassed("up1"));
        var sent = _t.Calls("post_VideoScheduleCreate")[^1].BodyJson;
        Assert.Contains("2026-11-20T06:00:00Z", sent);
        Assert.Contains("Asia/Riyadh", sent);
        Assert.Equal((1, 1), (Asked("put_VideoUpdate"), Asked("post_PlaylistVideosBulkAdd")));
    }

    [Fact]
    public async Task ATimeRefusedForBeingTooFarAheadHasNotPassed()
    {
        _t.Responses["post_VideoScheduleCreate"] = _ => throw StudioApiException.FromServer("no", 400, "SCH001");
        var vm = await ScheduledAsync(new DateTimeOffset(2027, 11, 1, 6, 0, 0, TimeSpan.Zero));
        await TickUntil(vm, () => vm.ErrorKey != null);
        Assert.Equal("studio.upload.finishFailed", vm.ErrorKey);
        Assert.False(vm.HasPublishPassed("up1"));
        Assert.Equal(UploadsViewModel.MaxFinishAttempts, Asked("post_VideoScheduleCreate"));
    }

    [Theory]
    [InlineData("SCH004")]
    [InlineData("SCH005")]
    [InlineData("premiere_scheduled")]
    public async Task AScheduleThatIsThereAlreadyEndsTheStep(string code)
    {
        _t.Responses["post_VideoScheduleCreate"] = _ => throw StudioApiException.FromServer("no", 409, code);
        var vm = await ScheduledAsync();
        vm.Tick();
        await vm.WhenDetailsSentAsync();
        Assert.Null(vm.FinishStepFor("up1"));
        Assert.Equal(1, Asked("post_VideoScheduleCreate"));
        Assert.Null(vm.ErrorKey);
    }

    public static TheoryData<string> NotYet => new() { "busy", "offline", "limit" };

    [Theory]
    [MemberData(nameof(NotYet))]
    public async Task WhatTheServerDoesNotTakeYetIsNoFailedAttempt(string why)
    {
        Exception No() => why switch
        {
            "busy" => StudioApiException.FromServer("busy", 409, "job_in_progress"),
            "offline" => StudioApiException.Network("offline", new HttpRequestException()),
            _ => new RateLimitedException(TimeSpan.FromSeconds(30)),
        };
        _t.Responses["post_VideoScheduleCreate"] = _ => Asked("post_VideoScheduleCreate") > 8 ? "{}" : throw No();
        var vm = await ScheduledAsync();
        var pauses = new List<TimeSpan>();
        vm.FinishPause = (pause, _) =>
        {
            lock (pauses) pauses.Add(pause);
            return Task.CompletedTask;
        };
        await TickUntil(vm, () => vm.FinishStepFor("up1") == null);
        Assert.Equal(9, Asked("post_VideoScheduleCreate"));
        Assert.Equal((1, 1), (Asked("put_VideoUpdate"), Asked("post_PlaylistVideosBulkAdd")));
        Assert.Null(vm.ErrorKey);
        Assert.All(pauses, pause => Assert.True(pause >= TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task AServerThatStaysBusyIsNotAskedForEver()
    {
        _t.Responses["post_VideoScheduleCreate"] = _ => throw StudioApiException.FromServer("busy", 409, "job_in_progress");
        var vm = await ScheduledAsync();
        await TickUntil(vm, () => vm.ErrorKey != null);
        Assert.Equal(UploadsViewModel.MaxBusyAnswers + UploadsViewModel.MaxFinishAttempts, Asked("post_VideoScheduleCreate"));
    }

    [Fact]
    public async Task ARefusedDetailDoesNotHoldTheOthersBack()
    {
        _t.Responses["post_PlaylistVideosBulkAdd"] = _ => throw StudioApiException.FromServer("no", 409, "playlist_full");
        var vm = await ScheduledAsync();
        await TickUntil(vm, () => vm.ErrorKey != null);
        Assert.Equal((1, UploadsViewModel.MaxFinishAttempts, 1), (Asked("put_VideoUpdate"), Asked("post_PlaylistVideosBulkAdd"), Asked("post_VideoScheduleCreate")));
    }

    [Fact]
    public async Task SwitchingAccountsOpensThatAccountsQueue()
    {
        var (shell, vm) = await CreateAsync();
        Assert.Equal("u1", _services[0].AccountId);
        await shell.SwitchAccountAsync("u2");
        Assert.True(_services[0].Disposed);
        Assert.Equal("u2", _services[1].AccountId);
        await shell.SignOutAsync("u2");
        await shell.SignOutAsync("u1");
        Assert.False(vm.CanStart);
    }

    [Fact]
    public async Task FolderAddAndWatch()
    {
        var (_, vm) = await CreateAsync();
        var folder = Path.Combine(_dir, "batch");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "2.mp4"), "x");
        File.WriteAllText(Path.Combine(folder, "10.mp4"), "x");
        vm.AddFolder(folder, recursive: false);
        Assert.Equal(new[] { "2", "10" }, vm.Staged.Select(s => s.Title));
        vm.ClearStaged();

        vm.Watch(folder);
        vm.Tick(); // first scan records sizes
        vm.Tick(); // unchanged sizes: queued
        Assert.Equal(2, _services[0].Specs.Count);
        Assert.Empty(vm.Staged);
    }

    [Fact]
    public async Task WatchFolderQueuePreservesStagedListAndPerFileEdits()
    {
        var (_, vm) = await CreateAsync();
        var staged = Video("staged.mp4");
        vm.AddFiles(new[] { staged });
        var before = vm.Staged;
        vm.EditStaged(staged, StagedField.TitleAr, "عنوان عربي");
        vm.EditStaged(staged, StagedField.DescriptionEn, "Per-file description");

        var watchDir = Path.Combine(_dir, "watched");
        Directory.CreateDirectory(watchDir);
        File.WriteAllText(Path.Combine(watchDir, "incoming.mp4"), "x");
        vm.Watch(watchDir);
        vm.Tick();
        vm.Tick();

        Assert.Single(_services[0].Specs);
        Assert.Same(before, vm.Staged);
        // Re-applying defaults still keeps the staged file's own edits intact.
        vm.ApplyDefaults();
        var plan = Assert.Single(vm.Staged);
        Assert.Equal("عنوان عربي", plan.TitleAr);
        Assert.Equal("Per-file description", plan.Description);
    }
}
