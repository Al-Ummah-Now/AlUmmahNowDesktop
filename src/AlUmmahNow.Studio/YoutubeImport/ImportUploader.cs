using AlUmmahNow.CoreBridge;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Studio;

namespace AlUmmahNow.Studio.YoutubeImport;

/// <summary>
/// Uploads the chosen Takeout files of an import, two at a time (web lib/youtube-import/uploader.ts). Each item goes
/// through the normal upload: initiate with <c>youtubeImport</c> (the server takes the item's metadata and records the
/// video), TUS through the api-videos proxy (a zip entry inflated as it goes, a loose file as is), then complete.
/// Processing, the thumbnail, captions and playlists continue on the server; the page follows them by polling.
/// An unfinished upload continues from the server's offset: Try again, or the same files picked after a restart.
/// </summary>
public sealed class ImportUploader
{
    public const int Concurrency = 2;

    /// <summary>The server's refusals with their own message (studio.youtube.progress.errors).</summary>
    private static readonly HashSet<string> KnownCodes = new(StringComparer.Ordinal) { "upload_limit", "uploads_by_invitation", "terms_required", "youtube_item_taken", "youtube_import_not_found" };

    /// <summary>Pauses before another try after a network failure.</summary>
    public static readonly IReadOnlyList<TimeSpan> RetryDelays = new[] { TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60) };

    private static readonly Logger Logger = Log.For("yt-import");

    private readonly IImportUploadApi _api;
    private readonly string _channelId;
    private readonly string _importId;
    private readonly Action<string, LiveState?> _onState;
    private readonly Action _onTermsRequired;
    private readonly Action _onServerChanged;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly List<YtImportItem> _queue = new();
    private readonly HashSet<string> _active = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource _stop = new();
    private CancellationTokenSource _now = new();
    private readonly List<Task> _running = new();
    private readonly object _gate = new();
    private TakeoutSet _takeout;
    private bool _pausedForTerms;
    private int _resumes;

    public ImportUploader(IImportUploadApi api, string channelId, string importId, TakeoutSet takeout, Action<string, LiveState?> onState,
        Action? onTermsRequired = null, Action? onServerChanged = null, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _api = api;
        _channelId = channelId;
        _importId = importId;
        _takeout = takeout;
        _onState = onState;
        _onTermsRequired = onTermsRequired ?? (() => { });
        _onServerChanged = onServerChanged ?? (() => { });
        _delay = delay ?? Task.Delay;
    }

    /// <summary>The bytes sent per request (the server's chunk size when it gives one).</summary>
    public long ChunkSize { get; set; } = 16 * 1024 * 1024;

    public bool IsStopped => _stop.IsCancellationRequested;

    public bool IsPausedForTerms => _pausedForTerms;

    /// <summary>Uploads are paused (the Upload page's pause): no item begins; queued ones show that they wait for it.</summary>
    public Func<bool> IsHeld { get; set; } = () => false;

    /// <summary>
    /// Uploads were paused: the queued items say they wait. With <paramref name="stopRunning"/> ("Pause everything now")
    /// the running ones stop too and go back to the front; the server keeps what arrived, and they go on from there.
    /// </summary>
    public void Hold(bool stopRunning = false)
    {
        if (IsStopped) return;
        CancellationTokenSource? stop = null;
        List<YtImportItem> waiting;
        lock (_gate)
        {
            waiting = _queue.ToList();
            if (stopRunning && _active.Count > 0)
            {
                stop = _now;
                _now = new CancellationTokenSource();
            }
        }

        if (!_pausedForTerms) foreach (var item in waiting) _onState(item.Id, new LiveState(LivePhase.Held));
        stop?.Cancel();
    }

    /// <summary>Uploads were resumed: what waits for them goes, in its order.</summary>
    public void Release()
    {
        if (IsStopped) return;
        List<YtImportItem> waiting;
        lock (_gate) waiting = _queue.ToList();
        if (!_pausedForTerms) foreach (var item in waiting) _onState(item.Id, new LiveState(LivePhase.Waiting));
        Pump();
    }

    private LiveState WaitingState => new(IsHeld() ? LivePhase.Held : LivePhase.Waiting);

    /// <summary>New files picked (after a restart): later items read from them.</summary>
    public void SetTakeout(TakeoutSet takeout) => _takeout = takeout;

    public bool Has(string itemId)
    {
        lock (_gate) return _active.Contains(itemId) || _queue.Any(i => i.Id == itemId);
    }

    /// <summary>Queues items (already queued or running ones are ignored); while paused they wait for <see cref="Resume"/>.</summary>
    public void Enqueue(IEnumerable<YtImportItem> items)
    {
        if (IsStopped) return;
        foreach (var item in items)
        {
            if (Has(item.Id)) continue;
            lock (_gate) _queue.Add(item);
            _onState(item.Id, WaitingState);
        }

        Pump();
    }

    /// <summary>Goes on after the creator accepted the Terms.</summary>
    public void Resume()
    {
        List<YtImportItem> waiting;
        lock (_gate)
        {
            if (IsStopped || !_pausedForTerms) return;
            _pausedForTerms = false;
            _resumes++;
            waiting = _queue.ToList();
        }

        foreach (var item in waiting) _onState(item.Id, WaitingState);
        Pump();
    }

    /// <summary>Stops every upload (Cancel import, leaving). Unfinished uploads keep what the server has.</summary>
    public async Task StopAsync()
    {
        _stop.Cancel();
        _pausedForTerms = false;
        Task[] running;
        lock (_gate)
        {
            _queue.Clear();
            running = _running.ToArray();
        }

        try
        {
            await Task.WhenAll(running);
        }
        catch (OperationCanceledException)
        {
            // Stopped
        }
    }

    private void Pump()
    {
        lock (_gate)
        {
            _running.RemoveAll(t => t.IsCompleted);
            while (!IsStopped && !_pausedForTerms && !IsHeld() && _active.Count < Concurrency && _queue.Count > 0)
            {
                var item = _queue[0];
                _queue.RemoveAt(0);
                _active.Add(item.Id);
                _running.Add(RunThenNextAsync(item));
            }
        }
    }

    /// <summary>Runs one item, then starts the next (on the page's thread when it has one: no ConfigureAwait).</summary>
    private async Task RunThenNextAsync(YtImportItem item)
    {
        await Task.Yield();
        CancellationTokenSource now;
        lock (_gate) now = _now;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token, now.Token);
        try
        {
            await RunAsync(item, linked.Token);
        }
        catch (OperationCanceledException) when (!IsStopped && now.IsCancellationRequested)
        {
            // Stopped by "Pause everything now": back at the front; it goes on from the server's offset when resumed
            lock (_gate) _queue.Insert(0, item);
            _onState(item.Id, new LiveState(LivePhase.Held));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Logger.Warn("import upload stopped: " + e.Message);
            _onState(item.Id, new LiveState(LivePhase.Failed, ErrorCode: "generic"));
        }
        finally
        {
            lock (_gate) _active.Remove(item.Id);
        }

        Pump();
    }

    private void Fail(YtImportItem item, string code, string? videoId = null, string? reason = null)
    {
        _onState(item.Id, new LiveState(LivePhase.Failed, ErrorCode: code));
        if (videoId != null && reason != null) _ = _api.ReportFailedAsync(_channelId, videoId, reason);
    }

    private static string CodeOf(StudioApiException e) => e.Code != null && KnownCodes.Contains(e.Code) ? e.Code : "generic";

    private async Task RunAsync(YtImportItem item, CancellationToken token)
    {
        if (item.Match == null || !_takeout.Sources.TryGetValue(item.Match.Key, out var source))
        {
            _onState(item.Id, new LiveState(LivePhase.NeedsFile));
            return;
        }

        var file = _takeout.Files.FirstOrDefault(f => f.Key == item.Match.Key) ?? new TakeoutFile(item.Match.Key, item.Match.ZipName, item.Match.EntryName, item.Match.FileName, source.Size);
        _onState(item.Id, new LiveState(LivePhase.Preparing));
        var sentAfter = _resumes;
        ImportInitiated initiated;
        try
        {
            initiated = await _api.InitiateAsync(_channelId, _importId, item.Id, item.Title, source.Size, Takeout.MimeTypeOf(file.FileName), Takeout.Fingerprint(file, source), token);
        }
        catch (OperationCanceledException) when (IsStopped)
        {
            return;
        }
        catch (StudioApiException e)
        {
            if (IsStopped) return;
            var code = CodeOf(e);
            switch (code)
            {
                case "terms_required":
                    // Back at the front: resuming sends it again. It waits; nothing failed.
                    // Two uploads can be refused at once: only the first one asks the creator
                    bool resumed, first;
                    lock (_gate)
                    {
                        _queue.Insert(0, item);
                        resumed = sentAfter != _resumes;
                        first = !resumed && !_pausedForTerms;
                        if (first) _pausedForTerms = true;
                    }

                    if (resumed)
                    {
                        _onState(item.Id, new LiveState(LivePhase.Waiting));
                        return;
                    }

                    _onState(item.Id, new LiveState(LivePhase.Paused));
                    if (!first) return;
                    Logger.Info("paused until the creator Terms are accepted");
                    _onTermsRequired();
                    return;
                case "youtube_item_taken":
                    // Already processing or imported (another window, an earlier try): the server's state takes over
                    _onState(item.Id, new LiveState(LivePhase.Processing));
                    _onServerChanged();
                    return;
                case "youtube_import_not_found":
                    _onServerChanged();
                    break;
            }

            if (code == "generic") Logger.Warn("initiate failed: " + e.Message);
            Fail(item, code);
            return;
        }
        catch (Exception e) when (e is RateLimitedException or AuthRequiredException)
        {
            Fail(item, "generic");
            return;
        }

        if (initiated.ChunkSize > 0) ChunkSize = Math.Clamp(initiated.ChunkSize, 5L * 1024 * 1024, 64L * 1024 * 1024);
        try
        {
            var session = initiated.TusSessionId;
            var upload = initiated.TusUploadId is { Length: > 0 } id ? ImportUploadClient.TusPath + "/" + StudioHttpClient.Segment(id) : null;
            if (initiated.Reused && upload == null)
            {
                // The same item again (Try again, a restart): continue the same video's upload
                var resumed = await _api.ResumeAsync(_channelId, initiated.VideoId, token);
                if (resumed.Kind == "completed")
                {
                    await CompleteAsync(item, initiated.VideoId, source.Size, token);
                    return;
                }

                if (resumed.Kind == "grant")
                {
                    session = resumed.TusSessionId;
                    upload = Granted(resumed, source.Size);
                }
            }

            if (session.Length == 0)
            {
                Fail(item, "generic", initiated.VideoId, "no upload session");
                return;
            }

            await TransferAsync(item, initiated.VideoId, session, upload, file, source, token);
        }
        catch (OperationCanceledException) when (IsStopped)
        {
            // Stopped: the server keeps what arrived
        }
    }

    private static string? Granted(ImportResume grant, long size) =>
        grant.TusUploadId is { Length: > 0 } id && (grant.TusUploadFileSize == null || grant.TusUploadFileSize == size) ? ImportUploadClient.TusPath + "/" + StudioHttpClient.Segment(id) : null;

    private async Task TransferAsync(YtImportItem item, string videoId, string session, string? upload, TakeoutFile file, TakeoutSource source, CancellationToken token)
    {
        var reauthorised = false;
        var tries = 0;
        var floor = 0L;
        while (true)
        {
            try
            {
                long offset;
                if (upload == null)
                {
                    var metadata = new Dictionary<string, string>
                    {
                        ["filename"] = file.FileName,
                        ["filetype"] = Takeout.MimeTypeOf(file.FileName),
                        ["tusSessionId"] = session,
                        ["videoId"] = videoId,
                        ["youtubeImportId"] = _importId,
                    };
                    upload = await _api.CreateAsync(source.Size, metadata, token);
                    offset = 0;
                    floor = 0;
                }
                else
                {
                    offset = await _api.OffsetAsync(upload, token);
                }

                // Opening a zip entry at an offset inflates up to it, and reading inflates: off the page's thread
                var stream = await Task.Run(() => Takeout.Open(source, offset), token);
                await using (stream)
                {
                    var buffer = new byte[(int)Math.Min(ChunkSize, Math.Max(1, source.Size))];
                    while (offset < source.Size)
                    {
                        var length = (int)Math.Min(buffer.Length, source.Size - offset);
                        await Task.Run(() => FillAsync(stream, buffer, length, token), token);
                        var chunk = length == buffer.Length ? buffer : buffer[..length];
                        offset = await _api.PatchAsync(upload, offset, chunk, token);
                        tries = 0;
                        // Never backwards: a chunk sent again counts once
                        floor = Math.Max(floor, offset);
                        _onState(item.Id, new LiveState(LivePhase.Uploading, Percent(floor, source.Size)));
                    }
                }

                if (source.Size == 0) _onState(item.Id, new LiveState(LivePhase.Uploading, 100));
                await CompleteAsync(item, videoId, source.Size, token);
                return;
            }
            catch (TusException e) when (e.IsGone && !reauthorised)
            {
                // The proxy's session or upload is gone: a new session once, the earlier upload when it is still there
                reauthorised = true;
                var resumed = await _api.ResumeAsync(_channelId, videoId, token);
                if (resumed.Kind == "completed")
                {
                    await CompleteAsync(item, videoId, source.Size, token);
                    return;
                }

                if (resumed.Kind != "grant")
                {
                    Fail(item, "generic", videoId, "upload gone");
                    return;
                }

                session = resumed.TusSessionId;
                upload = Granted(resumed, source.Size);
            }
            catch (Exception e) when (IsTransient(e) && tries < RetryDelays.Count)
            {
                _onState(item.Id, new LiveState(LivePhase.Uploading, Percent(floor, source.Size), Reconnecting: true));
                await _delay(RetryDelays[tries++], token);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                Logger.Warn("takeout file unreadable: " + e.Message);
                Fail(item, "file");
                return;
            }
            catch (Exception e) when (e is TusException or StudioApiException or RateLimitedException or AuthRequiredException)
            {
                Logger.Warn("upload failed: " + e.Message);
                Fail(item, "generic", videoId, e.Message);
                return;
            }
        }
    }

    private static async Task FillAsync(Stream stream, byte[] buffer, int length, CancellationToken token)
    {
        var read = 0;
        while (read < length)
        {
            var n = await stream.ReadAsync(buffer.AsMemory(read, length - read), token).ConfigureAwait(false);
            if (n <= 0) throw new IOException("The file ended early");
            read += n;
        }
    }

    private static bool IsTransient(Exception e) => e switch
    {
        TusException t => t.IsTransient,
        StudioApiException s => s.IsNetwork || s.Status is 408 or >= 500,
        RateLimitedException => true,
        _ => false,
    };

    private static int Percent(long sent, long total) => total <= 0 ? 0 : (int)Math.Floor(sent * 100.0 / total);

    private async Task CompleteAsync(YtImportItem item, string videoId, long size, CancellationToken token)
    {
        try
        {
            await _api.CompleteAsync(_channelId, videoId, size, token);
            _onState(item.Id, new LiveState(LivePhase.Processing));
        }
        catch (StudioApiException e)
        {
            Fail(item, CodeOf(e));
        }
        catch (Exception e) when (e is RateLimitedException or AuthRequiredException)
        {
            Fail(item, "generic");
        }
    }
}
