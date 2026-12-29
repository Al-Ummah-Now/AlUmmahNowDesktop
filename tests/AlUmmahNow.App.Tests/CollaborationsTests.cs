using System.Net;
using AlUmmahNow.App.Credits;
using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Live;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.Services;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Temporary;
using Xunit;

namespace AlUmmahNow.App.Tests;

/// <summary>Several channels on one video, read as api-videos answers; and nothing of it from a server without them.</summary>
public class CollaborationsTests
{
    private static readonly Uri Api = new("https://api.test");

    // As the server's credits: own channel in the usual fields, the others beside them
    private const string Two = """
        "collaborators":[{"id":"c","name":"Name c","nameLocalized":{"en":"Name c","ar":"قناة ج"},"handle":"c","isVerified":false,"subscriberCount":0}]
        """;

    private const string Three = """
        "collaborators":[{"id":"c","name":"Name c","nameLocalized":{"en":"Name c","ar":"قناة ج"},"handle":"c","isVerified":false,"subscriberCount":0},
        {"id":"b","name":"Name b","handle":"b","avatarUrl":"https://img.example/b.jpg","isVerified":true,"subscriberCount":7}]
        """;

    private static string Video(string more = "") =>
        $$"""{"id":"v1","title":"Lesson","channelId":"a","channelName":"Name a","channelNameLocalized":{"ar":"قناة أ"},"channelAvatarUrl":"https://img.example/a.jpg"{{(more.Length > 0 ? "," + more : "")}}}""";

    private sealed class Server : HttpMessageHandler
    {
        public readonly Dictionary<string, string> Answers = new();
        public readonly List<string> Sent = new();
        public HttpStatusCode Status = HttpStatusCode.OK;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            var body = r.Content == null ? "" : await r.Content.ReadAsStringAsync(ct);
            Sent.Add($"{r.Method} {r.RequestUri!.PathAndQuery} {body}".TrimEnd());
            return Answers.TryGetValue(r.Method + " " + r.RequestUri.AbsolutePath, out var answer)
                ? new HttpResponseMessage(Status) { Content = new StringContent(answer) }
                : new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }

    private static async Task<Video> ReadAsync(string json) =>
        await new HttpCatalogClient(new HttpClient(new Server { Answers = { ["GET /api/videos/v1"] = json } }), Api).GetVideoAsync("v1");

    private static string Plain(string text) => string.Concat(text.Where(c => c is not ('\u2066' or '\u2067' or '\u2068' or '\u2069' or '\u200e' or '\u200f')));

    // Reading

    [Fact]
    public async Task A_video_reads_its_other_channels_in_the_servers_order()
    {
        var video = await ReadAsync(Video(Three));
        Assert.Equal(new[] { "c", "b" }, video.Collaborators.Select(c => c.Id));
        Assert.Equal("قناة ج", video.Collaborators[0].Name.For("ar"));
        Assert.Equal((null, false, 0L), (video.Collaborators[0].AvatarUrl, video.Collaborators[0].IsVerified, video.Collaborators[0].Subscribers));
        Assert.Equal(("https://img.example/b.jpg", true, 7L), (video.Collaborators[1].AvatarUrl, video.Collaborators[1].IsVerified, video.Collaborators[1].Subscribers));
        var credit = ChannelCredit.Of(video)!;
        Assert.Equal(new[] { "a", "c", "b" }, credit.Channels.Select(c => c.Id));
        Assert.False(credit.NamesOnly);
    }

    [Theory]
    [InlineData("")]
    [InlineData("\"collaborators\":null")]
    [InlineData("\"collaborators\":[]")]
    [InlineData("\"collaborators\":{\"id\":\"c\"}")]
    [InlineData("\"collaborators\":[5,null,{},{\"id\":\"c\"},{\"name\":\"No id\"}]")]
    // Its own channel is no collaborator
    [InlineData("\"collaborators\":[{\"id\":\"a\",\"name\":\"Name a\"}]")]
    public async Task Without_others_the_video_shows_its_channel_as_before(string more)
    {
        var video = await ReadAsync(Video(more));
        Assert.Null(ChannelCredit.Of(video));
        foreach (var language in new[] { "en", "ar" })
        {
            var card = new VideoCardViewModel(video, new Localizer(language));
            Assert.Null(card.Credit);
            Assert.Equal(video.ChannelName.For(language), card.Attribution);
            Assert.Equal(card.Channel, card.Attribution);
        }
    }

