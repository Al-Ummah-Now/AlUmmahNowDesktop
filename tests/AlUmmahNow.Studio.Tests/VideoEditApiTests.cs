using System.Text.Json;
using AlUmmahNow.CoreBridge.Studio;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

/// <summary>The video editor's routes, as web Studio's edit page calls them.</summary>
public sealed class VideoEditApiTests : IDisposable
{
    private readonly FakeHttpServer _server = new();
    private readonly StudioHttpClient _http;
    private readonly StudioServicesClient _api;

    public VideoEditApiTests()
    {
        _http = new StudioHttpClient(new Uri(_server.BaseUri, "v1"), _ => Task.FromResult("tok"), "AlUmmahNowStudio/test", "en");
        _api = new StudioServicesClient(_http);
    }

    public void Dispose()
    {
        _http.Dispose();
        _server.Dispose();
    }

    private static JsonElement Body(FakeHttpServer.Seen seen) => JsonDocument.Parse(seen.Text).RootElement;

    [Fact]
    public async Task ReadsTheVideoForEditWithHoldFailureAndOldTags()
    {
        _server.On("GET /v1/api/videos/v1", 200, """
            {"success":true,"result":{"video":{"id":"v1","channelId":"c1","title":"Old","titleLocalized":{"en":"Old","ar":"قديم"},
             "thumbnailUrl":"https://t/1.jpg","thumbnailChoices":["https://t/c1.jpg",""],"selectedThumbnailChoice":2,"isPublic":false,"isUnlisted":true,
             "commentSettings":"held","allowDownloads":false,"format":"short","tags":"one, two","category":"fiqh","categorySource":"ai",
             "premiereHold":{"streamId":"s1"},"duration":125.4,"studioStatus":"failed","processingFailure":{"reason":"corrupt","recovery":"upload_again"}}}}
            """);
        var v = await _api.VideoForEditAsync("c1", "v1");
        Assert.Equal("قديم", v.TitleLocalized["ar"]);
        Assert.Equal(new[] { "https://t/c1.jpg" }, v.ThumbnailChoices);
        Assert.Equal(2, v.SelectedThumbnailChoice);
        Assert.False(v.IsPublic);
        Assert.True(v.IsUnlisted);
        Assert.False(v.AllowDownloads);
        Assert.Equal(new[] { "one", " two" }, v.Tags);
        Assert.Equal("s1", v.PremiereStreamId);
        Assert.Equal("upload_again", v.FailureRecovery);
        var seen = Assert.Single(_server.Requests);
        Assert.Equal("?for=edit", seen.Query);
        Assert.Equal("c1", seen.Headers["channelId"]);
    }

