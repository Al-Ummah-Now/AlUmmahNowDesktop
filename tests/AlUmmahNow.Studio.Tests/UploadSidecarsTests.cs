using System.Reflection;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Shell;
using AlUmmahNow.Studio.Upload;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

/// <summary>
/// The Upload page with the Tools importer's bulk features: sidecars shown and sent once the video exists, caption
/// languages chosen per file, and files uploaded before left out.
/// </summary>
public sealed class UploadSidecarsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory().FullName;
    private readonly FakeAccounts _accounts = new();
    private readonly FakeTransport _t = new();
    private readonly List<Uploads> _services = new();
    private readonly Edit _edit = (Edit)(object)DispatchProxy.Create<IVideoEditApi, Edit>();
    private readonly Resumes _resumes = new();
    private bool _dubsOn;

    public UploadSidecarsTests()
    {
        _t.Responses["get_ChannelAccessList"] = _ => FakeTransport.Json(new { data = new[] { new { id = "c1", userId = "u1", name = "C", isMain = true, role = "owner", capabilities = Array.Empty<string>() } } });
        _accounts.Saved.Add(new StudioAccount("u1", null, "A", null, null, false));
        _accounts.ActiveId = "u1";
    }

    public void Dispose() => TempFolder.Delete(_dir);

    private async Task<UploadsViewModel> CreateAsync(string? stateDir = null)
    {
        var api = new StudioApiClient(_t);
        _t.Responses["GET " + FeaturesClient.Route] = _ => FakeTransport.Json(new { features = new { audioTracks = _dubsOn } });
        var shell = new StudioShellViewModel(_accounts, api, new FeaturesClient(_t));
        await shell.InitializeAsync();
        return new UploadsViewModel(shell, api, a =>
        {
            var s = new Uploads(a);
            _services.Add(s);
            return s;
        }, stateDir ?? Path.Combine(_dir, "state"), () => new DateTimeOffset(2026, 12, 9, 9, 0, 0, TimeSpan.Zero))
        {
            Thumbnails = (IVideoEditApi)(object)_edit,
            UploadCheck = _resumes,
            Delay = (_, _) => Task.CompletedTask,
        };
    }

    private string Write(string name, string text)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, text);
        return path;
    }

    /// <summary>The checks run off the UI thread; their answers come with a tick.</summary>
    private static async Task CheckedAsync(UploadsViewModel vm)
    {
        for (var i = 0; i < 500 && (vm.IsChecking || vm.Staged.Any(p => p.Check == null)); i++)
        {
            await Task.Delay(10);
            vm.Tick();
        }

        Assert.False(vm.IsChecking);
    }

    [Fact]
    public async Task A_dub_resumes_on_the_existing_video_after_restart()
    {
        _dubsOn = true;
        var (vm, video) = await UploadedOnceAsync();
        var dubPath = Path.Combine(_dir, "talk.en.wav");
        using (var file = File.Create(dubPath)) file.SetLength(5 * 1024 * 1024);
        var api = new Dubs();
        vm.DubUpload = api;
        vm.AddFiles(new[] { video, dubPath });
        await CheckedAsync(vm);
        Assert.Single(vm.Staged);
        Assert.True(vm.CanStart);
        Assert.Equal(1, vm.Start());
        await vm.WhenDetailsSentAsync();
        vm.Tick();
        vm.Tick();
        await vm.WhenDetailsSentAsync();
        vm.Tick();
        Assert.Equal("failed", Assert.Single(vm.DubsFor("existing:v1")).State);
        Assert.Equal(4 * 1024 * 1024, api.Offset);
        Assert.Single(_services[0].Specs);

        await vm.StopAsync();
        var restarted = await CreateAsync();
        restarted.DubUpload = api;
        restarted.Tick();
        var part = Assert.Single(restarted.DubsFor("existing:v1"));
        Assert.Equal(1, part.Attempts);
        restarted.RetryDub("existing:v1", part);
        restarted.Tick();
        await restarted.WhenDetailsSentAsync();
        restarted.Tick();

        Assert.Equal(new long[] { 0, 4 * 1024 * 1024, 4 * 1024 * 1024 }, api.Writes);
        Assert.Equal(1, api.Creates);
        Assert.True(api.Completed);
        Assert.Empty(_services[1].Specs);
    }

    [Fact]
    public async Task A_dub_is_never_queued_as_a_video_when_audio_tracks_are_off()
    {
        var vm = await CreateAsync();
        var video = Write("x.mp4", "video");
        var dub = Write("x.en-US.mp4", "dub");
        vm.AddFiles(new[] { video, dub });
        Assert.Single(vm.Staged);
        Assert.Single(vm.Staged[0].Sidecars!.Dubs);
        Assert.False(vm.DubsOn);
        Assert.Equal(1, vm.Start());
        Assert.Equal(video, Assert.Single(_services[0].Specs).FilePath);
        Assert.Empty(vm.DubsFor("up1"));
        await vm.WhenFingerprintedAsync();
    }

    private sealed class Dubs : IDubUploadApi
    {
        public int Creates { get; private set; }
        public long Offset { get; private set; }
        public bool Completed { get; private set; }
        public List<long> Writes { get; } = new();
        private AudioTrackInfo? _track;

        public Task<AudioTracksView> ListDubsAsync(string videoId, CancellationToken ct)
        {
            Assert.Equal("v1", videoId);
            return Task.FromResult(new AudioTracksView
            {
                Ready = true,
                Tracks = _track == null ? Array.Empty<AudioTrackInfo>() : new[] { _track },
            });
        }

        public Task<AudioTrackInfo> CreateDubAsync(string videoId, string language, string fileName, long size, CancellationToken ct)
        {
            Creates++;
            Assert.Equal(("v1", "en"), (videoId, language));
            _track = new AudioTrackInfo { Id = "track", Language = language, FileName = fileName, State = "uploading", Source = "upload", Bytes = size };
            return Task.FromResult(_track);
        }

        public Task<long> WriteDubAsync(string videoId, string trackId, long offset, byte[] bytes, CancellationToken ct)
        {
            Assert.Equal(("v1", "track", Offset), (videoId, trackId, offset));
            Writes.Add(offset);
            if (Writes.Count == 2) throw new UnauthorizedAccessException();
            Offset += bytes.Length;
            _track!.UploadedBytes = Offset;
            return Task.FromResult(Offset);
        }

        public Task CompleteDubAsync(string videoId, string trackId, CancellationToken ct)
        {
            Completed = true;
            _track!.State = "processing";
            return Task.CompletedTask;
        }

        public Task RetryDubAsync(string videoId, string trackId, CancellationToken ct) => throw new NotSupportedException();
    }

    [Theory]
    [InlineData("""[{"start":"NaN","title":"intro"}]""")]
    [InlineData("""[{"start":"Infinity","title":"intro"}]""")]
    [InlineData("""[{"start":1e300,"title":"intro"}]""")]
    [InlineData("""[{"start":0,"end":-1,"title":"intro"}]""")]
    [InlineData("{")]
    public async Task Bad_chapters_show_on_their_row_and_the_batch_queues(string json)
    {
        var first = Write("first.mp4", "first");
        var next = Write("next.mp4", "next");
        Write("first.chapters.json", json);
        var vm = await CreateAsync();
        vm.AddFiles(new[] { first, next });
        Assert.Contains(vm.StagedFile(first)!.Sidecars!.Notes, n =>
            n.Code == SidecarNoteCode.ChaptersUnreadable && n.Detail == "first.chapters.json");
        Assert.Equal(2, vm.Start());
        Assert.Equal(new[] { first, next }, _services.Single().Specs.Select(s => s.FilePath));
        await vm.WhenFingerprintedAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Changing_watch_discards_an_outstanding_check(bool switchFolder)
    {
        var (vm, _) = await UploadedOnceAsync();
        var answer = new TaskCompletionSource<ImportResume>(TaskCreationOptions.RunContinuationsAsynchronously);
        _resumes.Waits = answer.Task;
        vm.Watch(_dir);
        vm.Tick();
        vm.Tick();
        await _resumes.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        vm.Watch(switchFolder ? Directory.CreateDirectory(Path.Combine(_dir, "other")).FullName : null);
        answer.SetResult(new ImportResume { Kind = "gone" });
        await vm.WatchCheck;
        vm.Tick();
        Assert.Single(_services.Single().Specs);
        _resumes.Waits = null;
        var talk = Path.Combine(_dir, "talk.mp4");
        vm.AddFiles(new[] { talk });
        await CheckedAsync(vm);
        Assert.True(vm.StagedFile(talk)!.IsAlreadyUploaded);
    }

    [Theory]
    [InlineData(UploadPhase.Done)]
    [InlineData(UploadPhase.Queued)]
    [InlineData(UploadPhase.Cancelled)]
    [InlineData(UploadPhase.Failed)]
    public async Task A_late_fingerprint_respects_the_rows_outcome(UploadPhase phase)
    {
        var talk = Write("talk.mp4", "talk");
        var state = Path.Combine(_dir, "state");
        var vm = await CreateAsync(state);
        using var release = new ManualResetEventSlim();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.Fingerprint = path =>
        {
            started.SetResult();
            Assert.True(release.Wait(TimeSpan.FromSeconds(10)));
            return FileFingerprint.Compute(path);
        };
        vm.AddFiles(new[] { talk });
        Assert.Equal(1, vm.Start());
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var service = _services.Single();
            if (phase == UploadPhase.Queued) vm.Remove("up1");
            else
            {
                service.SetPhase("up1", phase, phase == UploadPhase.Done ? "v1" : null);
                vm.Tick();
                await vm.WhenDetailsSentAsync();
                if (phase == UploadPhase.Done)
                {
                    vm.ClearFinished();
                    Assert.Empty(service.Items);
                }
            }
        }
        finally
        {
            release.Set();
            await vm.WhenFingerprintedAsync();
        }
        var ledger = new UploadedFiles(Path.Combine(state, "uploaded-7531.json"));
        Assert.False(ledger.IsPending("up1"));
        Assert.Equal(phase == UploadPhase.Done ? "v1" : null, ledger.Find(FileFingerprint.Compute(talk).ClaimKey("c1", "u1"))?.VideoId);
    }

    [Fact]
    public async Task Sidecars_and_metadata_show_on_the_row_before_the_upload()
    {
        var talk = Write("talk.mp4", "talk");
        Write("talk.ar.srt", CaptionLanguageTests.ArabicSrt);
        Write("talk.json", """{"title":"From the file","tags":["fasting"]}""");
        var vm = await CreateAsync();
        vm.Defaults.Tags = new List<string> { "batch" };

        // Nothing uploaded to the channel from here yet: the file is new at once
        vm.AddFiles(new[] { talk });
        Assert.False(vm.IsChecking);

        var plan = Assert.Single(vm.Staged);
        Assert.Equal("From the file", plan.Title);
        Assert.Equal(new[] { "fasting" }, plan.Tags);
        Assert.Equal("ar", Assert.Single(plan.Sidecars!.Captions).Language);
        Assert.Equal(FileCheckState.New, plan.Check!.State);
        Assert.True(vm.CanStart);
        // What the person types stays over the file's metadata
        vm.RenameStaged(talk, "Typed");
        Assert.Equal("Typed", Assert.Single(vm.Staged).Title);
    }

    [Fact]
    public async Task Captions_and_chapters_are_sent_once_the_video_is_processed()
    {
        var talk = Write("talk.mp4", "talk");
        Write("talk.ar.srt", CaptionLanguageTests.ArabicSrt);
        Write("talk.chapters.txt", "0:00 Intro\n0:30 Fasting\n");
        var vm = await CreateAsync();
        vm.AddFiles(new[] { talk });
        await CheckedAsync(vm);
        Assert.Equal(1, vm.Start());
        var service = _services.Single();

        // Still being processed: the captions go, the chapters wait
        _edit.Duration = 0;
        service.Finish("up1", "v1");
        vm.Tick();
        await vm.WhenDetailsSentAsync();
        Assert.Equal(new[] { ("c1", "v1", "ar", "talk.ar.srt") }, _edit.Subtitles);
        Assert.Empty(_edit.Chapters);
        Assert.NotNull(vm.FinishStepFor("up1")?.Chapters);
        Assert.Empty(vm.FinishStepFor("up1")!.Captions);
    }

    [Fact]
    public async Task Chapters_are_saved_against_the_videos_length()
    {
        var talk = Write("talk.mp4", "talk");
        Write("talk.chapters.txt", "0:00 Intro\n0:30 Fasting\n");
        var vm = await CreateAsync();
        vm.AddFiles(new[] { talk });
        await CheckedAsync(vm);
        vm.Start();
        _edit.Duration = 90;
        _services.Single().Finish("up1", "v1");
        vm.Tick();
        await vm.WhenDetailsSentAsync();

        var (video, source, chapters) = Assert.Single(_edit.Chapters);
        Assert.Equal(("v1", "imported"), (video, source));
        Assert.Equal(new[] { (0, "Intro"), (30, "Fasting") }, chapters.Select(c => (c.StartTime, c.Title)));
        Assert.Null(vm.FinishStepFor("up1"));
    }

    [Fact]
    public async Task A_refused_caption_is_left_out_and_said_so()
    {
        var talk = Write("talk.mp4", "talk");
        Write("talk.ar.srt", CaptionLanguageTests.ArabicSrt);
        var vm = await CreateAsync();
        vm.AddFiles(new[] { talk });
        await CheckedAsync(vm);
        vm.Start();
        _edit.RefuseSubtitles = 422;
        _services.Single().Finish("up1", "v1");
        vm.Tick();
        await vm.WhenDetailsSentAsync();
        vm.Tick();

        Assert.Equal("studio.upload.sidecar.captionLeftOut", vm.ErrorKey);
        Assert.Null(vm.FinishStepFor("up1"));
    }

    [Fact]
    public async Task A_caption_language_is_chosen_per_file()
    {
        var talk = Write("talk.mp4", "talk");
        var srt = Write("talk.srt", "1\n00:00:01,000 --> 00:00:05,000\nAujourd'hui nous allons parler des règles du jeûne, qui sont nombreuses.\n");
        var vm = await CreateAsync();
        vm.AddFiles(new[] { talk });
        await CheckedAsync(vm);
        Assert.Equal(new[] { srt }, vm.UnknownCaptionsOf(talk));
        Assert.Empty(Assert.Single(vm.Staged).Sidecars!.Captions);
        var version = vm.SidecarsVersion;

        vm.ChooseCaptionLanguage(talk, srt, "en");

        Assert.True(vm.SidecarsVersion > version);
        Assert.Equal("en", vm.CaptionLanguageOf(talk, srt));
        var caption = Assert.Single(Assert.Single(vm.Staged).Sidecars!.Captions);
        Assert.Equal(("en", true), (caption.Language, caption.Chosen));
        Assert.False(vm.CaptionChoiceIsTaken(talk, srt));

        // Left out again
        vm.ChooseCaptionLanguage(talk, srt, null);
        Assert.Empty(Assert.Single(vm.Staged).Sidecars!.Captions);
        // Only Arabic and English
        vm.ChooseCaptionLanguage(talk, srt, "fr");
        Assert.Null(vm.CaptionLanguageOf(talk, srt));
    }

    [Fact]
    public async Task A_chosen_language_the_video_has_is_taken()
    {
        var talk = Write("talk.mp4", "talk");
        Write("talk.ar.srt", CaptionLanguageTests.ArabicSrt);
        var srt = Write("talk.srt", "1\n");
        var vm = await CreateAsync();
        vm.AddFiles(new[] { talk });
        await CheckedAsync(vm);

        vm.ChooseCaptionLanguage(talk, srt, "ar");

        Assert.True(vm.CaptionChoiceIsTaken(talk, srt));
        Assert.Equal("talk.ar.srt", Path.GetFileName(Assert.Single(Assert.Single(vm.Staged).Sidecars!.Captions).Path));
    }

    /// <summary>Uploads one file to its end, so the record has it.</summary>
    private async Task<(UploadsViewModel Vm, string Path)> UploadedOnceAsync()
    {
        var talk = Write("talk.mp4", "talk");
        var vm = await CreateAsync();
        vm.AddFiles(new[] { talk });
        await CheckedAsync(vm);
        Assert.Equal(1, vm.Start());
        // Nothing was uploaded to the channel before: new at once, fingerprinted once queued
        await vm.WhenFingerprintedAsync();
        _services[^1].Finish("up1", "v1");
        vm.Tick();
        await vm.WhenDetailsSentAsync();
        return (vm, talk);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Overlapping_batches_and_watch_share_the_live_hash_limit(bool emptyHistory)
    {
        var vm = emptyHistory ? await CreateAsync() : (await UploadedOnceAsync()).Vm;
        vm.Speeds = vm.Speeds with { Hash = 1 };
        using var finish = new SemaphoreSlim(0);
        int entered = 0, active = 0, peak = 0;
        var gate = new object();
        vm.Fingerprint = path =>
        {
            lock (gate)
            {
                peak = Math.Max(peak, ++active);
                entered++;
            }
            try
            {
                Assert.True(finish.Wait(TimeSpan.FromSeconds(10)));
                return FileFingerprint.Compute(path);
            }
            finally
            {
                lock (gate) active--;
            }
        };

        var folder = Directory.CreateDirectory(Path.Combine(_dir, "watch")).FullName;
        File.WriteAllText(Path.Combine(folder, "watched.mp4"), "watch");
        vm.Watch(folder);
        vm.Tick();
        foreach (var name in new[] { "one", "two", "three" })
        {
            vm.AddFiles(new[] { Write(name + ".mp4", name) });
            if (emptyHistory) Assert.Equal(1, vm.Start());
        }
        vm.Tick();

        try
        {
            Assert.True(SpinWait.SpinUntil(() => vm.WaitingChecks == 3, TimeSpan.FromSeconds(5)));
            vm.Speeds = vm.Speeds with { Hash = 2 };
            Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref entered) == 2, TimeSpan.FromSeconds(5)));
            vm.Speeds = vm.Speeds with { Hash = 1 };
            finish.Release();
            Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref active) == 1, TimeSpan.FromSeconds(5)));
            Assert.Equal(2, vm.WaitingChecks);
        }
        finally
        {
            finish.Release(4);
            await vm.WatchCheck;
            await vm.WhenFingerprintedAsync();
            await CheckedAsync(vm);
        }
        Assert.Equal(4, entered);
        Assert.Equal(2, peak);
    }

    [Fact]
    public async Task A_file_uploaded_before_is_shown_as_such_and_not_uploaded_again()
    {
        var (vm, talk) = await UploadedOnceAsync();
        var other = Write("other.mp4", "other");

        vm.AddFiles(new[] { talk, other });
        await CheckedAsync(vm);

        Assert.Equal(new[] { "c1/v1" }, _resumes.Asked);
        Assert.True(vm.StagedFile(talk)!.IsAlreadyUploaded);
        Assert.Equal((1, 1), (vm.ToUploadCount, vm.AlreadyUploadedCount));
        Assert.Equal(1, vm.Start());
        Assert.Equal(new[] { talk, other }, _services.Single().Specs.Select(s => s.FilePath));
        Assert.Empty(vm.Staged);
    }

    [Fact]
    public async Task A_file_is_checked_before_it_can_be_uploaded_once_the_channel_has_uploads()
    {
        var (vm, _) = await UploadedOnceAsync();
        var answer = new TaskCompletionSource<ImportResume>(TaskCreationOptions.RunContinuationsAsynchronously);
        _resumes.Waits = answer.Task;
        var talk = Path.Combine(_dir, "talk.mp4");

        vm.AddFiles(new[] { talk, Write("other.mp4", "other") });

        Assert.True(vm.IsChecking);
        Assert.False(vm.CanStart);
        Assert.Equal(0, vm.Start());
        answer.SetResult(new ImportResume { Kind = "completed" });
        await CheckedAsync(vm);
        Assert.True(vm.CanStart);
        Assert.True(vm.StagedFile(talk)!.IsAlreadyUploaded);
    }

    /// <summary>An upload done before its file was fingerprinted is recorded at a later tick.</summary>
    [Fact]
    public async Task An_upload_done_before_its_fingerprint_is_still_recorded()
    {
        var talk = Write("talk.mp4", "talk");
        var vm = await CreateAsync();
        vm.AddFiles(new[] { talk });
        vm.Start();
        _services.Single().Finish("up1", "v1");
        vm.Tick();
        await vm.WhenFingerprintedAsync();
        vm.Tick();
        await vm.WhenDetailsSentAsync();

        vm.AddFiles(new[] { talk });
        await CheckedAsync(vm);
        Assert.True(vm.StagedFile(talk)!.IsAlreadyUploaded);
    }

    [Fact]
    public async Task A_registered_fingerprint_survives_a_failed_upload_that_is_retried()
    {
        var talk = Write("talk.mp4", "talk");
        var vm = await CreateAsync();
        vm.AddFiles(new[] { talk });
        Assert.Equal(1, vm.Start());
        await vm.WhenFingerprintedAsync();
        var service = _services.Single();
        service.SetPhase("up1", UploadPhase.Failed, null);
        vm.Tick();
        vm.Retry("up1");
        service.Finish("up1", "v1");
        vm.Tick();
        await vm.WhenDetailsSentAsync();
        vm.AddFiles(new[] { talk });
        await CheckedAsync(vm);
        Assert.True(vm.StagedFile(talk)!.IsAlreadyUploaded);
    }

    [Fact]
    public async Task The_record_is_kept_for_the_next_start()
    {
        var state = Path.Combine(_dir, "state");
        var (_, talk) = await UploadedOnceAsync();
        var again = await CreateAsync(state);
        again.AddFiles(new[] { talk });
        await CheckedAsync(again);
        Assert.True(again.StagedFile(talk)!.IsAlreadyUploaded);
    }

    [Fact]
    public async Task A_file_uploaded_before_can_be_uploaded_again()
    {
        var (vm, talk) = await UploadedOnceAsync();
        vm.AddFiles(new[] { talk });
        await CheckedAsync(vm);
        Assert.False(vm.CanStart);

        vm.UploadAnyway(talk);

        Assert.False(vm.StagedFile(talk)!.IsAlreadyUploaded);
        Assert.True(vm.CanStart);
        Assert.Equal(1, vm.Start());
        var spec = _services.Single().Specs[^1];
        Assert.Equal(talk, spec.FilePath);
        Assert.Null(spec.ReuploadVideoId);
    }

    [Fact]
    public async Task An_unfinished_earlier_upload_goes_on_in_its_video()
    {
        var (vm, talk) = await UploadedOnceAsync();
        _resumes.Kind = "grant";
        vm.AddFiles(new[] { talk });
        await CheckedAsync(vm);

        Assert.Equal(FileCheckState.Unfinished, vm.StagedFile(talk)!.Check!.State);
        Assert.False(vm.StagedFile(talk)!.IsAlreadyUploaded);
        vm.Start();
        Assert.Equal("v1", _services.Single().Specs[^1].ReuploadVideoId);
        Assert.Equal(Path.GetFileName(talk), _services.Single().Specs[^1].ReuploadFileName);
    }

    [Fact]
    public async Task A_video_gone_from_the_server_makes_its_file_new()
    {
        var (vm, talk) = await UploadedOnceAsync();
        _resumes.Kind = "gone";
        vm.AddFiles(new[] { talk });
        await CheckedAsync(vm);

        Assert.Equal(FileCheckState.New, vm.StagedFile(talk)!.Check!.State);
        Assert.Equal(1, vm.ToUploadCount);
    }

    [Fact]
    public async Task A_removed_upload_is_not_recorded()
    {
        var talk = Write("talk.mp4", "talk");
        var vm = await CreateAsync();
        vm.AddFiles(new[] { talk });
        await CheckedAsync(vm);
        vm.Start();
        vm.Remove("up1");
        vm.AddFiles(new[] { talk });
        await CheckedAsync(vm);
        Assert.Equal(FileCheckState.New, vm.StagedFile(talk)!.Check!.State);
    }

