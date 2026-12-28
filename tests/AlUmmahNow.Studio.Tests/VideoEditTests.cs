using System.Text;
using System.Text.Json;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Demo;
using AlUmmahNow.Studio.Shell;
using AlUmmahNow.Studio.Videos;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

/// <summary>Web Studio's video editor: tags, chapters, change detection, the save body and each section.</summary>
public sealed class VideoEditTests : IDisposable
{
    private const string Video = """
        {"success":true,"result":{"video":{"id":"v1","channelId":"c1","title":"Old","titleLocalized":{"en":"Old","ar":"قديم"},
         "descriptionLocalized":{"en":"About","ar":"عن"},"thumbnailUrl":"https://t/1.jpg","isPublic":true,"commentSettings":"held",
         "allowDownloads":true,"format":"short","tags":["a","b"],"category":"fiqh","duration":300}}}
        """;

    private const string HeldVideo = """
        {"success":true,"result":{"video":{"id":"v1","title":"Live","titleLocalized":{"en":"Live"},"isPublic":false,"premiereHold":{"streamId":"s1"},"duration":60}}}
        """;

    private readonly FakeHttpServer _server = new();
    private readonly StudioHttpClient _http;
    private readonly StudioServicesClient _api;
    private readonly List<ConfirmRequest> _asked = new();
    private bool _answer = true;
    private DateTimeOffset _now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    public VideoEditTests()
    {
        _http = new StudioHttpClient(new Uri(_server.BaseUri, "v1"), _ => Task.FromResult("tok"), "AlUmmahNowStudio/test", "en");
        _api = new StudioServicesClient(_http);
    }

    public void Dispose()
    {
        _http.Dispose();
        _server.Dispose();
    }

    private VideoEditContext Context(Func<string, bool>? featureOn = null) =>
        new(new VideoEditServices(_api, _api, _api), "c1", "v1", _ => true, featureOn ?? (_ => true), () => "en", null, () => _now,
            (_, ct) => Task.Delay(Timeout.Infinite, ct))
        {
            Confirm = r =>
            {
                _asked.Add(r);
                return Task.FromResult(_answer);
            },
        };

    private async Task<VideoEditViewModel> EditorAsync(string video = Video, Func<string, bool>? featureOn = null)
    {
        _server.On("GET /v1/api/videos/v1", 200, video);
        var vm = new VideoEditViewModel(Context(featureOn), new StudioApiClient(new DemoTransport(language: "en")), new StudioVideo { Id = "v1", Title = "Old" });
        vm.Confirm = r =>
        {
            _asked.Add(r);
            return Task.FromResult(_answer);
        };
        await vm.LoadAsync();
        return vm;
    }

    // ---- Tags and metadata -------------------------------------------------------------------------------------------

    [Fact]
    public void ChoicesAndPlaceholders()
    {
        Assert.Equal("auto", EditMetadata.FormatChoice(null));
        Assert.Equal("short", EditMetadata.FormatChoice("short"));
        Assert.Equal("on", EditMetadata.CommentChoice("weird"));
        Assert.Equal("held", EditMetadata.CommentChoice("held"));
        Assert.Equal("", EditMetadata.ParseCategory("Not A Slug"));
        Assert.Equal("fiqh", EditMetadata.ParseCategory("fiqh"));
        Assert.True(EditMetadata.IsPlaceholderTitle("untitled"));
        Assert.True(EditMetadata.IsPlaceholderTitle("VID_20240101_101010"));
        Assert.True(EditMetadata.IsPlaceholderTitle("dQw4w9WgXcQ"));
        Assert.False(EditMetadata.IsPlaceholderTitle("Friday khutbah"));
        Assert.True(EditMetadata.HasOnlyPlaceholderTitles("untitled", new[] { "", null }));
        Assert.False(EditMetadata.HasOnlyPlaceholderTitles("untitled", new[] { "عنوان" }));
        Assert.Equal("""["untitled",[["ar","x"],["en","y"]]]""", EditMetadata.PlaceholderSnapshot("untitled", new Dictionary<string, string> { ["en"] = "y", ["ar"] = "x" }));
    }

    // ---- Chapters text -----------------------------------------------------------------------------------------------

    [Fact]
    public void ChapterTimestampsAndClock()
    {
        Assert.Equal(75, ChapterText.ParseTimestamp("1:15"));
        Assert.Equal(3725, ChapterText.ParseTimestamp("1:02:05"));
        Assert.Equal(75, ChapterText.ParseTimestamp("١:١٥"));
        Assert.Equal(15, ChapterText.ParseTimestamp(":15"));
        Assert.Null(ChapterText.ParseTimestamp("1:2:3:4"));
        Assert.Null(ChapterText.ParseTimestamp("a:10"));
        Assert.Equal("0:05", ChapterText.Clock(5));
        Assert.Equal("1:02:05", ChapterText.Clock(3725));
    }

    [Fact]
    public void ParsesAChaptersFile()
    {
        var (chapters, errors) = ChapterText.Parse("0:30 Second\n\n00:00 First\n١:٠٠ Third ٣\n", 120);
        Assert.Empty(errors);
        Assert.Equal(new[] { "First", "Second", "Third ٣" }, chapters.Select(c => c.Title));
        Assert.Equal(new[] { 30, 60, 120 }, chapters.Select(c => c.EndTime));
    }

    [Fact]
    public void ChapterFileProblems()
    {
        var (_, errors) = ChapterText.Parse("0:05 A\nnot a line\n0:10 B\n9:00 Late", 120);
        Assert.Contains(errors, e => e.Line == 2 && e.Problem == ChapterProblem.Format);
        Assert.Contains(errors, e => e.Line == 4 && e.Problem == ChapterProblem.PastEnd && e.Detail == "9:00");
        Assert.Contains(errors, e => e.Line == 0 && e.Problem == ChapterProblem.FirstNotZero);
        Assert.Contains(errors, e => e.Problem == ChapterProblem.TooShort && e.Detail == "A");
        var l = new Localizer("en");
        Assert.Equal(l.Format("studio.edit.chapters.errorLine", 4, l.Format("studio.edit.chapters.pastEnd", "9:00")),
            ChaptersViewModel.ErrorText(errors.First(e => e.Problem == ChapterProblem.PastEnd)).Show(l));
    }