    [Fact]
    public async Task SaveSendsTheWebBody()
    {
        _server.On("PUT /v1/api/videos/v1", 200, """{"success":true,"result":{"video":{"id":"v1","title":"New"}}}""");
        var saved = await _api.SaveVideoAsync("c1", "v1", new VideoEditUpdate
        {
            TitleEn = "New",
            TitleAr = "جديد",
            Visibility = "unlisted",
            Tags = new[] { "a" },
            Category = null,
            CommentSettings = "off",
            Format = "video",
        });
        Assert.Equal("New", saved!.Title);
        var body = Body(Assert.Single(_server.Requests));
        Assert.Equal("جديد", body.GetProperty("titleLocalized").GetProperty("ar").GetString());
        Assert.False(body.GetProperty("isPublic").GetBoolean());
        Assert.True(body.GetProperty("isUnlisted").GetBoolean());
        Assert.Equal("unlisted", body.GetProperty("visibility").GetString());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("category").ValueKind);
        Assert.Equal("off", body.GetProperty("commentSettings").GetString());
        Assert.Equal("video", body.GetProperty("format").GetString());
        Assert.False(body.TryGetProperty("allowDownloads", out _));
        Assert.False(body.TryGetProperty("thumbnailUrl", out _));
        Assert.False(body.TryGetProperty("expectedPlaceholderTitle", out _));
    }

    [Fact]
    public void AHeldSaveSendsNoVisibilityAndDownloadsOnlyWhenSet()
    {
        var held = JsonDocument.Parse(new VideoEditUpdate { Visibility = null, AllowDownloads = false, Category = "fiqh" }.ToJson()).RootElement;
        Assert.False(held.TryGetProperty("isPublic", out _));
        Assert.False(held.TryGetProperty("visibility", out _));
        Assert.False(held.GetProperty("allowDownloads").GetBoolean());
        Assert.Equal("fiqh", held.GetProperty("category").GetString());
        Assert.Equal("auto", held.GetProperty("format").GetString());
    }

    // The tag field's questions

    [Fact]
    public async Task TagSuggestionsReadTheChannelsOwnAndTheGlossarys()
    {
        _server.On("GET /v1/api/channels/c1/tag-suggestions", 200, """
            {"success":true,"result":{"suggestions":[{"tag":" fiqh ","language":"en","source":"channel"},{"tag":"صلاة","language":"ar","source":"glossary"},{"tag":""},{"tag":"LONG"}]}}
            """.Replace("LONG", new string('x', 60)));
        var found = await _api.TagSuggestionsAsync("c1", "صَلا", 20);
        Assert.Equal(new[] { ("fiqh", "en", "channel"), ("صلاة", "ar", "glossary") }, found.Select(s => (s.Tag, s.Language!, s.Source!)));
        var seen = Assert.Single(_server.Requests);
        Assert.Contains("limit=20", seen.Query);
        Assert.Contains("q=" + Uri.EscapeDataString("صَلا"), seen.Query);
        Assert.Equal("c1", seen.Headers["channelId"]);

        await _api.TagSuggestionsAsync("c1", "", 20);
        Assert.DoesNotContain("q=", _server.Requests.Last().Query);
    }

    [Fact]
    public async Task VideoTagsSendWhatTheVideoSaysAndWhatItHas()
    {
        _server.On("POST /v1/api/channels/c1/tag-suggestions", 200, """
            {"success":true,"result":{"status":"pending","suggestions":[{"tag":"Friday sermon","language":"en","source":"title"},{"tag":"وضوء","language":"ar","source":"transcript"}]}}
            """);
        var found = await _api.VideoTagsAsync("c1", new VideoTagText { VideoId = "v1", TitleEn = " Friday ", TitleAr = "الجمعة", DescriptionAr = "عن" }, new[] { "a" });
        Assert.True(found.IsPending);
        Assert.Equal(new[] { "title", "transcript" }, found.Suggestions.Select(s => s.Source));
        Assert.Equal("""{"videoId":"v1","title":{"ar":"الجمعة","en":"Friday"},"description":{"ar":"عن"},"tags":["a"]}""",
            JsonSerializer.Serialize(Body(Assert.Single(_server.Requests)), new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));

        _server.On("POST /v1/api/channels/c1/tag-suggestions", 200, """{"success":true,"result":{"status":"done","suggestions":[]}}""");
        Assert.False((await _api.VideoTagsAsync("c1", VideoTagText.Of(null, "خطبة", "About it"), Array.Empty<string>())).IsPending);
        var form = Body(_server.Requests.Last());
        Assert.False(form.TryGetProperty("videoId", out _));
        Assert.False(form.TryGetProperty("tags", out _));
        Assert.Equal("خطبة", form.GetProperty("title").GetProperty("ar").GetString());
        Assert.Equal("About it", form.GetProperty("description").GetProperty("en").GetString());
    }

    [Fact]
    public async Task CounterpartsLeaveOutTagsWithoutOne()
    {
        _server.On("POST /v1/api/channels/c1/tag-counterparts", 200, """
            {"success":true,"result":{"counterparts":[{"tag":"Prayer","language":"en","counterpart":"صلاة","counterpartLanguage":"ar","source":"glossary"},
             {"tag":"xyz","language":"en","counterpart":null,"counterpartLanguage":null,"source":null}]}}
            """);
        var found = Assert.Single(await _api.TagCounterpartsAsync("c1", new[] { "Prayer", "xyz" }));
        Assert.Equal(("Prayer", "صلاة", "ar"), (found.Tag, found.Counterpart, found.Language));
        Assert.Equal(2, Body(Assert.Single(_server.Requests)).GetProperty("tags").GetArrayLength());
    }

    [Fact]
    public async Task AServerWithoutTagSuggestionsAnswers404()
    {
        var ex = await Assert.ThrowsAsync<StudioApiException>(() => _api.TagSuggestionsAsync("c1", "", 20));
        Assert.Equal(404, ex.Status);
    }

    [Fact]
    public void EveryWriteSendsTrimmedTags()
    {
        var tags = new[] { "  fiqh  ", "Friday   sermon ", "FIQH", " " };
        var clean = new[] { "fiqh", "Friday sermon" };
        static string[] Sent(string json) => JsonDocument.Parse(json).RootElement.GetProperty("tags").EnumerateArray().Select(t => t.GetString()!).ToArray();
        Assert.Equal(clean, Sent(new VideoEditUpdate { Tags = tags }.ToJson()));
        Assert.Equal(clean, Sent(new StudioLiveCreateRequest { Title = "t", Tags = tags }.ToJson()));
        Assert.False(JsonDocument.Parse(new VideoEditUpdate().ToJson()).RootElement.TryGetProperty("tags", out _));
        Assert.False(JsonDocument.Parse(new StudioLiveCreateRequest { Title = "t" }.ToJson()).RootElement.TryGetProperty("tags", out _));
    }

    [Fact]
    public async Task ChannelDefaultDownloadsAndCategorySuggestion()
    {
        _server.On("GET /v1/api/channels/c1/owner", 200, """{"success":true,"result":{"channel":{"defaultAllowDownloads":false}}}""");
        _server.On("GET /v1/api/videos/category-suggestions", 200, """
            {"success":true,"result":{"status":"done","preselect":"islamic_history","confidence":0.82,"options":[{"category":"islamic_history","confidence":0.82},{"category":"","confidence":1}]}}
            """);
        Assert.False(await _api.ChannelDefaultAllowDownloadsAsync("c1"));
        var s = await _api.CategorySuggestionAsync("c1", "v1");
        Assert.Equal("islamic_history", s!.Preselect);
        Assert.Single(s.Options);
        Assert.Equal("?videoId=v1", _server.Calls("GET /v1/api/videos/category-suggestions").Single().Query);
    }

    [Fact]
    public async Task TranslateFairUseRefusalKeepsItsCode()
    {
        _server.On("POST /v1/api/translate", 429, """{"success":false,"error":"fair_use_limit","resetsAt":"2026-12-07T00:00:00Z"}""");
        var refused = await Assert.ThrowsAsync<RateLimitedException>(() => _api.TranslateAsync("v1", "مرحبا", "ar", "en", "title"));
        Assert.Equal("fair_use_limit", refused.Code);
    }

    [Fact]
    public async Task TranslateAndTitleSuggestionRoutes()
    {
        _server.On("POST /v1/api/translate", 200, """{"success":true,"data":{"items":[{"id":"t","text":"Hello"}]}}""");
        _server.On("GET /v1/api/videos/v1/captions/title-suggestion", 200, """{"success":true,"data":{"ready":true,"suggestion":{"en":"A","ar":"ب"}}}""");
        _server.On("DELETE /v1/api/videos/v1/captions/title-suggestion", 200, """{"success":true}""");
        Assert.Equal("Hello", await _api.TranslateAsync("v1", "مرحبا", "ar", "en", "title"));
        var t = Body(_server.Calls("POST /v1/api/translate").Single());
        Assert.Equal("مرحبا", t.GetProperty("items")[0].GetProperty("text").GetString());
        Assert.Equal("title", t.GetProperty("field").GetString());
        Assert.Equal("v1", t.GetProperty("videoId").GetString());
        var state = await _api.CaptionTitleAsync("v1");
        Assert.True(state.Ready);
        Assert.Equal("ب", state.Suggestion!.Ar);
        await _api.DismissCaptionTitleAsync("v1");
        Assert.Single(_server.Calls("DELETE /v1/api/videos/v1/captions/title-suggestion"));
    }

    [Fact]
    public async Task ScheduleIsPostedThenPatched()
    {
        _server.On("POST /v1/api/videos/v1/schedule", 200, """{"success":true,"result":{"scheduledPublishDate":"2026-12-10T09:00:00Z","timezone":"Asia/Riyadh","status":"scheduled"}}""");
        _server.On("PATCH /v1/api/videos/v1/schedule", 200, """{"success":true,"result":{"status":"scheduled"}}""");
        _server.On("GET /v1/api/videos/v1/schedule", 200, """{"success":true,"result":{"isScheduled":false}}""");
        var at = new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);
        var first = await _api.ScheduleVideoAsync("c1", "v1", at, "Asia/Riyadh", true, change: false);
        Assert.Equal("Asia/Riyadh", first.TimeZone);
        var body = Body(_server.Calls("POST /v1/api/videos/v1/schedule").Single());
        Assert.Equal("Asia/Riyadh", body.GetProperty("timezone").GetString());
        Assert.True(body.GetProperty("notifyOnPublish").GetBoolean());
        var changed = await _api.ScheduleVideoAsync("c1", "v1", at, "UTC", false, change: true);
        Assert.Equal(at, changed.At);
        Assert.Single(_server.Calls("PATCH /v1/api/videos/v1/schedule"));
        Assert.Empty(_server.Calls("PUT /v1/api/videos/v1/schedule"));
        Assert.Null(await _api.ScheduleAsync("c1", "v1"));
    }

    [Fact]
    public async Task SubtitleRoutes()
    {
        _server.On("GET /v1/api/videos/v1/subtitles", 200, """{"success":true,"data":{"tracks":[{"language":"ar","isDefault":true,"fileSize":2048,"status":"active"},{"language":"en","status":"processing"},{"status":"active"}]}}""");
        _server.On("PUT /v1/api/videos/v1/subtitles/en/default", 200, """{"success":true}""");
        _server.On("DELETE /v1/api/videos/v1/subtitles/ar", 200, """{"success":true}""");
        var list = await _api.SubtitlesAsync("c1", "v1");
        Assert.Equal(2, list.Tracks.Count);
        Assert.Equal(SubtitleStatus.Processing, list.Tracks[1].Status);
        Assert.Empty(list.Pending);
        await _api.SetDefaultSubtitleAsync("c1", "v1", "en", null);
        await _api.DeleteSubtitleAsync("c1", "v1", "ar", null);
        Assert.Equal(3, _server.Requests.Count);
        // No track named: the request is the one servers from before two tracks know
        Assert.Equal("", _server.Calls("DELETE /v1/api/videos/v1/subtitles/ar").Single().Query);
        Assert.Equal("", _server.Calls("PUT /v1/api/videos/v1/subtitles/en/default").Single().Query);
    }

    [Fact]
    public async Task TodaysServerListsOneUploadedTrackALanguage()
    {
        // Before AUN-CAPTION-ORIGINS: no origin on an upload, one track a language, no imports waiting
        _server.On("GET /v1/api/videos/v1/subtitles", 200, """
            {"success":true,"data":{"tracks":[{"language":"ar","label":"العربية","isDefault":true,"status":"active"},
             {"language":"en","label":"English","origin":"machine","isAutoGenerated":true,"machineTranslation":true,"version":2}],"defaultLanguage":"ar","restricted":false}}
            """);
        var list = await _api.SubtitlesAsync("c1", "v1");
        Assert.Equal(SubtitleSource.Creator, list.Tracks[0].Source);
        Assert.Equal(SubtitleNote.None, list.Tracks[0].Note);
        Assert.Equal(SubtitleSource.Machine, list.Tracks[1].Source);
        Assert.Equal(SubtitleNote.AutoTranslated, list.Tracks[1].Note);
        // No labelLocalized: this server would replace the machine track with an upload
        Assert.False(list.Tracks[1].KeptBeside);
        Assert.Empty(list.Pending);
    }

    [Fact]
    public async Task TwoTracksALanguageWithTheirOriginsAndAnImportWaiting()
    {
        _server.On("GET /v1/api/videos/v1/subtitles", 200, """
            {"success":true,"data":{"tracks":[
              {"language":"en","label":"English","origin":"upload","fileSize":900,"status":"active"},
              {"language":"en","label":"English (auto-translated)","labelLocalized":{"en":"English (auto-translated)","ar":"English (ترجمة آلية)"},"origin":"machine_edited","isAutoGenerated":true,"machineTranslation":true,"isDefault":true,"storedAs":"machine"},
              {"language":"ar","label":"العربية (تفريغ آلي)","labelLocalized":{"en":"Arabic (auto-generated)","ar":"العربية (تفريغ آلي)"},"isAutoGenerated":true},
              {"language":"ur","label":"Urdu","machineTranslation":true}],
             "pending":[{"id":"op-1","language":"en","format":"srt","fileSize":1234,"cues":42,"hash":"h","addedAt":"2026-12-12T10:00:00Z","addedBy":"u1"},{"format":"vtt"}],
             "restricted":false}}
            """);
        var list = await _api.SubtitlesAsync("c1", "v1");
        var (own, machine, generated, legacy) = (list.Tracks[0], list.Tracks[1], list.Tracks[2], list.Tracks[3]);
        Assert.Equal((SubtitleSource.Creator, SubtitleNote.None, false), (own.Source, own.Note, own.Edited));
        Assert.Equal((SubtitleSource.Machine, SubtitleNote.AutoTranslated, true, true), (machine.Source, machine.Note, machine.Edited, machine.KeptBeside));
        Assert.True(machine.IsDefault);
        Assert.Equal((SubtitleSource.Machine, SubtitleNote.AutoGenerated, false), (generated.Source, generated.Note, generated.Edited));
        // A machine translation without an origin (shared-types subtitleTrackSource)
        Assert.Equal((SubtitleSource.Machine, SubtitleNote.AutoTranslated), (legacy.Source, legacy.Note));
        var pending = Assert.Single(list.Pending);
        Assert.Equal(("en", "srt", 1234L, 42), (pending.Language, pending.Format, pending.FileSize, pending.Cues));
        Assert.Equal(new DateTimeOffset(2026, 12, 12, 10, 0, 0, TimeSpan.Zero), pending.AddedAt);
    }

    [Fact]
    public async Task TrackRoutesNameTheTrackAndDecideImports()
    {
        _server.On("PUT /v1/api/videos/v1/subtitles/en/default", 200, """{"success":true}""");
        _server.On("DELETE /v1/api/videos/v1/subtitles/en", 200, """{"success":true}""");
        _server.On("POST /v1/api/videos/v1/subtitles/en/pending/accept", 200, """{"success":true,"data":{"track":{}}}""");
        _server.On("DELETE /v1/api/videos/v1/subtitles/ar/pending", 200, """{"success":true}""");
        await _api.SetDefaultSubtitleAsync("c1", "v1", "en", SubtitleSource.Machine);
        await _api.DeleteSubtitleAsync("c1", "v1", "en", SubtitleSource.Creator);
        await _api.DecidePendingSubtitleAsync("c1", "v1", "en", use: true);
        await _api.DecidePendingSubtitleAsync("c1", "v1", "ar", use: false);
        Assert.Equal("?track=machine", _server.Calls("PUT /v1/api/videos/v1/subtitles/en/default").Single().Query);
        Assert.Equal("?track=creator", _server.Calls("DELETE /v1/api/videos/v1/subtitles/en").Single().Query);
        Assert.Single(_server.Calls("POST /v1/api/videos/v1/subtitles/en/pending/accept"));
        Assert.Single(_server.Calls("DELETE /v1/api/videos/v1/subtitles/ar/pending"));
        Assert.All(_server.Requests, r => Assert.Equal("c1", r.Headers["channelId"]));
    }

    [Fact]
    public async Task ADeleteWithoutTheTrackIsRefusedWithItsCode()
    {
        _server.On("DELETE /v1/api/videos/v1/subtitles/en", 409, """{"success":false,"code":"subtitle_track_required","error":"This language has two subtitle tracks"}""");
        var ex = await Assert.ThrowsAsync<StudioApiException>(() => _api.DeleteSubtitleAsync("c1", "v1", "en", null));
        Assert.Equal(409, ex.Status);
        Assert.Equal("subtitle_track_required", ex.Code);
    }

    [Fact]
    public async Task CaptionTranslationsNameTheirPressAndVersion()
    {
        _server.On("POST /v1/api/videos/v1/captions/translations", 200, """{"success":true,"data":{"jobs":[]}}""");
        var press = Guid.NewGuid();
        await _api.TranslateCaptionsAsync("c1", "v1", "ar", "cv_01KA3", new[] { "en", "fr" }, press);
        await _api.TranslateCaptionsAsync("c1", "v1", "ar", "draft:ar", new[] { "en" }, press);
        var calls = _server.Calls("POST /v1/api/videos/v1/captions/translations");
        var first = Body(calls[0]);
        Assert.Equal("ar", first.GetProperty("sourceLanguage").GetString());
        Assert.Equal(2, first.GetProperty("languages").GetArrayLength());
        Assert.False(first.TryGetProperty("replace", out _));
        Assert.Equal("cv_01KA3", first.GetProperty("sourceVersionId").GetString());
        Assert.Equal(press.ToString("D"), first.GetProperty("requestId").GetString());
        // A server without versions takes the language's draft
        Assert.False(Body(calls[1]).TryGetProperty("sourceVersionId", out _));
    }

    [Fact]
    public async Task AudioTrackRoutes()
    {
        _server.On("GET /v1/api/videos/v1/audio-tracks", 200, """
            {"success":true,"data":{"tracks":[{"id":"t1","language":"ar","label":"العربية","source":"original","state":"ready","isDefault":true}],
             "limit":{"allowed":2,"used":1},"package":{"status":"building"},"detected":[{"index":1,"language":"eng","channels":2}],"ready":true}}
            """);
        _server.On("POST /v1/api/videos/v1/audio-tracks", 409, """{"success":false,"error":"duplicate_track"}""");
        _server.On("PATCH /v1/api/videos/v1/audio-tracks/t1", 200, """{"success":true,"data":{"track":{"id":"t1","label":"Arabic"}}}""");
        var view = await _api.AudioTracksAsync("v1");
        Assert.Equal(2, view.Allowed);
        Assert.Equal("building", view.PackageStatus);
        Assert.Equal("eng", view.Detected!.Single().Language);
        var ex = await Assert.ThrowsAsync<StudioApiException>(() => _api.AddAudioTrackFromStreamAsync("v1", new AudioTrackDraft { Language = "en", Label = "English", StreamIndex = 1, OriginalLanguage = "ar" }));
        Assert.Equal("duplicate_track", ex.Code);
        var add = Body(_server.Calls("POST /v1/api/videos/v1/audio-tracks").Single());
        Assert.Equal("source_stream", add.GetProperty("source").GetProperty("type").GetString());
        Assert.Equal(1, add.GetProperty("source").GetProperty("streamIndex").GetInt32());
        Assert.Equal("ar", add.GetProperty("originalLanguage").GetString());
        Assert.Equal("Arabic", (await _api.UpdateAudioTrackAsync("v1", "t1", "ar", "Arabic", null))!.Label);
        Assert.False(Body(_server.Calls("PATCH /v1/api/videos/v1/audio-tracks/t1").Single()).TryGetProperty("kind", out _));
        Assert.DoesNotContain(_server.Requests, r => r.Headers.ContainsKey("channelId"));
    }

    [Fact]
    public async Task ChaptersShareKitAndPlaylistRoutes()
    {
        _server.On("GET /v1/api/videos/v1/chapters", 200, """{"chapters":{"chapters":[{"id":"a","startTime":0,"endTime":30.4,"title":"Intro"}]}}""");
        _server.On("PUT /v1/api/videos/v1/chapters", 200, """{"success":true}""");
        _server.On("GET /v1/api/social/channel/c1/share-kit/v1", 200, """{"available":true,"captions":{"en":"Watch","ar":"شاهد"},"links":{"en":"https://x/en"},"thumbnail":{"url":"https://t/1.jpg"}}""");
        _server.On("DELETE /v1/api/playlists/p1/videos/v1", 200, """{"success":true}""");
        var chapters = await _api.ChaptersAsync("c1", "v1");
        Assert.Equal(30, chapters.Single().EndTime);
        await _api.SaveChaptersAsync("c1", "v1", chapters, "imported");
        var body = Body(_server.Calls("PUT /v1/api/videos/v1/chapters").Single());
        Assert.Equal("imported", body.GetProperty("source").GetString());
        Assert.Equal("Intro", body.GetProperty("chapters")[0].GetProperty("title").GetString());
        var kit = await _api.ShareKitAsync("c1", "v1");
        Assert.True(kit.Available);
        Assert.Equal("شاهد", kit.Captions["ar"]);
        Assert.Equal("https://t/1.jpg", kit.ThumbnailUrl);
        await _api.RemoveFromPlaylistAsync("c1", "p1", "v1");
        Assert.Single(_server.Calls("DELETE /v1/api/playlists/p1/videos/v1"));
    }
}