#if DEMO_HOOKS
    /// <summary>The CI scenes upload-sidecars and upload-already show what they are of, in both languages.</summary>
    [Theory]
    [InlineData("en", "Quran tafsir")]
    [InlineData("ar", "تفسير القرآن")]
    public async Task The_demo_scenes_show_what_they_are_of(string language, string playlist)
    {
        _t.Responses["get_PlaylistsList"] = _ => FakeTransport.Json(new { data = new[] { new { id = "demo-p1", title = playlist, isPublic = true } } });
        var vm = await CreateAsync();
        vm.TemplatesApi = new AlUmmahNow.Studio.Demo.DemoStudioChannelSettings(language);
        await vm.LoadPlaylistsAsync();
        await vm.LoadTemplatesAsync();

        await AlUmmahNow.Studio.Demo.UploadScenes.RunAsync(vm, AlUmmahNow.Studio.Demo.UploadScenes.Sidecars, language);
        Assert.True(AlUmmahNow.Studio.Demo.UploadScenes.Ok(vm, AlUmmahNow.Studio.Demo.UploadScenes.Sidecars));
        Assert.Contains(vm.Staged, p => p.PlaylistIds.Contains("demo-p1"));
        Assert.Contains(vm.Staged, p => p.Title.Length == 0 && p.PrimaryTitle == "قيام الليل وفضله");

        _resumes.Kind = "completed";
        await AlUmmahNow.Studio.Demo.UploadScenes.RunAsync(vm, AlUmmahNow.Studio.Demo.UploadScenes.Already, language);
        Assert.True(AlUmmahNow.Studio.Demo.UploadScenes.Ok(vm, AlUmmahNow.Studio.Demo.UploadScenes.Already));
        Assert.Equal(new[] { "c1/" + AlUmmahNow.Studio.Demo.UploadScenes.UploadedVideoId }, _resumes.Asked);
    }