    // ---- The editor --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task LoadsWithNoChangesAndNoticesEachEdit()
    {
        using var vm = await EditorAsync();
        Assert.Null(vm.LoadErrorKey);
        Assert.Equal("قديم", vm.TitleAr);
        Assert.Equal("held", vm.CommentSettings);
        Assert.Equal("short", vm.Format);
        Assert.False(vm.HasChanges);
        Assert.False(vm.CanSave);

        vm.TagField.Type("c");
        Assert.True(vm.HasChanges);
        vm.TagField.Type("");
        Assert.False(vm.HasChanges);

        vm.Format = "auto";
        Assert.True(vm.HasChanges);
        vm.Format = "short";
        vm.CommentSettings = "off";
        Assert.True(vm.HasChanges);
        vm.CommentSettings = "held";
        vm.TitleEn = "Old ";
        Assert.True(vm.CanSave);
        vm.TitleEn = "Old";
        Assert.False(vm.HasChanges);
    }

    [Fact]
    public async Task TheSaveBodyFollowsTheWeb()
    {
        using var vm = await EditorAsync();
        var plain = vm.BuildUpdate();
        Assert.Equal("public", plain.Visibility);
        Assert.Null(plain.AllowDownloads);
        Assert.Null(plain.ThumbnailUrl);
        Assert.Equal("short", plain.Format);
        Assert.Equal("fiqh", plain.Category);

        vm.PickCategory("");
        vm.Format = "video";
        vm.Visibility = EditVisibility.Unlisted;
        var body = JsonDocument.Parse(vm.BuildUpdate().ToJson()).RootElement;
        Assert.Equal(JsonValueKind.Null, body.GetProperty("category").ValueKind);
        Assert.Equal("video", body.GetProperty("format").GetString());
        Assert.Equal("unlisted", body.GetProperty("visibility").GetString());
        Assert.False(body.TryGetProperty("allowDownloads", out _));

        // Downloads are sent only when the creator changed them
        vm.SetAllowDownloads(false);
        Assert.False(vm.BuildUpdate().AllowDownloads);
        vm.SetAllowDownloads(true);
        Assert.Null(vm.BuildUpdate().AllowDownloads);
    }

    [Fact]
    public async Task DownloadsAreNotSentWhenTheFeatureIsOff()
    {
        using var vm = await EditorAsync(featureOn: f => f != UserFeatures.OfflineDownloads);
        vm.SetAllowDownloads(false);
        Assert.Null(vm.BuildUpdate().AllowDownloads);
        Assert.False(vm.HasChanges);
    }

    [Fact]
    public async Task AVideoHeldForItsPremiereSendsNoVisibility()
    {
        using var vm = await EditorAsync(HeldVideo);
        Assert.True(vm.Held);
        vm.TitleEn = "Live soon";
        var update = vm.BuildUpdate();
        Assert.Null(update.Visibility);
        var body = JsonDocument.Parse(update.ToJson()).RootElement;
        Assert.False(body.TryGetProperty("isPublic", out _));
        Assert.False(body.TryGetProperty("visibility", out _));
    }

    [Fact]
    public async Task SaveSendsAndReportsBack()
    {
        using var vm = await EditorAsync();
        _server.On("PUT /v1/api/videos/v1", 200, """{"success":true,"result":{"video":{"id":"v1","title":"New"}}}""");
        VideoEditData? saved = null;
        vm.Saved += (_, d) => saved = d;
        vm.TitleEn = "New";
        Assert.True(await vm.SaveAsync());
        Assert.Equal("New", saved!.Title);
        Assert.False(vm.HasChanges);
        var body = JsonDocument.Parse(_server.Calls("PUT /v1/api/videos/v1").Single().Text).RootElement;
        Assert.Equal("New", body.GetProperty("titleLocalized").GetProperty("en").GetString());
        Assert.Equal("held", body.GetProperty("commentSettings").GetString());
    }

    [Fact]
    public async Task SaveNeedsATitleAndSaysWhyItFailed()
    {
        using var vm = await EditorAsync();
        vm.TitleEn = " ";
        vm.TitleAr = "";
        Assert.False(await vm.SaveAsync());
        Assert.Equal("studio.edit.required", vm.Feedback!.Text.Key);
        Assert.Empty(_server.Calls("PUT /v1/api/videos/v1"));

        vm.TitleEn = "x";
        _server.On("PUT /v1/api/videos/v1", 403, """{"success":false,"error":"terms_required"}""");
        Assert.False(await vm.SaveAsync());
        Assert.True(vm.TermsRequired);
        _server.On("PUT /v1/api/videos/v1", 409, """{"success":false,"code":"title_changed"}""");
        Assert.False(await vm.SaveAsync());
        Assert.Equal("studio.edit.suggestion.changed", vm.Feedback!.Text.Key);
        Assert.True(vm.HasChanges);
    }

    [Fact]
    public async Task ALongTitleIsSavedWholeAndOneOverTheCapIsRefused()
    {
        using var vm = await EditorAsync();
        vm.TitleEn = new string('x', VideoTitle.Max + 1);
        Assert.True(vm.TitleIsTooLong);
        Assert.False(vm.CanSave);
        Assert.False(await vm.SaveAsync());
        Assert.Equal(VideoTitleText.TooLong(new Localizer("ar")), vm.Feedback!.Text.Show(new Localizer("ar")));
        Assert.Empty(_server.Calls("PUT /v1/api/videos/v1"));

        vm.TitleEn = new string('x', 101);
        vm.TitleAr = VideoTitleTests.LongArabic;
        Assert.True(vm.CanSave);
        // The server's own refusal reads the same
        _server.On("PUT /v1/api/videos/v1", 400, """{"success":false,"code":"title_too_long"}""");
        Assert.False(await vm.SaveAsync());
        Assert.Equal(VideoTitleText.TooLongKey, vm.Feedback!.Text.Key);
        var sent = JsonDocument.Parse(_server.Calls("PUT /v1/api/videos/v1").Single().Text).RootElement.GetProperty("titleLocalized");
        Assert.Equal(new string('x', 101), sent.GetProperty("en").GetString());
        Assert.Equal(VideoTitleTests.LongArabic, sent.GetProperty("ar").GetString());
    }

    [Fact]
    public async Task BackAsksBeforeDiscarding()
    {
        using var vm = await EditorAsync();
        Assert.True(await vm.CanLeaveAsync());
        Assert.Empty(_asked);
        vm.DescriptionAr = "تغيير";
        _answer = false;
        Assert.False(await vm.CanLeaveAsync());
        var asked = Assert.Single(_asked);
        Assert.Equal("studio.edit.discard", asked.Title.Key);
        Assert.Equal("studio.edit.stay", asked.CancelKey);
        Assert.True(asked.Destructive);
        _answer = true;
        Assert.True(await vm.CanLeaveAsync());
    }

