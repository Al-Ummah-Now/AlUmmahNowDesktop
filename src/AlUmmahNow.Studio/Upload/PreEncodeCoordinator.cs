using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Studio;
using AlUmmahNow.Studio.Encode;
using AlUmmahNow.Studio.Engines;

namespace AlUmmahNow.Studio.Upload;

/// <summary>State of one upload's optional pre-encode.</summary>
public sealed record PreEncodeStatus(LocalRenditionStage Stage, double Fraction, RenditionOutcomeKind? Outcome)
{
    /// <summary>Its turn has not come: as many pre-encodes as Settings → Upload speed allows are running.</summary>
    public bool Waiting { get; init; }

    /// <summary>It waits because uploads are paused ("Pause new uploads" or "Pause everything now").</summary>
    public bool Held { get; init; }

    /// <summary>The i18n key of the queue-row text; running stages take <see cref="Percent"/> as their argument.</summary>
    public string LabelKey => Held ? "studio.upload.preEncode.held" : Waiting ? "studio.upload.preEncode.waiting" : Outcome switch
    {
        RenditionOutcomeKind.Ready => "studio.upload.preEncode.ready",
        RenditionOutcomeKind.TooLate => "studio.upload.preEncode.tooLate",
        RenditionOutcomeKind.Cancelled => "studio.upload.preEncode.cancelled",
        RenditionOutcomeKind.Failed => "studio.upload.preEncode.failed",
        _ => "studio.upload.preEncode." + Stage.ToString().ToLowerInvariant(),
    };

    public long Percent => (long)Math.Round(Math.Max(0, Math.Min(1, Fraction)) * 100);

    public bool IsRunning => Outcome == null;
}

/// <summary>
/// Runs <see cref="LocalRenditionJob"/> for uploads queued with "Pre-encode renditions on this computer", as soon as
/// the upload has its video id. The original upload never waits for it; whatever happens, the server encodes when
/// the renditions aren't complete in time.
/// </summary>
public sealed class PreEncodeCoordinator
{
    private static readonly Logger Logger = Log.For("preencode");

    private readonly Func<LocalRenditionJob> _jobFactory;
    private readonly string _workRoot;
    private readonly Dictionary<string, (string Path, string ChannelId)> _wanted = new();
    private readonly Dictionary<string, (CancellationTokenSource Cancellation, Task Completion)> _running = new();
    private readonly Dictionary<string, PreEncodeStatus> _status = new();
    private readonly HashSet<string> _interrupted = new();
    private readonly object _gate = new();
    private bool _stopping;
    private bool _held;

    public PreEncodeCoordinator(Func<LocalRenditionJob> jobFactory, string workRoot)
    {
        _jobFactory = jobFactory;
        _workRoot = workRoot;
    }

    /// <summary>Pre-encodes at once (Settings → Upload speed); the others wait for a turn. Null: no limit.</summary>
    public int? MaxRunning { get; set; }

    /// <summary>
    /// Uploads are paused: no pre-encode begins. Those whose turn has come wait, and say so; they begin at the next
    /// <see cref="Observe"/> after it is lifted.
    /// </summary>
    public bool Held
    {
        get
        {
            lock (_gate) return _held;
        }
        set
        {
            lock (_gate) _held = value;
        }
    }

    /// <summary>Pre-encodes running now.</summary>
    public int RunningCount
    {
        get
        {
            lock (_gate) return _running.Count;
        }
    }

    /// <summary>
    /// "Pause everything now": no pre-encode begins, and the running ones stop. Each one that stopped waits to begin
    /// again from the start (an encode can't go on from where it stopped).
    /// </summary>
    public void PauseNow()
    {
        lock (_gate)
        {
            _held = true;
            foreach (var (id, job) in _running)
            {
                _interrupted.Add(id);
                job.Cancellation.Cancel();
            }
        }
    }

    /// <summary>Raised (from any thread) when a status changes.</summary>
    public event EventHandler? Changed;

    public void Want(string uploadId, string filePath, string channelId)
    {
        lock (_gate)
        {
            if (!_stopping) _wanted[uploadId] = (filePath, channelId);
        }
    }

    public PreEncodeStatus? StatusOf(string uploadId)
    {
        lock (_gate) return _status.TryGetValue(uploadId, out var s) ? s : null;
    }

