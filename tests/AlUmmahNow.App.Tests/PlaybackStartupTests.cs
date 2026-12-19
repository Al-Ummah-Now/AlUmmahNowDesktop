using System.Collections.Concurrent;
using System.Diagnostics;
using AlUmmahNow.App.I18n;
using AlUmmahNow.App.Media;
using AlUmmahNow.App.ViewModels;
using Xunit;

namespace AlUmmahNow.App.Tests;

/// <summary>
/// A slow first open (the OS media stack busy for many seconds) must neither freeze the UI thread nor end in
/// "this video can't be played": the start waits, nudges and restarts off the UI thread, and fails only on a real failure.
/// </summary>
public class PlaybackStartupTests
{
    private static readonly Uri Video = new("file:///C:/fixtures/watch/video.mp4");

    /// <summary>The UI thread: posted work and the watchdog's timer, on a virtual clock that moves 250 ms a turn.</summary>
    private sealed class Ui
    {
        private readonly ConcurrentQueue<Action> _posted = new();
        private long _now;

        public int ThreadId { get; } = Environment.CurrentManagedThreadId;
        public SerialLane Lane { get; } = new();
        /// <summary>The virtual time a parked native call waits for, or null when none is parked.</summary>
        public Func<long?> NativeWaitsUntil { get; set; } = () => null;
        public long Now => Interlocked.Read(ref _now);
        public long LongestTurnMs { get; private set; }

        public void Post(Action work) => _posted.Enqueue(work);

        /// <summary>Runs turns until <paramref name="until"/> holds or the virtual clock passes <paramref name="limitMs"/>.</summary>
        public void Run(PlaybackStartup startup, Func<bool> until, long limitMs, Action<long>? at = null)
        {
            while (!until() && Now <= limitMs)
            {
                var turn = Stopwatch.StartNew();
                while (_posted.TryDequeue(out var work)) work();
                startup.Tick();
                LongestTurnMs = Math.Max(LongestTurnMs, turn.ElapsedMilliseconds);
                at?.Invoke(Now);
                // The clock moves only once the lane has caught up: idle, or parked on a time still ahead. A call
                // whose time has come must return first, so a cold or busy worker cannot fall virtual seconds behind.
                var fence = Lane.Run(() => { });
                var caughtUp = Stopwatch.StartNew();
                while (!fence.IsCompleted && !(NativeWaitsUntil() is { } parkedUntil && Now < parkedUntil)
                       && caughtUp.ElapsedMilliseconds < 5000) Thread.Sleep(1);
                Interlocked.Add(ref _now, 250);
            }

            Settle();
        }

        /// <summary>Lets the lane finish what it was given (a slow runner can lag the virtual clock), then runs what it posted.</summary>
        public void Settle()
        {
            Assert.True(Lane.Run(() => { }).Wait(10_000), "the lane did not finish");
            while (_posted.TryDequeue(out var work)) work();
        }
    }

    /// <summary>A native pipeline whose calls block until a virtual time, as Media Foundation did on a busy runner.</summary>
    private sealed class SlowNative(Ui ui) : INativePlayback
    {
        public long AssignBlocksUntil;
        public long PlayBlocksUntil;
        public Exception? AssignThrows;
        public readonly ConcurrentQueue<PlaybackAttempt> Assigned = new();
        public int Plays;
        public int Releases;
        public readonly ConcurrentBag<int> Threads = new();
        private long _waitsUntil = -1;
        public long? WaitsUntil => Interlocked.Read(ref _waitsUntil) is var until and >= 0 ? until : null;

        public void Assign(PlaybackAttempt attempt)
        {
            Block(AssignBlocksUntil);
            if (AssignThrows != null) throw AssignThrows;
            Assigned.Enqueue(attempt);
        }

        public void Play()
        {
            Block(PlayBlocksUntil);
            Interlocked.Increment(ref Plays);
        }

        public void Release()
        {
            Threads.Add(Environment.CurrentManagedThreadId);
            Interlocked.Increment(ref Releases);
        }

        private void Block(long until)
        {
            Threads.Add(Environment.CurrentManagedThreadId);
            // Waits for the virtual clock, but never more than two real seconds: a call made on the UI thread (where
            // the clock cannot move) then shows as a two-second turn instead of a hung test.
            var real = Stopwatch.StartNew();
            Interlocked.Exchange(ref _waitsUntil, until);
            try
            {
                while (ui.Now < until && real.ElapsedMilliseconds < 2000) Thread.Sleep(1);
            }
            finally
            {
                Interlocked.Exchange(ref _waitsUntil, -1);
            }
        }
    }

    private static (Ui Ui, SlowNative Native, PlaybackStartup Startup, List<Exception> Failures) Start()
    {
        var ui = new Ui();
        var native = new SlowNative(ui);
        ui.NativeWaitsUntil = () => native.WaitsUntil;
        var startup = new PlaybackStartup(native, ui.Lane, ui.Post, () => ui.Now);
        var failures = new List<Exception>();
        startup.Failed += (_, error) => failures.Add(error);
        return (ui, native, startup, failures);
    }

