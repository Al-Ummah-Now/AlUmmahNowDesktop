using System.Net;
using System.Text;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Live;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

public sealed class DeviceBroadcastTests : IDisposable
{
    private readonly string checkpoint = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
    private static StudioLiveIngest Target(string key = "test-key") => new()
    {
        Protocol = StudioLiveProtocol.HttpsHls, Url = "https://edge.invalid/session", StreamKey = key
    };
    private readonly List<(string Path, string Text)> sent = [];
    private readonly List<double> delays = [];
    private LiveHealth health = new();
    private int reads;
    private LiveSender Sender(params int[] answers)
    {
        Queue<int> statuses = new(answers);
        return new LiveSender(Target(), _ =>
        {
            reads++;
            return Task.FromResult<StudioLiveIngest?>(Target("replacement"));
        }, h => health = h, checkpoint)
        {
            Put = (target, path, bytes, _) =>
            {
                Assert.Equal(reads == 0 ? "test-key" : "replacement", target.StreamKey);
                sent.Add((path, Encoding.UTF8.GetString(bytes)));
                return Task.FromResult(statuses.TryDequeue(out int answer) ? answer : 201);
            },
            Delay = (time, _) => { delays.Add(time.TotalSeconds); return Task.CompletedTask; }
        };
    }

    private static readonly LiveFragment Fragment = new([1], [2], 2, DateTimeOffset.UnixEpoch);
    private static void Add(LiveSender sender, int count = 1, int run = 0)
    {
        for (int i = 0; i < count; i++) sender.Add(run, 2500000, Fragment);
    }
    private static Task<bool> Drain(LiveSender sender)
    {
        sender.Finish();
        return sender.RunAsync(default);
    }

    [Fact]
    public async Task RequestsDeviceProtocolOnlyForDevice()
    {
        using var server = new FakeHttpServer();
        using var http = new StudioHttpClient(new Uri(server.BaseUri, "v1"), _ => Task.FromResult("test"), "test", "en");
        var api = new StudioServicesClient(http);
        server.On("GET /v1/api/live-streams/id/ingest", 200, """{"data":{"ingest":null}}""");
        await api.GetDeviceIngestAsync("id", null, default);
        await api.GetLiveIngestAsync("id");
        Assert.Equal(["?protocol=https-hls", ""], server.Requests.Select(r => r.Query));
    }