    /// <summary>Starts jobs for wanted uploads that now have a video id; cancels jobs of cancelled or failed uploads.</summary>
    public void Observe(IReadOnlyList<UploadSnapshot> uploads)
    {
        var changed = false;
        lock (_gate)
        {
            if (_stopping) return;
            foreach (var u in uploads)
            {
                if (u.Phase is UploadPhase.Cancelled or UploadPhase.Failed && _running.TryGetValue(u.Id, out var stop))
                {
                    stop.Cancellation.Cancel();
                    continue;
                }

                if (u.VideoId == null || !_wanted.TryGetValue(u.Id, out var want) || _running.ContainsKey(u.Id)) continue;
                if (_status.TryGetValue(u.Id, out var known) && !known.Waiting) continue;
                if (u.Phase is UploadPhase.Done or UploadPhase.Cancelled or UploadPhase.Failed)
                {
                    // Its upload ended while it waited for a turn: the server encodes it
                    if (known is { Waiting: true })
                    {
                        _wanted.Remove(u.Id);
                        _status[u.Id] = new PreEncodeStatus(LocalRenditionStage.Done, 1, u.Phase == UploadPhase.Done ? RenditionOutcomeKind.TooLate : RenditionOutcomeKind.Cancelled);
                        changed = true;
                    }

                    continue;
                }

                if (_held)
                {
                    if (known is not { Held: true })
                    {
                        _status[u.Id] = new PreEncodeStatus(LocalRenditionStage.Probing, 0, null) { Waiting = true, Held = true };
                        changed = true;
                    }

                    continue;
                }

                if (MaxRunning is { } max && _running.Count >= max)
                {
                    if (known is null or { Held: true })
                    {
                        _status[u.Id] = new PreEncodeStatus(LocalRenditionStage.Probing, 0, null) { Waiting = true };
                        changed = true;
                    }

                    continue;
                }

                var cts = new CancellationTokenSource();
                _status[u.Id] = new PreEncodeStatus(LocalRenditionStage.Probing, 0, null);
                var completion = Task.Run(() => RunAsync(u.Id, want.Path, want.ChannelId, u.VideoId, cts.Token));
                _running[u.Id] = (cts, completion);
            }
        }

        if (changed) Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Cancel(string uploadId)
    {
        lock (_gate)
        {
            _interrupted.Remove(uploadId);
            if (_running.TryGetValue(uploadId, out var job)) job.Cancellation.Cancel();
        }
    }

    /// <summary>Stops starting jobs, cancels the ones running, and waits for their work directories to be cleaned up.</summary>
    public Task StopAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var running = _running.Values.ToArray();
            if (!_stopping)
            {
                _stopping = true;
                _wanted.Clear();
                foreach (var job in running) job.Cancellation.Cancel();
            }

            return Task.WhenAll(running.Select(job => job.Completion)).WaitAsync(cancellationToken);
        }
    }

    private async Task RunAsync(string uploadId, string path, string channelId, string videoId, CancellationToken ct)
    {
        var dir = Path.Combine(_workRoot, uploadId);
        RenditionOutcome outcome;
        try
        {
            var progress = new Progress(p => Set(uploadId, new PreEncodeStatus(p.Stage, p.Fraction, null)));
            outcome = await _jobFactory().RunAsync(path, videoId, channelId, dir, progress, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            outcome = new RenditionOutcome(RenditionOutcomeKind.Failed, ex.Message);
        }

        Logger.Info($"pre-encode {outcome.Kind}{(outcome.Detail == null ? "" : ": " + outcome.Detail)}");
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        lock (_gate)
        {
            if (_running.Remove(uploadId, out var job)) job.Cancellation.Dispose();
            if (_interrupted.Remove(uploadId) && outcome.Kind == RenditionOutcomeKind.Cancelled && !_stopping && _wanted.ContainsKey(uploadId))
            {
                // Stopped by "Pause everything now": it begins again once uploads are resumed
                _status[uploadId] = new PreEncodeStatus(LocalRenditionStage.Probing, 0, null) { Waiting = true, Held = true };
            }
            else
            {
                _wanted.Remove(uploadId);
                _status[uploadId] = new PreEncodeStatus(LocalRenditionStage.Done, 1, outcome.Kind);
            }
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void Set(string uploadId, PreEncodeStatus status)
    {
        lock (_gate)
        {
            // A running stage never replaces the outcome, however late its report arrives
            if (status.IsRunning && _status.TryGetValue(uploadId, out var current) && !current.IsRunning) return;
            _status[uploadId] = status;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private sealed class Progress : IProgress<LocalRenditionProgress>
    {
        private readonly Action<LocalRenditionProgress> _report;

        public Progress(Action<LocalRenditionProgress> report) => _report = report;

        public void Report(LocalRenditionProgress value) => _report(value);
    }
}
