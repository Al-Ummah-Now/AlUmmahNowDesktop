using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace AlUmmahNow.Studio.Encode;

public enum EncoderKind { Hardware, Software }

public sealed record EncoderChoice(string Name, EncoderKind Kind);

public sealed record EncodePreset(string Key, int MaxHeight, int VideoKbps, int AudioKbps, bool AudioOnly)
{
    public static readonly EncodePreset Lecture = new("lecture", 1080, 4000, 128, false);
    public static readonly EncodePreset Conference = new("conference", 1080, 6000, 192, false);
    public static readonly EncodePreset RecitationAudio = new("recitation", 0, 0, 192, true);
    public static readonly IReadOnlyList<EncodePreset> All = new[] { Lecture, Conference, RecitationAudio };
}

public sealed record EncodeRequest(string Source, string Output, EncodePreset Preset);

/// <summary>Runs one encode on a platform media stack: GStreamer on Linux, Media Foundation on Windows.</summary>
public interface IEncodeBackend
{
    /// <summary>Encoders usable on this machine, hardware first, ending in the software fallback.</summary>
    IReadOnlyList<EncoderChoice> AvailableEncoders();

    Task EncodeAsync(EncodeRequest request, EncoderChoice encoder, IProgress<double> progress, CancellationToken cancellationToken);
}

public enum EncodeStatus { Queued, Running, Completed, Failed, Canceled }

public sealed class EncodeJob
{
    public EncodeJob(EncodeRequest request) => Request = request;
    public EncodeRequest Request { get; }
    public EncodeStatus Status { get; internal set; }
    public double Progress { get; internal set; }
    public EncoderChoice? UsedEncoder { get; internal set; }
    public string? Error { get; internal set; }

    /// <summary>When the job started running.</summary>
    public DateTimeOffset? StartedAt { get; internal set; }

    /// <summary>
    /// Time left while running, from the pace so far (elapsed × (1 − progress) / progress). Null before
    /// there is enough progress to tell, and once the job ends.
    /// </summary>
    public TimeSpan? Remaining { get; internal set; }
}

/// <summary>Runs jobs one at a time. A failing hardware encoder falls back to the next choice.</summary>
public sealed class EncodeQueue
{
    private readonly IEncodeBackend _backend;
    private readonly LinkedList<EncodeJob> _pending = new();
    private readonly object _gate = new();
    private EncodeJob? _currentJob;
    private CancellationTokenSource? _current;
    private Task _running = Task.CompletedTask;
    private bool _pumping;
    private bool _paused;
    private bool _held;
    private EncodeJob? _interrupted;

    private readonly Func<DateTimeOffset> _now;
    private readonly TimeSpan _hardwareStartsWithin;

    /// <param name="hardwareStartsWithin">
    /// How long a hardware encoder may run without reporting any progress before it is given up for the next encoder
    /// (default <see cref="HardwareStartsWithin"/>; zero or less never gives up).
    /// </param>
    public EncodeQueue(IEncodeBackend backend, Func<DateTimeOffset>? now = null, TimeSpan? hardwareStartsWithin = null)
    {
        _backend = backend;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _hardwareStartsWithin = hardwareStartsWithin ?? HardwareStartsWithin;
    }

    /// <summary>
    /// A hardware encoder that has reported no progress by then is stuck (a GPU-less machine's Media Foundation
    /// hardware path can sit at 0% for good without failing), so the job moves on to the software encoder. Once it
    /// reports progress it is never timed: a long file is slow, not stuck.
    /// </summary>
    public static readonly TimeSpan HardwareStartsWithin = TimeSpan.FromSeconds(10);

    /// <summary>How long a given-up encoder gets to let go of the output before the next one writes it.</summary>
    private static readonly TimeSpan LetGoWithin = TimeSpan.FromSeconds(2);

    /// <summary>The estimate needs this much progress first (the first moments say little about the pace).</summary>
    public const double EstimateFrom = 0.02;

    public event EventHandler? Changed;

