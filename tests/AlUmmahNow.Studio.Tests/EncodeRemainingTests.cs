using AlUmmahNow.Studio.Demo;
using AlUmmahNow.Studio.Encode;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

/// <summary>A running encode shows the time left from its pace so far.</summary>
public sealed class EncodeRemainingTests
{
    [Fact]
    public async Task TheDemoQueueHasAFinishedJobAndARunningOneWithTimeLeft()
    {
        var queue = new EncodeQueue(new DemoEncodeBackend("vaapih264enc"), DemoEncodeBackend.Clock());
        var isRunning = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        queue.Changed += (_, _) =>
        {
            if (queue.Jobs.Count == 2 && queue.Jobs[1].Remaining != null) isRunning.TrySetResult();
        };
        DemoEncodeBackend.Seed(queue, Path.GetTempPath());
        await isRunning.Task.WaitAsync(TimeSpan.FromSeconds(30));

        var finished = queue.Jobs[0];
        var running = queue.Jobs[1];
        Assert.Equal(EncodeStatus.Completed, finished.Status);
        Assert.Null(finished.Remaining);
        Assert.Equal(EncodeStatus.Running, running.Status);
        Assert.Equal(DemoEncodeBackend.RunningProgress, running.Progress);
        // Four minutes for 62 %: the remaining 38 % takes about 2:27.
        Assert.Equal(147, Math.Round(running.Remaining!.Value.TotalSeconds));
        queue.CancelCurrent();
    }

    [Fact]
    public async Task NoEstimateBeforeThereIsProgressToGoOn()
    {
        var at = DateTimeOffset.UnixEpoch;
        var backend = new StepBackend();
        var queue = new EncodeQueue(backend, () => at);
        var job = queue.Add(new EncodeRequest("a.mp4", "b.mp4", EncodePreset.Lecture));
        await backend.Started.Task;
        at = at.AddSeconds(30);
        backend.Report(0.01);
        Assert.Null(job.Remaining);
        at = at.AddSeconds(30);
        backend.Report(0.5);
        Assert.Equal(TimeSpan.FromSeconds(60), job.Remaining);
        backend.Finish();
        await queue.WhenIdleAsync();
        Assert.Null(job.Remaining);
    }

    [Fact]
    public async Task WhileUploadsArePausedNoJobBeginsAndTheRunningOneFinishes()
    {
        var backend = new StepBackend();
        var queue = new EncodeQueue(backend);
        var first = queue.Add(new EncodeRequest("a.mp4", "a.out.mp4", EncodePreset.Lecture));
        var second = queue.Add(new EncodeRequest("b.mp4", "b.out.mp4", EncodePreset.Lecture));
        await backend.Started.Task;

        queue.Hold();
        backend.Finish();
        await queue.WhenIdleAsync();

        Assert.Equal(EncodeStatus.Completed, first.Status);
        Assert.Equal(EncodeStatus.Queued, second.Status);
        Assert.True(queue.IsHeld);
        // The page's own Pause is apart from it
        Assert.False(queue.IsPaused);

        queue.Release();
        await queue.WhenIdleAsync();
        Assert.Equal(EncodeStatus.Completed, second.Status);
    }

    [Fact]
    public async Task ResumingUploadsLeavesThePagesOwnPauseOn()
    {
        var backend = new StepBackend();
        backend.Finish();
        var queue = new EncodeQueue(backend);
        queue.Pause();
        queue.Hold();
        var job = queue.Add(new EncodeRequest("a.mp4", "a.out.mp4", EncodePreset.Lecture));
        queue.Release();
        await queue.WhenIdleAsync();
        Assert.Equal(EncodeStatus.Queued, job.Status);
        queue.Resume();
        await queue.WhenIdleAsync();
        Assert.Equal(EncodeStatus.Completed, job.Status);
    }

    [Fact]
    public async Task PauseEverythingNowStopsTheRunningJobAndItBeginsAgainFirst()
    {
        var backend = new CancelBackend();
        var queue = new EncodeQueue(backend);
        var first = queue.Add(new EncodeRequest("a.mp4", "a.out.mp4", EncodePreset.Lecture));
        var second = queue.Add(new EncodeRequest("b.mp4", "b.out.mp4", EncodePreset.Lecture));
        await backend.Began.Task;
        backend.Report(0.4);

        queue.Hold(stopRunning: true);
        await queue.WhenIdleAsync();

        Assert.Equal(EncodeStatus.Queued, first.Status);
        Assert.Equal(0, first.Progress);
        Assert.Equal(EncodeStatus.Queued, second.Status);
        Assert.Equal(0, queue.RunningCount);
        Assert.Equal(new[] { "a.mp4" }, backend.Runs);

        backend.Let = true;
        queue.Release();
        await queue.WhenIdleAsync();
        // The stopped one first, from the start; then the next
        Assert.Equal(new[] { "a.mp4", "a.mp4", "b.mp4" }, backend.Runs);
        Assert.Equal(EncodeStatus.Completed, first.Status);
        Assert.Equal(EncodeStatus.Completed, second.Status);
    }

    [Fact]
    public async Task CancellingAJobIsNotPausingIt()
    {
        var backend = new CancelBackend();
        var queue = new EncodeQueue(backend);
        var job = queue.Add(new EncodeRequest("a.mp4", "a.out.mp4", EncodePreset.Lecture));
        await backend.Began.Task;
        queue.Hold(stopRunning: true);
        queue.Cancel(job);
        await queue.WhenIdleAsync();
        Assert.Equal(EncodeStatus.Canceled, job.Status);
    }

    /// <summary>Runs until cancelled, unless <see cref="Let"/>; says which files it began.</summary>
    private sealed class CancelBackend : IEncodeBackend
    {
        private IProgress<double>? _progress;
        public readonly List<string> Runs = new();
        public volatile bool Let;
        public TaskCompletionSource Began { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IReadOnlyList<EncoderChoice> AvailableEncoders() => new[] { new EncoderChoice("x264enc", EncoderKind.Software) };

        public async Task EncodeAsync(EncodeRequest request, EncoderChoice encoder, IProgress<double> progress, CancellationToken cancellationToken)
        {
            lock (Runs) Runs.Add(request.Source);
            _progress = progress;
            Began.TrySetResult();
            if (!Let) await Task.Delay(Timeout.Infinite, cancellationToken);
        }

        public void Report(double p) => _progress!.Report(p);
    }

    private sealed class StepBackend : IEncodeBackend
    {
        private readonly TaskCompletionSource _done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private IProgress<double>? _progress;
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IReadOnlyList<EncoderChoice> AvailableEncoders() => new[] { new EncoderChoice("x264enc", EncoderKind.Software) };

        public Task EncodeAsync(EncodeRequest request, EncoderChoice encoder, IProgress<double> progress, CancellationToken cancellationToken)
        {
            _progress = progress;
            Started.TrySetResult();
            return _done.Task;
        }

        public void Report(double p) => _progress!.Report(p);

        public void Finish() => _done.TrySetResult();
    }
}