    [Fact]
    public async Task TagsAreSentOnlyWhenTheyChanged()
    {
        using var vm = await EditorAsync();
        Assert.Null(vm.BuildUpdate().Tags);
        vm.TagField.Type("  new   tag ");
        Assert.True(vm.HasChanges);
        Assert.True(vm.TagField.Commit());
        Assert.Equal(new[] { "a", "b", "new tag" }, vm.BuildUpdate().Tags);
        vm.TagField.Remove("b");
        Assert.Equal(new[] { "a", "new tag" }, vm.BuildUpdate().Tags);
    }

    [Fact]
    public async Task SaveTakesTheTagStillInTheBox()
    {
        using var vm = await EditorAsync();
        _server.On("PUT /v1/api/videos/v1", 200, Video);
        vm.TagField.Type("#صلاة_الفجر");
        Assert.True(await vm.SaveAsync());
        using var sent = System.Text.Json.JsonDocument.Parse(Assert.Single(_server.Calls("PUT /v1/api/videos/v1")).Text);
        Assert.Equal(new[] { "a", "b", "صلاة الفجر" }, sent.RootElement.GetProperty("tags").EnumerateArray().Select(t => t.GetString()));
    }

    [Fact]
    public async Task SaveShowsWhyATagCantBeAddedAndKeepsIt()
    {
        using var vm = await EditorAsync();
        var tooLong = new string('x', 60);
        vm.TagField.Type("fiqh, " + tooLong);
        Assert.False(await vm.SaveAsync());
        Assert.Equal("studio.tags.tooLong", vm.Feedback!.Text.Key);
        Assert.Equal(tooLong + ", ", vm.TagField.Text);
        Assert.Equal(new[] { "a", "b", "fiqh" }, vm.TagField.Tags);
        Assert.Empty(_server.Calls("PUT /v1/api/videos/v1"));
    }

    [Fact]
    public async Task AnAiCategoryIsPreselectedUntilAPersonChooses()
    {
        using var vm = await EditorAsync("""{"success":true,"result":{"video":{"id":"v1","title":"T","duration":60}}}""");
        vm.ApplySuggestion(new CategorySuggestion { Status = "done", Preselect = "islamic_history", Confidence = 0.8 });
        Assert.Equal("islamic_history", vm.Category);
        Assert.True(vm.CategoryAiApplied);
        Assert.Equal(80, vm.CategoryConfidence);
        vm.PickCategory("fiqh");
        vm.ApplySuggestion(new CategorySuggestion { Status = "done", Preselect = "dawah" });
        Assert.Equal("fiqh", vm.Category);

        using var unsure = await EditorAsync("""{"success":true,"result":{"video":{"id":"v1","title":"T","duration":60}}}""");
        unsure.ApplySuggestion(new CategorySuggestion
        {
            Status = "done",
            LowConfidence = true,
            Options = new[] { new CategoryScore("unknown_cat", 0.5), new CategoryScore("fiqh", 0.4), new CategoryScore("dawah", 0.3) },
        });
        Assert.Equal(new[] { "fiqh", "dawah" }, unsure.CategoryOptions.Select(o => o.Category));
    }

    [Fact]
    public async Task ALoadFailureSaysWhy()
    {
        _server.On("GET /v1/api/videos/v1", 403, """{"success":false,"error":"forbidden"}""");
        using var vm = new VideoEditViewModel(Context(), new StudioApiClient(new DemoTransport(language: "en")), new StudioVideo { Id = "v1" });
        await vm.LoadAsync();
        Assert.Equal("studio.videos.notAllowed", vm.LoadErrorKey);
        Assert.False(vm.IsLoading);
    }

    // ---- Schedule ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ScheduleChecksTheTimeThenPostsAndCancels()
    {
        var isPublic = false;
        var s = new VideoScheduleViewModel(Context(), () => isPublic) { TimeZone = "UTC" };
        Assert.True(s.CanPublishNow);
        Assert.False(s.CanCancel);
        await s.ScheduleAsync();
        Assert.Equal("studio.edit.schedule.selectDateAndTime", s.Note!.Text.Key);
        s.At = _now.AddMinutes(-1);
        await s.ScheduleAsync();
        Assert.Equal("studio.edit.schedule.mustBeInFuture", s.Note!.Text.Key);

        _server.On("POST /v1/api/videos/v1/schedule", 200, """{"success":true,"result":{"status":"scheduled"}}""");
        s.At = _now.AddDays(1);
        await s.ScheduleAsync();
        Assert.True(s.IsScheduled);
        Assert.Equal("studio.edit.schedule.success", s.Note!.Text.Key);
        Assert.True(s.CanCancel);

        _server.On("DELETE /v1/api/videos/v1/schedule", 200, """{"success":true}""");
        _answer = false;
        await s.CancelAsync();
        Assert.True(s.IsScheduled);
        _answer = true;
        await s.CancelAsync();
        Assert.False(s.IsScheduled);
        Assert.Null(s.At);

        isPublic = true;
        Assert.True(s.ShowPublicNote);
    }

    [Fact]
    public async Task PublishNowLocksTheSchedule()
    {
        _server.On("POST /v1/api/videos/v1/publish-now", 200, """{"success":true}""");
        var s = new VideoScheduleViewModel(Context(), () => false);
        await s.PublishNowAsync();
        Assert.True(s.Locked);
        Assert.False(s.CanPublishNow);
        Assert.Equal("studio.edit.schedule.published", s.Note!.Text.Key);
    }

    // ---- Captions ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task SubtitleUploadChecksTheFormFirst()
    {
        var s = new SubtitlesViewModel(Context());
        Assert.Equal("studio.edit.subtitles.completeAllFields", (await s.UploadAsync(null, false, "a.srt", new byte[1]))!.Key);
        Assert.Equal("studio.edit.subtitles.notCaptionFile", (await s.UploadAsync("ar", false, "a.txt", new byte[1]))!.Key);
        Assert.Equal("studio.edit.subtitles.encodingOrSize", (await s.UploadAsync("ar", false, "a.vtt", Encoding.UTF8.GetBytes(new string('ب', SubtitlesViewModel.MaxFileBytes / 2 + 1))))!.Key);
        Assert.Empty(_server.Requests);

        _server.On("POST /v1/api/videos/v1/subtitles", 200, """{"success":true}""");
        _server.On("GET /v1/api/videos/v1/subtitles", 200, """{"success":true,"data":{"tracks":[{"language":"ar","status":"active"}]}}""");
        Assert.Null(await s.UploadAsync("ar", true, "a.SRT", Encoding.UTF8.GetBytes("1\n00:00:01,000 --> 00:00:02,000\nhi")));
        Assert.Equal("ar", s.Tracks.Single().Language);
        Assert.DoesNotContain("ar", s.AvailableLanguages);
        var upload = _server.Calls("POST /v1/api/videos/v1/subtitles").Single();
        Assert.Contains("isDefault", upload.Text);
        Assert.Contains("subtitle", upload.Text);
        Assert.Contains("filename=", upload.Text);
    }

