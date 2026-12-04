using System.Text.Json;
using AlUmmahNow.App.I18n;
using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Analytics;
using AlUmmahNow.Studio.Live;
using AlUmmahNow.Studio.Shell;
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
            features = new { upload = true, live = _liveFeatureOn },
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
        var temp = Directory.CreateTempSubdirectory().FullName;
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
        var temp = Directory.CreateTempSubdirectory().FullName;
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
            // When live feature is off: page is hidden, Videos shows instead, and zero live API calls were made!
            Assert.False(pages.IsVisible(StudioPages.Live));
            Assert.Equal(StudioPages.Uploads, pages.Current == StudioPages.Uploads ? StudioPages.Uploads : pages.Current);
            Assert.Empty(_server.Requests);

            // Turn live feature on: Live tab appears and StudioLiveViewModel automatically loads streams + ingest
            _liveFeatureOn = true;
            await shell.RefreshFeaturesAsync(force: true);
            for (var i = 0; i < 50 && (vm.IsLoading || vm.Ingest == null); i++) await Task.Delay(10);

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

            // One-click OBS export writes profile directory
            var obsDir = Path.Combine(temp, "obs-profiles");
            vm.DetectObsProfilesDir = () => obsDir;
            await vm.ExportToObsAsync();
            Assert.Equal("studio.live.obs.exported", vm.NoticeKey);
            Assert.True(File.Exists(Path.Combine(obsDir, "Al Ummah Now - Noor Channel", "service.json")));
            Assert.True(File.Exists(Path.Combine(obsDir, "Al Ummah Now - Noor Channel", "basic.ini")));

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
        for (var i = 0; i < 50 && vm.IsLoading; i++) await Task.Delay(10);

        Assert.True(vm.CanManage);
        Assert.Null(vm.QuotaLine(new Localizer("en"))); // Unlimited has no quota line

        // Empty title validation
        vm.DraftTitle = "   ";
        await vm.CreateStreamAsync();
        Assert.Equal("studio.live.titleRequired", vm.ErrorKey);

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
}
