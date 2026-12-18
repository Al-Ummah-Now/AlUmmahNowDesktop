using AlUmmahNow.Studio.Encode;
using AlUmmahNow.Studio.Timeline;
using AlUmmahNow.Studio.Upload;
using Xunit;

namespace AlUmmahNow.Studio.Tests;

public sealed class FolderWatchTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory().FullName;

    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public void FolderWatch_waits_for_stable_size_and_filters_types()
    {
        var w = new FolderWatch(_dir);
        var video = Path.Combine(_dir, "a.mp4");
        File.WriteAllBytes(video, new byte[5]);
        File.WriteAllBytes(Path.Combine(_dir, "notes.txt"), new byte[5]);
        Assert.Empty(w.Scan());
        File.WriteAllBytes(video, new byte[9]);
        Assert.Empty(w.Scan());
        Assert.Equal((video, 9L), Assert.Single(w.Scan()));
        Assert.Empty(w.Scan());
    }
}

public class EncodeTests
{
    private sealed class Backend : IEncodeBackend
    {
        public HashSet<string> Failing = new();
        public List<string> Tried = new();
        public IReadOnlyList<EncoderChoice> Encoders = new[] { new EncoderChoice("hw", EncoderKind.Hardware), new EncoderChoice("sw", EncoderKind.Software) };
        public TaskCompletionSource? Gate;
        public TaskCompletionSource? SoftwareGate;
        public TaskCompletionSource SoftwareStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Does not look at being cancelled.</summary>
        public TaskCompletionSource? Stuck { get; init; }

        public TaskCompletionSource HasBegun { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Encoders that report no progress and run until cancelled (a hardware path stuck at 0%).</summary>
        public HashSet<string> Silent = new();

        /// <summary>Encoders that report a little progress at once, then take this long.</summary>
        public Dictionary<string, TimeSpan> SlowAfterStart = new();

        public IReadOnlyList<EncoderChoice> AvailableEncoders() => Encoders;

        public async Task EncodeAsync(EncodeRequest r, EncoderChoice e, IProgress<double> p, CancellationToken ct)
        {
            Tried.Add(e.Name);
            HasBegun.TrySetResult();
            if (e.Kind == EncoderKind.Software)
            {
                SoftwareStarted.TrySetResult();
                if (SoftwareGate != null) await SoftwareGate.Task.WaitAsync(ct);
            }
            if (Silent.Contains(e.Name)) await Task.Delay(Timeout.Infinite, ct);
            if (SlowAfterStart.TryGetValue(e.Name, out var slow))
            {
                p.Report(0.01);
                await Task.Delay(slow, ct);
            }

            if (Stuck != null) await Stuck.Task;
            if (Gate != null) await Gate.Task.WaitAsync(ct);
            if (Failing.Contains(e.Name)) throw new InvalidOperationException(e.Name + " failed");
            p.Report(0.5);
        }
    }

    private static EncodeRequest R => new("in.mp4", "out.mp4", EncodePreset.Lecture);

    [Fact]
    public async Task Hardware_failure_falls_back_to_software()
    {
        var b = new Backend { Failing = { "hw" }, SoftwareGate = new TaskCompletionSource() };
        var q = new EncodeQueue(b);
        var job = q.Add(R);
        await b.SoftwareStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        try
        {
            Assert.Equal(EncodeStatus.Running, job.Status);
            Assert.Null(job.Error);
        }
        finally
        {
            b.SoftwareGate.SetResult();
        }
        await q.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(EncodeStatus.Completed, job.Status);
        Assert.Equal("sw", job.UsedEncoder!.Name);
        Assert.Equal(new[] { "hw", "sw" }, b.Tried);
    }

