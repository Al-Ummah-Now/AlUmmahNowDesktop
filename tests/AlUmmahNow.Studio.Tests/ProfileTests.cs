using System.Text.Json;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Analytics;
using AlUmmahNow.Studio.Customization;
using AlUmmahNow.Studio.Demo;
using AlUmmahNow.Studio.Shell;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

public sealed class ProfileClientTests : IDisposable
{
    private readonly FakeHttpServer _server = new();
    private readonly StudioHttpClient _http;
    private readonly StudioProfileClient _api;

    public ProfileClientTests()
    {
        _http = new StudioHttpClient(new Uri(_server.BaseUri, "v1"), _ => Task.FromResult("tok"), "AlUmmahNowStudio/test", "en");
        _api = new StudioProfileClient(_http);
    }

    public void Dispose()
    {
        _http.Dispose();
        _server.Dispose();
    }

    private const string Channel = """
        {"id":"c1","name":"Noor Channel","nameLocalized":{"en":"Noor Channel","ar":"قناة النور"},"description":"Lessons",
         "descriptionLocalized":{"ar":"دروس"},"handle":"alnoor","links":[{"title":"Site","url":"https://example.org"}],
         "contactEmail":"noor@example.org","location":"Cairo","avatarUrl":"https://cdn.example/a.jpg","coverUrl":null,"defaultAllowDownloads":false}
        """;

    [Fact]
    public async Task TheOwnersChannelIsReadAsItIs()
    {
        _server.On("GET /v1/api/channels/c1/owner", 200, Channel);
        var c = await _api.GetAsync("c1");
        Assert.Equal("Noor Channel", c.Name);
        Assert.Equal("قناة النور", c.NameLocalized["ar"]);
        Assert.Equal("alnoor", c.Handle);
        Assert.Equal(new ChannelLink("Site", "https://example.org"), Assert.Single(c.Links));
        Assert.Null(c.CoverUrl);
        Assert.False(c.DefaultAllowDownloads);
        Assert.Equal("c1", Assert.Single(_server.Requests).Headers["channelId"]);

        var draft = ProfileDraft.From(c);
        Assert.Equal(("Noor Channel", "قناة النور", "Lessons", "دروس"), (draft.NameEn, draft.NameAr, draft.DescriptionEn, draft.DescriptionAr));
        Assert.False(draft.DefaultAllowDownloads);
    }

    [Fact]
    public async Task ASaveSendsOnlyTheFieldsGivenAndReadsTheSavedChannel()
    {
        _server.On("PUT /v1/api/channels/c1", 200, "{\"success\":true,\"result\":{\"channel\":" + Channel + "}}");
        var saved = await _api.UpdateAsync("c1", new ChannelProfileUpdate
        {
            Name = "Noor",
            NameLocalized = new Dictionary<string, string> { ["en"] = "Noor", ["ar"] = "" },
            Links = new[] { new ChannelLink("Site", "https://example.org") },
            ContactEmail = "",
        });
        Assert.Equal("alnoor", saved.Handle);
        using var body = JsonDocument.Parse(Assert.Single(_server.Requests).Text);
        var root = body.RootElement;
        Assert.Equal("Noor", root.GetProperty("name").GetString());
        Assert.Equal("", root.GetProperty("nameLocalized").GetProperty("ar").GetString());
        Assert.Equal("https://example.org", root.GetProperty("links")[0].GetProperty("url").GetString());
        Assert.Equal("", root.GetProperty("contactEmail").GetString());
        foreach (var absent in new[] { "handle", "description", "location", "defaultAllowDownloads", "avatarUrl", "coverUrl" })
        {
            Assert.False(root.TryGetProperty(absent, out _), absent);
        }
    }

    [Fact]
    public async Task RemovingABannerSendsAnEmptyAddress()
    {
        _server.On("PUT /v1/api/channels/c1", 200, "{\"success\":true,\"result\":{\"channel\":" + Channel + "}}");
        await _api.UpdateAsync("c1", new ChannelProfileUpdate { CoverUrl = "" });
        Assert.Equal("{\"coverUrl\":\"\"}", Assert.Single(_server.Requests).Text);
    }