    private const string TwoEnglishTracks = """
        {"success":true,"data":{"tracks":[
          {"language":"ar","label":"العربية","origin":"upload","isDefault":true,"status":"active"},
          {"language":"en","label":"English","origin":"upload","status":"active"},
          {"language":"en","label":"English (auto-translated)","labelLocalized":{"en":"English (auto-translated)","ar":"English (ترجمة آلية)"},"origin":"machine","isAutoGenerated":true,"machineTranslation":true,"status":"active"},
          {"language":"fr","label":"French (auto-generated)","labelLocalized":{"en":"French (auto-generated)","ar":"French (تفريغ آلي)"},"origin":"machine_edited","isAutoGenerated":true,"status":"active"},
          {"language":"ur","label":"Urdu","origin":"machine","isAutoGenerated":true,"machineTranslation":true,"status":"active"}],
         "pending":[{"id":"op-1","language":"ar","format":"srt","fileSize":1234,"cues":42,"addedAt":"2026-12-12T10:00:00Z"}]}}
        """;

    private async Task<SubtitlesViewModel> TracksAsync(string list = TwoEnglishTracks)
    {
        _server.On("GET /v1/api/videos/v1/subtitles", 200, list);
        _server.On("GET /v1/api/videos/v1/captions/drafts", 200, """{"success":true,"data":{"drafts":[]}}""");
        var s = new SubtitlesViewModel(Context(_ => false));
        await s.LoadAsync();
        return s;
    }

    [Fact]
    public async Task ALanguageShowsTheCreatorsTrackAndTheMachineOneWithTheirOrigins()
    {
        var s = await TracksAsync();
        Assert.Equal(5, s.Tracks.Count);
        var (ar, own, machine, fr, ur) = (s.Tracks[0], s.Tracks[1], s.Tracks[2], s.Tracks[3], s.Tracks[4]);
        Assert.Equal("studio.edit.subtitles.origin.uploaded", SubtitlesViewModel.OriginKey(own));
        Assert.Equal("studio.edit.subtitles.origin.autoTranslated", SubtitlesViewModel.OriginKey(machine));
        Assert.Equal("studio.edit.subtitles.origin.autoGeneratedEdited", SubtitlesViewModel.OriginKey(fr));
        Assert.True(s.HasBoth("en"));
        Assert.False(s.HasBoth("ar"));
        // The hint is under the creator's own track of a language that has both, naming the language
        var hint = s.BothHint(own)!;
        Assert.Equal("studio.edit.subtitles.both", hint.Key);
        Assert.Equal(new LabelArg("studio.edit.lang.en"), hint.Args.Single());
        Assert.Null(s.BothHint(machine));
        Assert.Null(s.BothHint(ar));
        Assert.NotEqual(SubtitlesViewModel.TrackId(own), SubtitlesViewModel.TrackId(machine));
        // An import waiting for a decision
        var pending = Assert.Single(s.Pending);
        Assert.Equal("ar", pending.Language);
        Assert.Equal(new EditText("studio.edit.subtitles.pending.lines", Array.Empty<object>(), 42), SubtitlesViewModel.PendingLines(pending));
        // The creator can add their own French file beside the machine one; Urdu's machine track is from a server
        // that keeps one track a language (no labelLocalized), so an upload would replace it
        Assert.Contains("fr", s.AvailableLanguages);
        Assert.DoesNotContain("ur", s.AvailableLanguages);
        Assert.DoesNotContain("en", s.AvailableLanguages);
        Assert.DoesNotContain("ar", s.AvailableLanguages);
        Assert.Contains("de", s.AvailableLanguages);
    }

    [Fact]
    public async Task OneTrackIsDeletedByNameAndTheListIsReadAgain()
    {
        var s = await TracksAsync();
        _server.On("DELETE /v1/api/videos/v1/subtitles/en", 200, """{"success":true}""");
        _server.On("GET /v1/api/videos/v1/subtitles", 200, """{"success":true,"data":{"tracks":[{"language":"en","label":"English","origin":"upload","isDefault":true,"status":"active"}]}}""");
        await s.DeleteAsync(s.Tracks[2]);
        Assert.Equal("?track=machine", _server.Calls("DELETE /v1/api/videos/v1/subtitles/en").Single().Query);
        // The question says the other English captions stay
        var asked = _asked.Single();
        Assert.Equal("studio.edit.subtitles.deleteOne", asked.Body.Key);
        Assert.Equal(new LabelArg("studio.edit.lang.en"), asked.Body.Args.Single());
        Assert.True(asked.Destructive);
        Assert.True(Assert.Single(s.Tracks).IsDefault);
        Assert.Empty(s.Pending);
        Assert.Null(s.Note);
        Assert.Null(s.Busy);
    }

    [Fact]
    public async Task ALanguageWithOneTrackKeepsTheUsualQuestion()
    {
        var s = await TracksAsync();
        _answer = false;
        await s.DeleteAsync(s.Tracks[0]);
        Assert.Equal("studio.edit.subtitles.confirmDeleteBody", _asked.Single().Body.Key);
        Assert.Empty(_server.Calls("DELETE /v1/api/videos/v1/subtitles/ar"));
    }

    [Fact]
    public async Task WhenTheListCannotBeReadAgainTheOtherTrackTakesTheDefault()
    {
        var s = await TracksAsync("""
            {"success":true,"data":{"tracks":[
              {"language":"en","origin":"upload","isDefault":true,"status":"active"},
              {"language":"en","labelLocalized":{"en":"English (auto-translated)","ar":"English (ترجمة آلية)"},"origin":"machine","machineTranslation":true,"status":"active"}]}}
            """);
        _server.On("DELETE /v1/api/videos/v1/subtitles/en", 200, """{"success":true}""");
        _server.On("GET /v1/api/videos/v1/subtitles", 404, """{"success":false,"code":"video_not_found"}""");
        await s.DeleteAsync(s.Tracks[0]);
        Assert.Equal("?track=creator", _server.Calls("DELETE /v1/api/videos/v1/subtitles/en").Single().Query);
        var left = Assert.Single(s.Tracks);
        Assert.Equal((SubtitleSource.Machine, true), (left.Source, left.IsDefault));
        Assert.Null(s.Note);
    }

