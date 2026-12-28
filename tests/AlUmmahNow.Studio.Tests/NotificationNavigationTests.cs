using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Analytics;
using AlUmmahNow.Studio.Shell;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

/// <summary>A click on a notification in the bell opens its screen in the right channel, else its page on the website.</summary>
public sealed class NotificationNavigationTests : IDisposable
{
    private const string Site = "https://videos.example.test";
    private readonly FakeAccounts _accounts = new();
    private readonly FakeTransport _transport = new();
    private readonly FakeHttpServer _server = new();
    private readonly StudioHttpClient _http;
    private readonly List<string> _opened = new();
    private readonly List<string> _features = new() { "upload", "live", "youtubeImport" };

    public NotificationNavigationTests()
    {
        _http = new StudioHttpClient(new Uri(_server.BaseUri, "v1"), _ => Task.FromResult("tok"), "AlUmmahNowStudio/test", "en");
        _server.On("GET /v1/api/live-streams", 200, """{"success":true,"result":{"data":[{"id":"s1","title":"Friday khutbah","status":"scheduled","kind":"live"}]}}""");
        _transport.Responses["get_ChannelAccessList"] = _ => FakeTransport.Json(new
        {
            data = new object[]
            {
                new { id = "c1", userId = "u1", name = "One", isMain = true, role = "owner", capabilities = Array.Empty<string>() },
                new { id = "c2", userId = "u1", name = "Two", isMain = false, role = "owner", capabilities = Array.Empty<string>() },
                new { id = "c3", userId = "u9", name = "Three", isMain = false, role = "moderator", capabilities = new[] { "comment.moderate" } },
            },
        });
        _transport.Responses["GET " + FeaturesClient.Route] = _ => FakeTransport.Json(new { version = 1, features = _features.ToDictionary(f => f, _ => true) });
        _transport.Responses["get_AnalyticsChannelGet"] = _ => FakeTransport.Json(new { recentMetrics = Array.Empty<object>() });
        _transport.Responses["get_VideoFetch"] = r => r.PathParams["id"] switch
        {
            "v1" => FakeTransport.Json(new { id = "v1", title = "Lesson", channelId = "c2" }),
            "v3" => FakeTransport.Json(new { id = "v3", title = "Lesson", channelId = "c3" }),
            "v9" => FakeTransport.Json(new { id = "v9", title = "Lesson", channelId = "c9" }),
            _ => throw new StudioApiException("gone", 404),
        };
        _accounts.Saved.Add(new StudioAccount("u1", null, "Noor", null, "c1", false));
        _accounts.ActiveId = "u1";
    }

    public void Dispose()
    {
        _http.Dispose();
        _server.Dispose();
    }

    private async Task<StudioShellViewModel> OpenAsync(string key, string path, string language = "en", Func<Task<bool>>? leave = null)
    {
        _opened.Clear();
        var api = new StudioApiClient(_transport);
        var shell = new StudioShellViewModel(_accounts, api, new FeaturesClient(_transport));
        var pages = new StudioPages(shell, new AnalyticsViewModel(shell, api));
        await shell.InitializeAsync();
        shell.BeforeIdentityChange = leave;
        await NotificationNavigation.OpenAsync(
            new NotificationEntry("n1", "creator", "x", key, "Title", true, 0, actionUrl: path), Site, language, shell, pages, api, new StudioServicesClient(_http),
            new NotificationScreens
            {
                ShowPage = page => _opened.Add(page),
                EditVideo = id => _opened.Add("edit " + id),
                ShowHeldComments = () => _opened.Add("held"),
                OpenStream = stream =>
                {
                    _opened.Add("stream " + stream.Id);
                    return Task.CompletedTask;
                },
                OpenBrowser = uri => _opened.Add(uri.AbsoluteUri),
                FindCollaboration = async id =>
                {
                    try
                    {
                        return await new StudioServicesClient(_http).CollaborationAsync(id);
                    }
                    catch (StudioApiException)
                    {
                        return null;
                    }
                },
                OpenCollaboration = row =>
                {
                    _opened.Add("collaboration " + row.Id);
                    return Task.CompletedTask;
                },
            });
        return shell;
    }

    [Theory]
    [InlineData("uploadReady", "/video/v1", "c2", "edit v1")]
    [InlineData("uploadFailed", "/video/v1/edit", "c2", "edit v1")]
    [InlineData("reviewApproved", "/studio/video/v1/edit", "c2", "edit v1")]
    [InlineData("reviewRejected", "/studio/c2/content/live/s1", "c2", "live|stream s1")]
    [InlineData("reviewRejected", "/studio/c2/content/posts", "c2", "posts")]
    [InlineData("reviewRejected", "/studio", "c1", "dashboard")]
    [InlineData("premiereCancelled", "/studio/c2/content/live", "c2", "live")]
    [InlineData("youtubeImportFinished", "/studio/c2/content/youtube?import=i1", "c2", "youtube")]
    [InlineData("channelRoleChanged", "/studio/c2", "c2", "dashboard")]
    [InlineData("channelRoleChanged", "/settings/channel/c2/team", "c2", "permissions")]
    [InlineData("channelInviteAccepted", "/settings/channel/c2/team", "c2", "permissions")]
    [InlineData("channelMemberLeft", "/settings/channel/c2/team", "c2", "permissions")]
    [InlineData("channelDesignResetByTeam", "/studio/c2/customisation/design", "c2", "customization")]
    [InlineData("videoCommentHeld", "/studio/c2/comments?tab=held", "c2", "comments|held")]
    [InlineData("postCommentHeld", "/studio/c2/comments?tab=held", "c2", "comments|held")]
    [InlineData("commentEditHeld", "/studio/c3/comments?tab=held", "c3", "comments|held")]
    public async Task What_Studio_has_a_screen_for_opens_in_its_channel(string key, string path, string channel, string opened)
    {
        foreach (var language in new[] { "en", "ar" })
        {
            var shell = await OpenAsync(key, path, language);
            Assert.Equal(opened.Split('|'), _opened);
            Assert.Equal(channel, shell.ActiveChannel!.Id);
        }
    }