    [Fact]
    public async Task APictureIsAPutFormWithThePhotoField()
    {
        _server.On("PUT /v1/api/channels/c1/avatar", 200, Channel);
        var jpeg = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 0xFF, 0xD9 };
        var c = await _api.UploadImageAsync("c1", ChannelImageKind.Avatar, jpeg, "me \"x\".jpg");
        Assert.Equal("https://cdn.example/a.jpg", c.AvatarUrl);
        var seen = Assert.Single(_server.Requests);
        Assert.StartsWith("multipart/form-data; boundary=", seen.Headers["Content-Type"]);
        Assert.Contains("name=\"photo\"; filename=\"me _x_.jpg\"", seen.Text);
        Assert.Contains("Content-Type: image/jpeg", seen.Text);
        Assert.Equal(seen.Body.Length, seen.ContentLength);
    }

    [Fact]
    public async Task ARefusedSaveKeepsTheCodeAndReasonForTheMessage()
    {
        _server.On("PUT /v1/api/channels/c1", 409, "{\"error\":\"Handle is not available\",\"code\":\"handle_unavailable\",\"reason\":\"taken\"}");
        var taken = await Assert.ThrowsAsync<StudioApiException>(() => _api.UpdateAsync("c1", new ChannelProfileUpdate { Handle = "taken" }));
        Assert.Equal("studio.profile.handleTaken", ProfileViewModel.SaveErrorKeyOf(taken));

        _server.On("PUT /v1/api/channels/c1", 409, "{\"error\":\"move\",\"code\":\"move_in_progress\"}");
        var moving = await Assert.ThrowsAsync<StudioApiException>(() => _api.UpdateAsync("c1", new ChannelProfileUpdate { Name = "x" }));
        Assert.Equal("studio.profile.moveInProgress", ProfileViewModel.SaveErrorKeyOf(moving));

        _server.On("PUT /v1/api/channels/c1", 500, "{\"error\":\"boom\"}");
        var failed = await Assert.ThrowsAsync<StudioApiException>(() => _api.UpdateAsync("c1", new ChannelProfileUpdate { Name = "x" }));
        Assert.Equal("studio.profile.saveFailed", ProfileViewModel.SaveErrorKeyOf(failed));
    }

    [Fact]
    public async Task TheHandleCheckAsksForThisChannel()
    {
        _server.On("GET /v1/api/channels/handles/noor.lessons/availability", 200, "{\"success\":true,\"result\":{\"available\":false,\"handle\":\"noor.lessons\",\"reason\":\"reserved\"}}");
        var r = await _api.HandleAvailabilityAsync("c1", "noor.lessons");
        Assert.False(r.Available);
        Assert.Equal("reserved", r.Reason);
        Assert.Equal("channelId=c1", Assert.Single(_server.Requests).Query.TrimStart('?'));
    }

    [Fact]
    public async Task TranslationSettingsAndQuranEditionsReadTheDataEnvelope()
    {
        _server.On("GET /v1/api/channels/c1/translation-settings", 200, "{\"success\":true,\"data\":{\"viewerTitles\":true,\"platformEnabled\":true}}");
        _server.On("PUT /v1/api/channels/c1/translation-settings", 200, "{\"success\":true,\"data\":{\"viewerTitles\":false,\"platformEnabled\":true}}");
        _server.On("GET /v1/api/quran/translations", 200, "{\"success\":true,\"data\":{\"editions\":[{\"id\":85,\"name\":\"M.A.S. Abdel Haleem\",\"author\":\"Abdul Haleem\",\"language\":\"en\"},{\"id\":20,\"name\":\"Saheeh International\",\"language\":\"en\"}]}}");
        _server.On("PUT /v1/api/channels/c1/quran-translations/en", 200, "{\"success\":true,\"data\":{\"editions\":[{\"language\":\"en\",\"id\":85,\"name\":\"M.A.S. Abdel Haleem\",\"source\":\"channel\"}]}}");
        _server.On("DELETE /v1/api/channels/c1/quran-translations/en", 200, "{\"success\":true,\"data\":{\"editions\":[{\"language\":\"en\",\"id\":20,\"name\":\"Saheeh International\",\"source\":\"platform\"}]}}");

        Assert.True((await _api.TranslationSettingsAsync("c1")).ViewerTitles);
        Assert.False((await _api.SetViewerTitlesAsync("c1", false)).ViewerTitles);
        var editions = await _api.QuranEditionsAsync("en");
        Assert.Equal("M.A.S. Abdel Haleem (Abdul Haleem)", editions[0].Label);
        Assert.Equal("Saheeh International", editions[1].Label);
        Assert.Equal(QuranEditionSource.Channel, Assert.Single(await _api.SetQuranEditionAsync("c1", "en", 85)).Source);
        Assert.Equal(QuranEditionSource.Platform, Assert.Single(await _api.ResetQuranEditionAsync("c1", "en")).Source);

        Assert.Equal("{\"viewerTitles\":false}", _server.Calls("PUT /v1/api/channels/c1/translation-settings")[0].Text);
        Assert.Equal("{\"id\":85}", _server.Calls("PUT /v1/api/channels/c1/quran-translations/en")[0].Text);
        Assert.Equal("language=en", _server.Calls("GET /v1/api/quran/translations")[0].Query.TrimStart('?'));
        // As on the web, the three writes go without the channelId header (an admin's would be refused with it)
        Assert.False(_server.Calls("PUT /v1/api/channels/c1/translation-settings")[0].Headers.ContainsKey("channelId"));
        Assert.False(_server.Calls("PUT /v1/api/channels/c1/quran-translations/en")[0].Headers.ContainsKey("channelId"));
        Assert.False(_server.Calls("DELETE /v1/api/channels/c1/quran-translations/en")[0].Headers.ContainsKey("channelId"));
        Assert.Equal("c1", _server.Calls("GET /v1/api/channels/c1/translation-settings")[0].Headers["channelId"]);
    }
}

