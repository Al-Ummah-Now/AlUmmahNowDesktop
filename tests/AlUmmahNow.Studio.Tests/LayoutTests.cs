using System.Text.Json;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Customization;
using AlUmmahNow.Studio.Demo;
using AlUmmahNow.Studio.Shell;
using Xunit;
using T = AlUmmahNow.CoreBridge.Studio.ChannelSectionTypes;

namespace AlUmmahNow.Studio.Tests;

public sealed class LayoutClientTests : IDisposable
{
    private readonly FakeHttpServer _server = new();
    private readonly StudioHttpClient _http;
    private readonly StudioLayoutClient _api;

    public LayoutClientTests()
    {
        _http = new StudioHttpClient(new Uri(_server.BaseUri, "v1"), _ => Task.FromResult("tok"), "AlUmmahNowStudio/test", "en");
        _api = new StudioLayoutClient(_http);
    }

    public void Dispose()
    {
        _http.Dispose();
        _server.Dispose();
    }

    [Fact]
    public async Task PopulatedSectionsReadTheirIdsAndContent()
    {
        _server.On("GET /v1/api/channels/c1/sections/populated", 200, """
            {"success":true,"data":{"sections":[
              {"id":"s1","type":"featured_videos","title":"Start here","titleLocalized":{"ar":"ابدأ من هنا"},"position":2,
               "content":{"videoIds":["v1","v2"]},"populatedContent":{"videos":[{"id":"v1","title":"One","titleLocalized":{"ar":"واحد"},"thumbnailUrl":"https://cdn/1.jpg"}]}},
              {"id":"s2","type":"channel_spotlight","title":"channel_spotlight section","position":0,"trailerVideoId":"v9",
               "populatedContent":{"spotlight":{"trailer":{"id":"v9","title":"Trailer"}}}},
              {"id":"s3","type":"featured_channels","title":"Scholars","position":1,"content":{"channelIds":["x1"]},
               "populatedContent":{"channels":[{"id":"x1","name":"Al-Huda","handle":"alhuda","avatarUrl":"https://cdn/a.jpg"}]}},
              {"id":"s4","type":"liked_videos","title":"liked_videos section","position":3,"itemCount":8,"isEmpty":true,"emptyHint":"consentMissing"}
            ]}}
            """);
        var list = await _api.SectionsAsync("c1", "ar");
        Assert.Equal(4, list.Count);
        Assert.Equal(new[] { "v1", "v2" }, list[0].VideoIds);
        Assert.Equal("واحد", Assert.Single(list[0].Videos).Label);
        Assert.Equal("ابدأ من هنا", list[0].TitleIn("ar"));
        Assert.Equal("Start here", list[0].TitleIn("en"));
        Assert.Equal("v9", list[1].TrailerVideoId);
        Assert.Equal("Trailer", list[1].Trailer!.Label);
        Assert.Null(list[1].Returning);
        var channel = Assert.Single(list[2].Channels);
        Assert.True(channel.Round);
        Assert.Equal("@alhuda", channel.Subtitle);
        Assert.True(list[3].IsHidden);
        Assert.Equal(8, list[3].ItemCount);
        Assert.Equal("c1", _server.Requests.Single().Headers["channelId"]);
    }

    [Fact]
    public async Task ANewSectionSendsItsTypeAndAChangeNeverDoes()
    {
        _server.On("POST /v1/api/channels/c1/sections", 201, "{\"success\":true,\"data\":{\"section\":{\"id\":\"s9\",\"type\":\"shorts\",\"title\":\"shorts section\",\"sort\":\"popular\"}}}");
        _server.On("PUT /v1/api/channels/c1/sections/s2", 200, "{\"success\":true,\"data\":{\"id\":\"s2\",\"type\":\"channel_spotlight\",\"title\":\"t\"}}");
        var created = await _api.CreateSectionAsync("c1", new SectionInput { Type = T.Shorts, Title = "shorts section", Sort = "popular", ItemCount = 8 }, "en");
        Assert.Equal("s9", created.Id);
        Assert.Equal("popular", created.Sort);
        Assert.Equal("{\"type\":\"shorts\",\"title\":\"shorts section\",\"sort\":\"popular\",\"itemCount\":8}", _server.Calls("POST /v1/api/channels/c1/sections")[0].Text);

        // An edited spotlight clears what it no longer has with null
        await _api.UpdateSectionAsync("c1", "s2", new SectionInput { Type = T.Spotlight, Title = "t", SendSpotlight = true, ReturningVideoId = "v3" }, "en");
        Assert.Equal("{\"title\":\"t\",\"trailerVideoId\":null,\"returningVideoId\":\"v3\"}", _server.Calls("PUT /v1/api/channels/c1/sections/s2")[0].Text);
    }