    [Fact]
    public async Task ATrackIsMadeTheDefaultByName()
    {
        var s = await TracksAsync();
        _server.On("PUT /v1/api/videos/v1/subtitles/en/default", 200, """{"success":true}""");
        _server.On("GET /v1/api/videos/v1/subtitles", 404, """{"success":false}""");
        await s.SetDefaultAsync(s.Tracks[2]);
        Assert.Equal("?track=machine", _server.Calls("PUT /v1/api/videos/v1/subtitles/en/default").Single().Query);
        Assert.Equal(new[] { false, false, true, false, false }, s.Tracks.Select(t => t.IsDefault));
    }

    [Fact]
    public async Task ARefusedDeleteSaysSoAndReadsTheListAgain()
    {
        var s = await TracksAsync();
        _server.On("DELETE /v1/api/videos/v1/subtitles/en", 409, """{"success":false,"code":"subtitle_track_required"}""");
        var reads = _server.Calls("GET /v1/api/videos/v1/subtitles").Count;
        await s.DeleteAsync(s.Tracks[1]);
        Assert.Equal("studio.edit.subtitles.actionFailed", s.Note!.Text.Key);
        Assert.True(s.Note.Error);
        Assert.Equal(reads + 1, _server.Calls("GET /v1/api/videos/v1/subtitles").Count);
        Assert.Equal(5, s.Tracks.Count);
    }

    [Fact]
    public async Task TodaysServerStillDeletesAndDefaultsItsOnlyTrack()
    {
        // No origins, one track a language: the track is named and the server ignores it
        var s = await TracksAsync("""{"success":true,"data":{"tracks":[{"language":"ar","isDefault":true,"status":"active"},{"language":"en","status":"active"}]}}""");
        Assert.All(s.Tracks, t => Assert.Equal("studio.edit.subtitles.origin.uploaded", SubtitlesViewModel.OriginKey(t)));
        Assert.Null(s.BothHint(s.Tracks[1]));
        Assert.Empty(s.Pending);
        _server.On("PUT /v1/api/videos/v1/subtitles/en/default", 200, """{"success":true}""");
        _server.On("DELETE /v1/api/videos/v1/subtitles/ar", 200, """{"success":true}""");
        await s.SetDefaultAsync(s.Tracks[1]);
        _server.On("GET /v1/api/videos/v1/subtitles", 200, """{"success":true,"data":{"tracks":[{"language":"en","isDefault":true,"status":"active"}]}}""");
        await s.DeleteAsync(s.Tracks[0]);
        Assert.Equal("en", Assert.Single(s.Tracks).Language);
        Assert.Contains("ar", s.AvailableLanguages);
        Assert.Null(s.Note);
    }

    [Fact]
    public async Task AnImportIsUsedOrKeptAfterAsking()
    {
        var s = await TracksAsync();
        _server.On("POST /v1/api/videos/v1/subtitles/ar/pending/accept", 200, """{"success":true,"data":{"track":{}}}""");
        _answer = false;
        await s.DecideAsync(s.Pending[0], use: true);
        Assert.Empty(_server.Calls("POST /v1/api/videos/v1/subtitles/ar/pending/accept"));
        var asked = _asked.Single();
        Assert.Equal(("studio.edit.subtitles.pending.useTitle", "studio.edit.subtitles.pending.useBody", "studio.edit.subtitles.pending.use"), (asked.Title.Key, asked.Body.Key, asked.ConfirmKey));
        Assert.Equal(new LabelArg("studio.edit.lang.ar"), asked.Title.Args.Single());

        _answer = true;
        _server.On("GET /v1/api/videos/v1/subtitles", 200, """{"success":true,"data":{"tracks":[{"language":"ar","origin":"upload","isDefault":true,"status":"active"}]}}""");
        await s.DecideAsync(s.Pending[0], use: true);
        Assert.Single(_server.Calls("POST /v1/api/videos/v1/subtitles/ar/pending/accept"));
        Assert.Empty(s.Pending);
        Assert.Null(s.Note);
    }

    [Fact]
    public async Task AnImportDecidedElsewhereIsGoneWithoutAFailure()
    {
        var s = await TracksAsync();
        _server.On("DELETE /v1/api/videos/v1/subtitles/ar/pending", 404, """{"success":false,"code":"pending_subtitle_not_found"}""");
        _server.On("GET /v1/api/videos/v1/subtitles", 404, """{"success":false}""");
        await s.DecideAsync(s.Pending[0], use: false);
        Assert.Equal("studio.edit.subtitles.pending.keepTitle", _asked.Single().Title.Key);
        Assert.Single(_server.Calls("DELETE /v1/api/videos/v1/subtitles/ar/pending"));
        Assert.Empty(s.Pending);
        Assert.Null(s.Note);
    }

    [Fact]
    public async Task AFailedDecisionSaysSo()
    {
        var s = await TracksAsync();
        _server.On("POST /v1/api/videos/v1/subtitles/ar/pending/accept", 403, """{"success":false,"code":"forbidden"}""");
        await s.DecideAsync(s.Pending[0], use: true);
        Assert.Equal("studio.edit.subtitles.actionFailed", s.Note!.Text.Key);
        Assert.Single(s.Pending);
    }

    [Fact]
    public void CaptionTranslationCountsLanguagesAndMinutes()
    {
        var t = new CaptionTranslateViewModel(Context()).Form;
        t.Sources = new[] { new CaptionVersion { Id = "cv_1", Number = 1, Language = "ar", CueCount = 4 } };
        t.Open(t.DefaultSource("ar"));
        t.Minutes = new CaptionMinutes { Remaining = 5, MinutesNeeded = 3, MaxTranslationLanguages = 2, ExistingTranslations = new[] { "fr" }, TranslationLanguages = new[] { "ar", "en", "fr", "de", "xx" } };
        Assert.Equal(new[] { "en", "fr", "de" }, t.Targets);
        Assert.Equal(1, t.Room);
        t.Toggle("en", true);
        Assert.True(t.IsFull("de"));
        Assert.False(t.IsFull("fr"));
        // Said without a number: people are never told about limits
        Assert.True(t.ShowsFull);
        t.Toggle("de", true);
        Assert.Equal(new[] { "en" }, t.Chosen);
        t.Toggle("fr", true);
        Assert.Equal(6, t.Total);
        Assert.Equal("studio.edit.translateCaptions.costOver", t.CostText!.Key);
        Assert.Equal("Uses 6 caption minutes, 1 more than the 5 you have left. The extra comes off next month.", t.CostText.Show(new Localizer("en")));
        Assert.Equal("تستهلك ٦ دقائق تفريغ، والمتبقي لك ٥ دقائق. ويُخصم الفرق، وهو دقيقة واحدة، من الشهر القادم.", t.CostText.Show(new Localizer("ar")));
        Assert.True(t.CanTranslate);

        t.Toggle("fr", false);
        Assert.Equal("studio.edit.translateCaptions.cost", t.CostText!.Key);
        t.Minutes = new CaptionMinutes { Remaining = 0 };
        Assert.False(t.HasMinutes);
        Assert.Equal("studio.edit.translateCaptions.notReady", t.CostText!.Key);
    }