public sealed class ProfileDraftTests
{
    private static readonly ProfileDraft Saved = new()
    {
        NameEn = "Noor", NameAr = "النور", Handle = "alnoor", Links = new[] { new ChannelLink("Site", "https://example.org") },
        ContactEmail = "a@b.co", Location = "Cairo",
    };

    [Fact]
    public void ChangesAreCountedAsTheWebCountsThem()
    {
        Assert.Empty(ProfileDraft.Changed(Saved, Saved with { NameEn = " Noor ", Location = "Cairo " }));
        // An emptied handle keeps the current one; "@alnoor" is the same handle
        Assert.Empty(ProfileDraft.Changed(Saved, Saved with { Handle = "" }));
        Assert.Empty(ProfileDraft.Changed(Saved, Saved with { Handle = " @alnoor" }));
        // Rows left empty are not links
        Assert.Empty(ProfileDraft.Changed(Saved, Saved with { Links = Saved.Links.Append(new ChannelLink(" ", "")).ToList() }));
        Assert.Equal(new[] { "nameAr", "handle", "links", "contactEmail", "defaultAllowDownloads" },
            ProfileDraft.Changed(Saved, Saved with { NameAr = "قناة", Handle = "noor", Links = Array.Empty<ChannelLink>(), ContactEmail = "", DefaultAllowDownloads = false }));
    }

    [Theory]
    [InlineData("Site", "https://example.org", true)]
    [InlineData("Site", "http://example.org/a?b=1", true)]
    [InlineData("", "https://example.org", false)]
    [InlineData("Site", "", false)]
    [InlineData("Site", "ftp://example.org", false)]
    [InlineData("Site", "t.me/noor", false)]
    [InlineData("Site", "/etc/passwd", false)]
    [InlineData("A title that is longer than fifty characters, which is the limit", "https://example.org", false)]
    public void ALinkNeedsATitleAndAWebAddress(string title, string url, bool valid)
    {
        Assert.Equal(valid, ProfileDraft.IsValidLink(new ChannelLink(title, url)));
        Assert.Equal(!valid, ProfileDraft.IsIncompleteLink(new ChannelLink(title, url)));
    }