    [Fact]
    public void ANewSpotlightLeavesOutWhatItHasNot()
    {
        var json = new SectionInput { Type = T.Spotlight, Title = "x", SendSpotlight = true, TrailerVideoId = "v1" }.ToJson(create: true);
        Assert.Equal("{\"type\":\"channel_spotlight\",\"title\":\"x\",\"trailerVideoId\":\"v1\"}", json);
        var consent = new SectionInput { Type = T.LikedVideos, Title = "x", ItemCount = 12, Consent = true, PlaylistIds = new[] { "p1" } }.ToJson(create: false);
        Assert.Equal("{\"title\":\"x\",\"playlistIds\":[\"p1\"],\"itemCount\":12,\"consent\":true}", consent);
    }

    [Fact]
    public async Task ReorderDeleteAndTabsUseTheWebsRoutes()
    {
        _server.On("PATCH /v1/api/channels/c1/sections/reorder", 200, "{\"success\":true}");
        _server.On("DELETE /v1/api/channels/c1/sections/s1", 200, "{\"success\":true}");
        _server.On("GET /v1/api/channels/c1/tabs", 200, """
            {"defaultTab":"videos","tabs":[{"id":"videos","name":"Videos","nameLocalized":{"ar":"المرئيات"},"visible":true,"position":1},
             {"id":"home","name":"Home","visible":true,"position":0},{"id":"shorts","name":"Shorts","visible":false,"position":2}]}
            """);
        _server.On("PUT /v1/api/channels/c1/tabs", 200, "{\"success\":true,\"result\":{\"config\":{\"defaultTab\":\"home\",\"tabs\":[{\"id\":\"home\",\"visible\":true,\"position\":0}]}}}");

        await _api.ReorderSectionsAsync("c1", new[] { "s2", "s1" });
        Assert.Equal("{\"sectionIds\":[\"s2\",\"s1\"]}", _server.Calls("PATCH /v1/api/channels/c1/sections/reorder")[0].Text);
        await _api.DeleteSectionAsync("c1", "s1");
        Assert.Single(_server.Calls("DELETE /v1/api/channels/c1/sections/s1"));

        var tabs = await _api.TabsAsync("c1");
        Assert.Equal("videos", tabs.DefaultTab);
        Assert.Equal(new[] { "home", "videos", "shorts" }, tabs.Tabs.Select(t => t.Id));
        Assert.Equal("المرئيات", tabs.Tabs[1].NameIn("ar"));
        Assert.Equal("Home", tabs.Tabs[0].NameIn("ar"));
        Assert.False(tabs.Tabs[2].Visible);

        var saved = await _api.SaveTabsAsync("c1", "home", new[] { tabs.Tabs[0], tabs.Tabs[2].With(visible: true) });
        Assert.Equal("{\"defaultTab\":\"home\",\"tabs\":[{\"id\":\"home\",\"visible\":true,\"position\":0},{\"id\":\"shorts\",\"visible\":true,\"position\":1}]}",
            _server.Calls("PUT /v1/api/channels/c1/tabs")[0].Text);
        Assert.Equal("home", Assert.Single(saved.Tabs).Id);
    }

    [Fact]
    public async Task PickerListsShowWhatVisitorsCanSee()
    {
        _server.On("GET /v1/api/channels/c1/videos", 200, """
            {"data":[{"id":"v1","title":"Ready"},{"id":"v2","title":"Private","isPublic":false},{"id":"v3","title":"Encoding","uploadStatus":"processing"},
                     {"id":"v4","title":"Gone","isDeleted":true}],"pagination":{"nextCursor":"abc"}}
            """);
        _server.On("GET /v1/api/channels/c1/playlists", 200, "{\"success\":true,\"data\":{\"playlists\":[{\"id\":\"p1\",\"name\":\"Tafsir\",\"cover\":{\"thumbnailUrl\":\"https://cdn/p.jpg\"}},{\"id\":\"p2\",\"name\":\"Draft\",\"isPublic\":false}]}}");
        var videos = await _api.ChannelVideosAsync("c1", null, "en");
        Assert.Equal("v1", Assert.Single(videos.Items).Id);
        Assert.Equal("abc", videos.Next);
        Assert.Equal("limit=30&sort=latest", _server.Calls("GET /v1/api/channels/c1/videos")[0].Query.TrimStart('?'));
        await _api.ChannelVideosAsync("c1", "abc", "en");
        Assert.Contains("cursor=abc", _server.Calls("GET /v1/api/channels/c1/videos")[1].Query);

        var playlists = await _api.ChannelPlaylistsAsync("c1", null, "en");
        var p = Assert.Single(playlists.Items);
        Assert.Equal("https://cdn/p.jpg", p.ThumbnailUrl);
        Assert.Null(playlists.Next);
    }