    /// <summary>People are never told about the site's caption budget: no budget, capacity or "tomorrow".</summary>
    [Fact]
    public void AJobWaitingForTheSiteReadsLikeAQueuedOne()
    {
        var waiting = CaptionTranslateViewModel.StepText(new CaptionJob { Status = CaptionJobStatus.WaitingBudget });
        Assert.Equal(CaptionTranslateViewModel.StepText(new CaptionJob { Status = CaptionJobStatus.Queued }).Key, waiting.Key);
        foreach (var (lang, words) in new[] { ("en", "Waiting to start"), ("ar", "في انتظار البدء") })
        {
            var l = new Localizer(lang);
            Assert.Equal(words, waiting.Show(l));
            Assert.Equal(words, l["studio.edit.translateCaptions.step.queued"]);
            foreach (var key in new[] { "studio.edit.translate.budget", "studio.edit.suggestion.budget" })
                Assert.DoesNotMatch("(?i)used|today|tomorrow|budget|limit|اليوم|غدًا|ميزانية|نفدت", l[key]);
        }
    }

    [Fact]
    public async Task CaptionTranslationMakesNewVersionsWithoutAsking()
    {
        _server.On("GET /v1/api/videos/v1/captions/versions", 200, """
            {"success":true,"data":{"versions":[
             {"id":"cv_3","number":3,"language":"ar","kind":"transcribe","version":1,"state":"ready","cues":9,"published":false},
             {"id":"cv_e","number":1,"language":"en","kind":"translate","version":1,"state":"ready","cues":9,"published":true,"publishedVersion":1},
             {"id":"cv_2","number":2,"language":"ar","kind":"upload","version":1,"state":"ready","cues":9,"published":true,"publishedVersion":1}]}}
            """);
        _server.On("GET /v1/api/videos/v1/captions/jobs", 200, """{"success":true,"data":{"jobs":[]}}""");
        _server.On("GET /v1/api/videos/v1/captions/minutes", 200, """{"success":true,"data":{"usage":{"unlimited":true},"minutesNeeded":2}}""");
        var t = new CaptionTranslateViewModel(Context());
        await t.LoadAsync();
        Assert.Equal(new[] { "ar" }, t.SourceLanguages);
        t.Open("ar");
        // What viewers see, not the newest
        Assert.Equal("cv_2", t.Form.SourceId);
        t.Form.Toggle("en", true);
        _server.On("POST /v1/api/videos/v1/captions/translations", 402, """{"success":false,"error":"insufficient_minutes"}""");
        await t.Form.StartAsync();
        Assert.Equal("studio.edit.translateCaptions.noMinutes", t.Form.Note!.Text.Key);
        Assert.True(t.Form.IsOpen);

        _server.On("POST /v1/api/videos/v1/captions/translations", 202, """{"success":true,"data":{"jobs":[]}}""");
        await t.Form.StartAsync();
        Assert.Empty(_asked);
        Assert.False(t.Form.IsOpen);
        Assert.Equal("studio.edit.translateCaptions.started", t.Form.Note!.Text.Key);
        var sent = _server.Calls("POST /v1/api/videos/v1/captions/translations").Select(c => JsonDocument.Parse(c.Text).RootElement).ToList();
        Assert.Equal(2, sent.Select(b => b.GetProperty("requestId").GetString()).Distinct().Count());
        Assert.All(sent, b => Assert.Equal("cv_2", b.GetProperty("sourceVersionId").GetString()));
        Assert.All(sent, b => Assert.False(b.TryGetProperty("replace", out _)));
    }

    [Fact]
    public void EveryRunningTranslationShowsAndAFailureNothingCameAfter()
    {
        CaptionJob J(string id, string language, CaptionJobStatus status, string kind = "translate") => new() { Id = id, Language = language, Status = status, Kind = kind };
        var t = new CaptionTranslateViewModel(Context())
        {
            Jobs = new[]
            {
                J("1", "en", CaptionJobStatus.Translating), J("2", "en", CaptionJobStatus.Queued), J("3", "en", CaptionJobStatus.Failed), J("4", "fr", CaptionJobStatus.Ready),
                J("5", "fr", CaptionJobStatus.Failed), J("6", "tr", CaptionJobStatus.Failed), J("7", "ar", CaptionJobStatus.Transcribing, "transcribe"),
            },
        };
        Assert.Equal(new[] { "1", "2", "6" }, t.VisibleJobs().Select(j => j.Id));
    }

    // ---- Audio tracks ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AudioTracksShowTheLimitAndAddFromTheFile()
    {
        _server.On("GET /v1/api/videos/v1/audio-tracks", 200, """
            {"success":true,"data":{"tracks":[{"id":"t1","language":"ar","label":"العربية","source":"original","state":"ready","isDefault":true}],
             "limit":{"allowed":1,"used":1},"detected":[{"index":0},{"index":1,"language":"eng"}],"ready":true}}
            """);
        var a = new AudioTracksViewModel(Context());
        await a.LoadAsync();
        Assert.True(a.Visible);
        Assert.Equal("studio.edit.audio.limitReached", a.LimitText!.Key);
        Assert.False(a.CanAdd);
        Assert.Equal(1, a.Streams.Single().Index);
        Assert.True(a.HasOriginalRow);
        Assert.Equal("en", EditLanguages.FromTag("eng"));

        Assert.Equal("studio.edit.audio.saveFailed", (await a.AddAsync(new AudioTrackDraft { Label = "  " }))!.Key);
        _server.On("POST /v1/api/videos/v1/audio-tracks", 409, """{"success":false,"error":"duplicate_track"}""");
        var draft = new AudioTrackDraft { Language = "en", Label = " English ", StreamIndex = 1, OriginalLanguage = "ar" };
        Assert.Equal("studio.edit.audio.duplicate", (await a.AddAsync(draft))!.Key);
        var body = JsonDocument.Parse(_server.Calls("POST /v1/api/videos/v1/audio-tracks").Single().Text).RootElement;
        Assert.Equal("English", body.GetProperty("label").GetString());
        // The original row is there: its language is not sent again
        Assert.False(body.TryGetProperty("originalLanguage", out _));
    }