    [Fact]
    public void AnEmptyRowIsNotIncompleteAndAnEmptyEmailIsFine()
    {
        Assert.False(ProfileDraft.IsIncompleteLink(new ChannelLink(" ", " ")));
        Assert.True(ProfileDraft.IsValidContactEmail(""));
        Assert.True(ProfileDraft.IsValidContactEmail(" noor@example.org "));
        Assert.False(ProfileDraft.IsValidContactEmail("noor@"));
        Assert.False(ProfileDraft.IsValidContactEmail("no or@example.org"));
    }

    [Theory]
    [InlineData("ab", "too_short")]
    [InlineData("@@ab", "too_short")]
    [InlineData("abcdefghijklmnopqrstuvwxyz12345", "too_long")]
    [InlineData("noor lessons", "invalid_characters")]
    [InlineData("-noor", "invalid_characters")]
    [InlineData("noor.", "invalid_characters")]
    [InlineData("نو", "too_short")]
    [InlineData("نور", "invalid_characters")]
    [InlineData("نورالهدى", "invalid_characters")]
    [InlineData("noor.lessons_1", null)]
    [InlineData(" @alnoor ", null)]
    public void TheHandleIsCheckedHereBeforeTheServer(string handle, string? problem) => Assert.Equal(problem, ChannelHandles.LocalProblem(handle));

    [Fact]
    public void TheEnglishNameIsNotTheArabicOne()
    {
        Assert.Equal("Noor", ChannelProfile.EnglishOf("قناة", new Dictionary<string, string> { ["en"] = " Noor " }));
        Assert.Equal("", ChannelProfile.EnglishOf("قناة النور", new Dictionary<string, string> { ["ar"] = "قناة النور" }));
        Assert.Equal("Noor", ChannelProfile.EnglishOf("Noor", new Dictionary<string, string>()));
    }
}

public sealed class ProfileViewModelTests
{
    /// <summary>The handle debounce, released by the test.</summary>
    private sealed class Pauses
    {
        private readonly List<TaskCompletionSource> _waiting = new();

        public Task Delay(TimeSpan _, CancellationToken token)
        {
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            token.Register(() => tcs.TrySetCanceled(token));
            _waiting.Add(tcs);
            return tcs.Task;
        }

        public int Count => _waiting.Count;

        public void ReleaseAll()
        {
            foreach (var t in _waiting.ToList()) t.TrySetResult();
            _waiting.Clear();
        }
    }

    private static async Task<(ProfileViewModel Vm, DemoStudioProfile Demo, StudioShellViewModel Shell, Pauses P)> LoadAsync(string language = "en", string featuresOff = "")
    {
        var transport = new DemoTransport(DemoTransport.FeaturesOff(featuresOff), language: language);
        var api = new StudioApiClient(transport);
        var shell = new StudioShellViewModel(new DemoAccounts(language), api, new FeaturesClient(transport));
        await shell.InitializeAsync();
        var demo = new DemoStudioProfile(language);
        var pauses = new Pauses();
        var vm = new ProfileViewModel(shell, demo, "alummahnow.link", () => language, pauses.Delay);
        await vm.LoadAsync();
        return (vm, demo, shell, pauses);
    }

    [Fact]
    public async Task EditingInEitherLanguageCountsThenDiscardPutsItBack()
    {
        var (vm, _, _, _) = await LoadAsync();
        Assert.Equal(ProfileLoad.Ready, vm.Load);
        Assert.Equal("Noor Channel", vm.Name);
        Assert.False(vm.IsDirty);
        Assert.Null(vm.FieldSuffixKey);

        vm.SetName("Noor Lessons");
        vm.EditLanguage = "ar";
        Assert.Equal("قناة النور", vm.Name);
        Assert.Equal("studio.language.ar", vm.FieldSuffixKey);
        vm.SetDescription("دروس أسبوعية");
        Assert.Equal(new[] { "nameEn", "descriptionAr" }, vm.Changed);

        vm.Discard();
        Assert.False(vm.IsDirty);
        Assert.Equal("قناة النور", vm.Name);
    }

