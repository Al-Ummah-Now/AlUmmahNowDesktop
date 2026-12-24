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

    [Fact]
    public void TheShortSegmentOfARestartDoesNotLowerTheBitrate()
    {
        var rate = new LiveBitrate();
        var item = new Segment(1, 0, rate.Current, Fragment with { Seconds = .2 });
        rate.Sent(item, .5, 0);
        Assert.Equal(2500000, rate.Current);
        rate.Sent(item, 3, 0);
        Assert.Equal(1800000, rate.Current);
    }

    // Sound that was recorded while muted is silent, also when it leaves the encoder later
    [Fact]
    public void MutedSoundNeverLeaves()
    {
        List<LiveFragment> cut = [];
        using var parser = new FragmentStream(cut.Add, cutAtKeyFrames: true);
        var stream = Windows();
        parser.SilentUntil = double.PositiveInfinity;
        parser.Write(stream);
        parser.SilentUntil = 7;
        parser.Write(Second(stream.Length, 700, true, false));
        parser.Write(Second((int)parser.Length, 800, false, false));
        parser.Complete();
        var sounds = cut.SelectMany(f => SoundSizes(f.Media)).ToArray();
        Assert.Equal([.. Enumerable.Repeat(9, 28), 4, 4, 4, 4], sounds);
    }

    private static int[] SoundSizes(byte[] media)
    {
        int U(int at) => System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(media.AsSpan(at));
        int run = 24 + U(24) + 44;
        return [.. Enumerable.Range(0, U(run + 12)).Select(i => U(run + 24 + 16 * i))];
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

    // Pictures of 0.5 s and sounds of 0.25 s, with lengths that come from trex
    private static readonly byte[] Movie = Box("moov",
        Box("trak", Box("tkhd", 0, 0, 0, 1), Box("mdia", Box("mdhd", 0, 0, 0, 30), Box("hdlr", 0, 0, "vide"))),
        Box("trak", Box("tkhd", 0, 0, 0, 2), Box("mdia", Box("mdhd", 0, 0, 0, 40), Box("hdlr", 0, 0, "soun"))),
        Box("mvex", Box("trex", 0, 1, 1, 15, 4, 0x10000), Box("trex", 0, 2, 1, 10, 4, 0)));

    // As Media Foundation writes it: places in the whole file, no start times, key frames anywhere
    private static byte[] Second(int at, int first, params bool[] keys)
    {
        var flags = keys.Select(k => (object)(k ? 0 : 0x10000)).ToArray();
        byte[] Head(int data) => Box("moof",
            Box("traf", Box("tfhd", 1, 1, 0, data), Box("trun", [0x401, keys.Length, 0, .. flags])),
            Box("traf", Box("tfhd", 1, 2, 0, data), Box("trun", 1, 4, 4 * keys.Length)));
        int body = at + Head(0).Length + 8;
        return [.. Head(body), .. Box("mdat", [.. Enumerable.Range(first, keys.Length + 4).Select(n => (object)n)])];
    }

    private static byte[] Windows()
    {
        byte[] stream = [.. Box("ftyp", "mp42"), .. Box("pdin", 0), .. Movie];
        bool[][] keys = [[true, false], [false, false], [false, true], [false, false], [false, false], [true, false]];
        for (int i = 0; i < keys.Length; i++) stream = [.. stream, .. Second(stream.Length, 100 * (i + 1), keys[i])];
        return stream;
    }

    private sealed record Part(int Track, int Start, int[] Flags, int[] Samples);
    private static List<Part> Parts(byte[] media)
    {
        int U(int at) => System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(media.AsSpan(at));
        string T(int at) => Encoding.ASCII.GetString(media, at + 4, 4);
        Assert.Equal("moof", T(0));
        Assert.Equal("mdat", T(U(0)));
        Assert.Equal(media.Length, U(0) + U(U(0)));
        List<Part> parts = [];
        for (int at = 24; at < U(0); at += U(at))
        {
            int time = at + 24, run = at + 44, count = U(run + 12), data = U(run + 16);
            Assert.Equal(("traf", "tfhd", "tfdt", "trun"), (T(at), T(at + 8), T(time), T(run)));
            Assert.Equal(0x20000, U(at + 16));
            parts.Add(new(U(at + 20), U(time + 16), [.. Enumerable.Range(0, count).Select(i => U(run + 28 + 16 * i))],
                [.. Enumerable.Range(0, count).Select(i => U(data + 4 * i))]));
        }
        return parts;
    }

    [Fact]
    public void SegmentsAreCutAtAKeyFrameInsideAFragmentAndStandAlone()
    {
        List<LiveFragment> cut = [];
        using var parser = new FragmentStream(cut.Add, cutAtKeyFrames: true);
        foreach (var part in Windows().Chunk(7)) parser.Write(part);
        Assert.Equal([2.5, 2.5], cut.Select(f => Math.Round(f.Seconds, 3)));
        parser.Complete();
        Assert.Equal(1, cut[2].Seconds, 3);
        Assert.All(cut, f => Assert.Equal([.. Box("ftyp", "mp42"), .. Movie], f.Init));

        var parts = cut.Select(f => Parts(f.Media)).ToArray();
        Assert.All(parts, p => Assert.Equal([1, 2], p.Select(t => t.Track)));
        Assert.All(parts, p => Assert.Equal(0, p[0].Flags[0]));
        Assert.All(parts, p => Assert.All(p[0].Flags[1..], f => Assert.Equal(0x10000, f)));
        // Each track starts where it stopped, and nothing is lost or sent twice
        Assert.Equal([0, 75, 150], parts.Select(p => p[0].Start));
        Assert.Equal([0, 100, 200], parts.Select(p => p[1].Start));
        Assert.Equal([100, 101, 200, 201, 300], parts[0][0].Samples);
        Assert.Equal([301, 400, 401, 500, 501], parts[1][0].Samples);
        Assert.Equal([600, 601], parts[2][0].Samples);
        Assert.Equal(Enumerable.Range(1, 6).SelectMany(i => Enumerable.Range(100 * i + 2, 4)), parts.SelectMany(p => p[1].Samples));
        var list = new LivePlaylist(false);
        list.Add(new(1, 0, 2500000, cut[0]), "init.mp4");
        Assert.Contains("#EXT-X-TARGETDURATION:3\n", list.ToString());
    }

    [Fact]
    public void WindowsMayRewriteTheHeaderAtTheEndButNothingElse()
    {
        var stream = Windows();
        List<LiveFragment> cut = [];
        using var parser = new FragmentStream(cut.Add, cutAtKeyFrames: true);
        parser.Write(stream);
        parser.Position = 8;
        parser.Write(new byte[16]);
        Assert.Equal(24, parser.Position);
        parser.Position = stream.Length;
        parser.Write(Box("mfra", 1, 2, 3));
        parser.Complete();
        Assert.Equal(3, cut.Count);
        Assert.Equal([600, 601], Parts(cut[2].Media)[0].Samples);
        Assert.Throws<NotSupportedException>(() => parser.Position = parser.Length + 1);
        parser.Write(Box("free", 1)[..10]);
        Assert.Throws<NotSupportedException>(() => parser.Position = parser.Length - 4);
    }

    [Fact]
    public void AMuxerThatCutsAtKeyFramesIsPassedOnUnchanged()
    {
        byte[] Piece(int n) => [.. Box("moof", Box("traf", Box("tfhd", 0, 1), Box("trun", 0, 4))), .. Box("mdat", n)];
        List<LiveFragment> cut = [];
        using var parser = new FragmentStream(cut.Add);
        parser.Write([.. Movie, .. Piece(1), .. Piece(2)]);
        Assert.Equal([2d, 2d], cut.Select(f => Math.Round(f.Seconds, 3)));
        Assert.Equal(Piece(2), cut[1].Media);
        Assert.Equal(Movie, cut[0].Init);
    }

    [Fact]
    public void AnEncoderStoppedBeforeItsFirstSoundSendsNothing()
    {
        byte[] piece = [.. Box("moof", Box("traf", Box("tfhd", 0, 1), Box("trun", 0, 4))), .. Box("mdat", 1)];
        var pictures = Box("moov", Movie[8..(8 + (int)Mp4.U32(Movie, 8))], Box("mvex", Box("trex", 0, 1, 1, 15, 4, 0x10000)));
        List<LiveFragment> cut = [];
        using var parser = new FragmentStream(cut.Add);
        parser.Write([.. pictures, .. piece]);
        parser.Complete();
        Assert.Empty(cut);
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
        public double? TakePeak() => 0;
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
