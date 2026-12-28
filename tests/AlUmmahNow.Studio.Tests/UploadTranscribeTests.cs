using System.Reflection;
using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Services;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Shell;
using AlUmmahNow.Studio.Upload;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

/// <summary>
/// The Tools importer's transcription step on the Upload page: each uploaded video is transcribed on this computer and
/// sent as the language's caption draft, then translated by the server into the other site language when chosen. Also
/// Settings → Upload speed. No real model runs and nothing reaches a paid service: the transcriber and APIs are fakes.
/// </summary>
public sealed class UploadTranscribeTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory().FullName;
    private readonly FakeAccounts _accounts = new();
    private readonly FakeTransport _t = new();
    private readonly List<UploadSidecarsTests.Uploads> _services = new();
    private readonly UploadSidecarsTests.Edit _edit = (UploadSidecarsTests.Edit)(object)DispatchProxy.Create<IVideoEditApi, UploadSidecarsTests.Edit>();
    private readonly Captions _captions = (Captions)(object)DispatchProxy.Create<ICaptionsApi, Captions>();
    private readonly Whisper _whisper = new();

    public UploadTranscribeTests()
    {
        _t.Responses["get_ChannelAccessList"] = _ => FakeTransport.Json(new { data = new[] { new { id = "c1", userId = "u1", name = "C", isMain = true, role = "owner", capabilities = Array.Empty<string>() } } });
        _accounts.Saved.Add(new StudioAccount("u1", null, "A", null, null, false));
        _accounts.ActiveId = "u1";
    }

    public void Dispose() => TempFolder.Delete(_dir);

    private async Task<UploadsViewModel> CreateAsync(IOnDeviceTranscriber? transcriber = null, UploadSpeeds? speeds = null)
    {
        var api = new StudioApiClient(_t);
        var shell = new StudioShellViewModel(_accounts, api);
        await shell.InitializeAsync();
        return new UploadsViewModel(shell, api, a =>
        {
            var s = new UploadSidecarsTests.Uploads(a);
            _services.Add(s);
            return s;
        }, Path.Combine(_dir, "state"), () => new DateTimeOffset(2026, 12, 9, 9, 0, 0, TimeSpan.Zero))
        {
            Thumbnails = (IVideoEditApi)(object)_edit,
            UploadCheck = new UploadSidecarsTests.Resumes(),
            Transcriber = transcriber ?? _whisper,
            CaptionsApi = (ICaptionsApi)(object)_captions,
            Speeds = speeds ?? UploadSpeeds.Default,
            Delay = (_, _) => Task.CompletedTask,
        };
    }

    private string Write(string name, string text)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, text);
        return path;
    }

    /// <summary>Uploads <paramref name="files"/> and finishes the first as video v1.</summary>
    private async Task UploadedAsync(UploadsViewModel vm, params string[] files)
    {
        vm.AddFiles(files);
        for (var i = 0; i < 500 && (vm.IsChecking || vm.Staged.Any(p => p.Check == null)); i++)
        {
            await Task.Delay(10);
            vm.Tick();
        }

        Assert.Equal(files.Length, vm.Start());
        _services.Single().Finish("up1", "v1");
    }

    /// <summary>Ticks until up1's finish step is done (or still waits after a while: then it stays for the test to see).</summary>
    private static async Task SettledAsync(UploadsViewModel vm, int ticks = 300)
    {
        for (var i = 0; i < ticks && vm.FinishStepFor("up1") != null; i++)
        {
            vm.Tick();
            await vm.WhenDetailsSentAsync();
            await vm.WhenTranscribedAsync();
            await Task.Delay(10);
        }

        vm.Tick();
    }

    [Fact]
    public async Task The_option_shows_only_with_a_transcriber_and_picks_a_downloaded_model()
    {
        var vm = await CreateAsync();
        Assert.True(vm.TranscribeAvailable);
        Assert.Equal(new[] { "base", "large-v3-turbo" }, vm.TranscribeModels().Select(m => m.Id));
        Assert.Null(vm.TranscribeModel);

        vm.TranscribeOnDevice = true;

        Assert.Equal("base", vm.TranscribeModel);

        var none = await CreateAsync(new Whisper { Available = false });
        Assert.False(none.TranscribeAvailable);
        Assert.Empty(none.TranscribeModels());
    }

    [Fact]
    public async Task An_uploaded_video_is_transcribed_and_sent_as_its_caption_draft()
    {
        var talk = Write("talk.mp4", "talk");
        var vm = await CreateAsync();
        vm.TranscribeOnDevice = true;
        vm.TranscribeLanguage = "en";
        await UploadedAsync(vm, talk);
        var version = vm.TranscribeVersion;

        await SettledAsync(vm);

        Assert.Equal(new (string, string, string?)[] { ("base", talk, "en") }, _whisper.Transcribed);
        var (video, language, transcript) = Assert.Single(_captions.Transcripts);
        Assert.Equal(("v1", "en", "base"), (video, language, transcript.Model));
        Assert.Equal(_whisper.Segments, transcript.Segments);
        Assert.NotEqual(Guid.Empty, transcript.RequestId);
        Assert.Equal(TranscribeStage.Sent, vm.TranscribeStatusOf("up1")!.Stage);
        Assert.True(vm.TranscribeVersion > version);
        Assert.Null(vm.FinishStepFor("up1"));
        // No translation unless chosen
        Assert.Empty(_edit.Translations);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Removing_a_finished_row_discards_its_transcription_status(bool clear)
    {
        var vm = await CreateAsync();
        vm.TranscribeOnDevice = true;
        await UploadedAsync(vm, Write("talk.mp4", "talk"));
        await SettledAsync(vm);
        Assert.Equal(TranscribeStage.Sent, vm.TranscribeStatusOf("up1")?.Stage);
        if (clear) vm.ClearFinished();
        else vm.Remove("up1");
        Assert.Null(vm.TranscribeStatusOf("up1"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Removing_a_row_during_submission_discards_progress_and_cached_segments(bool rateLimited)
    {
        var vm = await CreateAsync();
        vm.TranscribeOnDevice = true;
        var response = new TaskCompletionSource<TranscriptReceipt>(TaskCreationOptions.RunContinuationsAsynchronously);
        _captions.Response = response.Task;
        await UploadedAsync(vm, Write("talk.mp4", "talk"));
        vm.Tick();
        await _captions.Submitting.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var worker = vm.WhenTranscribedAsync();
        Assert.True(vm.HasCachedTranscript("up1"));

        vm.Remove("up1");
        Assert.Null(vm.TranscribeStatusOf("up1"));
        Assert.False(vm.HasCachedTranscript("up1"));
        if (rateLimited) response.SetException(new RateLimitedException(TimeSpan.FromSeconds(1)));
        else response.SetResult(new TranscriptReceipt { Segments = 1, VersionId = "cv_1", Number = 1 });
        await worker.WaitAsync(TimeSpan.FromSeconds(5));
        await vm.WhenDetailsSentAsync();
        vm.Tick();

        Assert.Null(vm.TranscribeStatusOf("up1"));
        Assert.Null(vm.FinishStepFor("up1"));
        Assert.False(vm.HasCachedTranscript("up1"));
        Assert.Empty(vm.Items);
    }

    [Fact]
    public async Task A_model_not_on_this_computer_is_downloaded_first()
    {
        var talk = Write("talk.mp4", "talk");
        var vm = await CreateAsync();
        vm.TranscribeOnDevice = true;
        vm.TranscribeModel = "large-v3-turbo";
        await UploadedAsync(vm, talk);

        await SettledAsync(vm);

        Assert.Equal(new[] { "large-v3-turbo" }, _whisper.Downloaded);
        Assert.Equal("large-v3-turbo", Assert.Single(_whisper.Transcribed).Model);
    }

    [Fact]
    public async Task A_file_with_its_own_captions_keeps_them_and_is_translated_from_them()
    {
        var talk = Write("talk.mp4", "talk");
        Write("talk.ar.srt", CaptionLanguageTests.ArabicSrt);
        var vm = await CreateAsync();
        vm.TranscribeOnDevice = true;
        vm.TranslateCaptions = true;
        await UploadedAsync(vm, talk);

        await SettledAsync(vm);

        Assert.Empty(_whisper.Transcribed);
        Assert.Single(_edit.Subtitles);
        var (video, source, languages) = Assert.Single(_edit.Translations);
        Assert.Equal(("v1", "ar"), (video, source));
        Assert.Equal(new[] { "en" }, languages);
        Assert.Null(vm.FinishStepFor("up1"));
    }

    [Fact]
    public async Task Captions_in_both_languages_need_no_translation()
    {
        var talk = Write("talk.mp4", "talk");
        Write("talk.ar.srt", CaptionLanguageTests.ArabicSrt);
        Write("talk.en.vtt", CaptionLanguageTests.EnglishVtt);
        var vm = await CreateAsync();
        vm.TranslateCaptions = true;
        await UploadedAsync(vm, talk);

        await SettledAsync(vm);

        Assert.Equal(2, _edit.Subtitles.Count);
        Assert.Empty(_edit.Translations);
    }

    [Fact]
    public async Task The_transcript_is_translated_into_the_other_site_language()
    {
        var talk = Write("talk.mp4", "talk");
        var vm = await CreateAsync();
        vm.TranscribeOnDevice = true;
        vm.TranscribeLanguage = "ar";
        vm.TranslateCaptions = true;
        _captions.VersionId = "cv_01KA3";
        await UploadedAsync(vm, talk);

        await SettledAsync(vm);

        Assert.Equal("ar", Assert.Single(_captions.Transcripts).Language);
        // From that very version, whatever is published meanwhile
        Assert.Equal("cv_01KA3", Assert.Single(_edit.TranslationSources));
        var (_, source, languages) = Assert.Single(_edit.Translations);
        Assert.Equal("ar", source);
        Assert.Equal(new[] { "en" }, languages);
    }

    [Fact]
    public async Task On_a_server_without_versions_a_draft_already_there_is_kept_and_still_translated()
    {
        var talk = Write("talk.mp4", "talk");
        var vm = await CreateAsync();
        vm.TranscribeOnDevice = true;
        vm.TranslateCaptions = true;
        _captions.Refuse = StudioApiException.FromServer("exists", 409, "draft_exists");
        await UploadedAsync(vm, talk);

        await SettledAsync(vm);

        Assert.Equal(TranscribeStage.Kept, vm.TranscribeStatusOf("up1")!.Stage);
        Assert.Single(_edit.Translations);
        Assert.Null(vm.ErrorKey);
        Assert.Null(vm.FinishStepFor("up1"));
    }

    [Fact]
    public async Task No_speech_sends_nothing_and_translates_nothing()
    {
        var talk = Write("talk.mp4", "talk");
        var vm = await CreateAsync();
        vm.TranscribeOnDevice = true;
        vm.TranslateCaptions = true;
        _whisper.Segments = Array.Empty<TranscriptSegment>();
        await UploadedAsync(vm, talk);

        await SettledAsync(vm);

        Assert.Equal(TranscribeStage.NoSpeech, vm.TranscribeStatusOf("up1")!.Stage);
        Assert.Empty(_captions.Transcripts);
        Assert.Empty(_edit.Translations);
        Assert.Null(vm.ErrorKey);
        Assert.Null(vm.FinishStepFor("up1"));
    }

    [Fact]
    public async Task A_failed_transcription_is_said_and_the_upload_stays_done()
    {
        var talk = Write("talk.mp4", "talk");
        var vm = await CreateAsync();
        vm.TranscribeOnDevice = true;
        _whisper.Fail = new InvalidOperationException("whisper failed");
        await UploadedAsync(vm, talk);

        await SettledAsync(vm);

        Assert.Equal(TranscribeStage.Failed, vm.TranscribeStatusOf("up1")!.Stage);
        Assert.Equal("studio.upload.transcribe.failed", vm.ErrorKey);
        Assert.Empty(_captions.Transcripts);
        Assert.Null(vm.FinishStepFor("up1"));
        Assert.Equal(UploadPhase.Done, _services.Single().Items["up1"].Phase);
    }

    [Theory]
    [InlineData(503)]
    [InlineData(429)]
    [InlineData(null)]
    public async Task A_transcript_the_server_cannot_take_yet_is_kept_and_not_made_again(int? status)
    {
        var talk = Write("talk.mp4", "talk");
        var vm = await CreateAsync();
        vm.TranscribeOnDevice = true;
        var poll = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.FinishPause = (_, ct) => poll.Task.WaitAsync(ct);
        _captions.Refuse = status switch
        {
            null => StudioApiException.Network("offline", new HttpRequestException()),
            429 => new RateLimitedException(TimeSpan.FromSeconds(1)),
            _ => new StudioApiException("busy", status)
        };
        await UploadedAsync(vm, talk);

        await SettledAsync(vm, ticks: 20);

        // Still waiting: the step stays, to be tried again at its next poll
        Assert.Equal(TranscribeStage.Waiting, vm.TranscribeStatusOf("up1")!.Stage);
        Assert.Equal("base", vm.FinishStepFor("up1")?.TranscribeModel);
        Assert.Null(vm.ErrorKey);
        _captions.Refuse = null;
        poll.SetResult();
        await SettledAsync(vm);
        Assert.Equal(TranscribeStage.Sent, vm.TranscribeStatusOf("up1")?.Stage);
        Assert.Equal(_whisper.Segments, Assert.Single(_captions.Transcripts).Transcript.Segments);
        Assert.Single(_whisper.Transcribed);
    }

    [Fact]
    public async Task Out_of_caption_minutes_is_said_and_the_video_stays()
    {
        var talk = Write("talk.mp4", "talk");
        Write("talk.ar.srt", CaptionLanguageTests.ArabicSrt);
        var vm = await CreateAsync();
        vm.TranslateCaptions = true;
        _edit.RefuseTranslation = StudioApiException.FromServer("no minutes", 402, "upgrade_required");
        await UploadedAsync(vm, talk);

        await SettledAsync(vm);

        Assert.Equal("studio.upload.translate.noMinutes", vm.ErrorKey);
        Assert.Single(_edit.Subtitles);
        Assert.Null(vm.FinishStepFor("up1"));
    }

    [Theory]
    [InlineData("language_not_offered", "studio.upload.translate.notOffered")]
    [InlineData("language_cap", "studio.upload.translate.notOffered")]
    [InlineData("bad_language", "studio.upload.translate.failed")]
    public async Task A_refused_translation_is_said(string code, string key)
    {
        var talk = Write("talk.mp4", "talk");
        Write("talk.ar.srt", CaptionLanguageTests.ArabicSrt);
        var vm = await CreateAsync();
        vm.TranslateCaptions = true;
        _edit.RefuseTranslation = StudioApiException.FromServer("refused", 422, code);
        await UploadedAsync(vm, talk);

        await SettledAsync(vm);

        Assert.Equal(key, vm.ErrorKey);
        Assert.Null(vm.FinishStepFor("up1"));
    }

    /// <summary>A version is no source until it has its text: the server says it isn't there (404), or that there is none (409).</summary>
    [Theory]
    [InlineData(409, "source_missing")]
    [InlineData(404, "version_not_found")]
    public async Task A_translation_waits_while_its_source_is_being_made(int status, string code)
    {
        var talk = Write("talk.mp4", "talk");
        Write("talk.ar.srt", CaptionLanguageTests.ArabicSrt);
        var vm = await CreateAsync();
        vm.TranslateCaptions = true;
        _edit.RefuseTranslation = StudioApiException.FromServer("not yet", status, code);
        await UploadedAsync(vm, talk);

        await SettledAsync(vm, ticks: 20);

        var step = vm.FinishStepFor("up1");
        Assert.NotNull(step);
        Assert.Equal(new DateTimeOffset(2026, 12, 9, 9, 0, 0, TimeSpan.Zero), step!.TranslateSince);
        Assert.Equal(new[] { "en" }, step.TranslateTo);
        Assert.NotNull(step.NotBefore);
        Assert.Null(vm.ErrorKey);
    }

    [Fact]
    public async Task Without_a_transcriber_at_the_next_start_the_upload_is_done_without_it()
    {
        var talk = Write("talk.mp4", "talk");
        var whisper = new Whisper();
        var vm = await CreateAsync(whisper);
        vm.TranscribeOnDevice = true;
        // This start of the app has no whisper (another build): the step can't run here
        whisper.Available = false;
        await UploadedAsync(vm, talk);

        await SettledAsync(vm);

        Assert.Empty(whisper.Transcribed);
        Assert.Null(vm.FinishStepFor("up1"));
        Assert.Null(vm.ErrorKey);
    }

    [Fact]
    public void Stage_labels_name_each_stage()
    {
        Assert.Equal("studio.upload.transcribe.stage.nospeech", new TranscribeStatus(TranscribeStage.NoSpeech, 1).LabelKey);
        Assert.Equal("studio.upload.transcribe.stage.transcribing", new TranscribeStatus(TranscribeStage.Transcribing, 0.426).LabelKey);
        Assert.Equal(43, new TranscribeStatus(TranscribeStage.Transcribing, 0.426).Percent);
        Assert.Equal(100, new TranscribeStatus(TranscribeStage.Sent, 7).Percent);
    }

    [Theory]
    [InlineData("en")]
    [InlineData("ar")]
    public void Every_stage_has_its_words(string language)
    {
        var keys = new Localizer().Bundle(language).Select(p => p.Key).ToHashSet();
        foreach (var stage in Enum.GetValues<TranscribeStage>()) Assert.Contains(new TranscribeStatus(stage, 0).LabelKey, keys);
        Assert.Contains(new PreEncodeStatus(AlUmmahNow.Studio.Encode.LocalRenditionStage.Probing, 0, null) { Waiting = true }.LabelKey, keys);
    }

    [Fact]
    public async Task The_upload_speed_reaches_the_upload_engine()
    {
        var talk = Write("talk.mp4", "talk");
        var vm = await CreateAsync(speeds: new UploadSpeeds(2, 1, 5));
        await UploadedAsync(vm, talk);
        var service = _services.Single();
        Assert.Equal(5, service.MaxParallel);

        vm.Speeds = new UploadSpeeds(9, 0, 1);

        Assert.Equal(1, service.MaxParallel);
        // Brought within the caps
        Assert.Equal(new UploadSpeeds(UploadSpeeds.MaxHash, 1, 1), vm.Speeds);
        Assert.Equal(UploadSpeeds.MaxHash, vm.HashParallel);
    }

    /// <summary>On-device whisper, faked: no model runs.</summary>
    private sealed class Whisper : IOnDeviceTranscriber
    {
        private readonly HashSet<string> _installed = new() { "base" };
        public readonly List<string> Downloaded = new();
        public readonly List<(string Model, string Path, string? Language)> Transcribed = new();
        public IReadOnlyList<TranscriptSegment> Segments = new[] { new TranscriptSegment(0, 1500, "Hello"), new TranscriptSegment(1500, 3000, "everyone") };
        public Exception? Fail;
        public bool Available = true;

        public bool IsAvailable => Available;

        public IReadOnlyList<TranscriptionModel> Models() => new[]
        {
            new TranscriptionModel("large-v3-turbo", _installed.Contains("large-v3-turbo"), 2),
            new TranscriptionModel("base", _installed.Contains("base"), 1),
        };

        public Task DownloadAsync(string model, IProgress<double> progress, CancellationToken cancellationToken)
        {
            progress.Report(1);
            lock (Downloaded) Downloaded.Add(model);
            _installed.Add(model);
            return Task.CompletedTask;
        }

        public void DeleteModel(string id) => _installed.Remove(id);

        public Task<IReadOnlyList<TranscriptSegment>> TranscribeAsync(string model, string mediaPath, string? language, IProgress<double> progress, CancellationToken cancellationToken)
        {
            lock (Transcribed) Transcribed.Add((model, mediaPath, language));
            if (Fail != null) return Task.FromException<IReadOnlyList<TranscriptSegment>>(Fail);
            progress.Report(0.5);
            return Task.FromResult(Segments);
        }
    }

    public class Captions : DispatchProxy
    {
        public readonly List<(string Video, string Language, OnDeviceTranscript Transcript)> Transcripts = new();
        public Exception? Refuse;
        public TaskCompletionSource Submitting = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<TranscriptReceipt>? Response;
        public string? VersionId;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name != nameof(ICaptionsApi.SubmitTranscriptAsync)) throw new NotSupportedException(targetMethod?.Name);
            Submitting.TrySetResult();
            if (Response != null) return Response;
            if (Refuse != null) return Task.FromException<TranscriptReceipt>(Refuse);
            lock (Transcripts) Transcripts.Add(((string)args![0]!, (string)args[1]!, (OnDeviceTranscript)args[2]!));
            return Task.FromResult(new TranscriptReceipt { Segments = 1, VersionId = VersionId });
        }
    }
}

public sealed class UploadSpeedsTests
{
    [Fact]
    public void Nothing_saved_is_todays_speed()
    {
        Assert.Equal(new UploadSpeeds(2, 4, 3), UploadSpeeds.From(null));
        Assert.Equal(UploadSpeeds.Default, UploadSpeeds.From(new UploadSpeedSettings()));
        Assert.Null(UploadSpeeds.Default.ToSettings());
    }

    [Fact]
    public void Saved_values_are_kept_within_the_tools_caps()
    {
        Assert.Equal(new UploadSpeeds(8, 1, 5), UploadSpeeds.From(new UploadSpeedSettings { Hash = 40, Encode = -2, Upload = 6 }));
        Assert.Equal(new UploadSpeeds(1, 4, 1), new UploadSpeeds(0, 9, 0).Clamped());
    }

    [Fact]
    public void Only_changed_values_are_saved()
    {
        var saved = new UploadSpeeds(UploadSpeeds.DefaultHash, 1, 5).ToSettings();

        Assert.NotNull(saved);
        Assert.Null(saved!.Hash);
        Assert.Equal(1, saved.Encode);
        Assert.Equal(5, saved.Upload);
        Assert.Equal(new UploadSpeeds(2, 1, 5), UploadSpeeds.From(saved));
    }

    [Fact]
    public void The_choice_survives_a_restart()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var store = new SettingsStore(Path.Combine(dir, "settings.json"));
            var settings = store.Load();
            settings.UploadSpeeds = new UploadSpeeds(4, 2, 1).ToSettings();
            store.Save(settings);

            Assert.Equal(new UploadSpeeds(4, 2, 1), UploadSpeeds.From(new SettingsStore(Path.Combine(dir, "settings.json")).Load().UploadSpeeds));
        }
        finally
        {
            TempFolder.Delete(dir);
        }
    }
}