    [Fact]
    public async Task SuggestionsAndAPastedVideo()
    {
        _server.On("GET /v1/api/search/suggestions", 200, "[{\"id\":\"x1\",\"text\":\"Al-Huda\",\"subtitle\":\"@alhuda\"},{\"text\":\"no id\"}]");
        _server.On("GET /v1/api/videos/v1", 200, "{\"success\":true,\"data\":{\"video\":{\"id\":\"v1\",\"title\":\"One\",\"channelId\":\"c1\",\"isPublic\":true}}}");
        _server.On("GET /v1/api/videos/v404", 404, "{\"success\":false,\"error\":{\"code\":\"not_found\"}}");

        var found = await _api.SuggestAsync("al", "channel", null, 20, 0);
        var x = Assert.Single(found);
        Assert.True(x.Round);
        var seen = _server.Calls("GET /v1/api/search/suggestions")[0];
        Assert.Equal("q=al&limit=20&types=channel", seen.Query.TrimStart('?'));
        Assert.False(seen.Headers.ContainsKey("channelId"));
        await _api.SuggestAsync("tafsir", "video", "c1", 10, 20);
        Assert.Equal("q=tafsir&limit=10&types=video&offset=20&channelId=c1", _server.Calls("GET /v1/api/search/suggestions")[1].Query.TrimStart('?'));

        var video = await _api.VideoAsync("v1", "en");
        Assert.True(video!.IsPublic);
        Assert.Equal("c1", video.ChannelId);
        Assert.Equal("for=edit", _server.Calls("GET /v1/api/videos/v1")[0].Query.TrimStart('?'));
        Assert.Null(await _api.VideoAsync("v404", "en"));
    }
}

public sealed class SectionRulesTests
{
    private static ChannelSection S(string type, string? sort = null, string? live = null) => new() { Id = type + sort + live, Type = type, Sort = sort, LiveFilter = live };

    [Fact]
    public void ThirteenTypesInFourGroupsWithTwoLiveCards()
    {
        var types = SectionRules.Groups.SelectMany(g => g.Types).ToList();
        Assert.Equal(13, types.Count);
        Assert.Equal(T.All.OrderBy(t => t), types.OrderBy(t => t));
        Assert.Equal(new[] { "videos", "playlists", "channels", "community" }, SectionRules.Groups.Select(g => g.Id));
        var cards = SectionRules.Groups.SelectMany(g => SectionRules.Cards(g.Types)).ToList();
        Assert.Equal(14, cards.Count);
        Assert.Contains(cards, c => c.Key == "live_streams_past");
    }

    [Fact]
    public void ShortsStayOpenAsPopularUntilBothOrdersExist()
    {
        var card = new SectionCard(T.Shorts);
        var none = SectionRules.Availability(card, Array.Empty<ChannelSection>());
        Assert.True(none.Available);
        Assert.Equal("latest", none.Preset.Sort);
        var one = SectionRules.Availability(card, new[] { S(T.Shorts, "latest") });
        Assert.Equal("popular", one.Preset.Sort);
        Assert.Equal("shorts_popular", one.Preset.Key);
        Assert.False(SectionRules.Availability(card, new[] { S(T.Shorts, "latest"), S(T.Shorts, "popular") }).Available);

        // Live streams: one of each filter; featured videos, any number
        var past = new SectionCard(T.LiveStreams, LiveFilter: "past");
        Assert.True(SectionRules.Availability(past, new[] { S(T.LiveStreams, live: "live_and_upcoming") }).Available);
        Assert.False(SectionRules.Availability(past, new[] { S(T.LiveStreams, live: "past") }).Available);
        Assert.True(SectionRules.Availability(new SectionCard(T.FeaturedVideos), Enumerable.Range(0, 5).Select(_ => S(T.FeaturedVideos))).Available);
        Assert.False(SectionRules.Availability(new SectionCard(T.Spotlight), new[] { S(T.Spotlight) }).Available);
    }