    [Fact]
    public async Task A_hardware_encoder_with_no_progress_in_time_falls_back_to_software()
    {
        var b = new Backend { Silent = { "hw" } };
        var q = new EncodeQueue(b, hardwareStartsWithin: TimeSpan.FromMilliseconds(100));
        var job = q.Add(R);
        await q.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(EncodeStatus.Completed, job.Status);
        Assert.Equal("sw", job.UsedEncoder!.Name);
        Assert.Null(job.Error);
        Assert.Equal(new[] { "hw", "sw" }, b.Tried);
    }

    [Fact]
    public async Task A_hardware_encoder_that_has_started_is_never_timed()
    {
        var b = new Backend { SlowAfterStart = { ["hw"] = TimeSpan.FromMilliseconds(400) } };
        var q = new EncodeQueue(b, hardwareStartsWithin: TimeSpan.FromMilliseconds(100));
        var job = q.Add(R);
        await q.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(EncodeStatus.Completed, job.Status);
        Assert.Equal("hw", job.UsedEncoder!.Name);
        Assert.Equal(new[] { "hw" }, b.Tried);
    }

    [Fact]
    public async Task Cancelling_while_hardware_has_not_started_cancels_without_fallback()
    {
        var b = new Backend { Silent = { "hw" } };
        var q = new EncodeQueue(b, hardwareStartsWithin: TimeSpan.FromSeconds(30));
        var job = q.Add(R);
        await b.HasBegun.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.True(q.Cancel(job));
        await q.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(EncodeStatus.Canceled, job.Status);
        Assert.Equal(new[] { "hw" }, b.Tried);
    }

    [Fact]
    public async Task Software_is_never_given_up_for_being_slow_to_start()
    {
        var b = new Backend { Encoders = new[] { new EncoderChoice("sw", EncoderKind.Software) }, Gate = new TaskCompletionSource() };
        var q = new EncodeQueue(b, hardwareStartsWithin: TimeSpan.FromMilliseconds(50));
        var job = q.Add(R);
        await Task.Delay(300);
        Assert.Equal(EncodeStatus.Running, job.Status);
        b.Gate.SetResult();
        await q.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(EncodeStatus.Completed, job.Status);
    }

    [Fact]
    public async Task All_encoders_failing_reports_failure()
    {
        var q = new EncodeQueue(new Backend { Failing = { "hw", "sw" } });
        var job = q.Add(R);
        await q.WhenIdleAsync();
        Assert.Equal(EncodeStatus.Failed, job.Status);
        Assert.Equal("sw failed", job.Error);
    }

    [Fact]
    public async Task No_encoders_is_a_failure()
    {
        var q = new EncodeQueue(new Backend { Encoders = Array.Empty<EncoderChoice>() });
        var job = q.Add(R);
        await q.WhenIdleAsync();
        Assert.Equal(EncodeStatus.Failed, job.Status);
    }

    [Fact]
    public async Task Cancel_does_not_try_the_fallback()
    {
        var b = new Backend { Gate = new TaskCompletionSource() };
        var q = new EncodeQueue(b);
        var job = q.Add(R);
        await b.HasBegun.Task;
        q.CancelCurrent();
        await q.WhenIdleAsync();
        Assert.Equal(EncodeStatus.Canceled, job.Status);
        Assert.Single(b.Tried);
    }

    [Fact]
    public async Task Stopping_cancels_what_runs_forgets_what_waits_and_waits_for_the_encoder()
    {
        var b = new Backend { Gate = new TaskCompletionSource() };
        var q = new EncodeQueue(b);
        var running = q.Add(R);
        var waiting = q.Add(R);
        // Which one runs is known before Add returns
        Assert.Equal((EncodeStatus.Running, EncodeStatus.Queued), (running.Status, waiting.Status));
        Assert.True(q.IsBusy);
        await b.HasBegun.Task;
        await q.StopAsync();
        Assert.False(q.IsBusy);
        Assert.Equal(EncodeStatus.Canceled, running.Status);
        Assert.Equal(EncodeStatus.Canceled, waiting.Status);
        Assert.Single(b.Tried);
        // Nothing begins after it
        Assert.Equal(EncodeStatus.Queued, q.Add(R).Status);
        await q.StopAsync();
        Assert.Single(b.Tried);
    }