    [Theory]
    // #188: a dub stored as "English" reads «الإنجليزية» in Arabic, as caption rows do; English pages say "English".
    [InlineData("ar", "en", "English", "الإنجليزية", null)]
    [InlineData("en", "en", "English", "English", null)]
    [InlineData("en", "ar", "العربية", "Arabic", null)]
    // A creator's own name says more than the language: a line of its own, never inside the row's line.
    [InlineData("ar", "en", "Commentary by Noor", "الإنجليزية", "Commentary by Noor")]
    [InlineData("en", "ar", "تعليق الشيخ", "Arabic", "تعليق الشيخ")]
    // A language the editor does not know keeps the creator's name.
    [InlineData("ar", "sw", "Kiswahili", "Kiswahili", null)]
    [InlineData("ar", "sw", "", "sw", null)]
    public void AudioRowsNameTheLanguageInThePageLanguage(string page, string language, string label, string row, string? own)
    {
        var l = new Localizer(page);
        string Name(string code) => EditLanguages.Known(code) ? l[EditLanguages.NameKey(code)] : code;
        var track = new AudioTrackInfo { Language = language, Label = label, Kind = "dub", State = "ready" };
        Assert.Equal(row, AudioTracksViewModel.RowName(track, Name));
        Assert.Equal(own, AudioTracksViewModel.OwnName(track, Name));
    }

    [Fact]
    public async Task AudioIsHiddenWhenOffWithoutTracks()
    {
        _server.On("GET /v1/api/videos/v1/audio-tracks", 200, """{"success":true,"data":{"tracks":[],"ready":true}}""");
        var a = new AudioTracksViewModel(Context(f => f != UserFeatures.AudioTracks));
        await a.LoadAsync();
        Assert.False(a.Visible);
        var on = new AudioTracksViewModel(Context());
        await on.LoadAsync();
        Assert.True(on.Empty);
        Assert.Null(on.Usage);
    }

    // ---- Chapters editor ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheChapterEditorSplitsChecksAndSaves()
    {
        var c = new ChaptersViewModel(Context()) { Duration = 100 };
        c.OpenManual();
        var first = Assert.Single(c.Draft);
        Assert.Equal(100, first.EndTime);
        c.Add();
        Assert.Equal(new[] { 0, 50 }, c.Draft.Select(r => r.StartTime));
        Assert.Equal(50, c.Draft[0].EndTime);
        Assert.False(c.Validate());
        Assert.Equal("studio.edit.chapters.titleRequired", c.Errors[first.Id]);

        c.SetTitle(c.Draft[0].Id, "Intro");
        c.SetTitle(c.Draft[1].Id, "Main");
        c.SetTime(c.Draft[0].Id, "0:05");
        Assert.Equal("studio.edit.chapters.firstAtZero", c.Errors[c.Draft[0].Id]);
        c.SetTime(c.Draft[1].Id, "1:35");
        Assert.Equal("studio.edit.chapters.tooClose", c.Errors[c.Draft[1].Id]);
        c.SetTime(c.Draft[1].Id, "1:00");
        Assert.Equal(60, c.Draft[1].StartTime);
        c.Move(1, true);
        Assert.Equal(new[] { "Main", "Intro" }, c.Draft.Select(r => r.Title));
        Assert.True(c.DraftChanged);

        _server.On("PUT /v1/api/videos/v1/chapters", 200, """{"success":true}""");
        // The refused time still stands in its field, so it is not dropped without a word
        Assert.False(await c.SaveManualAsync());
        Assert.Equal("studio.edit.chapters.firstAtZero", c.Problem);
        c.SetTime(c.Draft[0].Id, "0:00");
        Assert.True(await c.SaveManualAsync());
        Assert.Equal(ChapterMode.None, c.Mode);
        Assert.Equal(2, c.Chapters.Count);
        var body = JsonDocument.Parse(_server.Calls("PUT /v1/api/videos/v1/chapters").Single().Text).RootElement;
        Assert.Equal("manual", body.GetProperty("source").GetString());
        Assert.Equal(60, body.GetProperty("chapters")[0].GetProperty("endTime").GetInt32());
    }

    // The page has one Save, which stores open chapter edits too (web VideoEdit.save.test.tsx)

    [Fact]
    public async Task OpeningTheChapterEditorChangesNothingAndTypingInItTurnsSaveOn()
    {
        using var vm = await EditorAsync();
        vm.Chapters.OpenManual();
        Assert.False(vm.HasChanges);
        Assert.False(vm.CanSave);
        vm.Chapters.SetTitle(vm.Chapters.Draft[0].Id, "Intro");
        Assert.True(vm.CanSave);
        _answer = false;
        Assert.False(await vm.CanLeaveAsync());
        // Cancel drops the chapter edits only
        vm.Chapters.Close();
        Assert.False(vm.HasChanges);
    }

    [Fact]
    public async Task SaveStoresOnlyChaptersAndStaysOnThePage()
    {
        using var vm = await EditorAsync();
        _server.On("PUT /v1/api/videos/v1/chapters", 200, """{"success":true}""");
        vm.Chapters.OpenManual();
        vm.Chapters.SetTitle(vm.Chapters.Draft[0].Id, "Intro");
        Assert.False(await vm.SaveAsync());
        Assert.Equal(("studio.edit.chapters.saved", false), (vm.Feedback!.Text.Key, vm.Feedback.Error));
        Assert.Single(_server.Calls("PUT /v1/api/videos/v1/chapters"));
        Assert.Empty(_server.Calls("PUT /v1/api/videos/v1"));
        Assert.Equal(ChapterMode.None, vm.Chapters.Mode);
        Assert.Equal("Intro", Assert.Single(vm.Chapters.Chapters).Title);
        Assert.False(vm.HasChanges);
    }

    [Fact]
    public async Task SaveStoresChaptersWithTheDetails()
    {
        using var vm = await EditorAsync();
        _server.On("PUT /v1/api/videos/v1/chapters", 200, """{"success":true}""");
        _server.On("PUT /v1/api/videos/v1", 200, Video);
        vm.TitleEn = "New";
        vm.Chapters.OpenManual();
        vm.Chapters.SetTitle(vm.Chapters.Draft[0].Id, "Intro");
        Assert.True(await vm.SaveAsync());
        Assert.Single(_server.Calls("PUT /v1/api/videos/v1/chapters"));
        Assert.Single(_server.Calls("PUT /v1/api/videos/v1"));
        Assert.False(vm.HasChanges);
    }