    [Fact]
    public async Task RestartAndResumeSkipNumbersAndPublishOnlyStoredMedia()
    {
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var sender = Sender();
        Add(sender);
        Add(sender, 1, 1);
        Assert.False(await Drain(sender));
        long first = long.Parse(sent[2].Path[8..^4]);
        Assert.InRange(first, now, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        Assert.Equal(["master.m3u8", "720/init.mp4", $"720/seg_{first}.m4s", "720/index.m3u8",
            "720/init_1.mp4", $"720/seg_{first + 2}.m4s", "720/index.m3u8"], sent.Select(s => s.Path));
        Assert.DoesNotContain("init_1", sent[3].Text);
        Assert.Contains("#EXT-X-DISCONTINUITY\n#EXT-X-MAP:URI=\"init_1.mp4\"", sent[^1].Text);
        Assert.True(health.OnAir);
        sender = Sender();
        Add(sender);
        await Drain(sender);
        Assert.Equal("720/init_2.mp4", sent[^3].Path);
        Assert.Equal($"720/seg_{first + 4}.m4s", sent[^2].Path);
        Assert.DoesNotContain("test-key", File.ReadAllText(checkpoint));
    }

    [Fact]
    public async Task DropOldestAndCountListedEntriesAcrossGap()
    {
        var sender = Sender();
        var put = sender.Put;
        sender.Put = (target, path, bytes, ct) =>
        {
            if (path.EndsWith(".m4s") && sent.Count == 2) { Add(sender, 18); sender.Finish(); }
            return put(target, path, bytes, ct);
        };
        Add(sender);
        await sender.RunAsync(default);
        Assert.Equal(4, health.Dropped);
        Assert.Contains("#EXT-X-DISCONTINUITY\n", sent[5].Text);
        Assert.Contains("#EXT-X-DISCONTINUITY-SEQUENCE:1", sent[^1].Text);
        Assert.Equal(6, sent[^1].Text.Split("#EXTINF:2.000,").Length - 1);
        Assert.Equal(15, sent.Count(s => s.Path.EndsWith(".m4s")));
    }

    [Fact]
    public async Task ReconnectBacksOffAndReplaysMasterBeforePendingIndex()
    {
        var sender = Sender(201, 201, 201, 503, 0, 429, 200, 500);
        Add(sender);
        await Drain(sender);
        Assert.Equal([1d, 2, 4, 5, 5], delays);
        Assert.Equal("master.m3u8", sent[^2].Path);
        Assert.Equal(sent[3], sent[^1]);
        Assert.False(health.Reconnecting);
    }

    [Theory]
    [InlineData(403)]
    [InlineData(404)]
    public async Task RefreshOnce(int status)
    {
        var sender = Sender(status);
        Add(sender);
        await Drain(sender);
        Assert.Equal(1, reads);
        reads = 0;
        sender = Sender(status, 201, status);
        Add(sender);
        Assert.Equal(LiveFailure.KeyRefused, (await Assert.ThrowsAsync<LiveException>(() => Drain(sender))).Reason);
        Assert.Equal(1, reads);
    }

    [Fact]
    public async Task EndAndRefusalAreTerminal()
    {
        var sender = Sender(410);
        Add(sender);
        Assert.True(await Drain(sender));
        sender = Sender(415);
        Add(sender);
        Assert.Equal(415, (await Assert.ThrowsAsync<LiveException>(() => Drain(sender))).Status);
        var target = Target();
        target.Protocol = StudioLiveProtocol.Rtmp;
        Assert.Throws<LiveException>(() => new LiveSender(target, null!, null!, checkpoint));
        target = Target();
        target.Url = "http://edge.invalid/";
        Assert.Throws<LiveException>(() => new LiveSender(target, null!, null!, checkpoint));
    }

    [Fact]
    public void RateNeedsFifteenFastSegmentsAndIgnoresOldSlowOnes()
    {
        var rate = new LiveBitrate();
        var item = new Segment(1, 0, rate.Current, Fragment);
        rate.Sent(item, 3, 0);
        rate.Sent(item, 3, 0);
        Assert.Equal(1800000, rate.Current);
        for (int i = 0; i < 14; i++) rate.Sent(item, .5, 0);
        Assert.Equal(1800000, rate.Current);
        rate.Sent(item, .5, 0);
        Assert.Equal(2500000, rate.Current);
    }

    private static byte[] Box(string type, params object[] parts)
    {
        var body = parts.SelectMany(p => p switch
        {
            byte[] b => b,
            string s => Encoding.ASCII.GetBytes(s),
            _ => BitConverter.GetBytes(System.Net.IPAddress.HostToNetworkOrder(Convert.ToInt32(p)))
        }).ToArray();
        return [.. BitConverter.GetBytes(System.Net.IPAddress.HostToNetworkOrder(body.Length + 8)), .. Encoding.ASCII.GetBytes(type), .. body];
    }

    // One second of video whose length and flags come from trex, as Media Foundation may write it
    private static readonly byte[] Movie = Box("moov",
        Box("trak", Box("tkhd", 0, 0, 0, 1), Box("mdia", Box("mdhd", 0, 0, 0, 30), Box("hdlr", 0, 0, "vide"))),
        Box("mvex", Box("trex", 0, 1, 1, 1, 0, 0x10000)));
    private static byte[] Second(bool key) =>
        [.. Box("moof", Box("traf", Box("tfhd", 0, 1), key ? Box("trun", 4, 30, 0) : Box("trun", 0, 30))), .. Box("mdat", key ? 1 : 0)];

    [Fact]
    public void ASegmentStaysOpenUntilTheNextKeyFrame()
    {
        byte[] stream = [.. Movie, .. Second(true), .. Second(false), .. Second(false), .. Second(true), .. Second(false), .. Second(true)];
        List<LiveFragment> cut = [], fixedLength = [];
        using (var parser = new FragmentStream(cut.Add, untilKeyFrame: true))
        {
            foreach (var part in stream.Chunk(7)) parser.Write(part);
            Assert.Equal([3d, 2d], cut.Select(f => Math.Round(f.Seconds, 3)));
            parser.Complete();
        }
        Assert.Equal([.. Second(true), .. Second(false), .. Second(false)], cut[0].Media);
        Assert.Equal([.. Second(true), .. Second(false)], cut[1].Media);
        Assert.Equal(Second(true), cut[2].Media);
        Assert.All(cut, f => Assert.Equal(Movie, f.Init));
        using (var parser = new FragmentStream(fixedLength.Add)) parser.Write(stream);
        Assert.Equal([2d, 2d, 2d], fixedLength.Select(f => Math.Round(f.Seconds, 3)));
        var list = new LivePlaylist(false);
        list.Add(new(1, 0, 2500000, cut[0]), "init.mp4");
        Assert.Contains("#EXT-X-TARGETDURATION:3\n", list.ToString());
    }

    private sealed class Echo : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal(HttpMethod.Put, request.Method);
            if (request.RequestUri!.AbsolutePath.EndsWith("timeout")) throw new HttpRequestException(request.RequestUri.ToString());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden)
                { Content = new StringContent("refused " + request.RequestUri.AbsoluteUri) });
        }
    }

    [Fact]
    public async Task DiagnosticsOmitKeyEvenIfEchoedOrInException()
    {
        using var client = new HttpClient(new Echo());
        List<string> messages = [];
        Assert.Equal(403, await LiveEdge.Put(Target("hidden+key"), "master.m3u8", [], default, client, messages.Add));
        Assert.Equal(0, await LiveEdge.Put(Target("hidden+key"), "timeout", [], default, client, messages.Add));
        Assert.All(messages, message => Assert.DoesNotContain("hidden", message));
        Assert.Contains("403 refused", messages[0]);
    }

    private sealed class Source : ILiveSource
    {
        public Task Completion { get; } = new TaskCompletionSource().Task;
        public int Starts;
        public bool Silent;
        public Task<IReadOnlyList<LiveDevice>> DevicesAsync(bool cameras) => Task.FromResult<IReadOnlyList<LiveDevice>>([]);
        public Task StartAsync(LiveInputs inputs, bool muted, int bitrate, Action<LiveFragment>? output)
        {
            Starts++;
            Silent = muted;
            output?.Invoke(Fragment);
            return Task.CompletedTask;
        }
        public void Mute(bool muted) => Silent = muted;
        public Task StopAsync() => Task.CompletedTask;
    }

    private sealed class Api : IDeviceLiveApi
    {
        public int Ends;
        public Task<StudioLiveIngestView> GetDeviceIngestAsync(string id, string? channel, CancellationToken ct) =>
            Task.FromResult(new StudioLiveIngestView(Target(), null));
        public Task<StudioLiveState> EndLiveStreamAsync(string id, string? channel, CancellationToken ct)
        {
            if (++Ends == 1) throw new StudioApiException("unconfirmed", 503);
            return Task.FromResult(new StudioLiveState());
        }
    }

    private static async Task Until(Func<bool> condition)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!condition()) await Task.Delay(5, limit.Token);
    }

    [Fact]
    public async Task PreviewMuteSwitchAndRetryUnconfirmedEnd()
    {
        var source = new Source();
        var api = new Api();
        var restarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var live = new LiveBroadcaster(source, api, checkpoint)
        {
            Put = (_, path, bytes, _) =>
            {
                if (path == "720/index.m3u8" && Encoding.UTF8.GetString(bytes).Contains("init_1.mp4"))
                    restarted.TrySetResult();
                return Task.FromResult(201);
            }
        };
        await live.PreviewAsync(new());
        Assert.Equal(BroadcastPhase.Preview, live.Phase);
        live.Mute(true);
        await Until(() => source.Silent);
        await live.GoLiveAsync("id");
        await Until(() => live.Phase == BroadcastPhase.Live);
        Assert.NotNull(live.StartedAt);
        live.Select(new("second", "usb"));
        await restarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(source.Silent);
        Assert.Equal(3, source.Starts);
        await live.CloseAsync();
        Assert.Equal(LiveFailure.EndUnconfirmed, live.Failure?.Reason);
        await live.CloseAsync();
        Assert.Equal(BroadcastPhase.Ended, live.Phase);
        Assert.Equal(2, api.Ends);
    }

    [Fact]
    public async Task GoneStopsCaptureWithoutEndingAgain()
    {
        var api = new Api();
        await using var live = new LiveBroadcaster(new Source(), api, checkpoint)
        {
            Put = (_, _, _, _) => Task.FromResult(410)
        };
        await live.GoLiveAsync("id");
        await Until(() => live.Phase == BroadcastPhase.Ended);
        Assert.True(live.EndedElsewhere);
        await live.CloseAsync();
        Assert.Equal(0, api.Ends);
    }

    public void Dispose() => File.Delete(checkpoint);
}
