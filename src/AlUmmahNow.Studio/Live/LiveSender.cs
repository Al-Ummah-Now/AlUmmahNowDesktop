using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Threading.Channels;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.Studio.Live;

public enum LiveFailure { UnsupportedProtocol, KeyRefused, Rejected, Api, AccessDenied, NoCamera, NoMicrophone, DeviceBusy, Capture, MissingElement, EndUnconfirmed }
public enum LivePart { Camera, Microphone }
/// <param name="part">Which of the two it was, when that is known.</param>
public sealed class LiveException(LiveFailure reason, string? element = null, int? status = null, string? code = null, LivePart? part = null) : Exception
{
    public LivePart? Part { get; } = part;
    public LiveFailure Reason { get; } = reason;
    public string? Element { get; } = element;
    public int? Status { get; } = status;
    public string? Code { get; } = code;
}

public enum ConnectionQuality { Good, Reduced, Poor }
public sealed record LiveHealth(bool OnAir = false, bool Reconnecting = false, int Bitrate = 2500000,
    double Waiting = 0, int Dropped = 0, long Uplink = 0)
{
    public ConnectionQuality Quality => Reconnecting || Waiting >= 10 ? ConnectionQuality.Poor :
        Bitrate < 2500000 ? ConnectionQuality.Reduced : ConnectionQuality.Good;
}

internal sealed class LiveEdge
{
    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false
    }) { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 65536 };

    internal static async Task<int> Put(StudioLiveIngest target, string path, byte[] bytes,
        CancellationToken ct, HttpClient? client = null, Action<string>? report = null)
    {
        var key = target.StreamKey;
        var escaped = Uri.EscapeDataString(key);
        int status = 0;
        string body;
        try
        {
            using var content = new ByteArrayContent(bytes);
            content.Headers.ContentType = new(path.EndsWith(".m3u8", StringComparison.Ordinal)
                ? "application/vnd.apple.mpegurl" : "video/mp4");
            using var response = await (client ?? Client).PutAsync($"{target.Url.TrimEnd('/')}/{escaped}/{path}", content, ct);
            status = (int)response.StatusCode;
            if (status is 201 or 410) return status;
            body = await response.Content.ReadAsStringAsync(ct);
            body = body.Replace(key, "[removed]", StringComparison.OrdinalIgnoreCase)
                .Replace(escaped, "[removed]", StringComparison.OrdinalIgnoreCase);
            body = Uri.UnescapeDataString(body).Replace(key, "[removed]", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            // Transport errors can contain the complete request URI.
            body = ex.GetType().Name;
        }
        var message = $"PUT [ingest]/[removed]/{path} ({bytes.Length} bytes) -> {status} {body[..Math.Min(500, body.Length)]}";
        if (report != null) report(message);
        else Log.For("live").Warn(message);
        return status;
    }
}

// The producer never waits for HTTP. Only the consumer mutates the playlist and stored run.
internal sealed class LiveSender
{
    private readonly object gate = new();
    private readonly List<Segment> queue = [];
    private readonly Channel<bool> wake = Channel.CreateBounded<bool>(1);
    private readonly LiveBitrate rate = new();
    private readonly Func<CancellationToken, Task<StudioLiveIngest?>> refresh;
    private readonly Action<LiveHealth> changed;
    private readonly string checkpoint;
    private StudioLiveIngest target;
    private LivePlaylist playlist = new(false);
    private long next;
    private int? previousRun, storedRun;
    private int init;
    private bool finished, sending;
    private LiveHealth health = new();
    internal Func<StudioLiveIngest, string, byte[], CancellationToken, Task<int>> Put =
        (target, path, bytes, ct) => LiveEdge.Put(target, path, bytes, ct);
    internal Func<TimeSpan, CancellationToken, Task> Delay = Task.Delay;

    public LiveSender(StudioLiveIngest ingest, Func<CancellationToken, Task<StudioLiveIngest?>> refresh,
        Action<LiveHealth> changed, string checkpoint)
    {
        this.refresh = refresh;
        this.changed = changed;
        this.checkpoint = checkpoint;
        target = Validate(ingest);
        next = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        ResetSession();
    }

    private static StudioLiveIngest Validate(StudioLiveIngest value)
    {
        if (value.Protocol != StudioLiveProtocol.HttpsHls || string.IsNullOrWhiteSpace(value.StreamKey)
            || value.StreamKey is "." or ".." || !Uri.TryCreate(value.Url, UriKind.Absolute, out var url)
            || url.Scheme != "https" || url.UserInfo + url.Query + url.Fragment != "")
            throw new LiveException(LiveFailure.UnsupportedProtocol);
        return value;
    }