#endif

    public class Edit : DispatchProxy
    {
        public readonly List<(string Channel, string Video, string Language, string Name)> Subtitles = new();
        public readonly List<(string Video, string Source, IReadOnlyList<VideoChapter> Chapters)> Chapters = new();
        public double Duration = 60;
        public int? RefuseSubtitles;
        public readonly List<(string Video, string Source, IReadOnlyList<string> Languages)> Translations = new();
        public readonly List<string?> TranslationSources = new();
        public StudioApiException? RefuseTranslation;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            switch (targetMethod?.Name)
            {
                case nameof(IVideoEditApi.UploadSubtitleAsync):
                    if (RefuseSubtitles is int status) return Task.FromException<SubtitleTrackInfo?>(new StudioApiException("refused", status));
                    lock (Subtitles) Subtitles.Add(((string)args![0]!, (string)args[1]!, (string)args[2]!, (string)args[4]!));
                    return Task.FromResult<SubtitleTrackInfo?>(null);
                case nameof(IVideoEditApi.VideoForEditAsync):
                    return Task.FromResult(new VideoEditData { Id = (string)args![1]!, DurationSeconds = Duration });
                case nameof(IVideoEditApi.SaveChaptersAsync):
                    lock (Chapters) Chapters.Add(((string)args![1]!, (string)args[3]!, (IReadOnlyList<VideoChapter>)args[2]!));
                    return Task.CompletedTask;
                case nameof(IVideoEditApi.TranslateCaptionsAsync):
                    if (RefuseTranslation is { } refused) return Task.FromException<IReadOnlyList<CaptionJob>>(refused);
                    lock (Translations) Translations.Add(((string)args![1]!, (string)args[2]!, ((IReadOnlyList<string>)args[4]!).ToList()));
                    lock (Translations) TranslationSources.Add((string?)args[3]);
                    return Task.FromResult<IReadOnlyList<CaptionJob>>(Array.Empty<CaptionJob>());
                default:
                    throw new NotSupportedException(targetMethod?.Name);
            }
        }
    }

    internal sealed class Resumes : IImportUploadApi
    {
        public string Kind = "completed";
        public TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<ImportResume>? Waits;
        public readonly List<string> Asked = new();

        public Task<ImportResume> ResumeAsync(string channelId, string videoId, CancellationToken cancellationToken = default)
        {
            Started.TrySetResult();
            lock (Asked) Asked.Add(channelId + "/" + videoId);
            return Waits ?? Task.FromResult(new ImportResume { Kind = Kind });
        }

        public Task<ImportInitiated> InitiateAsync(string channelId, string importId, string itemId, string title, long size, string mimeType, ImportFingerprint fingerprint, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<string> CreateAsync(long size, IReadOnlyDictionary<string, string> metadata, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<long> OffsetAsync(string upload, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<long> PatchAsync(string upload, long offset, byte[] chunk, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task CompleteAsync(string channelId, string videoId, long size, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task ReportFailedAsync(string channelId, string videoId, string reason, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    internal sealed class Uploads : IUploadService, IUploadParallelism
    {
        public readonly List<UploadSpec> Specs = new();
        public int? MaxParallel;
        public readonly Dictionary<string, UploadSnapshot> Items = new();

        public Uploads(string account) => AccountId = account;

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

        public void Finish(string id, string videoId) => SetPhase(id, UploadPhase.Done, videoId);

        public void SetPhase(string id, UploadPhase phase, string? videoId)
        {
            var i = Items[id];
            Items[id] = new UploadSnapshot(id, i.FilePath, i.Title, phase, 100, 100, videoId, null);
            Changed?.Invoke(this, id);
        }

        public void SetMaxParallel(int uploads) => MaxParallel = uploads;

        public void Pause(string id) { }
        public void Resume(string id) { }
        public void Retry(string id) { }
        public Task CancelAsync(string id) => Task.CompletedTask;
        public void GoOn()
        {
        }

        public Task<bool> ChooseFileAsync(string id, string filePath) => Task.FromResult(true);
        public void Remove(string id) => Items.Remove(id);
        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Dispose() { }
    }
}