    /// <summary>Added on the UI thread, whose message loop is then blocked by the end, or gone. The backend awaits as one does.</summary>
    [Fact]
    public async Task Stopping_needs_no_message_loop()
    {
        var b = new Backend { Gate = new TaskCompletionSource() };
        var q = new EncodeQueue(b);
        EncodeJob job = null!;
        var loop = DeadLoop.Around(() => job = q.Add(R));
        await b.HasBegun.Task;
        await Task.Run(() => q.StopAsync());
        Assert.Equal(0, loop.Posted);
        Assert.Equal(EncodeStatus.Canceled, job.Status);
        Assert.False(q.IsBusy);
    }

    /// <summary>However the end and the queue's own thread meet: nothing runs after it, and nothing is left as running.</summary>
    [Fact]
    public async Task Stopping_right_after_adding_leaves_nothing_running()
    {
        for (var i = 0; i < 200; i++)
        {
            var q = new EncodeQueue(new Backend { Gate = new TaskCompletionSource() });
            var jobs = new[] { q.Add(R), q.Add(R) };
            await q.StopAsync();
            Assert.False(q.IsBusy);
            Assert.All(jobs, j => Assert.Equal(EncodeStatus.Canceled, j.Status));
        }
    }

    /// <summary>A queue that stays busy for good would keep every update, and the end, waiting.</summary>
    [Fact]
    public async Task A_backend_that_cannot_even_list_its_encoders_does_not_keep_the_queue_busy()
    {
        var q = new EncodeQueue(new Backend { Encoders = null! });
        var job = q.Add(R);
        await q.WhenIdleAsync().WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(EncodeStatus.Failed, job.Status);
        Assert.False(q.IsBusy);
    }

    [Fact]
    public async Task Stopping_an_encoder_that_does_not_let_go_is_bounded()
    {
        var b = new Backend { Stuck = new TaskCompletionSource() };
        var q = new EncodeQueue(b);
        q.Add(R);
        await b.HasBegun.Task;
        using var late = new CancellationTokenSource(50);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => q.StopAsync(late.Token));
        Assert.True(q.IsBusy);
        b.Stuck.SetResult();
        await q.StopAsync();
    }

    [Fact]
    public async Task Pause_holds_queued_jobs_until_resume()
    {
        var q = new EncodeQueue(new Backend());
        q.Pause();
        var job = q.Add(R);
        await q.WhenIdleAsync();
        Assert.Equal(EncodeStatus.Queued, job.Status);
        q.Resume();
        await q.WhenIdleAsync();
        Assert.Equal(EncodeStatus.Completed, job.Status);
    }

    [Fact]
    public void IsPaused_reflects_pause_and_resume_and_notifies_on_changes()
    {
        var q = new EncodeQueue(new Backend());
        var changes = 0;
        q.Changed += (_, _) => changes++;

        Assert.False(q.IsPaused);
        q.Pause();
        Assert.True(q.IsPaused);
        Assert.Equal(1, changes);

        // Idempotent Pause does not raise duplicate notifications
        q.Pause();
        Assert.Equal(1, changes);

        q.Resume();
        Assert.False(q.IsPaused);
        Assert.Equal(2, changes);

        // Idempotent Resume does not raise duplicate notifications
        q.Resume();
        Assert.Equal(2, changes);
    }

