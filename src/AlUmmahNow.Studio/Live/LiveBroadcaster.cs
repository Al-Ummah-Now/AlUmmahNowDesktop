using System.Threading.Channels;
using AlUmmahNow.CoreBridge.Logging;
using AlUmmahNow.CoreBridge.Studio;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AlUmmahNow.Studio.Live;

public enum BroadcastPhase { Idle, Preview, Preparing, Live, Reconnecting, Ending, Ended, Failed }
public sealed record LiveInputs(string? Camera = null, string? Microphone = null);
public sealed record LiveDevice(string Id, string Name);

/// <summary>One open capture graph. A null output requests local preview only.</summary>
public interface ILiveSource
{
    Task<IReadOnlyList<LiveDevice>> DevicesAsync(bool cameras);
    Task StartAsync(LiveInputs inputs, bool muted, int bitrate, Action<LiveFragment>? output);
    Task Completion { get; }
    void Mute(bool muted);
    Task StopAsync();
}

/// <summary>Start on the UI context. Source and HTTP callbacks are serialized back onto it.</summary>
public sealed class LiveBroadcaster(ILiveSource source, IDeviceLiveApi api, string checkpoint) : ObservableObject, IAsyncDisposable
{
    internal Func<StudioLiveIngest, string, byte[], CancellationToken, Task<int>>? Put { get; init; }
    private BroadcastPhase phase;
    private LiveHealth health = new();
    private bool muted;
    private LiveInputs inputs = new();
    private Task? session;
    private CancellationTokenSource? stop;
    private (string Id, string? Channel)? pendingEnd;
    private readonly Channel<Action> updates = Channel.CreateUnbounded<Action>();
    public BroadcastPhase Phase { get => phase; private set => SetProperty(ref phase, value); }
    public LiveHealth Health { get => health; private set => SetProperty(ref health, value); }
    public LiveInputs Inputs { get => inputs; private set => SetProperty(ref inputs, value); }
    public bool Muted { get => muted; private set => SetProperty(ref muted, value); }
    public LiveException? Failure { get; private set; }
    public DateTimeOffset? StartedAt { get; private set; }
    public DateTimeOffset? EndedAt { get; private set; }
    public StudioLiveState? FinalState { get; private set; }
    public bool EndedElsewhere { get; private set; }
    public TimeSpan Elapsed => StartedAt is { } start ? (EndedAt ?? DateTimeOffset.UtcNow) - start : TimeSpan.Zero;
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
        Inputs = value;
        Failure = null;
        StartedAt = EndedAt = null;
        EndedElsewhere = false;
        FinalState = null;
        Health = new();
        Phase = BroadcastPhase.Preparing;
        stop?.Dispose();
        stop = new();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session = RunAsync(id, channel, ready, stop.Token);
        return ready.Task;
    }

    private async Task RunAsync(string? id, string? channel, TaskCompletionSource ready, CancellationToken ct)
    {
        using var network = new CancellationTokenSource();
        LiveSender? sender = null;
        Task<bool>? sending = null;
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
            if (id != null)
            {
                var target = await Settings(ct);
                if (target == null) { EndedElsewhere = true; return; }
                sender = new(target, Settings, h => updates.Writer.TryWrite(() =>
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
                await source.StartAsync(selected, silence, rate, sender == null ? null :
                    f => sender.Add(generation, rate, f));
                if (sender == null) Phase = BroadcastPhase.Preview;
                ready.TrySetResult();
                while (!ct.IsCancellationRequested && selected == Inputs && rate == Health.Bitrate)
                {
                    var update = updates.Reader.WaitToReadAsync(ct).AsTask();
                    var done = source.Completion;
                    if (sending == null) await Task.WhenAny(update, done);
                    else await Task.WhenAny(update, done, sending);
                    if (sending?.IsCompleted == true) { EndedElsewhere = await sending; return; }
                    if (done.IsCompleted) { await done; throw new LiveException(LiveFailure.Capture); }
                    while (updates.Reader.TryRead(out var apply)) apply();
                    if (silence != Muted) source.Mute(silence = Muted);
                }
                await source.StopAsync();
            }
            if (sender != null)
            {
                Phase = BroadcastPhase.Ending;
                sender.Finish();
                network.CancelAfter(TimeSpan.FromSeconds(15));
                try { EndedElsewhere = await sending!; }
                catch (OperationCanceledException) when (network.IsCancellationRequested) { }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            Failure = ex as LiveException ?? (ex is StudioApiException apiError
                ? new(LiveFailure.Api, status: apiError.Status, code: apiError.Code) : ex is UnauthorizedAccessException
                    ? new(LiveFailure.AccessDenied) : new(LiveFailure.Capture));
            Log.For("live").Warn($"Device broadcast failed: {Failure.Reason} {Failure.Status} {ex.HResult}");
        }
        finally
        {
            network.Cancel();
            if (sending != null) await ((Task)sending).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ContinueOnCapturedContext);
            try { await source.StopAsync(); }
            catch (Exception ex) { Log.For("live").Warn($"Capture stop failed: {ex.HResult}"); }
            while (updates.Reader.TryRead(out _)) { }
            EndedAt = DateTimeOffset.UtcNow;
            if (id != null && sender != null && ct.IsCancellationRequested && !EndedElsewhere) pendingEnd = (id, channel);
            Phase = Failure != null ? BroadcastPhase.Failed : pendingEnd != null ? BroadcastPhase.Ending :
                id == null ? BroadcastPhase.Idle : BroadcastPhase.Ended;
            ready.TrySetResult();
        }
    }

    // The page confirms before calling this. A failed end can be retried without starting capture.
    public async Task CloseAsync()
    {
        stop?.Cancel();
        if (session != null) await session;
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
