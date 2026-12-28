using System.Net;
using AlUmmahNow.App.Demo;
using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Live;
using AlUmmahNow.App.Navigation;
using AlUmmahNow.App.Services;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Temporary;
using Xunit;

namespace AlUmmahNow.App.Tests;

/// <summary>The channel row of the watch page, and the channel's name wherever a video shows it (#227).</summary>
public class WatchChannelTests
{
    private static readonly Uri Api = new("https://api.test");

    private sealed class Handler : HttpMessageHandler
    {
        public readonly List<string> Sent = new();
        public Func<HttpRequestMessage, (HttpStatusCode, string)> Answer = _ => (HttpStatusCode.OK, "{}");

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Sent.Add(r.Method + " " + r.RequestUri!.PathAndQuery + (r.Headers.Authorization == null ? "" : " signed"));
            var (status, body) = Answer(r);
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
        }
    }

    private sealed class Actions : IViewerCardActions
    {
        public ChannelSubscription Now = new(false, 1200);
        public Exception? Error;
        public TaskCompletionSource? Gate;
        public readonly List<string> Calls = new();

        public async Task<ChannelSubscription> SubscriptionAsync(string channelId, CancellationToken token)
        {
            Calls.Add("read " + channelId);
            if (Gate != null) await Gate.Task;
            return Error == null ? Now : throw Error;
        }

        public Task<ChannelSubscription> SetSubscribedAsync(string channelId, bool subscribed, CancellationToken token)
        {
            Calls.Add((subscribed ? "subscribe " : "unsubscribe ") + channelId);
            if (Error != null) throw Error;
            return Task.FromResult(Now = new ChannelSubscription(subscribed, Now.Subscribers + (subscribed ? 1 : -1)));
        }

        public Task<bool> ToggleSubscriptionAsync(string channelId, CancellationToken token) => throw new NotSupportedException();
        public Task SetLikedAsync(string videoId, bool liked, CancellationToken token) => throw new NotSupportedException();
        public Task<IReadOnlyList<ViewerComment>> CommentsAsync(string videoId, CancellationToken token) => throw new NotSupportedException();
        public Task PostCommentAsync(string videoId, string text, CancellationToken token) => throw new NotSupportedException();
    }

    private static Video Named(string? channelId = "ch1") => new()
    {
        Id = "v1",
        ChannelId = channelId,
        OwnerId = "u1",
        ChannelAvatarUrl = "https://images.test/logo.jpg",
        ChannelName = new LocalizedText("Ahmad Al-Sayed", new Dictionary<string, string> { ["ar"] = "أحمد السيد" }),
    };

    private static WatchChannelViewModel Row(Actions? actions, string language = "en", ViewerIdentityViewModel? viewer = null, Video? video = null, Action<string>? open = null, Func<Task>? signIn = null) =>
        new(video ?? Named(), actions, viewer, new Localizer(language), open ?? (_ => { }), signIn ?? (() => Task.CompletedTask));

    private static async Task<Video> Read(string json)
    {
        var handler = new Handler { Answer = _ => (HttpStatusCode.OK, json) };
        return await new HttpCatalogClient(new HttpClient(handler), Api).GetVideoAsync("v1");
    }

    [Theory]
    [InlineData("""{"channelName":"Ahmad Al-Sayed","channelNameLocalized":{"en":"Ahmad Al-Sayed","ar":" أحمد السيد "}}""", "Ahmad Al-Sayed", "أحمد السيد")]
    [InlineData("""{"channelName":"Ahmad Al-Sayed"}""", "Ahmad Al-Sayed", "Ahmad Al-Sayed")]
    [InlineData("""{"channelName":"Ahmad Al-Sayed","channelNameLocalized":{"ar":"  "}}""", "Ahmad Al-Sayed", "Ahmad Al-Sayed")]
    [InlineData("""{"channelName":" ","channelNameLocalized":{"ar":"أحمد السيد"}}""", "أحمد السيد", "أحمد السيد")]
    [InlineData("""{"channelName":null,"channelNameLocalized":null}""", "", "")]
    [InlineData("""{"channelNameLocalized":{"ar":5}}""", "", "")]
    public async Task The_channel_name_follows_the_language_by_the_website_rule(string json, string english, string arabic)
    {
        var video = await Read(json);
        Assert.Equal(english, video.ChannelName.For("en"));
        Assert.Equal(arabic, video.ChannelName.For("ar"));
        Assert.Equal(english, new VideoCardViewModel(video, new Localizer("en")).Channel);
        Assert.Equal(arabic, new VideoCardViewModel(video, new Localizer("ar")).Channel);
    }

    [Fact]
    public async Task A_video_carries_its_channel_logo_and_owner()
    {
        var video = await Read("""{"id":"v1","channelId":"ch1","userId":"u1","channelAvatarUrl":"https://images.test/logo.jpg"}""");
        Assert.Equal(("ch1", "u1", "https://images.test/logo.jpg"), (video.ChannelId, video.OwnerId, video.ChannelAvatarUrl));
    }

    [Theory]
    [InlineData("en", "Ahmad Al-Sayed")]
    [InlineData("ar", "أحمد السيد")]
    public async Task A_live_stream_and_the_history_name_the_channel_in_the_language(string language, string channel)
    {
        const string names = "\"channelName\":\"Ahmad Al-Sayed\",\"channelNameLocalized\":{\"ar\":\"أحمد السيد\"}";
        var handler = new Handler
        {
            Answer = r => (HttpStatusCode.OK, r.RequestUri!.AbsolutePath == "/api/watch-history"
                ? "{\"entries\":[{\"videoId\":\"v1\",\"videoTitle\":\"Reflections\"," + names + "}]}"
                : "{\"result\":{\"data\":[{\"id\":\"s1\",\"status\":\"live\",\"title\":\"Reflections\"," + names + "}]}}"),
        };
        using var http = new HttpClient(handler);
        var localizer = new Localizer(language);
        var streams = await new HttpLiveClient(http, Api, _ => Task.FromResult<string?>(null)).ListAsync(LiveStatus.Live);
        Assert.Equal(channel, new LiveCardViewModel(Assert.Single(streams), localizer).Channel);

        var session = new FakeAuth();
        await session.SignInAsync();
        var client = new HttpViewerSearchClient(new HttpCatalogClient(http, Api), Api, http, session);
        var row = Assert.Single((await client.CollectionAsync(ViewerCollection.History, null, default)).Items);
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var vm = new ViewerSearchViewModel(client, new AppSettings(), new SettingsStore(Path.Combine(folder.FullName, "s.json")), new Navigator(), localizer, new Uri("https://site.test"), new NoBrowser());
            Assert.Equal(channel, vm.CardSubtitle(row));
        }
        finally
        {
            folder.Delete(true);
        }
    }

    [Theory]
    [InlineData("en", "Reflections", "Ahmad Al-Sayed")]
    [InlineData("ar", "تأملات", "أحمد السيد")]
    public async Task A_search_suggestion_names_the_channel_in_the_language(string language, string title, string channel)
    {
        var handler = new Handler
        {
            Answer = _ => (HttpStatusCode.OK, """{"data":[{"type":"video","id":"v1","text":"Reflections","titleLocalized":{"ar":"تأملات"},"subtitle":"Ahmad Al-Sayed","subtitleLocalized":{"ar":"أحمد السيد"}},{"type":"channel","id":"ch1","text":"Ahmad","subtitle":"@ahmad"}]}"""),
        };
        using var http = new HttpClient(handler);
        var client = new HttpViewerSearchClient(new HttpCatalogClient(http, Api), Api, http);
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var localizer = new Localizer(language);
            var vm = new ViewerSearchViewModel(client, new AppSettings(), new SettingsStore(Path.Combine(folder.FullName, "s.json")), new Navigator(), localizer, new Uri("https://site.test"), new NoBrowser());
            var items = await vm.SuggestAsync("ahmad", default);
            Assert.Equal(localizer.JoinWrapped(title, localizer["viewer.search.kind.video"], channel), vm.Display(items[0]));
            Assert.Equal("@ahmad", vm.CardSubtitle(items[1]));
        }
        finally
        {
            folder.Delete(true);
        }
    }

    [Theory]
    [InlineData("en", "Ahmad Al-Sayed", "A", "1.2K\u00A0subscribers", "Subscribe", "Subscribed")]
    [InlineData("ar", "أحمد السيد", "أ", "١٫٢\u00A0ألف\u00A0مشترك", "اشترك", "مشترك")]
    public async Task The_row_speaks_the_app_language(string language, string name, string letter, string count, string subscribe, string subscribed)
    {
        var actions = new Actions();
        var row = Row(actions, language);
        Assert.Equal((name, letter, "https://images.test/logo.jpg"), (row.Name, row.Letter, row.AvatarUrl));
        Assert.Equal("", row.SubscribersText);

        await row.LoadAsync();
        Assert.Equal(count, row.SubscribersText);
        Assert.Equal(subscribe, row.SubscribeText);

        await row.ToggleAsync();
        Assert.Equal(subscribed, row.SubscribeText);
        Assert.Equal(1201, row.Subscribers);
        await row.ToggleAsync();
        Assert.Equal(subscribe, row.SubscribeText);
        Assert.Equal(new[] { "read ch1", "subscribe ch1", "unsubscribe ch1" }, actions.Calls);
    }

    [Fact]
    public void The_row_opens_its_channel()
    {
        var opened = new List<string>();
        var row = Row(new Actions(), open: opened.Add);
        Assert.True(row.CanOpen);
        row.Open();
        Assert.Equal(new[] { "ch1" }, opened);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task A_video_without_a_channel_shows_the_name_only(string? channelId)
    {
        var actions = new Actions();
        var row = Row(actions, video: Named(channelId), open: _ => Assert.Fail("nothing to open"));
        await row.LoadAsync();
        await row.ToggleAsync();
        row.Open();
        Assert.False(row.CanOpen || row.CanSubscribe || row.HasChannel);
        Assert.Equal("Ahmad Al-Sayed", row.Name);
        Assert.Empty(actions.Calls);
    }

    [Fact]
    public async Task The_owner_sees_the_count_and_no_subscribe()
    {
        var session = new FakeAuth();
        await session.SignInAsync();
        using var http = new HttpClient(new Handler
        {
            Answer = request => request.RequestUri!.AbsolutePath == "/api/channels/access"
                ? (HttpStatusCode.OK, """{"data":[{"id":"ch1","role":"owner"},{"id":"ch2","role":"editor"}]}""")
                : (HttpStatusCode.NotFound, "{}"),
        });
        var identity = new ViewerIdentityViewModel(new AuthViewModel(session), new AppSettings(),
            new SettingsStore(Path.GetRandomFileName()), new Localizer("en"))
        {
            Client = new HttpViewerSearchClient(new HttpCatalogClient(http, Api), Api, http, session),
        };
        await identity.RefreshAsync();
        var actions = new Actions();
        // The account owns ch1, but the video was uploaded by u1.
        var row = Row(actions, viewer: identity);
        await row.LoadAsync();
        Assert.False(row.CanSubscribe);
        await row.ToggleAsync();
        Assert.Equal(new[] { "read ch1" }, actions.Calls);
        Assert.False(Row(actions, viewer: identity, video: Named("ch2")).CanSubscribe);
        Assert.True(Row(actions, viewer: identity, video: new Video { ChannelId = "other", OwnerId = "u" }).CanSubscribe);
        Assert.Equal("1.2K\u00A0subscribers", row.SubscribersText);
        Assert.True(Row(new Actions(), viewer: null).CanSubscribe);
        // Two unknowns are not the same person
        Assert.True(Row(new Actions(), viewer: null, video: new Video { ChannelId = "ch1" }).CanSubscribe);
    }

    [Fact]
    public async Task Without_an_answer_the_row_stays_and_shows_no_count()
    {
        foreach (var error in new Exception[] { new CatalogException("HTTP 404"), new AuthRequiredException("expired"), new OperationCanceledException() })
        {
            var row = Row(new Actions { Error = error });
            await row.LoadAsync();
            Assert.Equal("", row.SubscribersText);
            Assert.False(row.IsBusy || row.Failed);
            Assert.True(row.CanSubscribe && row.CanOpen);
        }
    }

    [Theory]
    [InlineData("en", "Your subscription was not changed. Try again.")]
    [InlineData("ar", "لم يتغيّر اشتراكك. حاول مرة أخرى.")]
    public async Task A_refused_change_is_said_and_changes_nothing(string language, string error)
    {
        var actions = new Actions();
        var row = Row(actions, language);
        await row.LoadAsync();
        actions.Error = new CatalogException("HTTP 500");
        await row.ToggleAsync();
        Assert.Equal(error, row.ErrorText);
        Assert.False(row.IsSubscribed || row.IsBusy);

        actions.Error = null;
        await row.ToggleAsync();
        Assert.Equal("", row.ErrorText);
        Assert.True(row.IsSubscribed);
    }

    [Fact]
    public async Task Signed_out_subscribe_signs_in()
    {
        var asked = 0;
        var row = Row(new Actions { Error = new AuthRequiredException("Sign in required") }, viewer: null, signIn: () => { asked++; return Task.CompletedTask; });
        await row.ToggleAsync();
        Assert.Equal(1, asked);
        Assert.False(row.IsSubscribed || row.Failed || row.IsBusy);
    }

    [Fact]
    public async Task Subscribe_waits_for_the_status_and_a_left_page_is_not_changed()
    {
        var actions = new Actions { Gate = new TaskCompletionSource(), Now = new ChannelSubscription(true, 5) };
        var row = Row(actions);
        using var left = new CancellationTokenSource();
        var loading = row.LoadAsync(left.Token);
        Assert.True(row.IsBusy);
        await row.ToggleAsync();
        Assert.Equal(new[] { "read ch1" }, actions.Calls);
        left.Cancel();
        actions.Gate.SetResult();
        await loading;
        Assert.False(row.IsSubscribed || row.IsBusy);
    }

    [Fact]
    public async Task The_status_is_read_signed_out_and_a_change_takes_the_servers_answer()
    {
        var handler = new Handler { Answer = _ => (HttpStatusCode.OK, """{"success":true,"result":{"channelId":"ch1","isSubscribed":false,"subscriberCount":41}}""") };
        using var http = new HttpClient(handler);
        var session = new FakeAuth();
        var client = new HttpViewerSearchClient(new HttpCatalogClient(http, Api), Api, http, session);
        Assert.Equal(new ChannelSubscription(false, 41), await client.SubscriptionAsync("ch1", default));
        await Assert.ThrowsAsync<AuthRequiredException>(() => client.SetSubscribedAsync("ch1", true, default));

        await session.SignInAsync();
        handler.Answer = r => (HttpStatusCode.OK, r.Method == HttpMethod.Post ? """{"success":true,"result":{"isSubscribed":true,"subscriberCount":42}}""" : "{}");
        Assert.Equal(new ChannelSubscription(true, 42), await client.SetSubscribedAsync("ch1", true, default));
        // An answer that says nothing: what was asked for, and no count
        Assert.Equal(new ChannelSubscription(false, null), await client.SetSubscribedAsync("ch1", false, default));
        Assert.Equal(new[]
        {
            "GET /api/channels/ch1/subscriptions/status",
            "POST /api/channels/ch1/subscriptions signed",
            "DELETE /api/channels/ch1/subscriptions signed",
        }, handler.Sent);
    }

    [Theory]
    [InlineData("en", "Masjid Live", "Al-Huda Channel")]
    [InlineData("ar", "المسجد مباشر", "قناة الهدى")]
    public async Task The_review_frames_have_a_channel_with_a_logo_and_one_without(string language, string withLogo, string withoutLogo)
    {
        var catalog = new FixtureMediaCatalog(new DemoCatalogClient(), Path.GetTempPath());
        var channels = new DemoViewerSearchClient(null, language);
        foreach (var (id, name, isSubscribed) in new[] { (FixtureMediaCatalog.VideoId, withLogo, false), (FixtureMediaCatalog.NoLogoId, withoutLogo, true) })
        {
            var video = await catalog.GetVideoAsync(id);
            var row = new WatchChannelViewModel(video, channels, null, new Localizer(language), _ => { }, () => Task.CompletedTask);
            await row.LoadAsync();
            Assert.Equal((name, isSubscribed), (row.Name, row.IsSubscribed));
            Assert.NotEqual("", row.SubscribersText);
            // The page the row opens is that channel's
            Assert.Equal(name, (await channels.ChannelAsync(video.ChannelId!, default)).Channel.Title.For(language));
        }
    }

    private sealed class NoBrowser : IBrowserLauncher
    {
        public void Open(Uri uri) => Assert.Fail("no browser");
    }
}