    [Theory]
    [InlineData(null, "Latest")]
    [InlineData("  ", "Latest")]
    [InlineData("recent_uploads section", "Latest")]
    [InlineData("Our talks ", "Our talks")]
    [InlineData("Recent uploads section", "Recent uploads section")]
    public void GeneratedTitlesShowTheDefault(string? title, string shown) => Assert.Equal(shown, SectionRules.ResolveTitle(title, "Latest"));

    [Theory]
    [InlineData("abc123XYZ", "abc123XYZ")]
    [InlineData("https://alummahnow.com/video?vid=v_12345", "v_12345")]
    [InlineData("https://alummahnow.com/watch?v=abcd1234&t=30", "abcd1234")]
    [InlineData("https://alummahnow.com/watch?v=abcd1234&v=other999", "abcd1234")]
    [InlineData("https://alummahnow.com/video/abcd-1234", "abcd-1234")]
    [InlineData("https://alummahnow.com/ar/shorts/abcd1234?x=1", "abcd1234")]
    [InlineData("https://alummahnow.com/video?vid=<bad>", null)]
    [InlineData("https://alummahnow.com/channel/abcd1234", null)]
    [InlineData("ftp://alummahnow.com/video/abcd1234", null)]
    [InlineData("a b", null)]
    [InlineData("", null)]
    public void APastedLinkGivesItsVideoId(string input, string? id) => Assert.Equal(id, SectionRules.ExtractVideoId(input));

    [Fact]
    public void ErrorsAndSummaries()
    {
        Assert.Equal("studio.sections.error.section_type_limit", SectionRules.ErrorKey(StudioApiException.FromServer("x", 400, "section_type_limit")));
        Assert.Equal("studio.sections.error.forbidden", SectionRules.ErrorKey(StudioApiException.FromServer("x", 403, null)));
        Assert.Equal("studio.sections.error.generic", SectionRules.ErrorKey(StudioApiException.FromServer("x", 500, "boom")));

        Assert.Equal(("studio.sections.videosCount", 2), SectionRules.Summary(new ChannelSection { VideoIds = new[] { "a", "b" } }));
        Assert.Equal(("studio.sections.videosCount", 1), SectionRules.Summary(new ChannelSection { ReturningVideoId = "a" }));
        Assert.Equal(("studio.sections.playlistsCount", 1), SectionRules.Summary(new ChannelSection { PlaylistId = "p" }));
        Assert.Equal(("studio.sections.channelsCount", 3), SectionRules.Summary(new ChannelSection { ChannelIds = new[] { "a", "b", "c" } }));
        Assert.Equal(("studio.sections.automaticContent", 0), SectionRules.Summary(new ChannelSection()));
        Assert.True(SectionRules.IsPinned(S(T.Spotlight)));
    }
}

public sealed class LayoutViewModelTests
{
    private static readonly Func<TimeSpan, CancellationToken, Task> Now = (_, _) => Task.CompletedTask;

    /// <summary>Notes stay until a test lets them go.</summary>
    private static Task Never(TimeSpan _, CancellationToken token) => Task.Delay(Timeout.Infinite, token);

    private static async Task<(LayoutViewModel Vm, DemoStudioLayout Demo, StudioShellViewModel Shell)> LoadAsync(string language = "en")
    {
        var transport = new DemoTransport(DemoTransport.FeaturesOff(""), language: language);
        var shell = new StudioShellViewModel(new DemoAccounts(language), new StudioApiClient(transport), new FeaturesClient(transport));
        await shell.InitializeAsync();
        var demo = new DemoStudioLayout(language);
        var vm = new LayoutViewModel(shell, demo, "alummahnow.link", () => language, Never);
        vm.IsShown = true;
        await LayoutScenes.UntilAsync(() => vm.Sections.Load == LayoutLoad.Ready);
        return (vm, demo, shell);
    }

