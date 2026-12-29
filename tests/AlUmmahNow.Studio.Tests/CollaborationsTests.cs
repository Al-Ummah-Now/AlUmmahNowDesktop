using System.Net;
using System.Text.Json;
using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Media;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Analytics;
using AlUmmahNow.Studio.Collaborations;
using AlUmmahNow.Studio.Customization;
using AlUmmahNow.Studio.Demo;
using AlUmmahNow.Studio.Live;
using AlUmmahNow.Studio.Shell;
using AlUmmahNow.Studio.Upload;
using AlUmmahNow.Studio.Videos;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

/// <summary>Naming other channels on a video and answering such invitations, against the answers of api-videos.</summary>
public sealed class CollaborationsTests : IDisposable
{
    private const string Fields = "/v1/api/videos/v1/collaborators";
    private const string Invited = "/v1/api/channels/c1/collaborations";
    private const string FeatureOff = """{"success":false,"error":"Not found","code":"feature_off"}""";

    private readonly string _dir = Directory.CreateTempSubdirectory().FullName;
    private readonly FakeHttpServer _server = new();
    private readonly StudioHttpClient _http;
    private readonly StudioServicesClient _api;
    private readonly FakeTransport _transport = new();
    private readonly FakeAccounts _accounts = new();
    private bool _on = true;
    private string _role = "owner";
    private string[] _can = Array.Empty<string>();

    public CollaborationsTests()
    {
        _http = new StudioHttpClient(new Uri(_server.BaseUri, "v1"), _ => Task.FromResult("tok"), "AlUmmahNowStudio/test", "en");
        _api = new StudioServicesClient(_http);
        _transport.Responses["get_ChannelAccessList"] = _ => FakeTransport.Json(new { data = new[] { new { id = "c1", userId = "u1", name = "One", isMain = true, role = _role, capabilities = _can } } });
        _transport.Responses["GET " + FeaturesClient.Route] = _ => FakeTransport.Json(new { version = 1, features = new { upload = true, live = true, collaborations = _on } });
        _transport.Responses["get_AnalyticsChannelGet"] = _ => FakeTransport.Json(new { recentMetrics = Array.Empty<object>() });
        _accounts.Saved.Add(new StudioAccount("u1", null, "Noor", null, "c1", false));
        _accounts.ActiveId = "u1";
    }

    public void Dispose()
    {
        _http.Dispose();
        _server.Dispose();
        TempFolder.Delete(_dir);
    }

    private async Task<StudioShellViewModel> ShellAsync()
    {
        var shell = new StudioShellViewModel(_accounts, new StudioApiClient(_transport), new FeaturesClient(_transport));
        await shell.InitializeAsync();
        return shell;
    }

    // As the server answers

    private static string Entry(string id, string state, bool analytics = false, string more = "") => $$"""
        {"id":"i-{{id}}","channel":{"id":"{{id}}","name":"Name {{id}}","nameLocalized":{"en":"Name {{id}}","ar":"قناة {{id}}"},"handle":"{{id}}","avatarUrl":"https://img.example/{{id}}.jpg"},"state":"{{state}}","analytics":{{(analytics ? "true" : "false")}}{{more}}}
        """;

    private static string List(string revision, string[] entries, string refused = "", int limit = 10) => $$$"""
        {"success":true,"data":{"revision":"{{{revision}}}","limit":{{{limit}}},"collaborators":[{{{string.Join(",", entries)}}}],"refused":[{{{refused}}}]}}
        """;

    private static string Row(string id, string state = "waiting", string? item = "Lesson", bool canAnswer = true) => $$"""
        {"id":"{{id}}","state":"{{state}}","channel":{"id":"c1","name":"One"},"ownerChannel":{"id":"x","name":"Name x","handle":"x"},"canAnswer":{{(canAnswer ? "true" : "false")}},"expiresAt":"2027-01-11T10:00:00.000Z"{{(item == null ? "" : ",\"item\":{\"kind\":\"video\",\"id\":\"v-" + id + "\",\"title\":\"" + item + "\",\"thumbnailUrl\":\"https://img.example/t.jpg\",\"visibility\":\"private\",\"isShort\":false}")}}}
        """;

    private static string Page(int waiting, string? cursor, params string[] rows) => $$$"""
        {"success":true,"data":{"items":[{{{string.Join(",", rows)}}}],"cursor":{{{(cursor == null ? "null" : $"\"{cursor}\"")}}},"waiting":{{{waiting}}} }}
        """;

    private static CollaborationChannel Channel(string id) => new(id, new LocalizedText("Name " + id));

    private static JsonElement Sent(FakeHttpServer.Seen seen) => JsonDocument.Parse(seen.Text).RootElement;

    private async Task<CollaboratorsViewModel> FieldAsync(params string[] entries)
    {
        _server.On("GET " + Fields, 200, List("r1", entries));
        var field = new CollaboratorsViewModel(_api, "c1", new CreditedItem("v1"), delay: (_, _) => Task.CompletedTask);
        await field.LoadAsync();
        return field;
    }

    // The field

    [Fact]
    public async Task The_list_is_read_with_each_channels_state_and_link()
    {
        var field = await FieldAsync(Entry("b", "accepted", analytics: true), Entry("c", "waiting", more: ""","expiresAt":"2027-01-11T10:00:00.000Z","link":"https://videos.example.test/studio/collaborations/i-c" """),
            Entry("d", "declined"), Entry("e", "expired"), Entry("f", "withdrawn"), Entry("g", "removed"), Entry("h", "cancelled"), Entry("i", "something new"));
        Assert.Equal(CollaboratorsPhase.Ready, field.Phase);
        Assert.Equal(new[] { "b accepted", "c waiting", "d declined", "e expired", "f withdrawn" }, field.Rows.Select(r => r.Id + " " + r.State.ToString().ToLowerInvariant()));
        Assert.Equal("https://videos.example.test/studio/collaborations/i-c", field.Rows[1].Link);
        Assert.Equal("قناة b", field.Rows[0].Channel.Name.For("ar"));
        Assert.True(field.Rows[0].Analytics);
        Assert.Equal(2, field.Used);
        Assert.False(field.HasChanges);
        Assert.Equal("c1", _server.Calls("GET " + Fields).Single().Headers["channelId"]);
    }