    [Fact]
    public async Task Cancel_on_queued_job_marks_canceled_and_skips_it()
    {
        var b = new Backend { Gate = new TaskCompletionSource() };
        var q = new EncodeQueue(b);
        var running = q.Add(new EncodeRequest("one.mp4", "one.encoded.mp4", EncodePreset.Lecture));
        var queued = q.Add(new EncodeRequest("two.mp4", "two.encoded.mp4", EncodePreset.Conference));
        var third = q.Add(new EncodeRequest("three.mp4", "three.encoded.mp4", EncodePreset.RecitationAudio));

        await b.HasBegun.Task;
        Assert.Equal(EncodeStatus.Queued, queued.Status);

        var changes = 0;
        q.Changed += (_, _) => changes++;
        Assert.True(q.Cancel(queued));
        Assert.Equal(EncodeStatus.Canceled, queued.Status);
        Assert.True(changes >= 1);
        // Canceling an already-canceled job is a no-op
        Assert.False(q.Cancel(queued));

        b.Gate.SetResult();
        await q.WhenIdleAsync();
        Assert.Equal(EncodeStatus.Completed, running.Status);
        Assert.Equal(EncodeStatus.Canceled, queued.Status);
        Assert.Equal(EncodeStatus.Completed, third.Status);
        // Only running and third ran (hw once each)
        Assert.Equal(2, b.Tried.Count);
    }

    [Fact]
    public async Task Cancel_on_running_job_cancels_without_fallback_and_returns_false_when_finished()
    {
        var b = new Backend { Gate = new TaskCompletionSource() };
        var q = new EncodeQueue(b);
        var job = q.Add(R);
        await b.HasBegun.Task;

        Assert.True(q.Cancel(job));
        await q.WhenIdleAsync();
        Assert.Equal(EncodeStatus.Canceled, job.Status);
        Assert.Single(b.Tried);
        Assert.False(q.Cancel(job));
    }

    [Fact]
    public void DefaultOutputPath_uses_safe_sibling_names_and_avoids_collisions()
    {
        var dir = Path.Combine("media", "talks");
        var src = Path.Combine(dir, "friday.khutbah.mov");

        Assert.Equal(
            Path.Combine(dir, "friday.khutbah.encoded.mp4"),
            EncodeQueue.DefaultOutputPath(src, EncodePreset.Lecture, _ => false));

        Assert.Equal(
            Path.Combine(dir, "friday.khutbah.encoded.m4a"),
            EncodeQueue.DefaultOutputPath(src, EncodePreset.RecitationAudio, _ => false));

        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            Path.Combine(dir, "friday.khutbah.encoded.mp4"),
            Path.Combine(dir, "friday.khutbah.encoded-2.mp4"),
        };
        Assert.Equal(
            Path.Combine(dir, "friday.khutbah.encoded-3.mp4"),
            EncodeQueue.DefaultOutputPath(src, EncodePreset.Conference, existing.Contains));

        // Audio collisions increment -2, -3 as well
        var existingAudio = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            Path.Combine(dir, "recitation.encoded.m4a"),
        };
        Assert.Equal(
            Path.Combine(dir, "recitation.encoded-2.m4a"),
            EncodeQueue.DefaultOutputPath(Path.Combine(dir, "recitation.wav"), EncodePreset.RecitationAudio, existingAudio.Contains));
    }

    [Fact]
    public void NextOutputPath_avoids_colliding_with_already_queued_jobs()
    {
        var q = new EncodeQueue(new Backend());
        q.Pause();
        var src = Path.Combine("clips", "lesson.mov");
        var first = q.NextOutputPath(src, EncodePreset.Lecture, _ => false);
        Assert.Equal(Path.Combine("clips", "lesson.encoded.mp4"), first);
        q.Add(new EncodeRequest(src, first, EncodePreset.Lecture));

        var second = q.NextOutputPath(src, EncodePreset.Lecture, _ => false);
        Assert.Equal(Path.Combine("clips", "lesson.encoded-2.mp4"), second);
    }

    [Fact]
    public void Pipeline_uses_the_chosen_encoder_and_quotes_paths()
    {
        var req = new EncodeRequest("/tmp/my clip.mov", "/tmp/out.mp4", EncodePreset.Lecture);
        var p = GstPipeline.Build(req, new EncoderChoice("x264enc", EncoderKind.Software));
        Assert.Contains("x264enc bitrate=4000", p);
        Assert.Contains("format=I420", p);
        Assert.Contains("my%20clip.mov", p);
        Assert.Contains("location=\"/tmp/out.mp4\"", p);
    }

    [Fact]
    public void Audio_only_preset_has_no_video_branch()
    {
        var p = GstPipeline.Build(new EncodeRequest("a.mp4", "b.m4a", EncodePreset.RecitationAudio), GstPipeline.H264Encoders[^1]);
        Assert.DoesNotContain("x264enc", p);
        Assert.Contains("avenc_aac bitrate=192000", p);
    }

    [Fact]
    public void Software_fallback_is_last() => Assert.Equal(EncoderKind.Software, GstPipeline.H264Encoders[^1].Kind);
}