    [Fact]
    public async Task WithEditModeOffNothingChanges()
    {
        var (vm, _, _, _) = await LoadAsync();
        vm.EditMode = false;
        vm.SetName("x");
        vm.SetHandle("someone");
        vm.AddLink();
        Assert.False(vm.IsDirty);
    }

    [Fact]
    public async Task TheHandleIsCheckedLocallyThenOnceTypingPauses()
    {
        var (vm, demo, _, p) = await LoadAsync();
        Assert.Equal(HandleState.Current, vm.HandleState);
        Assert.Equal("studio.profile.handleCurrent", vm.HandleStatusKey);

        vm.SetHandle("ab");
        Assert.Equal((HandleState.Unavailable, "studio.profile.handleTooShort"), (vm.HandleState, vm.HandleStatusKey));
        Assert.False(vm.CanSave);
        Assert.Equal(0, p.Count);

        vm.SetHandle("noo");
        vm.SetHandle("noor.l");
        vm.SetHandle("taken");
        Assert.Equal(HandleState.Checking, vm.HandleState);
        Assert.False(vm.CanSave);
        p.ReleaseAll();
        await ScreensSetup.Until(() => vm.HandleState != HandleState.Checking);
        // Only the last one typed is asked about
        Assert.Equal("taken", Assert.Single(demo.Asked));
        Assert.Equal("studio.profile.handleTaken", vm.HandleStatusKey);

        vm.SetHandle("@noor.lessons");
        p.ReleaseAll();
        await ScreensSetup.Until(() => vm.HandleState == HandleState.Available);
        Assert.True(vm.CanSave);

        vm.SetHandle("alnoor");
        Assert.Equal(HandleState.Current, vm.HandleState);
        Assert.False(vm.IsDirty);
    }

    [Fact]
    public async Task SaveSendsAChangedHandleOnlyAndShowsSaved()
    {
        var (vm, demo, _, p) = await LoadAsync();
        vm.SetName("  Noor Lessons ");
        await vm.SaveAsync();
        var first = demo.LastUpdate!;
        Assert.Null(first.Handle);
        Assert.Null(first.DefaultAllowDownloads);
        Assert.Equal("Noor Lessons", first.Name);
        Assert.Equal("Noor Lessons", first.NameLocalized!["en"]);
        Assert.Equal(2, first.Links!.Count);
        Assert.True(vm.JustSaved);
        Assert.False(vm.IsDirty);

        vm.SetHandle("noor.lessons");
        vm.SetDefaultAllowDownloads(false);
        Assert.False(vm.JustSaved);
        p.ReleaseAll();
        await ScreensSetup.Until(() => vm.HandleState == HandleState.Available);
        await vm.SaveAsync();
        Assert.Equal("noor.lessons", demo.LastUpdate!.Handle);
        Assert.False(demo.LastUpdate.DefaultAllowDownloads);
        Assert.Equal(HandleState.Current, vm.HandleState);
        Assert.EndsWith("alummahnow.link/@noor.lessons", vm.ChannelUrl);
    }

    [Fact]
    public async Task WithOfflineDownloadsOffItsDefaultIsNeitherCountedNorSent()
    {
        var (vm, demo, _, _) = await LoadAsync(featuresOff: UserFeatures.OfflineDownloads);
        Assert.False(vm.OfflineDownloadsOn);
        vm.SetDefaultAllowDownloads(false);
        Assert.False(vm.IsDirty);
        vm.SetLocation("Alexandria");
        await vm.SaveAsync();
        Assert.Null(demo.LastUpdate!.DefaultAllowDownloads);
    }

