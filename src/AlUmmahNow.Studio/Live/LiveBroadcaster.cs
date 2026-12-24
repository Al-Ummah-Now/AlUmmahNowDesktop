using System.Threading.Channels;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Studio;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.Live;

public enum BroadcastPhase { Idle, Preview, Preparing, Live, Reconnecting, Ending, Ended, Failed }
public sealed record LiveInputs(string? Camera = null, string? Microphone = null);
/// <param name="IsDefault">The one the person chose in the system's own settings.</param>
public sealed record LiveDevice(string Id, string Name, bool IsDefault = false);

/// <summary>One open capture graph. A null output requests local preview only.</summary>
public interface ILiveSource
{
    Task<IReadOnlyList<LiveDevice>> DevicesAsync(bool cameras);
    Task StartAsync(LiveInputs inputs, bool muted, int bitrate, Action<LiveFragment>? output);
    Task Completion { get; }
    void Mute(bool muted);
    /// <summary>The loudest sound since this was last asked, 0 to 1. Null when the microphone cannot be measured.</summary>
    double? TakePeak();
    Task StopAsync();
}

/// <summary>Start on the UI context. Source and HTTP callbacks are serialized back onto it.</summary>
public sealed class LiveBroadcaster(ILiveSource source, IDeviceLiveApi api, string checkpoint) : ObservableObject, IAsyncDisposable
{
    internal Func<StudioLiveIngest, string, byte[], CancellationToken, Task<int>>? Put { get; init; }
    /// <summary>How long anything waits for a camera that does not stop. It goes on closing after that.</summary>
    internal TimeSpan StopLimit { get; init; } = TimeSpan.FromSeconds(10);
    /// <summary>How long a stream waits for a camera that does not start. A preview waits as long as the person does.</summary>
    internal TimeSpan StartLimit { get; init; } = TimeSpan.FromSeconds(30);
    // One capture at a time: the next one waits until the last camera is really closed
    private readonly SemaphoreSlim camera = new(1, 1);
    private BroadcastPhase phase;
    private LiveHealth health = new();
    private bool muted;
    private LiveInputs inputs = new();
    private Task? session;
    private bool live; // The session sends to viewers
    private int shown; // The session the page shows. An earlier one may still be closing its camera
    private CancellationTokenSource? stop;
    private (string Id, string? Channel)? pendingEnd;
    private Channel<Action> updates = Channel.CreateUnbounded<Action>();
    public BroadcastPhase Phase { get => phase; private set => SetProperty(ref phase, value); }
    public LiveHealth Health { get => health; private set => SetProperty(ref health, value); }
    public LiveInputs Inputs { get => inputs; private set => SetProperty(ref inputs, value); }
    public bool Muted { get => muted; private set => SetProperty(ref muted, value); }
    /// <summary>The camera is open for the page: a picture that arrives at any other time is an old one.</summary>
    public bool Capturing { get; private set; }
    public LiveException? Failure { get; private set; }
    public DateTimeOffset? StartedAt { get; private set; }
    public DateTimeOffset? EndedAt { get; private set; }
    public StudioLiveState? FinalState { get; private set; }
    public bool EndedElsewhere { get; private set; }
    public TimeSpan Elapsed => StartedAt is { } start ? (EndedAt ?? DateTimeOffset.UtcNow) - start : TimeSpan.Zero;
    public double? TakePeak() => source.TakePeak();
    public Task<IReadOnlyList<LiveDevice>> DevicesAsync(bool cameras) => source.DevicesAsync(cameras);

    public void Select(LiveInputs value) => updates.Writer.TryWrite(() => Inputs = value);
    public void Mute(bool value) => updates.Writer.TryWrite(() => Muted = value);

    public Task PreviewAsync(LiveInputs value) => Begin(value, null, null);
    public async Task GoLiveAsync(string id, string? channel = null)
    {
        if (Phase == BroadcastPhase.Preview) await CloseAsync();
        await Begin(Inputs, id, channel);
    }