    [Theory]
    [InlineData(true, true, "videos|collaboration i1", "c2")]
    // Off, or an invitation this account cannot read: the website says why
    [InlineData(false, true, "https://videos.example.test/studio/collaborations/i1", null)]
    [InlineData(true, false, "https://videos.example.test/studio/collaborations/i1", null)]
    public async Task An_invitation_opens_in_the_invited_channel(bool on, bool found, string opened, string? channel)
    {
        if (on) _features.Add(UserFeatures.Collaborations);
        if (found)
        {
            _server.On("GET /v1/api/collaborations/i1", 200, """
                {"success":true,"data":{"id":"i1","state":"waiting","channel":{"id":"c2","name":"Two"},"ownerChannel":{"id":"x","name":"Name x"},"canAnswer":true}}
                """);
        }

        var shell = await OpenAsync("collaborationInvited", "/studio/collaborations/i1");
        Assert.Equal(opened.Split('|'), _opened.Select(o => o.Replace("/en/", "/")));
        if (channel != null) Assert.Equal(channel, shell.ActiveChannel!.Id);
    }

    [Theory]
    [InlineData("newVideo", "/video/v1")]
    [InlineData("liveStarted", "/live/s1")]
    [InlineData("liveSoon", "/live/s1")]
    [InlineData("premiereCancelled", "/live/s1")]
    [InlineData("newPost", "/post/p1")]
    [InlineData("commentReply", "/video/v1")]
    [InlineData("newComment", "/video/v1")]
    [InlineData("newSubscriber", "/channels/c8")]
    [InlineData("accountWarning", "/community-guidelines")]
    [InlineData("reviewNeeded", "/moderation/review/r1")]
    [InlineData("channelInviteReceived", "/settings/channel-invites")]
    [InlineData("channelMemberRemoved", "/channels/c8")]
    [InlineData("tierRequestApproved", "/upgrade")]
    [InlineData("tierRequestDeclined", "/upgrade")]
    [InlineData("tierRequestReceived", "/upgrade")]
    [InlineData("tierChanged", "/upgrade")]
    [InlineData("channelMovedIn", "/channels/c1")]
    [InlineData("channelMovedOutByTeam", "/channels/c1")]
    [InlineData("channelMovedOutByTeamWithReason", "/channels/c1")]
    [InlineData("channelHandleChangedByTeam", "/channels/c1")]
    [InlineData("channelMoveOffered", "/channel-moves/m1")]
    [InlineData("channelMoveAccepted", "/channel-moves/m1")]
    [InlineData("channelMoveDeclined", "/channel-moves/m1")]
    [InlineData("channelMoveCancelled", "/channel-moves/m1")]
    [InlineData("channelMoveStopped", "/channel-moves/m1")]
    // Not this account's, gone, or hidden by the role
    [InlineData("reviewRejected", "/studio/c9/content/posts")]
    [InlineData("reviewRejected", "/studio/c2/content/live/gone")]
    [InlineData("reviewRejected", "/studio/c3/content/posts")]
    [InlineData("channelInviteAccepted", "/settings/channel/c3/team")]
    [InlineData("uploadReady", "/video/v3")]
    [InlineData("uploadReady", "/video/v9")]
    [InlineData("uploadReady", "/video/gone")]
    public async Task The_rest_opens_on_the_website_in_the_apps_language(string key, string path)
    {
        foreach (var language in new[] { "en", "ar" })
        {
            await OpenAsync(key, path, language);
            Assert.Equal(new[] { $"{Site}/{language}{path}" }, _opened);
        }
    }

    [Fact]
    public async Task A_page_whose_feature_is_off_opens_on_the_website()
    {
        _features.Clear();
        await OpenAsync("youtubeImportFinished", "/studio/c2/content/youtube?import=i1", "ar");
        Assert.Equal(new[] { Site + "/ar/studio/c2/content/youtube?import=i1" }, _opened);
        await OpenAsync("reviewApproved", "/studio/c2/content/live/s1");
        Assert.Equal(new[] { Site + "/en/studio/c2/content/live/s1" }, _opened);
    }

    [Fact]
    public async Task Someone_who_stays_with_their_stream_stays_there()
    {
        var shell = await OpenAsync("channelRoleChanged", "/studio/c2", leave: () => Task.FromResult(false));
        Assert.Empty(_opened);
        Assert.Equal("c1", shell.ActiveChannel!.Id);
    }

    [Fact]
    public async Task Another_site_opens_nothing()
    {
        await OpenAsync("newVideo", "https://evil.example/video/v1");
        Assert.Empty(_opened);
    }
}