    [Fact]
    public async Task Save_sends_the_whole_list_in_order_with_the_revision()
    {
        var field = await FieldAsync(Entry("b", "accepted"), Entry("d", "declined"));
        field.Add(Channel("c"));
        field.SetAnalytics("c", true);
        field.Move("c", -2);
        Assert.True(field.HasChanges);
        _server.On("PUT " + Fields, 200, List("r2", new[] { Entry("c", "waiting", analytics: true), Entry("b", "accepted"), Entry("d", "declined") }));
        Assert.True(await field.SaveAsync());
        // A declined channel nobody invited again is not sent
        Assert.Equal("""{"revision":"r1","collaborators":[{"channelId":"c","analytics":true},{"channelId":"b","analytics":false}]}""", _server.Calls("PUT " + Fields).Single().Text);
        Assert.False(field.HasChanges);
        Assert.Equal(new[] { "c", "b", "d" }, field.Rows.Select(r => r.Id));
        // Nothing changed: nothing is sent
        Assert.True(await field.SaveAsync());
        Assert.Single(_server.Calls("PUT " + Fields));
    }

    [Fact]
    public async Task A_channel_the_server_refuses_stays_marked_and_the_rest_is_saved()
    {
        var field = await FieldAsync();
        field.Add(Channel("b"));
        field.Add(Channel("c"));
        _server.On("PUT " + Fields, 200, List("r2", new[] { Entry("c", "waiting") }, """{"channelId":"b","code":"cannot_invite"}"""));
        Assert.False(await field.SaveAsync());
        Assert.Equal("studio.collab.notInvited", field.ErrorKey);
        Assert.Equal(new[] { ("b", CollaboratorState.Refused), ("c", CollaboratorState.Waiting) }, field.Rows.Select(r => (r.Id, r.State)));
        Assert.False(field.HasChanges);
        field.Remove("b");
        Assert.Equal("c", Assert.Single(field.Rows).Id);
    }

    [Fact]
    public async Task A_list_somebody_else_saved_meanwhile_is_shown_and_not_overwritten()
    {
        var field = await FieldAsync();
        field.Add(Channel("c"));
        _server.On("PUT " + Fields, 409, """{"success":false,"error":"Changed elsewhere","code":"changed_elsewhere"}""");
        _server.On("GET " + Fields, 200, List("r9", new[] { Entry("b", "waiting") }));
        Assert.False(await field.SaveAsync());
        Assert.Equal("studio.collab.actionFailed", field.ErrorKey);
        Assert.Equal("b", Assert.Single(field.Rows).Id);
        field.Add(Channel("c"));
        _server.On("PUT " + Fields, 200, List("r10", new[] { Entry("b", "waiting"), Entry("c", "waiting") }));
        Assert.True(await field.SaveAsync());
        Assert.Equal("r9", Sent(_server.Calls("PUT " + Fields).Last()).GetProperty("revision").GetString());
    }

    [Fact]
    public async Task The_servers_limit_holds_and_neither_the_own_channel_nor_one_twice_is_added()
    {
        _server.On("GET " + Fields, 200, List("r1", new[] { Entry("b", "accepted"), Entry("d", "declined") }, limit: 2));
        var field = new CollaboratorsViewModel(_api, "c1", new CreditedItem("v1"));
        await field.LoadAsync();
        field.Add(Channel("c1"));
        field.Add(Channel("b"));
        Assert.Equal(2, field.Rows.Count);
        field.Add(Channel("e"));
        Assert.True(field.IsFull);
        field.Add(Channel("f"));
        field.InviteAgain("d");
        Assert.Equal(new[] { "b", "d", "e" }, field.Rows.Select(r => r.Id));
        Assert.Equal(CollaboratorState.Declined, field.Rows[1].State);
        field.Remove("e");
        field.InviteAgain("d");
        Assert.Equal(CollaboratorState.New, field.Rows[1].State);
    }

    [Fact]
    public async Task Channels_are_found_by_name_or_handle_but_not_the_own_one()
    {
        var field = await FieldAsync();
        _server.On("GET /v1/api/search/suggestions", 200, """
            [{"type":"channel","text":"Name b","titleLocalized":{"ar":"قناة ب"},"id":"b","handle":"b","thumbnailUrl":"https://img.example/b.jpg"},{"type":"channel","text":"One","id":"c1"}]
            """);
        await field.FindAsync("b");
        Assert.Equal(CollaboratorSearch.Idle, field.Search);
        await field.FindAsync("@bee");
        Assert.Equal(CollaboratorSearch.Found, field.Search);
        Assert.Equal("قناة ب", Assert.Single(field.Found).Name.For("ar"));
        Assert.Equal("q=bee&limit=6&types=channel", Assert.Single(_server.Calls("GET /v1/api/search/suggestions")).Query.TrimStart('?'));
        _server.On("GET /v1/api/search/suggestions", 500, "{}");
        await field.FindAsync("other");
        Assert.Equal(CollaboratorSearch.Failed, field.Search);
    }

    [Theory]
    [InlineData(404, FeatureOff, CollaboratorsPhase.Hidden)]
    [InlineData(503, """{"success":false,"code":"service_unavailable"}""", CollaboratorsPhase.Failed)]
    public async Task The_field_hides_while_the_feature_is_off_and_can_be_read_again_after_a_failure(int status, string answer, CollaboratorsPhase phase)
    {
        _server.On("GET " + Fields, status, answer);
        var field = new CollaboratorsViewModel(_api, "c1", new CreditedItem("v1"));
        await field.LoadAsync();
        Assert.Equal(phase, field.Phase);
        Assert.False(field.HasChanges);
        _server.On("GET " + Fields, 200, List("r1", new[] { Entry("b", "waiting") }));
        await field.LoadAsync();
        Assert.Equal(CollaboratorsPhase.Ready, field.Phase);
    }