public class TimelineTests
{
    [Theory]
    [InlineData(false, 112)]
    [InlineData(true, 888)]
    public void Viewport_maps_and_mirrors(bool rtl, double expectedX)
    {
        var v = new TimelineViewport(0.01, 1000, rtl, 12);
        Assert.Equal(expectedX, v.ToX(10_000), 6);
        Assert.Equal(10_000, v.ToMs(expectedX));
    }

    [Fact]
    public void Fit_keeps_the_whole_timeline_inside_the_insets()
    {
        var v = TimelineViewport.Fit(60_000, 1000, isRtl: false);
        Assert.Equal(12, v.ToX(0), 6);
        Assert.Equal(988, v.ToX(60_000), 6);
        var rtl = TimelineViewport.Fit(60_000, 1000, isRtl: true);
        Assert.Equal(988, rtl.ToX(0), 6);
    }

    [Fact]
    public void Editor_time_axis_runs_left_to_right_in_every_language()
    {
        // Matches the Mac editor and video editors generally: 0:00 on the left, in Arabic too.
        var v = TimelineViewport.Fit(60_000, 1000, EditorTime.TimeIsRtl);
        Assert.True(v.ToX(0) < v.ToX(60_000));
        Assert.Equal(30_000, v.ToMs(v.ToX(30_000)));
    }

    [Theory]
    [InlineData(0, "0:00.0")]
    [InlineData(61_250, "1:01.2")]
    [InlineData(3_723_400, "1:02:03.4")]
    [InlineData(-5, "0:00.0")]
    public void Editor_times_use_latin_digits(long ms, string expected) => Assert.Equal(expected, EditorTime.Format(ms));

    [Fact]
    public void First_video_source_sets_even_export_size_and_capped_rate()
    {
        var json = EdlProject.New("p", "", DateTimeOffset.FromUnixTimeMilliseconds(0));
        var info = new AlUmmahNow.CoreBridge.Studio.MediaSourceInfo { DurationMs = 5000, Width = 1081, Height = 1921, Fps = 120, HasVideo = true };
        json = EdlProject.AddSource(json, "s1", "/m/portrait.mp4", info);
        json = EdlProject.AddSource(json, "s2", "/m/wide.mp4", new AlUmmahNow.CoreBridge.Studio.MediaSourceInfo { DurationMs = 5000, Width = 1920, Height = 1080, Fps = 30, HasVideo = true });
        Assert.Equal(new ProjectSettings(1080, 1920, 60, 48000, 2), EdlProject.Settings(json));
        Assert.Equal(2, EdlProject.SourceCount(json));
        Assert.Equal("portrait", EdlProject.SourceNames(json)["s1"]);
    }

    [Fact]
    public void Rotated_video_swaps_the_export_size()
    {
        var json = EdlProject.New("p", "", DateTimeOffset.FromUnixTimeMilliseconds(0));
        json = EdlProject.AddSource(json, "s1", "/m/phone.mp4", new AlUmmahNow.CoreBridge.Studio.MediaSourceInfo { DurationMs = 5000, Width = 1920, Height = 1080, Rotation = 90, Fps = 30, HasVideo = true });
        var s = EdlProject.Settings(json);
        Assert.Equal((1080, 1920), (s.Width, s.Height));
    }
}
