using System.Diagnostics;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Analytics;
using AlUmmahNow.Studio.Live;
using AlUmmahNow.Studio.Shell;
using AlUmmahNow.Studio.Videos;
using Xunit;
namespace AlUmmahNow.Studio.Tests;

public sealed class StudioLiveTests : IDisposable
{
    private readonly FakeHttpServer _server = new();
    private readonly StudioHttpClient _http;
    private readonly StudioServicesClient _api;
    private readonly FakeAccounts _accounts = new();
    private readonly FakeTransport _transport = new();
    private bool _liveFeatureOn = true;
    private bool _liveChatFeatureOn;

    public StudioLiveTests()
    {
        _http = new StudioHttpClient(new Uri(_server.BaseUri, "v1"), _ => Task.FromResult("tok-live"), "AlUmmahNowStudio/test", "en");
        _api = new StudioServicesClient(_http);

        _transport.Responses["get_ChannelAccessList"] = _ => FakeTransport.Json(new
        {
            data = new object[]
            {
                new { id = "c1", userId = "u1", name = "Noor Channel", isMain = true, role = "owner", capabilities = Array.Empty<string>() },
                new { id = "c2", userId = "u9", name = "Masjid Media Team", isMain = false, role = "editor", capabilities = new[] { "video.upload" } },
                new { id = "c3", userId = "u9", name = "Admin Team", isMain = false, role = "admin", capabilities = new[] { "live.manage" } },
            },
        });
        _transport.Responses["GET " + FeaturesClient.Route] = _ => FakeTransport.Json(new
        {
            version = 1,
            features = new { upload = true, live = _liveFeatureOn, liveChat = _liveChatFeatureOn },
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

    private StudioShellViewModel CreateShell() =>
        new(_accounts, new StudioApiClient(_transport), new FeaturesClient(_transport));

    private sealed class Camera : ILiveSource
    {
        public bool Denied, Capturing, Muted;
        public int Opens, Enumerations;
        public Task Completion { get; } = new TaskCompletionSource().Task;
        public Task<IReadOnlyList<LiveDevice>> DevicesAsync(bool cameras)
        {
            Enumerations++;
            return Task.FromResult<IReadOnlyList<LiveDevice>>(cameras ? [new("one", "A"), new("two", "B")] : [new("mic", "M")]);
        }
        public Task StartAsync(LiveInputs inputs, bool muted, int bitrate, Action<LiveFragment>? output)
        {
            if (Denied) throw new UnauthorizedAccessException();
            Opens++;
            Capturing = true;
            Muted = muted;
            output?.Invoke(new([1], [2], 2, DateTimeOffset.UnixEpoch));
            return Task.CompletedTask;
        }
        public void Mute(bool muted) => Muted = muted;
        public Task StopAsync() { Capturing = false; return Task.CompletedTask; }
    }

    private async Task<StudioLiveViewModel> DevicePage(Camera camera, string checkpoint, bool terms = true)
    {
        _server.On("GET /v1/api/me/creator", 200, JsonSerializer.Serialize(new { success = true, result = new { termsAccepted = terms, live = new { allowed = true } } }));
        _server.On("GET /v1/api/live-streams", 200, """{"success":true,"result":{"data":[]}}""");
        _server.On("POST /v1/api/live-streams", 200, """{"success":true,"result":{"stream":{"id":"test","title":"Evening","status":"scheduled"}}}""");
        _server.On("GET /v1/api/live-streams/test/ingest", 200, """{"success":true,"result":{"ingest":{"protocol":"https-hls","url":"https://edge.invalid/live","streamKey":"fixture"}}}""");
        var shell = CreateShell();
        var vm = new StudioLiveViewModel(shell, _api);
        vm.AttachDevice(new LiveBroadcaster(camera, _api, checkpoint) { Put = (_, _, _, _) => Task.FromResult(201) });
        await shell.InitializeAsync();
        await ScreensSetup.Until(() => !vm.IsLoading && vm.Quota != null);
        return vm;
    }

    [Fact]
    public async Task CameraStartsOnlyOnRequestAndAccessDenialCanBeRetried()
    {
        var camera = new Camera { Denied = true };
        var vm = await DevicePage(camera, "");
        Assert.Equal(0, camera.Enumerations);
        await vm.PreviewDeviceAsync();
        Assert.Equal(LiveFailure.AccessDenied, vm.DeviceFailure?.Reason);
        camera.Denied = false;
        await vm.PreviewDeviceAsync();
        Assert.False(vm.DeviceReady);
        vm.DraftTitle = "Evening";
        Assert.True(vm.DeviceReady);
        Assert.True(await vm.LeaveDeviceAsync());
        Assert.False(camera.Capturing);
        Assert.Empty(_server.Calls("POST /v1/api/live-streams"));
    }

    [Fact]
    public async Task UnacceptedTermsExplainWhyWithoutOpeningDevices()
    {
        var camera = new Camera();
        var vm = await DevicePage(camera, "", terms: false);
        await vm.PreviewDeviceAsync();
        Assert.Equal(0, camera.Enumerations);
        var l = new Localizer("ar");
        Assert.Equal(l["studio.live.error.terms_required"], vm.DeviceNotice(l));
        Assert.False(vm.DeviceReady);
        Assert.True(await vm.LeaveDeviceAsync());
    }

    [Fact]
    public async Task RtmpFallbackUsesSameStreamAndKeepsCredentialsOutOfDeviceView()
    {
        var camera = new Camera();
        var vm = await DevicePage(camera, "");
        _server.On("GET /v1/api/live-streams/test/ingest", 200, """{"success":true,"result":{"ingest":{"protocol":"rtmp","url":"rtmps://edge.invalid/live","streamKey":"fixture"}}}""");
        await vm.PreviewDeviceAsync();
        vm.DraftTitle = "Evening";
        await vm.StartDeviceAsync();
        Assert.Equal(LiveFailure.UnsupportedProtocol, vm.DeviceFailure?.Reason);
        Assert.Null(vm.Ingest);
        Assert.False(camera.Capturing);
        Assert.Contains("protocol=https-hls", Assert.Single(_server.Calls("GET /v1/api/live-streams/test/ingest")).Query);
        Assert.True(await vm.LeaveDeviceAsync());
        Assert.Equal(StudioLiveProtocol.Rtmp, vm.Ingest?.Protocol);
        Assert.Single(_server.Calls("POST /v1/api/live-streams"));
    }

    [Fact]
    public async Task LeavingRequiresConfirmationAndUnconfirmedEndRetriesWithoutCapture()
    {
        var camera = new Camera();
        var checkpoint = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            var vm = await DevicePage(camera, checkpoint);
            await vm.PreviewDeviceAsync();
            vm.DraftTitle = "Evening";
            await vm.StartDeviceAsync();
            await ScreensSetup.Until(() => vm.DevicePhase == BroadcastPhase.Live);
            vm.ToggleMute();
            await ScreensSetup.Until(() => camera.Muted);
            vm.SwitchCamera();
            await ScreensSetup.Until(() => vm.Inputs.Camera == "two" && camera.Opens == 3);
            Assert.False(await vm.LeaveDeviceAsync());
            Assert.True(camera.Capturing);
            vm.ConfirmDeviceEnd = () => Task.FromResult(true);
            _server.On("POST /v1/api/live-streams/test/end", 500, """{"success":false}""");
            Assert.False(await vm.LeaveDeviceAsync());
            Assert.True(vm.RetryEnd);
            Assert.False(camera.Capturing);
            _server.On("POST /v1/api/live-streams/test/end", 200, """{"success":true,"result":{"state":{"status":"ended","vodUrl":"https://edge.invalid/vod"}}}""");
            Assert.True(await vm.EndDeviceAsync());
            Assert.True(vm.DeviceEnded);
            Assert.Equal(3, camera.Opens);
            Assert.Equal("https://edge.invalid/vod", vm.EffectiveVodUrl);
            string? watched = null;
            vm.OpenWatchPage = s => watched = s.Id;
            vm.WatchRecording();
            Assert.Equal("test", watched);
            Assert.True(await vm.LeaveDeviceAsync());
        }
        finally { File.Delete(checkpoint); }
    }

    [Theory]
    [InlineData("en")]
    [InlineData("ar")]
    public void DeviceErrorsUseDistinctLocalizedMessages(string language)
    {
        var l = new Localizer(language);
        var messages = Enum.GetValues<LiveFailure>().Select(reason =>
            StudioLiveViewModel.FailureText(l, new(reason, "isofmp4mux"))).ToList();
        Assert.Equal(messages.Count, messages.Distinct().Count());
        Assert.All(messages, message => Assert.DoesNotContain("studio.", message));
        Assert.Contains(messages, message => message.Contains("gst-plugin-fmp4"));
        Assert.Equal("studio.device.tier", StudioLiveViewModel.DeviceApiError("live_not_in_tier"));
        Assert.Equal("studio.live.error.terms_required", StudioLiveViewModel.DeviceApiError("terms_required"));
    }

#if DEMO_HOOKS
    [Theory]
    [InlineData("live-device-setup", BroadcastPhase.Preview)]
    [InlineData("live-device-onair", BroadcastPhase.Live)]
    [InlineData("live-device-weak", BroadcastPhase.Live)]
    [InlineData("live-device-reconnecting", BroadcastPhase.Reconnecting)]
    [InlineData("live-device-end", BroadcastPhase.Live)]
    [InlineData("live-device-ended", BroadcastPhase.Ended)]
    [InlineData("live-device-ready", BroadcastPhase.Ended)]
    [InlineData("live-device-retry", BroadcastPhase.Failed)]
    public void ReviewUsesSyntheticFrameAndLocalizedDeviceState(string scene, BroadcastPhase expected)
    {
        var vm = new StudioLiveViewModel(CreateShell(), _api);
        var l = new Localizer("ar");
        vm.ShowDeviceScene(scene, l);
        Assert.NotEmpty(vm.SceneFrame!);
        Assert.Equal(expected, vm.DevicePhase);
        Assert.Equal(expected is BroadcastPhase.Live or BroadcastPhase.Reconnecting, vm.DeviceOnAir);
        Assert.Equal(expected == BroadcastPhase.Ended, vm.DeviceEnded);
        Assert.Equal(scene == "live-device-ready", vm.RecordingReady);
        if (vm.DeviceOnAir) Assert.Contains("١٢:٣٤", vm.DeviceBadge(l));
        Assert.Empty(_server.Requests);
    }
#endif

    [Fact]
    public async Task NavigationWaitsForLiveConfirmationWithoutChangingHistoryOnCancel()
    {
        var shell = CreateShell();
        await shell.InitializeAsync();
        var pages = new StudioPages(shell, new AnalyticsViewModel(shell, new StudioApiClient(_transport)), StudioPages.Live);
        var decision = new TaskCompletionSource<bool>();
        pages.BeforeLeavingLive = () => decision.Task;
        pages.Select(StudioPages.Videos);
        Assert.Equal(StudioPages.Live, pages.Current);
        decision.SetResult(false);
        Assert.Equal(StudioPages.Live, pages.Wanted);
        Assert.False(pages.CanGoBack);
        decision = new();
        pages.Select(StudioPages.Videos);
        decision.SetResult(true);
        await ScreensSetup.Until(() => pages.Current == StudioPages.Videos);
        Assert.True(pages.GoBack());
        Assert.Equal(StudioPages.Live, pages.Current);
        pages.BeforeLeavingLive = () => Task.FromResult(false);
        Assert.False(pages.GoForward());
        Assert.True(pages.CanGoForward);
    }

    private static string CreatePrivateTempDirectory()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".aun-live-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return dir;
    }

    [Fact]
    public async Task ErrorCodePrefersMachineCodeOverHumanErrorSentenceAndParses429Body()
    {
        _server.On("POST /v1/api/live-streams", 402, """{"success":false,"code":"live_hours_used","error":"This month's live streaming hours are used."}""");
        var ex = await Assert.ThrowsAsync<StudioApiException>(() =>
            _api.CreateLiveStreamAsync(new StudioLiveCreateRequest { Title = "Friday Q&A" }, "c1"));
        Assert.Equal(402, ex.Status);
        Assert.Equal("live_hours_used", ex.Code);

        _server.On("POST /v1/api/live-streams", 429, """{"success":false,"code":"live_chat_slow_mode","retryAfter":12}""");
        var rate = await Assert.ThrowsAsync<RateLimitedException>(() =>
            _api.CreateLiveStreamAsync(new StudioLiveCreateRequest { Title = "Friday Q&A" }, "c1"));
        Assert.Equal("live_chat_slow_mode", rate.Code);
        Assert.Equal(TimeSpan.FromSeconds(12), rate.RetryAfter);
    }

    [Fact]
    public async Task ClientListsCreatesGetsDeletesAndReadsIngestWithChannelHeader()
    {
        _server.On("GET /v1/api/me/creator", 200, """
            {"success":true,"result":{"termsAccepted":true,"live":{"allowed":true,"unlimited":false,"hoursMonth":20,"usedMinutes":90,"maxStreamMinutes":240,"reason":null}}}
            """);
        _server.On("GET /v1/api/live-streams", 200, """
            {"success":true,"result":{"cursor":"next-1","data":[
              {"id":"s1","channelId":"c1","title":"Evening Q&A","status":"scheduled","kind":"live","isPrivate":false,"dateCreated":"2026-11-21T16:00:00Z"},
              {"id":"s2","channelId":"c1","title":"Premiere talk","status":"scheduled","kind":"premiere","isPrivate":true,"dateCreated":"2026-11-20T16:00:00Z"}
            ]}}
            """);
        _server.On("POST /v1/api/live-streams", 200, """
            {"success":true,"result":{"stream":{"id":"s3","channelId":"c1","title":"New Broadcast","description":"Weekly","status":"scheduled","isPrivate":true}}}
            """);
        _server.On("GET /v1/api/live-streams/s3", 200, """
            {"success":true,"result":{"stream":{"id":"s3","channelId":"c1","title":"New Broadcast","status":"live","isPrivate":true}}}
            """);
        _server.On("GET /v1/api/live-streams/s3/ingest", 200, """
            {"success":true,"result":{
              "ingest":{"protocol":"https-hls","url":"https://ingest.example.net/ingest/sess-3","streamKey":"sk_secret_3","ffmpegExample":"ffmpeg -i in.mp4 https://ingest.example.net/ingest/sess-3/sk_secret_3/720/index.m3u8"},
              "state":{"streamId":"s3","sessionId":"sess-3","status":"scheduled","sessionStatus":"idle","receiving":false,"viewers":0,"canModerate":true}
            }}
            """);
        _server.On("DELETE /v1/api/live-streams/s3", 200, """{"success":true,"result":{"deleted":true}}""");

        var quota = await _api.LiveQuotaAsync();
        Assert.NotNull(quota);
        Assert.True(quota!.Allowed);
        Assert.Equal(20, quota.HoursMonth);
        Assert.Equal(90, quota.UsedMinutes);
        Assert.Equal(240, quota.MaxStreamMinutes);

        var page = await _api.ListLiveStreamsAsync("c1", "cur-0", 15);
        Assert.Equal("next-1", page.Cursor);
        Assert.Equal(2, page.Items.Count);
        Assert.True(page.Items[0].HasEncoderIngest);
        Assert.False(page.Items[1].HasEncoderIngest);
        var listCall = _server.Calls("GET /v1/api/live-streams")[0];
        Assert.Contains("channelId=c1", listCall.Query);
        Assert.Contains("cursor=cur-0", listCall.Query);
        Assert.Contains("limit=15", listCall.Query);
        Assert.Equal("c1", listCall.Headers["channelId"]);

        var created = await _api.CreateLiveStreamAsync(new StudioLiveCreateRequest
        {
            Title = "  New Broadcast  ",
            Description = "  Weekly ",
            IsPrivate = true,
        }, "c1");
        Assert.Equal("s3", created.Id);
        var createCall = _server.Calls("POST /v1/api/live-streams")[0];
        Assert.Equal("c1", createCall.Headers["channelId"]);
        using (var doc = JsonDocument.Parse(createCall.Text))
        {
            Assert.Equal("New Broadcast", doc.RootElement.GetProperty("title").GetString());
            Assert.Equal("Weekly", doc.RootElement.GetProperty("description").GetString());
            Assert.True(doc.RootElement.GetProperty("isPrivate").GetBoolean());
        }

        var fetched = await _api.GetLiveStreamAsync("s3", "c1");
        Assert.Equal(StudioLiveStatus.Live, fetched.Status);

        var ingestView = await _api.GetLiveIngestAsync("s3", "c1");
        Assert.NotNull(ingestView.Ingest);
        Assert.Equal(StudioLiveProtocol.HttpsHls, ingestView.Ingest!.Protocol);
        Assert.Equal("https-hls", ingestView.Ingest.WireProtocol);
        Assert.Equal("sk_secret_3", ingestView.Ingest.StreamKey);
        Assert.NotNull(ingestView.State);
        Assert.Equal("sess-3", ingestView.State!.SessionId);

        await _api.DeleteLiveStreamAsync("s3", "c1");
        Assert.Single(_server.Calls("DELETE /v1/api/live-streams/s3"));
    }

    [Fact]
    public void ObsProfileExportGeneratesValidRtmpAndHttpsHlsProfilesAndRejectsInjection()
    {
        var rtmp = new StudioLiveIngest
        {
            Protocol = StudioLiveProtocol.Rtmp,
            Url = "rtmps://live-ingest.example.net/live",
            StreamKey = "aun_key_12345",
        };
        var serviceJson = ObsProfileExport.ServiceJson(rtmp);
        using (var parsed = JsonDocument.Parse(serviceJson))
        {
            Assert.Equal("rtmp_custom", parsed.RootElement.GetProperty("type").GetString());
            var settings = parsed.RootElement.GetProperty("settings");
            Assert.Equal("rtmps://live-ingest.example.net/live", settings.GetProperty("server").GetString());
            Assert.Equal("aun_key_12345", settings.GetProperty("key").GetString());
            Assert.False(settings.GetProperty("use_auth").GetBoolean());
        }

        var rtmpIni = ObsProfileExport.BasicIni(rtmp, "Al Ummah Now - Noor");
        Assert.Contains("Mode=Simple", rtmpIni);
        Assert.Contains("VBitrate=4500", rtmpIni);
        Assert.Contains("StreamEncoder=x264", rtmpIni);

        var hls = new StudioLiveIngest
        {
            Protocol = StudioLiveProtocol.HttpsHls,
            Url = "https://edge-ingest.example.net/ingest/sess-42/",
            StreamKey = "hls_key_99",
        };
        var hlsIni = ObsProfileExport.BasicIni(hls, "Al Ummah Now - Noor");
        Assert.Contains("Mode=Advanced", hlsIni);
        Assert.Contains("RecType=FFmpeg", hlsIni);
        Assert.Contains("FFOutputToFile=false", hlsIni);
        Assert.Contains("FFURL=https://edge-ingest.example.net/ingest/sess-42/hls_key_99/720/index.m3u8", hlsIni);
        Assert.Contains("hls_segment_filename=https://edge-ingest.example.net/ingest/sess-42/hls_key_99/720/seg_%d.m4s", hlsIni);

        // Path traversal & invalid filename characters stripped from profile name
        var safeName = ObsProfileExport.ProfileName("../Noor:Channel*Test?");
        Assert.DoesNotContain("..", safeName);
        Assert.DoesNotContain("/", safeName);
        Assert.DoesNotContain(":", safeName);
        Assert.StartsWith("Al Ummah Now - ", safeName);

        // Control characters in URL or stream key rejected
        Assert.Throws<ArgumentException>(() => ObsProfileExport.BasicIni(new StudioLiveIngest
        {
            Protocol = StudioLiveProtocol.Rtmp,
            Url = "rtmps://good.example/live\nEvil=1",
            StreamKey = "k",
        }));
        Assert.Throws<ArgumentException>(() => ObsProfileExport.ServiceJson(new StudioLiveIngest
        {
            Protocol = StudioLiveProtocol.Rtmp,
            Url = "rtmps://good.example/live",
            StreamKey = "k\r\ninjected",
        }));
    }

    [Fact]
    public void ObsProfileExportDetectsInstalledDirsAndWritesFilesWithoutBom()
    {
        var temp = CreatePrivateTempDirectory();
        try
        {
            // Absent OBS root returns null so the UI prompts for a folder
            Assert.Null(ObsProfileExport.DetectObsProfilesDirectory(_ => null, temp, temp, isWindows: false, isMacOs: false));

            // Linux XDG_CONFIG_HOME/obs-studio present
            var xdg = Path.Combine(temp, "xdg");
            Directory.CreateDirectory(Path.Combine(xdg, "obs-studio"));
            var detectedLinux = ObsProfileExport.DetectObsProfilesDirectory(
                k => k == "XDG_CONFIG_HOME" ? xdg : null,
                temp,
                null,
                isWindows: false,
                isMacOs: false);
            Assert.Equal(Path.Combine(xdg, "obs-studio", "basic", "profiles"), detectedLinux);

            // Windows %APPDATA%\obs-studio present
            var appData = Path.Combine(temp, "appdata");
            Directory.CreateDirectory(Path.Combine(appData, "obs-studio"));
            var detectedWin = ObsProfileExport.DetectObsProfilesDirectory(_ => null, temp, appData, isWindows: true, isMacOs: false);
            Assert.Equal(Path.Combine(appData, "obs-studio", "basic", "profiles"), detectedWin);

            var ingest = new StudioLiveIngest
            {
                Protocol = StudioLiveProtocol.Rtmp,
                Url = "rtmps://live-ingest.example.net/live",
                StreamKey = "secret_obs_key",
            };
            var (profileName, writtenDir) = ObsProfileExport.WriteProfile(detectedLinux!, ingest, "قناة النور");
            Assert.Equal("Al Ummah Now - قناة النور", profileName);
            var iniBytes = File.ReadAllBytes(Path.Combine(writtenDir, "basic.ini"));
            var jsonBytes = File.ReadAllBytes(Path.Combine(writtenDir, "service.json"));
            // No UTF-8 BOM
            Assert.False(iniBytes.Length >= 3 && iniBytes[0] == 0xEF && iniBytes[1] == 0xBB && iniBytes[2] == 0xBF);
            Assert.False(jsonBytes.Length >= 3 && jsonBytes[0] == 0xEF && jsonBytes[1] == 0xBB && jsonBytes[2] == 0xBF);

            if (!OperatingSystem.IsWindows())
            {
                var mode = File.GetUnixFileMode(Path.Combine(writtenDir, "service.json"));
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, mode);
            }
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }

    [Fact]
    public async Task LivePageFollowsLiveFeatureAndViewModelHidesKeyByDefaultAndExportsObs()
    {
        var temp = CreatePrivateTempDirectory();
        try
        {
            _server.On("GET /v1/api/me/creator", 200, """
                {"success":true,"result":{"termsAccepted":true,"live":{"allowed":true,"unlimited":false,"hoursMonth":20,"usedMinutes":150,"maxStreamMinutes":240}}}
                """);
            _server.On("GET /v1/api/live-streams", 200, """
                {"success":true,"result":{"data":[
                  {"id":"s1","channelId":"c1","title":"Friday Live","status":"scheduled","kind":"live","isPrivate":false}
                ]}}
                """);
            _server.On("GET /v1/api/live-streams/s1/ingest", 200, """
                {"success":true,"result":{
                  "ingest":{"protocol":"rtmp","url":"rtmps://live.example.net/app","streamKey":"secret_key_abc","ffmpegExample":"ffmpeg -i in.mp4 rtmps://live.example.net/app/secret_key_abc"},
                  "state":{"streamId":"s1","status":"scheduled","receiving":false}
                }}
                """);

            _liveFeatureOn = false;
            var shell = CreateShell();
            var pages = new StudioPages(shell, new AnalyticsViewModel(shell, new StudioApiClient(_transport)), StudioPages.Live);
            var vm = new StudioLiveViewModel(shell, _api);

            await shell.InitializeAsync();
            // When live feature is off: page is hidden, Dashboard shows instead, and zero live API calls were made!
            Assert.False(pages.IsVisible(StudioPages.Live));
            Assert.Equal(StudioPages.Dashboard, pages.Current);
            Assert.Empty(_server.Requests);

            // Turn live feature on: Live tab appears and StudioLiveViewModel automatically loads streams + ingest
            _liveFeatureOn = true;
            await shell.RefreshFeaturesAsync(force: true);
            await ScreensSetup.Until(() => !vm.IsLoading && vm.Ingest != null);

            Assert.True(pages.IsVisible(StudioPages.Live));
            Assert.Equal(StudioPages.Live, pages.Current);
            Assert.Single(vm.Streams);
            Assert.NotNull(vm.Ingest);

            // Key hidden by default, and masked inside ffmpeg command too
            Assert.False(vm.IsKeyRevealed);
            Assert.Equal(ObsProfileExport.HiddenKeyMask, vm.DisplayedStreamKey);
            Assert.DoesNotContain("secret_key_abc", vm.DisplayedFfmpegCommand);
            Assert.Contains(ObsProfileExport.InlineSecretMask, vm.DisplayedFfmpegCommand);

            // Copy copies the real unmasked secret even while hidden
            string? copied = null;
            vm.CopyToClipboard = text => copied = text;
            vm.CopyStreamKey();
            Assert.Equal("secret_key_abc", copied);
            Assert.Equal("studio.live.copiedStreamKey", vm.NoticeKey);

            vm.CopyServerUrl();
            Assert.Equal("rtmps://live.example.net/app", copied);

            // Reveal toggles and exposes the real key, then hides again
            vm.ToggleRevealKey();
            Assert.True(vm.IsKeyRevealed);
            Assert.Equal("secret_key_abc", vm.DisplayedStreamKey);
            Assert.Contains("secret_key_abc", vm.DisplayedFfmpegCommand);

            // Quota formatting in English and Arabic (Eastern Arabic digits, Arabic comma)
            var enQuota = vm.QuotaLine(new Localizer("en"));
            var arQuota = vm.QuotaLine(new Localizer("ar"));
            Assert.Equal("2.5 of 20 live hours used this month · up to 240 minutes per stream", enQuota);
            Assert.Equal("استُخدمت ٢٫٥ من ٢٠ ساعة بث هذا الشهر، حتى ٢٤٠ دقيقة لكل بث", arQuota);

            // One-click OBS export writes profile directory named with channel + stream title
            var obsDir = Path.Combine(temp, "obs-profiles");
            vm.DetectObsProfilesDir = () => obsDir;
            await vm.ExportToObsAsync();
            Assert.Equal("studio.live.obs.exported", vm.NoticeKey);
            Assert.True(File.Exists(Path.Combine(obsDir, "Al Ummah Now - Noor Channel - Friday Live", "service.json")));
            Assert.True(File.Exists(Path.Combine(obsDir, "Al Ummah Now - Noor Channel - Friday Live", "basic.ini")));

            // Standalone service.json export via file picker fallback
            var standalone = Path.Combine(temp, "custom-service.json");
            vm.PickObsServiceSavePath = _ => Task.FromResult<string?>(standalone);
            await vm.SaveObsServiceFileAsync();
            Assert.Equal("studio.live.obs.savedService", vm.NoticeKey);
            Assert.True(File.Exists(standalone));
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }

    [Fact]
    public async Task CreateDeleteRoleChecksAndQuotaErrorDoesNotHideLiveTab()
    {
        _server.On("GET /v1/api/me/creator", 200, """{"success":true,"result":{"termsAccepted":true,"live":{"allowed":true,"unlimited":true,"hoursMonth":null,"usedMinutes":0}}}""");
        _server.On("GET /v1/api/live-streams", 200, """{"success":true,"result":{"data":[]}}""");

        var shell = CreateShell();
        var vm = new StudioLiveViewModel(shell, _api);
        await shell.InitializeAsync();
        await ScreensSetup.Until(() => !vm.IsLoading);

        Assert.True(vm.CanManage);
        Assert.Null(vm.QuotaLine(new Localizer("en"))); // Unlimited has no quota line

        // Empty title validation
        vm.DraftTitle = "   ";
        await vm.CreateStreamAsync();
        Assert.Equal("studio.live.titleRequired", vm.ErrorKey);

        // A title over the cap is refused here, and the server's refusal reads the same
        vm.DraftTitle = new string('x', VideoTitle.Max + 1);
        await vm.CreateStreamAsync();
        Assert.Equal(VideoTitleText.TooLongKey, vm.ErrorKey);
        Assert.Empty(_server.Calls("POST /v1/api/live-streams"));
        _server.On("POST /v1/api/live-streams", 400, """{"success":false,"code":"title_too_long"}""");
        vm.DraftTitle = new string('x', 121);
        await vm.CreateStreamAsync();
        Assert.Equal(VideoTitleText.TooLongKey, vm.ErrorKey);
        Assert.Contains(new string('x', 121), Assert.Single(_server.Calls("POST /v1/api/live-streams")).Text);

        // 402 live_hours_used shows error key without hiding the Live tab
        _server.On("POST /v1/api/live-streams", 402, """{"success":false,"code":"live_hours_used","error":"Hours exhausted."}""");
        vm.DraftTitle = "Evening Stream";
        await vm.CreateStreamAsync();
        Assert.Equal("studio.live.error.live_hours_used", vm.ErrorKey);
        Assert.True(shell.Features.IsOn(UserFeatures.Live));

        // Successful create + ingest load + confirmed delete
        _server.On("POST /v1/api/live-streams", 200, """{"success":true,"result":{"stream":{"id":"s-new","channelId":"c1","title":"Evening Stream","status":"scheduled"}}}""");
        _server.On("GET /v1/api/live-streams/s-new/ingest", 200, """{"success":true,"result":{"ingest":{"protocol":"rtmp","url":"rtmps://live.example.net/app","streamKey":"k1","ffmpegExample":"ffmpeg k1"}}}""");
        _server.On("DELETE /v1/api/live-streams/s-new", 200, """{"success":true,"result":{"deleted":true}}""");

        await vm.CreateStreamAsync();
        Assert.Equal("", vm.DraftTitle);
        Assert.Equal("s-new", vm.SelectedStream?.Id);
        Assert.Equal("k1", vm.Ingest?.StreamKey);

        // Cancelled confirmation leaves stream intact
        vm.Confirm = (_, _) => Task.FromResult(false);
        await vm.DeleteStreamAsync(vm.SelectedStream!);
        Assert.Single(vm.Streams);

        // Confirmed delete removes stream and clears ingest
        vm.Confirm = (_, _) => Task.FromResult(true);
        await vm.DeleteStreamAsync(vm.SelectedStream!);
        Assert.Empty(vm.Streams);
        Assert.Null(vm.Ingest);
        Assert.Equal("studio.live.deleted", vm.NoticeKey);

        // Switching to Editor channel (without live.manage) disables CanManage; Admin channel (with live.manage) enables CanManage
        shell.SelectChannel(shell.Channels[1]); // c2: editor
        Assert.False(vm.CanManage);
        Assert.False(vm.IsChannelOwner);

        shell.SelectChannel(shell.Channels[2]); // c3: admin with live.manage
        Assert.True(vm.CanManage);
        Assert.False(vm.IsChannelOwner);
    }

    [Fact]
    public async Task ObsProfileCollisionReservesDirectoryAtomicallyAndServiceOverwriteRequiresConfirm()
    {
        var temp = CreatePrivateTempDirectory();
        try
        {
            var obsDir = Path.Combine(temp, "profiles");
            var firstIngest = new StudioLiveIngest
            {
                Protocol = StudioLiveProtocol.Rtmp,
                Url = "rtmps://live.example.net/app",
                StreamKey = "key_stream_one",
            };
            var secondIngest = new StudioLiveIngest
            {
                Protocol = StudioLiveProtocol.HttpsHls,
                Url = "https://edge.example.net/ingest/s2",
                StreamKey = "key_stream_two",
            };

            // Same truncated channel/title creates " (2)" and " (3)" without touching the first profile's files
            var longTitle = new string('Q', 80);
            var (name1, dir1) = ObsProfileExport.WriteProfile(obsDir, firstIngest, "Noor Channel", longTitle);
            var originalIni = File.ReadAllText(Path.Combine(dir1, "basic.ini"));
            var originalService = File.ReadAllText(Path.Combine(dir1, "service.json"));

            // Exclusive directory reservation returns false on an existing profile folder without disturbing its files
            Assert.False(ObsProfileExport.TryCreateExclusiveOwnerOnlyDirectory(dir1));
            Assert.Equal(originalService, File.ReadAllText(Path.Combine(dir1, "service.json")));

            var (name2, dir2) = ObsProfileExport.WriteProfile(obsDir, secondIngest, "Noor Channel", longTitle);
            var (name3, _) = ObsProfileExport.WriteProfile(obsDir, secondIngest, "Noor Channel", longTitle);
            Assert.NotEqual(name1, name2);
            Assert.EndsWith(" (2)", name2);
            Assert.EndsWith(" (3)", name3);
            Assert.True(name2.Length <= 64);

            // Original profile files were NOT modified
            Assert.Equal(originalIni, File.ReadAllText(Path.Combine(dir1, "basic.ini")));
            Assert.Equal(originalService, File.ReadAllText(Path.Combine(dir1, "service.json")));
            Assert.Contains("key_stream_two", File.ReadAllText(Path.Combine(dir2, "basic.ini")));

            // Parallel exports for the same title atomically reserve distinct profile directories without races
            var raceDir = Path.Combine(temp, "race-profiles");
            var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(i => Task.Run(() =>
                ObsProfileExport.WriteProfile(raceDir, new StudioLiveIngest
                {
                    Protocol = StudioLiveProtocol.Rtmp,
                    Url = "rtmps://live.example.net/app",
                    StreamKey = "race_key_" + i,
                }, "Noor Channel", "Concurrent Stream"))));
            Assert.Equal(6, results.Select(r => r.ProfileName).Distinct(StringComparer.Ordinal).Count());
            foreach (var (_, rDir) in results)
            {
                Assert.True(File.Exists(Path.Combine(rDir, "basic.ini")));
                Assert.True(File.Exists(Path.Combine(rDir, "service.json")));
            }

            // Standalone service.json overwrite requires explicit user confirmation and preserves existing file on refusal
            _server.On("GET /v1/api/me/creator", 200, """{"success":true,"result":{"termsAccepted":true,"live":{"allowed":true,"unlimited":true}}}""");
            _server.On("GET /v1/api/live-streams", 200, """{"success":true,"result":{"data":[{"id":"s1","channelId":"c1","title":"Stream 1","status":"scheduled","kind":"live"}]}}""");
            _server.On("GET /v1/api/live-streams/s1/ingest", 200, """{"success":true,"result":{"ingest":{"protocol":"rtmp","url":"rtmps://live.example.net/app","streamKey":"key_replacement"}}}""");

            var shell = CreateShell();
            var vm = new StudioLiveViewModel(shell, _api) { DetectObsProfilesDir = () => obsDir };
            await shell.InitializeAsync();
            await ScreensSetup.Until(() => vm.Ingest != null);

            var existingService = Path.Combine(temp, "service.json");
            ObsProfileExport.WriteServiceFile(existingService, firstIngest);
            Assert.Throws<IOException>(() => ObsProfileExport.WriteServiceFile(existingService, secondIngest, overwrite: false));
            Assert.Contains("key_stream_one", File.ReadAllText(existingService));

            vm.PickObsServiceSavePath = _ => Task.FromResult<string?>(existingService);
            vm.Confirm = (_, _) => Task.FromResult(false);
            await vm.SaveObsServiceFileAsync();
            Assert.Contains("key_stream_one", File.ReadAllText(existingService));

            vm.Confirm = (_, _) => Task.FromResult(true);
            await vm.SaveObsServiceFileAsync();
            Assert.Contains("key_replacement", File.ReadAllText(existingService));
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }

    [Fact]
    public async Task ObsExportRejectsSharedDirectoryAncestorsLinksMacAclsAndCreatesOwnerOnlyFilesFromStart()
    {
        var temp = CreatePrivateTempDirectory();
        try
        {
            static void MakeWorldWritable(string dir)
            {
                if (OperatingSystem.IsWindows())
                {
                    var info = new DirectoryInfo(dir);
                    var acl = info.GetAccessControl();
                    acl.AddAccessRule(new FileSystemAccessRule(
                        new SecurityIdentifier(WellKnownSidType.WorldSid, null),
                        FileSystemRights.Modify,
                        InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
                        PropagationFlags.None,
                        AccessControlType.Allow));
                    info.SetAccessControl(acl);
                }
                else
                {
                    File.SetUnixFileMode(
                        dir,
                        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                        | UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
                        | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute);
                }
            }

            var sharedDir = Path.Combine(temp, "shared");
            Directory.CreateDirectory(sharedDir);
            MakeWorldWritable(sharedDir);

            // Private child directory under a world-writable ancestor must ALSO be rejected!
            var childUnderWritableAncestor = Path.Combine(sharedDir, "private-child");
            ObsProfileExport.TryCreateExclusiveOwnerOnlyDirectory(childUnderWritableAncestor);

            var hlsIngest = new StudioLiveIngest
            {
                Protocol = StudioLiveProtocol.HttpsHls,
                Url = "https://edge.example.net/ingest/sess-shared",
                StreamKey = "https_hls_secret_key",
            };

            Assert.Throws<IOException>(() => ObsProfileExport.WriteProfile(sharedDir, hlsIngest, "Noor Channel", "Evening"));
            Assert.Throws<IOException>(() => ObsProfileExport.WriteServiceFile(Path.Combine(sharedDir, "service.json"), hlsIngest));
            Assert.Throws<IOException>(() => ObsProfileExport.WriteProfile(childUnderWritableAncestor, hlsIngest, "Noor Channel", "Evening"));
            Assert.Empty(Directory.GetFileSystemEntries(childUnderWritableAncestor));

            if (OperatingSystem.IsWindows())
            {
                // Item 1: Windows directory check rejects an unrestricted null DACL on destination or ancestor
                using var identity = WindowsIdentity.GetCurrent();
                var userSid = identity.User!;
                var rawNullDacl = new RawSecurityDescriptor(ControlFlags.DiscretionaryAclPresent, userSid, null, null, null);
                var nullDaclBytes = new byte[rawNullDacl.BinaryLength];
                rawNullDacl.GetBinaryForm(nullDaclBytes, 0);
                Assert.True(ObsProfileExport.HasNullDiscretionaryAcl(nullDaclBytes));

                var rawUnpresentDacl = new RawSecurityDescriptor(ControlFlags.None, userSid, null, null, null);
                var unpresentBytes = new byte[rawUnpresentDacl.BinaryLength];
                rawUnpresentDacl.GetBinaryForm(unpresentBytes, 0);
                Assert.True(ObsProfileExport.HasNullDiscretionaryAcl(unpresentBytes));

                var normalDirSec = new DirectorySecurity();
                normalDirSec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
                normalDirSec.AddAccessRule(new FileSystemAccessRule(userSid, FileSystemRights.FullControl, AccessControlType.Allow));
                Assert.False(ObsProfileExport.HasNullDiscretionaryAcl(normalDirSec.GetSecurityDescriptorBinaryForm()));

                var nullDaclDir = Path.Combine(temp, "null-dacl-dir");
                Directory.CreateDirectory(nullDaclDir);
                var appliedNullSec = new DirectorySecurity();
                appliedNullSec.SetSecurityDescriptorBinaryForm(nullDaclBytes, AccessControlSections.Access);
                new DirectoryInfo(nullDaclDir).SetAccessControl(appliedNullSec);

                var privateUnderNullAncestor = Path.Combine(nullDaclDir, "private-sub");
                ObsProfileExport.TryCreateExclusiveOwnerOnlyDirectory(privateUnderNullAncestor);

                var nullEx1 = Assert.Throws<IOException>(() => ObsProfileExport.WriteProfile(nullDaclDir, hlsIngest, "Noor Channel", "Evening"));
                Assert.Contains("null DACL", nullEx1.Message, StringComparison.OrdinalIgnoreCase);
                var nullEx2 = Assert.Throws<IOException>(() => ObsProfileExport.WriteProfile(privateUnderNullAncestor, hlsIngest, "Noor Channel", "Evening"));
                Assert.Contains("null DACL", nullEx2.Message, StringComparison.OrdinalIgnoreCase);
                Assert.Throws<IOException>(() => ObsProfileExport.WriteServiceFile(Path.Combine(nullDaclDir, "service.json"), hlsIngest));
            }
            else
            {
                // Symlinked destination or symlinked ancestor is rejected
                var realTarget = Path.Combine(temp, "real-target");
                Directory.CreateDirectory(realTarget);
                File.SetUnixFileMode(realTarget, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                var linkDir = Path.Combine(temp, "linked-obs");
                Directory.CreateSymbolicLink(linkDir, realTarget);

                Assert.Throws<IOException>(() => ObsProfileExport.WriteProfile(linkDir, hlsIngest, "Noor Channel", "Evening"));
                Assert.Throws<IOException>(() => ObsProfileExport.WriteProfile(Path.Combine(linkDir, "nested"), hlsIngest, "Noor Channel", "Evening"));
                Assert.Empty(Directory.GetFileSystemEntries(realTarget));

                // Item 2: Unix exclusive rename publish + hard-link fallback unlink check & rollback
                var pubDir = Path.Combine(temp, "unix-publish");
                ObsProfileExport.TryCreateExclusiveOwnerOnlyDirectory(pubDir);

                var exclusiveTemp = Path.Combine(pubDir, ".exclusive.tmp");
                var exclusiveFinal = Path.Combine(pubDir, "service.json");
                File.WriteAllText(exclusiveTemp, "secret_one");
                ObsProfileExport.AtomicPublishSameVolume(exclusiveTemp, exclusiveFinal, overwrite: false);
                Assert.False(File.Exists(exclusiveTemp));
                Assert.Equal("secret_one", File.ReadAllText(exclusiveFinal));

                // Exclusive rename refuses to overwrite an existing destination
                var collidingTemp = Path.Combine(pubDir, ".colliding.tmp");
                File.WriteAllText(collidingTemp, "secret_two");
                Assert.Throws<IOException>(() => ObsProfileExport.AtomicPublishSameVolume(collidingTemp, exclusiveFinal, overwrite: false));
                Assert.Equal("secret_one", File.ReadAllText(exclusiveFinal));
                File.Delete(collidingTemp);

                // Fallback link+unlink: if unlink(temp) fails after link succeeded, published final name is immediately removed and export fails
                var failUnlinkTemp = Path.Combine(pubDir, ".fail-unlink.tmp");
                var failUnlinkFinal = Path.Combine(pubDir, "basic.ini");
                File.WriteAllText(failUnlinkTemp, "secret_rollback");
                Assert.Throws<IOException>(() =>
                {
                    if (!OperatingSystem.IsWindows())
                    {
                        ObsProfileExport.PublishHardLinkExclusiveUnix(failUnlinkTemp, failUnlinkFinal, unlinkTempOverride: _ => -1);
                    }
                });
                Assert.False(File.Exists(failUnlinkFinal));
                File.Delete(failUnlinkTemp);

                // Fallback link+unlink normal success path removes temp and publishes final
                var okLinkTemp = Path.Combine(pubDir, ".ok-link.tmp");
                var okLinkFinal = Path.Combine(pubDir, "fallback.ini");
                File.WriteAllText(okLinkTemp, "secret_ok");
                ObsProfileExport.PublishHardLinkExclusiveUnix(okLinkTemp, okLinkFinal);
                Assert.False(File.Exists(okLinkTemp));
                Assert.Equal("secret_ok", File.ReadAllText(okLinkFinal));
            }

            if (OperatingSystem.IsMacOS())
            {
                static void RunChmodAcl(params string[] args)
                {
                    using var proc = Process.Start(new ProcessStartInfo("chmod", args) { RedirectStandardError = true })!;
                    proc.WaitForExit();
                    Assert.Equal(0, proc.ExitCode);
                }

                // Item 3a: Deny-only ACL entries (like macOS default "everyone deny delete" on ~, Documents, Downloads, Library)
                // AND owner allow entries are accepted across both ancestors and destination
                var denyAncestor = Path.Combine(temp, "mac-deny-ancestor");
                var denyDest = Path.Combine(denyAncestor, "Downloads");
                Directory.CreateDirectory(denyDest);
                File.SetUnixFileMode(denyAncestor, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                File.SetUnixFileMode(denyDest, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                RunChmodAcl("+a", "everyone deny delete", denyAncestor);
                RunChmodAcl("+a", "everyone deny delete", denyDest);
                RunChmodAcl("+a", $"user:{Environment.UserName} allow write,add_file,delete_child", denyDest);
                try
                {
                    var (_, exportedUnderDeny) = ObsProfileExport.WriteProfile(denyDest, hlsIngest, "Noor Channel", "Evening");
                    Assert.True(File.Exists(Path.Combine(exportedUnderDeny, "service.json")));
                    var serviceInDeny = Path.Combine(denyDest, "standalone-service.json");
                    ObsProfileExport.WriteServiceFile(serviceInDeny, hlsIngest);
                    Assert.True(File.Exists(serviceInDeny));
                }
                finally
                {
                    RunChmodAcl("-N", denyDest);
                    RunChmodAcl("-N", denyAncestor);
                }

                // Item 3b: Existing ancestor with an untrusted allow-write/add/delete_child/writesecurity/chown ACL is refused
                // even when the child destination folder itself is 0700 with no ACL
                var badAncestor = Path.Combine(temp, "mac-bad-ancestor");
                var cleanChild = Path.Combine(badAncestor, "clean-obs");
                Directory.CreateDirectory(badAncestor);
                File.SetUnixFileMode(badAncestor, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                ObsProfileExport.TryCreateExclusiveOwnerOnlyDirectory(cleanChild);
                RunChmodAcl("+a", "everyone allow add_file", badAncestor);
                try
                {
                    var ancEx = Assert.Throws<IOException>(() => ObsProfileExport.WriteProfile(cleanChild, hlsIngest, "Noor Channel", "Evening"));
                    Assert.Contains("ACL", ancEx.Message, StringComparison.OrdinalIgnoreCase);
                    Assert.Empty(Directory.GetFileSystemEntries(cleanChild));
                }
                finally
                {
                    RunChmodAcl("-N", badAncestor);
                }

                // Item 3c: Destination directory with untrusted allow write/delete/chown ACL fails closed
                var macAclDir = Path.Combine(temp, "mac-acl-dir");
                Directory.CreateDirectory(macAclDir);
                File.SetUnixFileMode(macAclDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                foreach (var badPerm in new[] { "write", "delete", "delete_child", "writesecurity", "chown", "read,file_inherit,directory_inherit" })
                {
                    RunChmodAcl("+a", $"everyone allow {badPerm}", macAclDir);
                    try
                    {
                        var aclEx = Assert.Throws<IOException>(() => ObsProfileExport.WriteProfile(macAclDir, hlsIngest, "Noor Channel", "Evening"));
                        Assert.Contains("ACL", aclEx.Message, StringComparison.OrdinalIgnoreCase);
                        Assert.Empty(Directory.GetFileSystemEntries(macAclDir));
                    }
                    finally
                    {
                        RunChmodAcl("-N", macAclDir);
                    }
                }
            }

            // ViewModel reports failure (not success) when exporting to a shared directory
            _server.On("GET /v1/api/me/creator", 200, """{"success":true,"result":{"termsAccepted":true,"live":{"allowed":true,"unlimited":true}}}""");
            _server.On("GET /v1/api/live-streams", 200, """{"success":true,"result":{"data":[{"id":"s1","channelId":"c1","title":"Evening","status":"scheduled","kind":"live"}]}}""");
            _server.On("GET /v1/api/live-streams/s1/ingest", 200, """{"success":true,"result":{"ingest":{"protocol":"https-hls","url":"https://edge.example.net/ingest/s1","streamKey":"https_hls_secret_key"}}}""");

            var shell = CreateShell();
            var vm = new StudioLiveViewModel(shell, _api)
            {
                DetectObsProfilesDir = () => sharedDir,
                PickObsServiceSavePath = _ => Task.FromResult<string?>(Path.Combine(sharedDir, "service.json")),
            };
            await shell.InitializeAsync();
            await ScreensSetup.Until(() => vm.Ingest != null);

            await vm.ExportToObsAsync();
            Assert.Equal("studio.live.obs.failed", vm.ErrorKey);
            Assert.Null(vm.NoticeKey);

            vm.ErrorKey = null;
            await vm.SaveObsServiceFileAsync();
            Assert.Equal("studio.live.obs.failed", vm.ErrorKey);
            Assert.Null(vm.NoticeKey);

            // Exporting to a private directory locks down both basic.ini (HTTPS-HLS key) and service.json
            var privateDir = Path.Combine(temp, "private");
            var (_, writtenDir) = ObsProfileExport.WriteProfile(privateDir, hlsIngest, "Noor Channel", "Evening");
            foreach (var file in new[] { Path.Combine(writtenDir, "basic.ini"), Path.Combine(writtenDir, "service.json") })
            {
                if (OperatingSystem.IsWindows())
                {
                    var sec = new FileInfo(file).GetAccessControl(AccessControlSections.Access);
                    Assert.True(sec.AreAccessRulesProtected);
                }
                else
                {
                    Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
                }
            }
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }

    [Fact]
    public async Task PickerScopeSwitchAbortsExportClipboardSecretExpiresAndIsCreatingResetsOnSwitch()
    {
        var temp = CreatePrivateTempDirectory();
        try
        {
            var clock = new DateTimeOffset(2026, 11, 21, 18, 0, 0, TimeSpan.Zero);
            _server.On("GET /v1/api/me/creator", 200, """{"success":true,"result":{"termsAccepted":true,"live":{"allowed":true,"unlimited":true}}}""");
            _server.Routes["GET /v1/api/live-streams"] = req =>
            {
                var cid = req.Headers.TryGetValue("channelId", out var h) ? h : "c1";
                return cid == "c1"
                    ? FakeHttpServer.Answer.Json(200, """{"success":true,"result":{"data":[{"id":"s1","channelId":"c1","title":"C1 Stream","status":"scheduled","kind":"live"}]}}""")
                    : FakeHttpServer.Answer.Json(200, """{"success":true,"result":{"data":[]}}""");
            };
            _server.On("GET /v1/api/live-streams/s1/ingest", 200, """
                {"success":true,"result":{"ingest":{"protocol":"rtmp","url":"rtmps://live.example.net/app","streamKey":"old_c1_secret","ffmpegExample":"ffmpeg old_c1_secret"}}}
                """);
            _server.On("GET /v1/api/live-streams/s1/state", 200, """
                {"success":true,"result":{"streamId":"s1","status":"scheduled","sessionStatus":"idle","receiving":false}}
                """);

            var shell = CreateShell();
            var vm = new StudioLiveViewModel(shell, _api, () => clock);
            await shell.InitializeAsync();
            await ScreensSetup.Until(() => vm.Ingest != null);

            // 1. Secret clipboard expires after SecretClipboardLifetime and clears on scope/tab exit, but not if overwritten by public URL
            string? secretOnClipboard = null;
            var clipboardBusy = false;
            var clearedSecrets = new List<string>();
            vm.CopyToClipboard = s => secretOnClipboard = s;
            vm.CopySecretToClipboard = s => secretOnClipboard = s;
            vm.ClearOwnedSecretFromClipboard = s =>
            {
                clearedSecrets.Add(s);
                if (clipboardBusy) return false;
                if (secretOnClipboard == s) secretOnClipboard = null;
                return true;
            };

            vm.CopyStreamKey();
            Assert.Equal("old_c1_secret", secretOnClipboard);
            clock = clock.AddSeconds(59);
            vm.Tick();
            Assert.Equal("old_c1_secret", secretOnClipboard);
            clock = clock.AddSeconds(2);
            vm.Tick();
            Assert.Null(secretOnClipboard);
            Assert.Contains("old_c1_secret", clearedSecrets);

            // Item 4a: If clipboard is temporarily busy / EmptyClipboard fails on tab hide or initial shutdown attempt,
            // the pending-clear record is retained so the next Tick() or awaited shutdown pass retries and clears it
            clearedSecrets.Clear();
            vm.CopyFfmpegCommand();
            Assert.Equal("ffmpeg old_c1_secret", secretOnClipboard);
            clipboardBusy = true;
            vm.IsTabSelected = false;
            Assert.Single(clearedSecrets);
            Assert.Equal("ffmpeg old_c1_secret", secretOnClipboard); // Still on clipboard while busy
            Assert.False(vm.TryClearCopiedSecret()); // Shutdown retry 1 still sees busy clipboard and retains pending record
            Assert.Equal(2, clearedSecrets.Count);

            clipboardBusy = false;
            Assert.True(vm.TryClearCopiedSecret()); // Shutdown retry 2 succeeds and drops pending record
            Assert.Null(secretOnClipboard);
            Assert.Equal(3, clearedSecrets.Count);
            Assert.True(vm.TryClearCopiedSecret()); // Already cleared: no-op
            Assert.Equal(3, clearedSecrets.Count);
            vm.IsTabSelected = true;

            // Item 4b: If another app overwrote the clipboard before hide/shutdown, clear does NOT erase the other app's text
            // and drops the pending record once ownership is observed lost
            clearedSecrets.Clear();
            vm.CopyStreamKey();
            secretOnClipboard = "other_app_clipboard_text";
            Assert.True(vm.TryClearCopiedSecret());
            Assert.Equal("other_app_clipboard_text", secretOnClipboard);
            Assert.Single(clearedSecrets);
            Assert.True(vm.TryClearCopiedSecret());
            Assert.Single(clearedSecrets);

            // Copying stream key then copying public server URL drops secret ownership so timer won't clear the URL
            clearedSecrets.Clear();
            vm.CopyStreamKey();
            vm.CopyServerUrl();
            Assert.Equal("rtmps://live.example.net/app", secretOnClipboard);
            clock = clock.AddSeconds(120);
            vm.Tick();
            Assert.Empty(clearedSecrets);

            // 2. Switching channels while PickObsServiceSavePath is awaiting does NOT export the previous channel's key
            var pickerTcs = new TaskCompletionSource<string?>();
            var exportedPath = Path.Combine(temp, "switched-service.json");
            vm.DetectObsProfilesDir = () => null;
            vm.PickObsServiceSavePath = _ => pickerTcs.Task;

            var saveTask = vm.SaveObsServiceFileAsync();
            shell.SelectChannel(shell.Channels[2]); // Switch to c3 while file picker is open
            await ScreensSetup.Until(() => !vm.IsLoading);

            pickerTcs.SetResult(exportedPath);
            await saveTask;
            Assert.False(File.Exists(exportedPath));

            // 3. Switching channels while CreateStreamAsync is in flight resets IsCreating immediately and keeps Create enabled
            var slowCreateTcs = new TaskCompletionSource<StudioLiveStream>();
            var slowVm = new StudioLiveViewModel(shell, new ControllableLiveApi(_api) { OnCreate = () => slowCreateTcs.Task }, () => clock);
            slowVm.DraftTitle = "Slow Create";
            var createTask = slowVm.CreateStreamAsync();
            Assert.True(slowVm.IsCreating);

            // Channel switch immediately resets IsCreating so Create is not disabled on the newly selected channel
            shell.SelectChannel(shell.Channels[0]); // Back to c1
            Assert.False(slowVm.IsCreating);

            slowCreateTcs.SetResult(new StudioLiveStream { Id = "s-stale", ChannelId = "c3", Title = "Slow Create" });
            await createTask;
            Assert.False(slowVm.IsCreating);
            Assert.DoesNotContain(slowVm.Streams, s => s.Id == "s-stale");
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }

    [Fact]
    public async Task GoLiveFailoverLiveHealthPollingAndEndStreamRecordingSettle()
    {
        var clock = new DateTimeOffset(2026, 11, 21, 18, 0, 0, TimeSpan.Zero);
        _server.On("GET /v1/api/me/creator", 200, """{"success":true,"result":{"termsAccepted":true,"live":{"allowed":true,"unlimited":true,"hoursMonth":null,"usedMinutes":0}}}""");
        _server.On("GET /v1/api/live-streams", 200, """
            {"success":true,"result":{"data":[{"id":"s1","channelId":"c1","title":"Evening Broadcast","status":"scheduled","kind":"live"}]}}
            """);
        _server.On("GET /v1/api/live-streams/s1/ingest", 200, """
            {"success":true,"result":{
              "ingest":{"protocol":"rtmp","url":"rtmps://p1.example.net/live","streamKey":"key_p1","ffmpegExample":"ffmpeg key_p1"},
              "state":{"streamId":"s1","sessionId":"sess-1","status":"scheduled","sessionStatus":"idle","receiving":false}
            }}
            """);

        var shell = CreateShell();
        var vm = new StudioLiveViewModel(shell, _api, () => clock);
        await shell.InitializeAsync();
        await ScreensSetup.Until(() => !vm.IsLoading && vm.Ingest != null);

        Assert.Equal(StudioGoLivePhase.Ready, vm.Phase);
        Assert.Equal("studio.live.health.connection.idle", vm.ConnectionStateKey);
        Assert.False(vm.IsSignalArriving);
        Assert.True(vm.CanGoLive);
        Assert.False(vm.CanEndStream);

        // Reveal key before Go Live; failover during Go Live hands back a new provider's ingest & key, re-hiding the key!
        vm.ToggleRevealKey();
        Assert.True(vm.IsKeyRevealed);

        _server.On("POST /v1/api/live-streams/s1/start", 200, """
            {"success":true,"result":{
              "ingest":{"protocol":"https-hls","url":"https://p2.example.net/ingest/sess-2","streamKey":"key_p2","ffmpegExample":"ffmpeg key_p2"},
              "state":{"streamId":"s1","sessionId":"sess-2","status":"live","sessionStatus":"live","receiving":false,"pollAfterMs":4000}
            }}
            """);

        await vm.GoLiveAsync();
        Assert.Equal(StudioGoLivePhase.Waiting, vm.Phase);
        Assert.Equal("studio.live.health.connection.waiting", vm.ConnectionStateKey);
        Assert.Equal(StudioLiveProtocol.HttpsHls, vm.Ingest?.Protocol);
        Assert.Equal("key_p2", vm.Ingest?.StreamKey);
        Assert.False(vm.IsKeyRevealed); // Re-hidden because failover rotated the stream key
        Assert.False(vm.CanGoLive);
        Assert.True(vm.CanEndStream);

        // Polling is paused while IsPageActive is false, and respects pollAfterMs (4000 ms)
        var statePolls = 0;
        _server.Routes["GET /v1/api/live-streams/s1/state"] = _ =>
        {
            statePolls++;
            return FakeHttpServer.Answer.Json(200, """
                {"success":true,"result":{
                  "streamId":"s1","sessionId":"sess-2","status":"live","sessionStatus":"live","receiving":true,
                  "startedAt":"2026-11-21T18:01:00Z","bitrateKbps":3850,"viewers":64
                }}
                """);
        };

        clock = clock.AddSeconds(3);
        vm.Tick();
        Assert.Equal(0, statePolls); // Not yet 4000 ms

        clock = clock.AddSeconds(2);
        vm.IsPageActive = false;
        vm.Tick();
        Assert.Equal(0, statePolls); // Paused while page inactive

        vm.IsPageActive = true;
        vm.Tick();
        await ScreensSetup.Until(() => vm.Phase == StudioGoLivePhase.Live);

        Assert.Equal(1, statePolls);
        Assert.Equal(StudioGoLivePhase.Live, vm.Phase);
        Assert.Equal("studio.live.health.connection.connected", vm.ConnectionStateKey);
        Assert.True(vm.IsSignalArriving);
        var en = new Localizer("en");
        var ar = new Localizer("ar");
        Assert.Equal("3,850 kbps", vm.BitrateDisplay(en));
        Assert.Equal("٣٨٥٠ ك.ب/ث", vm.BitrateDisplay(ar));
        Assert.Equal("—", vm.DroppedFramesDisplay(en)); // Unreported by server -> graceful dash
        Assert.Equal("64", vm.WatchingDisplay(en));
        Assert.Equal("٦٤", vm.WatchingDisplay(ar));
        Assert.NotNull(vm.StartedAtDisplay(en));

        // End stream requires confirmation; first returns preparing recording (vodUrl: null), then settles once vodUrl arrives
        vm.Confirm = (_, _) => Task.FromResult(false);
        await vm.EndStreamAsync();
        Assert.Equal(StudioGoLivePhase.Live, vm.Phase);

        _server.On("POST /v1/api/live-streams/s1/end", 200, """
            {"success":true,"result":{"state":{"streamId":"s1","sessionId":"sess-2","status":"ended","sessionStatus":"ended","receiving":false,"vodUrl":null}}}
            """);
        vm.Confirm = (_, _) => Task.FromResult(true);
        await vm.EndStreamAsync();

        Assert.Equal(StudioGoLivePhase.Ended, vm.Phase);
        Assert.Null(vm.Ingest);
        Assert.Equal("studio.live.health.recordingPreparing", vm.RecordingStatusKey);
        Assert.False(vm.IsHealthSettled);

        // Next 5s poll delivers vodUrl -> Recording ready and polling stops!
        _server.Routes["GET /v1/api/live-streams/s1/state"] = _ =>
        {
            statePolls++;
            return FakeHttpServer.Answer.Json(200, """
                {"success":true,"result":{"streamId":"s1","sessionId":"sess-2","status":"ended","sessionStatus":"ended","receiving":false,"vodUrl":"https://cdn.example.net/vod/s1.m3u8"}}
                """);
        };
        clock = clock.AddSeconds(6);
        vm.Tick();
        await ScreensSetup.Until(() => vm.IsHealthSettled);

        Assert.True(vm.IsHealthSettled);
        Assert.Equal("studio.live.health.recordingReady", vm.RecordingStatusKey);

        // Settled streams make no further health polls
        var settledCount = statePolls;
        clock = clock.AddSeconds(30);
        vm.Tick();
        await Task.Delay(30);
        Assert.Equal(settledCount, statePolls);
    }

    [Fact]
    public async Task LateHealthReadAfterEndIsIgnoredAnd404OrCancelledStreamsStopPolling()
    {
        var clock = new DateTimeOffset(2026, 11, 21, 18, 0, 0, TimeSpan.Zero);
        _server.On("GET /v1/api/me/creator", 200, """{"success":true,"result":{"termsAccepted":true,"live":{"allowed":true,"unlimited":true}}}""");
        _server.On("GET /v1/api/live-streams", 200, """
            {"success":true,"result":{"data":[
              {"id":"s1","channelId":"c1","title":"Live One","status":"live","kind":"live"},
              {"id":"s2","channelId":"c1","title":"Cancelled Broadcast","status":"cancelled","kind":"live"}
            ]}}
            """);
        _server.On("GET /v1/api/live-streams/s1/ingest", 200, """
            {"success":true,"result":{
              "ingest":{"protocol":"rtmp","url":"rtmps://p1.example.net/live","streamKey":"k1"},
              "state":{"streamId":"s1","sessionId":"sess-1","status":"live","sessionStatus":"live","receiving":true,"bitrateKbps":4000}
            }}
            """);

        var latePollTcs = new TaskCompletionSource<StudioLiveState>();
        CancellationToken capturedPollToken = default;
        var controllable = new ControllableLiveApi(_api)
        {
            OnGetState = (_, ct) =>
            {
                capturedPollToken = ct;
                return latePollTcs.Task;
            },
        };

        var shell = CreateShell();
        var vm = new StudioLiveViewModel(shell, controllable, () => clock)
        {
            Confirm = (_, _) => Task.FromResult(true),
        };
        await shell.InitializeAsync();
        await ScreensSetup.Until(() => vm.CanEndStream);

        // Start an in-flight health GET before EndStreamAsync begins
        var staleHealthTask = vm.RefreshHealthAsync();
        Assert.False(capturedPollToken.IsCancellationRequested);

        // End stream succeeds while the older health GET is still in flight
        _server.On("POST /v1/api/live-streams/s1/end", 200, """
            {"success":true,"result":{"state":{"streamId":"s1","sessionId":"sess-1","status":"ended","sessionStatus":"ended","receiving":false,"vodUrl":null}}}
            """);
        await vm.EndStreamAsync();

        Assert.True(capturedPollToken.IsCancellationRequested);
        Assert.Equal(StudioGoLivePhase.Ended, vm.Phase);
        Assert.False(vm.CanEndStream);

        // Now the stale pre-End health response arrives claiming the stream is still live: must NOT undo Ended or re-enable End!
        latePollTcs.SetResult(new StudioLiveState
        {
            StreamId = "s1",
            SessionId = "sess-1",
            Status = StudioLiveStatus.Live,
            SessionStatus = "live",
            Receiving = true,
            BitrateKbps = 4200,
        });
        await staleHealthTask;
        Assert.Equal(StudioGoLivePhase.Ended, vm.Phase);
        Assert.False(vm.CanEndStream);

        // Fresh health read after End works and is not blocked by the cancelled poll's in-flight flag;
        // simulate 404 (stream deleted in another client): stops polling and advances selection to s2 (cancelled, no VOD)
        var stateCallsAfterEnd = 0;
        controllable.OnGetState = (_, _) =>
        {
            stateCallsAfterEnd++;
            throw StudioApiException.FromServer("not_found", 404, "not_found");
        };

        clock = clock.AddSeconds(6);
        vm.Tick();
        await ScreensSetup.Until(() => vm.SelectedStream?.Id != "s1");

        Assert.Equal(1, stateCallsAfterEnd);
        Assert.Equal("s2", vm.SelectedStream?.Id); // Refreshed selection to remaining stream
        Assert.Equal(StudioGoLivePhase.Ended, vm.Phase);
        Assert.Null(vm.RecordingStatusKey); // Cancelled stream has no "Preparing the recording…" banner
        Assert.True(vm.IsHealthSettled);    // Settled despite having no VOD URL

        // Cancelled stream never polls /state
        clock = clock.AddSeconds(30);
        vm.Tick();
        await Task.Delay(30);
        Assert.Equal(1, stateCallsAfterEnd);

        // Switching channels during post-End quota fetch does not leak Channel A's quota or poll deadline onto Channel B
        _server.Routes["GET /v1/api/live-streams"] = req =>
        {
            var cid = req.Headers.TryGetValue("channelId", out var h) ? h : "c1";
            return cid == "c1"
                ? FakeHttpServer.Answer.Json(200, """{"success":true,"result":{"data":[{"id":"s-end-a","channelId":"c1","title":"Channel A Live","status":"live","kind":"live"}]}}""")
                : FakeHttpServer.Answer.Json(200, """{"success":true,"result":{"data":[{"id":"s-live-b","channelId":"c3","title":"Channel B Live","status":"live","kind":"live"}]}}""");
        };
        _server.On("GET /v1/api/live-streams/s-end-a/ingest", 200, """
            {"success":true,"result":{"ingest":{"protocol":"rtmp","url":"rtmps://p1.example.net/live","streamKey":"ka"},"state":{"streamId":"s-end-a","status":"live","sessionStatus":"live","receiving":true}}}
            """);
        _server.On("GET /v1/api/live-streams/s-live-b/ingest", 200, """
            {"success":true,"result":{"ingest":{"protocol":"rtmp","url":"rtmps://p2.example.net/live","streamKey":"kb"},"state":{"streamId":"s-live-b","status":"live","sessionStatus":"live","receiving":true,"pollAfterMs":5000}}}
            """);
        _server.On("POST /v1/api/live-streams/s-end-a/end", 200, """
            {"success":true,"result":{"state":{"streamId":"s-end-a","status":"ended","sessionStatus":"ended","receiving":false,"vodUrl":null,"pollAfterMs":45000}}}
            """);

        controllable.OnGetState = null;
        await vm.LoadAsync();
        Assert.Equal("s-end-a", vm.SelectedStream?.Id);

        var postEndQuotaTcs = new TaskCompletionSource<StudioLiveQuota?>();
        controllable.OnLiveQuota = () => postEndQuotaTcs.Task;

        var endTask = vm.EndStreamAsync();
        shell.SelectChannel(shell.Channels[2]); // Switch to non-owner channel c3 while c1's post-End quota call is in flight
        // c3 has settled (its ingest read set its own 5 s deadline) before c1's End finishes
        await ScreensSetup.Until(() => vm.SelectedStream?.Id == "s-live-b" && !vm.IsLoading && !vm.IsLoadingIngest);

        var c3Polls = 0;
        controllable.OnGetState = (sid, _) =>
        {
            if (sid == "s-live-b") c3Polls++;
            return Task.FromResult(new StudioLiveState { StreamId = sid, Status = StudioLiveStatus.Live, SessionStatus = "live", Receiving = true });
        };

        postEndQuotaTcs.SetResult(new StudioLiveQuota { Allowed = true, Unlimited = false, HoursMonth = 20, UsedMinutes = 120 });
        await endTask;

        Assert.Null(vm.Quota); // c1's quota was NOT written onto c3
        clock = clock.AddSeconds(6); // c3's 5s poll deadline was NOT overwritten by c1's 45s pollAfterMs
        vm.Tick();
        await ScreensSetup.Until(() => c3Polls > 0);
        Assert.Equal(1, c3Polls);
    }

    [Fact]
    public async Task ChatClientRoutesAndPayloadsMatchVideosApiContract()
    {
        _server.On("GET /v1/api/live-streams/s1/chat", 200, """
            {"success":true,"result":{
              "messages":[
                {"id":"m2","streamId":"s1","userId":"v2","authorName":"Tariq","text":"Second","createdAt":"2026-11-21T18:02:00Z"},
                {"id":"m1","streamId":"s1","userId":"u1","authorName":"Noor","authorRole":"owner","text":"First","isPinned":true,"createdAt":"2026-11-21T18:01:00Z"}
              ],
              "pinned":{"id":"m1","streamId":"s1","userId":"u1","authorName":"Noor","authorRole":"owner","text":"First","isPinned":true,"createdAt":"2026-11-21T18:01:00Z"},
              "hasMore":true,
              "pollAfterMs":8000
            }}
            """);
        var page = await _api.GetLiveChatAsync("s1", before: "m9", limit: 25, channelId: "c1");
        Assert.Equal(2, page.Messages.Count);
        Assert.Equal("m1", page.Messages[0].Id); // Sorted chronologically even if server sends out-of-order
        Assert.Equal("m2", page.Messages[1].Id);
        Assert.Equal("m1", page.Pinned?.Id);
        Assert.True(page.HasMore);
        Assert.Equal(8000, page.PollAfterMs);
        var getChatReq = _server.Calls("GET /v1/api/live-streams/s1/chat")[0];
        Assert.Contains("before=m9", getChatReq.Query);
        Assert.Contains("limit=25", getChatReq.Query);
        Assert.Equal("c1", getChatReq.Headers["channelId"]);

        _server.On("GET /v1/api/live-streams/s1/chat/held", 200, """
            {"success":true,"result":{"messages":[{"id":"h1","streamId":"s1","userId":"v3","authorName":"Khalid","text":"Held msg","createdAt":"2026-11-21T18:03:00Z"}]}}
            """);
        var held = await _api.GetHeldLiveChatAsync("s1", "c1");
        Assert.Single(held);
        Assert.Equal("h1", held[0].Id);

        _server.On("POST /v1/api/live-streams/s1/chat", 201, """
            {"success":true,"result":{"message":{"id":"m3","streamId":"s1","userId":"u1","authorName":"Noor","authorRole":"owner","text":"Assalamu alaykum","createdAt":"2026-11-21T18:04:00Z"}}}
            """);
        var posted = await _api.PostLiveChatAsync("s1", "Assalamu alaykum", "c1");
        Assert.Equal("m3", posted.Id);
        Assert.Contains("\"text\":\"Assalamu alaykum\"", _server.Calls("POST /v1/api/live-streams/s1/chat")[0].Text);

        _server.On("POST /v1/api/live-streams/s1/chat/m2/moderate", 200, """{"success":true,"result":{"ok":true}}""");
        await _api.ModerateLiveChatAsync("s1", "m2", StudioLiveChatAction.BlockAuthor, "c1");
        Assert.Contains("\"action\":\"block_author\"", _server.Calls("POST /v1/api/live-streams/s1/chat/m2/moderate")[0].Text);

        _server.On("PATCH /v1/api/live-streams/s1/chat/settings", 200, """
            {"success":true,"result":{"settings":{"allowChat":true,"chatReplay":false,"slowModeSeconds":10,"subscribersOnly":true,"aiHold":"strict"}}}
            """);
        var updated = await _api.UpdateLiveChatSettingsAsync("s1", new StudioLiveChatSettings
        {
            AllowChat = true,
            ChatReplay = false,
            SlowModeSeconds = 10,
            SubscribersOnly = true,
            AiHold = "strict",
        }, "c1");
        var patchReq = _server.Requests.Last();
        Assert.Equal("PATCH", patchReq.Method);
        Assert.Equal(10, updated.SlowModeSeconds);
        Assert.True(updated.SubscribersOnly);
        Assert.Equal("strict", updated.AiHold);
    }

    [Fact]
    public async Task LiveChatViewModelSupportsSendSlowModeModerationHeldQueueAndSettings()
    {
        var clock = new DateTimeOffset(2026, 11, 21, 18, 10, 0, TimeSpan.Zero);
        _server.On("GET /v1/api/me/creator", 200, """{"success":true,"result":{"termsAccepted":true,"live":{"allowed":true,"unlimited":true}}}""");
        _server.On("GET /v1/api/live-streams", 200, """
            {"success":true,"result":{"data":[
              {"id":"s1","channelId":"c1","title":"Live Q&A","status":"live","kind":"live","allowChat":true,"chatReplay":true,"slowModeSeconds":0,"subscribersOnly":false,"aiHold":"basic"}
            ]}}
            """);
        _server.On("GET /v1/api/live-streams/s1/ingest", 200, """
            {"success":true,"result":{
              "ingest":{"protocol":"rtmp","url":"rtmps://p1.example.net/live","streamKey":"key_chat"},
              "state":{"streamId":"s1","status":"live","sessionStatus":"live","receiving":true,"canModerate":true,"chat":{"enabled":true,"canPost":true,"slowModeSeconds":0}}
            }}
            """);
        _server.On("GET /v1/api/live-streams/s1/state", 200, """
            {"success":true,"result":{"streamId":"s1","status":"live","sessionStatus":"live","receiving":true,"canModerate":true,"chat":{"enabled":true,"canPost":true,"slowModeSeconds":0}}}
            """);
        _server.On("GET /v1/api/live-streams/s1/chat", 200, """
            {"success":true,"result":{
              "messages":[
                {"id":"m1","streamId":"s1","userId":"u1","authorName":"Noor Channel","authorRole":"owner","text":"Welcome!","isPinned":true,"createdAt":"2026-11-21T18:10:00Z"},
                {"id":"m2","streamId":"s1","userId":"v1","authorName":"Sara","text":"Hello everyone","createdAt":"2026-11-21T18:10:10Z"},
                {"id":"m3","streamId":"s1","userId":"v1","authorName":"Sara","text":"Second from Sara","createdAt":"2026-11-21T18:10:20Z"}
              ],
              "pinned":{"id":"m1","streamId":"s1","userId":"u1","authorName":"Noor Channel","authorRole":"owner","text":"Welcome!","isPinned":true,"createdAt":"2026-11-21T18:10:00Z"}
            }}
            """);
        _server.On("GET /v1/api/live-streams/s1/chat/held", 200, """
            {"success":true,"result":{"messages":[
              {"id":"h1","streamId":"s1","userId":"v2","authorName":"Khalid","text":"Held question","createdAt":"2026-11-21T18:10:30Z"}
            ]}}
            """);

        // Start with liveChat off: zero /chat calls
        _liveChatFeatureOn = false;
        var shell = CreateShell();
        var vm = new StudioLiveViewModel(shell, _api, () => clock);
        await shell.InitializeAsync();
        await ScreensSetup.Until(() => !vm.IsLoading && vm.Ingest != null);
        Assert.False(vm.Chat.IsVisible);
        Assert.DoesNotContain(_server.Requests, r => r.Path.Contains("/chat"));

        // Enable liveChat: loads messages, pinned banner, and held review queue
        _liveChatFeatureOn = true;
        await shell.RefreshFeaturesAsync(force: true);
        await ScreensSetup.Until(() => vm.Chat.Status == StudioLiveChatLoadStatus.Ready && vm.Chat.HeldMessages.Count > 0 && !vm.Chat.IsPolling);

        Assert.True(vm.Chat.IsVisible);
        Assert.Equal(3, vm.Chat.Messages.Count);
        Assert.Equal("m1", vm.Chat.PinnedMessage?.Id);
        Assert.Single(vm.Chat.HeldMessages);

        // Author block rules: never block own/team messages, only viewer messages
        Assert.False(vm.Chat.CanBlockAuthor(vm.Chat.Messages[0])); // owner
        Assert.True(vm.Chat.CanBlockAuthor(vm.Chat.Messages[1]));  // viewer

        // 500-Rune limit enforced before network
        vm.Chat.DraftMessage = new string('أ', 501);
        Assert.Equal(-1, vm.Chat.RemainingCharacters);
        Assert.False(vm.Chat.CanSend);
        await vm.Chat.SendMessageAsync();
        Assert.Equal("studio.live.chat.error.live_chat_too_long", vm.Chat.ComposerErrorKey);

        // Send message succeeds and appends immediately
        _server.On("POST /v1/api/live-streams/s1/chat", 201, """
            {"success":true,"result":{"message":{"id":"m4","streamId":"s1","userId":"u1","authorName":"Noor Channel","authorRole":"owner","text":"Starting now","createdAt":"2026-11-21T18:11:00Z"}}}
            """);
        vm.Chat.DraftMessage = "Starting now";
        await vm.Chat.SendMessageAsync();
        Assert.Equal("", vm.Chat.DraftMessage);
        Assert.Contains(vm.Chat.Messages, m => m.Id == "m4");

        // 429 slow mode sets countdown and counts down via Tick()
        _server.On("POST /v1/api/live-streams/s1/chat", 429, """{"success":false,"code":"live_chat_slow_mode","retryAfter":6}""");
        vm.Chat.DraftMessage = "Another note";
        await vm.Chat.SendMessageAsync();
        Assert.Equal("studio.live.chat.error.live_chat_slow_mode", vm.Chat.ComposerErrorKey);
        Assert.Equal(6, vm.Chat.WaitSecondsRemaining);
        Assert.False(vm.Chat.CanSend);
        clock = clock.AddSeconds(6);
        vm.Tick();
        Assert.Equal(0, vm.Chat.WaitSecondsRemaining);

        // Remove viewer message + Undo (restore)
        _server.On("POST /v1/api/live-streams/s1/chat/m2/moderate", 200, """{"success":true,"result":{"ok":true}}""");
        var saraMsg = vm.Chat.Messages.First(m => m.Id == "m2");
        await vm.Chat.RemoveMessageAsync(saraMsg);
        Assert.DoesNotContain(vm.Chat.Messages, m => m.Id == "m2");
        Assert.Equal("m2", vm.Chat.UndoMessage?.Id);
        await vm.Chat.UndoRemoveAsync();
        Assert.Contains(vm.Chat.Messages, m => m.Id == "m2");
        Assert.Null(vm.Chat.UndoMessage);

        // Approve held message moves it into live chat
        _server.On("POST /v1/api/live-streams/s1/chat/h1/moderate", 200, """{"success":true,"result":{"ok":true}}""");
        await vm.Chat.ApproveHeldAsync(vm.Chat.HeldMessages[0]);
        Assert.Empty(vm.Chat.HeldMessages);
        Assert.Contains(vm.Chat.Messages, m => m.Id == "h1");

        // Block author requires confirmation, then drops all messages by that UserId
        _server.On("POST /v1/api/live-streams/s1/chat/m3/moderate", 200, """{"success":true,"result":{"ok":true}}""");
        vm.Chat.Confirm = (_, _) => Task.FromResult(false);
        await vm.Chat.BlockAuthorAsync(vm.Chat.Messages.First(m => m.Id == "m3"));
        Assert.Contains(vm.Chat.Messages, m => m.UserId == "v1");

        vm.Chat.Confirm = (_, _) => Task.FromResult(true);
        await vm.Chat.BlockAuthorAsync(vm.Chat.Messages.First(m => m.Id == "m3"));
        Assert.DoesNotContain(vm.Chat.Messages, m => m.UserId == "v1");
        Assert.Equal("studio.live.chat.blocked", vm.Chat.ChatNoticeKey);

        // Save chat settings (turning AllowChat off closes chat)
        _server.On("PATCH /v1/api/live-streams/s1/chat/settings", 200, """
            {"success":true,"result":{"settings":{"allowChat":false,"chatReplay":true,"slowModeSeconds":30,"subscribersOnly":false,"aiHold":"strict"}}}
            """);
        vm.Chat.EditSettings(s =>
        {
            s.AllowChat = false;
            s.SlowModeSeconds = 30;
            s.AiHold = "strict";
        });
        Assert.True(vm.Chat.SettingsDirty);
        await vm.Chat.SaveSettingsAsync();
        Assert.False(vm.Chat.SettingsDirty);
        Assert.Equal(StudioLiveChatLoadStatus.Closed, vm.Chat.Status);
        Assert.False(vm.Chat.CanPost);
    }

    [Fact]
    public async Task SlowStreamSwitchDetachesPreviousChatImmediatelyAndCancelsPendingModerationConfirms()
    {
        _liveChatFeatureOn = true;
        var clock = new DateTimeOffset(2026, 11, 21, 18, 20, 0, TimeSpan.Zero);
        _server.On("GET /v1/api/me/creator", 200, """{"success":true,"result":{"termsAccepted":true,"live":{"allowed":true,"unlimited":true}}}""");
        _server.On("GET /v1/api/live-streams", 200, """
            {"success":true,"result":{"data":[
              {"id":"s1","channelId":"c1","title":"Stream A","status":"live","kind":"live","allowChat":true},
              {"id":"s2","channelId":"c1","title":"Stream B","status":"live","kind":"live","allowChat":true}
            ]}}
            """);
        _server.On("GET /v1/api/live-streams/s1/ingest", 200, """
            {"success":true,"result":{
              "ingest":{"protocol":"rtmp","url":"rtmps://p1.example.net/live","streamKey":"key_s1"},
              "state":{"streamId":"s1","status":"live","sessionStatus":"live","receiving":true,"canModerate":true,"chat":{"enabled":true,"canPost":true}}
            }}
            """);
        _server.On("GET /v1/api/live-streams/s1/chat", 200, """
            {"success":true,"result":{
              "messages":[
                {"id":"m1","streamId":"s1","userId":"u1","authorName":"Noor Channel","authorRole":"owner","text":"S1 owner msg","isPinned":true,"createdAt":"2026-11-21T18:20:00Z"},
                {"id":"m2","streamId":"s1","userId":"v1","authorName":"Zayd","text":"S1 viewer msg","createdAt":"2026-11-21T18:20:05Z"}
              ],
              "pinned":{"id":"m1","streamId":"s1","userId":"u1","authorName":"Noor Channel","authorRole":"owner","text":"S1 owner msg","isPinned":true,"createdAt":"2026-11-21T18:20:00Z"}
            }}
            """);
        _server.On("GET /v1/api/live-streams/s1/chat/held", 200, """{"success":true,"result":{"messages":[]}}""");
        _server.On("GET /v1/api/live-streams/s2/chat", 200, """
            {"success":true,"result":{
              "messages":[{"id":"b1","streamId":"s2","userId":"v9","authorName":"Maryam","text":"S2 msg","createdAt":"2026-11-21T18:20:10Z"}],
              "pinned":null
            }}
            """);
        _server.On("GET /v1/api/live-streams/s2/chat/held", 200, """{"success":true,"result":{"messages":[]}}""");

        var slowS2Ingest = new TaskCompletionSource<StudioLiveIngestView>();
        var controllable = new ControllableLiveApi(_api)
        {
            OnGetIngest = (streamId, ct) => streamId == "s2" ? slowS2Ingest.Task : _api.GetLiveIngestAsync(streamId, "c1", ct),
        };

        var shell = CreateShell();
        var vm = new StudioLiveViewModel(shell, controllable, () => clock);
        await shell.InitializeAsync();
        await ScreensSetup.Until(() => vm.Chat.Status == StudioLiveChatLoadStatus.Ready && !vm.Chat.IsPolling);

        Assert.Equal("s1", vm.SelectedStream?.Id);
        Assert.Equal(2, vm.Chat.Messages.Count);
        var s1OwnerMsg = vm.Chat.Messages.First(m => m.Id == "m1");
        var s1ViewerMsg = vm.Chat.Messages.First(m => m.Id == "m2");

        // Open confirmation dialogs for s1's messages before switching streams
        var confirmTcs = new TaskCompletionSource<bool>();
        vm.Confirm = (_, _) => confirmTcs.Task;
        var pendingBlockTask = vm.Chat.BlockAuthorAsync(s1ViewerMsg);
        var pendingOwnRemoveTask = vm.Chat.RemoveMessageAsync(s1OwnerMsg);

        // Select s2 while s2's ingest fetch stays pending: s1's chat must detach synchronously!
        var switchTask = vm.SelectStreamAsync(vm.Streams[1]);
        Assert.Equal("s2", vm.SelectedStream?.Id);
        Assert.True(vm.IsLoadingIngest);
        Assert.Null(vm.Chat.PinnedMessage);
        Assert.DoesNotContain(vm.Chat.Messages, m => m.StreamId == "s1");

        // Attempting direct moderation of a stale s1 message while s2's ingest is still loading is rejected
        await vm.Chat.RemoveMessageAsync(s1ViewerMsg);
        Assert.DoesNotContain(_server.Requests, r => r.Path.Contains("/moderate"));

        // Resolving s1's open confirmation dialogs after switching to s2 also makes zero moderation calls
        confirmTcs.SetResult(true);
        await Task.WhenAll(pendingBlockTask, pendingOwnRemoveTask);
        Assert.DoesNotContain(_server.Requests, r => r.Path.Contains("/moderate"));

        // Complete s2's ingest load; s2's chat and ingest are both active and intact
        slowS2Ingest.SetResult(new StudioLiveIngestView(
            new StudioLiveIngest { Protocol = StudioLiveProtocol.Rtmp, Url = "rtmps://p2.example.net/live", StreamKey = "key_s2" },
            new StudioLiveState { StreamId = "s2", Status = StudioLiveStatus.Live, SessionStatus = "live", Receiving = true, CanModerate = true, Chat = new StudioLiveChatState { Enabled = true, CanPost = true } }));
        await switchTask;

        Assert.Equal("key_s2", vm.Ingest?.StreamKey);
        Assert.Single(vm.Chat.Messages);
        Assert.Equal("b1", vm.Chat.Messages[0].Id);
    }

    [Fact]
    public async Task ChatPollingDropsScrolledOffRowsUnlessLoadedAndReconcilesOrDiscardsOlderHistory()
    {
        _liveChatFeatureOn = true;
        var clock = new DateTimeOffset(2026, 11, 21, 18, 30, 0, TimeSpan.Zero);
        _server.On("GET /v1/api/me/creator", 200, """{"success":true,"result":{"termsAccepted":true,"live":{"allowed":true,"unlimited":true}}}""");
        _server.On("GET /v1/api/live-streams", 200, """
            {"success":true,"result":{"data":[{"id":"s1","channelId":"c1","title":"Busy Chat","status":"live","kind":"live","allowChat":true}]}}
            """);
        _server.On("GET /v1/api/live-streams/s1/ingest", 200, """
            {"success":true,"result":{
              "ingest":{"protocol":"rtmp","url":"rtmps://p1.example.net/live","streamKey":"k1"},
              "state":{"streamId":"s1","status":"live","sessionStatus":"live","receiving":true,"canModerate":true,"chat":{"enabled":true,"canPost":true}}
            }}
            """);
        _server.On("GET /v1/api/live-streams/s1/chat/held", 200, """{"success":true,"result":{"messages":[]}}""");

        static string BuildMessagesJson(IEnumerable<int> indices, bool hasMore, bool resync = false)
        {
            var items = indices.Select(i =>
            {
                var id = $"m{i:D3}";
                var uid = (i == 5 || i == 6) ? "v_blocked" : "v_ok";
                var ts = new DateTimeOffset(2026, 11, 21, 18, 30, 0, TimeSpan.Zero).AddSeconds(i).ToString("O");
                return $"{{\"id\":\"{id}\",\"streamId\":\"s1\",\"userId\":\"{uid}\",\"authorName\":\"User {i}\",\"text\":\"Msg {i}\",\"createdAt\":\"{ts}\"}}";
            });
            return $"{{\"success\":true,\"result\":{{\"messages\":[{string.Join(",", items)}],\"pinned\":null,\"hasMore\":{(hasMore ? "true" : "false")},\"resync\":{(resync ? "true" : "false")}}}}}";
        }

        // Initial poll: m001..m050
        _server.Routes["GET /v1/api/live-streams/s1/chat"] = _ => FakeHttpServer.Answer.Json(200, BuildMessagesJson(Enumerable.Range(1, 50), hasMore: false));

        var shell = CreateShell();
        var vm = new StudioLiveViewModel(shell, _api, () => clock);
        await shell.InitializeAsync();
        await ScreensSetup.Until(() => vm.Chat.Status == StudioLiveChatLoadStatus.Ready && !vm.Chat.IsPolling);
        Assert.Equal(50, vm.Chat.Messages.Count);
        Assert.Equal("m001", vm.Chat.Messages[0].Id);

        // Next poll shifts latest window to m011..m060; since LoadOlderAsync was NOT used, m001..m010 must NOT stay cached unverified
        _server.Routes["GET /v1/api/live-streams/s1/chat"] = req =>
            req.Query.Contains("before=m011", StringComparison.Ordinal)
                ? FakeHttpServer.Answer.Json(200, BuildMessagesJson(Enumerable.Range(1, 10), hasMore: false))
                : FakeHttpServer.Answer.Json(200, BuildMessagesJson(Enumerable.Range(11, 50), hasMore: true));

        await vm.Chat.RefreshChatAsync();
        Assert.Equal(50, vm.Chat.Messages.Count);
        Assert.Equal("m011", vm.Chat.Messages[0].Id);
        Assert.True(vm.Chat.HasMore);

        // Explicitly load older history: m001..m010 prepended (60 total)
        await vm.Chat.LoadOlderAsync();
        Assert.Equal(60, vm.Chat.Messages.Count);
        Assert.Equal("m001", vm.Chat.Messages[0].Id);
        Assert.False(vm.Chat.HasMore);

        // Another moderator removes m003 and blocks v_blocked (m005, m006); next poll reconciles older page and drops them!
        _server.Routes["GET /v1/api/live-streams/s1/chat"] = req =>
            req.Query.Contains("before=m011", StringComparison.Ordinal)
                ? FakeHttpServer.Answer.Json(200, BuildMessagesJson(new[] { 1, 2, 4, 7, 8, 9, 10 }, hasMore: false))
                : FakeHttpServer.Answer.Json(200, BuildMessagesJson(Enumerable.Range(11, 50), hasMore: true));

        await vm.Chat.RefreshChatAsync();
        Assert.Equal(57, vm.Chat.Messages.Count);
        Assert.DoesNotContain(vm.Chat.Messages, m => m.Id is "m003" or "m005" or "m006");

        // If older page cannot be verified (e.g., anchor removed -> resync: true), unverified older history is discarded
        _server.Routes["GET /v1/api/live-streams/s1/chat"] = req =>
            req.Query.Contains("before=m011", StringComparison.Ordinal)
                ? FakeHttpServer.Answer.Json(200, BuildMessagesJson(Array.Empty<int>(), hasMore: false, resync: true))
                : FakeHttpServer.Answer.Json(200, BuildMessagesJson(Enumerable.Range(11, 50), hasMore: true));

        await vm.Chat.RefreshChatAsync();
        Assert.Equal(50, vm.Chat.Messages.Count);
        Assert.Equal("m011", vm.Chat.Messages[0].Id);
        Assert.True(vm.Chat.HasMore);
    }

    [Fact]
    public async Task HeldChatPollingAndDuplicateSubmissionHonorServer429RetryAfterShapes()
    {
        _liveChatFeatureOn = true;
        var clock = new DateTimeOffset(2026, 11, 21, 18, 45, 0, TimeSpan.Zero);
        _server.On("GET /v1/api/me/creator", 200, """{"success":true,"result":{"termsAccepted":true,"live":{"allowed":true,"unlimited":true}}}""");
        _server.On("GET /v1/api/live-streams", 200, """
            {"success":true,"result":{"data":[{"id":"s1","channelId":"c1","title":"Live 429","status":"live","kind":"live","allowChat":true}]}}
            """);
        _server.On("GET /v1/api/live-streams/s1/ingest", 200, """
            {"success":true,"result":{
              "ingest":{"protocol":"rtmp","url":"rtmps://p1.example.net/live","streamKey":"k1"},
              "state":{"streamId":"s1","status":"live","sessionStatus":"live","receiving":true,"canModerate":true,"chat":{"enabled":true,"canPost":true}}
            }}
            """);
        _server.On("GET /v1/api/live-streams/s1/chat", 200, """{"success":true,"result":{"messages":[],"pinned":null}}""");

        // Header-only 429 (no retryAfter field in JSON body) is parsed from Retry-After header and enforced across Tick, RefreshHeldAsync, ReloadAsync, and failed moderation
        var heldCalls = 0;
        _server.Routes["GET /v1/api/live-streams/s1/chat/held"] = _ =>
        {
            heldCalls++;
            if (heldCalls == 1)
            {
                return FakeHttpServer.Answer.Json(
                    429,
                    """{"success":false,"code":"rate_limited","error":"Too many requests."}""",
                    new Dictionary<string, string> { ["Retry-After"] = "90" });
            }

            return FakeHttpServer.Answer.Json(
                200,
                """{"success":true,"result":{"messages":[{"id":"h1","streamId":"s1","userId":"v2","authorName":"Omar","text":"Held after backoff","createdAt":"2026-11-21T18:46:31Z"}]}}""");
        };

        var shell = CreateShell();
        var vm = new StudioLiveViewModel(shell, _api, () => clock);
        await shell.InitializeAsync();
        // The first held read's 429 is answered and its 90 s deadline set before the clock moves: the deadline counts
        // from the moment the answer lands, so a late answer after the clock moved would push it past +91 s.
        await ScreensSetup.Until(() => vm.Chat.Status == StudioLiveChatLoadStatus.Ready && heldCalls == 1 && !vm.Chat.IsPolling);
        Assert.Equal(1, heldCalls);

        // Before the 90s Retry-After deadline (+15s and +45s): explicit RefreshHeldAsync, manual ReloadAsync, and Tick all honor the shared guard!
        clock = clock.AddSeconds(15);
        await vm.Chat.RefreshHeldAsync();
        await vm.Chat.ReloadAsync();
        Assert.Equal(1, heldCalls);

        clock = clock.AddSeconds(30); // +45s total (past normal 30s HeldPollInterval, still before 90s Retry-After)
        vm.Chat.Tick();
        await vm.Chat.RefreshHeldAsync();
        await Task.Delay(20);
        Assert.Equal(1, heldCalls);

        // At +91s (after 90s header-only Retry-After): explicit refresh succeeds and loads the held message
        clock = clock.AddSeconds(46);
        await vm.Chat.RefreshHeldAsync();
        Assert.Equal(2, heldCalls);
        Assert.Single(vm.Chat.HeldMessages);

        // If a subsequent poll hits another header-only 429, even a failed held moderation refresh honors the deadline
        _server.Routes["GET /v1/api/live-streams/s1/chat/held"] = _ =>
        {
            heldCalls++;
            return FakeHttpServer.Answer.Json(429, "{}", new Dictionary<string, string> { ["Retry-After"] = "60" });
        };
        clock = clock.AddSeconds(31);
        await vm.Chat.RefreshHeldAsync();
        Assert.Equal(3, heldCalls);

        _server.On("POST /v1/api/live-streams/s1/chat/h1/moderate", 500, """{"success":false,"error":"server_error"}""");
        clock = clock.AddSeconds(10);
        await vm.Chat.ApproveHeldAsync(vm.Chat.HeldMessages[0]);
        await Task.Delay(20);
        Assert.Equal(3, heldCalls); // Moderation failure fallback honored the 60s held deadline!

        // Exact LiveChatPost 429 duplicate shape from apps/api-videos/src/endpoints/live/liveChat.ts (Retry-After: 30)
        _server.Routes["POST /v1/api/live-streams/s1/chat"] = _ => FakeHttpServer.Answer.Json(
            429,
            """{"success":false,"code":"live_chat_duplicate","error":"You just sent this message.","retryAfter":30}""",
            new Dictionary<string, string> { ["Retry-After"] = "30" });

        vm.Chat.DraftMessage = "Assalamu alaykum";
        await vm.Chat.SendMessageAsync();
        Assert.Equal("studio.live.chat.error.live_chat_duplicate", vm.Chat.ComposerErrorKey);
        Assert.Equal(30, vm.Chat.WaitSecondsRemaining);
        Assert.False(vm.Chat.CanSend);

        clock = clock.AddSeconds(10);
        vm.Chat.Tick();
        Assert.Equal(20, vm.Chat.WaitSecondsRemaining);
        Assert.False(vm.Chat.CanSend);

        clock = clock.AddSeconds(20);
        vm.Chat.Tick();
        Assert.Equal(0, vm.Chat.WaitSecondsRemaining);
    }

    [Fact]
    public async Task InFlightChatReadCannotReopenDisabledChatAndTerminal404ClearsMessagesAndPin()
    {
        _liveChatFeatureOn = true;
        var clock = new DateTimeOffset(2026, 11, 21, 19, 0, 0, TimeSpan.Zero);
        _server.On("GET /v1/api/me/creator", 200, """{"success":true,"result":{"termsAccepted":true,"live":{"allowed":true,"unlimited":true}}}""");
        _server.On("GET /v1/api/live-streams", 200, """
            {"success":true,"result":{"data":[{"id":"s1","channelId":"c1","title":"Live Close Race","status":"live","kind":"live","allowChat":true,"chatReplay":true}]}}
            """);
        _server.On("GET /v1/api/live-streams/s1/ingest", 200, """
            {"success":true,"result":{
              "ingest":{"protocol":"rtmp","url":"rtmps://p1.example.net/live","streamKey":"k1"},
              "state":{"streamId":"s1","status":"live","sessionStatus":"live","receiving":true,"canModerate":true,"chat":{"enabled":true,"canPost":true}}
            }}
            """);
        _server.On("GET /v1/api/live-streams/s1/state", 200, """
            {"success":true,"result":{"streamId":"s1","status":"live","sessionStatus":"live","receiving":true,"canModerate":true,"chat":{"enabled":true,"canPost":true}}}
            """);
        _server.On("GET /v1/api/live-streams/s1/chat/held", 200, """{"success":true,"result":{"messages":[]}}""");
        _server.On("GET /v1/api/live-streams/s1/chat", 200, """
            {"success":true,"result":{
              "messages":[{"id":"m1","streamId":"s1","userId":"v1","authorName":"Amina","text":"Initial","isPinned":true,"createdAt":"2026-11-21T19:00:00Z"}],
              "pinned":{"id":"m1","streamId":"s1","userId":"v1","authorName":"Amina","text":"Initial","isPinned":true,"createdAt":"2026-11-21T19:00:00Z"}
            }}
            """);

        var controllable = new ControllableLiveApi(_api);
        var shell = CreateShell();
        var vm = new StudioLiveViewModel(shell, controllable, () => clock);
        await shell.InitializeAsync();
        await ScreensSetup.Until(() => vm.Chat.Status == StudioLiveChatLoadStatus.Ready && !vm.Chat.IsPolling);

        Assert.Single(vm.Chat.Messages);
        Assert.Equal("m1", vm.Chat.PinnedMessage?.Id);

        // Start a slow chat poll BEFORE disabling chat (with ChatReplay still enabled)
        var slowChatTcs = new TaskCompletionSource<StudioLiveChatPage>();
        CancellationToken capturedChatCt = default;
        var extraChatPolls = 0;
        controllable.OnGetChat = (_, ct) =>
        {
            extraChatPolls++;
            capturedChatCt = ct;
            return slowChatTcs.Task;
        };

        var inFlightPoll = vm.Chat.RefreshChatAsync();
        Assert.Equal(1, extraChatPolls);
        Assert.False(capturedChatCt.IsCancellationRequested);

        _server.On("PATCH /v1/api/live-streams/s1/chat/settings", 200, """
            {"success":true,"result":{"settings":{"allowChat":false,"chatReplay":true,"slowModeSeconds":0,"subscribersOnly":false,"aiHold":"basic"}}}
            """);
        vm.Chat.EditSettings(s =>
        {
            s.AllowChat = false;
            s.ChatReplay = true;
        });
        await vm.Chat.SaveSettingsAsync();

        Assert.True(capturedChatCt.IsCancellationRequested);
        Assert.Equal(StudioLiveChatLoadStatus.Closed, vm.Chat.Status);
        Assert.Empty(vm.Chat.Messages);
        Assert.Null(vm.Chat.PinnedMessage);

        // Resolving the stale pre-disable chat read must NOT reopen chat, repopulate messages, or schedule another poll!
        var staleMsg = new StudioLiveChatMessage { Id = "m-stale", StreamId = "s1", UserId = "v1", AuthorName = "Amina", Text = "Stale", IsPinned = true };
        slowChatTcs.SetResult(new StudioLiveChatPage(new[] { staleMsg }, staleMsg, resync: false, hasMore: false, pollAfterMs: 2000));
        await inFlightPoll;

        Assert.Equal(StudioLiveChatLoadStatus.Closed, vm.Chat.Status);
        Assert.Empty(vm.Chat.Messages);
        Assert.Null(vm.Chat.PinnedMessage);

        clock = clock.AddSeconds(30);
        vm.Chat.Tick();
        await Task.Delay(20);
        Assert.Equal(1, extraChatPolls); // Zero new polls scheduled while closed!

        // Re-enable chat -> loads messages and pin -> terminal 404 clears retained Messages and PinnedMessage and stops polling
        controllable.OnGetChat = null;
        _server.On("PATCH /v1/api/live-streams/s1/chat/settings", 200, """
            {"success":true,"result":{"settings":{"allowChat":true,"chatReplay":true,"slowModeSeconds":0,"subscribersOnly":false,"aiHold":"basic"}}}
            """);
        vm.Chat.EditSettings(s => s.AllowChat = true);
        await vm.Chat.SaveSettingsAsync();
        Assert.Equal(StudioLiveChatLoadStatus.Ready, vm.Chat.Status);
        Assert.Single(vm.Chat.Messages);
        Assert.NotNull(vm.Chat.PinnedMessage);

        _server.On("GET /v1/api/live-streams/s1/chat", 404, """{"success":false,"error":"not_found"}""");
        await vm.Chat.RefreshChatAsync();
        Assert.Equal(StudioLiveChatLoadStatus.Closed, vm.Chat.Status);
        Assert.Empty(vm.Chat.Messages);
        Assert.Null(vm.Chat.PinnedMessage);
    }

    [Fact]
    public async Task LoadOlderAndHistoryReconciliationCancelOnCloseAndClearOnTerminal404()
    {
        _liveChatFeatureOn = true;
        var clock = new DateTimeOffset(2026, 11, 21, 19, 15, 0, TimeSpan.Zero);
        _server.On("GET /v1/api/me/creator", 200, """{"success":true,"result":{"termsAccepted":true,"live":{"allowed":true,"unlimited":true}}}""");
        _server.On("GET /v1/api/live-streams", 200, """
            {"success":true,"result":{"data":[{"id":"s1","channelId":"c1","title":"History 404","status":"live","kind":"live","allowChat":true,"chatReplay":true}]}}
            """);
        _server.On("GET /v1/api/live-streams/s1/ingest", 200, """
            {"success":true,"result":{
              "ingest":{"protocol":"rtmp","url":"rtmps://p1.example.net/live","streamKey":"k1"},
              "state":{"streamId":"s1","status":"live","sessionStatus":"live","receiving":true,"canModerate":true,"chat":{"enabled":true,"canPost":true}}
            }}
            """);
        _server.On("GET /v1/api/live-streams/s1/chat/held", 200, """{"success":true,"result":{"messages":[]}}""");

        static string BuildWindowJson(int start, int count, bool hasMore)
        {
            var items = Enumerable.Range(start, count).Select(i =>
            {
                var id = $"m{i:D3}";
                var ts = new DateTimeOffset(2026, 11, 21, 19, 15, 0, TimeSpan.Zero).AddSeconds(i).ToString("O");
                return $"{{\"id\":\"{id}\",\"streamId\":\"s1\",\"userId\":\"v1\",\"authorName\":\"Amina\",\"text\":\"Msg {i}\",\"isPinned\":{(i == start ? "true" : "false")},\"createdAt\":\"{ts}\"}}";
            });
            var pinTs = new DateTimeOffset(2026, 11, 21, 19, 15, 0, TimeSpan.Zero).AddSeconds(start).ToString("O");
            var pin = $"{{\"id\":\"m{start:D3}\",\"streamId\":\"s1\",\"userId\":\"v1\",\"authorName\":\"Amina\",\"text\":\"Msg {start}\",\"isPinned\":true,\"createdAt\":\"{pinTs}\"}}";
            return $"{{\"success\":true,\"result\":{{\"messages\":[{string.Join(",", items)}],\"pinned\":{pin},\"hasMore\":{(hasMore ? "true" : "false")},\"resync\":false}}}}";
        }

        _server.Routes["GET /v1/api/live-streams/s1/chat"] = req =>
            req.Query.Contains("before=", StringComparison.Ordinal)
                ? FakeHttpServer.Answer.Json(200, BuildWindowJson(1, 10, hasMore: false))
                : FakeHttpServer.Answer.Json(200, BuildWindowJson(11, 50, hasMore: true));

        var controllable = new ControllableLiveApi(_api);
        var shell = CreateShell();
        var vm = new StudioLiveViewModel(shell, controllable, () => clock);
        await shell.InitializeAsync();
        await ScreensSetup.Until(() => vm.Chat.Status == StudioLiveChatLoadStatus.Ready && !vm.Chat.IsPolling);

        Assert.Equal(50, vm.Chat.Messages.Count);
        Assert.NotNull(vm.Chat.PinnedMessage);
        Assert.True(vm.Chat.HasMore);

        // 1. Disabling chat while LoadOlderAsync is pending cancels LoadOlderAsync's token and resets IsLoadingOlder
        var slowOlderTcs = new TaskCompletionSource<StudioLiveChatPage>();
        CancellationToken capturedOlderCt = default;
        controllable.OnGetChatWithBefore = (streamId, before, ct) =>
        {
            if (before != null)
            {
                capturedOlderCt = ct;
                return slowOlderTcs.Task;
            }

            return _api.GetLiveChatAsync(streamId, before: before, channelId: "c1", cancellationToken: ct);
        };

        var olderTask = vm.Chat.LoadOlderAsync();
        Assert.True(vm.Chat.IsLoadingOlder);
        Assert.False(capturedOlderCt.IsCancellationRequested);

        _server.On("PATCH /v1/api/live-streams/s1/chat/settings", 200, """
            {"success":true,"result":{"settings":{"allowChat":false,"chatReplay":true,"slowModeSeconds":0,"subscribersOnly":false,"aiHold":"basic"}}}
            """);
        vm.Chat.EditSettings(s => s.AllowChat = false);
        await vm.Chat.SaveSettingsAsync();

        Assert.True(capturedOlderCt.IsCancellationRequested);
        Assert.False(vm.Chat.IsLoadingOlder);
        Assert.Equal(StudioLiveChatLoadStatus.Closed, vm.Chat.Status);
        Assert.Empty(vm.Chat.Messages);
        Assert.Null(vm.Chat.PinnedMessage);

        var staleOlderMsg = new StudioLiveChatMessage { Id = "m001", StreamId = "s1", UserId = "v1", AuthorName = "Amina", Text = "Old" };
        slowOlderTcs.SetResult(new StudioLiveChatPage(new[] { staleOlderMsg }, staleOlderMsg, resync: false, hasMore: false, pollAfterMs: null));
        await olderTask;
        Assert.Empty(vm.Chat.Messages);
        Assert.Null(vm.Chat.PinnedMessage);

        // 2. LoadOlderAsync returning 404 while chat is open closes chat and clears Messages and PinnedMessage
        controllable.OnGetChatWithBefore = null;
        _server.On("PATCH /v1/api/live-streams/s1/chat/settings", 200, """
            {"success":true,"result":{"settings":{"allowChat":true,"chatReplay":true,"slowModeSeconds":0,"subscribersOnly":false,"aiHold":"basic"}}}
            """);
        vm.Chat.EditSettings(s => s.AllowChat = true);
        await vm.Chat.SaveSettingsAsync();
        Assert.Equal(StudioLiveChatLoadStatus.Ready, vm.Chat.Status);
        Assert.Equal(50, vm.Chat.Messages.Count);
        Assert.NotNull(vm.Chat.PinnedMessage);

        _server.Routes["GET /v1/api/live-streams/s1/chat"] = req =>
            req.Query.Contains("before=", StringComparison.Ordinal)
                ? FakeHttpServer.Answer.Json(404, """{"success":false,"error":"not_found"}""")
                : FakeHttpServer.Answer.Json(200, BuildWindowJson(11, 50, hasMore: true));

        await vm.Chat.LoadOlderAsync();
        Assert.Equal(StudioLiveChatLoadStatus.Closed, vm.Chat.Status);
        Assert.Empty(vm.Chat.Messages);
        Assert.Null(vm.Chat.PinnedMessage);

        // 3. ReconcileOlderPagesAsync: cancels on CloseChat AND clears Messages/PinnedMessage on 404 without applying outer poll's snapshot
        _server.Routes["GET /v1/api/live-streams/s1/chat"] = req =>
            req.Query.Contains("before=", StringComparison.Ordinal)
                ? FakeHttpServer.Answer.Json(200, BuildWindowJson(1, 10, hasMore: false))
                : FakeHttpServer.Answer.Json(200, BuildWindowJson(11, 50, hasMore: true));

        vm.Chat.EditSettings(s => s.AllowChat = false);
        _server.On("PATCH /v1/api/live-streams/s1/chat/settings", 200, """
            {"success":true,"result":{"settings":{"allowChat":false,"chatReplay":true,"slowModeSeconds":0,"subscribersOnly":false,"aiHold":"basic"}}}
            """);
        await vm.Chat.SaveSettingsAsync();
        _server.On("PATCH /v1/api/live-streams/s1/chat/settings", 200, """
            {"success":true,"result":{"settings":{"allowChat":true,"chatReplay":true,"slowModeSeconds":0,"subscribersOnly":false,"aiHold":"basic"}}}
            """);
        vm.Chat.EditSettings(s => s.AllowChat = true);
        await vm.Chat.SaveSettingsAsync();
        await vm.Chat.LoadOlderAsync();
        Assert.Equal(60, vm.Chat.Messages.Count);
        Assert.NotNull(vm.Chat.PinnedMessage);

        // If older history reconciliation returns 404 after the top-level poll returned 200, outer snapshot is NOT applied and chat closes cleanly
        _server.Routes["GET /v1/api/live-streams/s1/chat"] = req =>
            req.Query.Contains("before=", StringComparison.Ordinal)
                ? FakeHttpServer.Answer.Json(404, """{"success":false,"error":"not_found"}""")
                : FakeHttpServer.Answer.Json(200, BuildWindowJson(12, 50, hasMore: true));

        await vm.Chat.RefreshChatAsync();
        Assert.Equal(StudioLiveChatLoadStatus.Closed, vm.Chat.Status);
        Assert.Empty(vm.Chat.Messages);
        Assert.Null(vm.Chat.PinnedMessage);

        // Re-enable, load older history, then cancel during ReconcileOlderPagesAsync
        _server.Routes["GET /v1/api/live-streams/s1/chat"] = req =>
            req.Query.Contains("before=", StringComparison.Ordinal)
                ? FakeHttpServer.Answer.Json(200, BuildWindowJson(1, 10, hasMore: false))
                : FakeHttpServer.Answer.Json(200, BuildWindowJson(11, 50, hasMore: true));
        vm.Chat.EditSettings(s => s.AllowChat = false);
        _server.On("PATCH /v1/api/live-streams/s1/chat/settings", 200, """
            {"success":true,"result":{"settings":{"allowChat":false,"chatReplay":true,"slowModeSeconds":0,"subscribersOnly":false,"aiHold":"basic"}}}
            """);
        await vm.Chat.SaveSettingsAsync();
        _server.On("PATCH /v1/api/live-streams/s1/chat/settings", 200, """
            {"success":true,"result":{"settings":{"allowChat":true,"chatReplay":true,"slowModeSeconds":0,"subscribersOnly":false,"aiHold":"basic"}}}
            """);
        vm.Chat.EditSettings(s => s.AllowChat = true);
        await vm.Chat.SaveSettingsAsync();
        await vm.Chat.LoadOlderAsync();
        Assert.Equal(60, vm.Chat.Messages.Count);

        var slowReconcileTcs = new TaskCompletionSource<StudioLiveChatPage>();
        CancellationToken capturedReconcileCt = default;
        controllable.OnGetChatWithBefore = (streamId, before, ct) =>
        {
            if (before != null)
            {
                capturedReconcileCt = ct;
                return slowReconcileTcs.Task;
            }

            return _api.GetLiveChatAsync(streamId, before: null, channelId: "c1", cancellationToken: ct);
        };

        var reconcilePollTask = vm.Chat.RefreshChatAsync();
        await ScreensSetup.Until(() => capturedReconcileCt != default);
        Assert.False(capturedReconcileCt.IsCancellationRequested);

        _server.On("PATCH /v1/api/live-streams/s1/chat/settings", 200, """
            {"success":true,"result":{"settings":{"allowChat":false,"chatReplay":true,"slowModeSeconds":0,"subscribersOnly":false,"aiHold":"basic"}}}
            """);
        vm.Chat.EditSettings(s => s.AllowChat = false);
        await vm.Chat.SaveSettingsAsync();

        Assert.True(capturedReconcileCt.IsCancellationRequested);
        slowReconcileTcs.SetCanceled(capturedReconcileCt);
        await reconcilePollTask;
        Assert.Equal(StudioLiveChatLoadStatus.Closed, vm.Chat.Status);
        Assert.Empty(vm.Chat.Messages);
        Assert.Null(vm.Chat.PinnedMessage);
    }

    [Fact]
    public async Task LateSendPinAndModerationResponsesCannotRepopulateClosedOrReopenedChat()
    {
        _liveChatFeatureOn = true;
        var clock = new DateTimeOffset(2026, 11, 21, 19, 30, 0, TimeSpan.Zero);
        _server.On("GET /v1/api/me/creator", 200, """{"success":true,"result":{"termsAccepted":true,"live":{"allowed":true,"unlimited":true}}}""");
        _server.On("GET /v1/api/live-streams", 200, """
            {"success":true,"result":{"data":[{"id":"s1","channelId":"c1","title":"Write Close Race","status":"live","kind":"live","allowChat":true,"chatReplay":true}]}}
            """);
        _server.On("GET /v1/api/live-streams/s1/ingest", 200, """
            {"success":true,"result":{
              "ingest":{"protocol":"rtmp","url":"rtmps://p1.example.net/live","streamKey":"k1"},
              "state":{"streamId":"s1","status":"live","sessionStatus":"live","receiving":true,"canModerate":true,"chat":{"enabled":true,"canPost":true}}
            }}
            """);
        _server.On("GET /v1/api/live-streams/s1/chat", 200, """
            {"success":true,"result":{
              "messages":[
                {"id":"m1","streamId":"s1","userId":"v1","authorName":"Amina","text":"First","createdAt":"2026-11-21T19:30:00Z"},
                {"id":"m2","streamId":"s1","userId":"v2","authorName":"Bilal","text":"Second","createdAt":"2026-11-21T19:30:05Z"}
              ],
              "pinned":null
            }}
            """);
        _server.On("GET /v1/api/live-streams/s1/chat/held", 200, """
            {"success":true,"result":{"messages":[{"id":"h1","streamId":"s1","userId":"v3","authorName":"Tariq","text":"Held msg","createdAt":"2026-11-21T19:30:06Z"}]}}
            """);
        _server.On("POST /v1/api/live-streams/s1/chat/m2/moderate", 200, """{"success":true,"result":{"ok":true}}""");

        var controllable = new ControllableLiveApi(_api);
        var shell = CreateShell();
        var vm = new StudioLiveViewModel(shell, controllable, () => clock);
        await shell.InitializeAsync();
        await ScreensSetup.Until(() => vm.Chat.Status == StudioLiveChatLoadStatus.Ready && vm.Chat.HeldMessages.Count > 0 && !vm.Chat.IsPolling);

        // Remove m2 first so UndoMessage is populated for testing UndoRemoveAsync race too
        var m1 = vm.Chat.Messages.First(m => m.Id == "m1");
        var m2 = vm.Chat.Messages.First(m => m.Id == "m2");
        var h1 = vm.Chat.HeldMessages[0];
        await vm.Chat.RemoveMessageAsync(m2);
        Assert.Equal("m2", vm.Chat.UndoMessage?.Id);

        // Suspend SendMessageAsync, PinOrUnpinAsync(m1), UndoRemoveAsync(), and ApproveHeldAsync(h1) in flight
        var postTcs = new TaskCompletionSource<StudioLiveChatMessage>();
        var pinTcs = new TaskCompletionSource();
        var restoreTcs = new TaskCompletionSource();
        var heldApproveTcs = new TaskCompletionSource();
        controllable.OnPostChat = (_, _) => postTcs.Task;
        controllable.OnModerateChat = (_, messageId, action) => (messageId, action) switch
        {
            ("m1", StudioLiveChatAction.Pin) => pinTcs.Task,
            ("m2", StudioLiveChatAction.Restore) => restoreTcs.Task,
            ("h1", StudioLiveChatAction.Restore) => heldApproveTcs.Task,
            _ => Task.CompletedTask,
        };

        vm.Chat.DraftMessage = "Late outbound message";
        var sendTask = vm.Chat.SendMessageAsync();
        var pinTask = vm.Chat.PinOrUnpinAsync(m1);
        var undoTask = vm.Chat.UndoRemoveAsync();
        var approveHeldTask = vm.Chat.ApproveHeldAsync(h1);
        Assert.True(vm.Chat.IsSending);

        // Close chat while all four write requests are in flight (bumps _chatSessionGeneration)
        _server.On("PATCH /v1/api/live-streams/s1/chat/settings", 200, """
            {"success":true,"result":{"settings":{"allowChat":false,"chatReplay":true,"slowModeSeconds":0,"subscribersOnly":false,"aiHold":"basic"}}}
            """);
        vm.Chat.EditSettings(s => s.AllowChat = false);
        await vm.Chat.SaveSettingsAsync();

        Assert.Equal(StudioLiveChatLoadStatus.Closed, vm.Chat.Status);
        Assert.False(vm.Chat.IsSending);
        Assert.Empty(vm.Chat.Messages);
        Assert.Null(vm.Chat.PinnedMessage);

        // Complete the send and pin responses while chat is Closed: neither may repopulate Messages or PinnedMessage!
        postTcs.SetResult(new StudioLiveChatMessage
        {
            Id = "m-late-post",
            StreamId = "s1",
            UserId = "u1",
            AuthorName = "Noor Channel",
            Text = "Late outbound message",
            CreatedAt = clock.AddSeconds(10),
        });
        pinTcs.SetResult();
        await Task.WhenAll(sendTask, pinTask);

        Assert.Equal(StudioLiveChatLoadStatus.Closed, vm.Chat.Status);
        Assert.Empty(vm.Chat.Messages);
        Assert.Null(vm.Chat.PinnedMessage);

        // Even if chat is subsequently re-opened (fresh session), stale pre-close restore/approve responses still match the old session generation and are ignored
        _server.On("GET /v1/api/live-streams/s1/chat", 200, """{"success":true,"result":{"messages":[],"pinned":null}}""");
        _server.On("GET /v1/api/live-streams/s1/chat/held", 200, """{"success":true,"result":{"messages":[]}}""");
        _server.On("PATCH /v1/api/live-streams/s1/chat/settings", 200, """
            {"success":true,"result":{"settings":{"allowChat":true,"chatReplay":true,"slowModeSeconds":0,"subscribersOnly":false,"aiHold":"basic"}}}
            """);
        vm.Chat.EditSettings(s => s.AllowChat = true);
        await vm.Chat.SaveSettingsAsync();
        Assert.Equal(StudioLiveChatLoadStatus.Ready, vm.Chat.Status);
        Assert.Empty(vm.Chat.Messages);

        restoreTcs.SetResult();
        heldApproveTcs.SetResult();
        await Task.WhenAll(undoTask, approveHeldTask);
        Assert.Empty(vm.Chat.Messages);
        Assert.Null(vm.Chat.PinnedMessage);
    }

    private sealed class ControllableLiveApi(IStudioLiveApi inner) : IStudioLiveApi
    {
        public Func<Task<StudioLiveQuota?>>? OnLiveQuota { get; set; }
        public Func<Task<StudioLiveStream>>? OnCreate { get; set; }
        public Func<string, CancellationToken, Task<StudioLiveIngestView>>? OnGetIngest { get; set; }
        public Func<string, CancellationToken, Task<StudioLiveState>>? OnGetState { get; set; }
        public Func<string, CancellationToken, Task<StudioLiveChatPage>>? OnGetChat { get; set; }
        public Func<string, string?, CancellationToken, Task<StudioLiveChatPage>>? OnGetChatWithBefore { get; set; }
        public Func<string, string, Task<StudioLiveChatMessage>>? OnPostChat { get; set; }
        public Func<string, string, StudioLiveChatAction, Task>? OnModerateChat { get; set; }

        public Task<StudioLiveQuota?> LiveQuotaAsync(CancellationToken ct = default) =>
            OnLiveQuota != null ? OnLiveQuota() : inner.LiveQuotaAsync(ct);
        public Task<StudioLivePage> ListLiveStreamsAsync(string channelId, string? cursor = null, int limit = 30, CancellationToken ct = default) => inner.ListLiveStreamsAsync(channelId, cursor, limit, ct);
        public Task<StudioLiveStream> GetLiveStreamAsync(string streamId, string? channelId = null, CancellationToken ct = default) => inner.GetLiveStreamAsync(streamId, channelId, ct);
        public Task<StudioLiveStream> CreateLiveStreamAsync(StudioLiveCreateRequest request, string? channelId = null, CancellationToken ct = default) =>
            OnCreate != null ? OnCreate() : inner.CreateLiveStreamAsync(request, channelId, ct);
        public Task DeleteLiveStreamAsync(string streamId, string? channelId = null, CancellationToken ct = default) => inner.DeleteLiveStreamAsync(streamId, channelId, ct);
        public Task<StudioLiveIngestView> GetLiveIngestAsync(string streamId, string? channelId = null, CancellationToken ct = default) =>
            OnGetIngest != null ? OnGetIngest(streamId, ct) : inner.GetLiveIngestAsync(streamId, channelId, ct);
        public Task<StudioLiveState> GetLiveStateAsync(string streamId, string? channelId = null, CancellationToken ct = default) =>
            OnGetState != null ? OnGetState(streamId, ct) : inner.GetLiveStateAsync(streamId, channelId, ct);
        public Task<StudioLiveIngestView> StartLiveStreamAsync(string streamId, string? channelId = null, CancellationToken ct = default) => inner.StartLiveStreamAsync(streamId, channelId, ct);
        public Task<StudioLiveState> EndLiveStreamAsync(string streamId, string? channelId = null, CancellationToken ct = default) => inner.EndLiveStreamAsync(streamId, channelId, ct);
        public Task<StudioLiveChatPage> GetLiveChatAsync(string streamId, string? afterId = null, string? before = null, int limit = 50, string? channelId = null, CancellationToken ct = default) =>
            OnGetChatWithBefore != null ? OnGetChatWithBefore(streamId, before, ct)
            : OnGetChat != null ? OnGetChat(streamId, ct)
            : inner.GetLiveChatAsync(streamId, afterId, before, limit, channelId, ct);
        public Task<IReadOnlyList<StudioLiveChatMessage>> GetHeldLiveChatAsync(string streamId, string? channelId = null, CancellationToken ct = default) =>
            inner.GetHeldLiveChatAsync(streamId, channelId, ct);
        public Task<StudioLiveChatMessage> PostLiveChatAsync(string streamId, string text, string? channelId = null, CancellationToken ct = default) =>
            OnPostChat != null ? OnPostChat(streamId, text) : inner.PostLiveChatAsync(streamId, text, channelId, ct);
        public Task ModerateLiveChatAsync(string streamId, string messageId, StudioLiveChatAction action, string? channelId = null, CancellationToken ct = default) =>
            OnModerateChat != null ? OnModerateChat(streamId, messageId, action) : inner.ModerateLiveChatAsync(streamId, messageId, action, channelId, ct);
        public Task<StudioLiveChatSettings> UpdateLiveChatSettingsAsync(string streamId, StudioLiveChatSettings settings, string? channelId = null, CancellationToken ct = default) =>
            inner.UpdateLiveChatSettingsAsync(streamId, settings, channelId, ct);
        public Task<StudioLiveStream> UpdateLiveStreamAsync(string streamId, StudioLiveUpdate update, string? channelId = null, CancellationToken ct = default) =>
            inner.UpdateLiveStreamAsync(streamId, update, channelId, ct);
        public Task<StudioLiveStream> SchedulePremiereAsync(string videoId, StudioPremiereRequest request, string? channelId = null, CancellationToken ct = default) =>
            inner.SchedulePremiereAsync(videoId, request, channelId, ct);
        public Task<StudioLiveStream> SwapPremiereAsync(string streamId, string videoId, string? channelId = null, CancellationToken ct = default) =>
            inner.SwapPremiereAsync(streamId, videoId, channelId, ct);
    }
}