    [Fact]
    public async Task SectionsLoadOnlyWhenShownWithTheSpotlightFirst()
    {
        var transport = new DemoTransport(DemoTransport.FeaturesOff(""), language: "en");
        var shell = new StudioShellViewModel(new DemoAccounts("en"), new StudioApiClient(transport), new FeaturesClient(transport));
        await shell.InitializeAsync();
        var vm = new LayoutViewModel(shell, new DemoStudioLayout("en"), "alummahnow.link", () => "en", Never);
        Assert.Equal(LayoutLoad.Loading, vm.Sections.Load);
        Assert.Empty(vm.Sections.Sections);
        vm.IsShown = true;
        Assert.True(await LayoutScenes.UntilAsync(() => vm.Sections.Load == LayoutLoad.Ready));
        Assert.Equal(T.Spotlight, vm.Sections.Sections[0].Type);
        Assert.Equal(7, vm.Sections.Sections.Count);
        Assert.Contains("alnoor", vm.PreviewUrl);
        Assert.True(vm.Sections.CanGrantConsent);
    }

    [Fact]
    public async Task MovingNeverPassesTheSpotlightAndPublishSendsTheOrder()
    {
        var (vm, demo, _) = await LoadAsync();
        var s = vm.Sections;
        Assert.False(s.CanMove(0, 1));
        Assert.False(s.CanMove(1, -1));
        Assert.True(s.CanMove(1, 1));
        Assert.True(LayoutScenes.Moved(s));
        Assert.Equal("s-series", s.Sections[2].Id);
        await s.PublishAsync();
        Assert.False(s.HasChanges);
        Assert.Equal(new[] { "s-spotlight", "s-latest", "s-series", "s-start", "s-scholars", "s-posts", "s-liked" }, demo.LastOrder);
        Assert.Equal("studio.sections.published", s.NoteKey);

        s.Move(3, 1);
        demo.FailNext = StudioApiException.FromServer("down", 503, null);
        await s.PublishAsync();
        Assert.True(s.HasChanges);
        Assert.Equal("studio.sections.publishFailed", s.ErrorKey);
    }

    [Fact]
    public async Task DeletingAsksFirst()
    {
        var (vm, _, _) = await LoadAsync();
        var s = vm.Sections;
        var asked = new List<string>();
        s.Confirm = (key, _) =>
        {
            asked.Add(key);
            return Task.FromResult(asked.Count > 1);
        };
        var posts = s.Sections.Single(x => x.Id == "s-posts");
        await s.DeleteAsync(posts);
        Assert.Contains(posts, s.Sections);
        await s.DeleteAsync(posts);
        Assert.DoesNotContain(posts, s.Sections);
        Assert.Equal(new[] { "studio.sections.confirmDelete", "studio.sections.confirmDelete" }, asked);
        Assert.Equal("studio.sections.deleted", s.NoteKey);
    }

    [Fact]
    public async Task TheCardsKnowWhatIsAlreadyOnThePage()
    {
        var (vm, _, _) = await LoadAsync();
        var choices = vm.Sections.Choices().SelectMany(g => g.Choices).ToList();
        Assert.False(choices.Single(c => c.Card.Type == T.Spotlight).Available);
        Assert.False(choices.Single(c => c.Card.Type == T.RecentUploads).Available);
        Assert.True(choices.Single(c => c.Card.Type == T.FeaturedVideos).Available);
        Assert.True(choices.Single(c => c.Card.Key == "live_streams_past").Available);
        Assert.Null(vm.Sections.NewForm(choices.Single(c => c.Card.Type == T.Spotlight)));
    }

    [Fact]
    public async Task ATitleAndAPickAreRequiredWhereTheWebRequiresThem()
    {
        var (vm, demo, _) = await LoadAsync();
        var s = vm.Sections;
        var form = s.NewForm(s.Choices().SelectMany(g => g.Choices).Single(c => c.Card.Type == T.MultiplePlaylists))!;
        Assert.True(form.NeedsTitle);
        Assert.True(await LayoutScenes.ErrorsAsync(s, form));
        Assert.Null(demo.LastInput);

        // The problems follow the edits once Save found them
        form.Title = "Our lessons";
        Assert.Null(form.ErrorOf("title"));
        form.Title = "<b>";
        Assert.Equal("studio.sections.form.titleInvalidChars", form.ErrorOf("title"));
        form.Title = new string('x', 101);
        Assert.Equal("studio.sections.form.titleTooLong", form.ErrorOf("title"));
        form.Title = "Our lessons";
        form.Playlists!.Toggle(form.Playlists.Options[2]);
        Assert.Null(form.ErrorOf("playlists"));

        Assert.True(await s.SubmitAsync(form));
        Assert.Equal(new[] { "demo-p3" }, demo.LastInput!.PlaylistIds);
        Assert.Equal("Our lessons", demo.LastInput.Title);
        Assert.Equal(8, s.Sections.Count);
        Assert.Equal("studio.sections.created", s.NoteKey);
    }