    private Task Begin(LiveInputs value, string? id, string? channel)
    {
        if (session is { IsCompleted: false } || pendingEnd != null) throw new InvalidOperationException();
        Clear();
        Inputs = value;
        Phase = BroadcastPhase.Preparing;
        stop = new();
        updates = Channel.CreateUnbounded<Action>();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session = RunAsync(++shown, id, channel, updates.Reader, ready, stop.Token);
        return ready.Task;
    }

    private void Clear()
    {
        Failure = null;
        StartedAt = EndedAt = null;
        EndedElsewhere = Capturing = false;
        FinalState = null;
        Health = new();
    }

    /// <summary>
    /// Lets go of a preview, or of a stream that is over, without waiting: the page is free at once, the camera closes
    /// behind it, and nothing the old session still does is shown.
    /// </summary>
    public void Release()
    {
        if (pendingEnd != null || (session is { IsCompleted: false } && live)) throw new InvalidOperationException();
        shown++;
        session = null;
        stop?.Cancel();
        stop = null;
        Clear();
        Phase = BroadcastPhase.Idle;
    }

    private async Task StartSourceAsync(LiveInputs value, bool silence, int rate, Action<LiveFragment>? output) =>
        await source.StartAsync(value, silence, rate, output);

    /// <summary>Closes the camera, also one that is still starting, and says when it is really closed. Never throws.</summary>
    private async Task CloseSourceAsync(Task starting)
    {
        if (!await InTimeAsync(starting))
        {
            // A permission question or a driver that hangs cannot be interrupted: close what there is, and again when it is over
            Log.For("live").Warn("The camera was still starting when it was closed");
            await StopSourceAsync();
            await starting.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
        }
        await StopSourceAsync();
    }

    private async Task StopSourceAsync()
    {
        try { await source.StopAsync(); }
        catch (Exception ex) { Log.For("live").Warn($"Capture stop failed: {ex.GetType().Name} {ex.HResult:X8}"); }
    }

    private async Task<bool> InTimeAsync(Task task) => task.IsCompleted || await Task.WhenAny(task, Task.Delay(StopLimit)) == task;