    [Fact]
    public async Task A_bad_picture_address_or_a_channel_twice_does_not_spoil_the_rest()
    {
        var video = await ReadAsync(Video("""
            "collaborators":[{"id":"b","name":"B","avatarUrl":"javascript:alert(1)"},{"id":"b","name":"Again"},{"id":"d","name":"D","subscriberCount":"many"}]
            """));
        Assert.Equal(new[] { "b", "d" }, video.Collaborators.Select(c => c.Id));
        Assert.All(video.Collaborators, c => Assert.Null(c.AvatarUrl));
        Assert.Null(video.Collaborators[1].Subscribers);
    }

    [Fact]
    public async Task Search_results_and_recordings_name_the_channels_too()
    {
        var server = new Server
        {
            Answers =
            {
                ["GET /api/search"] = $$$"""{"results":[{"type":"video","id":"v1","video":{{{Video(Two)}}} },{"type":"video","id":"v2","video":{{{Video()}}} }],"nextCursor":null}""",
                ["GET /api/live-streams/s1"] = $$$"""{"success":true,"result":{"stream":{"id":"s1","title":"Lesson","status":"ended","vodUrl":"https://x/v.m3u8","channelId":"a","channelName":"Name a",{{{Three}}} } }}""",
            },
        };
        var http = new HttpClient(server);
        var client = new HttpViewerSearchClient(new HttpCatalogClient(http, Api), Api, http, null);
        var found = (await client.SearchAsync(new ViewerSearchQuery("lesson"), default)).Items;
        Assert.Equal("Name a and Name c", Plain(ChannelCredit.Of(found[0])!.Text(new Localizer("en")).Line));
        Assert.Null(ChannelCredit.Of(found[1]));

        var stream = await new HttpLiveClient(http, Api, _ => Task.FromResult<string?>(null)).GetStreamAsync("s1");
        Assert.Equal("Name a and 2 more", Plain(ChannelCredit.Of(stream)!.Text(new Localizer("en")).Line));
    }

    // Words

    [Fact]
    public async Task Two_names_show_whole_or_the_first_and_one_more()
    {
        var credit = ChannelCredit.Of(await ReadAsync(Video(Two)))!;
        var en = credit.Text(new Localizer("en"));
        Assert.Equal("and Name c", Plain(en.Rest(_ => true)));
        Assert.Equal("and 1 more", en.Rest(_ => false));
        var ar = credit.Text(new Localizer("ar"));
        Assert.Equal("قناة أ وقناة ج", Plain(ar.Line));
        Assert.Equal("وقناة أخرى", ar.Rest(_ => false));
    }

    [Fact]
    public async Task Three_or_more_are_always_the_first_and_a_number()
    {
        var credit = ChannelCredit.Of(await ReadAsync(Video(Three)))!;
        Assert.Equal("and 2 more", credit.Text(new Localizer("en")).Rest(_ => true));
        Assert.Null(credit.Text(new Localizer("ar")).Both);
        Assert.Equal(3, credit.Stack.Count());
    }

    // The list

    private sealed class Actions : IViewerCardActions
    {
        public readonly HashSet<string> Followed = new();
        public readonly List<string> Calls = new();
        public Exception? Error;

        public Task<ChannelSubscription> SubscriptionAsync(string id, CancellationToken token)
        {
            Calls.Add("read " + id);
            return Error == null ? Task.FromResult(new ChannelSubscription(Followed.Contains(id), 10)) : throw Error;
        }

        public Task<ChannelSubscription> SetSubscribedAsync(string id, bool on, CancellationToken token)
        {
            Calls.Add((on ? "subscribe " : "unsubscribe ") + id);
            if (Error != null) throw Error;
            if (on) Followed.Add(id);
            else Followed.Remove(id);
            return Task.FromResult(new ChannelSubscription(on, on ? 11 : 10));
        }