    [Fact]
    public async Task AnUnsetTitleIsSentAsTheTypesDefault()
    {
        var (vm, demo, _) = await LoadAsync();
        var s = vm.Sections;
        var form = s.NewForm(s.Choices().SelectMany(g => g.Choices).Single(c => c.Card.Type == T.Shorts))!;
        Assert.Equal("shorts", form.LabelKey);
        Assert.True(form.ShortsSortEnabled);
        form.ShortsSort = "popular";
        Assert.Equal("shorts_popular", form.LabelKey);
        form.ItemCount = 8;
        Assert.True(await s.SubmitAsync(form));
        Assert.Equal("shorts section", demo.LastInput!.Title);
        Assert.Equal("popular", demo.LastInput.Sort);
        Assert.Equal(8, demo.LastInput.ItemCount);

        // Latest Shorts can still be added; the edited section keeps its order
        var again = s.Choices().SelectMany(g => g.Choices).Single(c => c.Card.Type == T.Shorts);
        Assert.Equal("latest", again.Preset.Sort);
        var edit = s.EditForm(s.Sections.Last())!;
        Assert.False(edit.ShortsSortEnabled);
        Assert.Equal("popular", edit.ShortsSort);
        Assert.Equal("studio.sections.form.saveSection", edit.SubmitKey);
    }

    [Fact]
    public async Task CommunityPostsCountOnlyTheLatest()
    {
        var (vm, demo, _) = await LoadAsync();
        var form = vm.Sections.EditForm(vm.Sections.Sections.Single(x => x.Id == "s-posts"))!;
        Assert.Equal(new[] { 1, 2, 3, 4, 5, 6 }, form.CountChoices);
        Assert.Equal("studio.sections.form.postCount", form.CountLabelKey);
        Assert.True(form.ShowsCount);
        form.PostMode = "pinned";
        Assert.False(form.ShowsCount);
        Assert.True(await vm.Sections.SubmitAsync(form));
        Assert.Equal("pinned", demo.LastInput!.PostMode);
        Assert.Null(demo.LastInput.ItemCount);
        Assert.Equal("studio.sections.updated", vm.Sections.NoteKey);
    }

    [Fact]
    public async Task PrivateDataNeedsTheOwnersConsent()
    {
        var (vm, demo, _) = await LoadAsync();
        var s = vm.Sections;
        var form = s.NewForm(s.Choices().SelectMany(g => g.Choices).Single(c => c.Card.Type == T.SubscribedChannels))!;
        Assert.True(form.NeedsConsent);
        Assert.Equal("studio.sections.form.consentSubscriptions", form.ConsentTextKey);
        Assert.False(await s.SubmitAsync(form));
        Assert.Equal("studio.sections.form.consentRequired", form.ErrorOf("consent"));
        form.Consent = true;
        Assert.Null(form.ErrorOf("consent"));
        Assert.True(await s.SubmitAsync(form));
        Assert.True(demo.LastInput!.Consent);

        // Editing the liked videos: consent is sent only when it changes
        var liked = s.EditForm(s.Sections.Single(x => x.Type == T.LikedVideos))!;
        Assert.True(liked.Validate());
        Assert.Null(liked.Build().Consent);
        liked.Consent = true;
        Assert.True(liked.Build().Consent);
    }

    [Fact]
    public async Task ARejectedSaveSaysWhyInTheViewersLanguage()
    {
        var (vm, demo, _) = await LoadAsync();
        var s = vm.Sections;
        var form = s.NewForm(s.Choices().SelectMany(g => g.Choices).Single(c => c.Card.Type == T.CreatedPlaylists))!;
        demo.FailNext = StudioApiException.FromServer("limit", 400, "section_limit");
        Assert.False(await s.SubmitAsync(form));
        Assert.Equal("studio.sections.error.section_limit", form.ServerErrorKey);
        Assert.False(form.IsSaving);
        Assert.Equal(7, s.Sections.Count);
    }