    [Fact]
    public async Task ARefusedSaveSaysWhyAndKeepsTheDraft()
    {
        var (vm, demo, _, _) = await LoadAsync();
        vm.SetLocation("Alexandria");
        demo.FailNextUpdate = StudioApiException.FromServer("PUT failed", 409, "handle_unavailable", reason: "taken");
        await vm.SaveAsync();
        Assert.Equal("studio.profile.handleTaken", vm.SaveErrorKey);
        Assert.True(vm.IsDirty);
        vm.SetLocation("Giza");
        Assert.Null(vm.SaveErrorKey);
    }

    [Fact]
    public async Task ProblemsBlockSaving()
    {
        var (vm, _, _, _) = await LoadAsync();
        vm.SetContactEmail("noor@");
        Assert.True(vm.EmailInvalid);
        Assert.False(vm.CanSave);
        vm.SetContactEmail("");
        Assert.True(vm.CanSave);

        vm.AddLink();
        // An empty row is fine (it is dropped)
        Assert.True(vm.CanSave);
        vm.SetLink(2, "Telegram", "t.me/noor");
        Assert.True(vm.LinksInvalid);
        Assert.False(vm.CanSave);
        vm.SetLink(2, "Telegram", "https://t.me/noor");
        Assert.True(vm.CanSave);

        // One language's name is enough; the other is required only while the first is empty
        vm.SetName("");
        Assert.False(vm.NameRequired);
        Assert.True(vm.CanSave);
        vm.EditLanguage = "ar";
        Assert.True(vm.NameRequired);
        vm.SetName(" ");
        Assert.False(vm.CanSave);
    }

    [Fact]
    public async Task AtMostTenLinks()
    {
        var (vm, _, _, _) = await LoadAsync();
        for (var i = 0; i < 12; i++) vm.AddLink();
        Assert.Equal(ProfileDraft.MaxLinks, vm.Draft!.Links.Count);
        Assert.False(vm.CanAddLink);
        vm.RemoveLink(0);
        Assert.True(vm.CanAddLink);
        Assert.Equal("Live stream schedule", vm.Draft.Links[0].Title);
    }

    [Fact]
    public async Task PicturesUploadAndRemoveAfterTheConfirmation()
    {
        var (vm, demo, _, _) = await LoadAsync();
        await vm.UploadImageAsync(ChannelImageKind.Cover, new byte[] { 0xFF, 0xD8, 0xFF, 0xD9 }, "cover.jpg");
        Assert.StartsWith("file://", vm.Saved!.CoverUrl);
        Assert.Equal(vm.Saved.CoverUrl, vm.Draft!.CoverUrl);
        Assert.Null(vm.CoverPreview);
        Assert.False(vm.UploadingCover);

        var asked = new List<string>();
        vm.Confirm = (key, _) =>
        {
            asked.Add(key);
            return Task.FromResult(false);
        };
        await vm.RemoveImageAsync(ChannelImageKind.Cover);
        Assert.NotEqual("", vm.Saved.CoverUrl);
        vm.Confirm = (_, _) => Task.FromResult(true);
        await vm.RemoveImageAsync(ChannelImageKind.Cover);
        Assert.Equal("", vm.Saved.CoverUrl);
        Assert.Equal("", demo.LastUpdate!.CoverUrl);
        Assert.Null(demo.LastUpdate.Name);
        Assert.Equal("studio.profile.removeImage", Assert.Single(asked));
    }

