using System.Text;
using System.Text.Json;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Analytics;
using AlUmmahNow.Studio.Demo;
using AlUmmahNow.Studio.Shell;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

/// <summary>Studio shell parity: the web nav's order and role rules, and the switcher's channel actions.</summary>
public sealed class StudioShellNavTests : IDisposable
{
    private readonly FakeHttpServer _server = new();
    private readonly StudioHttpClient _http;
    private readonly FakeAccounts _accounts = new();
    private readonly FakeTransport _transport = new();

    public StudioShellNavTests()
    {
        _http = new StudioHttpClient(new Uri(_server.BaseUri, "v1"), _ => Task.FromResult("tok"), "AlUmmahNowStudio/test", "en");
        _transport.Responses["get_ChannelAccessList"] = _ => FakeTransport.Json(new
        {
            data = new object[]
            {
                new { id = "c1", userId = "u1", name = "Noor Channel", handle = "noor", isMain = true, role = "owner", capabilities = Array.Empty<string>() },
                new { id = "c2", userId = "u9", name = "Masjid Media Team", isMain = false, role = "editor", capabilities = new[] { "channel.speak", "video.upload", "video.view_private", "video.edit", "video.delete", "video.schedule", "post.manage", "playlist.manage" } },
                new { id = "c3", userId = "u8", name = "Moderators", isMain = false, role = "moderator", capabilities = new[] { "channel.speak", "comment.moderate", "live.moderate" } },
            },
        });
        _transport.Responses["get_AnalyticsChannelGet"] = _ => FakeTransport.Json(new { recentMetrics = Array.Empty<object>() });
        _accounts.Saved.Add(new StudioAccount("u1", "noor@example.org", "Noor", null, null, false));
        _accounts.ActiveId = "u1";
    }

    public void Dispose()
    {
        _http.Dispose();
        _server.Dispose();
    }

    private async Task<(StudioShellViewModel Shell, StudioPages Pages)> ShellAsync()
    {
        var api = new StudioApiClient(_transport);
        var shell = new StudioShellViewModel(_accounts, api);
        var analytics = new AnalyticsViewModel(shell, api);
        var pages = new StudioPages(shell, analytics, StudioPages.Videos);
        await shell.InitializeAsync();
        await analytics.LoadAsync();
        return (shell, pages);
    }

    [Fact]
    public void NavFollowsTheWebOrderWithTheDesktopToolsBeforeBrandAndSettings()
    {
        Assert.Equal(new[] { "dashboard", "uploads", "videos", "live", "youtube", "posts", "duplicates", "analytics", "reports", "comments", "playlists", "customization", "social", "site", "captions", "encode", "timeline", "widgets", "general", "permissions", "brand", "settings" }, StudioPages.All);
    }

    [Fact]
    public async Task DesktopWidgetsAreOnlyWhereThePlatformHasThemAndSomebodyCanSeeTheNumbers()
    {
        var (shell, pages) = await ShellAsync();
        // Linux: no page, no explanation
        Assert.False(pages.IsVisible(StudioPages.Widgets));
        var told = 0;
        pages.Changed += (_, _) => told++;
        pages.HasWidgets = true;
        Assert.True(pages.IsVisible(StudioPages.Widgets));
        Assert.Equal(1, told);
        // The channel open is one without analytics: the widgets can show another of the account's
        shell.SelectChannel(shell.Channels.Single(c => c.Id == "c2"));
        Assert.True(pages.IsVisible(StudioPages.Widgets));
    }