    [Fact]
    public async Task AWrongChapterStopsSaveBeforeAnythingIsSent()
    {
        using var vm = await EditorAsync();
        var shown = 0;
        vm.ChaptersRefused += (_, _) => shown++;
        vm.TitleEn = "New";
        vm.Chapters.OpenManual();
        vm.Chapters.Add();
        Assert.False(await vm.SaveAsync());
        Assert.Equal(("studio.edit.chapters.titleRequired", true, 1), (vm.Feedback!.Text.Key, vm.Feedback.Error, shown));
        foreach (var row in vm.Chapters.Draft) vm.Chapters.SetTitle(row.Id, "T");
        // A time only typed counts as a change, and one that is refused is not dropped
        vm.Chapters.TypeTime(vm.Chapters.Draft[1].Id, "abc");
        Assert.Null(vm.Feedback);
        Assert.False(await vm.SaveAsync());
        Assert.Equal("studio.edit.chapters.invalidFormat", vm.Feedback!.Text.Key);
        Assert.Empty(_server.Calls("PUT /v1/api/videos/v1/chapters"));
        Assert.Empty(_server.Calls("PUT /v1/api/videos/v1"));
        Assert.Equal(ChapterMode.Manual, vm.Chapters.Mode);
    }

    [Fact]
    public async Task ChaptersThatAreNotStoredKeepTheirEditsAndHoldTheDetailsBack()
    {
        using var vm = await EditorAsync();
        _server.On("PUT /v1/api/videos/v1/chapters", 500, """{"success":false}""");
        vm.TitleEn = "New";
        vm.Chapters.OpenManual();
        vm.Chapters.SetTitle(vm.Chapters.Draft[0].Id, "Intro");
        Assert.False(await vm.SaveAsync());
        Assert.Equal(("studio.edit.genericError", true), (vm.Feedback!.Text.Key, vm.Feedback.Error));
        Assert.Equal("Intro", vm.Chapters.Draft[0].Title);
        Assert.Empty(_server.Calls("PUT /v1/api/videos/v1"));
        Assert.True(vm.HasChanges);
    }

    [Fact]
    public async Task ATimeStillInItsFieldIsAppliedWhenSaved()
    {
        var c = new ChaptersViewModel(Context()) { Duration = 100 };
        c.OpenManual();
        c.Add();
        Assert.True(c.IsDirty);
        foreach (var row in c.Draft) c.SetTitle(row.Id, "T");
        _server.On("PUT /v1/api/videos/v1/chapters", 200, """{"success":true}""");
        c.TypeTime(c.Draft[1].Id, "1:00");
        Assert.Equal(50, c.Draft[1].StartTime);
        Assert.True(await c.SaveManualAsync());
        Assert.Equal(60, c.Chapters[1].StartTime);
    }

    [Fact]
    public void TheLastChapterCannotBeRemovedNorSplitTooSmall()
    {
        var c = new ChaptersViewModel(Context()) { Duration = 15 };
        c.OpenManual();
        c.Add();
        Assert.Equal("studio.edit.chapters.maxReached", c.GlobalError);
        c.Remove(c.Draft[0].Id);
        Assert.Single(c.Draft);
        Assert.Equal("studio.edit.chapters.firstAtZero", c.GlobalError);
    }

    [Fact]
    public async Task ImportsAChaptersFile()
    {
        var c = new ChaptersViewModel(Context()) { Duration = 120 };
        c.OpenUpload();
        c.LoadFile("big.txt", new byte[ChapterText.MaxFileBytes + 1]);
        Assert.Equal("studio.edit.chapters.fileTooLarge", c.ParseErrors.Single().Detail);
        c.LoadFile("a.pdf", new byte[1]);
        Assert.Equal("studio.edit.chapters.fileType", c.ParseErrors.Single().Detail);
        Assert.Equal("studio.edit.chapters.fileType", ChaptersViewModel.ErrorText(c.ParseErrors.Single()).Key);
        c.LoadFile("dir/chapters.txt", Encoding.UTF8.GetBytes("﻿0:00 Start\r\n1:00 End"));
        Assert.Equal("chapters.txt", c.FileName);
        Assert.True(c.CanImport);

        _server.On("PUT /v1/api/videos/v1/chapters", 200, """{"success":true}""");
        await c.ImportAsync();
        Assert.Equal(2, c.Chapters.Count);
        Assert.Equal("studio.edit.chapters.detected", c.Note!.Text.Key);
        Assert.Equal(2, c.Note.Text.Count);
        Assert.Equal("imported", JsonDocument.Parse(_server.Calls("PUT /v1/api/videos/v1/chapters").Single().Text).RootElement.GetProperty("source").GetString());
    }

    // ---- From the Videos list ----------------------------------------------------------------------------------------

    [Fact]
    public async Task TheListOpensTheEditorOnlyWithItsServices()
    {
        var accounts = new FakeAccounts();
        accounts.Saved.Add(new StudioAccount("u1", null, "A", null, null, false));
        accounts.ActiveId = "u1";
        var transport = new DemoTransport(language: "en", owner: true);
        var api = new StudioApiClient(transport);
        var shell = new StudioShellViewModel(accounts, api);
        var list = new VideosViewModel(shell, api, () => Array.Empty<string>(), _ => { }, null, (_, _) => Task.CompletedTask);
        await shell.InitializeAsync();
        await list.LoadAsync();
        var video = list.Items.First();
        Assert.Null(list.CreateEdit(video));

        list.EditServices = new VideoEditServices(new DemoVideoEdit(transport));
        using var vm = list.CreateEdit(video, delay: (_, ct) => Task.Delay(Timeout.Infinite, ct))!;
        Assert.Equal(video.Id, vm.VideoId);
        await vm.LoadAsync();
        Assert.Null(vm.LoadErrorKey);
        Assert.False(vm.HasChanges);
        vm.TitleEn += " (edited)";
        Assert.True(await vm.SaveAsync());
    }

    [Fact]
    public void EveryEditorLabelIsInBothLanguages()
    {
        var en = new Localizer().Bundle("en");
        var ar = new Localizer().Bundle("ar");
        var keys = en.Keys.Where(k => k.StartsWith("studio.edit.", StringComparison.Ordinal)).ToList();
        Assert.True(keys.Count > 300);
        Assert.All(keys, k => Assert.True(ar.ContainsKey(k), k));
        Assert.All(EditLanguages.Codes, c => Assert.True(en.ContainsKey(EditLanguages.NameKey(c))));
        Assert.DoesNotContain(keys.Select(k => ar[k]), v => v.Contains("فيديو"));
    }
}