    /// <summary>A job is running, or the next one is about to.</summary>
    public bool IsBusy
    {
        get
        {
            lock (_gate) return _pumping;
        }
    }

    /// <summary>True when queued jobs are held until <see cref="Resume"/> is called.</summary>
    public bool IsPaused
    {
        get
        {
            lock (_gate) return _paused;
        }
    }

    /// <summary>
    /// Uploads are paused (the Upload page's "Pause new uploads"): no job begins until <see cref="Release"/>. Apart from
    /// <see cref="IsPaused"/>, this page's own Pause, so resuming uploads never resumes what the person paused here.
    /// </summary>
    public bool IsHeld
    {
        get
        {
            lock (_gate) return _held;
        }
    }

    /// <summary>The job that runs now, if any.</summary>
    public int RunningCount
    {
        get
        {
            lock (_gate) return _currentJob is { Status: EncodeStatus.Running } ? 1 : 0;
        }
    }

    public List<EncodeJob> Jobs { get; } = new();

    /// <summary>Thread-safe snapshot of the current job list for UI rendering.</summary>
    public IReadOnlyList<EncodeJob> Snapshot()
    {
        lock (_gate) return Jobs.ToList();
    }

    /// <summary>
    /// Derives a safe, non-overwriting sibling output path next to <paramref name="sourcePath"/>
    /// (e.g. <c>foo.encoded.mp4</c>, or <c>foo.encoded.m4a</c> for audio-only presets), incrementing
    /// <c>-2</c>, <c>-3</c>, … while the path already exists.
    /// </summary>
    public static string DefaultOutputPath(string sourcePath, EncodePreset preset, Func<string, bool>? exists = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentNullException.ThrowIfNull(preset);
        exists ??= File.Exists;
        var dir = Path.GetDirectoryName(sourcePath) ?? "";
        var stem = Path.GetFileNameWithoutExtension(sourcePath);
        if (string.IsNullOrWhiteSpace(stem)) stem = "output";
        var ext = preset.AudioOnly ? ".m4a" : ".mp4";

        bool Collides(string candidate) =>
            string.Equals(candidate, sourcePath, StringComparison.OrdinalIgnoreCase) || exists(candidate);

        var first = Path.Combine(dir, stem + ".encoded" + ext);
        if (!Collides(first)) return first;

        for (var n = 2; ; n++)
        {
            var next = Path.Combine(dir, $"{stem}.encoded-{n.ToString(CultureInfo.InvariantCulture)}{ext}");
            if (!Collides(next)) return next;
        }
    }

    /// <summary>
    /// Derives a sibling output path that collides neither with files on disk nor with any job already in this queue.
    /// </summary>
    public string NextOutputPath(string sourcePath, EncodePreset preset, Func<string, bool>? fileExists = null)
    {
        var checkDisk = fileExists ?? File.Exists;
        HashSet<string> queuedOutputs;
        lock (_gate)
        {
            queuedOutputs = new HashSet<string>(Jobs.Select(j => j.Request.Output), StringComparer.OrdinalIgnoreCase);
        }

        return DefaultOutputPath(sourcePath, preset, p => checkDisk(p) || queuedOutputs.Contains(p));
    }

    public EncodeJob Add(EncodeRequest request)
    {
        var job = new EncodeJob(request);
        lock (_gate)
        {
            Jobs.Add(job);
            _pending.AddLast(job);
        }

        Changed?.Invoke(this, EventArgs.Empty);
        Pump();
        return job;
    }