        public Task<bool> ToggleSubscriptionAsync(string id, CancellationToken token) => throw new NotSupportedException();
        public Task SetLikedAsync(string id, bool liked, CancellationToken token) => throw new NotSupportedException();
        public Task<IReadOnlyList<ViewerComment>> CommentsAsync(string id, CancellationToken token) => throw new NotSupportedException();
        public Task PostCommentAsync(string id, string text, CancellationToken token) => throw new NotSupportedException();
    }

    private static async Task<CreditedChannelsViewModel> ListAsync(Actions actions, string more = Three, List<string>? opened = null, Func<Task>? signIn = null)
    {
        var list = new CreditedChannelsViewModel(ChannelCredit.Of(await ReadAsync(Video(more)))!, actions, null, new Localizer("en"), id => opened?.Add(id), signIn ?? (() => Task.CompletedTask));
        await list.LoadAsync();
        return list;
    }

    [Fact]
    public async Task The_button_says_subscribed_only_when_every_channel_is_followed()
    {
        var actions = new Actions { Followed = { "a" } };
        var list = await ListAsync(actions);
        Assert.True(list.HasSubscribe);
        Assert.Equal((false, "Subscribe"), (list.FollowsAll, list.SubscribeText));
        await list.Rows[1].ToggleAsync();
        Assert.False(list.FollowsAll);
        await list.Rows[2].ToggleAsync();
        Assert.Equal((true, "Subscribed"), (list.FollowsAll, list.SubscribeText));
        await list.Rows[0].ToggleAsync();
        Assert.False(list.FollowsAll);
        // Each channel on its own, never all with one press
        Assert.Equal(new[] { "subscribe c", "subscribe b", "unsubscribe a" }, actions.Calls.Where(c => !c.StartsWith("read")));
    }

    [Fact]
    public async Task One_that_fails_says_so_in_its_row_and_the_others_stay()
    {
        var actions = new Actions();
        var list = await ListAsync(actions);
        actions.Error = new CatalogException("down");
        await list.Rows[1].ToggleAsync();
        Assert.True(list.Rows[1].Failed);
        Assert.NotEqual("", list.Rows[1].ErrorText);
        Assert.False(list.Rows[1].IsSubscribed);
        Assert.Equal("", list.Rows[0].ErrorText);
    }

    [Fact]
    public async Task Signed_out_a_press_asks_to_sign_in()
    {
        var asked = 0;
        var actions = new Actions { Error = new AuthRequiredException("Sign in required") };
        var list = await ListAsync(actions, signIn: () =>
        {
            asked++;
            return Task.CompletedTask;
        });
        Assert.Equal((false, "Subscribe"), (list.FollowsAll, list.SubscribeText));
        await list.Rows[0].ToggleAsync();
        Assert.Equal(1, asked);
        Assert.False(list.Rows[0].Failed);
    }

    [Fact]
    public async Task Made_for_kids_is_names_only()
    {
        var actions = new Actions();
        var opened = new List<string>();
        var list = await ListAsync(actions, "\"madeForKids\":true," + Three, opened);
        Assert.True(list.NamesOnly);
        Assert.False(list.HasSubscribe);
        Assert.All(list.Rows, r => Assert.Equal((false, false, ""), (r.CanOpen, r.CanSubscribe, r.SubscribersText)));
        list.Rows[1].Open();
        await list.Rows[1].ToggleAsync();
        Assert.Empty(opened);
        Assert.Empty(actions.Calls);
        Assert.Equal(new[] { "Name a", "Name c", "Name b" }, list.Rows.Select(r => r.Name));
    }

    // Comments

    [Fact]
    public async Task A_comment_by_a_channel_of_the_video_carries_its_name_and_role()
    {
        var server = new Server
        {
            Answers =
            {
                ["GET /api/videos/v1/comments"] = """
                    {"success":true,"result":{"comments":[
                      {"id":"1","text":"From the owner","authorRole":"creator","author":{"displayName":"Name a","displayNameLocalized":{"ar":"قناة أ"}}},
                      {"id":"2","text":"From the other","authorRole":"collaborator","author":{"displayName":"Name c"}},
                      {"id":"3","text":"From a viewer","author":{"displayName":"Somebody"}}]}}
                    """,
            },
        };
        var http = new HttpClient(server);
        var comments = await new HttpViewerSearchClient(new HttpCatalogClient(http, Api), Api, http, null).CommentsAsync("v1", default);
        Assert.Equal(new[] { "creator", "collaborator", null }, comments.Select(c => c.Role));
        Assert.Equal("قناة أ", comments[0].Author!.For("ar"));
        Assert.Equal(new ViewerComment("From a viewer"), comments[2]);
    }