    // The video's page

    private async Task<VideoEditViewModel> EditorAsync(bool on = true, string tags = "")
    {
        _server.On("GET /v1/api/videos/v1", 200, $$$$"""{"success":true,"result":{"video":{"id":"v1","channelId":"c1","title":"Old","titleLocalized":{"en":"Old"},"tags":[{{{{tags}}}}],"isPublic":true,"madeForKids":true,"duration":300}}}""");
        _server.On("GET " + Fields, 200, List("r1", new[] { Entry("b", "accepted") }));
        var context = new VideoEditContext(new VideoEditServices(_api, _api, _api, _api), "c1", "v1", _ => true, key => key != UserFeatures.Collaborations || on, () => "en", null, () => DateTimeOffset.UnixEpoch,
            (_, ct) => Task.Delay(Timeout.Infinite, ct)) { Confirm = _ => Task.FromResult(true) };
        var vm = new VideoEditViewModel(context, new StudioApiClient(new DemoTransport(language: "en")), new StudioVideo { Id = "v1", Title = "Old" }) { Confirm = _ => Task.FromResult(true) };
        await vm.LoadAsync();
        if (on) await ScreensSetup.Until(() => vm.Collaborators!.Phase == CollaboratorsPhase.Ready);
        return vm;
    }

    [Fact]
    public async Task While_it_is_off_the_editor_has_no_field_and_asks_for_none()
    {
        using var vm = await EditorAsync(on: false);
        Assert.Null(vm.Collaborators);
        Assert.False(vm.HasChanges);
        Assert.Empty(_server.Calls("GET " + Fields));
    }

    [Fact]
    public async Task The_editors_save_invites_and_leaves_an_unchanged_video_alone()
    {
        using var vm = await EditorAsync();
        Assert.False(vm.HasChanges);
        vm.Collaborators!.Add(Channel("c"));
        Assert.True(vm.HasChanges);
        _server.On("PUT " + Fields, 200, List("r2", new[] { Entry("b", "accepted"), Entry("c", "waiting") }));
        Assert.True(await vm.SaveAsync());
        Assert.Single(_server.Calls("PUT " + Fields));
        Assert.Empty(_server.Calls("PUT /v1/api/videos/v1"));
    }

    [Fact]
    public async Task A_tag_still_in_the_box_is_saved_with_the_channels()
    {
        using var vm = await EditorAsync();
        vm.Collaborators!.Add(Channel("c"));
        vm.TagField.Type("seerah");
        Assert.Empty(vm.TagField.Tags);
        _server.On("PUT " + Fields, 200, List("r2", new[] { Entry("b", "accepted"), Entry("c", "waiting") }));
        _server.On("PUT /v1/api/videos/v1", 200, """{"success":true,"result":{"video":{"id":"v1","title":"Old","tags":["seerah"]}}}""");
        Assert.True(await vm.SaveAsync());
        Assert.Single(_server.Calls("PUT " + Fields));
        Assert.Equal("seerah", Assert.Single(Sent(_server.Calls("PUT /v1/api/videos/v1").Single()).GetProperty("tags").EnumerateArray()).GetString());
    }

    [Fact]
    public async Task Text_that_cannot_be_a_tag_stops_the_save_before_anybody_is_invited()
    {
        using var vm = await EditorAsync();
        vm.Collaborators!.Add(Channel("c"));
        var typed = new string('a', TagRules.MaxLength + 1);
        vm.TagField.Type(typed);
        Assert.False(await vm.SaveAsync());
        Assert.Equal("studio.tags.tooLong", vm.Feedback!.Text.Key);
        Assert.Equal(typed, vm.TagField.Text);
        Assert.Empty(_server.Calls("PUT " + Fields));
        Assert.True(vm.HasChanges);
    }

    [Fact]
    public async Task A_tag_the_video_has_already_is_no_change_of_the_video()
    {
        using var vm = await EditorAsync(tags: "\"seerah\"");
        vm.Collaborators!.Add(Channel("c"));
        vm.TagField.Type("seerah");
        _server.On("PUT " + Fields, 200, List("r2", new[] { Entry("b", "accepted"), Entry("c", "waiting") }));
        _server.On("PUT /v1/api/videos/v1", 200, """{"success":true,"result":{"video":{"id":"v1","title":"Old"}}}""");
        Assert.True(await vm.SaveAsync());
        Assert.Equal("", vm.TagField.Text);
        Assert.Single(_server.Calls("PUT " + Fields));
        Assert.Empty(_server.Calls("PUT /v1/api/videos/v1"));
    }

    [Fact]
    public async Task A_refused_channel_keeps_the_editor_open_with_the_other_edits()
    {
        using var vm = await EditorAsync();
        var shown = 0;
        vm.CollaboratorsRefused += (_, _) => shown++;
        vm.TitleEn = "New";
        vm.Collaborators!.Add(Channel("c"));
        _server.On("PUT " + Fields, 200, List("r2", new[] { Entry("b", "accepted") }, """{"channelId":"c","code":"cannot_invite"}"""));
        Assert.False(await vm.SaveAsync());
        Assert.Equal(1, shown);
        Assert.Equal("New", vm.TitleEn);
        Assert.True(vm.HasChanges);
        Assert.Empty(_server.Calls("PUT /v1/api/videos/v1"));
        _server.On("PUT /v1/api/videos/v1", 200, """{"success":true,"result":{"video":{"id":"v1","title":"New"}}}""");
        Assert.True(await vm.SaveAsync());
        Assert.Single(_server.Calls("PUT /v1/api/videos/v1"));
    }