    [Fact]
    public void An_eighteen_second_first_open_plays_without_failing_or_blocking_the_ui()
    {
        var (ui, native, startup, failures) = Start();
        native.AssignBlocksUntil = 3_000; // creating and assigning the source on a cold media stack
        native.PlayBlocksUntil = 14_000;  // the nudge waits on the busy pipeline
        startup.SurfaceReady(true);
        startup.Open(Video, 0, autoPlay: true);
        var sequence = startup.Sequence;

        ui.Run(startup, () => !startup.IsStarting, 30_000, now =>
        {
            if (now == 5_000) ui.Post(() => startup.SourceOpenCompleted(sequence, null));
            if (now == 18_000) ui.Post(() => startup.MediaOpened(sequence));
        });

        Assert.Empty(failures);
        Assert.False(startup.IsStarting);
        Assert.InRange(ui.Now, 18_000, 18_500);
        // One assignment (the source opened, so no restart) and one nudge, all on the lane, none on the UI thread.
        Assert.Single(native.Assigned);
        Assert.Equal(1, native.Plays);
        Assert.DoesNotContain(ui.ThreadId, native.Threads);
        Assert.True(ui.LongestTurnMs < 250, $"a UI turn took {ui.LongestTurnMs} ms");
    }

    [Fact]
    public void An_open_that_never_completes_is_restarted_once_and_then_waits_instead_of_failing()
    {
        var (ui, native, startup, failures) = Start();
        startup.SurfaceReady(true);
        startup.Open(Video, 0, autoPlay: true);
        var sequence = startup.Sequence;

        ui.Run(startup, () => false, 60_000);

        Assert.Empty(failures);
        Assert.True(startup.IsStarting);
        Assert.Equal(new[] { false, true }, native.Assigned.Select(a => a.IsRestart));

        // The restarted open completes late: playback still starts.
        startup.SourceOpenCompleted(sequence, null);
        startup.MediaOpened(sequence);
        Assert.False(startup.IsStarting);
        Assert.Empty(failures);
        Assert.DoesNotContain(ui.ThreadId, native.Threads);
        Assert.True(ui.LongestTurnMs < 250, $"a UI turn took {ui.LongestTurnMs} ms");
    }

    [Fact]
    public void A_resume_is_not_nudged_to_play_before_it_seeks()
    {
        var (ui, native, startup, failures) = Start();
        startup.SurfaceReady(true);
        startup.Open(Video, 42, autoPlay: true);
        var sequence = startup.Sequence;
        ui.Run(startup, () => false, 10_000, now =>
        {
            if (now == 1_000) ui.Post(() => startup.SourceOpenCompleted(sequence, null));
        });

        Assert.Equal(0, native.Plays);
        Assert.Empty(failures);
    }

    [Fact]
    public void A_source_that_fails_to_open_is_a_real_failure_reported_once()
    {
        var (ui, _, startup, failures) = Start();
        startup.SurfaceReady(true);
        startup.Open(Video, 0, autoPlay: true);
        var sequence = startup.Sequence;
        ui.Run(startup, () => false, 1_000);

        startup.SourceOpenCompleted(sequence, new InvalidOperationException("unsupported format"));
        startup.MediaFailed(sequence, new InvalidOperationException("unsupported format"));

        var failure = Assert.Single(failures);
        Assert.Equal("unsupported format", failure.Message);
        Assert.False(startup.IsStarting);
    }

    [Fact]
    public void A_source_that_cannot_be_made_is_a_real_failure()
    {
        var (ui, native, startup, failures) = Start();
        native.AssignThrows = new FileNotFoundException("video.mp4");
        startup.SurfaceReady(true);
        startup.Open(Video, 0, autoPlay: true);

        ui.Run(startup, () => failures.Count > 0, 5_000);

        Assert.IsType<FileNotFoundException>(Assert.Single(failures));
        Assert.False(startup.IsStarting);
    }

    [Fact]
    public void A_late_callback_for_an_earlier_video_changes_nothing()
    {
        var (ui, _, startup, failures) = Start();
        startup.SurfaceReady(true);
        startup.Open(Video, 0, autoPlay: true);
        var first = startup.Sequence;
        startup.Open(new Uri("file:///C:/fixtures/watch/other.mp4"), 0, autoPlay: true);
        ui.Run(startup, () => false, 1_000);

        startup.MediaFailed(first, new InvalidOperationException("old"));
        startup.MediaOpened(first);

        Assert.Empty(failures);
        Assert.True(startup.IsStarting);
        Assert.Equal("other.mp4", startup.Current!.Uri.Segments.Last());
    }

    [Fact]
    public void Nothing_is_assigned_until_the_video_surface_is_in_the_window()
    {
        var (ui, native, startup, _) = Start();
        startup.Open(Video, 0, autoPlay: true);
        ui.Run(startup, () => false, 20_000);
        Assert.Empty(native.Assigned);
        Assert.True(startup.IsStarting);

        startup.SurfaceReady(true);
        ui.Run(startup, () => !native.Assigned.IsEmpty, 21_000);
        Assert.Single(native.Assigned);
    }

    [Fact]
    public void The_watch_page_shows_that_the_video_is_starting_until_it_plays()
    {
        var player = new FakePlayer();
        var vm = new WatchViewModel(new FakeCatalog(), player, new FakeSession(), new Localizer("ar"));

        player.Set(PlayerState.Loading);
        Assert.True(vm.IsStarting);
        Assert.False(vm.PlaybackFailed);

        player.Set(PlayerState.Playing);
        Assert.False(vm.IsStarting);
        Assert.True(vm.IsPlaying);

        player.Set(PlayerState.Loading);
        player.Set(PlayerState.Failed);
        Assert.False(vm.IsStarting);
        Assert.True(vm.PlaybackFailed);
    }

    [Fact]
    public void The_starting_label_is_in_both_languages()
    {
        Assert.Equal("Starting the video…", new Localizer("en")["player.starting"]);
        Assert.Equal("جارٍ تشغيل المرئي…", new Localizer("ar")["player.starting"]);
    }
}