    // The channel's tabs

    [Theory]
    [InlineData(""","hasCollaborations":{"videos":false,"shorts":true,"live":false}""", new[] { "home", "videos", "shorts" })]
    [InlineData("", new[] { "home", "videos" })]
    // Counts are numbers only: a flag among them is none
    [InlineData(""","hasCollaborations":null""", new[] { "home", "videos" })]
    public async Task A_tab_without_own_videos_shows_when_it_holds_credited_ones(string more, string[] tabs)
    {
        var server = new Server
        {
            Answers =
            {
                ["GET /api/channels/b"] = """{"id":"b","name":"Name b"}""",
                ["GET /api/channels/b/tabs"] = $$"""
                    {"defaultTab":"videos","tabs":[{"id":"home","visible":true,"position":0},{"id":"videos","visible":true,"position":1},{"id":"shorts","visible":true,"position":2}],
                     "counts":{"videos":0,"shorts":0,"live":0}{{more}}}
                    """,
                ["GET /api/channels/b/videos"] = """{"data":[],"cursor":null}""",
            },
        };
        var http = new HttpClient(server);
        var channel = await new HttpViewerSearchClient(new HttpCatalogClient(http, Api), Api, http, null).ChannelAsync("b", default);
        Assert.Equal(tabs, channel.Tabs.Select(t => t.Id));
    }

    // The channel's Home section

    private sealed class NoBrowser : IBrowserLauncher
    {
        public void Open(Uri uri) { }
    }

    [Theory]
    [InlineData("null", "en", "Collaborations")]
    [InlineData("null", "ar", "التعاونات")]
    // What the channel's own team gets while it set no title: the stored word of the type
    [InlineData("\"collaborations section\"", "en", "Collaborations")]
    [InlineData("\"collaborations section\"", "ar", "التعاونات")]
    [InlineData("\"With friends\"", "en", "With friends")]
    public async Task The_home_section_is_one_row_newest_first_under_its_own_name(string title, string language, string heading)
    {
        var server = new Server
        {
            Answers =
            {
                ["GET /api/channels/b"] = """{"id":"b","name":"Name b"}""",
                ["GET /api/channels/b/tabs"] = """{"defaultTab":"home","tabs":[{"id":"home","visible":true,"position":0}]}""",
                ["GET /api/channels/b/sections/populated"] = $$$"""
                    {"success":true,"result":{"sections":[
                      {"id":"s0","type":"recent_uploads","title":"Nothing here","isEmpty":false,"populatedContent":{"videos":[]}},
                      {"id":"s1","type":"collaborations","title":{{{title}}},"isEmpty":false,"populatedContent":{
                        "videos":[{"id":"new","title":"New","channelId":"a","channelName":"Name a","publishedAt":"2026-12-20T10:00:00.000Z"},
                                  {"id":"old","title":"Old","channelId":"a","channelName":"Name a","dateCreated":"2026-12-01T10:00:00.000Z"}],
                        "streams":[{"id":"rec","title":"Rec","status":"ended","channelId":"a","actualStartTime":"2026-12-10T09:00:00.000Z","actualEndTime":"2026-12-10T10:00:00.000Z"}]}},
                      {"id":"s2","type":"collaborations","title":"Empty too","isEmpty":false,"populatedContent":{"videos":[],"streams":[]}}]}}
                    """,
            },
        };
        var http = new HttpClient(server);
        var client = new HttpViewerSearchClient(new HttpCatalogClient(http, Api), Api, http, null);
        var localizer = new Localizer(language);
        var navigator = new Navigator();
        var settings = new SettingsStore(Path.Combine(Path.GetTempPath(), "aun-" + Guid.NewGuid().ToString("n"), "settings.json"));
        var search = new ViewerSearchViewModel(client, new AppSettings(), settings, navigator, localizer, new Uri("https://site.test/"), new NoBrowser());
        var page = new ViewerBrowsePageViewModel(new Route.Channel("b", "home"), navigator, search,
            new ViewerNavigationViewModel(navigator, search, new HttpEventsClient(http, Api)), localizer, default);
        await page.LoadAsync();
        Assert.Equal(new[] { heading, "new", "rec", "old" }, page.Rows.Select(r => r.Item?.Id ?? r.Live?.Id ?? r.Label));
    }