    [Fact]
    public async Task AnAdminSeesTheHandleButCannotChangeIt()
    {
        var accounts = new FakeAccounts();
        accounts.Saved.Add(new StudioAccount("u1", null, "A", null, null, false));
        accounts.ActiveId = "u1";
        var t = new FakeTransport();
        t.Responses["get_ChannelAccessList"] = _ => FakeTransport.Json(new
        {
            data = new object[]
            {
                new { id = "demo-c1", userId = "u1", name = "Noor Channel", isMain = true, role = "admin", capabilities = new[] { "channel.edit" } },
                new { id = "c2", userId = "u1", name = "Media", isMain = false, role = "editor", capabilities = new[] { "video.upload" } },
            },
        });
        var shell = new StudioShellViewModel(accounts, new StudioApiClient(t));
        await shell.InitializeAsync();
        var demo = new DemoStudioProfile("en");
        var vm = new ProfileViewModel(shell, demo, "alummahnow.link", () => "en", (_, _) => Task.CompletedTask);
        var pages = new StudioPages(shell, new AnalyticsViewModel(shell, new StudioApiClient(t)), StudioPages.Customization);
        await vm.LoadAsync();
        Assert.True(vm.HandleLocked);
        Assert.True(pages.IsVisible(StudioPages.Customization));
        vm.SetHandle("someone");
        Assert.Equal("alnoor", vm.Draft!.Handle);
        vm.SetLocation("Giza");
        await vm.SaveAsync();
        Assert.Null(demo.LastUpdate!.Handle);

        // A role without channel.edit has no Customization
        shell.SelectChannel(shell.Channels.Single(c => c.Id == "c2"));
        Assert.False(pages.IsVisible(StudioPages.Customization));
        Assert.NotEqual(StudioPages.Customization, pages.Current);
    }

    [Fact]
    public async Task RefreshingTheChannelsAfterASaveKeepsEveryPagesState()
    {
        var (_, _, shell, _) = await LoadAsync();
        var raised = 0;
        shell.ChannelChanged += (_, _) => raised++;
        var before = shell.ActiveChannel;
        await shell.RefreshChannelsAsync();
        Assert.Equal(0, raised);
        Assert.Equal(before!.Id, shell.ActiveChannel!.Id);
        Assert.Equal(ShellState.Ready, shell.State);
    }

    [Fact]
    public async Task TranslationSettingsListTheLanguagesButArabicAndSaveEach()
    {
        var (vm, _, _, _) = await LoadAsync();
        var t = vm.Translation;
        await t.LoadAsync();
        Assert.True(t.IsVisible);
        Assert.True(t.Settings!.ViewerTitles);
        var rows = t.Rows!;
        Assert.Equal(new[] { "en", "ur" }, rows.Select(r => r.Language));
        await ScreensSetup.Until(() => rows.All(r => r.Editions != null));
        var en = rows[0];
        Assert.True(en.CanPick);
        Assert.False(en.CanReset);
        // Picking the one it has, or one that is not offered, stores nothing
        await en.PickAsync(en.Id);
        await en.PickAsync(0);
        Assert.Null(en.NoteKey);
        await en.PickAsync(85);
        Assert.Equal(85, en.Picked);
        Assert.Equal((QuranEditionSource.Channel, 85L, "studio.translation.saved"), (en.Source, en.Id, en.NoteKey));
        Assert.True(en.CanReset);
        await en.ResetAsync();
        Assert.Equal(QuranEditionSource.Default, en.Source);

        Assert.DoesNotContain("ar", t.Addable);
        Assert.DoesNotContain("en", t.Addable);
        t.AddLanguage("fr");
        var fr = rows.Last();
        Assert.Equal("fr", fr.Language);
        await ScreensSetup.Until(() => fr.Editions != null);
        // None is chosen for a language just added until the creator picks one
        Assert.Equal((0L, 0L), (fr.Picked, fr.Id));
        await fr.PickAsync(31);
        Assert.Equal((QuranEditionSource.Channel, 31L), (fr.Source, fr.Id));
        Assert.DoesNotContain("fr", t.Addable);

        await t.SetViewerTitlesAsync(false);
        Assert.False(t.Settings!.ViewerTitles);
    }