    private async Task RunAsync(int number, string? id, string? channel, ChannelReader<Action> changes, TaskCompletionSource ready, CancellationToken ct)
    {
        live = id != null;
        using var network = new CancellationTokenSource();
        LiveSender? sender = null;
        Task<bool>? sending = null;
        var cancelled = Task.Delay(Timeout.Infinite, ct);
        Task starting = Task.CompletedTask, closed = Task.CompletedTask;
        bool holds = false, open = false, late = false;
        async Task<bool> Shut()
        {
            if (number == shown) Capturing = false;
            if (open)
            {
                open = false;
                closed = CloseSourceAsync(starting);
            }
            if (late || await InTimeAsync(closed)) return closed.IsCompleted;
            late = true;
            Log.For("live").Warn($"The camera did not close in {StopLimit.TotalSeconds} s. It is still closing");
            return false;
        }
        async Task LetGo()
        {
            await closed;
            camera.Release();
        }
        async Task<StudioLiveIngest?> Settings(CancellationToken token)
        {
            try { return (await api.GetDeviceIngestAsync(id!, channel, token)).Ingest; }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                Log.For("live").Warn($"GET live ingest?protocol=https-hls failed: {(ex as StudioApiException)?.Status} {ex.HResult}");
                throw;
            }
        }
        try
        {
            holds = await camera.WaitAsync(StopLimit, ct);
            if (!holds) throw new LiveException(LiveFailure.DeviceBusy);
            if (id != null)
            {
                var target = await Settings(ct);
                if (target == null) { EndedElsewhere = true; return; }
                var writer = updates.Writer;
                sender = new(target, Settings, h => writer.TryWrite(() =>
                {
                    Health = h;
                    if (h.OnAir) StartedAt ??= DateTimeOffset.UtcNow;
                    Phase = h.Reconnecting ? BroadcastPhase.Reconnecting : h.OnAir ? BroadcastPhase.Live : BroadcastPhase.Preparing;
                }), checkpoint);
                if (Put != null) sender.Put = Put;
                sending = Task.Run(() => sender.RunAsync(network.Token));
            }
            int run = 0;
            while (!ct.IsCancellationRequested)
            {
                var selected = Inputs;
                int rate = Health.Bitrate, generation = run++;
                bool silence = Muted;
                open = Capturing = true;
                starting = StartSourceAsync(selected, silence, rate, sender == null ? null :
                    f => sender.Add(generation, rate, f));
                if (sender == null) await Task.WhenAny(starting, cancelled);
                else await Task.WhenAny(starting, cancelled, Task.Delay(StartLimit, ct));
                if (ct.IsCancellationRequested) break;
                if (!starting.IsCompleted) throw new LiveException(LiveFailure.Capture);
                await starting;
                if (sender == null) Phase = BroadcastPhase.Preview;
                ready.TrySetResult();
                while (!ct.IsCancellationRequested && selected == Inputs && rate == Health.Bitrate)
                {
                    var update = changes.WaitToReadAsync(ct).AsTask();
                    var done = source.Completion;
                    if (sending == null) await Task.WhenAny(update, done);
                    else await Task.WhenAny(update, done, sending);
                    if (ct.IsCancellationRequested) break;
                    if (sending?.IsCompleted == true) { EndedElsewhere = await sending; return; }
                    if (done.IsCompleted) { await done; throw new LiveException(LiveFailure.Capture); }
                    while (changes.TryRead(out var apply)) apply();
                    if (silence != Muted) source.Mute(silence = Muted);
                }
                if (ct.IsCancellationRequested) break;
                if (!await Shut()) throw new LiveException(LiveFailure.Capture);
            }
            if (sender != null)
            {
                Phase = BroadcastPhase.Ending;
                // The stream ends whatever the camera does
                await Shut();
                sender.Finish();
                network.CancelAfter(TimeSpan.FromSeconds(15));
                try { EndedElsewhere = await sending!; }
                catch (OperationCanceledException) when (network.IsCancellationRequested) { }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            var failure = ex as LiveException ?? (ex is StudioApiException apiError
                ? new(LiveFailure.Api, status: apiError.Status, code: apiError.Code) : ex is UnauthorizedAccessException
                    ? new(LiveFailure.AccessDenied) : new(LiveFailure.Capture));
            Log.For("live").Warn($"Device broadcast failed: {failure.Reason} {failure.Status} {ex.HResult}");
            if (number == shown) Failure = failure;
        }
        finally
        {
            network.Cancel();
            if (sending != null) await ((Task)sending).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
            await Shut();
            if (holds) _ = LetGo();
            try
            {
                if (number == shown)
                {
                    live = false;
                    EndedAt = DateTimeOffset.UtcNow;
                    if (id != null && sender != null && ct.IsCancellationRequested && !EndedElsewhere) pendingEnd = (id, channel);
                    Phase = Failure != null ? BroadcastPhase.Failed : pendingEnd != null ? BroadcastPhase.Ending :
                        id == null ? BroadcastPhase.Idle : BroadcastPhase.Ended;
                }
            }
            finally { ready.TrySetResult(); }
        }
    }

    // The page confirms before calling this. A failed end can be retried without starting capture.
    public async Task CloseAsync()
    {
        stop?.Cancel();
        if (session is { } running)
        {
            // Its own errors are in Failure. One from the page while it drew a change must not keep the stream open
            await running.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
            if (running.Exception is { } fault) Log.For("live").Warn("The page failed while a broadcast closed", fault);
        }
        if (pendingEnd is not { } stream) return;
        Phase = BroadcastPhase.Ending;
        try
        {
            FinalState = await api.EndLiveStreamAsync(stream.Id, stream.Channel);
            pendingEnd = null;
            Failure = null;
            Phase = BroadcastPhase.Ended;
        }
        catch (Exception ex)
        {
            Failure = new(LiveFailure.EndUnconfirmed, status: (ex as StudioApiException)?.Status);
            Log.For("live").Warn($"POST live end failed: {Failure.Status} {ex.HResult}");
            Phase = BroadcastPhase.Failed;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await CloseAsync();
        stop?.Dispose();
        stop = null;
    }
}