    // Notices

    private static NotificationEntry Notice(string key, params (string Key, string Value)[] parameters) =>
        new("n1", "system", "collaborations", key, "Title", true, 0, parameters.ToDictionary(p => p.Key, p => p.Value), "/studio/collaborations/c1");

    private static NotificationsViewModel Inbox(INotificationsClient client, string language) => new(client, new Localizer(language));

    [Theory]
    [InlineData("collaborationInvited", "Name a invited Name b to collaborate on “Lesson”. Open it to accept or decline.")]
    [InlineData("collaborationAccepted", "Name b is now a collaborator on “Lesson”.")]
    [InlineData("collaborationDeclined", "Name b declined to collaborate on “Lesson”.")]
    [InlineData("collaborationWithdrawn", "Name b is no longer a collaborator on “Lesson”.")]
    [InlineData("collaborationRemoved", "Name a removed Name b from the collaborators on “Lesson”.")]
    [InlineData("collaborationFileReplaced", "Name a replaced the video file of “Lesson”, which Name b collaborates on. You can leave the collaboration.")]
    [InlineData("collaborationAudienceChanged", "Name a changed whether “Lesson” is made for kids. Name b collaborates on it and can leave.")]
    [InlineData("collaborationTakenDown", "“Lesson”, which Name b collaborates on, was taken down. This does not count against your channel.")]
    [InlineData("collaborationRemovedByTeam", "team removed Name b from the collaborators on “Lesson”. Reason: Spam")]
    [InlineData("collaborationCancelledByTeam", "team cancelled the invitation for Name b to collaborate on “Lesson”.")]
    public void Each_notice_says_who_and_which_video(string key, string expected)
    {
        var entry = Notice(key, ("ownerChannel", "Name a"), ("channel", "Name b"), ("channel_ar", "قناة ب"), ("videoTitle", "Lesson"), ("reason", "Spam"));
        var client = new HttpNotificationsClient(new HttpClient(new Server()), Api, _ => Task.FromResult<string?>(null));
        Assert.EndsWith(expected, Plain(Inbox(client, "en").TitleFor(entry)));
        var arabic = Plain(Inbox(client, "ar").TitleFor(entry));
        Assert.Contains("قناة ب", arabic);
        Assert.Contains("Lesson", arabic);
        Assert.DoesNotContain("{", arabic);
        Assert.NotEqual("notifications.title." + key, new Localizer("ar")["notifications.title." + key]);
    }

    [Theory]
    [InlineData("""["uploads","collaborations"]""", """{"collaborations":false}""", false)]
    [InlineData("""["uploads","collaborations"]""", """{"uploads":true}""", true)]
    [InlineData("""["uploads"]""", """{"uploads":true}""", null)]
    public async Task The_setting_is_there_only_while_the_server_lists_it(string categories, string settings, bool? expected)
    {
        var answer = $$$"""{"success":true,"result":{"categories":{{{categories}}},"settings":{{{settings}}}}}""";
        var server = new Server { Answers = { ["GET /api/notifications/settings"] = answer, ["PUT /api/notifications/settings"] = answer } };
        var client = new HttpNotificationsClient(new HttpClient(server), Api, _ => Task.FromResult<string?>("token"));
        Assert.Equal(expected, await client.GetCollaborationNoticesAsync());
        await client.SetCollaborationNoticesAsync(false);
        Assert.Equal("""PUT /api/notifications/settings {"settings":{"collaborations":false}}""", server.Sent.Last());
    }
}