    [Fact]
    public async Task AnEditionThatIsNotStoredGoesBackToTheOneItHad()
    {
        var (vm, demo, _, _) = await LoadAsync();
        await vm.Translation.LoadAsync();
        var en = vm.Translation.Rows![0];
        await ScreensSetup.Until(() => en.Editions != null);
        var had = en.Id;
        foreach (var (code, note) in new[] { ("quran_unavailable", "studio.translation.unavailable"), ("internal", "studio.translation.failed") })
        {
            demo.FailNextUpdate = StudioApiException.FromServer("PUT failed", 503, code);
            await en.PickAsync(85);
            Assert.Equal((had, had, note, true), (en.Picked, en.Id, en.NoteKey, en.NoteIsError));
            Assert.True(en.CanPick);
        }
    }

    [Fact]
    public async Task WithBothTranslationFeaturesOffThereIsNoCard()
    {
        var (vm, _, _, _) = await LoadAsync(featuresOff: UserFeatures.ViewerTranslatedTitles + "," + UserFeatures.QuranEditions);
        await vm.Translation.LoadAsync();
        Assert.False(vm.Translation.IsVisible);
        Assert.Null(vm.Translation.Settings);
        Assert.Null(vm.Translation.Rows);
    }
}

public sealed class ImageCropTests
{
    [Fact]
    public void ThePictureStartsCentredAndCoveringTheFrame()
    {
        var crop = new ImageCropViewModel(ChannelImageKind.Avatar, "me.png", 1600, 900, 320, 320);
        Assert.Equal(320.0 / 900, crop.Scale, 9);
        var r = crop.Source();
        Assert.Equal((350.0, 0.0, 900.0, 900.0), (Math.Round(r.X, 6), Math.Round(r.Y, 6), Math.Round(r.Width, 6), Math.Round(r.Height, 6)));
        Assert.Equal("me.jpg", crop.OutputName);
    }

    [Fact]
    public void MovingStopsAtTheEdgesAndZoomKeepsTheCentre()
    {
        var crop = new ImageCropViewModel(ChannelImageKind.Avatar, "me.png", 1600, 900, 320, 320);
        // Not wider than the frame vertically: no room to move up or down at zoom 1
        Assert.True(crop.Key("Up", shift: false));
        Assert.Equal(0, crop.OffsetY);
        crop.Move(-1000, 0);
        var max = ((1600 * crop.Scale) - 320) / 2;
        Assert.Equal(-max, crop.OffsetX, 9);
        Assert.Equal(0, crop.Source().X + crop.Source().Width - 1600, 6);

        crop.Reset();
        crop.Move(-20, 0);
        crop.ZoomTo(2);
        Assert.Equal(-40, crop.OffsetX, 9);
        crop.ZoomTo(9);
        Assert.Equal(CropGeometry.MaxZoom, crop.Zoom);
        crop.Wheel(+1);
        Assert.Equal(3.9, crop.Zoom, 9);
        Assert.True(crop.Key("0", shift: false));
        Assert.Equal((1.0, 0.0, 0.0), (crop.Zoom, crop.OffsetX, crop.OffsetY));
        Assert.True(crop.Key("Left", shift: true));
        Assert.Equal(CropGeometry.KeyStepLarge, crop.OffsetX, 9);
        Assert.False(crop.Key("a", shift: false));
    }

    [Fact]
    public void TheBannerIsFourToOneAndTheSourceKeepsTheOutputsShape()
    {
        var crop = new ImageCropViewModel(ChannelImageKind.Cover, "banner.webp", 3000, 2000, 640, 160);
        Assert.Equal((2560, 640, false), (crop.Spec.OutputWidth, crop.Spec.OutputHeight, crop.Spec.Round));
        var r = crop.Source();
        Assert.Equal(4.0, r.Width / r.Height, 9);
        // A frame a pixel off is trimmed around its centre, never squeezed
        var odd = CropGeometry.FitAspect(new CropRect(10, 10, 401, 400), 1);
        Assert.Equal((10.5, 10.0, 400.0, 400.0), (odd.X, odd.Y, odd.Width, odd.Height));
        var tall = CropGeometry.FitAspect(new CropRect(0, 0, 400, 101), 4);
        Assert.Equal((0.0, 0.5, 400.0, 100.0), (tall.X, tall.Y, tall.Width, tall.Height));
    }
}