    [Fact]
    public async Task EachRoleSeesTheWebNavItemsItsCapabilitiesAllow()
    {
        var (shell, pages) = await ShellAsync();
        Assert.Contains(StudioPages.Analytics, StudioPages.All.Where(pages.IsVisible));
        Assert.Contains(StudioPages.Videos, StudioPages.All.Where(pages.IsVisible));

        // Editor: no Analytics or Reports (analytics.view), no Live (live.manage / live.moderate)
        shell.SelectChannel(shell.Channels.Single(c => c.Id == "c2"));
        var editor = StudioPages.All.Where(pages.IsVisible).ToList();
        Assert.DoesNotContain(StudioPages.Analytics, editor);
        Assert.DoesNotContain(StudioPages.Reports, editor);
        Assert.DoesNotContain(StudioPages.Live, editor);
        Assert.Contains(StudioPages.Videos, editor);
        Assert.Contains(StudioPages.Captions, editor);

        // Moderator: no Videos, Upload or Captions (Live follows the live feature, off here), and the page moves off Videos
        shell.SelectChannel(shell.Channels.Single(c => c.Id == "c3"));
        var moderator = StudioPages.All.Where(pages.IsVisible).ToList();
        Assert.DoesNotContain(StudioPages.Videos, moderator);
        Assert.DoesNotContain(StudioPages.Uploads, moderator);
        Assert.DoesNotContain(StudioPages.Captions, moderator);
        Assert.DoesNotContain(StudioPages.Analytics, moderator);
        Assert.Contains(StudioPages.Settings, moderator);
        Assert.Equal(moderator[0], pages.Current);

        // Back on the owner's channel, Videos (still the one asked for) comes back
        shell.SelectChannel(shell.Channels.Single(c => c.Id == "c1"));
        Assert.Equal(StudioPages.Videos, pages.Current);
    }

    [Fact]
    public async Task ASubscriberThatThrowsDoesNotStopTheChannelSwitchReachingTheOthers()
    {
        var (shell, pages) = await ShellAsync();
        // Windows (#148 brand-team): the pages' redraw threw, and the brand kit and channel actions stayed on the owner's channel.
        pages.Changed += (_, _) => throw new InvalidOperationException("Element is already the child of another element");
        var heard = 0;
        shell.ChannelChanged += (_, _) => heard++;
        shell.SelectChannel(shell.Channels.Single(c => c.Id == "c2"));
        Assert.Equal(1, heard);
        Assert.Equal("c2", shell.ActiveChannel?.Id);
    }

    [Fact]
    public async Task CreateSendsTheNameAndReadsTheNewId()
    {
        _server.Routes["POST /v1/api/channels"] = _ => FakeHttpServer.Answer.Json(200, """{"success":true,"result":{"channel":{"id":"c-new","name":"Halaqa"}}}""");
        var id = await new StudioChannelsClient(_http).CreateChannelAsync("  Halaqa ");
        Assert.Equal("c-new", id);
        var seen = Assert.Single(_server.Requests);
        using var body = JsonDocument.Parse(Encoding.UTF8.GetString(seen.Body));
        Assert.Equal("Halaqa", body.RootElement.GetProperty("name").GetString());
        Assert.False(seen.Headers.ContainsKey("channelId"));
    }

    [Fact]
    public async Task LeaveRemovesTheCallerFromTheChannel()
    {
        _server.Routes["DELETE /v1/api/channels/c2/members/u1"] = _ => FakeHttpServer.Answer.Json(200, """{"success":true}""");
        await new StudioChannelsClient(_http).LeaveChannelAsync("c2", "u1");
        var seen = Assert.Single(_server.Requests);
        Assert.Equal("c2", seen.Headers["channelId"]);
    }

    [Theory]
    [InlineData("terms_required", 403, "studio.channelActions.termsRequired")]
    [InlineData(null, 409, "studio.channelActions.nameTaken")]
    [InlineData(null, 500, "studio.channelActions.createFailed")]
    public async Task CreateSaysWhyItFailed(string? code, int status, string key)
    {
        var (shell, _) = await ShellAsync();
        var vm = new ChannelActionsViewModel(shell, new FailingChannels(StudioApiException.FromServer("no", status, code))) { NewName = "Halaqa" };
        Assert.False(await vm.CreateAsync());
        Assert.Equal(key, vm.CreateErrorKey);
        Assert.Equal("Halaqa", vm.NewName);
    }

    [Theory]
    [InlineData("en", 3, "You can own up to 3 channels")]
    [InlineData("ar", 3, "يمكنك امتلاك ٣ قنوات كحد أقصى")]
    [InlineData("ar", 1, "يمكنك امتلاك قناة واحدة كحد أقصى")]
    [InlineData("ar", 2, "يمكنك امتلاك قناتين كحد أقصى")]
    [InlineData("ar", 25, "يمكنك امتلاك ٢٥ قناة كحد أقصى")]
    [InlineData("en", 1, "You can own up to 1 channel")]
    [InlineData("en", null, "You have reached the number of channels you can own.")]
    public async Task CreateSaysTheChannelLimit(string language, int? max, string expected)
    {
        var (shell, _) = await ShellAsync();
        var vm = new ChannelActionsViewModel(shell, new FailingChannels(StudioApiException.FromServer("no", 403, "channel_limit", maxChannels: max))) { NewName = "Halaqa" };
        Assert.False(await vm.CreateAsync());
        Assert.Equal(expected, vm.CreateError(new Localizer(language)));
    }