    // Invitations and joined videos

    [Theory]
    [InlineData(false, "owner")]
    [InlineData(true, "moderator")]
    public async Task While_it_is_off_or_for_a_role_without_the_videos_there_is_no_tab(bool on, string role)
    {
        (_on, _role, _can) = (on, role, role == "owner" ? Array.Empty<string>() : new[] { "comment.moderate" });
        var vm = new CollaborationsViewModel(await ShellAsync(), _api);
        await vm.LoadAsync();
        Assert.False(vm.IsVisible);
        Assert.False(vm.ShowsSettings);
        Assert.Empty(_server.Calls("GET " + Invited));
    }

    private async Task<CollaborationsViewModel> InvitationsAsync(params string[] rows)
    {
        _server.On("GET " + Invited, 200, Page(rows.Length, null, rows));
        var vm = new CollaborationsViewModel(await ShellAsync(), _api);
        await ScreensSetup.Until(() => vm.IsVisible && vm.Waiting == rows.Length);
        await vm.LoadAsync();
        return vm;
    }

    // GET /api/collaborations/:id/analytics, as the server answers for one video
    private const string Numbers = "/v1/api/collaborations/j1/analytics";

    private const string SharedNumbers = """
        {"success":true,"data":{"videoId":"v-j1","title":"Lesson","titleLocalized":{"ar":"درس"},"duration":61,"dateCreated":"2026-10-01T00:00:00.000Z",
        "views":100,"likes":7,"comments":3,"watchTime":300,"avgViewDuration":30,"rangeViews":10,"rangeLikes":2,"rangeComments":1,
        "recentMetrics":[{"date":"2026-11-01","views":6,"likes":1,"comments":1,"watchTime":180},{"date":"2026-11-02","views":4,"likes":1,"comments":0,"watchTime":120}],
        "traffic":{"totalViews":10,"sources":{"external":6,"home":4},"surfaces":{"web":10},"devices":{"mobile":10},"countries":{"EG":10},"languages":{"ar":10}},
        "retention":{"starts":10,"points":[{"bucket":0,"share":1},{"bucket":1,"share":0.8}]},"totalsUpdatedAt":"2026-11-02T12:00:00.000Z"}}
        """;

    private static string Shared(string id = "j1", string analytics = "true", bool canAnswer = true, string state = "accepted", string kind = "video", bool shown = true) =>
        Row(id, state, shown ? "Lesson" : null, canAnswer).Replace("\"canAnswer\"", (analytics.Length == 0 ? "" : "\"analytics\":" + analytics + ",") + "\"canAnswer\"").Replace("\"kind\":\"video\"", "\"kind\":\"" + kind + "\"");

    [Fact]
    public async Task Analytics_open_only_for_a_joined_video_that_shares_them_with_someone_who_may_see_them()
    {
        var vm = await InvitationsAsync(Shared("yes"), Shared("off", "false"), Shared("older", ""), Shared("editor", canAnswer: false), Shared("waits", state: "waiting"), Shared("recording", kind: "stream"), Shared("hidden", shown: false));
        Assert.Equal(new[] { "yes" }, vm.Rows.Where(r => r.OpensAnalytics).Select(r => r.Id));
    }

    private async Task<(AnalyticsViewModel Analytics, StudioPages Pages, Collaboration Row)> SharedAsync(StudioShellViewModel shell)
    {
        _server.On("GET " + Invited, 200, Page(0, null, Shared()));
        var analytics = new AnalyticsViewModel(shell, new StudioApiClient(_transport), analyticsApi: new StudioAnalyticsClient(_http), zone: TimeZoneInfo.Utc) { AutoRetryDelay = TimeSpan.Zero };
        var pages = new StudioPages(shell, analytics, StudioPages.Videos);
        return (analytics, pages, (await _api.CollaborationsAsync("c1", joined: true)).Items[0]);
    }

    [Fact]
    public async Task Shared_analytics_show_the_video_and_go_back_to_the_joined_videos()
    {
        _server.On("GET " + Numbers, 200, SharedNumbers);
        var (vm, pages, row) = await SharedAsync(await ShellAsync());
        var closed = 0;
        vm.SharedVideoClosed += (_, _) => closed++;
        await vm.OpenSharedVideoAsync(row, "Lesson");
        pages.Select(StudioPages.Analytics);
        Assert.True(vm.IsViewingVideo);
        Assert.False(vm.VideoFailed);
        Assert.Equal((10L, 100L, 2L, 1L), (vm.VideoAnalytics!.PeriodViews, vm.VideoAnalytics.Views, vm.VideoAnalytics.PeriodLikes, vm.VideoAnalytics.PeriodComments));
        Assert.Equal(new[] { 6L, 4L }, vm.VideoAnalytics.Daily.Select(d => d.Views));
        Assert.Equal(2, vm.VideoRetention!.Points!.Count);
        Assert.Equal(61, vm.SelectedVideoDurationSeconds);
        Assert.Empty(vm.VideoAnalytics.Traffic.ExternalHosts);
        var asked = Assert.Single(_server.Calls("GET " + Numbers)).Query;
        Assert.Contains("dateFrom=", asked);
        Assert.Contains("dateTo=", asked);
        // Nothing of the video's own analytics is asked for: this channel may not see them
        Assert.DoesNotContain(_server.Requests, r => r.Path.Contains("/analytics/videos/"));

        vm.RangePreset = AnalyticsRangePreset.Days7;
        await ScreensSetup.Until(() => _server.Calls("GET " + Numbers).Count() == 2 && !vm.IsVideoLoading);
        vm.CloseVideo();
        Assert.Equal(1, closed);
        Assert.False(vm.IsViewingVideo);

        // Another page: Analytics is the channel's own again, and nothing sends the person back
        await vm.OpenSharedVideoAsync(row, "Lesson");
        pages.Select(StudioPages.Comments);
        Assert.False(vm.IsViewingVideo);
        Assert.Equal(1, closed);
    }

