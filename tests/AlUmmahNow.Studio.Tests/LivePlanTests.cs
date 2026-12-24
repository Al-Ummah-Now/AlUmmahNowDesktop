using System.Text.Json;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Demo;
using AlUmmahNow.Studio.Live;
using AlUmmahNow.Studio.Shell;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

/// <summary>Planning on the Live page (wiki E17, web LiveTab, PremiereForm, PremiereManage, LiveSettings).</summary>
public sealed class LivePlanTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 21, 12, 0, 0, TimeSpan.Zero);

    private static async Task<(StudioLiveViewModel Vm, DemoStudioServices Live, StudioShellViewModel Shell)> PageAsync(string language = "en", string? off = null)
    {
        var demo = new DemoTransport(DemoTransport.FeaturesOff(off), null, language);
        var api = new StudioApiClient(demo);
        var shell = new StudioShellViewModel(new DemoAccounts(language), api, new FeaturesClient(demo));
        await shell.InitializeAsync();
        var live = new DemoStudioServices(language);
        var vm = new StudioLiveViewModel(shell, live, () => Now)
        {
            Confirm = (_, _) => Task.FromResult(true),
            FindVideos = async (channelId, text) => (await api.ListVideosAsync(new StudioVideoQuery { ChannelId = channelId, Text = text, Visibility = StudioVisibilityFilter.Private })).Items,
        };
        await vm.LoadAsync();
        return (vm, live, shell);
    }

    private static void AssertQuiet(StudioLiveViewModel vm) =>
        Assert.All(Enum.GetValues<LiveSpot>(), spot => Assert.Null(vm.Message(spot)));

    [Fact]
    public void OffersFollowTheFeatures()
    {
        var all = LiveOffers.Of(new UserFeatures(new[] { UserFeatures.Live, UserFeatures.LivePremieres, UserFeatures.LiveChat, UserFeatures.LiveEvents }));
        Assert.Equal(new LiveOffers(true, true, true, true, true), all);
        var reminders = LiveOffers.Of(new UserFeatures(new[] { UserFeatures.LiveReminders }));
        Assert.Equal(new LiveOffers(false, false, false, false, true), reminders);
        Assert.Equal(new LiveOffers(false, false, false, false, false), LiveOffers.Of(UserFeatures.None));
    }

    [Fact]
    public void OnlyReadyPrivateLongVideosCanPremiere()
    {
        var ok = new StudioVideo { Id = "v", IsPublic = false, Status = StudioVideoStatus.Ready, DurationSeconds = 600 };
        Assert.True(LivePlan.CanPremiere(ok));
        Assert.False(LivePlan.CanPremiere(new StudioVideo { IsPublic = true, Status = StudioVideoStatus.Ready, DurationSeconds = 600 }));
        Assert.False(LivePlan.CanPremiere(new StudioVideo { Status = StudioVideoStatus.Processing, DurationSeconds = 600 }));
        Assert.False(LivePlan.CanPremiere(new StudioVideo { Status = StudioVideoStatus.Ready, DurationSeconds = 40, IsShort = true }));
        Assert.False(LivePlan.CanPremiere(new StudioVideo { Status = StudioVideoStatus.Ready, DurationSeconds = 600, ScheduledFor = Now.AddDays(1) }));
        Assert.False(LivePlan.CanPremiere(new StudioVideo { Status = StudioVideoStatus.Ready }));
        Assert.True(LivePlan.IsPast(Now, Now));
        Assert.False(LivePlan.IsPast(Now.AddMinutes(1), Now));
        Assert.Equal("https://qa.alummahnow.com/ar/live/a%20b", LivePlan.WatchUri("https://qa.alummahnow.com/", "ar", "a b").AbsoluteUri);
    }

    [Fact]
    public void RequestsCarryOnlyWhatIsSet()
    {
        var chat = new StudioLiveChatSettings { AllowChat = false, SlowModeSeconds = 10, AiHold = "strict" };
        var create = JsonDocument.Parse(new StudioLiveCreateRequest { Title = " T ", IsPrivate = true, ScheduledStartTime = Now, EventType = "jumuah", Chat = chat }.ToJson()).RootElement;
        Assert.Equal("T", create.GetProperty("title").GetString());
        Assert.Equal("2026-11-21T12:00:00.000Z", create.GetProperty("scheduledStartTime").GetString());
        Assert.Equal("jumuah", create.GetProperty("eventType").GetString());
        Assert.False(create.GetProperty("allowChat").GetBoolean());
        Assert.Equal(10, create.GetProperty("slowModeSeconds").GetInt32());
        Assert.Equal("strict", create.GetProperty("aiHold").GetString());

        var plain = JsonDocument.Parse(new StudioLiveCreateRequest { Title = "T", EventType = "party" }.ToJson()).RootElement;
        Assert.False(plain.TryGetProperty("scheduledStartTime", out _));
        Assert.False(plain.TryGetProperty("eventType", out _));
        Assert.False(plain.TryGetProperty("allowChat", out _));

        var clear = JsonDocument.Parse(new StudioLiveUpdate { SetsEventType = true }.ToJson()).RootElement;
        Assert.Equal(JsonValueKind.Null, clear.GetProperty("eventType").ValueKind);
        Assert.False(clear.TryGetProperty("status", out _));
        Assert.Equal("cancelled", JsonDocument.Parse(new StudioLiveUpdate { Cancel = true }.ToJson()).RootElement.GetProperty("status").GetString());
        Assert.True(new StudioLiveUpdate().IsEmpty);

        var premiere = JsonDocument.Parse(new StudioPremiereRequest { Title = "", ScheduledStartTime = Now, EventType = "halqa" }.ToJson()).RootElement;
        Assert.False(premiere.TryGetProperty("title", out _));
        Assert.Equal("halqa", premiere.GetProperty("eventType").GetString());
    }

    [Fact]
    public async Task TheClientSendsPremieresAndChanges()
    {
        using var server = new FakeHttpServer();
        using var http = new StudioHttpClient(new Uri(server.BaseUri, "v1"), _ => Task.FromResult("tok"), "AlUmmahNowStudio/test", "en");
        var api = new StudioServicesClient(http);
        const string Stream = """{"success":true,"data":{"stream":{"id":"s1","kind":"premiere","status":"scheduled","eventType":"halqa","premiereVideoId":"v9","reminderCount":4}}}""";
        server.On("POST /v1/api/videos/v1/premiere", 201, Stream);
        server.On("PATCH /v1/api/live-streams/s1", 200, Stream);
        server.On("PATCH /v1/api/live-streams/s1/premiere", 200, Stream);

        var made = await api.SchedulePremiereAsync("v1", new StudioPremiereRequest { ScheduledStartTime = Now }, "c1");
        Assert.Equal(("s1", StudioLiveKind.Premiere, "halqa", "v9", 4), (made.Id, made.Kind, made.EventType, made.PremiereVideoId, made.ReminderCount));
        await api.UpdateLiveStreamAsync("s1", new StudioLiveUpdate { Cancel = true }, "c1");
        Assert.Contains("\"status\":\"cancelled\"", Assert.Single(server.Calls("PATCH /v1/api/live-streams/s1")).Text);
        await api.SwapPremiereAsync("s1", "v2", "c1");
        Assert.Contains("\"videoId\":\"v2\"", Assert.Single(server.Calls("PATCH /v1/api/live-streams/s1/premiere")).Text);
    }

    [Fact]
    public async Task AStreamIsCreatedWithItsStartEventAndChat()
    {
        var (vm, live, _) = await PageAsync();
        Assert.True(vm.ShowsKindChoice);
        Assert.True(vm.ShowsStreamForm);
        Assert.False(vm.ShowsPremiereForm);
        vm.DraftTitle = "Dawn lesson";
        vm.DraftStart = Now.AddMinutes(-5);
        await vm.CreateStreamAsync();
        Assert.Equal("studio.live.timeTooSoon", vm.Message(LiveSpot.Start)?.Key);

        vm.DraftStart = Now.AddDays(2);
        vm.DraftEventType = "taraweeh";
        vm.SetDraftChat(c => c.SubscribersOnly = true);
        await vm.CreateStreamAsync();
        AssertQuiet(vm);
        var made = vm.SelectedStream!;
        Assert.Equal(("Dawn lesson", "taraweeh", Now.AddDays(2)), (made.Title, made.EventType, made.ScheduledStartTime!.Value));
        Assert.True(made.SubscribersOnly);
        Assert.Null(vm.DraftStart);
        Assert.Null(vm.DraftEventType);
        Assert.NotNull(live);
    }

    [Fact]
    public async Task WithoutEventsOrRemindersNoStartOrTagIsSent()
    {
        var (vm, _, _) = await PageAsync(off: "liveEvents,liveReminders,liveChat");
        Assert.False(vm.Offers.Schedule);
        vm.DraftTitle = "Plain";
        vm.DraftStart = Now.AddMinutes(-5);
        vm.DraftEventType = "jumuah";
        await vm.CreateStreamAsync();
        AssertQuiet(vm);
        Assert.Null(vm.SelectedStream!.ScheduledStartTime);
        Assert.Null(vm.SelectedStream.EventType);
    }

    [Fact]
    public async Task APremiereIsScheduledFromAPrivateVideo()
    {
        var (vm, _, _) = await PageAsync();
        vm.DraftIsPremiere = true;
        Assert.True(vm.ShowsPremiereForm);
        Assert.False(vm.ShowsStreamForm);
        await vm.SchedulePremiereAsync();
        Assert.Equal("studio.live.videoRequired", vm.Message(LiveSpot.PremiereVideo)?.Key);

        await vm.FindPremiereVideosAsync("");
        Assert.NotEmpty(vm.PremiereCandidates);
        Assert.All(vm.PremiereCandidates, v => Assert.False(v.IsPublic));
        vm.ChoosePremiereVideo(vm.PremiereCandidates[0], "en");
        Assert.Equal(vm.PremiereCandidates[0].TitleFor("en"), vm.PremiereTitle);
        var chosen = vm.PremiereTitle;
        vm.PremiereTitle = new string('x', VideoTitle.Max + 1);
        await vm.SchedulePremiereAsync();
        Assert.Equal(AlUmmahNow.Studio.Videos.VideoTitleText.TooLongKey, vm.Message(LiveSpot.PremiereTitle)?.Key);
        vm.PremiereTitle = chosen;
        await vm.SchedulePremiereAsync();
        Assert.Null(vm.Message(LiveSpot.PremiereTitle));
        Assert.Equal("studio.live.timeRequired", vm.Message(LiveSpot.PremiereStart)?.Key);

        vm.DraftStart = Now.AddDays(1);
        vm.DraftEventType = "conference";
        await vm.SchedulePremiereAsync();
        AssertQuiet(vm);
        Assert.True(vm.SelectedIsPremiere);
        Assert.Equal("conference", vm.SelectedStream!.EventType);
        Assert.Null(vm.PremiereVideo);
    }

    [Fact]
    public async Task APremieresOwnPageStartsSwapsAndCancels()
    {
        var (vm, _, _) = await PageAsync("ar");
        var premiere = vm.Streams.First(s => s.Kind == StudioLiveKind.Premiere);
        await vm.SelectStreamAsync(premiere);
        var l = new Localizer("ar");
        Assert.StartsWith("موعد العرض الأول", vm.PremiereStatus(l));
        Assert.Equal("طلب التذكير ٢٣ شخصًا", vm.RemindedLine(l));
        Assert.True(vm.ShowsSettings && vm.SettingsTimed);

        vm.ToggleSwap();
        for (var i = 0; i < 50 && vm.PremiereCandidates.Count == 0; i++) await Task.Delay(10);
        Assert.DoesNotContain(vm.PremiereCandidates, v => v.Id == premiere.PremiereVideoId);
        await vm.SwapPremiereAsync(vm.PremiereCandidates[0]);
        Assert.Equal("studio.live.swapped", vm.PremiereNoticeKey);
        Assert.Equal(vm.PremiereCandidates[0].Id, vm.SelectedStream!.PremiereVideoId);

        await vm.CancelPremiereAsync();
        Assert.Equal(StudioLiveStatus.Cancelled, vm.SelectedStream!.Status);
        Assert.False(vm.ShowsSettings);
        Assert.Equal("أُلغي العرض الأول، وعاد المرئي كما كان.", vm.PremiereStatus(l));
    }

    [Fact]
    public async Task ThePagesOneSaveStoresTheStreamsSettingsAndItsChats()
    {
        var (vm, _, _) = await PageAsync();
        await vm.SelectStreamAsync(vm.Streams.First(s => s.Id == "demo-live-1"));
        Assert.True(vm.ShowsSave && vm.ShowsSettings && vm.Chat.CanManageSettings);
        vm.SettingsEventType = null;
        vm.Chat.EditSettings(s => s.SlowModeSeconds = 30);
        await vm.SaveAsync();
        Assert.Null(vm.SelectedStream!.EventType);
        Assert.Equal((30, false), (vm.Chat.SavedSettings.SlowModeSeconds, vm.Chat.SettingsDirty));
        Assert.Equal(("studio.live.saved", false), vm.SaveNotice);

        // Chat settings waiting to be saved: the last answer is no longer said
        vm.Chat.EditSettings(s => s.SlowModeSeconds = 0);
        Assert.Null(vm.SaveNotice.Key);
        // A start that is refused says so, and the chat's settings are stored all the same
        vm.SettingsStart = Now.AddHours(-1);
        await vm.SaveAsync();
        Assert.Equal("studio.live.timeTooSoon", vm.Message(LiveSpot.SettingsStart)?.Key);
        Assert.Null(vm.SaveNotice.Key);
        Assert.Equal(0, vm.Chat.SavedSettings.SlowModeSeconds);
    }

    [Fact]
    public async Task TheOpenStreamsStartAndEventAreChangedUntilItStarts()
    {
        var (vm, _, _) = await PageAsync();
        var stream = vm.Streams.First(s => s.Id == "demo-live-1");
        await vm.SelectStreamAsync(stream);
        Assert.Equal("jumuah", vm.SettingsEventType);
        vm.SettingsStart = Now.AddHours(-1);
        await vm.SaveSettingsAsync();
        Assert.Equal("studio.live.timeTooSoon", vm.Message(LiveSpot.SettingsStart)?.Key);

        vm.SettingsStart = Now.AddDays(3);
        AssertQuiet(vm);
        vm.SettingsEventType = null;
        await vm.SaveSettingsAsync();
        Assert.Equal(("studio.live.saved", false), (vm.SettingsNoticeKey, vm.SettingsNoticeIsError));
        Assert.Null(vm.SelectedStream!.EventType);
        Assert.Equal(Now.AddDays(3), vm.SelectedStream.ScheduledStartTime);
        Assert.Null(vm.Streams.First(s => s.Id == "demo-live-1").EventType);
    }

    [Fact]
    public void RowsSayWhenAndWhatKind()
    {
        var l = new Localizer("en");
        var premiere = new StudioLiveStream { Kind = StudioLiveKind.Premiere, Status = StudioLiveStatus.Scheduled, ScheduledStartTime = Now };
        Assert.StartsWith("Premiere, ", StudioLiveViewModel.RowWhen(l, premiere));
        var ended = new StudioLiveStream { Status = StudioLiveStatus.Ended, DateCreated = Now };
        Assert.Equal(l.Format("studio.live.created", l.Date(Now)), StudioLiveViewModel.RowWhen(l, ended));
        Assert.Equal("Halqa", l[LivePlan.EventKey("halqa")]);
    }

    [Theory]
    [InlineData("live-plan", "en")]
    [InlineData("live-premiere", "ar")]
    [InlineData("live-premiere-manage", "en")]
    public async Task EveryReviewSceneReachesItsState(string scene, string language)
    {
        var (vm, _, _) = await PageAsync(language);
        await LivePlanScenes.RunAsync(vm, scene, language, Now);
        Assert.True(LivePlanScenes.Ok(vm, scene));
    }

    [Fact]
    public async Task OnlyPremieresStillShowAndLoadTheLivePage()
    {
        var demo = new DemoTransport(DemoTransport.FeaturesOff("live"), null, "en");
        var shell = new StudioShellViewModel(new DemoAccounts("en"), new StudioApiClient(demo), new FeaturesClient(demo));
        var vm = new StudioLiveViewModel(shell, new DemoStudioServices("en"), () => Now);
        await shell.InitializeAsync();
        var pages = new StudioPages(shell, new AlUmmahNow.Studio.Analytics.AnalyticsViewModel(shell, new StudioApiClient(demo)), StudioPages.Live);
        Assert.True(pages.IsVisible(StudioPages.Live));
        Assert.False(vm.ShowsKindChoice);
        Assert.False(vm.ShowsStreamForm);
        Assert.True(vm.ShowsPremiereForm);
        for (var i = 0; i < 40 && vm.Streams.Count == 0; i++) await Task.Delay(25);
        Assert.Contains(vm.Streams, s => s.Kind == StudioLiveKind.Premiere);
    }

    [Fact]
    public async Task SwitchingChannelClearsPremiereDraftsAndPreservesEventTypeOnHealthPoll()
    {
        var demo = new DemoTransport(null, null, "en");
        var shell = new StudioShellViewModel(new DemoAccounts("en"), new StudioApiClient(demo), new FeaturesClient(demo));
        var proxy = new LiveStateProxy(new DemoStudioServices("en"));
        var vm = new StudioLiveViewModel(shell, proxy, () => Now);
        await shell.InitializeAsync();
        for (var i = 0; i < 40 && vm.Streams.Count == 0; i++) await Task.Delay(25);

        // Health poll keeps EventType on a live stream when ApplyStreamState actually clones it (N1)
        var liveStream = vm.Streams.First(s => s.HasEncoderIngest);
        await vm.SelectStreamAsync(liveStream);
        vm.SettingsEventType = "taraweeh";
        await vm.SaveSettingsAsync();
        var before = vm.SelectedStream!;
        Assert.Equal("taraweeh", before.EventType);
        Assert.Equal(StudioLiveStatus.Scheduled, before.Status);
        proxy.ForcedState = new StudioLiveState { Status = StudioLiveStatus.Live, StartedAt = Now };
        await vm.RefreshHealthAsync();
        Assert.NotSame(before, vm.SelectedStream);
        Assert.Equal(StudioLiveStatus.Live, vm.SelectedStream?.Status);
        Assert.Equal("taraweeh", vm.SelectedStream?.EventType);

        // Switching channel clears picked premiere draft (N2)
        vm.PremiereVideo = new StudioVideo { Id = "v-pick", Title = "Draft pick", IsPublic = false, Status = StudioVideoStatus.Ready };
        vm.PremiereTitle = "Custom title";
        vm.DraftEventType = "halqa";
        shell.SelectChannel(shell.Channels[1]);
        Assert.Null(vm.PremiereVideo);
        Assert.Equal("", vm.PremiereTitle);
        Assert.Null(vm.DraftEventType);
    }

    private sealed class LiveStateProxy(DemoStudioServices inner) : IStudioLiveApi
    {
        public StudioLiveState? ForcedState { get; set; }
        public Task<StudioLiveQuota?> LiveQuotaAsync(CancellationToken ct = default) => inner.LiveQuotaAsync(ct);
        public Task<StudioLivePage> ListLiveStreamsAsync(string channelId, string? cursor = null, int limit = 30, CancellationToken ct = default) => inner.ListLiveStreamsAsync(channelId, cursor, limit, ct);
        public Task<StudioLiveStream> GetLiveStreamAsync(string streamId, string? channelId = null, CancellationToken ct = default) => inner.GetLiveStreamAsync(streamId, channelId, ct);
        public Task<StudioLiveStream> CreateLiveStreamAsync(StudioLiveCreateRequest request, string? channelId = null, CancellationToken ct = default) => inner.CreateLiveStreamAsync(request, channelId, ct);
        public Task DeleteLiveStreamAsync(string streamId, string? channelId = null, CancellationToken ct = default) => inner.DeleteLiveStreamAsync(streamId, channelId, ct);
        public Task<StudioLiveIngestView> GetLiveIngestAsync(string streamId, string? channelId = null, CancellationToken ct = default) => inner.GetLiveIngestAsync(streamId, channelId, ct);
        public Task<StudioLiveState> GetLiveStateAsync(string streamId, string? channelId = null, CancellationToken ct = default) => ForcedState != null ? Task.FromResult(ForcedState) : inner.GetLiveStateAsync(streamId, channelId, ct);
        public Task<StudioLiveIngestView> StartLiveStreamAsync(string streamId, string? channelId = null, CancellationToken ct = default) => inner.StartLiveStreamAsync(streamId, channelId, ct);
        public Task<StudioLiveState> EndLiveStreamAsync(string streamId, string? channelId = null, CancellationToken ct = default) => inner.EndLiveStreamAsync(streamId, channelId, ct);
        public Task<StudioLiveChatPage> GetLiveChatAsync(string streamId, string? afterId = null, string? before = null, int limit = 50, string? channelId = null, CancellationToken ct = default) => inner.GetLiveChatAsync(streamId, afterId, before, limit, channelId, ct);
        public Task<IReadOnlyList<StudioLiveChatMessage>> GetHeldLiveChatAsync(string streamId, string? channelId = null, CancellationToken ct = default) => inner.GetHeldLiveChatAsync(streamId, channelId, ct);
        public Task<StudioLiveChatMessage> PostLiveChatAsync(string streamId, string text, string? channelId = null, CancellationToken ct = default) => inner.PostLiveChatAsync(streamId, text, channelId, ct);
        public Task ModerateLiveChatAsync(string streamId, string messageId, StudioLiveChatAction action, string? channelId = null, CancellationToken ct = default) => inner.ModerateLiveChatAsync(streamId, messageId, action, channelId, ct);
        public Task<StudioLiveChatSettings> UpdateLiveChatSettingsAsync(string streamId, StudioLiveChatSettings settings, string? channelId = null, CancellationToken ct = default) => inner.UpdateLiveChatSettingsAsync(streamId, settings, channelId, ct);
        public Task<StudioLiveStream> UpdateLiveStreamAsync(string streamId, StudioLiveUpdate update, string? channelId = null, CancellationToken ct = default) => inner.UpdateLiveStreamAsync(streamId, update, channelId, ct);
        public Task<StudioLiveStream> SchedulePremiereAsync(string videoId, StudioPremiereRequest request, string? channelId = null, CancellationToken ct = default) => inner.SchedulePremiereAsync(videoId, request, channelId, ct);
        public Task<StudioLiveStream> SwapPremiereAsync(string streamId, string videoId, string? channelId = null, CancellationToken ct = default) => inner.SwapPremiereAsync(streamId, videoId, channelId, ct);
    }
}