    // Persist only a session fingerprint and counters, never credentials or media.
    private string Session => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(target.Url.TrimEnd('/'))));

    private void ResetSession()
    {
        init = -1;
        storedRun = null;
        if (File.Exists(checkpoint) && File.ReadAllLines(checkpoint) is [var id, var n, var i] && id == Session)
        {
            next = Math.Max(next, long.Parse(n, CultureInfo.InvariantCulture) + 2);
            init = int.Parse(i, CultureInfo.InvariantCulture);
        }
        playlist = new(init >= 0);
    }

    private void Save(long number)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(checkpoint))!);
        File.WriteAllLines(checkpoint + ".tmp", [Session, number.ToString(CultureInfo.InvariantCulture), init.ToString(CultureInfo.InvariantCulture)]);
        File.Move(checkpoint + ".tmp", checkpoint, true);
    }

    public void Add(int run, int bitrate, LiveFragment fragment)
    {
        lock (gate)
        {
            if (finished) return;
            if (previousRun.HasValue && previousRun != run) next++;
            previousRun = run;
            queue.Add(new(next++, run, bitrate, fragment));
            while (Waiting > 30.01 && queue.Count > (sending ? 2 : 1))
            {
                queue.RemoveAt(sending ? 1 : 0);
                health = health with { Dropped = health.Dropped + 1 };
            }
            Publish();
            wake.Writer.TryWrite(true);
        }
    }

    private double Waiting => queue.Sum(s => s.Fragment.Seconds);
    private void Publish() => changed(health = health with { Waiting = Waiting, Bitrate = rate.Current });

    public void Finish()
    {
        lock (gate) finished = true;
        wake.Writer.TryWrite(true);
    }

    // True means the edge ended the stream. A local end drains all queued media first.
    public async Task<bool> RunAsync(CancellationToken ct)
    {
        bool master = true, index = false, refreshed = false;
        int failures = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            Segment? item;
            lock (gate)
            {
                item = queue.FirstOrDefault();
                if (item == null && !index && finished) return false;
                sending = item != null && !master && !index && storedRun == item.Run;
            }
            if (item == null && !index)
            {
                await wake.Reader.ReadAsync(ct);
                continue;
            }
            string path;
            byte[] data;
            string Map(int i) => i == 0 ? "init.mp4" : $"init_{i}.mp4";
            if (master) (path, data) = ("master.m3u8", Encoding.UTF8.GetBytes(LivePlaylist.Master));
            else if (index) (path, data) = ("720/index.m3u8", Encoding.UTF8.GetBytes(playlist.ToString()));
            else if (storedRun != item!.Run)
            {
                if (init >= 999 || item.Fragment.Init.Length == 0) throw new LiveException(LiveFailure.Capture);
                (path, data) = ("720/" + Map(init + 1), item.Fragment.Init);
            }
            else (path, data) = ($"720/seg_{item.Number}.m4s", item.Fragment.Media);

            var start = Stopwatch.GetTimestamp();
            int status = await Put(target, path, data, ct);
            double elapsed = Stopwatch.GetElapsedTime(start).TotalSeconds;
            if (status == 410) return true;
            lock (gate)
            {
                var media = sending;
                sending = false;
                if (status == 201)
                {
                    if (master) master = false;
                    else if (index)
                    {
                        index = false;
                        health = health with { OnAir = true, Reconnecting = false };
                    }
                    else if (!media)
                    {
                        storedRun = item!.Run;
                        init++;
                        Save(item.Number - 1);
                    }
                    else
                    {
                        queue.RemoveAt(0);
                        Save(item!.Number);
                        playlist.Add(item, Map(init));
                        index = true;
                        refreshed = false;
                        health = health with { Uplink = (long)(data.Length * 8d / Math.Max(.001, elapsed)) };
                    }
                    if (!path.Equals("master.m3u8", StringComparison.Ordinal)) failures = 0;
                }
                if (media && status is 201 or 0) rate.Sent(item!, elapsed, Waiting);
                Publish();
            }
            if (status == 201) continue;
            master = true;
            if (status is 403 or 404)
            {
                if (refreshed) throw new LiveException(LiveFailure.KeyRefused);
                try
                {
                    var fresh = await refresh(ct);
                    if (fresh == null) return true;
                    var session = Session;
                    target = Validate(fresh);
                    if (Session != session)
                    {
                        lock (gate)
                        {
                            ResetSession();
                            if (queue.Count > 0)
                            {
                                long shift = next - queue[0].Number;
                                for (int i = 0; i < queue.Count; i++)
                                    queue[i] = queue[i] with { Number = queue[i].Number + shift };
                                next = queue[^1].Number + 1;
                            }
                            index = false;
                        }
                    }
                    refreshed = true;
                    continue;
                }
                catch (Exception ex) when (ex is HttpRequestException or StudioApiException { Status: null or >= 500 or 429 }) { }
            }
            else if (status is >= 400 and < 500 and not (408 or 429))
                throw new LiveException(LiveFailure.Rejected, status: status);
            lock (gate)
            {
                health = health with { Reconnecting = true };
                Publish();
            }
            await Delay(TimeSpan.FromSeconds(Math.Min(5, 1 << Math.Min(3, failures++))), ct);
        }
    }
}