    /// <summary>Holds queued jobs. The running job finishes.</summary>
    public void Pause()
    {
        bool changed;
        lock (_gate)
        {
            changed = !_paused;
            _paused = true;
        }

        if (changed) Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Uploads are paused: no queued job begins. With <paramref name="stopRunning"/> ("Pause everything now") the
    /// running job stops too and goes back to the front of the queue, to begin again from the start.
    /// </summary>
    public void Hold(bool stopRunning = false)
    {
        bool changed;
        CancellationTokenSource? stop = null;
        lock (_gate)
        {
            changed = !_held;
            _held = true;
            if (stopRunning && _currentJob is { Status: EncodeStatus.Running } running)
            {
                _interrupted = running;
                stop = _current;
            }
        }

        try
        {
            stop?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // It has just ended
        }

        if (changed) Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Uploads are resumed: queued jobs begin again (unless this page's own Pause is on).</summary>
    public void Release()
    {
        bool changed;
        lock (_gate)
        {
            changed = _held;
            _held = false;
        }

        if (changed) Changed?.Invoke(this, EventArgs.Empty);
        Pump();
    }

    public void Resume()
    {
        bool changed;
        lock (_gate)
        {
            changed = _paused;
            _paused = false;
        }

        if (changed) Changed?.Invoke(this, EventArgs.Empty);
        Pump();
    }

    /// <summary>
    /// Cancels <paramref name="job"/>: if it is queued, marks it <see cref="EncodeStatus.Canceled"/> and removes it
    /// from the pending queue; if it is currently running, cancels its run. Returns false for already-finished jobs.
    /// </summary>
    public bool Cancel(EncodeJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        CancellationTokenSource? cancelCurrent = null;
        var changed = false;
        lock (_gate)
        {
            if (ReferenceEquals(_currentJob, job) && job.Status == EncodeStatus.Running)
            {
                // Cancelled by the person: it is not put back
                if (ReferenceEquals(_interrupted, job)) _interrupted = null;
                cancelCurrent = _current;
            }
            else if (ReferenceEquals(_currentJob, job) && job.Status == EncodeStatus.Queued)
            {
                // Stopped by "Pause everything now" and not back in the queue yet: it stays out
                job.Status = EncodeStatus.Canceled;
                changed = true;
            }
            else if (_pending.Remove(job))
            {
                job.Status = EncodeStatus.Canceled;
                job.Remaining = null;
                changed = true;
            }
        }

        if (cancelCurrent != null)
        {
            try
            {
                cancelCurrent.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // It has just ended
            }

            return true;
        }

        if (changed) Changed?.Invoke(this, EventArgs.Empty);
        return changed;
    }

    public void CancelCurrent()
    {
        CancellationTokenSource? current;
        lock (_gate) current = _current;
        try
        {
            current?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // It has just ended
        }
    }

    /// <summary>Cancels what runs, forgets what waits, and waits until the encoder has let go.</summary>
    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        Task running;
        lock (_gate)
        {
            _paused = true;
            _interrupted = null;
            foreach (var job in _pending) job.Status = EncodeStatus.Canceled;
            _pending.Clear();
            running = _running;
        }

        // What runs was decided under the same lock: it is this one, or none
        CancelCurrent();
        await running.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task WhenIdleAsync(CancellationToken cancellationToken = default)
    {
        while (true)
        {
            lock (_gate)
            {
                if (!_pumping && (_pending.Count == 0 || _paused || _held)) return;
            }

            await Task.Delay(20, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The next job runs, if none does: from here on it is the running one. Its work is on no thread of the app's: the end waits
    /// for it, with a message loop that may be blocked or gone.
    /// </summary>
    private void Pump()
    {
        lock (_gate)
        {
            if (_pumping || !TakeNext(out var job, out var cancel)) return;
            _pumping = true;
            _running = Task.Run(() => PumpAsync(job, cancel));
        }
    }

    /// <summary>Under the lock.</summary>
    private bool TakeNext([NotNullWhen(true)] out EncodeJob? job, [NotNullWhen(true)] out CancellationTokenSource? cancel)
    {
        job = null;
        cancel = null;
        if (_paused || _held || _pending.Count == 0) return false;
        job = _pending.First!.Value;
        _pending.RemoveFirst();
        job.Status = EncodeStatus.Running;
        _currentJob = job;
        cancel = _current = new CancellationTokenSource();
        return true;
    }

    private async Task PumpAsync(EncodeJob job, CancellationTokenSource cancel)
    {
        while (true)
        {
            try
            {
                await RunAsync(job, cancel.Token).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // Whatever it is, it is this job's: the queue goes on, and is never busy for good.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                job.Error = ex.Message;
                job.Status = EncodeStatus.Failed;
            }

            EncodeJob? next;
            CancellationTokenSource? nextCancel;
            lock (_gate)
            {
                _current = null;
                _currentJob = null;
                if (job.Status == EncodeStatus.Queued) _pending.AddFirst(job);
                if (!TakeNext(out next, out nextCancel)) _pumping = false;
            }

            cancel.Dispose();
            if (next == null || nextCancel == null) return;
            (job, cancel) = (next, nextCancel);
        }
    }

    private async Task RunAsync(EncodeJob job, CancellationToken cancellationToken)
    {
        job.StartedAt = _now();
        job.Remaining = null;
        Changed?.Invoke(this, EventArgs.Empty);
        var progress = new Progress(p =>
        {
            job.Progress = p;
            job.Remaining = p >= EstimateFrom && p < 1 && job.StartedAt is { } started
                ? TimeSpan.FromTicks((long)((_now() - started).Ticks * (1 - p) / p))
                : null;
            Changed?.Invoke(this, EventArgs.Empty);
        });

        foreach (var encoder in _backend.AvailableEncoders())
        {
            job.UsedEncoder = encoder;
            job.Error = null;
            try
            {
                // Canceled before it began, it does not touch the output
                cancellationToken.ThrowIfCancellationRequested();
                if (encoder.Kind == EncoderKind.Hardware && _hardwareStartsWithin > TimeSpan.Zero)
                    await EncodeUntilStuckAsync(job.Request, encoder, progress, cancellationToken).ConfigureAwait(false);
                else
                    await _backend.EncodeAsync(job.Request, encoder, progress, cancellationToken).ConfigureAwait(false);
                job.Status = EncodeStatus.Completed;
                job.Progress = 1;
                break;
            }
            catch (OperationCanceledException)
            {
                EndCanceled(job);
                break;
            }
#pragma warning disable CA1031 // Any backend failure moves on to the next encoder.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                job.Error = ex.Message;
            }
        }

        if (job.Status == EncodeStatus.Running)
        {
            job.Error ??= "No encoder available";
            job.Status = EncodeStatus.Failed;
        }

        // Ended some other way before the stop reached it: it is not put back
        TakeInterrupted(job);
        if (job.Status == EncodeStatus.Queued)
        {
            // Stopped by "Pause everything now": back in the queue, to begin again from the start
            job.Progress = 0;
            job.StartedAt = null;
            job.UsedEncoder = null;
            job.Error = null;
        }

        job.Remaining = null;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>A job that ended cancelled: queued again when <see cref="Hold"/> stopped it, otherwise canceled.</summary>
    private void EndCanceled(EncodeJob job)
    {
        lock (_gate)
        {
            var interrupted = ReferenceEquals(_interrupted, job);
            if (interrupted) _interrupted = null;
            job.Status = interrupted ? EncodeStatus.Queued : EncodeStatus.Canceled;
        }
    }

    private void TakeInterrupted(EncodeJob job)
    {
        lock (_gate)
        {
            if (ReferenceEquals(_interrupted, job)) _interrupted = null;
        }
    }

    /// <summary>
    /// Runs a hardware encoder, and gives it up (throwing <see cref="EncoderStuckException"/>) when it reports no
    /// progress within the window. Cancelling the job still cancels it as before.
    /// </summary>
    private async Task EncodeUntilStuckAsync(EncodeRequest request, EncoderChoice encoder, IProgress<double> progress, CancellationToken cancellationToken)
    {
        var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var watched = new Progress(p =>
        {
            if (p > 0) started.TrySetResult();
            progress.Report(p);
        });
        var encode = _backend.EncodeAsync(request, encoder, watched, attempt.Token);
        // Disposed only once the attempt is over, whenever that is: a stuck encoder may still hold its token.
        _ = encode.ContinueWith(t => attempt.Dispose(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        var window = Task.Delay(_hardwareStartsWithin, cancellationToken);
        var first = await Task.WhenAny(encode, started.Task, window).ConfigureAwait(false);
        if (first != window || cancellationToken.IsCancellationRequested)
        {
            await encode.ConfigureAwait(false);
            return;
        }

        attempt.Cancel();
        await Task.WhenAny(encode, Task.Delay(LetGoWithin, CancellationToken.None)).ConfigureAwait(false);
        // Observed, so a late failure of the given-up attempt is never an unobserved task exception.
        _ = encode.ContinueWith(t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        throw new EncoderStuckException(encoder.Name, _hardwareStartsWithin);
    }

    private sealed class Progress : IProgress<double>
    {
        private readonly Action<double> _report;
        public Progress(Action<double> report) => _report = report;
        public void Report(double value) => _report(value);
    }
}

/// <summary>Builds GStreamer pipelines from a neutral request. Pure, so it is unit tested.</summary>
public static class GstPipeline
{
    /// <summary>H.264 encoders in preference order. The last entry is the software fallback.</summary>
    public static readonly IReadOnlyList<EncoderChoice> H264Encoders = new[]
    {
        new EncoderChoice("nvh264enc", EncoderKind.Hardware),
        new EncoderChoice("vah264enc", EncoderKind.Hardware),
        new EncoderChoice("vaapih264enc", EncoderKind.Hardware),
        new EncoderChoice("x264enc", EncoderKind.Software),
    };

    public static string Build(EncodeRequest request, EncoderChoice encoder)
    {
        var src = Quote(new Uri(Path.GetFullPath(request.Source)).AbsoluteUri);
        var sink = Quote(Path.GetFullPath(request.Output));
        var kbps = request.Preset.AudioKbps * 1000;
        var audio = $"queue ! audioconvert ! audioresample ! avenc_aac bitrate={kbps.ToString(CultureInfo.InvariantCulture)}";
        if (request.Preset.AudioOnly)
        {
            return $"uridecodebin uri={src} caps=audio/x-raw ! {audio} ! mp4mux ! filesink location={sink}";
        }

        var height = request.Preset.MaxHeight.ToString(CultureInfo.InvariantCulture);
        // Mezzanines must be 4:2:0: without this x264 negotiates 4:4:4, which many decoders refuse.
        var format = encoder.Kind == EncoderKind.Software ? "I420" : "NV12";
        var video = $"queue ! videoconvert ! videoscale ! video/x-raw,format={format},height=[1,{height}] ! {EncoderElement(encoder, request.Preset.VideoKbps)} ! h264parse";
        return $"uridecodebin uri={src} name=d d. ! {video} ! mp4mux name=m ! filesink location={sink} d. ! {audio} ! m.";
    }

    private static string EncoderElement(EncoderChoice encoder, int kbps)
    {
        if (string.IsNullOrEmpty(encoder.Name) || !encoder.Name.All(c => (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_' || c == '-'))
            throw new ArgumentException("Invalid GStreamer encoder element name.", nameof(encoder));
        var rate = kbps.ToString(CultureInfo.InvariantCulture);
        return encoder.Name switch
        {
            "x264enc" => $"x264enc bitrate={rate} speed-preset=veryfast",
            "vaapih264enc" => $"vaapih264enc bitrate={rate}",
            _ => $"{encoder.Name} bitrate={rate}",
        };
    }

    private static string Quote(string value)
    {
        if (value.IndexOfAny(new[] { '\0', '\r', '\n' }) >= 0) throw new ArgumentException("Path contains control characters.", nameof(value));
        return "\"" + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
    }
}

/// <summary>A hardware encoder that reported no progress in time: the job moves on to the next encoder.</summary>
internal sealed class EncoderStuckException : Exception
{
    public EncoderStuckException(string encoder, TimeSpan within)
        : base(string.Create(CultureInfo.InvariantCulture, $"{encoder} reported no progress in {within.TotalSeconds:0} s")) { }
}
