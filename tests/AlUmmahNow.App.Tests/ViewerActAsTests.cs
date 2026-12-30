using System.Net;
using AlUmmahNow.App.Demo;
using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Identity;
using AlUmmahNow.App.Services;
using AlUmmahNow.App.ViewModels;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.CoreBridge.Temporary;
using Xunit;

namespace AlUmmahNow.App.Tests;

/// <summary>
/// Act as in the viewer (owner 2026-12-16): the identity is chosen only in the account menu; the person
/// shows their name with "Personal"; comments, likes and subscriptions go out as the chosen identity in
/// the website's channelId header, and never the person's own profile or channel list.
/// </summary>
public class ViewerActAsTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "aun-actas-" + Guid.NewGuid().ToString("N"));

    public ViewerActAsTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, true);

    private sealed class Handler : HttpMessageHandler
    {
        public readonly List<(HttpMethod Method, string Path, string? Channel, string? Body)> Sent = new();
        public Func<string, string> Answer = _ => "{}";
        public Func<HttpResponseMessage>? Refusal;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            var channel = r.Headers.TryGetValues("channelId", out var values) ? values.Single() : null;
            var body = r.Content == null ? null : await r.Content.ReadAsStringAsync(ct);
            Sent.Add((r.Method, r.RequestUri!.PathAndQuery, channel, body));
            if (Refusal != null) return Refusal();
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Answer(r.RequestUri.AbsolutePath)) };
        }
    }

    private sealed class FakeIdentityClient : IViewerIdentityClient
    {
        public IReadOnlyList<StudioChannel> Channels = new[]
        {
            new StudioChannel("c1", "Masjid An-Noor Media", "@annoor", null, true, ChannelRole.Owner, Array.Empty<string>(), false,
                new Dictionary<string, string> { ["ar"] = "إعلام مسجد النور" }),
            new StudioChannel("c2", "Quran Circle", null, null, false, ChannelRole.Editor, Array.Empty<string>(), false),
            new StudioChannel("c3", "Suspended", null, null, false, ChannelRole.Owner, Array.Empty<string>(), true),
        };

        public Task<ViewerPerson> MeAsync(string? language, CancellationToken cancellationToken) =>
            Task.FromResult(new ViewerPerson(language == "ar" ? "عبد الله الأمين" : "Abdullah Al-Amin", null));

        public TaskCompletionSource<IReadOnlyList<StudioChannel>>? Pending;
        public Task<IReadOnlyList<StudioChannel>> MyChannelsAsync(CancellationToken cancellationToken) => Pending?.Task ?? Task.FromResult(Channels);
    }

    private (ViewerIdentityViewModel Vm, FakeAuth Session, AppSettings Settings, SettingsStore Store) Make(string language = "en")
    {
        var session = new FakeAuth();
        var store = new SettingsStore(Path.Combine(_folder, "settings.json"));
        var settings = store.Load();
        var vm = new ViewerIdentityViewModel(new AuthViewModel(session), settings, store, new Localizer(language)) { Client = new FakeIdentityClient() };
        return (vm, session, settings, store);
    }

    [Fact]
    public async Task Subscription_controls_follow_late_access_across_acting_identities_and_sign_out()
    {
        var (vm, session, _, _) = Make();
        var client = new FakeIdentityClient { Pending = new(TaskCreationOptions.RunContinuationsAsynchronously) };
        vm.Client = client;
        var row = new WatchChannelViewModel(new Video { ChannelId = "c2", OwnerId = "importer" },
            new DemoViewerSearchClient(null, "en"), vm, new Localizer("en"), null, () => Task.CompletedTask);
        Assert.True(row.CanSubscribe);
        var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.Changed += (_, _) => loaded.TrySetResult();
        await session.SignInAsync();
        Assert.False(row.CanSubscribe);
        Assert.False(vm.CanSubscribeTo("other"));
        client.Pending.SetResult(client.Channels);
        await loaded.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(vm.CanSubscribeTo("other"));
        Assert.False(vm.CanSubscribeTo("c1"));
        Assert.False(row.CanSubscribe);
        vm.Choose(vm.Rows.Single(r => r.Id == "c1"));
        Assert.False(row.CanSubscribe);
        session.SignOut();
        Assert.True(row.CanSubscribe);
    }

    [Fact]
    public async Task Signed_out_there_is_no_identity_and_no_channel_header()
    {
        var (vm, _, _, _) = Make();
        await vm.RefreshAsync();
        Assert.Empty(vm.Rows);
        Assert.Null(vm.Current);
        Assert.Null(vm.ChannelId);
    }

    [Fact]
    public async Task The_person_comes_first_with_Personal_then_usable_channels_and_acts_as_the_person_by_default()
    {
        var (vm, session, _, _) = Make();
        await session.SignInAsync();
        await vm.RefreshAsync();
        Assert.Equal(new[] { "Abdullah Al-Amin", "Masjid An-Noor Media", "Quran Circle" }, vm.Rows.Select(r => r.Name));
        Assert.Equal(new[] { "Personal", "Channel", "Channel · Editor" }, vm.Rows.Select(r => r.Tag));
        Assert.Equal(IdentityKind.Account, vm.Current!.Kind);
        Assert.Null(vm.ChannelId);
        Assert.Equal("Acting as Abdullah Al-Amin", vm.CurrentName);
        Assert.Equal("A", vm.Current.Initials);
    }

    [Fact]
    public async Task Arabic_names_channels_in_Arabic_and_takes_the_first_letter_after_al()
    {
        var (vm, session, _, _) = Make("ar");
        await session.SignInAsync();
        await vm.RefreshAsync();
        Assert.Equal(new[] { "عبد الله الأمين", "إعلام مسجد النور", "Quran Circle" }, vm.Rows.Select(r => r.Name));
        Assert.Equal("شخصي", vm.Rows[0].Tag);
        Assert.Equal("ع", vm.Rows[0].Initials);
        Assert.Equal("تتصرّف باسم عبد الله الأمين", vm.CurrentName);
    }

    [Fact]
    public async Task Choosing_a_channel_is_kept_for_the_account_and_back_to_personal_forgets_it()
    {
        var (vm, session, settings, store) = Make();
        await session.SignInAsync();
        await vm.RefreshAsync();
        var raised = 0;
        vm.Changed += (_, _) => raised++;
        vm.Choose(vm.Rows.Single(r => r.Id == "c1"));
        Assert.Equal("c1", vm.ChannelId);
        Assert.Equal("Masjid An-Noor Media", vm.Current!.Name);
        Assert.Equal(1, raised);
        Assert.Equal("c1", store.Load().ActingChannels!["u"]);

        // A new start reads the choice back
        var again = new ViewerIdentityViewModel(new AuthViewModel(session), store.Load(), store, new Localizer("en")) { Client = new FakeIdentityClient() };
        await again.RefreshAsync();
        Assert.Equal("c1", again.ChannelId);

        vm.Choose(vm.Rows[0]);
        Assert.Null(vm.ChannelId);
        Assert.False(store.Load().ActingChannels!.ContainsKey("u"));
    }

    [Fact]
    public async Task A_channel_no_longer_listed_falls_back_to_the_person()
    {
        var (vm, session, settings, _) = Make();
        settings.ActingChannels = new Dictionary<string, string> { ["u"] = "c3" };
        await session.SignInAsync();
        await vm.RefreshAsync();
        Assert.Null(vm.ChannelId);
        Assert.Equal(IdentityKind.Account, vm.Current!.Kind);
    }

    [Fact]
    public async Task Signing_out_drops_the_acting_channel()
    {
        var (vm, session, _, _) = Make();
        await session.SignInAsync();
        await vm.RefreshAsync();
        vm.Choose(vm.Rows.Single(r => r.Id == "c2"));
        session.SignOut();
        Assert.Null(vm.ChannelId);
        await vm.RefreshAsync();
        Assert.Empty(vm.Rows);
    }

    [Fact]
    public async Task Comments_likes_and_subscriptions_go_out_as_the_acting_channel()
    {
        var api = new Uri("https://api.test");
        var handler = new Handler { Answer = path => path.EndsWith("/status", StringComparison.Ordinal) ? """{"result":{"isSubscribed":false}}""" : "{}" };
        using var http = new HttpClient(handler);
        var session = new FakeAuth();
        await session.SignInAsync();
        var acting = new Acting { ChannelId = "c1" };
        var client = new HttpViewerSearchClient(new HttpCatalogClient(http, api), api, http, session, acting);

        await client.PostCommentAsync("v1", "  Beautiful recitation  ", default);
        await client.SetLikedAsync("v1", true, default);
        await client.ToggleSubscriptionAsync("ch9", default);
        Assert.Equal(new (string, string, string?)[]
        {
            ("POST", "/api/videos/v1/comments", "c1"),
            ("POST", "/api/videos/v1/likes", "c1"),
            ("GET", "/api/channels/ch9/subscriptions/status", "c1"),
            ("POST", "/api/channels/ch9/subscriptions", "c1"),
        }, handler.Sent.Select(s => (s.Method.Method, s.Path, s.Channel)));
        Assert.Equal("""{"text":"Beautiful recitation"}""", handler.Sent[0].Body);

        // Another identity chosen between the read and the change: nothing is changed as it
        handler.Sent.Clear();
        handler.Answer = _ =>
        {
            acting.ChannelId = "c2";
            return """{"result":{"isSubscribed":false}}""";
        };
        await Assert.ThrowsAsync<AuthRequiredException>(() => client.ToggleSubscriptionAsync("ch9", default));
        Assert.Equal("GET", Assert.Single(handler.Sent).Method.Method);

        // As the person: no header at all (the API then acts as the member)
        handler.Sent.Clear();
        acting.ChannelId = null;
        await client.PostCommentAsync("v1", "Thanks", default);
        Assert.Null(handler.Sent.Single().Channel);
    }

    [Fact]
    public async Task Your_channels_are_grouped_as_on_the_website_and_do_not_change_who_the_person_acts_as()
    {
        var (vm, session, _, _) = Make();
        Assert.Empty(vm.ChannelGroups);
        var client = (FakeIdentityClient)vm.Client!;
        StudioChannel Channel(string id, string name, ChannelRole role, bool isMain = false, bool isSuspended = false) =>
            new(id, name, null, null, isMain, role, Array.Empty<string>(), isSuspended);
        client.Channels = new[]
        {
            Channel("m2", "Zad", ChannelRole.Moderator), Channel("m1", "Beta", ChannelRole.Editor), Channel("m0", "alpha", ChannelRole.Editor),
            Channel("m3", "Yusr", ChannelRole.Admin), Channel("o2", "Beta", ChannelRole.Owner), Channel("o3", "alpha", ChannelRole.Owner),
            Channel("o1", "Zad", ChannelRole.Owner, isMain: true), Channel("o4", "Gone", ChannelRole.Owner, isSuspended: true),
        };
        await session.SignInAsync();
        await vm.RefreshAsync();
        Assert.Equal(new[] { "viewer.account.yourChannels", "viewer.account.managedChannels" }, vm.ChannelGroups.Select(g => g.HeadingKey));
        Assert.Equal(new[] { "o1", "o3", "o2" }, vm.ChannelGroups[0].Rows.Select(r => r.Id));
        Assert.Equal(new[] { "m3", "m0", "m1", "m2" }, vm.ChannelGroups[1].Rows.Select(r => r.Id));
        Assert.Equal(new[] { "", "", "" }, vm.ChannelGroups[0].Rows.Select(r => r.Tag));
        Assert.Equal(new[] { "Admin", "Editor", "Editor", "Moderator" }, vm.ChannelGroups[1].Rows.Select(r => r.Tag));
        Assert.All(vm.ChannelGroups.SelectMany(g => g.Rows), r => Assert.False(r.IsActive));
        Assert.Null(vm.ChannelId);

        client.Channels = new[] { Channel("m1", "Beta", ChannelRole.Editor) };
        await vm.RefreshAsync();
        Assert.Equal("viewer.account.managedChannels", Assert.Single(vm.ChannelGroups).HeadingKey);
        client.Channels = Array.Empty<StudioChannel>();
        await vm.RefreshAsync();
        Assert.Empty(vm.ChannelGroups);
    }

    [Fact]
    public async Task The_person_profile_and_channel_list_are_never_asked_as_a_channel()
    {
        var api = new Uri("https://api.test");
        var handler = new Handler
        {
            Answer = path => path == "/api/channels/access"
                ? """{"success":true,"data":[{"id":"c1","name":"Masjid An-Noor Media","role":"owner","avatarUrl":"https://images.test/a.jpg","nameLocalized":{"ar":"إعلام مسجد النور"}},{"id":"c2","name":"Quran Circle","role":"moderator","avatarUrl":"http://insecure.test/b.jpg"},{"name":"no id"}]}"""
                : """{"success":true,"result":{"profile":{"displayName":"Abdullah Al-Amin","userName":"@abdullah","avatarUrl":"https://images.test/me.jpg"}}}""",
        };
        using var http = new HttpClient(handler);
        var session = new FakeAuth();
        await session.SignInAsync();
        var client = new HttpViewerSearchClient(new HttpCatalogClient(http, api), api, http, session, new Acting { ChannelId = "c1" });

        var me = await client.MeAsync("ar", default);
        var channels = await client.MyChannelsAsync(default);
        Assert.Equal("Abdullah Al-Amin", me.Name);
        Assert.Equal("https://images.test/me.jpg", me.AvatarUrl);
        Assert.Equal(new[] { "c1", "c2" }, channels.Select(c => c.Id));
        Assert.Equal(new[] { ChannelRole.Owner, ChannelRole.Moderator }, channels.Select(c => c.Role));
        Assert.Equal("إعلام مسجد النور", channels[0].NameLocalized["ar"]);
        Assert.Null(channels[1].AvatarUrl);
        Assert.All(handler.Sent, s => Assert.Null(s.Channel));
        Assert.Equal("/api/profile?lang=ar", handler.Sent[0].Path);
    }

    [Fact]
    public async Task An_empty_comment_is_refused_before_sending()
    {
        var api = new Uri("https://api.test");
        var handler = new Handler();
        using var http = new HttpClient(handler);
        var session = new FakeAuth();
        await session.SignInAsync();
        var client = new HttpViewerSearchClient(new HttpCatalogClient(http, api), api, http, session);
        await Assert.ThrowsAsync<ArgumentException>(() => client.PostCommentAsync("v1", "   ", default));
        Assert.Empty(handler.Sent);
    }

    [Theory]
    [InlineData("en", "You are doing that too often. Please wait a minute and try again.", "Your comment was not posted. Try again.")]
    [InlineData("ar", "تكرّر هذا الإجراء كثيرًا. يُرجى الانتظار دقيقة ثم المحاولة مرة أخرى.", "لم يُنشر تعليقك. حاول مرة أخرى.")]
    public async Task A_comment_sent_too_often_says_to_wait_and_goes_out_when_sent_again(string language, string tooOften, string failed)
    {
        var api = new Uri("https://api.test");
        var handler = new Handler
        {
            Refusal = () =>
            {
                var refused = new HttpResponseMessage(HttpStatusCode.TooManyRequests) { Content = new StringContent("""{"success":false,"code":"rate_limited","retryAfter":20}""") };
                refused.Headers.TryAddWithoutValidation("Retry-After", "20");
                return refused;
            },
        };
        using var http = new HttpClient(handler);
        var session = new FakeAuth();
        await session.SignInAsync();
        var client = new HttpViewerSearchClient(new HttpCatalogClient(http, api), api, http, session);
        var time = TimeSpan.Zero;
        var sender = new CommentSender(client, new SendPause(() => time));
        var l = new Localizer(language);

        Assert.Equal(tooOften, l[(await sender.SendAsync("v1", "Salam"))!]);
        // Before the time the server named: the same words, and nothing is asked
        time = TimeSpan.FromSeconds(19);
        Assert.Equal(tooOften, l[(await sender.SendAsync("v1", "Salam"))!]);
        Assert.Single(handler.Sent);

        // Another failure keeps its own words and holds nothing back
        time = TimeSpan.FromSeconds(20);
        handler.Refusal = () => new HttpResponseMessage(HttpStatusCode.InternalServerError);
        Assert.Equal(failed, l[(await sender.SendAsync("v1", "Salam"))!]);
        handler.Refusal = null;
        Assert.Null(await sender.SendAsync("v1", "Salam"));
        Assert.Equal(3, handler.Sent.Count);
    }

    [Fact]
    public void A_pause_is_never_longer_than_the_minute_its_words_say()
    {
        var time = TimeSpan.Zero;
        var pause = new SendPause(() => time);
        Assert.True(pause.Begins(new RateLimitedException(TimeSpan.FromHours(2))));
        time = TimeSpan.FromSeconds(59);
        Assert.True(pause.IsOn);
        time = TimeSpan.FromSeconds(60);
        Assert.False(pause.IsOn);
        // No time named: the person may send again at once
        Assert.True(pause.Begins(new CatalogException("HTTP 429", isTooOften: true)));
        Assert.False(pause.IsOn);
        Assert.False(pause.Begins(new CatalogException("HTTP 500")));
    }

    private sealed class Acting : IViewerActingIdentity
    {
        public string? ChannelId { get; set; }
    }
}