    [Fact]
    public async Task AFullPageOffersNoMoreSections()
    {
        var (vm, _, _) = await LoadAsync();
        var s = vm.Sections;
        for (var i = 0; s.CanAdd; i++)
        {
            var form = s.NewForm(s.Choices().SelectMany(g => g.Choices).Single(c => c.Card.Type == T.FeaturedVideos))!;
            await form.Videos!.OpenAsync();
            form.Videos.Toggle(form.Videos.Options[0]);
            Assert.True(await s.SubmitAsync(form));
            Assert.True(i < 10);
        }

        Assert.Equal(SectionRules.MaxSections, s.Sections.Count);
        Assert.True(s.MaxReached);
    }

    [Fact]
    public async Task TheSpotlightsEditClearsWhatWasRemoved()
    {
        var (vm, demo, _) = await LoadAsync("ar");
        var s = vm.Sections;
        var form = s.EditForm(s.Sections[0])!;
        Assert.True(form.IsSpotlight);
        Assert.False(form.ShowsTitle);
        Assert.Single(form.Trailer!.Selected);
        form.Trailer.Remove(0);
        form.Returning!.Remove(0);
        Assert.False(await s.SubmitAsync(form));
        Assert.Equal("studio.sections.form.spotlightNeedsOne", form.ErrorOf("spotlight"));
        await form.Returning.OpenAsync();
        form.Returning.Toggle(form.Returning.Options[3]);
        Assert.True(await s.SubmitAsync(form));
        Assert.True(demo.LastInput!.SendSpotlight);
        Assert.Null(demo.LastInput.TrailerVideoId);
        Assert.Equal("demo-v4", demo.LastInput.ReturningVideoId);
        Assert.Contains("\"trailerVideoId\":null", demo.LastInput.ToJson(create: false));
    }

    [Fact]
    public async Task TabsFollowTheWebsRules()
    {
        var (vm, demo, _) = await LoadAsync();
        vm.View = "tabs";
        Assert.True(await LayoutScenes.UntilAsync(() => vm.Tabs.Load == LayoutLoad.Ready));
        var t = vm.Tabs;
        Assert.False(t.CanHide("home"));
        t.ToggleVisibility("home");
        Assert.Equal("studio.tabs.cannotHideDefault", t.NoteKey);
        Assert.True(t.NoteIsError);
        Assert.False(t.HasChanges);

        // Only a shown tab can open the page
        t.SetDefault("shorts");
        Assert.Equal("home", t.DefaultTab);
        Assert.True(LayoutScenes.Tabs(t));
        Assert.True(t.CanHide("home"));

        // Hide all but one: the last shown can't go
        foreach (var id in t.Tabs.Where(x => x.Visible && x.Id != "videos").Select(x => x.Id).ToList()) t.ToggleVisibility(id);
        Assert.Equal(new[] { "videos" }, t.Tabs.Where(x => x.Visible).Select(x => x.Id));
        t.ToggleVisibility("videos");
        Assert.Equal("studio.tabs.cannotHideDefault", t.NoteKey);

        t.Move(1, -1);
        await t.SaveAsync();
        Assert.False(t.HasChanges);
        Assert.Equal("videos", demo.LastTabs!.Value.DefaultTab);
        Assert.Equal("videos", demo.LastTabs.Value.Tabs[0].Id);
        Assert.Equal("studio.tabs.saved", t.NoteKey);

        t.ToggleVisibility("about");
        demo.FailNext = StudioApiException.FromServer("x", 500, null);
        await t.SaveAsync();
        Assert.True(t.HasChanges);
        Assert.Equal("studio.tabs.saveFailed", t.NoteKey);
    }

    [Fact]
    public void AHiddenDefaultKeepsEveryTabShown()
    {
        var t = new TabsViewModel(null!, new DemoStudioLayout("en"));
        t.Tabs.Add(new ChannelTab { Id = "home", Visible = false });
        t.Tabs.Add(new ChannelTab { Id = "videos", Visible = true });
        t.Tabs.Add(new ChannelTab { Id = "about", Visible = true });
        Assert.False(t.CanHide("videos"));
        t.ToggleVisibility("videos");
        Assert.Equal("studio.tabs.defaultMustBeVisible", t.NoteKey);
        Assert.True(t.Tabs[1].Visible);
    }
}

public sealed class PickerViewModelTests
{
    private static readonly Func<TimeSpan, CancellationToken, Task> Now = (_, _) => Task.CompletedTask;

