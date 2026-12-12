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
        var vm = new VideoEditViewModel(Context(featureOn), new StudioApiClient(new DemoTransport(language: "en")), new StudioVideo { Id = "v1", Title = "Old" }, new[] { "fiqh notes", "seerah", "a" });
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
    public void TagsAreTrimmedCollapsedCutAndUnique()
    {
        Assert.Equal("two words", EditMetadata.NormalizeTag("  two \t  words "));
        Assert.Equal(EditMetadata.MaxTagLength, EditMetadata.NormalizeTag(new string('x', 80)).Length);
        Assert.Equal("", EditMetadata.NormalizeTag(null));
        Assert.Equal(new[] { "a", "b", "A" }, EditMetadata.ParseTags(new[] { " a", "b", "", "a ", "A" }));
        Assert.True(EditMetadata.TagsChanged(new[] { "a", "b" }, new[] { "b", "a" }));
        Assert.False(EditMetadata.TagsChanged(new[] { "a" }, new[] { "a" }));
    }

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

        vm.Tags = new[] { "b", "a" };
        Assert.True(vm.HasChanges);
        vm.Tags = new[] { "a", "b" };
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
    public async Task TagsAddWithSuggestions()
    {
        using var vm = await EditorAsync();
        vm.AddTag("  new   tag ");
        vm.AddTag("a");
        vm.AddTag("");
        Assert.Equal(new[] { "a", "b", "new tag" }, vm.Tags);
        Assert.Equal(new[] { "fiqh notes" }, vm.TagSuggestions("FIQ"));
        Assert.DoesNotContain("a", vm.TagSuggestions("a"));
        vm.RemoveTag("b");
        Assert.Equal(new[] { "a", "new tag" }, vm.Tags);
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
        using var vm = new VideoEditViewModel(Context(), new StudioApiClient(new DemoTransport(language: "en")), new StudioVideo { Id = "v1" }, Array.Empty<string>());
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
        Assert.Equal("studio.edit.subtitles.supportedFormats", (await s.UploadAsync("ar", false, "a.txt", new byte[1]))!.Key);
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

    [Fact]
    public void CaptionTranslationCountsLanguagesAndMinutes()
    {
        var t = new CaptionTranslateViewModel(Context());
        t.Open("ar");
        t.Minutes = new CaptionMinutes { Remaining = 5, MinutesNeeded = 3, MaxTranslationLanguages = 2, ExistingTranslations = new[] { "fr" }, TranslationLanguages = new[] { "ar", "en", "fr", "de", "xx" } };
        Assert.Equal(new[] { "en", "fr", "de" }, t.Targets);
        Assert.Equal(1, t.Room);
        t.Toggle("en", true);
        Assert.True(t.IsFull("de"));
        Assert.False(t.IsFull("fr"));
        t.Toggle("de", true);
        Assert.Equal(new[] { "en" }, t.Chosen);
        t.Toggle("fr", true);
        Assert.Equal(6, t.Total);
        Assert.Equal("studio.edit.translateCaptions.costOver", t.CostText!.Key);
        Assert.Equal(new object[] { 6d, 5d, 1d }, t.CostText.Args);
        Assert.True(t.CanTranslate);

        t.Toggle("fr", false);
        Assert.Equal("studio.edit.translateCaptions.cost", t.CostText!.Key);
        t.Minutes = new CaptionMinutes { Remaining = 0 };
        Assert.False(t.CanStart);
        Assert.Equal("studio.edit.translateCaptions.notReady", t.CostText!.Key);
    }

    [Fact]
    public async Task CaptionTranslationAsksBeforeReplacingADraft()
    {
        var t = new CaptionTranslateViewModel(Context());
        t.Open("ar");
        t.DraftLanguages = new[] { "en" };
        t.Minutes = new CaptionMinutes { Unlimited = true, MinutesNeeded = 2 };
        t.Toggle("en", true);
        _answer = false;
        await t.StartAsync();
        var asked = Assert.Single(_asked);
        Assert.Equal("studio.edit.translateCaptions.replaceTitle", asked.Title.Key);
        Assert.Empty(_server.Requests);
        var l = new Localizer("en");
        Assert.Contains(l["studio.edit.lang.en"], asked.Title.Show(l));

        _answer = true;
        _server.On("POST /v1/api/videos/v1/captions/translations", 402, """{"success":false,"error":"insufficient_minutes"}""");
        await t.StartAsync();
        Assert.True(t.OutOfMinutes);
        Assert.True(JsonDocument.Parse(_server.Calls("POST /v1/api/videos/v1/captions/translations").Single().Text).RootElement.GetProperty("replace").GetBoolean());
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
        await c.SaveManualAsync();
        Assert.Equal(ChapterMode.None, c.Mode);
        Assert.Equal(2, c.Chapters.Count);
        var body = JsonDocument.Parse(_server.Calls("PUT /v1/api/videos/v1/chapters").Single().Text).RootElement;
        Assert.Equal("manual", body.GetProperty("source").GetString());
        Assert.Equal(60, body.GetProperty("chapters")[0].GetProperty("endTime").GetInt32());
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