    [Theory]
    [InlineData(403, "forbidden")]
    [InlineData(404, "not_found")]
    [InlineData(500, "internal_error")]
    public async Task Shared_analytics_that_do_not_load_say_so_and_can_be_asked_again(int status, string code)
    {
        _server.On("GET " + Numbers, status, $$"""{"success":false,"code":"{{code}}","error":"No"}""");
        var (vm, _, row) = await SharedAsync(await ShellAsync());
        await vm.OpenSharedVideoAsync(row, "Lesson");
        Assert.True(vm.VideoFailed);
        Assert.Null(vm.VideoAnalytics);
        _server.On("GET " + Numbers, 200, SharedNumbers);
        await vm.LoadSelectedVideoAsync();
        Assert.False(vm.VideoFailed);
        Assert.Equal(10, vm.VideoAnalytics!.PeriodViews);
    }

    [Fact]
    public async Task Invitations_and_joined_videos_come_in_pages()
    {
        var vm = await InvitationsAsync(Row("i1"), Row("i2", item: null, canAnswer: false));
        Assert.Equal(CollaboratorsPhase.Ready, vm.Phase);
        Assert.Equal(("Lesson", "Name x", true), (vm.Rows[0].Item!.Title.Fallback, vm.Rows[0].OwnerChannel.Name.Fallback, vm.Rows[0].CanAnswer));
        // A video that can't be shown now says nothing about itself
        Assert.Null(vm.Rows[1].Item);
        Assert.False(vm.Rows[1].CanAnswer);

        _server.Routes["GET " + Invited] = seen => FakeHttpServer.Answer.Json(200, seen.Query.Contains("cursor=next") ? Page(2, null, Row("j1", "accepted"), Row("j2", "accepted")) : Page(2, "next", Row("j1", "accepted")));
        await vm.ShowAsync(joined: true);
        Assert.Contains(_server.Calls("GET " + Invited), s => s.Query == "?view=joined");
        Assert.True(vm.HasMore);
        await vm.LoadMoreAsync();
        Assert.Equal(new[] { "j1", "j2" }, vm.Rows.Select(r => r.Id));
        Assert.False(vm.HasMore);
    }

    [Theory]
    [InlineData(CollaborationAnswer.Accept, "accept", "", "studio.collab.acceptedNotice")]
    [InlineData(CollaborationAnswer.Decline, "decline", """{"refuseChannel":false}""", "studio.collab.declinedNotice")]
    [InlineData(CollaborationAnswer.DeclineAndRefuse, "decline", """{"refuseChannel":true}""", "studio.collab.declinedNotice")]
    public async Task An_answer_takes_the_invitation_off_the_list(CollaborationAnswer answer, string route, string body, string notice)
    {
        var vm = await InvitationsAsync(Row("i1"), Row("i2"));
        _server.On("POST /v1/api/collaborations/i1/" + route, 200, $$"""{"success":true,"data":{{Row("i1", route == "accept" ? "accepted" : "declined", null)}}}""");
        await vm.AnswerAsync(vm.Rows[0], answer);
        Assert.Equal("i2", Assert.Single(vm.Rows).Id);
        Assert.Equal((1, notice, false), (vm.Waiting, vm.Notice!.Key, vm.Notice.IsError));
        Assert.Equal(body, _server.Calls("POST /v1/api/collaborations/i1/" + route).Single().Text);
        Assert.Null(vm.BusyId);
    }

    [Theory]
    [InlineData("invitation_closed", "studio.collab.invitationClosed")]
    [InlineData("accept_after_live", "studio.collab.notReadyToJoin")]
    [InlineData("item_not_ready", "studio.collab.notReadyToJoin")]
    [InlineData("channel_moving", "studio.collab.actionFailed")]
    public async Task An_answer_that_comes_too_late_or_too_early_says_why(string code, string notice)
    {
        var vm = await InvitationsAsync(Row("i1"));
        _server.On("POST /v1/api/collaborations/i1/accept", 409, $$"""{"success":false,"error":"No","code":"{{code}}"}""");
        if (code == "invitation_closed") _server.On("GET " + Invited, 200, Page(0, null));
        await vm.AnswerAsync(vm.Rows[0], CollaborationAnswer.Accept);
        Assert.Equal((notice, true), (vm.Notice!.Key, vm.Notice.IsError));
        Assert.Equal(code == "invitation_closed" ? 0 : 1, vm.Rows.Count);
        Assert.Equal(vm.Rows.Count, vm.Waiting);
    }

    [Fact]
    public async Task An_invitation_opened_from_a_notice_is_on_top_even_when_the_first_page_lacks_it()
    {
        var vm = await InvitationsAsync(Row("i1"), Row("i2"));
        _server.On("GET /v1/api/collaborations/i9", 200, $$"""{"success":true,"data":{{Row("i9")}}}""");
        await vm.OpenAsync((await vm.FindAsync("i9"))!);
        Assert.Equal(new[] { "i9", "i1", "i2" }, vm.Rows.Select(r => r.Id));
        Assert.Null(vm.Notice);
        _server.On("GET /v1/api/collaborations/i8", 200, $$"""{"success":true,"data":{{Row("i8", "cancelled", null)}}}""");
        await vm.OpenAsync((await vm.FindAsync("i8"))!);
        Assert.Equal(new[] { "i1", "i2" }, vm.Rows.Select(r => r.Id));
        Assert.Equal("studio.collab.invitationClosed", vm.Notice!.Key);
        Assert.Null(await vm.FindAsync("gone"));
    }

    // Watching before answering

    private sealed class Player : IMediaPlayer
    {
        public event EventHandler? StateChanged;
        public event EventHandler? PositionChanged;
        public PlayerState State { get; private set; } = PlayerState.Idle;
        public double Position { get; private set; }
        public double Duration { get; set; }
        public double Rate { get; set; } = 1;
        public readonly List<string> Opened = new();