    [Fact]
    public async Task TheServersChannelLimitIsRead()
    {
        _server.Routes["POST /v1/api/channels"] = _ => FakeHttpServer.Answer.Json(403, """{"error":"Channel limit reached","code":"channel_limit","maxChannels":2}""");
        var ex = await Assert.ThrowsAsync<StudioApiException>(() => new StudioChannelsClient(_http).CreateChannelAsync("Halaqa"));
        Assert.Equal("channel_limit", ex.Code);
        Assert.Equal(2, ex.MaxChannels);
    }

    [Theory]
    [InlineData("en", "Leave Masjid Media Team?")]
    [InlineData("ar", "مغادرة Masjid Media Team؟")]
    public void TheConfirmHeadingTakesTheArguments(string language, string heading)
    {
        var text = ConfirmText.Of(new Localizer(language), "studio.switcher.leaveConfirm", new object[] { "Masjid Media Team" });
        Assert.Equal(heading, text.Heading);
        Assert.DoesNotContain("{0}", text.Heading);
        Assert.DoesNotContain("{0}", text.Body);
        Assert.Equal(new Localizer(language)["studio.switcher.leaveConfirm.ok"], text.Ok);
    }

    [Fact]
    public async Task CreateNeedsANameAndClearsItOnSuccess()
    {
        var (shell, _) = await ShellAsync();
        var demo = new DemoStudioChannels();
        var vm = new ChannelActionsViewModel(shell, demo);
        Assert.False(vm.CanCreate);
        vm.NewName = "   ";
        Assert.False(vm.CanCreate);
        vm.NewName = new string('x', StudioChannelsClient.MaxNameLength + 1);
        Assert.False(vm.CanCreate);
        vm.NewName = " Halaqa ";
        Assert.True(await vm.CreateAsync());
        Assert.Equal(new[] { "Halaqa" }, demo.Created);
        Assert.Equal("", vm.NewName);
    }

    [Fact]
    public async Task OnlyAChannelThePersonHelpsRunCanBeLeftAndItAsksFirst()
    {
        var (shell, _) = await ShellAsync();
        var demo = new DemoStudioChannels();
        var asked = new List<(string Key, object[] Args)>();
        var answer = false;
        var vm = new ChannelActionsViewModel(shell, demo) { Confirm = (k, a) => { asked.Add((k, a)); return Task.FromResult(answer); } };
        Assert.False(vm.CanLeave);

        shell.SelectChannel(shell.Channels.Single(c => c.Id == "c2"));
        Assert.True(vm.CanLeave);
        await vm.LeaveAsync();
        Assert.Equal("studio.switcher.leaveConfirm", Assert.Single(asked).Key);
        Assert.Equal("Masjid Media Team", asked[0].Args[0]);
        Assert.Empty(demo.Left);

        answer = true;
        await vm.LeaveAsync();
        Assert.Equal(new[] { "c2" }, demo.Left);
    }

    [Fact]
    public void ViewChannelOpensItsHandleOrIdShortLink()
    {
        var withHandle = new StudioChannel("c1", "Noor", "noor", null, true, ChannelRole.Owner, Array.Empty<string>(), false);
        var withoutHandle = new StudioChannel("c2", "Team", null, null, false, ChannelRole.Editor, Array.Empty<string>(), false);
        Assert.Contains("noor", ChannelActionsViewModel.ViewLink(withHandle, "qa.alummahnow.link", "ar"));
        Assert.Contains("c2", ChannelActionsViewModel.ViewLink(withoutHandle, "qa.alummahnow.link", "en"));
    }

    private sealed class FailingChannels : IStudioChannelsApi
    {
        private readonly Exception _error;
        public FailingChannels(Exception error) => _error = error;
        public Task<string> CreateChannelAsync(string name, CancellationToken cancellationToken = default) => Task.FromException<string>(_error);
        public Task LeaveChannelAsync(string channelId, string userId, CancellationToken cancellationToken = default) => Task.FromException(_error);
    }
}