    [Fact]
    public async Task VideosPageThroughTheChannelAndSearchAddsToWhatIsListed()
    {
        var picker = new PickerViewModel(new DemoStudioLayout("en"), "demo-c1", () => "en", PickerKind.Video, 20, true, delay: Now);
        await picker.OpenAsync();
        Assert.Equal(6, picker.Options.Count);
        Assert.True(picker.HasMore);
        await picker.MoreAsync();
        Assert.Equal(8, picker.Options.Count);
        Assert.False(picker.HasMore);

        picker.Query = "zzz-nothing";
        Assert.True(await LayoutScenes.UntilAsync(() => !picker.IsLoading));
        Assert.Empty(picker.Options);
        picker.Query = "";
        Assert.Equal(8, picker.Options.Count);
    }

    [Fact]
    public async Task ChannelsSearchFromTwoLettersAndStayMarkedOncePicked()
    {
        var picker = new PickerViewModel(new DemoStudioLayout("en"), "demo-c1", () => "en", PickerKind.Channel, 2, false, delay: Now);
        await picker.OpenAsync();
        Assert.Equal(5, picker.Options.Count);
        picker.Query = "@m";
        Assert.Equal(5, picker.Options.Count);
        picker.Query = "@masjid";
        Assert.True(await LayoutScenes.UntilAsync(() => picker.Options.Count == 1 && !picker.IsLoading));
        var masjid = picker.Options[0];
        picker.Toggle(masjid);
        picker.Toggle(masjid);
        Assert.Single(picker.Selected);
        Assert.True(picker.IsDisabled(masjid));
        picker.Query = "";
        picker.Toggle(picker.Options[0]);
        Assert.True(picker.Full);
        Assert.True(picker.IsDisabled(picker.Options[3]));
        Assert.Equal("studio.sections.form.searchChannels", picker.SearchKey);
    }

    [Fact]
    public async Task OnePickReplacesTheLastAndOrderCanChange()
    {
        var api = new DemoStudioLayout("en");
        var single = new PickerViewModel(api, "demo-c1", () => "en", PickerKind.Playlist, 1, false, delay: Now);
        await single.OpenAsync();
        single.Toggle(single.Options[0]);
        single.Toggle(single.Options[1]);
        Assert.Equal("demo-p2", Assert.Single(single.Selected).Id);
        Assert.False(single.ShowsCount);
        Assert.False(single.Full);

        var many = new PickerViewModel(api, "demo-c1", () => "en", PickerKind.Playlist, 10, false, delay: Now);
        await many.OpenAsync();
        foreach (var p in many.Options.ToList()) many.Toggle(p);
        many.MoveUp(2);
        many.MoveDown(0);
        Assert.Equal(new[] { "demo-p3", "demo-p1", "demo-p2" }, many.Selected.Select(p => p.Id));
        many.Toggle(many.Options[0]);
        Assert.Equal(new[] { "demo-p3", "demo-p2" }, many.Selected.Select(p => p.Id));
    }

    [Fact]
    public async Task APastedLinkAddsAVideoVisitorsCanSee()
    {
        var picker = new PickerViewModel(new DemoStudioLayout("en"), "demo-c1", () => "en", PickerKind.Video, 20, true, delay: Now);
        Assert.False(picker.CanAddPasted);
        picker.Paste = "https://alummahnow.com/video?vid=demo-v4";
        Assert.True(picker.CanAddPasted);
        await picker.AddPastedAsync();
        Assert.True(picker.PasteError);
        Assert.Empty(picker.Selected);
        picker.Paste = "not a link";
        Assert.False(picker.PasteError);
        await picker.AddPastedAsync();
        Assert.True(picker.PasteError);
        picker.Paste = "https://alummahnow.com/watch/demo-v2";
        await picker.AddPastedAsync();
        Assert.False(picker.PasteError);
        Assert.Equal("demo-v2", Assert.Single(picker.Selected).Id);
        Assert.Equal("", picker.Paste);

        // Another channel's video can't be the spotlight
        var spotlight = new PickerViewModel(new DemoStudioLayout("en"), "other-channel", () => "en", PickerKind.Video, 1, false, delay: Now);
        spotlight.Paste = "demo-v2";
        await spotlight.AddPastedAsync();
        Assert.True(spotlight.PasteError);
    }
}