        public void Open(string url, double start, bool autoPlay)
        {
            Opened.Add(url);
            Set(autoPlay ? PlayerState.Playing : PlayerState.Paused);
        }

        public void Play() => Set(PlayerState.Playing);
        public void Pause() => Set(PlayerState.Paused);
        public void Stop() => Set(PlayerState.Idle);

        public void Seek(double position)
        {
            Position = position;
            PositionChanged?.Invoke(this, EventArgs.Empty);
        }

        public void Set(PlayerState state)
        {
            State = state;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private const string Preview = """
        {"success":true,"data":{"id":"v-i1","playUrl":"https://media.example/priv/token/v1/r1/master.m3u8","thumbnailUrl":"https://img.example/t.jpg","duration":61,"delivery":{"source":"r2"},
         "sources":[{"src":"https://media.example/priv/token/v1/r1/master.m3u8"}],
         "captions":[{"language":"en","label":"English (auto-generated)","labelLocalized":{"ar":"الإنجليزية"},"isDefault":true,"url":"/api/collaborations/i1/preview/captions/en"},
                     {"language":"fr","label":"Elsewhere","isDefault":false,"url":"https://evil.example/x.vtt"}]}}
        """;

    [Fact]
    public async Task A_preview_plays_with_its_captions_and_stops_when_it_closes()
    {
        var list = await InvitationsAsync(Row("i1"));
        _server.On("GET /v1/api/collaborations/i1/preview", 200, Preview);
        _server.On("GET /v1/api/collaborations/i1/preview/captions/en", 200, "WEBVTT\n\n00:01.000 --> 00:03.000\nPeace\n");
        var player = new Player();
        var vm = new CollaborationPreviewViewModel(list, list.Rows[0], player);
        await vm.LoadAsync();
        Assert.Equal(PreviewPhase.Ready, vm.Phase);
        Assert.Equal("https://media.example/priv/token/v1/r1/master.m3u8", Assert.Single(player.Opened));
        Assert.Equal((61d, true), (vm.Duration, vm.IsPlaying));
        // Only the API's own captions
        Assert.Equal("en", Assert.Single(vm.Captions).Language);
        vm.Seek(2);
        Assert.Equal("Peace", vm.CaptionText);
        vm.Seek(500);
        Assert.Equal((61d, null), (vm.Position, vm.CaptionText));
        vm.Toggle();
        Assert.False(vm.IsPlaying);
        vm.Dispose();
        Assert.Equal(PlayerState.Idle, player.State);
        // Its address does not last: the next opening asks for another
        await new CollaborationPreviewViewModel(list, list.Rows[0], new Player()).LoadAsync();
        Assert.Equal(2, _server.Calls("GET /v1/api/collaborations/i1/preview").Count);
    }

    [Theory]
    [InlineData(200, """{"success":true,"data":{"id":"v-i1","thumbnailUrl":null,"captions":[]}}""", PreviewPhase.NotReady)]
    [InlineData(404, """{"success":false,"code":"not_found"}""", PreviewPhase.Failed)]
    public async Task A_preview_that_cannot_play_says_so_and_can_be_tried_again(int status, string answer, PreviewPhase phase)
    {
        var list = await InvitationsAsync(Row("i1"));
        _server.On("GET /v1/api/collaborations/i1/preview", status, answer);
        var player = new Player();
        using var vm = new CollaborationPreviewViewModel(list, list.Rows[0], player);
        await vm.LoadAsync();
        Assert.Equal(phase, vm.Phase);
        Assert.Empty(player.Opened);
        _server.On("GET /v1/api/collaborations/i1/preview", 200, Preview);
        await vm.LoadAsync();
        Assert.Equal(PreviewPhase.Ready, vm.Phase);
        // Captions that do not load are off
        Assert.Null(vm.Caption);
    }

    // The settings

    [Fact]
    public async Task Settings_send_only_what_changed()
    {
        const string Path = "/v1/api/channels/c1/collaboration-settings";
        const string Settings = """
            {"success":true,"data":{"showInTabs":true,"whoCanInvite":"anyone","refusedChannels":[{"id":"x","name":"Name x"},{"id":"y","name":"Name y"}],"refusedCursor":null}}
            """;
        _server.On("GET " + Path, 200, Settings);
        var vm = new CollaborationSettingsViewModel(_api, "c1");
        await vm.LoadAsync();
        Assert.False(vm.CanSave);
        Assert.Equal(2, vm.Refused.Count);
        vm.WhoCanInvite = CollaborationAudience.Subscribed;
        vm.Allow("x");
        Assert.True(vm.CanSave);
        _server.On("PUT " + Path, 200, Settings.Replace("anyone", "subscribed").Replace("""{"id":"x","name":"Name x"},""", ""));
        await vm.SaveAsync();
        Assert.Equal("""{"whoCanInvite":"subscribed","allowChannels":["x"]}""", _server.Calls("PUT " + Path).Single().Text);
        Assert.Equal(("studio.collab.settings.saved", false), (vm.Notice!.Key, vm.CanSave));
        Assert.Equal("y", Assert.Single(vm.Refused).Id);
        vm.ShowInTabs = false;
        _server.On("PUT " + Path, 503, "{}");
        await vm.SaveAsync();
        Assert.True(vm.Notice!.IsError);
        Assert.True(vm.CanSave);
        Assert.Equal("""{"showInTabs":false}""", _server.Calls("PUT " + Path).Last().Text);
    }

    // Uploads

    private sealed class Queue : IUploadService
    {
        public readonly Dictionary<string, UploadSnapshot> Items = new();

        public event EventHandler<string>? Changed;
        public string AccountId => "u1";
        public IReadOnlyList<UploadSnapshot> List() => Items.Values.ToList();

        public string Enqueue(UploadSpec spec)
        {
            var id = "up" + (Items.Count + 1);
            Items[id] = new UploadSnapshot(id, spec.FilePath, spec.Title, UploadPhase.Queued, 0, 100, null, null);
            return id;
        }

        public void Finish(string id, string videoId)
        {
            Items[id] = new UploadSnapshot(id, Items[id].FilePath, Items[id].Title, UploadPhase.Done, 100, 100, videoId, null);
            Changed?.Invoke(this, id);
        }

        public void Pause(string id) { }
        public void Resume(string id) { }
        public void Retry(string id) { }
        public Task CancelAsync(string id) => Task.CompletedTask;
        public void Remove(string id) => Items.Remove(id);
        public Task<bool> ChooseFileAsync(string id, string filePath) => Task.FromResult(false);
        public void GoOn() { }
        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Dispose() { }
    }

    private async Task<(UploadsViewModel Vm, Queue Queue)> UploadsAsync()
    {
        var queue = new Queue();
        var vm = new UploadsViewModel(await ShellAsync(), new StudioApiClient(_transport), _ => queue, _dir, () => DateTimeOffset.UnixEpoch) { CollaborationsApi = _api, FinishPause = (_, _) => Task.CompletedTask };
        var file = Path.Combine(_dir, "a.mp4");
        File.WriteAllText(file, "x");
        vm.AddFiles(new[] { file });
        return (vm, queue);
    }

    [Fact]
    public async Task The_channels_picked_on_the_form_are_invited_once_the_video_exists()
    {
        var (vm, queue) = await UploadsAsync();
        vm.Collaborators!.Add(Channel("b"));
        vm.Collaborators.Add(Channel("c"));
        Assert.Equal(1, vm.Start());
        // The next upload starts with nobody named
        Assert.Empty(vm.Collaborators!.Rows);
        Assert.Empty(_server.Calls("PUT " + Fields));
        _server.On("GET " + Fields, 200, List("r1", Array.Empty<string>()));
        _server.On("PUT " + Fields, 200, List("r2", new[] { Entry("c", "waiting") }, """{"channelId":"b","code":"cannot_invite"}"""));
        queue.Finish("up1", "v1");
        vm.Tick();
        await vm.WhenDetailsSentAsync();
        Assert.Equal("""{"revision":"r1","collaborators":[{"channelId":"b","analytics":false},{"channelId":"c","analytics":false}]}""", _server.Calls("PUT " + Fields).Single().Text);
        Assert.Equal("Name b", Assert.Single(vm.NotInvited("up1")).Name);
        Assert.False(vm.InvitationsFailed("up1"));
        Assert.Null(vm.ErrorKey);
    }

    [Fact]
    public async Task Invitations_go_out_once_when_the_publish_time_has_passed()
    {
        var (vm, queue) = await UploadsAsync();
        vm.Defaults.Visibility = UploadVisibility.Scheduled;
        vm.Defaults.ScheduleStart = DateTimeOffset.UnixEpoch.AddHours(1);
        vm.ApplyDefaults();
        vm.Collaborators!.Add(Channel("b"));
        vm.Start();
        _server.On("GET " + Fields, 200, List("r1", Array.Empty<string>()));
        _server.On("PUT " + Fields, 200, List("r2", new[] { Entry("b", "waiting") }));
        _transport.Responses["post_VideoScheduleCreate"] = _ => throw StudioApiException.FromServer("no", 400, "SCH001");
        queue.Finish("up1", "v1");
        vm.Tick();
        await vm.WhenDetailsSentAsync();
        Assert.True(vm.HasPublishPassed("up1"));
        _transport.Responses["post_VideoScheduleCreate"] = _ => "{}";
        vm.ChoosePublishTime("up1", DateTimeOffset.UnixEpoch.AddDays(1), "UTC");
        await vm.WhenDetailsSentAsync();
        Assert.Null(vm.FinishStepFor("up1"));
        Assert.Equal(2, _transport.Calls("post_VideoScheduleCreate").Count);
        Assert.Single(_server.Calls("PUT " + Fields));
    }

    [Fact]
    public async Task Invitations_that_are_not_sent_can_be_sent_again()
    {
        var (vm, queue) = await UploadsAsync();
        vm.Collaborators!.Add(Channel("b"));
        vm.Start();
        _server.On("GET " + Fields, 503, """{"success":false,"code":"service_unavailable"}""");
        queue.Finish("up1", "v1");
        // Each try begins with a tick after the pause of the one before
        await ScreensSetup.Until(() =>
        {
            vm.Tick();
            return vm.InvitationsFailed("up1");
        });
        Assert.Equal(UploadsViewModel.MaxFinishAttempts, _server.Calls("GET " + Fields).Count);
        _server.On("GET " + Fields, 200, List("r1", Array.Empty<string>()));
        _server.On("PUT " + Fields, 200, List("r2", new[] { Entry("b", "waiting") }));
        vm.InviteAgain("up1");
        await vm.WhenDetailsSentAsync();
        Assert.False(vm.InvitationsFailed("up1"));
        Assert.Single(_server.Calls("PUT " + Fields));
    }

    [Fact]
    public async Task A_channel_added_meanwhile_stays_and_a_second_run_sends_nothing()
    {
        var (vm, queue) = await UploadsAsync();
        vm.Collaborators!.Add(Channel("b"));
        vm.Collaborators.Add(Channel("c"));
        vm.Start();
        var saves = 0;
        // Meanwhile on the website: x joined and sees the analytics, y waits, z declined, and c is invited already
        _server.On("GET " + Fields, 200, List("r7", new[] { Entry("x", "accepted", analytics: true), Entry("c", "waiting"), Entry("y", "waiting"), Entry("z", "declined") }));
        _server.Routes["PUT " + Fields] = _ =>
        {
            // The first answer is lost on its way, after the server saved the list
            if (saves++ > 0) return FakeHttpServer.Answer.Json(500, "{}");
            _server.On("GET " + Fields, 200, List("r8", new[] { Entry("x", "accepted", analytics: true), Entry("c", "waiting"), Entry("y", "waiting"), Entry("b", "waiting"), Entry("z", "declined") }));
            return FakeHttpServer.Answer.Json(503, "{}");
        };
        queue.Finish("up1", "v1");
        await ScreensSetup.Until(() =>
        {
            vm.Tick();
            return _server.Calls("GET " + Fields).Count >= 2;
        });
        await vm.WhenDetailsSentAsync();
        Assert.Equal("""{"revision":"r7","collaborators":[{"channelId":"x","analytics":true},{"channelId":"c","analytics":false},{"channelId":"y","analytics":false},{"channelId":"b","analytics":false}]}""",
            _server.Calls("PUT " + Fields).Single().Text);
        Assert.False(vm.InvitationsFailed("up1"));
        Assert.Empty(vm.NotInvited("up1"));
    }

    [Fact]
    public async Task A_list_somebody_saves_during_the_invitation_is_read_again_at_once()
    {
        var (vm, queue) = await UploadsAsync();
        vm.Collaborators!.Add(Channel("b"));
        vm.Start();
        _server.On("GET " + Fields, 200, List("r1", Array.Empty<string>()));
        _server.Routes["PUT " + Fields] = seen =>
        {
            if (Sent(seen).GetProperty("revision").GetString() == "r2") return FakeHttpServer.Answer.Json(200, List("r3", new[] { Entry("x", "waiting"), Entry("b", "waiting") }));
            _server.On("GET " + Fields, 200, List("r2", new[] { Entry("x", "waiting") }));
            return FakeHttpServer.Answer.Json(409, """{"success":false,"error":"Changed elsewhere","code":"changed_elsewhere"}""");
        };
        queue.Finish("up1", "v1");
        vm.Tick();
        await vm.WhenDetailsSentAsync();
        Assert.Equal(new[] { "b", "x b" }, _server.Calls("PUT " + Fields).Select(s => string.Join(" ", Sent(s).GetProperty("collaborators").EnumerateArray().Select(c => c.GetProperty("channelId").GetString()))));
        Assert.False(vm.InvitationsFailed("up1"));
    }

    [Fact]
    public async Task While_it_is_off_an_upload_names_nobody()
    {
        _on = false;
        var (vm, queue) = await UploadsAsync();
        Assert.Null(vm.Collaborators);
        Assert.Equal(1, vm.Start());
        queue.Finish("up1", "v1");
        vm.Tick();
        await vm.WhenDetailsSentAsync();
        Assert.DoesNotContain(_server.Requests, r => r.Path.Contains("collabor"));
    }

    // Recordings

    [Theory]
    [InlineData(true, "\"https://edge.example/v.m3u8\"", true)]
    [InlineData(true, "null", false)]
    [InlineData(false, "\"https://edge.example/v.m3u8\"", false)]
    public async Task A_recording_that_can_be_watched_has_the_field_and_the_pages_save_stores_it(bool on, string vod, bool shown)
    {
        const string Path = "/v1/api/live-streams/s1/collaborators";
        _on = on;
        _server.On("GET /v1/api/me/creator", 200, """{"success":true,"result":{"termsAccepted":true,"live":{"allowed":true,"unlimited":true}}}""");
        _server.On("GET /v1/api/live-streams", 200, $$$"""{"success":true,"result":{"data":[{"id":"s1","channelId":"c1","title":"Evening","status":"ended","kind":"live","actualEndTime":"2026-12-01T01:00:00Z","vodUrl":{{{vod}}} }]}}""");
        _server.On("GET " + Path, 200, List("r1", Array.Empty<string>()));
        var shell = new StudioShellViewModel(_accounts, new StudioApiClient(_transport), new FeaturesClient(_transport));
        var vm = new StudioLiveViewModel(shell, _api) { CollaborationsApi = _api };
        await shell.InitializeAsync();
        await ScreensSetup.Until(() => !vm.IsLoading && vm.Quota != null);
        if (vm.SelectedStream == null && vm.Streams.Count > 0) await vm.SelectStreamAsync(vm.Streams[0]);
        if (!shown)
        {
            Assert.False(vm.ShowsCollaborators);
            Assert.Empty(_server.Calls("GET " + Path));
            return;
        }

        await ScreensSetup.Until(() => vm.ShowsCollaborators);
        vm.Collaborators!.Add(Channel("b"));
        _server.On("PUT " + Path, 200, List("r2", new[] { Entry("b", "waiting") }));
        await vm.SaveAsync();
        Assert.Single(_server.Calls("PUT " + Path));
        Assert.Equal(("studio.collab.settings.saved", false), vm.SaveNotice);
    }

    // The Home page's section

    [Theory]
    [InlineData("en", "Collaborations")]
    [InlineData("ar", "التعاونات")]
    public void The_section_type_has_words_and_never_shows_its_key(string language, string expected)
    {
        var l = new Localizer(language);
        Assert.Equal(expected, l["studio.sections.type." + ChannelSectionTypes.Collaborations]);
        foreach (var part in new[] { "type.", "desc." })
            Assert.All(ChannelSectionTypes.All, type => Assert.DoesNotContain("studio.sections", l["studio.sections." + part + type]));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_section_of_joined_videos_is_offered_only_while_it_is_on(bool on)
    {
        _on = on;
        var vm = new LayoutViewModel(await ShellAsync(), new DemoStudioLayout("en"), "alummahnow.link", () => "en", (_, ct) => Task.Delay(Timeout.Infinite, ct));
        vm.IsShown = true;
        Assert.True(await LayoutScenes.UntilAsync(() => vm.Sections.Load == LayoutLoad.Ready));
        var offered = vm.Sections.Choices().SelectMany(g => g.Choices).Select(c => c.Card.Type).ToList();
        Assert.Equal(on, offered.Contains(ChannelSectionTypes.Collaborations));
    }
}
